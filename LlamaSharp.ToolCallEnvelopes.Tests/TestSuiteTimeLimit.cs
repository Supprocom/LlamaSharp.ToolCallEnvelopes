using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

// Ends the whole test process, whatever started it, once the suite has run for too long. A run
// that was only slow prints one line, which the release page repeats.
[SetUpFixture]
public sealed class TestSuiteTimeLimit
{
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan SlowAfter = TimeSpan.FromMinutes(15);
    private static readonly Stopwatch Elapsed = Stopwatch.StartNew();
    private static readonly Timer Watchdog = new(_ => Stop(), null, Limit, Timeout.InfiniteTimeSpan);

#pragma warning disable CA2255 // The limit must hold without any test fixture asking for it.
    [ModuleInitializer]
    internal static void Start() => GC.KeepAlive(Watchdog);
#pragma warning restore CA2255

    [OneTimeTearDown]
    public void SayWhenTheSuiteWasSlow()
    {
        if (Elapsed.Elapsed > SlowAfter)
        {
            TestContext.Error.WriteLine(
                $"SLOW SUITE: {Elapsed.Elapsed.TotalMinutes:F0} minutes, more than "
                + $"{SlowAfter.TotalMinutes}. Make it faster in the next patch that isn't urgent.");
        }
    }

    private static void Stop()
    {
        var message = $"CRITICAL ERROR: the test suite ran longer than {Limit.TotalMinutes} minutes.";
        Console.Error.WriteLine(message);
        Environment.FailFast(message);
    }
}
