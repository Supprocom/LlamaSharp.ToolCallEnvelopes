using Json.Schema;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class SchemaKindCombinationTests
{
    private static readonly SchemaKindCase[] DeclaredKinds =
    [
        new("object", "{\"type\":\"object\",\"properties\":{},\"additionalProperties\":false}"),
        new("array", "{\"type\":\"array\",\"items\":{\"type\":\"string\"}}"),
        new("string", "{\"type\":\"string\"}"),
        new("integer", "{\"type\":\"integer\"}"),
        new("number", "{\"type\":\"number\"}"),
        new("boolean", "{\"type\":\"boolean\"}"),
        new("null", "{\"type\":\"null\"}"),
    ];

    private static readonly JsonValueCase[] JsonValues =
    [
        new("object", "{}"),
        new("array", "[]"),
        new("string", "\"value\""),
        new("integer", "1"),
        new("fraction", "1.5"),
        new("true", "true"),
        new("false", "false"),
        new("null", "null"),
    ];

    [Test]
    public void EveryDeclaredKindAndJsonValue_AgreesWithJsonSchema(
        [ValueSource(nameof(DeclaredKinds))] SchemaKindCase declared,
        [ValueSource(nameof(JsonValues))] JsonValueCase value)
    {
        var schema = TestCatalog.Closed(
            $"\"value\":{declared.Schema}", ",\"required\":[\"value\"]");
        var reference = JsonSchema.FromText(schema);
        var turn = TestCatalog.Turn(ToolChoice.Required, tools: [TestCatalog.Tool(schema)]);

        SchemaAgreement.AssertValidatesLike(reference, turn, "t", $"{{\"value\":{value.Json}}}");
    }

    public sealed record SchemaKindCase(string Name, string Schema)
    {
        public override string ToString() => Name;
    }

    public sealed record JsonValueCase(string Name, string Json)
    {
        public override string ToString() => Name;
    }
}
