using FluentAssertions;
using static LlamaSharp.ToolCallEnvelopes.Tests.SafetyTestSupport;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class RunnerCallLimitTests
{
    [TestCase(null, 50, true)]
    [TestCase(3, 3, true)]
    [TestCase(3, 4, false)]
    [TestCase(1, 2, false)]
    public async Task CallsPerTurn_AreLimitedByTheOption(int? limit, int count, bool allowed)
    {
        var dispatched = 0;
        var reply = Calls(Enumerable.Repeat(("a", "{}"), count).ToArray());

        var result = await LlamaSharpToolCallRunner.TryRunAsync(
            new ScriptedExecutor(reply, """{"text":"done"}"""),
            [],
            [Tool("""{"type":"object"}""", "a")],
            (_, _) => { dispatched++; return Task.FromResult("ok"); },
            new LlamaSharpToolRunOptions { MaxToolCallsPerTurn = limit });

        result.Success.Should().Be(allowed);
        dispatched.Should().Be(allowed ? count : 0);
        if (!allowed)
            result.Error!.Code.Should().Be("TooManyToolCalls");
    }
}
