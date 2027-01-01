namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class SemanticCatalogTests
{
    [Test]
    public void ReferenceSiteDescriptions_RemainDistinctAtEveryUse()
    {
        const string schema =
            """
            {
              "type":"object",
              "$defs":{"code":{"type":"string","description":"Definition text."}},
              "properties":{
                "origin":{"$ref":"#/$defs/code","description":"Origin code."},
                "destination":{"$ref":"#/$defs/code","description":"Destination code."}
              },
              "additionalProperties":false
            }
            """;

        var catalog = Catalog(schema);

        catalog.Should().Contain("arg $[\"origin\"]: string, optional, length 0..2048; \"Origin code.\"")
            .And.Contain("arg $[\"destination\"]: string, optional, length 0..2048; \"Destination code.\"")
            .And.NotContain("Definition text.");
    }

    [Test]
    public void Catalog_DescribesEveryNestedArrayLevelAndConditionalRequirement()
    {
        const string schema =
            """
            {
              "type":"object",
              "properties":{
                "matrix":{
                  "type":"array",
                  "minItems":1,
                  "maxItems":2,
                  "items":{
                    "type":"array",
                    "minItems":2,
                    "maxItems":3,
                    "items":{
                      "type":"object",
                      "properties":{
                        "value":{"type":"integer","minimum":0,"maximum":9}
                      },
                      "required":["value"],
                      "additionalProperties":false
                    }
                  }
                }
              },
              "additionalProperties":false
            }
            """;

        var catalog = Catalog(schema);

        catalog.Should().Contain("arg $[\"matrix\"]: array of array of object, optional, items 1..2")
            .And.Contain("item $[\"matrix\"][]: array of object, items 2..3")
            .And.Contain("item $[\"matrix\"][][]: object")
            .And.Contain(
                "arg $[\"matrix\"][][][\"value\"]: integer, required when its parent is present, min 0, max 9");
    }

    [Test]
    public void ReferenceAnnotations_ReceiveTheSameValidationAsInlineAnnotations()
    {
        const string schema =
            """
            {
              "type":"object",
              "$defs":{"code":{"type":"string"}},
              "properties":{
                "value":{"$ref":"#/$defs/code","description":"12345"}
              },
              "additionalProperties":false
            }
            """;
        var limits = ToolEnvelopeLimits.Constrained with
        {
            MaxParameterDescriptionCharacters = 4,
        };

        TestCatalog.DiagnosticsFor(schema, limits).Should().ContainSingle(diagnostic =>
            diagnostic.Code == ToolEnvelopePlanDiagnosticCode.DescriptionTooLong
            && diagnostic.JsonPointer == "/properties/value/description");
    }

    private static string Catalog(string schema) =>
        TestCatalog.Turn(ToolChoice.Required, tools: [TestCatalog.Tool(schema)]).Prompt[0].Content;
}
