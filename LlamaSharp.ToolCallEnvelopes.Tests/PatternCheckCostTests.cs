using FluentAssertions;
using static LlamaSharp.ToolCallEnvelopes.Tests.SafetyTestSupport;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class PatternCheckCostTests
{
    // Repeats inside repeats, which a matcher that walks the text again for
    // every place it starts from takes the square or cube of its length for.
    [TestCase("(?:a(?:a*b)?)*", 1_000_000)]
    [TestCase("(?:a(?:(?:a(?:a*b)?)*c)?)*", 2_000)]
    [TestCase("(?:a(?:(?:a(?:(?:a(?:a*b)?)*c)?)*d)?)*", 1_000_000)]
    public void NestedRepeats_AreCheckedInTime(string pattern, int length) =>
        Run(pattern, length).Should().Be(1);

    // llama.cpp loads this one, and the ways of matching it multiply with the
    // text. The check is given up in time and the call is not carried out.
    [Test]
    public void PatternWhoseWaysMultiply_IsGivenUpInTime() =>
        Run("(?:(?:a{0,40}){40})*", 1_000_000).Should().Be(0);

    private static int Run(string pattern, int length)
    {
        var schema = """{"type":"object","properties":{"v":{"type":"string","pattern":"P"}},"required":["v"]}"""
            .Replace("P", pattern, StringComparison.Ordinal);
        var reply = Calls(("a", "{\"v\":\"" + new string('a', length) + "\"}"));
        var dispatched = 0;

        // Less than the reply's limit, the default, with the envelope around it.
        var run = Task.Run(() => LlamaSharpToolCallRunner.TryRunAsync(
            new ScriptedExecutor(reply, """{"text":"done"}"""),
            [],
            [Tool(schema, "a")],
            (_, _) => { dispatched++; return Task.FromResult("ok"); }));

        run.Wait(TimeSpan.FromSeconds(30)).Should().BeTrue();
        return dispatched;
    }
}
