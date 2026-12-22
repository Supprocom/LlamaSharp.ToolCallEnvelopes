using FluentAssertions;
using static LlamaSharp.ToolCallEnvelopes.Tests.SafetyTestSupport;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class StrictPatternCheckerTests
{
    // Strict mode may refuse a pattern. One that it accepts must have a
    // checker, so a call that matches it is carried out.
    [TestCase("ab|cd", "cd", 1)]
    [TestCase("a{1000}", "a", 1000)]
    [TestCase("a{10000}", "a", 10000)]
    [TestCase("(?:a{100}){100}", "a", 10000)]
    [TestCase(".{2000}", "x", 2000)]
    [TestCase("[^x]{0,5000}", "y", 5000)]
    public async Task AcceptedPattern_CanCheckACall(string pattern, string piece, int count)
    {
        var schema = """{"type":"object","properties":{"v":{"type":"string","pattern":"P"}},"required":["v"]}"""
            .Replace("P", pattern, StringComparison.Ordinal);
        var tool = Tool(schema, "a");
        if (!ToolDefinitionValidator.Validate(
                [tool],
                new ToolDefinitionValidationOptions { RejectUnsupportedJsonSchemaKeywords = true }).Success)
        {
            return;
        }

        var value = piece == "cd" ? piece : new string(piece[0], count);
        var dispatched = 0;
        var result = await LlamaSharpToolCallRunner.TryRunAsync(
            new ScriptedExecutor(Calls(("a", "{\"v\":\"" + value + "\"}")), """{"text":"done"}"""),
            [],
            [tool],
            (_, _) => { dispatched++; return Task.FromResult("ok"); });

        result.Success.Should().BeTrue();
        dispatched.Should().Be(1);
    }
}
