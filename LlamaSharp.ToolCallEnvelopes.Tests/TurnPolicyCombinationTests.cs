using System.Text.Json;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class TurnPolicyCombinationTests
{
    public static IEnumerable<TestCaseData> EveryLegalTurnPolicy =>
        from toolCount in new[] { 0, 1, 2 }
        from allowRefusal in new[] { false, true }
        from maxCalls in new[] { 1, 3 }
        from choice in LegalChoices(toolCount)
        select new TestCaseData(toolCount, allowRefusal, maxCalls, choice);

    [TestCaseSource(nameof(EveryLegalTurnPolicy))]
    public void EveryLegalTurnPolicy_EnforcesEveryResponseBranch(
        int toolCount,
        bool allowRefusal,
        int maxCalls,
        ToolChoice choice)
    {
        ToolDefinition[] catalog = [TestCatalog.Weather(), TestCatalog.Search()];
        var tools = catalog[..toolCount];
        var plan = TestCatalog.Plan(
            allowRefusal: allowRefusal,
            maxCalls: maxCalls,
            tools: tools);
        var turn = plan.CreateTurn("Policy.", [], choice);
        var allowsFinal = choice.Kind is ToolChoiceKind.Auto or ToolChoiceKind.None;
        var allowsCalls = toolCount > 0 && choice.Kind != ToolChoiceKind.None;

        AssertBranch(
            turn,
            """{"text":"done"}""",
            allowsFinal,
            ToolEnvelopeErrorCode.ToolCallsRequired);
        AssertBranch(
            turn,
            """{"refusal":"declined"}""",
            allowRefusal && allowsFinal,
            ToolEnvelopeErrorCode.RefusalNotAllowed);

        foreach (var tool in tools)
        {
            var output = TestCatalog.ToolRequest(tool.Name, ArgumentsFor(tool.Name));
            var matchingNamedChoice = choice.Kind != ToolChoiceKind.Named
                                      || choice.ToolName == tool.Name;
            var expectedError = !allowsCalls
                ? ToolEnvelopeErrorCode.ToolCallsNotAllowed
                : ToolEnvelopeErrorCode.WrongTool;
            AssertBranch(turn, output, allowsCalls && matchingNamedChoice, expectedError);
        }

        if (allowsCalls)
        {
            var selectedName = choice.Kind == ToolChoiceKind.Named
                ? choice.ToolName!
                : tools[0].Name;
            var exactLimit = ToolRequestBatch(selectedName, maxCalls);
            var overLimit = ToolRequestBatch(selectedName, maxCalls + 1);

            turn.Parse(exactLimit).Should().BeOfType<ToolEnvelopeOutcome.ToolRequest>()
                .Which.Calls.Should().HaveCount(maxCalls);
            turn.TryParse(overLimit, out _, out var error).Should().BeFalse();
            error!.Code.Should().Be(ToolEnvelopeErrorCode.TooManyToolCalls);
        }

        turn.Choice.Should().Be(choice);
        turn.Grammar.Should().NotBeNullOrWhiteSpace();
        turn.GrammarCacheKey.Should().MatchRegex("^[0-9A-F]{64}$");
    }

    private static void AssertBranch(
        ToolEnvelopeTurn turn,
        string output,
        bool shouldSucceed,
        ToolEnvelopeErrorCode expectedError)
    {
        var succeeded = turn.TryParse(output, out var outcome, out var error);

        succeeded.Should().Be(shouldSucceed, $"choice {turn.Choice} parsing {output}");
        if (shouldSucceed)
        {
            outcome.Should().NotBeNull();
            error.Should().BeNull();
        }
        else
        {
            outcome.Should().BeNull();
            error!.Code.Should().Be(expectedError);
        }
    }

    private static ToolChoice[] LegalChoices(int toolCount)
    {
        ToolChoice[] choices =
        [
            ToolChoice.Auto,
            ToolChoice.None,
            ToolChoice.Required,
            ToolChoice.Named("get_weather"),
            ToolChoice.Named("search"),
        ];
        return choices[..(toolCount == 0 ? 2 : toolCount + 3)];
    }

    private static string ToolRequestBatch(string name, int count) =>
        "{\"tool_calls\":["
        + string.Join(
            ",",
            Enumerable.Range(0, count).Select(_ =>
                $"{{\"name\":{JsonSerializer.Serialize(name)},\"arguments\":"
                + ArgumentsFor(name)
                + "}"))
        + "]}";

    private static string ArgumentsFor(string name) => name switch
    {
        "get_weather" => """{"city":"Zagreb","unit":"celsius"}""",
        "search" => """{"query":"Zagreb"}""",
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };
}
