using System.Text;
using System.Text.Json;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class InvalidSchemaTextTests
{
    private const string Bad = "\\ud800";

    public static IEnumerable<TestCaseData> BadSchemas
    {
        get
        {
            yield return Case(
                "root_name",
                Closed("\"v\":{\"type\":\"string\"}", $",\"{Bad}\":1"),
                ToolEnvelopePlanDiagnosticCode.InvalidSchema,
                "");
            yield return Case(
                "property_name",
                Closed($"\"{Bad}\":{{\"type\":\"string\"}}"),
                ToolEnvelopePlanDiagnosticCode.InvalidSchema,
                "/properties");
            yield return Case(
                "escaped_name",
                Closed($"\"a/b~c\":{{\"type\":\"string\",\"description\":\"{Bad}\"}}"),
                ToolEnvelopePlanDiagnosticCode.InvalidSchema,
                "/properties/a~1b~0c/description");
            yield return Case(
                "type_value",
                Closed($"\"v\":{{\"type\":\"{Bad}\"}}"),
                ToolEnvelopePlanDiagnosticCode.InvalidSchema,
                "/properties/v/type");
            yield return Case(
                "description_value",
                Closed($"\"v\":{{\"type\":\"string\",\"description\":\"{Bad}\"}}"),
                ToolEnvelopePlanDiagnosticCode.InvalidSchema,
                "/properties/v/description");
            yield return Case(
                "annotation_value",
                Closed($"\"v\":{{\"type\":\"string\",\"examples\":[\"a\",\"{Bad}\"]}}"),
                ToolEnvelopePlanDiagnosticCode.InvalidSchema,
                "/properties/v/examples/1");
            yield return Case(
                "annotation_name",
                Closed($"\"v\":{{\"type\":\"string\",\"default\":{{\"{Bad}\":1}}}}"),
                ToolEnvelopePlanDiagnosticCode.InvalidSchema,
                "/properties/v/default");
            yield return Case(
                "required_value",
                Closed("\"v\":{\"type\":\"string\"}", $",\"required\":[\"{Bad}\"]"),
                ToolEnvelopePlanDiagnosticCode.InvalidSchema,
                "/required/0");
            yield return Case(
                "const_outside_enum",
                Closed($"\"v\":{{\"type\":\"string\",\"enum\":[\"a\"],\"const\":\"{Bad}\"}}"),
                ToolEnvelopePlanDiagnosticCode.InvalidConstraint,
                "/properties/v/const");
            yield return Case(
                "enum_of_a_number",
                Closed($"\"v\":{{\"type\":\"integer\",\"enum\":[\"{Bad}\",\"a\"]}}"),
                ToolEnvelopePlanDiagnosticCode.InvalidConstraint,
                "/properties/v/enum/0");
        }
    }

    [TestCaseSource(nameof(BadSchemas))]
    public void Compile_RefusesInvalidSchemaText(
        string schema,
        ToolEnvelopePlanDiagnosticCode code,
        string pointer)
    {
        Diagnostics(schema).Should().Contain(diagnostic =>
            diagnostic.Code == code && diagnostic.JsonPointer == pointer);
    }

    [TestCase("string", "minLength")]
    [TestCase("string", "maxLength")]
    [TestCase("array", "minItems")]
    [TestCase("array", "maxItems")]
    public void Compile_RefusesALengthThatIsNotANumber(string type, string keyword)
    {
        var items = type == "array" ? ",\"items\":{\"type\":\"string\"}" : string.Empty;
        var schema = Closed($"\"v\":{{\"type\":\"{type}\",\"{keyword}\":\"1\"{items}}}");

        Diagnostics(schema).Should().Contain(diagnostic =>
            diagnostic.Code == ToolEnvelopePlanDiagnosticCode.InvalidConstraint
            && diagnostic.JsonPointer == $"/properties/v/{keyword}");
    }

    // Built in the body: attribute metadata cannot hold an unpaired surrogate.
    [Test]
    public void Create_RejectsADescriptionWithAnUnpairedSurrogate()
    {
        var schema = TestCatalog.Json(Closed("\"v\":{\"type\":\"string\"}"));

        Action create = () => ToolDefinition.Create("t", "a\ud800", schema);

        create.Should().Throw<ArgumentException>().Which.ParamName.Should().Be("description");
    }

    [Test]
    public void Parse_RejectsADescriptionWithAnUnpairedSurrogate()
    {
        var schema = Closed("\"v\":{\"type\":\"string\"}");

        Action parse = () => ToolDefinition.Parse("t", "a\udc00", schema);

        parse.Should().Throw<ArgumentException>().Which.ParamName.Should().Be("description");
    }

    [Test]
    public void Parse_AcceptsADescriptionWithASurrogatePair()
    {
        var schema = Closed("\"v\":{\"type\":\"string\"}");

        var tool = ToolDefinition.Parse("t", "a\ud83d\ude00", schema);

        tool.Description.Should().Be("a\ud83d\ude00");
    }

    [Test]
    public void Create_RejectsASchemaThatIsNotUtf8()
    {
        using var document = InvalidUtf8(Closed("\"v\":{\"type\":\"string\",\"title\":\"?\"}"));

        Action create = () => ToolDefinition.Create("t", "Test.", document.RootElement);

        create.Should().Throw<ArgumentException>().Which.ParamName.Should().Be("parameters");
    }

    [Test]
    public void CreateCall_RejectsArgumentsThatAreNotUtf8()
    {
        var plan = TestCatalog.Plan(tools:
        [
            ToolDefinition.Parse("t", "Test.", Closed("\"v\":{\"type\":\"string\"}")),
        ]);
        using var document = InvalidUtf8("""{"v":"?"}""");

        Action create = () => plan.CreateCall(0, "t", document.RootElement);

        var error = create.Should().Throw<ToolEnvelopeException>().Which.Error;
        error.Code.Should().Be(ToolEnvelopeErrorCode.InvalidArguments);
        error.JsonPointer.Should().Be("/arguments");
    }

    // Replaces the '?' placeholder with a byte that no UTF-8 sequence contains.
    private static JsonDocument InvalidUtf8(string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        bytes[Array.IndexOf(bytes, (byte)'?')] = 0xFF;
        return JsonDocument.Parse(bytes);
    }

    private static IReadOnlyList<ToolEnvelopePlanDiagnostic> Diagnostics(string schema)
    {
        var tool = ToolDefinition.Parse("t", "Test.", schema);
        Action compile = () => TestCatalog.Plan(tools: [tool]);
        return compile.Should().Throw<ToolEnvelopePlanException>().Which.Diagnostics;
    }

    private static string Closed(string properties, string extra = "") =>
        $"{{\"type\":\"object\",\"properties\":{{{properties}}}{extra},"
        + "\"additionalProperties\":false}";

    private static TestCaseData Case(
        string name,
        string schema,
        ToolEnvelopePlanDiagnosticCode code,
        string pointer) =>
        new TestCaseData(schema, code, pointer).SetName($"{{m}}_{name}");
}
