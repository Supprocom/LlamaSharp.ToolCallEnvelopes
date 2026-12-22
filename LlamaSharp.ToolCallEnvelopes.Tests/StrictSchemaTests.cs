using FluentAssertions;
using static LlamaSharp.ToolCallEnvelopes.Tests.SafetyTestSupport;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

/// <summary>Strict mode refuses what its grammar cannot enforce.</summary>
[TestFixture]
public sealed partial class StrictSchemaTests
{
    [SetUp]
    public void ResetCache() => LlamaSharpJsonSchemaConverter.ResetCache();

    // Keywords the path for the node does not read.
    [TestCase("""{"type":"object","properties":{"a":{"type":"string"}},"anyOf":[{"required":["a"]}]}""")]
    [TestCase("""{"type":"object","oneOf":[{"type":"object"}]}""")]
    [TestCase("""{"$ref":"#/$defs/a","minLength":2,"$defs":{"a":{"type":"string"}}}""")]
    [TestCase("""{"type":"string","$ref":"#/$defs/a","$defs":{"a":{"type":"string"}}}""")]
    [TestCase("""{"const":"a","enum":["a","b"]}""")]
    [TestCase("""{"type":"string","enum":["a",1]}""")]
    [TestCase("""{"type":"integer","const":1.5}""")]
    [TestCase("""{"type":"string","enum":["abc"],"maxLength":2}""")]
    [TestCase("""{"enum":[1],"minimum":2}""")]
    [TestCase("""{"type":"string","anyOf":[{"type":"string"},{"const":"a"}]}""")]
    [TestCase("""{"type":"string","anyOf":[{"type":"integer"}]}""")]
    [TestCase("""{"type":"string","allOf":[{"type":"object"}]}""")]
    [TestCase("""{"anyOf":[]}""")]
    [TestCase("""{"anyOf":"x"}""")]
    [TestCase("""{"type":"object","not":{"required":["a"]}}""")]
    [TestCase("""{"type":"object","dependencies":{"a":["b"]}}""")]
    [TestCase("""{"type":"object","unevaluatedProperties":false}""")]
    [TestCase("""{"type":"object","additionalProperties":{"type":"string"}}""")]
    [TestCase("""{"type":"object","properties":[]}""")]
    [TestCase("""{"type":"object","required":"a"}""")]
    [TestCase("""{"type":"array","contains":{"type":"string"}}""")]
    [TestCase("""{"type":"array","unevaluatedItems":false}""")]
    [TestCase("""{"type":"array","items":"string"}""")]
    [TestCase("""{"type":"string","pattern":5}""")]
    [TestCase("""{"type":["string",5]}""")]
    [TestCase("""{"type":[]}""")]
    [TestCase("""{"type":["string","null"],"$dynamicRef":"#a"}""")]
    public void KeywordThatWouldBeDropped_IsRefused(string schema)
    {
        Unsupported(schema).Should().NotBeEmpty();
    }

    [TestCase("""{"$ref":"#/$defs/a","title":"T","description":"D","x-note":1,"$defs":{"a":{"type":"string"}}}""")]
    [TestCase("""{"type":"string","const":"a","minimum":1}""")]
    [TestCase("""{"type":"string","enum":["a","b"],"default":"a","examples":["a"]}""")]
    [TestCase("""{"type":["string","null"],"enum":["a",null]}""")]
    [TestCase("""{"type":"integer","enum":[1,2.0,3e1]}""")]
    [TestCase("""{"type":"string","anyOf":[{"type":"string","const":"a"},{"type":"string","maxLength":2}]}""")]
    [TestCase("""{"type":"object","allOf":[{"properties":{"a":{"type":"string"}}}]}""")]
    [TestCase("""{"type":"string","items":{"type":"string"},"minimum":1,"properties":{}}""")]
    [TestCase("""{"type":["string","integer"],"maxLength":2}""")]
    [TestCase("""{"type":"object","additionalProperties":{}}""")]
    [TestCase("""{"type":"boolean","minLength":2,"$comment":"c","deprecated":true,"readOnly":true}""")]
    public void KeywordsWithoutEffectOrEnforced_AreKept(string schema)
    {
        Unsupported(schema).Should().BeEmpty();
    }

    [TestCase("""{"type":"string","maxLength":10.5}""")]
    [TestCase("""{"type":"string","maxLength":-1}""")]
    [TestCase("""{"type":"string","minLength":"2"}""")]
    [TestCase("""{"type":"string","maxLength":2147483648}""")]
    [TestCase("""{"type":"string","maxLength":1e400}""")]
    [TestCase("""{"type":"string","minLength":3,"maxLength":2}""")]
    [TestCase("""{"type":"array","minItems":3,"maxItems":2}""")]
    [TestCase("""{"type":"array","maxItems":1.5}""")]
    [TestCase("""{"type":"array","items":[{"type":"string"}],"minItems":2}""")]
    [TestCase("""{"type":"array","items":[{"type":"string"},{"type":"string"}],"maxItems":1}""")]
    [TestCase("""{"type":"number","minimum":0.5}""")]
    [TestCase("""{"type":"integer","minimum":0.5}""")]
    [TestCase("""{"type":"integer","minimum":3000000000,"maximum":3000000001}""")]
    [TestCase("""{"type":"integer","maximum":"5"}""")]
    public void LimitThatCannotBeRead_OrCannotBeMet_IsRefused(string schema)
    {
        Unsupported(schema).Should().NotBeEmpty();
    }

    [TestCase("""{"type":"string","minLength":2.0,"maxLength":10.0}""", "char{2,10}")]
    [TestCase("""{"type":"string","maxLength":1e1}""", "char{0,10}")]
    [TestCase("""{"type":"array","maxItems":3.0}""", "){0,2}")]
    [TestCase("""{"type":"integer","minimum":1,"maximum":3}""", "\"1\" | \"2\" | \"3\"")]
    [TestCase("""{"type":"integer","minimum":1.0,"maximum":3.0}""", "\"1\" | \"2\" | \"3\"")]
    public void WholeNumberLimit_IsEnforced(string schema, string rule)
    {
        Unsupported(schema).Should().BeEmpty();
        Grammar(schema).Should().Contain(rule);
    }

    [TestCase("""{"allOf":[{"properties":{"a":{"type":"string"}}},{"properties":{"a":{"type":"integer"}}}]}""")]
    [TestCase("""{"allOf":[{"properties":{"a":{"type":"string"}},"minProperties":1}]}""")]
    [TestCase("""{"allOf":[{"const":{}}]}""")]
    [TestCase("""{"allOf":[{"type":["string","null"]}]}""")]
    [TestCase("""{"allOf":[{"properties":{"a":{"type":"string"}},"additionalProperties":{"type":"string"}}]}""")]
    [TestCase("""{"allOf":[{"properties":{"a":{"type":"string"}},"additionalProperties":false},{"properties":{"b":{"type":"string"}}}]}""")]
    [TestCase("""{"allOf":[{"additionalProperties":false},{"properties":{"b":{"type":"string"}}}]}""")]
    public void AllOfThatWouldLoseARule_IsRefused(string schema)
    {
        Unsupported(schema).Should().NotBeEmpty();
    }

    [TestCase("""{"allOf":[{"properties":{"a":{"type":"string"}}},{"required":["a"],"properties":{"a":{"type":"string"}}}]}""")]
    [TestCase("""{"allOf":[{"type":"object","properties":{"a":{"type":"string"}},"additionalProperties":false},{"required":["a"]}]}""")]
    [TestCase("""{"allOf":[{"properties":{"a":{"type":"string"}},"additionalProperties":true,"title":"x","maxLength":1}]}""")]
    public void AllOfThatMergesWhole_IsKept(string schema)
    {
        Unsupported(schema).Should().BeEmpty();
    }

    [Test]
    public void AllOfOfClosedEmptyObjects_WritesOnlyTheEmptyObject()
    {
        const string schema = """{"allOf":[{"type":"object","additionalProperties":false}]}""";

        Unsupported(schema).Should().BeEmpty();
        Grammar(schema).Should().Contain("::= \"{\" ws \"}\"");
    }

    [TestCase("""{"type":"object","properties":{"v":{"minLength":1}}}""")]
    [TestCase("""{"type":"object","properties":{"v":{"items":{"type":"string"}}}}""")]
    [TestCase("""{"type":"object","properties":{"v":{"properties":{"a":{"type":"string"}},"maxLength":2}}}""")]
    [TestCase("""{"type":"object","properties":{"v":{"minProperties":1}}}""")]
    public void TypedKeywordWithoutAType_IsRefused(string schema)
    {
        Unsupported(schema).Should().NotBeEmpty();
    }

    [Test]
    public void NestedPropertiesWithoutAType_AreWrittenAsAnObject()
    {
        const string schema =
            """{"type":"object","properties":{"v":{"properties":{"inner":{"type":"integer"}},"required":["inner"]}}}""";

        Unsupported(schema).Should().BeEmpty();
        Grammar(schema).Should().Contain("inner");
    }

    [TestCase("""{"type":"object","properties":{"v":{}}}""")]
    [TestCase("""{"type":"object","properties":{"v":{"description":"anything","x-hint":1}}}""")]
    public void SchemaWithoutRules_StillAllowsAnyValue(string schema)
    {
        Unsupported(schema).Should().BeEmpty();
    }

    [TestCase("""{"type":"string","format":"uuid","pattern":"a+"}""")]
    [TestCase("""{"type":"string","format":"email","maxLength":20}""")]
    [TestCase("""{"type":"string","format":"date","minLength":1}""")]
    [TestCase("""{"type":"string","pattern":"a+","maxLength":3}""")]
    [TestCase("""{"type":"string","pattern":"a+","minLength":2}""")]
    public void TwoStringConstraints_AreRefused(string schema)
    {
        Unsupported(schema).Should().NotBeEmpty();
    }

    [TestCase("""{"type":"string","format":"uuid","minLength":0}""")]
    [TestCase("""{"type":"string","pattern":"a+","minLength":0}""")]
    [TestCase("""{"type":"string","format":"uuid","pattern":""}""")]
    [TestCase("""{"type":"string","minLength":1,"maxLength":3}""")]
    public void OneStringConstraint_IsKept(string schema)
    {
        Unsupported(schema).Should().BeEmpty();
    }

    [TestCase("""{"type":"array","items":false,"minItems":1}""")]
    [TestCase("""{"type":"array","maxItems":0,"minItems":1}""")]
    [TestCase("""{"type":"string","enum":[]}""")]
    [TestCase("""{"type":"object","properties":{"v":{"type":"object","required":["a"]}}}""")]
    [TestCase("""{"type":"object","properties":{"v":{"type":"object","properties":{"b":{"type":"string"}},"required":["a"],"additionalProperties":true}}}""")]
    [TestCase("""{"type":"object","required":["a"]}""")]
    public void EmptyOrUnwritableRule_IsRefused(string schema)
    {
        Unsupported(schema).Should().NotBeEmpty();
    }

    [TestCase("""{"type":"array","maxItems":0}""")]
    [TestCase("""{"type":"array","items":false}""")]
    [TestCase("""{"type":"array","items":{"type":"string"},"maxItems":0}""")]
    [TestCase("""{"type":"array","items":false,"maxItems":5}""")]
    [TestCase("""{"type":"array","items":[],"maxItems":0}""")]
    public void ArrayThatMustBeEmpty_WritesOnlyTheEmptyArray(string schema)
    {
        Unsupported(schema).Should().BeEmpty();
        Grammar(schema).Trim().Should().Be("t0-top-arr ::= \"[\" ws \"]\"");
    }

    [Test]
    public void RequiredNameListedTwice_IsWrittenOnce()
    {
        const string schema = """{"type":"object","properties":{"a":{"type":"string"}},"required":["a","a"]}""";

        Grammar(schema).Should().NotContain("t0-top-kv-a ws \",\" ws t0-top-kv-a");
    }

    [TestCase("""{"$ref":"#/$defs/a","$defs":{"a":{"type":"object","properties":{"x":{"type":"string"}}}}}""")]
    [TestCase("""{"anyOf":[{"type":"object"},{"type":"object","properties":{"x":{"type":"string"}}}]}""")]
    [TestCase("""{"allOf":[{"type":"object","properties":{"x":{"type":"string"}}}]}""")]
    public void ToolRootWithoutAType_IsNotRefusedForTheAddedOne(string schema)
    {
        var act = () => LlamaSharpToolGrammar.Build(ToolChoice.Auto, true, [Tool(schema)], strict: true);

        act.Should().NotThrow();
    }
}
