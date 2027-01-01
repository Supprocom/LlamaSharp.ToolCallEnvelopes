namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class ToolEnvelopeRunnerHappyPathTests
{
    [Test]
    public async Task RunAsync_CompletesADirectAnswerWithoutDispatch()
    {
        var original = new[] { ToolMessage.User("Say hello.") };
        var probe = new ManagedRunProbe(new QueueExecutor("""{"text":"Hello."}"""))
        {
            History = original,
        };

        var completed = await probe.CompleteAsync();

        completed.Outcome.Should().BeAssignableTo<ToolEnvelopeOutcome.Final>();
        completed.Outcome.Should().BeOfType<ToolEnvelopeOutcome.AssistantMessage>()
            .Which.Text.Should().Be("Hello.");
        completed.Executions.Should().BeEmpty();
        completed.Conversation.Should().HaveCount(2);
        original.Should().ContainSingle();
        probe.Dispatched.Should().BeEmpty();
    }

    [Test]
    public async Task RunAsync_RequiredToolThenAutoAnswerUsesOneSharedPlan()
    {
        var executor = new QueueExecutor(TestCatalog.WeatherRequest(), """{"text":"It is 22 C."}""");
        var probe = new ManagedRunProbe(executor)
        {
            Dispatch = (_, _) => ValueTask.FromResult("""{"temperature":22}"""),
            Options = new()
            {
                InitialChoice = ToolChoice.Required,
                FollowUpChoice = ToolChoice.Auto,
            },
        };

        var completed = await probe.CompleteAsync();

        completed.Outcome.Should().BeOfType<ToolEnvelopeOutcome.AssistantMessage>()
            .Which.Text.Should().Be("It is 22 C.");
        completed.Executions.Should().ContainSingle();
        completed.Executions[0].Call.Name.Should().Be("get_weather");
        completed.Executions[0].Result.Should().Be("""{"temperature":22}""");
        completed.Conversation.Select(message => message.Role).Should().Equal(
            ToolMessageRole.User,
            ToolMessageRole.Assistant,
            ToolMessageRole.Tool,
            ToolMessageRole.Assistant);
        executor.Turns.Select(turn => turn.Choice).Should().Equal(
            ToolChoice.Required,
            ToolChoice.Auto);
        executor.Turns.Should().OnlyContain(turn => turn.GrammarCacheKey.Length == 64);
        probe.Events[^1].Should().BeOfType<ToolRunEvent.AttemptAccepted>()
            .Which.Outcome.Should().BeOfType<ToolEnvelopeOutcome.AssistantMessage>();
    }

    [Test]
    public async Task RunAsync_NamedThenNoneUsesTheConfiguredFollowUpChoice()
    {
        var executor = new QueueExecutor(
            TestCatalog.ToolRequest("search", """{"query":"Zagreb"}"""),
            """{"text":"Found Zagreb."}""");
        var probe = new ManagedRunProbe(executor)
        {
            Plan = TestCatalog.Plan(tools: [TestCatalog.Weather(), TestCatalog.Search()]),
            Options = new()
            {
                InitialChoice = ToolChoice.Named("search"),
                FollowUpChoice = ToolChoice.None,
            },
        };

        await probe.CompleteAsync();

        executor.Turns.Select(turn => turn.Choice).Should().Equal(
            ToolChoice.Named("search"),
            ToolChoice.None);
        executor.Turns[0].Prompt[0].Content.Should().Contain("tool \"search\"")
            .And.NotContain("tool \"get_weather\"");
    }

    [Test]
    public async Task RunAsync_AllowsMultipleConsecutiveToolTurns()
    {
        var executor = new QueueExecutor(
            TestCatalog.WeatherRequest(),
            TestCatalog.WeatherRequest("Split"),
            """{"text":"Both cities are warm."}""");
        var probe = new ManagedRunProbe(executor) { Options = new() { MaxModelTurns = 3 } };

        var completed = await probe.CompleteAsync();

        completed.Executions.Should().HaveCount(2);
        completed.Executions.Select(execution => execution.TurnIndex).Should().Equal(0, 1);
        probe.Dispatched.Select(City).Should().Equal("Zagreb", "Split");
        executor.Turns.Should().HaveCount(3);
    }

    [Test]
    public async Task RunAsync_RepairsWithinTheSameSemanticTurn()
    {
        var executor = new QueueExecutor(
            """{"text":"not allowed"}""", TestCatalog.WeatherRequest());
        var probe = new ManagedRunProbe(executor)
        {
            Options = new()
            {
                InitialChoice = ToolChoice.Required,
                MaxModelTurns = 1,
                MaxAttemptsPerTurn = 2,
            },
        };

        await probe.FailAsync(ToolRunFailureCode.ModelTurnLimitReached);

        executor.Turns.Should().HaveCount(2);
        executor.Turns.Should().OnlyContain(turn => turn.Choice == ToolChoice.Required);
        executor.Turns[1].Prompt.Should().Contain(message =>
            message.Content.Contains("RETRY_DATA", StringComparison.Ordinal));
        probe.Events.OfType<ToolRunEvent.AttemptRejected>().Should().ContainSingle()
            .Which.TurnIndex.Should().Be(0);
        probe.Events.OfType<ToolRunEvent.AttemptStarted>().Select(update => update.AttemptIndex)
            .Should().Equal(0, 1);
        probe.Events.FindIndex(update => update is ToolRunEvent.AttemptRejected).Should()
            .BeLessThan(probe.Events.FindLastIndex(update => update is ToolRunEvent.AttemptStarted));
    }

    [Test]
    public async Task RunAsync_DispatchesMultipleCallsStrictlySequentially()
    {
        const string calls =
            """
            {"tool_calls":[
              {"name":"get_weather","arguments":{"city":"Zagreb","unit":"celsius"}},
              {"name":"get_weather","arguments":{"city":"Split","unit":"celsius"}}
            ]}
            """;
        var active = 0;
        var maximumActive = 0;
        var probe = new ManagedRunProbe(new QueueExecutor(calls, """{"text":"Done."}"""))
        {
            Plan = TestCatalog.Plan(maxCalls: 2),
            Dispatch = async (_, cancellationToken) =>
            {
                active++;
                maximumActive = Math.Max(maximumActive, active);
                await Task.Delay(5, cancellationToken);
                active--;
                return "{}";
            },
        };

        await probe.CompleteAsync();

        maximumActive.Should().Be(1);
        probe.Dispatched.Select(City).Should().Equal("Zagreb", "Split");
    }

    [Test]
    public async Task RunAsync_CompletesARefusalOnlyWhenThePlanAllowsIt()
    {
        var probe = new ManagedRunProbe(new QueueExecutor("""{"refusal":"Cannot help."}"""))
        {
            Plan = TestCatalog.Plan(allowRefusal: true),
            Options = new() { InitialChoice = ToolChoice.None },
        };

        var completed = await probe.CompleteAsync();

        completed.Outcome.Should().BeOfType<ToolEnvelopeOutcome.Refusal>()
            .Which.Reason.Should().Be("Cannot help.");
        completed.Conversation[^1].Content.Should().Be("""{"refusal":"Cannot help."}""");
    }

    private static string City(ToolCall call) => call.Arguments.GetProperty("city").GetString()!;
}
