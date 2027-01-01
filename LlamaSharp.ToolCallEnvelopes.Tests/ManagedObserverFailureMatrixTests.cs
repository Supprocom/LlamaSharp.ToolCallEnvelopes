namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class ManagedObserverFailureMatrixTests
{
    [TestCaseSource(typeof(RunReaching), nameof(RunReaching.EventTypes))]
    public async Task ObserverFailureAtEveryEvent_StopsAtAnExactCommittedBoundary(Type eventType)
    {
        var setup = RunReaching.Event(eventType);
        var executor = new QueueExecutor(setup.Output);
        var probe = new ManagedRunProbe(executor)
        {
            Plan = setup.Plan,
            Options = new()
            {
                InitialChoice = setup.Choice,
                MaxAttemptsPerTurn = setup.MaxAttempts,
                Observer = (update, _) => update.GetType() == eventType
                    ? throw new TestAdapterException(eventType.Name)
                    : ValueTask.CompletedTask,
            },
        };

        var failed = await probe.FailAsync(ToolRunFailureCode.ObserverFailed);

        failed.Failure.Exception.Should().BeOfType<TestAdapterException>();
        failed.Failure.Message.Should().Contain(eventType.Name)
            .And.Contain("model turn 0, attempt 0")
            .And.Contain("Fix or remove the observer");
        probe.Events[^1].GetType().Should().Be(eventType);

        var dispatchCompleted = eventType == typeof(ToolRunEvent.ToolDispatchCompleted);
        probe.Dispatched.Should().HaveCount(dispatchCompleted ? 1 : 0);
        failed.Executions.Should().HaveCount(dispatchCompleted ? 1 : 0);
        executor.CallCount.Should().Be(eventType == typeof(ToolRunEvent.AttemptStarted) ? 0 : 1);
    }

    // The event matrices here and in CallerCancellationMatrixTests run over this list.
    [Test]
    public void ObserverFailureMatrix_CoversEveryPublicEventType()
    {
        var publicEvents = typeof(ToolRunEvent).GetNestedTypes()
            .Where(type => type.IsNestedPublic)
            .ToArray();

        RunReaching.EventTypes.Should().BeEquivalentTo(publicEvents);
    }
}
