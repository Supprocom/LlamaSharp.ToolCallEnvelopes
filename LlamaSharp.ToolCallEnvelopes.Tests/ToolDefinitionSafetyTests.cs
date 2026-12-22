using FluentAssertions;
using static LlamaSharp.ToolCallEnvelopes.Tests.SafetyTestSupport;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class ToolDefinitionSafetyTests
{
    [TestCase("true")]
    [TestCase("false")]
    public void PromptBuilder_ParameterSchemaThatIsNotAnObject_IsDescribedAsAny(string schema)
    {
        var tool = Tool(
            """{"type":"object","properties":{"x":SCHEMA,"y":{"type":"string","description":"Why"}}}"""
                .Replace("SCHEMA", schema, StringComparison.Ordinal));

        var prompt = LlamaSharpToolPromptBuilder.BuildSystemPrompt(null, [tool]);

        prompt.Should().Contain("`x` (any, optional)");
        prompt.Should().Contain("`y` (string, optional): Why");
    }

    [TestCase("""{"type":"object","properties":{"x":{"type":"string","description":"\ud800"}}}""")]
    [TestCase("""{"type":"object","properties":{"\ud800":{"type":"string"}}}""")]
    [TestCase("""{"type":"object","properties":{"x":{"enum":["\udc00"]}}}""")]
    public async Task SchemaWithInvalidUnicode_IsRefusedEverywhere(string schema)
    {
        var tool = Tool(schema);

        ToolDefinitionValidator.Validate([tool]).Success.Should().BeFalse();
        LlamaSharpJsonSchemaConverter.TryConvert(tool.ParametersSchema, out _, out _).Should().BeFalse();
        var grammar = () => LlamaSharpToolGrammar.Build(ToolChoice.Auto, true, [tool], strict: true);
        grammar.Should().Throw<LlamaSharpToolSchemaException>();
        var prompt = () => LlamaSharpToolPromptBuilder.BuildSystemPrompt(null, [tool]);
        prompt.Should().Throw<ArgumentException>();

        var result = await LlamaSharpToolCallRunner.TryRunAsync(
            new ScriptedExecutor("""{"text":"x"}"""),
            [],
            [tool],
            (_, _) => Task.FromResult("unused"));
        result.Error!.Code.Should().Be("InvalidToolDefinitions");
    }

    [Test]
    public void SchemaWithSurrogatePair_IsKept()
    {
        var tool = Tool("""{"type":"object","properties":{"x":{"type":"string","description":"\ud83d\ude00"}}}""");

        ToolDefinitionValidator.Validate([tool]).Success.Should().BeTrue();
        LlamaSharpToolPromptBuilder.BuildSystemPrompt(null, [tool]).Should().Contain("`x`");
    }

    [TestCase("""{"a":"\ud800"}""")]
    [TestCase("""{"\udc00":1}""")]
    public void PromptHistory_SavedCallWithInvalidUnicode_ThrowsArgumentException(string arguments)
    {
        var message = ToolAwareMessage.AssistantWithToolCalls([new ToolCall("c", "t", arguments)]);

        var act = () => LlamaSharpToolPromptBuilder.FormatAssistantToolCalls(message);

        act.Should().Throw<ArgumentException>();
    }

    [Test]
    public async Task TryRunAsync_ParameterSchemaTrue_RunsTheCall()
    {
        var dispatched = 0;

        var result = await LlamaSharpToolCallRunner.TryRunAsync(
            new ScriptedExecutor(Calls(("t", """{"x":[1]}""")), """{"text":"done"}"""),
            [],
            [Tool("""{"type":"object","properties":{"x":true}}""")],
            (_, _) => { dispatched++; return Task.FromResult("ok"); });

        result.Success.Should().BeTrue();
        dispatched.Should().Be(1);
    }
}
