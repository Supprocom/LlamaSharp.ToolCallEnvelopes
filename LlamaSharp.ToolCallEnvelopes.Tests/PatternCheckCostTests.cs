using System.Diagnostics;
using System.Runtime.CompilerServices;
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
        Run("(?:(?:a{0,40}){40})*", 4_000).Should().Be(0);

    // Ordinary patterns that keep many ways open at once.
    [TestCase("(?:[a-z ]{1,39}){1,49}", 1_911)]
    [TestCase("(?:[a-z0-9-]{1,63}\\\\.?)+", 100_000)]
    public void ManyWaysWithinBounds_AreCarriedOut(string pattern, int length) =>
        Run(pattern, length).Should().Be(1);

    // Counted repeats inside each other make new ways all along the text. What
    // no way leads to any more must not be kept for the rest of the check.
    [TestCase("(?:(?:a{1000}){1000})*", 1_000_000, 1, 150)]
    [TestCase("(?:(?:a|aa){600}){600}", 20_000, 0, 500)]
    public void EndedWays_AreNotKept(string pattern, int length, int dispatched, int megabytes)
    {
        var process = Process.GetCurrentProcess();
        GC.Collect();
        process.Refresh();
        var before = process.WorkingSet64;
        var peak = before;

        var run = Task.Run(() => Run(pattern, length, 300));
        while (!run.Wait(TimeSpan.FromMilliseconds(20)))
        {
            process.Refresh();
            peak = Math.Max(peak, process.WorkingSet64);
        }

        run.Result.Should().Be(dispatched);
        (peak - before).Should().BeLessThan(megabytes * 1024L * 1024);
    }

    // Without the cancel this check goes on for minutes, so ending within the
    // limit is the cancel's doing.
    [Test]
    public async Task CancelledCheck_EndsTheRunAsCancelled()
    {
        using var cancellation = new CancellationTokenSource();
        var sinceCancelled = new Stopwatch();
        using var registration = cancellation.Token.Register(sinceCancelled.Start);

        var result = await Task.Run(() => LlamaSharpToolCallRunner.TryRunAsync(
            // Counted from the end of the reply, so that it falls in the check.
            new CancelAfterReply(
                new ScriptedExecutor(Reply(1_000_000), """{"text":"done"}"""),
                cancellation,
                TimeSpan.FromSeconds(3)),
            [],
            [Tool(Schema("(?:(?:a{0,40}){40})*"), "a")],
            (_, _) => Task.FromResult("ok"),
            cancellationToken: cancellation.Token)).WaitAsync(TimeSpan.FromSeconds(120));

        result.Error.Should().NotBeNull();
        result.Error!.Code.Should().Be("ModelCancelled");
        sinceCancelled.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10));
    }

    private sealed class CancelAfterReply(
        ILlamaSharpToolExecutor inner,
        CancellationTokenSource cancellation,
        TimeSpan delay) : ILlamaSharpToolExecutor
    {
        public async IAsyncEnumerable<string> InferAsync(
            ToolPromptHistory prompt,
            string grammar,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await foreach (var piece in inner.InferAsync(prompt, grammar, cancellationToken))
                yield return piece;
            cancellation.CancelAfter(delay);
        }
    }

    private static string Schema(string pattern) =>
        """{"type":"object","properties":{"v":{"type":"string","pattern":"P"}},"required":["v"]}"""
            .Replace("P", pattern, StringComparison.Ordinal);

    private static string Reply(int length) =>
        Calls(("a", "{\"v\":\"" + new string('a', length) + "\"}"));

    private static int Run(string pattern, int length, int seconds = 30)
    {
        var dispatched = 0;

        // Less than the reply's limit, the default, with the envelope around it.
        var run = Task.Run(() => LlamaSharpToolCallRunner.TryRunAsync(
            new ScriptedExecutor(Reply(length), """{"text":"done"}"""),
            [],
            [Tool(Schema(pattern), "a")],
            (_, _) => { dispatched++; return Task.FromResult("ok"); }));

        run.Wait(TimeSpan.FromSeconds(seconds)).Should().BeTrue();
        return dispatched;
    }
}
