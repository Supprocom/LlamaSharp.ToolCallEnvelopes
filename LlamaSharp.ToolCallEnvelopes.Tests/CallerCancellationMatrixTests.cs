namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class CallerCancellationMatrixTests
{
    [Test]
    public async Task PreCanceledRun_DoesNotStartObserverInferenceOrDispatch()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var executor = new QueueExecutor("""{"text":"unused"}""");
        var probe = new ManagedRunProbe(executor) { Cancellation = cancellation.Token };

        Func<Task> run = probe.RunAsync;

        await run.Should().ThrowAsync<OperationCanceledException>();
        probe.Events.Should().BeEmpty();
        executor.CallCount.Should().Be(0);
        probe.Dispatched.Should().BeEmpty();
    }

    [TestCaseSource(typeof(RunReaching), nameof(RunReaching.EventTypes))]
    public async Task CallerCancellationAtEveryObserverBoundary_StopsBeforeTheNextAction(
        Type eventType)
    {
        using var cancellation = new CancellationTokenSource();
        var setup = RunReaching.Event(eventType);
        var executor = new QueueExecutor(setup.Output);
        var probe = new ManagedRunProbe(executor)
        {
            Plan = setup.Plan,
            Options = new()
            {
                InitialChoice = setup.Choice,
                MaxAttemptsPerTurn = setup.MaxAttempts,
                Observer = (update, _) =>
                {
                    if (update.GetType() == eventType)
                        cancellation.Cancel();
                    return ValueTask.CompletedTask;
                },
            },
            Cancellation = cancellation.Token,
        };

        Func<Task> run = probe.RunAsync;

        await run.Should().ThrowAsync<OperationCanceledException>();
        probe.Events[^1].GetType().Should().Be(eventType);

        var completedDispatch = eventType == typeof(ToolRunEvent.ToolDispatchCompleted);
        probe.Dispatched.Should().HaveCount(completedDispatch ? 1 : 0);
        executor.CallCount.Should().Be(eventType == typeof(ToolRunEvent.AttemptStarted) ? 0 : 1);
    }

    [Test]
    public async Task CallerCancellationAtEveryInferenceBoundary_IsNeverNormalizedAsFailure(
        [Values] CancellationBoundary boundary)
    {
        using var cancellation = new CancellationTokenSource();
        var sequence = new CancelingAsyncEnumerable(cancellation, boundary);
        var executor = new QueueExecutor((_, _) =>
        {
            if (boundary == CancellationBoundary.InferAsync)
                cancellation.Cancel();
            return sequence;
        });
        var probe = new ManagedRunProbe(executor) { Cancellation = cancellation.Token };

        Func<Task> run = probe.RunAsync;

        await run.Should().ThrowAsync<OperationCanceledException>();
        executor.CallCount.Should().Be(1);
        sequence.WasDisposed.Should().BeTrue();
    }

    [Test]
    public async Task DispatcherThatIgnoresNewCallerCancellation_CannotCommitItsResult()
    {
        using var cancellation = new CancellationTokenSource();
        var probe = new ManagedRunProbe(new QueueExecutor(TestCatalog.WeatherRequest()))
        {
            Dispatch = (_, _) =>
            {
                cancellation.Cancel();
                return ValueTask.FromResult("ignored cancellation");
            },
            Options = new() { InitialChoice = ToolChoice.Required },
            Cancellation = cancellation.Token,
        };

        Func<Task> run = probe.RunAsync;

        await run.Should().ThrowAsync<OperationCanceledException>();
        probe.Events.OfType<ToolRunEvent.ToolDispatchCompleted>().Should().BeEmpty();
    }

    [TestCaseSource(typeof(RunReaching), nameof(RunReaching.EventTypes))]
    public async Task AnObserverThatThrowsAsTheCallerCancels_LeavesTheRunCancelled(Type eventType)
    {
        using var cancellation = new CancellationTokenSource();
        var setup = RunReaching.Event(eventType);
        var executor = new QueueExecutor(setup.Output);
        var thrown = new InvalidOperationException("observer");
        var probe = new ManagedRunProbe(executor)
        {
            Plan = setup.Plan,
            Options = new()
            {
                InitialChoice = setup.Choice,
                MaxAttemptsPerTurn = setup.MaxAttempts,
                Observer = (update, _) =>
                {
                    if (update.GetType() != eventType)
                        return ValueTask.CompletedTask;
                    cancellation.Cancel();
                    throw thrown;
                },
            },
            Cancellation = cancellation.Token,
        };

        await ShouldBeCancelledWith(probe.RunAsync, cancellation.Token, thrown);
        probe.Events[^1].GetType().Should().Be(eventType);
        executor.CallCount.Should().Be(eventType == typeof(ToolRunEvent.AttemptStarted) ? 0 : 1);
    }

    [Test]
    public async Task ADispatcherThatThrowsAsTheCallerCancels_LeavesTheRunCancelled()
    {
        using var cancellation = new CancellationTokenSource();
        var executor = new QueueExecutor(TwoCalls());
        var thrown = new InvalidOperationException("dispatcher");
        var probe = new ManagedRunProbe(executor)
        {
            Plan = TestCatalog.Plan(maxCalls: 2),
            Dispatch = (_, _) =>
            {
                cancellation.Cancel();
                throw thrown;
            },
            Options = new() { InitialChoice = ToolChoice.Required },
            Cancellation = cancellation.Token,
        };

        await ShouldBeCancelledWith(probe.RunAsync, cancellation.Token, thrown);
        probe.Dispatched.Should().ContainSingle();
        executor.CallCount.Should().Be(1);
    }

    [Test]
    public async Task AnExecutorThatThrowsAsTheCallerCancels_LeavesTheRunCancelled()
    {
        using var cancellation = new CancellationTokenSource();
        var thrown = new InvalidOperationException("executor");
        var executor = new QueueExecutor((_, _) =>
        {
            cancellation.Cancel();
            throw thrown;
        });
        var probe = new ManagedRunProbe(executor)
        {
            Observes = false,
            Cancellation = cancellation.Token,
        };

        await ShouldBeCancelledWith(probe.RunAsync, cancellation.Token, thrown);
        executor.CallCount.Should().Be(1);
    }

    [Test]
    public async Task TheSameThrowWithoutACancellation_IsStillAFailure()
    {
        var thrown = new InvalidOperationException("dispatcher");
        var probe = new ManagedRunProbe(new QueueExecutor(TwoCalls()))
        {
            Plan = TestCatalog.Plan(maxCalls: 2),
            Dispatch = (_, _) => throw thrown,
            Options = new() { InitialChoice = ToolChoice.Required },
        };

        var failed = await probe.FailAsync(ToolRunFailureCode.ToolExecutionFailed);

        failed.Failure.Exception.Should().BeSameAs(thrown);
    }

    private static string TwoCalls()
    {
        const string call =
            """{"name":"get_weather","arguments":{"city":"Zagreb","unit":"celsius"}}""";
        return $$"""{"tool_calls":[{{call}},{{call}}]}""";
    }

    private static async Task ShouldBeCancelledWith(
        Func<Task> run,
        CancellationToken token,
        Exception thrown)
    {
        var cancelled = (await run.Should().ThrowAsync<OperationCanceledException>()).Which;
        cancelled.CancellationToken.Should().Be(token);
        cancelled.InnerException.Should().BeSameAs(thrown);
    }

    public enum CancellationBoundary
    {
        InferAsync,
        GetAsyncEnumerator,
        MoveNextAsync,
        DisposeAsync,
    }

    private sealed class CancelingAsyncEnumerable(
        CancellationTokenSource cancellation,
        CancellationBoundary boundary)
        : IAsyncEnumerable<string>, IAsyncEnumerator<string>
    {
        private int _moveCount;

        internal bool WasDisposed { get; private set; }

        public string Current => """{"text":"done"}""";

        public IAsyncEnumerator<string> GetAsyncEnumerator(
            CancellationToken cancellationToken = default)
        {
            if (boundary == CancellationBoundary.GetAsyncEnumerator)
                cancellation.Cancel();
            return this;
        }

        public ValueTask<bool> MoveNextAsync()
        {
            if (_moveCount++ > 0)
                return ValueTask.FromResult(false);
            if (boundary == CancellationBoundary.MoveNextAsync)
                cancellation.Cancel();
            return ValueTask.FromResult(true);
        }

        public ValueTask DisposeAsync()
        {
            WasDisposed = true;
            if (boundary == CancellationBoundary.DisposeAsync)
                cancellation.Cancel();
            return ValueTask.CompletedTask;
        }
    }
}
