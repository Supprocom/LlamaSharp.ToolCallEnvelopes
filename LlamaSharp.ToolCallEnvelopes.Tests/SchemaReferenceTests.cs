using FluentAssertions;
using static LlamaSharp.ToolCallEnvelopes.Tests.SafetyTestSupport;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class SchemaReferenceTests
{
    [TestCase("#/$defs/x", "from-defs")]
    [TestCase("#/definitions/x", "from-definitions")]
    public void Reference_UsesTheTableItNames(string reference, string expected)
    {
        var grammar = Grammar(
            """
            {"type":"object","properties":{"a":{"$ref":"REF"}},
             "$defs":{"x":{"const":"from-defs"}},
             "definitions":{"x":{"const":"from-definitions"}}}
            """.Replace("REF", reference, StringComparison.Ordinal));

        grammar.Should().Contain(expected);
        grammar.Should().NotContain(expected == "from-defs" ? "from-definitions" : "from-defs\\");
    }

    // Both "a b" and "a%20b" exist: the URI fragment %20 means the space.
    [TestCase("#/$defs/a%20b", "space")]
    [TestCase("#/$defs/a%2520b", "percent")]
    [TestCase("#/%24defs/a%20b", "space")]
    [TestCase("#/$defs/a b", "space")]
    [TestCase("#/$defs/c%20d", "written")]
    [TestCase("#/$defs/e%zz", "invalid-escape")]
    [TestCase("#/$defs/f~1g", "slash")]
    [TestCase("#/$defs/f/g", "slash")]
    [TestCase("#/$defs/h~0i", "tilde")]
    [TestCase("#/$defs%2Fa%20b", "space")]
    public void Reference_IsPercentDecodedThenReadAsAPointer(string reference, string expected)
    {
        var schema = """
            {"type":"object","properties":{"v":{"$ref":"REF"}},
             "$defs":{"a b":{"const":"space"},"a%20b":{"const":"percent"},"c%20d":{"const":"written"},
                      "e%zz":{"const":"invalid-escape"},"f/g":{"const":"slash"},"h~i":{"const":"tilde"}}}
            """.Replace("REF", reference, StringComparison.Ordinal);

        Unsupported(schema).Should().BeEmpty();
        Grammar(schema).Should().Contain(expected);
    }

    [TestCase("""{"a":{"$ref":"#/$defs/a"}}""")]
    [TestCase("""{"a":{"$ref":"#/$defs/b"},"b":{"$ref":"#/$defs/a"}}""")]
    [TestCase("""{"a":{"anyOf":[{"type":"string"},{"$ref":"#/$defs/a"}]}}""")]
    [TestCase("""{"a":{"allOf":[{"$ref":"#/$defs/a"}]}}""")]
    [TestCase("""{"a":{"$ref":"#/$defs/%61"}}""")]
    public void Reference_ThatLoopsOnTheSameValue_IsRefused(string definitions)
    {
        var schema = """{"type":"object","properties":{"v":{"$ref":"#/$defs/a"}},"$defs":DEFS}"""
            .Replace("DEFS", definitions, StringComparison.Ordinal);

        Unsupported(schema).Should().Contain(entry => entry.Contains("loops without", StringComparison.Ordinal));
    }

    [TestCase("""{"a":{"type":"object","properties":{"next":{"$ref":"#/$defs/a"}}}}""")]
    [TestCase("""{"a":{"type":"array","items":{"$ref":"#/$defs/a"}}}""")]
    [TestCase("""{"a":{"type":"object","additionalProperties":{"$ref":"#/$defs/a"},"properties":{"k":{"type":"null"}}}}""")]
    [TestCase("""{"a":{"anyOf":[{"$ref":"#/$defs/b"},{"$ref":"#/$defs/c"}]},"b":{"$ref":"#/$defs/c"},"c":{"type":"string"}}""")]
    public void Reference_RecursionThroughAContainer_IsAllowed(string definitions)
    {
        var schema = """{"type":"object","properties":{"v":{"$ref":"#/$defs/a"}},"$defs":DEFS}"""
            .Replace("DEFS", definitions, StringComparison.Ordinal);

        Unsupported(schema).Should().BeEmpty();
    }

    [TestCase("#")]
    [TestCase("#/$defs/%ff")]
    [TestCase("#/$defs/%")]
    [TestCase("#/properties/v")]
    [TestCase("other.json#/$defs/a")]
    public void Reference_ThatFindsNothing_IsRefused(string reference)
    {
        var schema = """{"type":"object","properties":{"v":{"$ref":"REF"}},"$defs":{"a":{"type":"string"}}}"""
            .Replace("REF", reference, StringComparison.Ordinal);

        Unsupported(schema).Should().Contain(entry => entry.Contains("$ref", StringComparison.Ordinal));
    }
}
