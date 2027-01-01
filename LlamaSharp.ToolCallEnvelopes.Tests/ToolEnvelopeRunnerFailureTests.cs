using System.Runtime.CompilerServices;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class ToolEnvelopeRunnerFailureTests
{
    public static TestCaseData[] AdapterBypassCases =>
    [
        Bypass("required text", ToolChoice.Required,
            """{"text":"bypass"}""", ToolEnvelopeErrorCode.ToolCallsRequired),
        Bypass("none calls", ToolChoice.None,
            TestCatalog.WeatherRequest(), ToolEnvelopeErrorCode.ToolCallsNotAllowed),
        Bypass("disabled refusal", ToolChoice.Auto,
            """{"refusal":"bypass"}""", ToolEnvelopeErrorCode.RefusalNotAllowed),
        Bypass("wrong named call", ToolChoice.Named("search"),
            TestCatalog.WeatherRequest(), ToolEnvelopeErrorCode.WrongTool,
            TestCatalog.Plan(tools: [TestCatalog.Weather(), TestCatalog.Search()])),
        Bypass("unknown catalog name", ToolChoice.Auto,
            TestCatalog.ToolRequest("delete_everything", "{}"), ToolEnvelopeErrorCode.UnknownTool),
        Bypass("too many calls", ToolChoice.Auto,
            """
            {"tool_calls":[
              {"name":"get_weather","arguments":{"city":"Zagreb","unit":"celsius"}},
              {"name":"get_weather","arguments":{"city":"Split","unit":"celsius"}}
            ]}
            """,
            ToolEnvelopeErrorCode.TooManyToolCalls),
        Bypass("schema-invalid arguments", ToolChoice.Auto,
            TestCatalog.ToolRequest("get_weather", "{}"), ToolEnvelopeErrorCode.SchemaViolation),
        Bypass("excessive output", ToolChoice.Auto,
            new string('x', 31), ToolEnvelopeErrorCode.OutputTooLarge, ShortEnvelopePlan()),
    ];

    [TestCaseSource(nameof(AdapterBypassCases))]
    public async Task RunAsync_NeverDispatchesOutputThatBypassesTheGrammar(
        ToolEnvelopePlan plan,
        ToolChoice choice,
        string output,
        ToolEnvelopeErrorCode expectedError)
    {
        var probe = new ManagedRunProbe(new QueueExecutor(output))
        {
            Plan = plan,
            Options = new() { InitialChoice = choice, MaxModelTurns = 1, MaxAttemptsPerTurn = 1 },
        };

        var failed = await probe.FailAsync(ToolRunFailureCode.InvalidModelOutput);

        failed.Failure.EnvelopeError!.Code.Should().Be(expectedError);
        probe.Dispatched.Should().BeEmpty();
    }

    [Test]
    public async Task RunAsync_ReportsRepairExhaustionWithoutConsumingExtraTurns()
    {
        var executor = new QueueExecutor("not json", """{"text":"still forbidden"}""");
        var probe = new ManagedRunProbe(executor)
        {
            Options = new()
            {
                InitialChoice = ToolChoice.Required,
                MaxModelTurns = 1,
                MaxAttemptsPerTurn = 2,
            },
        };

        var failed = await probe.FailAsync(ToolRunFailureCode.InvalidModelOutput);

        failed.Failure.TurnIndex.Should().Be(0);
        failed.Failure.AttemptIndex.Should().Be(1);
        executor.CallCount.Should().Be(2);
        probe.Events.OfType<ToolRunEvent.AttemptRejected>().Should().HaveCount(2);
        probe.Events[^1].Should().BeOfType<ToolRunEvent.AttemptRejected>();
    }

    [Test]
    public async Task RunAsync_ReportsTheSemanticTurnLimitAfterSuccessfulDispatch()
    {
        var failed = await FailOneTool(
            TestCatalog.Plan(),
            (_, _) => ValueTask.FromResult("{}"),
            ToolRunFailureCode.ModelTurnLimitReached);

        failed.Executions.Should().ContainSingle();
    }

    [Test]
    public async Task RunAsync_RejectsNullOversizedAndThrowingToolResults()
    {
        var plan = TestCatalog.Plan(
            limits: ToolEnvelopeLimits.Constrained with { MaxToolResultCharacters = 5 });

        var nullResult = await FailOneTool(
            plan,
            (_, _) => ValueTask.FromResult<string>(null!),
            ToolRunFailureCode.ToolResultWasNull);
        var largeResult = await FailOneTool(
            plan,
            (_, _) => ValueTask.FromResult("123456"),
            ToolRunFailureCode.ToolResultTooLarge);
        var exceptionResult = await FailOneTool(
            plan,
            (_, _) => throw new TestAdapterException("tool"),
            ToolRunFailureCode.ToolExecutionFailed);
        await FailOneTool(
            plan,
            (_, _) => ValueTask.FromCanceled<string>(new CancellationToken(canceled: true)),
            ToolRunFailureCode.ToolExecutionFailed);

        nullResult.Failure.Message.Should().Contain("returned null")
            .And.Contain("Return an empty string");
        largeResult.Failure.Message.Should().Contain("returned 6 characters")
            .And.Contain("permits at most 5");
        exceptionResult.Failure.Exception.Should().BeOfType<TestAdapterException>();
        exceptionResult.Failure.Message.Should().Contain("TestAdapterException: tool")
            .And.Contain("manual control flow");
    }

    [TestCase("synchronous")]
    [TestCase("get-enumerator")]
    [TestCase("move-next")]
    [TestCase("dispose")]
    public async Task RunAsync_NormalizesEveryExecutorFailureBoundary(string boundary)
    {
        ThrowingAsyncEnumerable? enumerable = null;
        Func<ToolEnvelopeTurn, CancellationToken, IAsyncEnumerable<string>> run = boundary switch
        {
            "synchronous" => (_, _) => throw new TestAdapterException("synchronous"),
            "get-enumerator" => (_, _) => enumerable = new(throwOnGetEnumerator: true),
            "move-next" => (_, _) => enumerable = new(throwOnMoveNext: true),
            "dispose" => (_, _) => enumerable = new("""{"text":"valid"}""", throwOnDispose: true),
            _ => throw new ArgumentOutOfRangeException(nameof(boundary)),
        };

        var failed = await OneAttempt(run).FailAsync(ToolRunFailureCode.InferenceFailed);

        failed.Failure.Exception.Should().BeOfType<TestAdapterException>();
        failed.Failure.Message.Should().Contain($"TestAdapterException: {boundary}")
            .And.Contain("repair the adapter");
        if (enumerable is not null && boundary != "get-enumerator")
            enumerable.WasDisposed.Should().BeTrue();
    }

    [Test]
    public async Task RunAsync_PreservesEnumerationFailureWhenDisposalAlsoFails()
    {
        var enumerable = new ThrowingAsyncEnumerable(throwOnMoveNext: true, throwOnDispose: true);

        var failed = await OneAttempt((_, _) => enumerable)
            .FailAsync(ToolRunFailureCode.InferenceFailed);

        failed.Failure.Exception.Should().BeOfType<TestAdapterException>()
            .Which.Message.Should().Be("move-next");
        failed.Failure.Message.Should().Contain("TestAdapterException: move-next")
            .And.Contain("TestAdapterException: dispose");
        enumerable.WasDisposed.Should().BeTrue();
    }

    [Test]
    public async Task RunAsync_ReportsDisposalFailureAfterEarlyModelRejection()
    {
        var enumerable = new ThrowingAsyncEnumerable(new string('x', 31), throwOnDispose: true);

        var failed = await OneAttempt((_, _) => enumerable, ShortEnvelopePlan())
            .FailAsync(ToolRunFailureCode.InferenceFailed);

        failed.Failure.Exception.Should().BeOfType<TestAdapterException>()
            .Which.Message.Should().Be("dispose");
        enumerable.DisposalSawCancellation.Should().BeTrue();
    }

    // A closing that throws OperationCanceledException only answers the runner's own cancel.
    [TestCase(false)]
    [TestCase(true)]
    public async Task RunAsync_CancelsAndDisposesInferenceAfterEarlyStreamRejection(
        bool closingIsCancelled)
    {
        var enumerable = new ThrowingAsyncEnumerable(
            new string('x', 31),
            disposeFailure: closingIsCancelled ? new OperationCanceledException() : null);

        var failed = await OneAttempt((_, _) => enumerable, ShortEnvelopePlan())
            .FailAsync(ToolRunFailureCode.InvalidModelOutput);

        failed.Failure.EnvelopeError!.Code.Should().Be(ToolEnvelopeErrorCode.OutputTooLarge);
        enumerable.WasDisposed.Should().BeTrue();
        enumerable.DisposalSawCancellation.Should().BeTrue();
    }

    [Test]
    public async Task RunAsync_PreservesObserverFailureWhenDisposalAlsoFails()
    {
        var enumerable = new ThrowingAsyncEnumerable("{\"text\":\"done\"}", throwOnDispose: true);

        var failed = await FailWithAFailingObserver((_, _) => enumerable);

        failed.Failure.Exception.Should().BeOfType<TestAdapterException>()
            .Which.Message.Should().Be("observer-primary");
        failed.Failure.Message.Should().Contain("observer-primary")
            .And.Contain("Closing its stream then also failed (TestAdapterException: dispose).");
        enumerable.WasDisposed.Should().BeTrue();
        enumerable.DisposalSawCancellation.Should().BeTrue();
    }

    [Test]
    public async Task RunAsync_NamesWhatCancellingThrewAfterAnObserverFailure()
    {
        var failed = await FailWithAFailingObserver((_, token) => FailsWhenCancelled(token));

        failed.Failure.Exception.Should().BeOfType<TestAdapterException>()
            .Which.Message.Should().Be("observer-primary");
        failed.Failure.Message.Should().Contain("observer-primary")
            .And.Contain("Cancelling its inference then also failed")
            .And.Contain("cancel-registration");
    }

    [Test]
    public async Task RunAsync_TakesACancelledClosingAfterAnObserverFailureAsTheAnswer()
    {
        var plain = new ThrowingAsyncEnumerable("{\"text\":\"done\"}");
        var cancelled = new ThrowingAsyncEnumerable(
            "{\"text\":\"done\"}",
            disposeFailure: new OperationCanceledException());

        var expected = await FailWithAFailingObserver((_, _) => plain);
        var actual = await FailWithAFailingObserver((_, _) => cancelled);

        actual.Failure.Message.Should().Be(expected.Failure.Message);
        cancelled.DisposalSawCancellation.Should().BeTrue();
    }

    private static Task<ToolRunResult.Failed> FailWithAFailingObserver(
        Func<ToolEnvelopeTurn, CancellationToken, IAsyncEnumerable<string>> run) =>
        new ManagedRunProbe(new QueueExecutor(run))
        {
            Options = new()
            {
                Observer = (update, _) => update is ToolRunEvent.AssistantTextDelta
                    ? throw new TestAdapterException("observer-primary")
                    : ValueTask.CompletedTask,
            },
        }.FailAsync(ToolRunFailureCode.ObserverFailed);

    private static async IAsyncEnumerable<string> FailsWhenCancelled(
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var registration = cancellationToken.Register(
            () => throw new TestAdapterException("cancel-registration"));
        yield return "{\"text\":\"done\"}";
        await Task.Yield();
    }

    [TestCase("null-stream", "InferAsync returned null")]
    [TestCase("null-enumerator", "returned null. Return")]
    public async Task RunAsync_ExplainsEveryNullAsyncStreamContractViolation(
        string boundary,
        string explanation)
    {
        Func<ToolEnvelopeTurn, CancellationToken, IAsyncEnumerable<string>> run = boundary switch
        {
            "null-stream" => (_, _) => null!,
            "null-enumerator" => (_, _) => new NullEnumeratorAsyncEnumerable(),
            _ => throw new ArgumentOutOfRangeException(nameof(boundary)),
        };
        var probe = OneAttempt(run);

        var failed = await probe.FailAsync(ToolRunFailureCode.InferenceFailed);

        failed.Failure.Exception.Should().BeOfType<InvalidOperationException>();
        failed.Failure.Message.Should().Contain(explanation)
            .And.Contain("No call from this attempt was dispatched")
            .And.Contain("repair the adapter");
        probe.Dispatched.Should().BeEmpty();
    }

    [Test]
    public async Task RunAsync_PreservesCallerCancellationDuringInference()
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        var probe = new ManagedRunProbe(
            new QueueExecutor((_, token) => AsyncSequences.WaitForCancellation(token)))
        {
            Observes = false,
            Cancellation = cancellation.Token,
        };

        Func<Task> act = probe.RunAsync;

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Test]
    public async Task RunAsync_PreservesCallerCancellationDuringToolExecution()
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        var probe = new ManagedRunProbe(new QueueExecutor(TestCatalog.WeatherRequest()))
        {
            Dispatch = async (_, token) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return "never";
            },
            Observes = false,
            Cancellation = cancellation.Token,
        };

        Func<Task> act = probe.RunAsync;

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Test]
    public async Task RunAsync_ValidatesAllOptionsBeforeInference()
    {
        var executor = new QueueExecutor("""{"text":"unused"}""");
        Func<Task> Run(ToolRunOptions options) =>
            new ManagedRunProbe(executor) { History = [], Options = options }.RunAsync;

        await Run(new() { FollowUpChoice = ToolChoice.Required })
            .Should().ThrowAsync<ArgumentException>();
        await Run(new() { MaxModelTurns = 0 }).Should().ThrowAsync<ArgumentOutOfRangeException>();
        await Run(new() { MaxAttemptsPerTurn = 0 })
            .Should().ThrowAsync<ArgumentOutOfRangeException>();
        executor.CallCount.Should().Be(0);
    }

    // One run that requires the weather tool and may take no second model turn.
    private static Task<ToolRunResult.Failed> FailOneTool(
        ToolEnvelopePlan plan,
        ToolDispatcher dispatch,
        ToolRunFailureCode code) =>
        new ManagedRunProbe(new QueueExecutor(TestCatalog.WeatherRequest()))
        {
            Plan = plan,
            Dispatch = dispatch,
            Options = new() { InitialChoice = ToolChoice.Required, MaxModelTurns = 1 },
        }.FailAsync(code);

    private static ManagedRunProbe OneAttempt(
        Func<ToolEnvelopeTurn, CancellationToken, IAsyncEnumerable<string>> run,
        ToolEnvelopePlan? plan = null) =>
        new(new QueueExecutor(run))
        {
            Plan = plan ?? TestCatalog.Plan(),
            Options = new() { MaxAttemptsPerTurn = 1 },
            Observes = false,
        };

    private static ToolEnvelopePlan ShortEnvelopePlan() => TestCatalog.Plan(
        limits: ToolEnvelopeLimits.Constrained with { MaxEnvelopeCharacters = 30 });

    private static TestCaseData Bypass(
        string name,
        ToolChoice choice,
        string output,
        ToolEnvelopeErrorCode expectedError,
        ToolEnvelopePlan? plan = null) =>
        new TestCaseData(plan ?? TestCatalog.Plan(), choice, output, expectedError)
            .SetName($"Blocks_{name.Replace(' ', '_')}");
}
