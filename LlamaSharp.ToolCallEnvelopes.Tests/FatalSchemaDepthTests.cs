using System.Text;
using FluentAssertions;
using static LlamaSharp.ToolCallEnvelopes.Tests.SafetyTestSupport;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

/// <summary>
/// Without the stack checks these end the test process. Run them one at a
/// time. Each uses a 512 KB thread.
/// </summary>
[TestFixture]
public sealed class FatalSchemaDepthTests
{
    private const int Levels = 20_000;
    private const int StackBytes = 512 * 1024;

    [Test]
    public void LongReferenceChain_IsRefused()
    {
        var schema = new StringBuilder("""{"type":"object","properties":{"a":{"$ref":"#/$defs/d0"}},"$defs":{""");
        for (var i = 0; i < Levels; i++)
            schema.Append($"\"d{i}\":{{\"$ref\":\"#/$defs/d{i + 1}\"}},");
        schema.Append($"\"d{Levels}\":{{\"type\":\"string\"}}}}}}");
        var element = Json(schema.ToString());

        var converted = true;
        IReadOnlyList<string> unsupported = [];
        OnSmallStack(() => converted =
            LlamaSharpJsonSchemaConverter.TryConvertFragment(element, "t0-", out _, out _, out unsupported));

        converted.Should().BeFalse();
        unsupported.Should().Contain(entry => entry.Contains("nested too deeply", StringComparison.Ordinal));
    }

    [Test]
    public void DeeplyNestedPattern_IsRefused()
    {
        var pattern = new string('(', Levels) + "a" + new string(')', Levels);

        var converted = true;
        OnSmallStack(() => converted = LlamaSharpRegexToGrammar.TryConvert(pattern, out _));

        converted.Should().BeFalse();
    }

    // What the pattern reader accepts on this stack must also be checkable on
    // it. The deepest such pattern is found first, then a call is made.
    [Test]
    public void DeepestAcceptedPattern_IsCheckedWithoutOverflow()
    {
        static string Nested(int levels) =>
            string.Concat(Enumerable.Repeat("(?:a", levels)) + "a" + string.Concat(Enumerable.Repeat("|b)*", levels));

        var depth = 0;
        var dispatched = 0;
        OnSmallStack(() =>
        {
            var accepted = 0;
            var refused = Levels;
            while (refused - accepted > 1)
            {
                var middle = (accepted + refused) / 2;
                if (LlamaSharpRegexToGrammar.TryConvert(Nested(middle), out _))
                    accepted = middle;
                else
                    refused = middle;
            }

            // The runner reads the pattern a few frames further down, so step
            // back from the edge until the runner takes it too.
            for (depth = accepted; depth > 100; depth -= 10)
            {
                var schema = """{"type":"object","properties":{"v":{"type":"string","pattern":"P"}},"required":["v"]}"""
                    .Replace("P", Nested(depth), StringComparison.Ordinal);
                var result = LlamaSharpToolCallRunner.TryRunAsync(
                        new ScriptedExecutor(Calls(("a", "{\"v\":\"ab\"}")), """{"text":"done"}"""),
                        [],
                        [Tool(schema, "a")],
                        (_, _) => { dispatched++; return Task.FromResult("ok"); })
                    .GetAwaiter()
                    .GetResult();
                if (result.Error?.Code != "InvalidToolDefinitions")
                    break;
            }
        });

        depth.Should().BeGreaterThan(100);
        dispatched.Should().Be(1);
    }

    private static void OnSmallStack(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(
            () =>
            {
                try { action(); }
                catch (Exception ex) { failure = ex; }
            },
            StackBytes);
        thread.Start();
        thread.Join();
        failure.Should().BeNull();
    }
}
