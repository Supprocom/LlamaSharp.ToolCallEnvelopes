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
