using System.Text;
using System.Text.Json;
using static LlamaSharp.ToolCallEnvelopes.Tests.TestCatalog;
using static LlamaSharp.ToolCallEnvelopes.ToolEnvelopePlanDiagnosticCode;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class InvalidSchemaTextTests
{
    private const string Bad = "\\ud800";

    public static IEnumerable<TestCaseData> BadSchemas =>
    [
        Case("root_name", InvalidSchema, "",
            Closed("\"v\":{\"type\":\"string\"}", $",\"{Bad}\":1")),
        Case("property_name", InvalidSchema, "/properties",
            Closed($"\"{Bad}\":{{\"type\":\"string\"}}")),
        Case("escaped_name", InvalidSchema, "/properties/a~1b~0c/description",
            Closed($"\"a/b~c\":{{\"type\":\"string\",\"description\":\"{Bad}\"}}")),
        Case("type_value", InvalidSchema, "/properties/v/type",
            Closed($"\"v\":{{\"type\":\"{Bad}\"}}")),
        Case("description_value", InvalidSchema, "/properties/v/description",
            Closed($"\"v\":{{\"type\":\"string\",\"description\":\"{Bad}\"}}")),
        Case("annotation_value", InvalidSchema, "/properties/v/examples/1",
            Closed($"\"v\":{{\"type\":\"string\",\"examples\":[\"a\",\"{Bad}\"]}}")),
        Case("annotation_name", InvalidSchema, "/properties/v/default",
            Closed($"\"v\":{{\"type\":\"string\",\"default\":{{\"{Bad}\":1}}}}")),
        Case("required_value", InvalidSchema, "/required/0",
            Closed("\"v\":{\"type\":\"string\"}", $",\"required\":[\"{Bad}\"]")),
        Case("const_outside_enum", InvalidConstraint, "/properties/v/const",
            Closed($"\"v\":{{\"type\":\"string\",\"enum\":[\"a\"],\"const\":\"{Bad}\"}}")),
        Case("enum_of_a_number", InvalidConstraint, "/properties/v/enum/0",
            Closed($"\"v\":{{\"type\":\"integer\",\"enum\":[\"{Bad}\",\"a\"]}}")),
    ];

    [TestCaseSource(nameof(BadSchemas))]
    public void Compile_RefusesInvalidSchemaText(
        string schema,
        ToolEnvelopePlanDiagnosticCode code,
        string pointer)
    {
        DiagnosticsFor(schema).Should().Contain(diagnostic =>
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

        DiagnosticsFor(schema).Should().Contain(diagnostic =>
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
            Tool(Closed("\"v\":{\"type\":\"string\"}")),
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

    private static TestCaseData Case(
        string name,
        ToolEnvelopePlanDiagnosticCode code,
        string pointer,
        string schema) =>
        new TestCaseData(schema, code, pointer).SetName($"{{m}}_{name}");
}
