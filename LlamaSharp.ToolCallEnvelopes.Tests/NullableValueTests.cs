using System.Text.Json;
using System.Text.Json.Schema;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

// A type list of one type and "null" says that the value may be null.
[TestFixture]
public sealed class NullableValueTests
{
    public static IEnumerable<TestCaseData> Kinds
    {
        get
        {
            yield return Kind("string", "", "\"a\"");
            yield return Kind("integer", ",\"minimum\":1", "3");
            yield return Kind("number", "", "1.5");
            yield return Kind("boolean", "", "true");
            yield return Kind(
                "object",
                ",\"properties\":{\"x\":{\"type\":\"integer\"}},\"required\":[\"x\"],"
                + "\"additionalProperties\":false",
                "{\"x\":1}");
            yield return Kind("array", ",\"items\":{\"type\":\"string\"}", "[\"a\"]");
        }
    }

    [TestCaseSource(nameof(Kinds))]
    public void ATypeListWithNull_AcceptsNullAndAValue(string type, string keywords, string value)
    {
        var shown = type == "array" ? "null or array of string" : type + " or null";

        foreach (var list in new[] { $"[\"{type}\",\"null\"]", $"[\"null\",\"{type}\"]" })
        {
            var turn = Turn($"{{\"type\":{list}{keywords}}}");

            AssertAccepted(turn, "null");
            AssertAccepted(turn, value);
            turn.Prompt[0].Content.Should().Contain($"arg $[\"v\"]: {shown}, required");
        }
    }

    [TestCaseSource(nameof(Kinds))]
    public void ATypeWithoutNull_StillRefusesNull(string type, string keywords, string value)
    {
        var turn = Turn($"{{\"type\":\"{type}\"{keywords}}}");

        AssertRefused(turn, "null");
        AssertAccepted(turn, value);
        turn.Prompt[0].Content.Should().NotContain(" or null");
    }

    [TestCase("\"integer\",\"minimum\":1", "0")]
    [TestCase("\"integer\"", "\"three\"")]
    [TestCase("\"boolean\"", "0")]
    public void ALimitOrType_StillAppliesToAValueThatIsNotNull(string type, string value)
    {
        var comma = type.IndexOf(',', StringComparison.Ordinal);
        var name = comma < 0 ? type : type[..comma];
        var keywords = comma < 0 ? string.Empty : type[comma..];
        var turn = Turn($"{{\"type\":[{name},\"null\"]{keywords}}}");

        turn.TryParse(Request(value), out _, out var error).Should().BeFalse();
        error!.Code.Should().Be(ToolEnvelopeErrorCode.SchemaViolation);
    }

    [TestCase("string", "\"C\"", "\"K\"", "\"C\",\"F\"")]
    [TestCase("integer", "2", "3", "1,2")]
    [TestCase("number", "1.5", "2", "1.5,2.5")]
    [TestCase("boolean", "true", "false", "true")]
    public void AnEnum_AllowsNullOnlyWhereItHoldsIt(
        string type,
        string listed,
        string unlisted,
        string values)
    {
        var listing = Turn($"{{\"type\":[\"{type}\",\"null\"],\"enum\":[{values},null]}}");
        var lacking = Turn($"{{\"type\":[\"{type}\",\"null\"],\"enum\":[{values}]}}");

        AssertAccepted(listing, "null");
        AssertAccepted(listing, listed);
        AssertRefused(listing, unlisted);
        AssertAccepted(lacking, listed);
        AssertRefused(lacking, "null");
        listing.Prompt[0].Content.Should()
            .Contain($"{type} or null, required, one of [{values},null]");
        lacking.Prompt[0].Content.Should().Contain($"{type}, required, one of [{values}]");
    }

    [Test]
    public void AnEnumWhoseTextsTheLengthExcludes_KeepsNull()
    {
        var turn = Turn("{\"type\":[\"string\",\"null\"],\"enum\":[\"long\",null],\"maxLength\":1}");

        AssertAccepted(turn, "null");
        AssertRefused(turn, "\"long\"");
    }

    [Test]
    public void AConst_DecidesAboutNull()
    {
        var onlyNull = Turn("{\"type\":[\"string\",\"null\"],\"const\":null}");
        var onlyText = Turn("{\"type\":[\"string\",\"null\"],\"const\":\"a\"}");

        AssertAccepted(onlyNull, "null");
        AssertRefused(onlyNull, "\"a\"");
        AssertAccepted(onlyText, "\"a\"");
        AssertRefused(onlyText, "null");
        onlyNull.Prompt[0].Content.Should().Contain("string or null, required, exactly null");
        onlyText.Prompt[0].Content.Should().Contain("string, required, exactly \"a\"");
    }

    [TestCase("enum", "\"enum\":[\"a\",null]", "/properties/v/enum/1")]
    [TestCase("const", "\"const\":null", "/properties/v/const")]
    public void ANullLiteralUnderATypeWithoutNull_IsRefused(
        string keyword,
        string constraint,
        string pointer)
    {
        var diagnostics = Diagnostics($"{{\"type\":\"string\",{constraint}}}");

        diagnostics.Should().Contain(
            diagnostic => diagnostic.Code == ToolEnvelopePlanDiagnosticCode.InvalidConstraint
                          && diagnostic.JsonPointer == pointer,
            keyword);
    }

    [Test]
    public void ArrayEntries_MayBeNull()
    {
        var turn = Turn("{\"type\":\"array\",\"items\":{\"type\":[\"integer\",\"null\"]}}");

        AssertAccepted(turn, "[1,null,2]");
        AssertRefused(turn, "null");
        turn.Prompt[0].Content.Should()
            .Contain("arg $[\"v\"]: array of integer or null, required")
            .And.Contain("item $[\"v\"][]: integer or null");
    }

    [Test]
    public void AListThatMayBeNull_WithEntriesThatMayBeNull_SaysBoth()
    {
        var turn = Turn(
            "{\"type\":[\"array\",\"null\"],\"items\":{\"type\":[\"integer\",\"null\"]}}");

        AssertAccepted(turn, "null");
        AssertAccepted(turn, "[null]");
        turn.Prompt[0].Content.Should()
            .Contain("arg $[\"v\"]: null or array of integer or null, required");
    }

    [Test]
    public void AReferencedDefinition_MayAllowNull()
    {
        var turn = TestCatalog.Turn(
            ToolChoice.Required,
            tools:
            [
                ToolDefinition.Parse(
                    "t",
                    "Test.",
                    "{\"type\":\"object\",\"$defs\":{\"d\":{\"type\":[\"integer\",\"null\"]}},"
                    + "\"properties\":{\"v\":{\"$ref\":\"#/$defs/d\"}},\"required\":[\"v\"],"
                    + "\"additionalProperties\":false}"),
            ]);

        AssertAccepted(turn, "null");
        AssertAccepted(turn, "4");
        turn.Prompt[0].Content.Should().Contain("arg $[\"v\"]: integer or null, required");
    }

    [Test]
    public void APropertyOfAnObjectThatMayBeNull_IsRequiredOnlyWithItsParent()
    {
        var turn = Turn(
            "{\"type\":[\"object\",\"null\"],\"properties\":{\"x\":{\"type\":\"integer\"}},"
            + "\"required\":[\"x\"],\"additionalProperties\":false}");

        turn.Prompt[0].Content.Should()
            .Contain("arg $[\"v\"][\"x\"]: integer, required when its parent is present");
    }

    [Test]
    public void ASavedCallWithNull_EntersTheHistory()
    {
        var plan = TestCatalog.Plan(tools: [Tool("{\"type\":[\"integer\",\"null\"]}")]);
        var call = plan.CreateCall(0, "t", TestCatalog.Json("{\"v\":null}"));

        var turn = plan.CreateTurn(
            "Policy.",
            [ToolMessage.User("Go."), ToolMessage.AssistantCalls([call])]);

        turn.Prompt[^1].Content.Should().Contain("\"arguments\":{\"v\":null}");
    }

    [TestCase("[\"string\",\"integer\"]")]
    [TestCase("[\"integer\"]")]
    [TestCase("[\"null\"]")]
    [TestCase("[\"null\",\"null\"]")]
    [TestCase("[\"integer\",\"null\",\"string\"]")]
    [TestCase("[\"date\",\"null\"]")]
    [TestCase("[1,\"null\"]")]
    [TestCase("[]")]
    public void AnyOtherTypeList_IsRefusedAndTheMessageSaysWhatIsAccepted(string list)
    {
        var diagnostic = Diagnostics($"{{\"type\":{list}}}").Should().ContainSingle().Which;

        diagnostic.Code.Should().Be(ToolEnvelopePlanDiagnosticCode.InvalidSchema);
        diagnostic.JsonPointer.Should().Be("/properties/v/type");
        diagnostic.Message.Should().Contain("[\"integer\",\"null\"]")
            .And.Contain("JsonSerializerOptions.Strict");
    }

    [Test]
    public void ArgumentsThatMayBeNull_AreRefusedAndTheMessageNamesTheSetting()
    {
        Action compile = () => ToolEnvelopePlan.Compile(
        [
            ToolDefinition.Parse(
                "t",
                "Test.",
                "{\"type\":[\"object\",\"null\"],\"properties\":{},\"additionalProperties\":false}"),
        ]);

        var diagnostic = compile.Should().Throw<ToolEnvelopePlanException>()
            .Which.Diagnostics.Should().ContainSingle().Which;
        diagnostic.Code.Should().Be(ToolEnvelopePlanDiagnosticCode.InvalidSchema);
        diagnostic.JsonPointer.Should().Be("/type");
        diagnostic.Message.Should().Contain("TreatNullObliviousAsNonNullable = true");
    }

    [Test]
    public void AnEnumOfTextsWithoutAType_IsATextEnum()
    {
        var turn = Turn("{\"enum\":[\"C\",\"F\"]}");
        var nullable = Turn("{\"enum\":[\"C\",\"F\",null]}");

        AssertAccepted(turn, "\"C\"");
        AssertRefused(turn, "null");
        AssertRefused(turn, "\"K\"");
        AssertAccepted(nullable, "null");
        AssertAccepted(nullable, "\"F\"");
        nullable.Prompt[0].Content.Should().Contain("arg $[\"v\"]: string or null, required");
    }

    [TestCase("{\"enum\":[1,2]}")]
    [TestCase("{\"enum\":[\"a\",1]}")]
    [TestCase("{\"enum\":[null]}")]
    [TestCase("{\"enum\":[]}")]
    [TestCase("{\"const\":\"a\"}")]
    public void AnyOtherNodeWithoutAType_IsStillRefused(string value)
    {
        Diagnostics(value).Should().Contain(diagnostic =>
            diagnostic.Code == ToolEnvelopePlanDiagnosticCode.InvalidSchema
            && diagnostic.JsonPointer == "/properties/v/type");
    }

    [Test]
    public void ASchemaThatDotNetGenerates_CompilesAndTakesNullWhereTheTypeDoes()
    {
        var options = new JsonSerializerOptions(JsonSerializerOptions.Strict)
        {
            TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
            Converters = { new JsonStringEnumConverter<Unit>() },
        };
        var schema = options.GetJsonSchemaAsNode(
            typeof(Forecast),
            new JsonSchemaExporterOptions { TreatNullObliviousAsNonNullable = true });
        // The generator writes a text enum without a type.
        schema["properties"]!["Unit"]!["type"].Should().BeNull();
        schema["properties"]!["Unit"]!["enum"].Should().NotBeNull();

        var turn = TestCatalog.Turn(
            ToolChoice.Required,
            tools: [ToolDefinition.Parse("forecast", "Forecasts.", schema.ToJsonString())]);

        var nulls = "{\"City\":\"Zagreb\",\"Days\":null,\"Note\":null,\"Alerts\":null,"
                    + "\"Limit\":null,\"Unit\":\"Celsius\",\"Second\":null,\"Home\":null,"
                    + "\"Hours\":[1,null]}";
        var values = "{\"City\":\"Zagreb\",\"Days\":2,\"Note\":\"a\",\"Alerts\":true,"
                     + "\"Limit\":1.5,\"Unit\":\"Fahrenheit\",\"Second\":\"Celsius\","
                     + "\"Home\":{\"Street\":\"b\",\"Number\":null},\"Hours\":[]}";
        foreach (var arguments in new[] { nulls, values })
        {
            var request = TestCatalog.ToolRequest("forecast", arguments);

            var call = turn.Parse(request).Should().BeOfType<ToolEnvelopeOutcome.ToolRequest>()
                .Which.Calls.Should().ContainSingle().Which;
            call.Arguments.Deserialize<Forecast>(options).Should().NotBeNull();
            GrammarMatcher.Matches(turn.Grammar, "root", request).Should().BeTrue(arguments);
        }

        foreach (var (name, was) in new[] { ("City", "\"Zagreb\""), ("Unit", "\"Celsius\"") })
        {
            var arguments = nulls.Replace(
                $"\"{name}\":{was}", $"\"{name}\":null", StringComparison.Ordinal);

            turn.TryParse(TestCatalog.ToolRequest("forecast", arguments), out _, out _)
                .Should().BeFalse(name);
        }

        turn.Prompt[0].Content.Should()
            .Contain("arg $[\"Days\"]: integer or null, required")
            .And.Contain("arg $[\"Note\"]: string or null, required")
            .And.Contain("arg $[\"Alerts\"]: boolean or null, required")
            .And.Contain("arg $[\"Limit\"]: number or null, required")
            .And.Contain("arg $[\"Second\"]: string or null, required")
            .And.Contain("arg $[\"Home\"]: object or null, required")
            .And.Contain("item $[\"Hours\"][]: integer or null");
    }

    [Test]
    public void AMissingValueAndANullValue_AreReadDifferently()
    {
        var plan = TestCatalog.Plan(
            tools:
            [
                ToolDefinition.Parse(
                    "t",
                    "Test.",
                    "{\"type\":\"object\",\"properties\":{\"Days\":{\"type\":[\"integer\",\"null\"]}},"
                    + "\"additionalProperties\":false}"),
            ]);

        plan.CreateCall(0, "t", TestCatalog.Json("{}"))
            .Arguments.Deserialize<Optional>()!.Days.Should().Be(3);
        plan.CreateCall(0, "t", TestCatalog.Json("{\"Days\":null}"))
            .Arguments.Deserialize<Optional>()!.Days.Should().BeNull();
    }

    private static TestCaseData Kind(string type, string keywords, string value) =>
        new TestCaseData(type, keywords, value).SetName($"{{m}}_{type}");

    private static ToolDefinition Tool(string value) => ToolDefinition.Parse(
        "t",
        "Test.",
        "{\"type\":\"object\",\"properties\":{\"v\":" + value + "},\"required\":[\"v\"],"
        + "\"additionalProperties\":false}");

    private static ToolEnvelopeTurn Turn(string value) =>
        TestCatalog.Turn(ToolChoice.Required, tools: [Tool(value)]);

    private static IReadOnlyList<ToolEnvelopePlanDiagnostic> Diagnostics(string value)
    {
        Action compile = () => Turn(value);

        return compile.Should().Throw<ToolEnvelopePlanException>().Which.Diagnostics;
    }

    private static string Request(string value) =>
        TestCatalog.ToolRequest("t", $"{{\"v\":{value}}}");

    private static void AssertAccepted(ToolEnvelopeTurn turn, string value)
    {
        turn.TryParse(Request(value), out _, out var error).Should().BeTrue(value + error?.Message);
        GrammarMatcher.Matches(turn.Grammar, "root", Request(value)).Should().BeTrue(value);
    }

    private static void AssertRefused(ToolEnvelopeTurn turn, string value)
    {
        turn.TryParse(Request(value), out _, out var error).Should().BeFalse(value);
        error!.Code.Should().Be(ToolEnvelopeErrorCode.SchemaViolation);
        GrammarMatcher.Matches(turn.Grammar, "root", Request(value)).Should().BeFalse(value);
    }

    private enum Unit
    {
        Celsius,
        Fahrenheit,
    }

    private sealed record Address(string Street, int? Number);

    private sealed record Forecast(
        string City,
        int? Days,
        string? Note,
        bool? Alerts,
        decimal? Limit,
        Unit Unit,
        Unit? Second,
        Address? Home,
        List<int?> Hours);

    private sealed record Optional(int? Days = 3);
}
