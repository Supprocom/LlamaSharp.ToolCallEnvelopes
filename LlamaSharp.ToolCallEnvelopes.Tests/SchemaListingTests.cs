using FluentAssertions;
using static LlamaSharp.ToolCallEnvelopes.Tests.SafetyTestSupport;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class SchemaListingTests
{
    private const string Cut = "/ (more locations were found and are not listed)";

    [Test]
    public void ManyLocationsUnderALongName_AreListedUpToABound()
    {
        // 5,000 locations below a name of 50,000 characters: 250 million
        // characters if every one of them were listed.
        var schema = """{"type":"object","properties":{"NAME":{"anyOf":[BRANCHES]}}}"""
            .Replace("NAME", new string('n', 50_000), StringComparison.Ordinal)
            .Replace("BRANCHES", string.Join(",", Enumerable.Repeat("false", 5_000)), StringComparison.Ordinal);

        var converted = LlamaSharpJsonSchemaConverter.TryConvertFragment(
            Json(schema), "t0-", out _, out _, out var unsupported);

        converted.Should().BeTrue();
        unsupported.Sum(entry => (long)entry.Length).Should().BeLessThan(3L * schema.Length);
        unsupported[^1].Should().Be(Cut);
        var strict = () => LlamaSharpToolGrammar.Build(ToolChoice.Auto, true, [Tool(schema)], strict: true);
        strict.Should().Throw<LlamaSharpToolSchemaException>()
            .Which.UnsupportedKeywords[^1].Should().Be(Cut);
    }

    [Test]
    public void AFewLocations_AreAllListed()
    {
        const string schema = """
            {"type":"object","minProperties":1,
             "properties":{"a":{"type":"string","not":{},"$dynamicRef":"#x"},"b":{"type":"integer","multipleOf":2}}}
            """;

        Unsupported(schema).Should().Equal(
            "//minProperties",
            "//properties/a/$dynamicRef",
            "//properties/a/not",
            "//properties/b/multipleOf");
    }
}
