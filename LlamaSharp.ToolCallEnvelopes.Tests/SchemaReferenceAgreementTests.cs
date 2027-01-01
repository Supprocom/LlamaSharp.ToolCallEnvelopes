using Json.Schema;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class SchemaReferenceAgreementTests
{
    public static IEnumerable<TestCaseData> AgreementCorpus =>
    [
        Case("minimal valid", """{"city":"Zagreb","unit":"celsius"}"""),
        Case("all valid", """{"city":"Zagreb","unit":"fahrenheit","days":7,"include_alerts":false,"tags":["a","b"],"coordinates":{"latitude":45.8,"longitude":15.9}}"""),
        Case("property order valid", """{"unit":"celsius","city":"Split"}"""),
        Case("missing city", """{"unit":"celsius"}"""),
        Case("missing unit", """{"city":"Zagreb"}"""),
        Case("blank city", """{"city":"","unit":"celsius"}"""),
        Case("long city", $$"""{"city":"{{new string('x', 65)}}","unit":"celsius"}"""),
        Case("bad enum", """{"city":"Zagreb","unit":"kelvin"}"""),
        Case("integer low", """{"city":"Zagreb","unit":"celsius","days":0}"""),
        Case("integer high", """{"city":"Zagreb","unit":"celsius","days":8}"""),
        Case("integer type", """{"city":"Zagreb","unit":"celsius","days":1.5}"""),
        Case("boolean type", """{"city":"Zagreb","unit":"celsius","include_alerts":"yes"}"""),
        Case("array min", """{"city":"Zagreb","unit":"celsius","tags":[]}"""),
        Case("array max", """{"city":"Zagreb","unit":"celsius","tags":["a","b","c"]}"""),
        Case("array too large", """{"city":"Zagreb","unit":"celsius","tags":["a","b","c","d"]}"""),
        Case("array item type", """{"city":"Zagreb","unit":"celsius","tags":[1]}"""),
        Case("nested valid", """{"city":"Zagreb","unit":"celsius","coordinates":{"latitude":45.8,"longitude":15.9}}"""),
        Case("nested missing", """{"city":"Zagreb","unit":"celsius","coordinates":{"latitude":45.8}}"""),
        Case("nested low", """{"city":"Zagreb","unit":"celsius","coordinates":{"latitude":-91,"longitude":15.9}}"""),
        Case("nested high", """{"city":"Zagreb","unit":"celsius","coordinates":{"latitude":45.8,"longitude":181}}"""),
        Case("nested extra", """{"city":"Zagreb","unit":"celsius","coordinates":{"latitude":45.8,"longitude":15.9,"altitude":120}}"""),
        Case("root extra", """{"city":"Zagreb","unit":"celsius","unknown":true}"""),
    ];

    [TestCaseSource(nameof(AgreementCorpus))]
    public void PostValidator_AgreesWithJsonSchemaNetForTheAdmittedProfile(string arguments)
    {
        var reference = JsonSchema.FromText(TestCatalog.WeatherSchema);
        var turn = TestCatalog.Turn(ToolChoice.Required);

        SchemaAgreement.AssertValidatesLike(reference, turn, "get_weather", arguments);
    }

    [Test]
    public void PostValidator_AgreesForConstNullBooleanAndLocalReferences()
    {
        const string schema =
            """
            {
              "type":"object",
              "$defs":{
                "item":{
                  "type":"object",
                  "properties":{
                    "code":{"type":"string","const":"HR"},
                    "enabled":{"type":"boolean"},
                    "nothing":{"type":"null"}
                  },
                  "required":["code","enabled","nothing"],
                  "additionalProperties":false
                }
              },
              "properties":{"item":{"$ref":"#/$defs/item"}},
              "required":["item"],
              "additionalProperties":false
            }
            """;
        var cases = new[]
        {
            """{"item":{"code":"HR","enabled":true,"nothing":null}}""",
            """{"item":{"code":"US","enabled":true,"nothing":null}}""",
            """{"item":{"code":"HR","enabled":1,"nothing":null}}""",
            """{"item":{"code":"HR","enabled":false,"nothing":"null"}}""",
        };
        var reference = JsonSchema.FromText(schema);
        var turn = TestCatalog.Turn(ToolChoice.Required, tools: [TestCatalog.Tool(schema)]);

        foreach (var arguments in cases)
            SchemaAgreement.AssertValidatesLike(reference, turn, "t", arguments);
    }

    [Test]
    public void PostValidator_AddsDuplicateKeyProtectionBeforeDispatch()
    {
        var turn = TestCatalog.Turn(ToolChoice.Required);
        var raw = TestCatalog.ToolRequest(
            "get_weather",
            """{"city":"Zagreb","city":"Split","unit":"celsius"}""");

        var error = turn.ErrorFor(raw);

        error.Code.Should().Be(ToolEnvelopeErrorCode.DuplicateProperty);
        error.JsonPointer.Should().Be("/tool_calls/0/arguments/city");
    }

    private static TestCaseData Case(string name, string arguments) =>
        new TestCaseData(arguments).SetName($"Reference_agreement_{name.Replace(' ', '_')}");
}
