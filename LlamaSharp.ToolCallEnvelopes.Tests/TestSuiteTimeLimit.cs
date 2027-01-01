using System.Runtime.CompilerServices;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

// Ends the whole test process, whatever started it, once the suite has run for too long.
internal static class TestSuiteTimeLimit
{
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(30);
    private static readonly Timer Watchdog = new(_ => Stop(), null, Limit, Timeout.InfiniteTimeSpan);

#pragma warning disable CA2255 // The limit must hold without any test fixture asking for it.
    [ModuleInitializer]
    internal static void Start() => GC.KeepAlive(Watchdog);
#pragma warning restore CA2255

    private static void Stop()
    {
        var message = $"CRITICAL ERROR: the test suite ran longer than {Limit.TotalMinutes} minutes.";
        Console.Error.WriteLine(message);
        Environment.FailFast(message);
    }
}
