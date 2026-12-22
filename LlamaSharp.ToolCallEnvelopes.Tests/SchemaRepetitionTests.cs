using FluentAssertions;
using static LlamaSharp.ToolCallEnvelopes.Tests.SafetyTestSupport;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class SchemaRepetitionTests
{
    [SetUp]
    public void ResetCache() => LlamaSharpJsonSchemaConverter.ResetCache();

    [TestCase("""{"type":"array","maxItems":2000000000}""")]
    [TestCase("""{"type":"array","maxItems":10002}""")]
    [TestCase("""{"type":"array","minItems":1,"maxItems":10002}""")]
    [TestCase("""{"type":"string","pattern":"(?:a{6000})b{6000}"}""")]
    [TestCase("""{"type":"object","properties":{"a":{"type":"array","maxItems":6000},"b":{"type":"string","pattern":"a{6000}"}}}""")]
    [TestCase("""{"type":"object","properties":{"a":{"type":"string","pattern":"a{0,6000}"},"b":{"type":"string","pattern":"b{6000,}"}}}""")]
    public void Repetitions_OverTheBoundTogether_AreRefused(string schema)
    {
        Unsupported(schema).Should().Contain(entry => entry.Contains("repetitions", StringComparison.Ordinal));
    }

    [TestCase("""{"type":"array","maxItems":10001}""")]
    [TestCase("""{"type":"string","pattern":"a{10000}"}""")]
    [TestCase("""{"type":"object","properties":{"a":{"type":"array","maxItems":5000},"b":{"type":"string","pattern":"a{5000}"}}}""")]
    [TestCase("""{"type":"object","properties":{"a":{"type":"string","maxLength":64},"b":{"type":"string","pattern":"a*b+c?"}}}""")]
    public void Repetitions_WithinTheBound_AreKept(string schema)
    {
        Unsupported(schema).Should().BeEmpty();
    }
}
