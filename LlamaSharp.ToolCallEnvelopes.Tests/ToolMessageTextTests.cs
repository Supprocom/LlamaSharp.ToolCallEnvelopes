using System.Text;
using System.Text.Json;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

// Half of a surrogate pair is shown to the model as its six-character code, not as U+FFFD.
[TestFixture]
public sealed class ToolMessageTextTests
{
    private const string City = """{"city":"Zagreb","unit":"celsius"}""";

    private static readonly TestCaseData[] Texts =
    [
        new TestCaseData("ok \ud83d", "ok \\uD83D").SetArgDisplayNames("cut emoji"),
        new TestCaseData("ok \udc00", "ok \\uDC00").SetArgDisplayNames("lone low half"),
        new TestCaseData("ok \ud83d\ude00", "ok \ud83d\ude00").SetArgDisplayNames("whole emoji"),
        new TestCaseData("\ude00\ud83d", "\\uDE00\\uD83D")
            .SetArgDisplayNames("halves in the wrong order"),
        new TestCaseData("\ud800\ud83d\ude00x", "\\uD800\ud83d\ude00x")
            .SetArgDisplayNames("a half before a pair"),
    ];

    [TestCaseSource(nameof(Texts))]
    public void Messages_HoldOrdinaryJsonWithTheVisibleText(string text, string visible)
    {
        var call = TestCatalog.Plan().CreateCall(0, "get_weather", TestCatalog.Json(City));

        using var assistant = JsonDocument.Parse(ToolMessage.Assistant(text).Content);
        using var result = JsonDocument.Parse(ToolMessage.ToolResult(call, text).Content);

        assistant.RootElement.GetProperty("text").GetString().Should().Be(visible);
        result.RootElement.GetProperty("tool_result").GetProperty("content").GetString()
            .Should().Be(visible);
    }

    [TestCaseSource(nameof(Texts))]
    public void AnAssistantMessage_IsAcceptedByTheParser(string text, string visible)
    {
        var turn = TestCatalog.Turn(ToolChoice.Auto);

        turn.Parse(ToolMessage.Assistant(text).Content)
            .Should().BeOfType<ToolEnvelopeOutcome.AssistantMessage>()
            .Which.Text.Should().Be(visible);
    }

    [TestCaseSource(nameof(Texts))]
    public void AHistoryWithBothMessages_MakesAWellFormedPrompt(string text, string visible)
    {
        var plan = TestCatalog.Plan();
        var call = plan.CreateCall(0, "get_weather", TestCatalog.Json(City));
        var user = ToolMessage.User("Weather?");

        var without = plan.CreateTurn("Policy.", [user]);
        var turn = plan.CreateTurn(
            "Policy.",
            [
                user,
                ToolMessage.AssistantCalls([call]),
                ToolMessage.ToolResult(call, text),
                ToolMessage.Assistant(text),
            ]);

        var strict = new UTF8Encoding(false, throwOnInvalidBytes: true);
        foreach (var message in turn.Prompt)
        {
            Action encode = () => strict.GetBytes(message.Content);
            encode.Should().NotThrow();
        }

        turn.GrammarCacheKey.Should().Be(without.GrammarCacheKey);
    }

    [TestCaseSource(nameof(Texts))]
    public async Task ManagedRun_ShowsTheTextAndKeepsTheToolsString(string text, string visible)
    {
        var plan = TestCatalog.Plan();
        var request = TestCatalog.ToolRequest("get_weather", City);
        var executor = new QueueExecutor(
            (_, token) => AsyncSequences.Fragments(token, request),
            // The model repeats the text exactly as it stands in the JSON of its prompt.
            (turn, token) => AsyncSequences.Fragments(token, Repeat(turn)));

        var first = (await Run(executor, plan, [ToolMessage.User("Weather?")], text))
            .Should().BeOfType<ToolRunResult.Completed>().Which;

        SeenResult(executor.Turns[1]).GetString().Should().Be(visible);
        first.Executions[0].Result.Should().Be(text);
        first.Outcome.Should().BeOfType<ToolEnvelopeOutcome.AssistantMessage>()
            .Which.Text.Should().Be(visible);

        var second = await Run(
            new QueueExecutor(request, """{"text":"Again."}"""), plan, first.Conversation, text);

        second.Should().BeOfType<ToolRunResult.Completed>();
    }

    [Test]
    public void TheResultLimit_CountsTheToolsOwnCharacters()
    {
        var plan = TestCatalog.Plan(limits: ToolEnvelopeLimits.Constrained with
        {
            MaxToolResultCharacters = 4,
        });
        var call = plan.CreateCall(0, "get_weather", TestCatalog.Json(City));

        Action turn = () => plan.CreateTurn(
            "Policy.",
            [
                ToolMessage.User("Weather?"),
                ToolMessage.AssistantCalls([call]),
                ToolMessage.ToolResult(call, "ok \ud83d"),
            ]);

        turn.Should().NotThrow();
    }

    private static Task<ToolRunResult> Run(
        QueueExecutor executor,
        ToolEnvelopePlan plan,
        IEnumerable<ToolMessage> history,
        string toolResult) =>
        ToolEnvelopeRunner.RunAsync(
            executor,
            plan,
            "Use the tool.",
            history,
            (_, _) => ValueTask.FromResult(toolResult),
            new ToolRunOptions { InitialChoice = ToolChoice.Required });

    private static JsonElement SeenResult(ToolEnvelopeTurn turn) =>
        TestCatalog.Json(turn.Prompt[^1].Content)
            .GetProperty("tool_result").GetProperty("content");

    private static string Repeat(ToolEnvelopeTurn turn) =>
        "{\"text\":" + SeenResult(turn).GetRawText() + "}";
}
