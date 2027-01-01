using Json.Schema;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class SchemaOptionCombinationTests
{
    private static readonly PrimitiveSpec[] PrimitiveTypes =
    [
        new("string", "\"ok\"", "1", "\"other\""),
        new("integer", "2", "2.5", "3"),
        new("number", "1.5", "\"bad\"", "2"),
        new("boolean", "true", "1", "false"),
        new("null", "null", "false", "false"),
    ];

    [Test]
    public void EveryPrimitiveConstraintRequirementAndReferenceCombination_AgreesWithReference(
        [ValueSource(nameof(PrimitiveTypes))] PrimitiveSpec primitive,
        [Values] LiteralConstraint literal,
        [Values] bool required,
        [Values] bool reference)
    {
        var valueSchema = ValueSchema(primitive, literal);
        var schema = Schema(
            reference,
            "value",
            valueSchema,
            reference
                ? "{\"$ref\":\"#/$defs/value\",\"description\":\"Reference-site description.\"}"
                : valueSchema,
            required);
        var turn = Turn(schema);
        var invalid = literal == LiteralConstraint.None
            ? primitive.WrongType
            : primitive.DifferentValue;
        var jsonSchema = JsonSchema.FromText(schema);

        AssertAgreement(jsonSchema, turn, $"{{\"value\":{primitive.Valid}}}");
        AssertAgreement(jsonSchema, turn, $"{{\"value\":{invalid}}}");
        AssertAgreement(jsonSchema, turn, "{}");

        if (reference)
            turn.Prompt[0].Content.Should().Contain("Reference-site description.");
    }

    [Test]
    public void EveryArrayItemConstraintRequirementReferenceAndBoundCombination_AgreesWithReference(
        [ValueSource(nameof(PrimitiveTypes))] PrimitiveSpec primitive,
        [Values] LiteralConstraint literal,
        [Values] bool required,
        [Values] bool reference,
        [Values] ArrayBounds bounds)
    {
        var itemSchema = ValueSchema(primitive, literal);
        var item = reference ? "{\"$ref\":\"#/$defs/item\"}" : itemSchema;
        var limits = bounds switch
        {
            ArrayBounds.Default => string.Empty,
            ArrayBounds.OneOrTwo => ",\"minItems\":1,\"maxItems\":2",
            ArrayBounds.EmptyOnly => ",\"maxItems\":0",
            _ => throw new ArgumentOutOfRangeException(nameof(bounds)),
        };
        var property = $"{{\"type\":\"array\",\"items\":{item}{limits}}}";
        var schema = Schema(reference, "item", itemSchema, property, required);
        var turn = Turn(schema);
        var invalidItem = literal == LiteralConstraint.None
            ? primitive.WrongType
            : primitive.DifferentValue;
        var valid = bounds == ArrayBounds.EmptyOnly ? "[]" : $"[{primitive.Valid}]";
        var jsonSchema = JsonSchema.FromText(schema);

        AssertAgreement(jsonSchema, turn, $"{{\"value\":{valid}}}");
        AssertAgreement(jsonSchema, turn, "{}");

        if (bounds == ArrayBounds.EmptyOnly)
            AssertAgreement(jsonSchema, turn, $"{{\"value\":[{primitive.Valid}]}}");
        else
            AssertAgreement(jsonSchema, turn, $"{{\"value\":[{invalidItem}]}}");

        if (bounds == ArrayBounds.OneOrTwo)
        {
            AssertAgreement(jsonSchema, turn, "{\"value\":[]}");
            AssertAgreement(
                jsonSchema,
                turn,
                $"{{\"value\":[{primitive.Valid},{primitive.Valid},{primitive.Valid}]}}");
        }

        turn.Prompt[0].Content.Should().Contain("item $[\"value\"][]");
    }

    private static ToolEnvelopeTurn Turn(string schema) =>
        TestCatalog.Turn(ToolChoice.Required, tools: [TestCatalog.Tool(schema)]);

    private static void AssertAgreement(
        JsonSchema reference,
        ToolEnvelopeTurn turn,
        string arguments) =>
        SchemaAgreement.AssertValidatesLike(reference, turn, "t", arguments);

    // A closed schema whose one property "value" may refer to the one definition.
    private static string Schema(
        bool reference,
        string definitionName,
        string definition,
        string property,
        bool required)
    {
        var definitions = reference ? $"\"$defs\":{{\"{definitionName}\":{definition}}}," : "";
        var requiredJson = required ? ",\"required\":[\"value\"]" : "";
        return $"{{\"type\":\"object\",{definitions}\"properties\":{{\"value\":{property}}}"
               + $"{requiredJson},\"additionalProperties\":false}}";
    }

    private static string ValueSchema(PrimitiveSpec primitive, LiteralConstraint literal)
    {
        var constraint = literal switch
        {
            LiteralConstraint.None => string.Empty,
            LiteralConstraint.Enum => $",\"enum\":[{primitive.Valid}]",
            LiteralConstraint.Const => $",\"const\":{primitive.Valid}",
            _ => throw new ArgumentOutOfRangeException(nameof(literal)),
        };
        return $"{{\"type\":\"{primitive.Type}\"{constraint}}}";
    }

    public enum LiteralConstraint
    {
        None,
        Enum,
        Const,
    }

    public enum ArrayBounds
    {
        Default,
        OneOrTwo,
        EmptyOnly,
    }

    public sealed record PrimitiveSpec(
        string Type,
        string Valid,
        string WrongType,
        string DifferentValue)
    {
        public override string ToString() => Type;
    }
}
