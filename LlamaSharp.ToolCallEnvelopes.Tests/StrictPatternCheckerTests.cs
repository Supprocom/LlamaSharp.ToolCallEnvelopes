using FluentAssertions;
using static LlamaSharp.ToolCallEnvelopes.Tests.SafetyTestSupport;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class StrictPatternCheckerTests
{
    // Strict mode takes these patterns, so a call that matches one is carried
    // out and a call that does not is not. A .NET expression without
    // backtracking refuses most of the larger ones.
    [TestCase("ab|cd", "cd", 1, 0)]
    [TestCase("a{1000}", "a", 1000, 999)]
    [TestCase("a{2000}", "a", 2000, 1999)]
    [TestCase("a{10000}", "a", 10000, 9999)]
    [TestCase("(?:a{100}){100}", "a", 10000, 9999)]
    [TestCase("^.{1,1000}$", "x", 1000, 1001)]
    [TestCase(".{2000}", "x", 2000, 2001)]
    [TestCase("[a-z]{1,4000}", "q", 4000, 4001)]
    [TestCase("[^x]{0,5000}", "y", 5000, 5001)]
    public async Task AcceptedPattern_ChecksACall(string pattern, string piece, int matching, int other)
    {
        var schema = """{"type":"object","properties":{"v":{"type":"string","pattern":"P"}},"required":["v"]}"""
            .Replace("P", pattern, StringComparison.Ordinal);
        var tool = Tool(schema, "a");
        ToolDefinitionValidator.Validate(
                [tool],
                new ToolDefinitionValidationOptions { RejectUnsupportedJsonSchemaKeywords = true })
            .Success.Should().BeTrue();

        (await Dispatches(tool, piece.Length > 1 ? piece : new string(piece[0], matching))).Should().Be(1);
        (await Dispatches(tool, piece.Length > 1 ? "ac" : new string(piece[0], other))).Should().Be(0);
    }

    private static async Task<int> Dispatches(ToolDefinition tool, string value)
    {
        var dispatched = 0;
        await LlamaSharpToolCallRunner.TryRunAsync(
            new ScriptedExecutor(Calls(("a", "{\"v\":\"" + value + "\"}")), """{"text":"done"}"""),
            [],
            [tool],
            (_, _) => { dispatched++; return Task.FromResult("ok"); });
        return dispatched;
    }
}
