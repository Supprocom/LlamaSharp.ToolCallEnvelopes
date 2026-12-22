using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class SpecialTokenTests
{
    private const string PairToken = "\ud83d\ude00x";

    private static readonly string[] Tokens = ["[INST]", "[/INST]", "<|im_end|>", "\u2581x"];

    private const string Schema =
        """
        {
          "type": "object",
          "properties": {
            "p[INST]": { "type": "string", "description": "Say [INST], not [INFO] or [" },
            "c": { "type": "string", "const": "[/INST]" },
            "e": { "type": "string", "enum": ["<|im_end|>", "▁x", "[INFO]"] }
          },
          "required": ["p[INST]", "c", "e"],
          "additionalProperties": false
        }
        """;

    [Test]
    public void QuotedData_HoldsNoTokenAndKeepsItsValues()
    {
        var tool = ToolDefinition.Parse("t", "Handles [INST] and <|im_end|>.", Schema);
        var plan = Plan(Tokens, tool);
        var plain = Plan([], tool);
        using var arguments = JsonDocument.Parse(
            """{"p[INST]":"a [INST] [INFO] [","c":"[/INST]","e":"▁x"}""");
        var call = plan.CreateCall(0, "t", arguments.RootElement);
        ToolMessage[] history =
        [
            ToolMessage.User("Keep [INST] as typed."),
            ToolMessage.AssistantCalls([call]),
            ToolMessage.ToolResult(call, "[INST][/INST]<|im_end|>▁x [INFO] ["),
            ToolMessage.Assistant("[/INST] [INFO]"),
        ];

        var prompt = plan.CreateTurn("Policy.", history).Prompt;

        var system = prompt[0].Content;
        system.Should().NotContainAny(Tokens).And.Contain("[INFO]");
        QuotedStrings(system).Should().Equal(
            QuotedStrings(plain.CreateTurn("Policy.", history).Prompt[0].Content));
        prompt[1].Should().BeSameAs(history[0]);
        for (var index = 1; index < history.Length; index++)
        {
            var content = prompt[index + 1].Content;
            content.Should().NotContainAny(Tokens);
            SameJson(content, history[index].Content);
            prompt[index + 1].Role.Should().Be(history[index].Role);
            prompt[index + 1].Calls.Should().Equal(history[index].Calls);
            prompt[index + 1].AnsweredCall.Should().BeSameAs(history[index].AnsweredCall);
        }

        prompt[3].Content.Should().Contain("[INFO] [");
    }

    [TestCase("a\\[INST]")]
    [TestCase("\"[INST]")]
    [TestCase("é[INST]")]
    [TestCase("\n[INST]")]
    [TestCase("[INST[INST]")]
    [TestCase("u00E9 é")]
    public void AToolResult_KeepsItsValueAroundEscapes(string result)
    {
        string[] tokens = ["[INST]", "[INST[", "00E9"];
        var plan = Plan(tokens, TestCatalog.Weather());
        var call = plan.CreateCall(0, "get_weather", TestCatalog.Json("{\"city\":\"Split\",\"unit\":\"celsius\"}"));
        var message = ToolMessage.ToolResult(call, result);

        var content = plan.CreateTurn(
            "Policy.",
            [ToolMessage.AssistantCalls([call]), message]).Prompt[^1].Content;

        content.Should().NotContain("[INST]").And.NotContain("[INST[");
        SameJson(content, message.Content);
    }

    [Test]
    public void ATokenThatStartsWithASurrogatePair_IsEscapedInBothHalves()
    {
        var tool = ToolDefinition.Parse(
            "pair",
            "Takes one value.",
            "{\"type\":\"object\",\"properties\":{\"v\":{\"type\":\"string\",\"enum\":[\""
            + PairToken + "\"]}},\"additionalProperties\":false}");
        var plan = Plan([PairToken], tool);

        var system = plan.CreateTurn("Policy.", [ToolMessage.User("Request.")]).Prompt[0].Content;

        system.Should().NotContain(PairToken).And.Contain("\\uD83D\\uDE00x");
        QuotedStrings(system).Should().Contain(PairToken);
    }

    [TestCase("{\"text\":\"[INST] <|im_end|>\",\"extra\":1}")]
    [TestCase("{\"[INST]\":1}")]
    public async Task TheRepairTurn_HoldsNoToken(string rejected)
    {
        var executor = new QueueExecutor(rejected, "{\"text\":\"done\"}");

        var result = await ToolEnvelopeRunner.RunAsync(
            executor,
            Plan(Tokens, TestCatalog.Weather()),
            "Answer.",
            [ToolMessage.User("Hello")],
            (_, _) => ValueTask.FromResult("{}"));

        result.Should().BeOfType<ToolRunResult.Completed>();
        var prompt = executor.Turns[1].Prompt;
        foreach (var message in prompt)
            message.Content.Should().NotContainAny(Tokens);
        prompt.Should().Contain(message => message.Content.Contains("\\u005BINST]"));
    }

    [TestCase("[INST] x")]
    [TestCase("{\"[INST]\":1}")]
    public async Task RepairMessagesUsedInAnotherPlan_HoldNoTokenOfThatPlan(string rejected)
    {
        var executor = new QueueExecutor(rejected, "{\"text\":\"done\"}");
        await ToolEnvelopeRunner.RunAsync(
            executor,
            Plan([], TestCatalog.Weather()),
            "Answer.",
            [ToolMessage.User("Hello")],
            (_, _) => ValueTask.FromResult("{}"));
        var history = executor.Turns[1].Prompt
            .Where(message => message.Role != ToolMessageRole.System)
            .ToArray();

        var prompt = Plan(Tokens, TestCatalog.Weather()).CreateTurn("Answer.", history).Prompt;

        foreach (var message in prompt)
            message.Content.Should().NotContainAny(Tokens);
        prompt[1].Should().BeSameAs(history[0]);
    }

    [TestCase("Result x", "x\"}")]
    [TestCase("Result x", "x\"}}")]
    public void ATokenThatRunsFromAValueIntoTheTextAfterIt_IsEscaped(string result, string token)
    {
        var plan = Plan([token], TestCatalog.Weather());
        var call = plan.CreateCall(
            0, "get_weather", TestCatalog.Json("{\"city\":\"Split\",\"unit\":\"celsius\"}"));

        var content = plan.CreateTurn(
            "Policy.",
            [ToolMessage.AssistantCalls([call]), ToolMessage.ToolResult(call, result)])
            .Prompt[^1].Content;

        content.Should().NotContain(token);
    }

    [Test]
    public async Task ATokenInEveryKindOfInput_IsNowhereInTheTurnOrItsRepair()
    {
        string[] tokens = [.. Tokens, "_INST_"];
        var tool = ToolDefinition.Parse("x_INST_", "Handles [INST] and <|im_end|>.", Schema);
        var plan = Plan(tokens, tool);
        var call = plan.CreateCall(
            0,
            tool.Name,
            TestCatalog.Json("""{"p[INST]":"[INST]","c":"[/INST]","e":"<|im_end|>"}"""));
        var executor = new QueueExecutor("{\"[INST]\":1}", "{\"text\":\"done\"}");

        await ToolEnvelopeRunner.RunAsync(
            executor,
            plan,
            "Answer.",
            [
                ToolMessage.User("Hello"),
                ToolMessage.AssistantCalls([call]),
                ToolMessage.ToolResult(call, "[INST] <|im_end|>"),
                ToolMessage.Assistant("[/INST]"),
            ],
            (_, _) => ValueTask.FromResult("{}"));

        var prompt = executor.Turns[1].Prompt;
        prompt.Should().HaveCount(7);
        foreach (var message in prompt)
            message.Content.Should().NotContainAny(tokens);
    }

    [Test]
    public async Task ATokenThatRunsFromThePointerIntoTheNextLine_IsEscaped()
    {
        const string token = "x\nmessage=";

        var retry = await RetryData([token]);

        retry.Should().NotContain(token).And.Contain("json_pointer=/a\\u0078\nmessage=");
    }

    [Test]
    public async Task ATokenThatRunsFromTheMessageIntoTheNextLine_IsEscaped()
    {
        var plain = await RetryData([]);
        var end = plain.IndexOf("\"\nEND_RETRY_DATA", StringComparison.Ordinal);
        var token = plain.Substring(end - 1, "x\"\nEND".Length);

        var retry = await RetryData([token]);

        retry.Should().NotContain(token);
    }

    private static async Task<string> RetryData(string[] tokens)
    {
        var executor = new QueueExecutor("{\"ax\":1}", "{\"text\":\"done\"}");
        await ToolEnvelopeRunner.RunAsync(
            executor,
            Plan(tokens, TestCatalog.Weather()),
            "Answer.",
            [ToolMessage.User("Hello")],
            (_, _) => ValueTask.FromResult("{}"));
        return executor.Turns[1].Prompt[^1].Content;
    }

    [Test]
    public void AnEmptyList_ChangesNothingAndAFilledOneChangesTheFingerprint()
    {
        var tool = TestCatalog.Weather();
        var unset = TestCatalog.Plan(tools: [tool]);
        var empty = Plan([], tool);
        var filled = Plan(Tokens, tool);
        ToolMessage[] history = [ToolMessage.User("[INST]"), ToolMessage.Assistant("[INST]")];

        var prompt = empty.CreateTurn("Policy.", history).Prompt;

        prompt[1].Should().BeSameAs(history[0]);
        prompt[2].Should().BeSameAs(history[1]);
        empty.Metrics.CatalogFingerprint.Should().Be(unset.Metrics.CatalogFingerprint);
        filled.Metrics.CatalogFingerprint.Should().NotBe(unset.Metrics.CatalogFingerprint);
    }

    [Test]
    public void AMessageWithoutAToken_IsKeptAsItIs()
    {
        var message = ToolMessage.Assistant("[INFO]");

        var prompt = Plan(Tokens, TestCatalog.Weather()).CreateTurn("Policy.", [message]).Prompt;

        prompt[1].Should().BeSameAs(message);
    }

    [Test]
    public void ANullListOrEntry_IsAPlanDiagnostic()
    {
        foreach (var tokens in new IReadOnlyList<string>[] { null!, ["[INST]", null!] })
        {
            Action compile = () => Plan(tokens, TestCatalog.Weather());

            compile.Should().Throw<ToolEnvelopePlanException>()
                .Which.Diagnostics.Should().ContainSingle()
                .Which.Code.Should().Be(ToolEnvelopePlanDiagnosticCode.InvalidLimit);
        }
    }

    [Test]
    public void AnEmptyText_IsLeftOut()
    {
        var tool = TestCatalog.Weather();

        var plan = Plan(["", "[INST]"], tool);

        plan.Options.SpecialTokens.Should().Equal("[INST]");
        plan.Metrics.CatalogFingerprint.Should().Be(
            Plan(["[INST]"], tool).Metrics.CatalogFingerprint);
        Plan([""], tool).Metrics.CatalogFingerprint.Should().Be(
            Plan([], tool).Metrics.CatalogFingerprint);
    }

    [Test]
    public void ChangingTheListAfterCompiling_HasNoEffect()
    {
        var tokens = new List<string> { "[INST]" };
        var plan = Plan(tokens, TestCatalog.Weather());
        tokens[0] = "[INFO]";

        var content = plan.CreateTurn("Policy.", [ToolMessage.Assistant("[INST] [INFO]")])
            .Prompt[1].Content;

        content.Should().NotContain("[INST]").And.Contain("[INFO]");
        plan.Options.SpecialTokens.Should().Equal("[INST]");
    }

    private static ToolEnvelopePlan Plan(IReadOnlyList<string> tokens, ToolDefinition tool) =>
        ToolEnvelopePlan.Compile([tool], new ToolEnvelopePlanOptions { SpecialTokens = tokens });

    private static string[] QuotedStrings(string text) =>
        Regex.Matches(text, "\"(?:[^\"\\\\]|\\\\.)*\"")
            .Select(match => JsonSerializer.Deserialize<string>(match.Value) ?? string.Empty)
            .ToArray();

    private static void SameJson(string actual, string expected) =>
        JsonNode.DeepEquals(JsonNode.Parse(actual), JsonNode.Parse(expected))
            .Should().BeTrue(actual);
}
