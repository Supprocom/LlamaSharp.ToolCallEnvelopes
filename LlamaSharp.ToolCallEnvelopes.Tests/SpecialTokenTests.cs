using System.Text.Json;
using FluentAssertions;
using static LlamaSharp.ToolCallEnvelopes.Tests.SafetyTestSupport;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class SpecialTokenTests
{
    private const string Token = "[INST]";
    private const string Escaped = "\\u005BINST]";

    private static ToolPromptHistory Build(
        IReadOnlyList<string> tokens,
        ToolDefinition tool,
        ToolEnvelopeMode mode = ToolEnvelopeMode.Inferred,
        params ToolAwareMessage[] messages) =>
        LlamaSharpToolPromptBuilder.Build(
            null,
            messages,
            [tool],
            new ToolPromptOptions { EnvelopeMode = mode, SpecialTokens = tokens });

    private static ToolDefinition PlainTool() => Tool("""{"type":"object"}""");

    [Test]
    public void ToolText_IsEscaped_AndOtherBracketsStay()
    {
        var tool = new ToolDefinition(
            Token,
            "Says [INST] and [INFO]",
            Json("""{"type":"object","properties":{"[INST]":{"type":"[INST]","description":"[INST] [INFO]"}}}"""));

        var system = Build([Token], tool).Messages[0].Content;

        system.Should().NotContain(Token);
        system.Should().Contain("### " + Escaped);
        system.Should().Contain("Says " + Escaped + " and [INFO]");
        system.Should().Contain($"`{Escaped}` ({Escaped}, optional): {Escaped} [INFO]");
    }

    [TestCase(ToolEnvelopeMode.Inferred)]
    [TestCase(ToolEnvelopeMode.StrictDeclared)]
    public void HistoryJson_IsEscaped_AndReadsBackEqual(ToolEnvelopeMode mode)
    {
        // A backslash, an escaped letter and a line break before a token.
        const string text = "\\[INST] \u00e9[INST] \n[INST] \"[INST]\" [INFO]";
        var arguments = JsonSerializer.Serialize(new Dictionary<string, string> { [Token] = text });
        var history = Build(
            [Token],
            PlainTool(),
            mode,
            ToolAwareMessage.Assistant(text),
            ToolAwareMessage.AssistantWithToolCalls([new ToolCall(Token, Token, arguments)]),
            ToolAwareMessage.ToolResult(Token, text)).Messages;

        foreach (var message in history.Skip(1))
        {
            message.Content.Should().NotContain(Token);
            message.Content.Should().Contain(Escaped);
        }

        Json(history[1].Content).GetProperty("text").GetString().Should().Be(text);
        var calls = Json(history[2].Content)
            .GetProperty(mode == ToolEnvelopeMode.Inferred ? "tool_calls" : "calls");
        calls[0].GetProperty("id").GetString().Should().Be(Token);
        calls[0].GetProperty("name").GetString().Should().Be(Token);
        calls[0].GetProperty(mode == ToolEnvelopeMode.Inferred ? "arguments" : "args")
            .GetProperty(Token).GetString().Should().Be(text);
        var result = Json(history[3].Content).GetProperty("tool_result");
        result.GetProperty("id").GetString().Should().Be(Token);
        result.GetProperty("content").GetString().Should().Be(text);
    }

    [Test]
    public void OverlappingTokens_AreBothBroken()
    {
        var tool = new ToolDefinition("t", "xABCx", Json("""{"type":"object"}"""));

        var history = Build(["AB", "BC"], tool, messages: [ToolAwareMessage.ToolResult("c", "xABCx")]).Messages;

        history[0].Content.Should().Contain("x\\u0041\\u0042Cx");
        history[1].Content.Should().Contain("x\\u0041\\u0042Cx");
        Json(history[1].Content).GetProperty("tool_result").GetProperty("content").GetString()
            .Should().Be("xABCx");
    }

    [Test]
    public void TokenStartingWithASurrogatePair_HasBothHalvesEscaped()
    {
        var tool = new ToolDefinition("t", "a\ud83d\ude00|b", Json("""{"type":"object"}"""));

        var system = Build(["\ud83d\ude00|"], tool).Messages[0].Content;

        system.Should().Contain("a\\uD83D\\uDE00|b");
    }

    [Test]
    public void ApplicationPromptAndUserMessages_AreNotChanged()
    {
        var history = LlamaSharpToolPromptBuilder.Build(
            Token,
            [ToolAwareMessage.System(Token), ToolAwareMessage.User(Token)],
            [],
            new ToolPromptOptions { SpecialTokens = [Token] }).Messages;

        history[0].Content.Should().StartWith(Token);
        history[1].Content.Should().Be(Token);
        history[2].Content.Should().Be(Token);
    }

    [Test]
    public void EmptyList_GivesTheSameTextAsBefore()
    {
        var tool = new ToolDefinition("t", "Says [INST]", Json("""{"type":"object"}"""));

        foreach (var tokens in new IReadOnlyList<string>[] { [], [string.Empty] })
        {
            var history = Build(tokens, tool, messages: [ToolAwareMessage.ToolResult("c", Token)]).Messages;

            history[0].Content.Should().Contain("Says [INST]");
            history[1].Content.Should().Be("""{"tool_result":{"id":"c","content":"[INST]"}}""");
        }
    }

    [Test]
    public async Task Runner_PassesTheListToEveryPrompt()
    {
        var executor = new ScriptedExecutor(Calls(("t", "{}")), """{"text":"done"}""");

        await LlamaSharpToolCallRunner.RunAsync(
            executor,
            [],
            [new ToolDefinition("t", "Says [INST]", Json("""{"type":"object"}"""))],
            (_, _) => Task.FromResult(Token),
            new LlamaSharpToolRunOptions { SpecialTokens = [Token] });

        executor.Prompts.Should().HaveCount(2);
        executor.Prompts.SelectMany(prompt => prompt.Messages)
            .Should().OnlyContain(message => !message.Content.Contains(Token, StringComparison.Ordinal));
        executor.Prompts[1].Messages.Should().Contain(message =>
            message.Content.Contains("tool_result", StringComparison.Ordinal)
            && message.Content.Contains(Escaped, StringComparison.Ordinal));
    }

    [Test]
    public async Task Runner_RepairRequestQuotingTheReply_IsEscaped()
    {
        var executor = new ScriptedExecutor(Calls((Token, "{}")), """{"text":"done"}""");

        await LlamaSharpToolCallRunner.RunAsync(
            executor,
            [],
            [PlainTool()],
            (_, _) => Task.FromResult("unused"),
            new LlamaSharpToolRunOptions
            {
                SpecialTokens = [Token],
                RepairInvalidEnvelope = true,
                MaxRepairAttempts = 1,
            });

        var repair = executor.Prompts[1].Messages[^1].Content;
        repair.Should().Contain("UnknownTool").And.Contain(Escaped).And.NotContain(Token);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task NullListOrEntry_Throws(bool nullList)
    {
        IReadOnlyList<string> tokens = nullList ? null! : [null!];

        var build = () => Build(tokens, PlainTool());
        var run = () => LlamaSharpToolCallRunner.TryRunAsync(
            new ScriptedExecutor("""{"text":"x"}"""),
            [],
            [],
            (_, _) => Task.FromResult("unused"),
            new LlamaSharpToolRunOptions { SpecialTokens = tokens });

        build.Should().Throw<ArgumentException>();
        await run.Should().ThrowAsync<ArgumentException>();
    }
}
