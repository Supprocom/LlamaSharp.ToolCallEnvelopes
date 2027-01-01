using System.Text.Json;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class PercentEncodedReferenceTests
{
    [TestCase("a b", "#/$defs/a%20b")]
    [TestCase("č", "#/$defs/%C4%8D")]
    [TestCase("č", "#/$defs/%c4%8d")]
    [TestCase("a/b", "#/$defs/a%7E1b")]
    [TestCase("a~b", "#/$defs/a%7E0b")]
    [TestCase("%", "#/$defs/%25")]
    [TestCase("a b", "#/%24defs/a%20b")]
    // A definition named as the reference is written is still found.
    [TestCase("%", "#/$defs/%")]
    [TestCase("%2", "#/$defs/%2")]
    [TestCase("%zz", "#/$defs/%zz")]
    [TestCase("%FF", "#/$defs/%FF")]
    [TestCase("a%C4", "#/$defs/a%C4")]
    [TestCase("a%20b", "#/$defs/a%20b")]
    [TestCase("a%2Fb", "#/$defs/a%2Fb")]
    [TestCase("%7E1", "#/$defs/%7E1")]
    public void Compile_FindsTheDefinitionByTheDecodedOrTheWrittenName(
        string name,
        string reference)
    {
        var turn = Turn(reference, (name, "null"));

        turn.AcceptsValue("null").Should().BeTrue();
    }

    [Test]
    public void Compile_SplitsTheDecodedReferenceSoAnEncodedSlashSeparatesSegments()
    {
        const string schema =
            """
            {
              "type": "object",
              "$defs": {
                "a": {
                  "type": "object",
                  "properties": { "b": { "type": "boolean" } },
                  "additionalProperties": false
                }
              },
              "properties": { "v": { "$ref": "#/$defs/a%2Fproperties%2Fb" } },
              "additionalProperties": false
            }
            """;

        Turn(schema).AcceptsValue("true").Should().BeTrue();
    }

    // Reading the reference as written would check calls against the wrong definition.
    [Test]
    public void Compile_PrefersTheDecodedNameWhenBothExist()
    {
        var turn = Turn("#/$defs/a%20b", ("a b", "null"), ("a%20b", "boolean"));

        turn.AcceptsValue("null").Should().BeTrue();
        turn.AcceptsValue("true").Should().BeFalse();
    }

    [Test]
    public void Compile_FallsBackWhenTheDecodedNameDoesNotHoldTheWholePath()
    {
        const string schema =
            """
            {
              "type": "object",
              "$defs": {
                "a b": { "type": "null" },
                "a%20b": {
                  "type": "object",
                  "properties": { "x": { "type": "boolean" } },
                  "additionalProperties": false
                }
              },
              "properties": { "v": { "$ref": "#/$defs/a%20b/properties/x" } },
              "additionalProperties": false
            }
            """;

        Turn(schema).AcceptsValue("true").Should().BeTrue();
    }

    [TestCase("#/$defs/%")]
    [TestCase("#/$defs/%2")]
    [TestCase("#/$defs/%FF")]
    [TestCase("#/$defs/a%2Fb")]
    [TestCase("#/$defs/%7E1")]
    [TestCase("#/$defs/%7E2")]
    public void Compile_RefusesAReferenceThatNeitherReadingResolves(string reference)
    {
        var diagnostic = TestCatalog.DiagnosticsFor(Schema(reference, ("other", "null")))
            .Should().ContainSingle().Which;
        diagnostic.Code.Should().Be(ToolEnvelopePlanDiagnosticCode.UnknownReference);
        diagnostic.JsonPointer.Should().Be("/properties/v/$ref");
    }

    // The reference is read one way or the other, never one segment each way.
    [Test]
    public void Compile_RefusesAReferenceThatOnlyAMixedReadingWouldResolve()
    {
        const string schema =
            """
            {
              "type": "object",
              "$defs": {
                "a%20b": {
                  "type": "object",
                  "properties": { "c d": { "type": "null" } },
                  "additionalProperties": false
                }
              },
              "properties": { "v": { "$ref": "#/$defs/a%20b/properties/c%20d" } },
              "additionalProperties": false
            }
            """;

        TestCatalog.DiagnosticsFor(schema).Should().ContainSingle()
            .Which.Code.Should().Be(ToolEnvelopePlanDiagnosticCode.UnknownReference);
    }

    // The encoded spelling is the same definition, so it is the same cycle.
    [Test]
    public void Compile_FindsACycleThroughAnEncodedSpelling()
    {
        const string schema =
            """
            {
              "type": "object",
              "$defs": {
                "a b": {
                  "type": "object",
                  "properties": { "next": { "$ref": "#/$defs/a%20b" } },
                  "additionalProperties": false
                }
              },
              "additionalProperties": false
            }
            """;

        TestCatalog.DiagnosticsFor(schema).Should().ContainSingle()
            .Which.Code.Should().Be(ToolEnvelopePlanDiagnosticCode.CircularReference);
    }

    [Test]
    public void Compile_CountsBothSpellingsOfADefinitionAsOneNode()
    {
        const string schema =
            """
            {
              "type": "object",
              "$defs": { "a b": { "type": "null" } },
              "properties": {
                "v": { "$ref": "#/$defs/a%20b" },
                "w": { "$ref": "#/$defs/a b" }
              },
              "additionalProperties": false
            }
            """;

        var plan = TestCatalog.Plan(tools: [TestCatalog.Tool(schema)]);

        plan.Metrics.SchemaRuleCount.Should().Be(2);
    }

    private static string Schema(string reference, params (string Name, string Type)[] definitions)
    {
        var defs = string.Join(',', definitions.Select(definition =>
            $"{JsonSerializer.Serialize(definition.Name)}:{{\"type\":\"{definition.Type}\"}}"));
        return "{\"type\":\"object\",\"$defs\":{" + defs + "},\"properties\":{\"v\":{\"$ref\":"
               + JsonSerializer.Serialize(reference) + "}},\"additionalProperties\":false}";
    }

    private static ToolEnvelopeTurn Turn(
        string reference,
        params (string Name, string Type)[] definitions) =>
        Turn(Schema(reference, definitions));

    private static ToolEnvelopeTurn Turn(string schema) =>
        TestCatalog.Turn(ToolChoice.Required, tools: [TestCatalog.Tool(schema)]);
}
