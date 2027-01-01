using static LlamaSharp.ToolCallEnvelopes.Tests.TestCatalog;
using static LlamaSharp.ToolCallEnvelopes.ToolEnvelopePlanDiagnosticCode;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class SchemaCompilationTests
{
    public static IEnumerable<TestCaseData> UnsupportedSchemas =>
    [
        Invalid(
            """{"properties":{},"additionalProperties":false}""",
            InvalidSchema, "/type", "missing type"),
        Invalid(
            """{"type":"array","items":{"type":"string"}}""",
            NonObjectSchema, "/type", "non-object root"),
        Invalid(
            """{"type":"object","properties":{}}""",
            OpenObject, "/additionalProperties", "missing closed-object declaration"),
        Invalid(
            """{"type":"object","properties":{},"additionalProperties":true}""",
            OpenObject, "/additionalProperties", "open object"),
        Invalid(
            Closed("\"x\":{\"type\":\"string\",\"pattern\":\"abc\"}"),
            UnsupportedKeyword, "/properties/x/pattern", "pattern"),
        Invalid(
            Closed("\"x\":{\"type\":\"string\",\"format\":\"date\"}"),
            UnsupportedKeyword, "/properties/x/format", "format"),
        Invalid(
            Closed("\"x\":{\"type\":\"string\",\"allOf\":[]}"),
            UnsupportedKeyword, "/properties/x/allOf", "allOf"),
        Invalid(
            Closed("\"x\":{\"type\":\"string\",\"oneOf\":[]}"),
            UnsupportedKeyword, "/properties/x/oneOf", "oneOf"),
        Invalid(
            Closed("\"x\":{\"type\":\"string\",\"anyOf\":[]}"),
            UnsupportedKeyword, "/properties/x/anyOf", "anyOf"),
        Invalid(
            Closed("\"x\":{\"type\":\"string\",\"not\":{}}"),
            UnsupportedKeyword, "/properties/x/not", "not"),
        Invalid(
            Closed("\"x\":{\"type\":\"integer\",\"exclusiveMinimum\":0}"),
            UnsupportedKeyword, "/properties/x/exclusiveMinimum", "exclusive bound"),
        Invalid(
            Closed("\"x\":{\"type\":\"array\",\"items\":{\"type\":\"string\"},\"uniqueItems\":true}"),
            UnsupportedKeyword, "/properties/x/uniqueItems", "unique items"),
        Invalid(
            Closed("\"x\":{\"type\":\"object\",\"properties\":{},\"additionalProperties\":false,\"const\":{}}"),
            UnsupportedKeyword, "/properties/x/const", "object const"),
        Invalid(
            Closed("\"x\":{\"type\":\"array\",\"items\":{\"type\":\"string\"},\"enum\":[[]]}"),
            UnsupportedKeyword, "/properties/x/enum", "array enum"),
        Invalid(
            """{"$id":"https://example.com/tool","type":"object","properties":{},"additionalProperties":false}""",
            UnsupportedKeyword, "/$id", "root identifier"),
        Invalid(
            Closed("\"x\":{\"$anchor\":\"value\",\"type\":\"string\"}"),
            UnsupportedKeyword, "/properties/x/$anchor", "nested anchor"),
        Invalid(
            Closed(
                "\"x\":{\"$schema\":\"https://json-schema.org/draft/2020-12/schema\","
                + "\"type\":\"string\"}"),
            UnsupportedKeyword, "/properties/x/$schema", "nested dialect"),
        Invalid(
            """{"$schema":"http://json-schema.org/draft-07/schema#","type":"object","properties":{},"additionalProperties":false}""",
            UnsupportedKeyword, "/$schema", "unsupported root dialect"),
        Invalid(
            """{"$schema":2020,"type":"object","properties":{},"additionalProperties":false}""",
            UnsupportedKeyword, "/$schema", "non-string root dialect"),
        Invalid(
            """{"type":"object","properties":{},"required":["missing"],"additionalProperties":false}""",
            InvalidRequiredProperty, "/required", "unknown required property"),
        Invalid(
            """{"type":"object","properties":{"x":{"type":"string"}},"required":["x","x"],"additionalProperties":false}""",
            InvalidRequiredProperty, "/required/1", "duplicate required property"),
        Invalid(
            """{"type":"object","properties":{"x":{"type":"string"}},"required":[1],"additionalProperties":false}""",
            InvalidRequiredProperty, "/required/0", "non-string required property"),
        Invalid(
            """{"type":"object","properties":[],"additionalProperties":false}""",
            InvalidSchema, "/properties", "invalid properties container"),
        Invalid(
            Closed("\"x\":{\"type\":\"array\"}"),
            InvalidSchema, "/properties/x/items", "missing item schema"),
        Invalid(
            Closed("\"x\":{\"type\":\"array\",\"items\":\"string\"}"),
            InvalidSchema, "/properties/x/items", "non-object item schema"),
        Invalid(
            Closed("\"x\":{\"type\":\"string\",\"minLength\":5,\"maxLength\":2}"),
            InvalidConstraint, "/properties/x", "inverted string bounds"),
        Invalid(
            Closed("\"x\":{\"type\":\"array\",\"items\":{\"type\":\"string\"},\"minItems\":5,\"maxItems\":2}"),
            InvalidConstraint, "/properties/x", "inverted array bounds"),
        Invalid(
            Closed("\"x\":{\"type\":\"number\",\"minimum\":5,\"maximum\":2}"),
            InvalidConstraint, "/properties/x", "inverted numeric bounds"),
        Invalid(
            Closed("\"x\":{\"type\":\"string\",\"enum\":[]}"),
            InvalidConstraint, "/properties/x/enum", "empty enum"),
        Invalid(
            Closed("\"x\":{\"type\":\"string\",\"enum\":[1]}"),
            InvalidConstraint, "/properties/x/enum/0", "wrong enum type"),
        Invalid(
            Closed("\"x\":{\"type\":\"integer\",\"const\":1.5}"),
            InvalidConstraint, "/properties/x/const", "wrong const type"),
        Invalid(
            Closed("\"x\":{\"type\":\"string\",\"enum\":[\"a\"],\"const\":\"b\"}"),
            InvalidConstraint, "/properties/x", "const outside enum"),
        Invalid(
            Closed("\"x\":{\"$ref\":\"#/$defs/missing\"}"),
            UnknownReference, "/properties/x/$ref", "unknown reference"),
        Invalid(
            Closed("\"x\":{\"$ref\":\"https://example.com/schema\"}"),
            UnknownReference, "/properties/x/$ref", "external reference"),
        Invalid(
            """
            {
              "type":"object",
              "$defs":{"node":{"type":"object","properties":{"next":{"$ref":"#/$defs/node"}},"additionalProperties":false}},
              "properties":{"node":{"$ref":"#/$defs/node"}},
              "additionalProperties":false
            }
            """,
            CircularReference, "/$defs/node/properties/next/$ref", "recursive reference"),
        Invalid(
            """{"type":"object","type":"object","properties":{},"additionalProperties":false}""",
            DuplicateSchemaProperty, "/type", "duplicate schema keyword"),
        Invalid(
            """{"type":"object","properties":{"x":{"type":"string"},"x":{"type":"string"}},"additionalProperties":false}""",
            DuplicateSchemaProperty, "/properties/x", "duplicate parameter property"),
        Invalid(
            """{"type":"object","definitions":{},"properties":{},"additionalProperties":false}""",
            UnsupportedKeyword, "/definitions", "non-profile definitions keyword"),
        Invalid(
            """{"type":"object","$defs":[],"properties":{},"additionalProperties":false}""",
            InvalidSchema, "/$defs", "non-object definitions container"),
        Invalid(
            """{"type":"object","$defs":{"x":{"type":"string"},"x":{"type":"number"}},"properties":{},"additionalProperties":false}""",
            DuplicateSchemaProperty, "/$defs/x", "duplicate definition name"),
        Invalid(
            """{"type":"object","$defs":{"unused":{"type":"string","pattern":"x"}},"properties":{},"additionalProperties":false}""",
            UnsupportedKeyword, "/$defs/unused/pattern", "unsupported keyword in unused definition"),
        Invalid(
            """{"type":"object","$defs":{"unused":{"$ref":"#/$defs/unused"}},"properties":{},"additionalProperties":false}""",
            CircularReference, "/$defs/unused/$ref", "unused recursive definition"),
        Invalid(
            """
            {
              "type":"object",
              "$defs":{"a~2b":{"type":"string"}},
              "properties":{"x":{"$ref":"#/$defs/a~2b"}},
              "additionalProperties":false
            }
            """,
            UnknownReference, "/properties/x/$ref", "invalid JSON Pointer escape"),
        Invalid(
            Closed("\"a/b~c\":{\"type\":\"string\",\"pattern\":\"x\"}"),
            UnsupportedKeyword, "/properties/a~1b~0c/pattern", "escaped pointer segments"),
    ];

    [Test]
    public void Compile_AcceptsTheExactBoundedProfileAndAcyclicReferences()
    {
        const string schema =
            """
            {
              "$schema":"https://json-schema.org/draft/2020-12/schema",
              "title":"Request",
              "type":"object",
              "$defs":{
                "address":{
                  "type":"object",
                  "properties":{
                    "city":{"type":"string","minLength":1,"maxLength":64},
                    "country":{"type":"string","const":"HR"}
                  },
                  "required":["city","country"],
                  "additionalProperties":false
                },
                "unused":{"type":"string","maxLength":4}
              },
              "properties":{
                "address":{"$ref":"#/$defs/address","description":"Destination."},
                "priority":{"type":"integer","minimum":1,"maximum":5},
                "ratio":{"type":"number","minimum":0,"maximum":1},
                "enabled":{"type":"boolean","enum":[true]},
                "nothing":{"type":"null"},
                "labels":{"type":"array","items":{"type":"string","maxLength":20},"maxItems":3}
              },
              "required":["address","priority"],
              "additionalProperties":false
            }
            """;

        var plan = TestCatalog.Plan(tools: [ToolDefinition.Parse("submit", "Submits data.", schema)]);
        var turn = plan.CreateTurn("Submit valid data.", [], ToolChoice.Required);
        var raw = TestCatalog.ToolRequest(
            "submit",
            """{"address":{"city":"Zagreb","country":"HR"},"priority":3,"ratio":0.5,"enabled":true,"nothing":null,"labels":["a","b"]}""");

        turn.Parse(raw).Should().BeOfType<ToolEnvelopeOutcome.ToolRequest>();
        plan.Metrics.MaximumSchemaDepth.Should().BeGreaterThanOrEqualTo(3);
        turn.Grammar.Should().Contain("t0-schema-").And.NotContain("object-kv");
    }

    [TestCaseSource(nameof(UnsupportedSchemas))]
    public void Compile_RejectsUnsupportedOrAmbiguousSchemas(
        string schema,
        ToolEnvelopePlanDiagnosticCode expectedCode,
        string expectedPointer) =>
        DiagnosticsFor(schema).Should().Contain(diagnostic =>
            diagnostic.Code == expectedCode && diagnostic.JsonPointer == expectedPointer);

    private const string ThreeObjectsDeep =
        """
        {
          "type":"object",
          "properties":{
            "a":{"type":"object","properties":{
              "b":{"type":"object","properties":{
                "c":{"type":"string"}
              },"additionalProperties":false}
            },"additionalProperties":false}
          },
          "additionalProperties":false
        }
        """;

    private const string FourProperties =
        "\"p0\":{\"type\":\"string\"},\"p1\":{\"type\":\"string\"},"
        + "\"p2\":{\"type\":\"string\"},\"p3\":{\"type\":\"string\"}";

    private const string FourValues =
        "\"value\":{\"type\":\"string\",\"enum\":[\"v0\",\"v1\",\"v2\",\"v3\"]}";

    private const string LongValue = "\"value\":{\"type\":\"string\",\"enum\":[\"long\"]}";

    private static readonly ToolEnvelopeLimits Bounded = ToolEnvelopeLimits.Constrained;

    public static IEnumerable<TestCaseData> ExceededBudgets =>
    [
        Budget(ThreeObjectsDeep, Bounded with { MaxSchemaDepth = 3 }, SchemaTooDeep),
        Budget(Closed(FourProperties), Bounded with { MaxPropertiesPerObject = 3 }, TooManyProperties),
        Budget(Closed(FourValues), Bounded with { MaxEnumValues = 3 }, TooManyEnumValues),
        Budget(Closed(LongValue), Bounded with { MaxEnumTextCharacters = 3 }, EnumTextTooLong),
        Budget(Closed(FourProperties), Bounded with { MaxSchemaRules = 3 }, TooManySchemaRules),
    ];

    [TestCaseSource(nameof(ExceededBudgets))]
    public void Compile_RejectsSchemaDepthPropertyEnumTextAndRuleBudgets(
        string schema,
        ToolEnvelopeLimits limits,
        ToolEnvelopePlanDiagnosticCode expectedCode) =>
        DiagnosticsFor(schema, limits).Should().Contain(d => d.Code == expectedCode);

    [Test]
    public void Compile_RejectsDescriptionsThatExceedOrBreakPromptDataLines()
    {
        var tooLong = Closed("\"x\":{\"type\":\"string\",\"description\":\"12345\"}");
        var control = Closed("\"x\":{\"type\":\"string\",\"description\":\"line\\nbreak\"}");
        var limits = ToolEnvelopeLimits.Constrained with { MaxParameterDescriptionCharacters = 4 };

        DiagnosticsFor(tooLong, limits).Should().Contain(d => d.Code == DescriptionTooLong);
        DiagnosticsFor(control).Should().Contain(d => d.Code == InvalidSchema);
    }

    [Test]
    public void Compile_ChargesAReusedReferenceAtEveryInstanceDepth()
    {
        const string schema =
            """
            {
              "type":"object",
              "$defs":{
                "leaf":{
                  "type":"object",
                  "properties":{"value":{"type":"string"}},
                  "additionalProperties":false
                }
              },
              "properties":{
                "shallow":{"$ref":"#/$defs/leaf"},
                "wrapper":{
                  "type":"object",
                  "properties":{
                    "inner":{
                      "type":"object",
                      "properties":{"deep":{"$ref":"#/$defs/leaf"}},
                      "additionalProperties":false
                    }
                  },
                  "additionalProperties":false
                }
              },
              "additionalProperties":false
            }
            """;

        DiagnosticsFor(schema, Bounded with { MaxSchemaDepth = 4 }).Should().Contain(diagnostic =>
            diagnostic.Code == SchemaTooDeep
            && diagnostic.JsonPointer == "/properties/wrapper/properties/inner/properties/deep/$ref");
    }

    [Test]
    public void Compile_IntersectsEnumsWithBoundsBeforeBuildingGrammar()
    {
        var schema = Closed(
            "\"label\":{\"type\":\"string\",\"minLength\":2,\"maxLength\":3,\"enum\":[\"x\",\"ok\",\"long\"]},"
            + "\"score\":{\"type\":\"integer\",\"minimum\":1,\"maximum\":3,\"enum\":[0,2,4]}");
        var turn = Turn(ToolChoice.Required, tools: [Tool(schema)]);

        turn.Grammar.Should().Contain("\"\\\"ok\\\"\"")
            .And.Contain("\"2\"")
            .And.NotContain("\"\\\"x\\\"\"")
            .And.NotContain("\"\\\"long\\\"\"")
            .And.NotContain("\"0\" | \"2\" | \"4\"");
        turn.Parse(ToolRequest("t", """{"label":"ok","score":2}"""))
            .Should().BeOfType<ToolEnvelopeOutcome.ToolRequest>();
        turn.ErrorFor(ToolRequest("t", """{"label":"x","score":2}""")).Code
            .Should().Be(ToolEnvelopeErrorCode.SchemaViolation);
    }

    [TestCase("\"value\":{\"type\":\"string\",\"minLength\":2,\"enum\":[\"x\"]}")]
    [TestCase("\"value\":{\"type\":\"integer\",\"minimum\":2,\"enum\":[1]}")]
    [TestCase("\"value\":{\"type\":\"string\",\"maxLength\":1,\"const\":\"long\"}")]
    [TestCase("\"value\":{\"type\":\"number\",\"maximum\":1,\"const\":2}")]
    // The last two are numeric literals outside the decimal profile.
    [TestCase("\"value\":{\"type\":\"number\",\"enum\":[1e100]}")]
    [TestCase("\"value\":{\"type\":\"number\",\"const\":1e100}")]
    public void Compile_RejectsLiteralsThatNoValueCanTake(string propertySchema) =>
        DiagnosticsFor(Closed(propertySchema))
            .Should().Contain(diagnostic => diagnostic.Code == InvalidConstraint);

    [Test]
    public void Compile_RejectsSchemasBeforeWalkingPastTheConfiguredCharacterBudget()
    {
        var schema = Closed(
            "\"value\":{\"type\":\"string\",\"description\":\""
            + new string('x', 200)
            + "\"}");
        var act = () => TestCatalog.Plan(
            tools: [ToolDefinition.Parse("large", "Large schema.", schema)],
            limits: ToolEnvelopeLimits.Constrained with
            {
                MaxToolSchemaCharacters = 100,
                MaxParameterDescriptionCharacters = 1_000,
            });

        var exception = act.Should().Throw<ToolEnvelopePlanException>().Which;
        exception.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == ToolEnvelopePlanDiagnosticCode.SchemaTooLarge
            && diagnostic.ToolName == "large");
    }

    [TestCase("\"value\":{\"type\":\"string\",\"enum\":[\"x\",\"x\"]}")]
    [TestCase("\"value\":{\"type\":\"number\",\"enum\":[1,1.0]}")]
    [TestCase("\"value\":{\"type\":\"boolean\",\"enum\":[true,true]}")]
    [TestCase("\"value\":{\"type\":\"null\",\"enum\":[null,null]}")]
    public void Compile_RejectsSemanticallyDuplicateEnumValues(string propertySchema)
    {
        DiagnosticsFor(Closed(propertySchema)).Should().ContainSingle(diagnostic =>
            diagnostic.Code == InvalidConstraint
            && diagnostic.JsonPointer == "/properties/value/enum/1"
            && diagnostic.Message.Contains("index 0", StringComparison.Ordinal));
    }

    private static TestCaseData Budget(
        string schema,
        ToolEnvelopeLimits limits,
        ToolEnvelopePlanDiagnosticCode code) =>
        new TestCaseData(schema, limits, code).SetName($"{{m}}_{code}");

    private static TestCaseData Invalid(
        string schema,
        ToolEnvelopePlanDiagnosticCode code,
        string pointer,
        string name) =>
        new TestCaseData(schema, code, pointer).SetName($"Rejects_{name.Replace(' ', '_')}");
}
