using Json.Schema;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class ObjectSchemaCombinationTests
{
    private static readonly string[] PropertyNames = ["alpha", "beta", "gamma"];

    // The JSON schema and a valid JSON value of each property.
    private static readonly Dictionary<string, (string Schema, string Value)> Properties = new()
    {
        ["alpha"] = ("{\"type\":\"string\"}", "\"ok\""),
        ["beta"] = ("{\"type\":\"integer\"}", "2"),
        ["gamma"] = ("{\"type\":\"boolean\"}", "true"),
    };

    public static IEnumerable<string> DeclarationOrders =>
        Permutations(PropertyNames).Select(order => string.Join(",", order));

    [Test]
    public void EveryPropertyOrderRequiredSetAndInstanceOrder_AgreesWithJsonSchema(
        [ValueSource(nameof(DeclarationOrders))] string declarationOrderText,
        [Range(0, 7)] int requiredMask)
    {
        var declarationOrder = declarationOrderText.Split(',');
        var schema = BuildFlatSchema(declarationOrder, requiredMask);
        var reference = JsonSchema.FromText(schema);
        var turn = Turn(schema);

        foreach (var instanceMask in Enumerable.Range(0, 8))
        {
            var selected = PropertyNames
                .Where((_, index) => (instanceMask & (1 << index)) != 0)
                .ToArray();
            foreach (var instanceOrder in Permutations(selected))
            {
                var arguments = BuildInstance(instanceOrder);
                SchemaAgreement.AssertValidatesLike(reference, turn, "t", arguments);
            }
        }

        string[] invalid =
        [
            "{\"extra\":true}",
            "{\"alpha\":1,\"beta\":2,\"gamma\":true}",
            "{\"alpha\":\"ok\",\"beta\":\"wrong\",\"gamma\":true}",
            "{\"alpha\":\"ok\",\"beta\":2,\"gamma\":0}",
        ];
        foreach (var arguments in invalid)
            SchemaAgreement.AssertValidatesLike(reference, turn, "t", arguments);

        var duplicate = BuildDuplicateInstance(requiredMask);
        var error = turn.ErrorFor(TestCatalog.ToolRequest("t", duplicate));
        error.Code.Should().Be(ToolEnvelopeErrorCode.DuplicateProperty);
        error.JsonPointer.Should().Be("/tool_calls/0/arguments/alpha");
    }

    [Test]
    public void EveryNestedRequirementAndReferenceShape_AgreesWithJsonSchema(
        [Values] bool outerRequired,
        [Values] bool innerRequired,
        [Values] bool reference)
    {
        var schema = BuildNestedSchema(outerRequired, innerRequired, reference);
        var jsonSchema = JsonSchema.FromText(schema);
        var turn = Turn(schema);
        var instances = new[]
        {
            "{}",
            "{\"container\":{}}",
            "{\"container\":{\"value\":\"ok\"}}",
            "{\"container\":{\"value\":1}}",
            "{\"container\":{\"extra\":true}}",
            "{\"extra\":true}",
        };

        foreach (var arguments in instances)
            SchemaAgreement.AssertValidatesLike(jsonSchema, turn, "t", arguments);

        if (reference)
            turn.Prompt[0].Content.Should().Contain("Reference-site container description.");
        if (innerRequired && !outerRequired)
        {
            turn.Prompt[0].Content.Should().Contain(
                "arg $[\"container\"][\"value\"]: string, required when its parent is present");
        }
    }

    [Test]
    public void SemanticCatalog_UsesUnambiguousPathsForPunctuationInPropertyNames()
    {
        const string schema =
            "{\"type\":\"object\",\"properties\":{\"a.b\":{\"type\":\"object\","
            + "\"properties\":{\"x/y~z[]\":{\"type\":\"string\"}},"
            + "\"additionalProperties\":false}},\"additionalProperties\":false}";

        var prompt = Turn(schema).Prompt[0].Content;

        prompt.Should().Contain("arg $[\"a.b\"]: object")
            .And.Contain("arg $[\"a.b\"][\"x/y~z[]\"]: string");
    }

    private static ToolEnvelopeTurn Turn(string schema) =>
        TestCatalog.Turn(ToolChoice.Required, tools: [TestCatalog.Tool(schema)]);

    private static string BuildFlatSchema(IReadOnlyList<string> declarationOrder, int requiredMask)
    {
        var properties = declarationOrder.Select(name => $"\"{name}\":{Properties[name].Schema}");
        var required = PropertyNames
            .Where((_, index) => (requiredMask & (1 << index)) != 0)
            .Select(name => $"\"{name}\"")
            .ToArray();
        var requiredJson = required.Length == 0
            ? string.Empty
            : $",\"required\":[{string.Join(',', required)}]";
        return TestCatalog.Closed(string.Join(',', properties), requiredJson);
    }

    private static string BuildNestedSchema(
        bool outerRequired,
        bool innerRequired,
        bool reference)
    {
        var nested = "{\"type\":\"object\",\"properties\":{\"value\":{\"type\":\"string\"}}"
                     + (innerRequired ? ",\"required\":[\"value\"]" : string.Empty)
                     + ",\"additionalProperties\":false}";
        var definitions = reference ? $"\"$defs\":{{\"container\":{nested}}}," : string.Empty;
        var container = reference
            ? "{\"$ref\":\"#/$defs/container\","
              + "\"description\":\"Reference-site container description.\"}"
            : nested;
        return "{\"type\":\"object\","
               + definitions
               + $"\"properties\":{{\"container\":{container}}}"
               + (outerRequired ? ",\"required\":[\"container\"]" : string.Empty)
               + ",\"additionalProperties\":false}";
    }

    private static string BuildInstance(IEnumerable<string> order) =>
        "{" + string.Join(',', order.Select(name => $"\"{name}\":{Properties[name].Value}")) + "}";

    private static string BuildDuplicateInstance(int requiredMask)
    {
        var values = new List<string> { "\"alpha\":\"first\"", "\"alpha\":\"second\"" };
        if ((requiredMask & 2) != 0)
            values.Add("\"beta\":2");
        if ((requiredMask & 4) != 0)
            values.Add("\"gamma\":true");
        return "{" + string.Join(',', values) + "}";
    }

    private static IEnumerable<T[]> Permutations<T>(IReadOnlyList<T> values)
    {
        if (values.Count == 0)
        {
            yield return [];
            yield break;
        }

        for (var index = 0; index < values.Count; index++)
        {
            var head = values[index];
            var tail = values.Where((_, candidate) => candidate != index).ToArray();
            foreach (var permutation in Permutations(tail))
                yield return [head, .. permutation];
        }
    }
}
