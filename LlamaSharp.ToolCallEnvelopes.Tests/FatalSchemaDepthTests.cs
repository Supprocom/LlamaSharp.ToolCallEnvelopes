using System.Text;
using FluentAssertions;
using static LlamaSharp.ToolCallEnvelopes.Tests.SafetyTestSupport;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

/// <summary>
/// Without the stack checks these end the test process. Run them one at a
/// time. Each uses a 512 KB thread and 20,000 levels.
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
