namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class ManagedRunnerCombinationTests
{
    [Test]
    public async Task EveryManagedOptionCombination_FollowsOneDeterministicPipeline(
        [Values(
            ToolChoiceKind.Auto,
            ToolChoiceKind.None,
            ToolChoiceKind.Required,
            ToolChoiceKind.Named)] ToolChoiceKind initialKind,
        [Values(ToolChoiceKind.Auto, ToolChoiceKind.None)] ToolChoiceKind followUpKind,
        [Values] bool allowRefusal,
        [Values(1, 2)] int maxAttempts,
        [Values(1, 2)] int maxTurns,
        [Values] bool observe)
    {
        var initial = Choice(initialKind);
        var followUp = Choice(followUpKind);
        var requestsTool = initial.Kind is ToolChoiceKind.Required or ToolChoiceKind.Named
                           || initial.Kind == ToolChoiceKind.Auto && maxTurns == 2;
        var reachesFollowUp = requestsTool && maxTurns == 2;
        var semanticTurns = reachesFollowUp ? 2 : 1;
        var outputs = new List<string>();
        AddAttempt(outputs, requestsTool
            ? TestCatalog.WeatherRequest()
            : FinalOutput(allowRefusal), maxAttempts);
        if (reachesFollowUp)
            AddAttempt(outputs, FinalOutput(allowRefusal), maxAttempts);

        var executor = new QueueExecutor(outputs.ToArray());
        var dispatchCount = 0;
        var plan = TestCatalog.Plan(allowRefusal: allowRefusal);
        ToolDispatcher dispatch = (_, _) =>
        {
            dispatchCount++;
            return ValueTask.FromResult("{}");
        };
        var options = new ToolRunOptions
        {
            InitialChoice = initial,
            FollowUpChoice = followUp,
            MaxAttemptsPerTurn = maxAttempts,
            MaxModelTurns = maxTurns,
        };
        var probe = new ManagedRunProbe(executor)
        {
            Plan = plan,
            Dispatch = dispatch,
            Options = options,
        };

        // The probe always has an observer, so the run without one calls the runner itself.
        var result = observe
            ? await probe.RunAsync()
            : await ToolEnvelopeRunner.RunAsync(
                executor, plan, "Policy.", [ToolMessage.User("Request.")], dispatch, options);
        var events = probe.Events;

        if (requestsTool && !reachesFollowUp)
        {
            result.Should().BeOfType<ToolRunResult.Failed>()
                .Which.Failure.Code.Should().Be(ToolRunFailureCode.ModelTurnLimitReached);
        }
        else
        {
            var completed = result.Should().BeOfType<ToolRunResult.Completed>().Which;
            if (allowRefusal)
                completed.Outcome.Should().BeOfType<ToolEnvelopeOutcome.Refusal>();
            else
                completed.Outcome.Should().BeOfType<ToolEnvelopeOutcome.AssistantMessage>();
        }

        result.Executions.Should().HaveCount(requestsTool ? 1 : 0);
        dispatchCount.Should().Be(requestsTool ? 1 : 0);
        executor.CallCount.Should().Be(semanticTurns * maxAttempts);

        var expectedChoices = Enumerable.Repeat(initial, maxAttempts).ToList();
        if (reachesFollowUp)
            expectedChoices.AddRange(Enumerable.Repeat(followUp, maxAttempts));
        executor.Turns.Select(turn => turn.Choice).Should().Equal(expectedChoices);

        if (observe)
        {
            events.OfType<ToolRunEvent.AttemptStarted>()
                .Should().HaveCount(semanticTurns * maxAttempts);
            events.OfType<ToolRunEvent.AttemptRejected>()
                .Should().HaveCount(maxAttempts == 2 ? semanticTurns : 0);
            events.OfType<ToolRunEvent.AttemptAccepted>().Should().HaveCount(semanticTurns);
            events.OfType<ToolRunEvent.ToolDispatchStarted>()
                .Should().HaveCount(requestsTool ? 1 : 0);
            events.OfType<ToolRunEvent.ToolDispatchCompleted>()
                .Should().HaveCount(requestsTool ? 1 : 0);
        }
        else
        {
            events.Should().BeEmpty();
        }
    }

    private static void AddAttempt(List<string> outputs, string validOutput, int maxAttempts)
    {
        if (maxAttempts == 2)
            outputs.Add("not json");
        outputs.Add(validOutput);
    }

    private static string FinalOutput(bool allowRefusal) => allowRefusal
        ? """{"refusal":"declined"}"""
        : """{"text":"done"}""";

    private static ToolChoice Choice(ToolChoiceKind kind) => kind switch
    {
        ToolChoiceKind.Auto => ToolChoice.Auto,
        ToolChoiceKind.None => ToolChoice.None,
        ToolChoiceKind.Required => ToolChoice.Required,
        _ => ToolChoice.Named("get_weather"),
    };
}
