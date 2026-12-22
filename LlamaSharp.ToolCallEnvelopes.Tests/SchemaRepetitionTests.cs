using FluentAssertions;
using static LlamaSharp.ToolCallEnvelopes.Tests.SafetyTestSupport;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class SchemaRepetitionTests
{
    [SetUp]
    public void ResetCache() => LlamaSharpJsonSchemaConverter.ResetCache();

    // Six patterns of 1900 each load alone; together they pass what one
    // conversion may write.
    [Test]
    public void Repetitions_OverTheBoundTogether_AreRefused()
    {
        var properties = string.Join(
            ",",
            Enumerable.Range(0, 6).Select(i => "\"p" + i + "\":{\"type\":\"string\",\"pattern\":\"" + (char)('a' + i) + "{1900}\"}"));

        Unsupported("{\"type\":\"object\",\"properties\":{" + properties + "}}")
            .Should().Contain(entry => entry.Contains("repetitions", StringComparison.Ordinal));
    }

    // llama.cpp cannot load a grammar with these, and LLamaSharp ends the
    // process when it tries.
    [TestCase("""{"type":"array","maxItems":2000000000}""")]
    [TestCase("""{"type":"array","maxItems":2001}""")]
    [TestCase("""{"type":"array","minItems":1,"maxItems":2001}""")]
    [TestCase("""{"type":"string","pattern":"a{2000}"}""")]
    [TestCase("""{"type":"string","pattern":".{0,10000}"}""")]
    [TestCase("""{"type":"string","pattern":"(?:a{0,100}){0,50}"}""")]
    [TestCase("""{"type":"string","pattern":"(?:)*"}""")]
    [TestCase("""{"type":"string","pattern":"(?:a{0})+"}""")]
    public void RepetitionLlamaCannotLoad_IsRefusedAndNotWritten(string schema)
    {
        Unsupported(schema).Should().NotBeEmpty();

        LlamaSharpJsonSchemaConverter.TryConvert(Json(schema), out var grammar, out _).Should().BeTrue();
        grammar.Should().NotMatchRegex("\\{(\\d*,)?([2-9]\\d{3}|\\d{5,})\\}");
        grammar.Should().NotContain("{0,50}");
    }

    [TestCase("""{"type":"array","maxItems":2000}""")]
    [TestCase("""{"type":"string","pattern":"a{1999}"}""")]
    [TestCase("""{"type":"string","pattern":"(?:a?)+(?:b*)*(?:c|){2,}"}""")]
    [TestCase("""{"type":"object","properties":{"a":{"type":"array","maxItems":1500},"b":{"type":"string","pattern":"a{1999}"}}}""")]
    [TestCase("""{"type":"object","properties":{"a":{"type":"string","maxLength":64},"b":{"type":"string","pattern":"a*b+c?"}}}""")]
    public void Repetitions_WithinTheBound_AreKept(string schema)
    {
        Unsupported(schema).Should().BeEmpty();
    }
}
