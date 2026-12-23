using System.Diagnostics;
using FluentAssertions;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class PatternConversionCostTests
{
    // Each level used to copy everything inside it.
    [Test]
    public void DeeplyNestedGroups_AreConvertedInTime()
    {
        const int depth = 12_000;
        var pattern = string.Concat(Enumerable.Repeat("(?:a", depth)) + "a"
            + string.Concat(Enumerable.Repeat("|b)", depth));
        var converted = false;
        var used = TimeSpan.Zero;

        // A stack of its own, so that the depth is not what is tried here.
        var thread = new Thread(
            () =>
            {
                var before = Process.GetCurrentProcess().TotalProcessorTime;
                converted = LlamaSharpRegexToGrammar.TryConvert(pattern, out _);
                used = Process.GetCurrentProcess().TotalProcessorTime - before;
            },
            64 * 1024 * 1024)
        { IsBackground = true };
        thread.Start();

        thread.Join(TimeSpan.FromSeconds(60)).Should().BeTrue();
        converted.Should().BeTrue();
        used.Should().BeLessThan(TimeSpan.FromSeconds(5));
    }

    // .NET takes some of these as one class that goes on past the first ']',
    // and refuses the others. None has a grammar that means what it says.
    [TestCase("[z-a]")]
    [TestCase("[]")]
    [TestCase("[^]")]
    [TestCase("[^][]")]
    [TestCase("[][a]")]
    [TestCase("[[:a:]")]
    public void ClassThatCannotBeWritten_IsRefused(string pattern) =>
        LlamaSharpRegexToGrammar.TryConvert(pattern, out _).Should().BeFalse();

    // llama.cpp ends the process on a grammar with brackets deeper than its
    // stack goes, so such a pattern is not written into one.
    [TestCase(500, true)]
    [TestCase(501, false)]
    public void NestingLlamaCannotLoad_IsNotWritten(int depth, bool written)
    {
        var pattern = new string('(', depth) + "a" + new string(')', depth);
        var schema = """{"type":"object","properties":{"v":{"type":"string","pattern":"P"}}}"""
            .Replace("P", pattern, StringComparison.Ordinal);

        SafetyTestSupport.Unsupported(schema)
            .Any(entry => entry.EndsWith("/pattern", StringComparison.Ordinal))
            .Should().Be(!written);
    }

    // llama.cpp follows optional copies of a part that can match nothing one
    // into the next, and ends the process when the stack runs out.
    [TestCase("(?:){0,500}", true)]
    [TestCase("(?:){0,501}", false)]
    [TestCase("(?:){0,1999}", false)]
    [TestCase("(?:a{0}){0,501}", false)]
    [TestCase("(?:(?:){0,1990})*", false)]
    [TestCase("(?:){999,1999}", false)]
    [TestCase("(?:){1999}", true)]
    [TestCase("a{0,1999}", true)]
    public void EmptyCopiesLlamaCannotLoad_AreNotWritten(string pattern, bool written)
    {
        var schema = """{"type":"object","properties":{"v":{"type":"string","pattern":"P"}}}"""
            .Replace("P", pattern, StringComparison.Ordinal);

        SafetyTestSupport.Unsupported(schema)
            .Any(entry => entry.EndsWith("/pattern", StringComparison.Ordinal))
            .Should().Be(!written);
    }
}
