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
}
