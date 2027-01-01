namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class NumberRefusalTests
{
    private const string Huge = "1234567890123456789012345678901234567890";

    [Test]
    public void ConstOverTheCharacterLimit_NamesTheValueTheLimitAndTheRemedy()
    {
        var diagnostic = Diagnostics("integer", "\"const\":12345", maximumCharacters: 4)
            .Should().ContainSingle().Which;

        diagnostic.Code.Should().Be(ToolEnvelopePlanDiagnosticCode.InvalidConstraint);
        diagnostic.JsonPointer.Should().Be("/properties/v/const");
        diagnostic.Message.Should().Contain("'12345' needs 5 characters")
            .And.Contain("MaxGeneratedNumberCharacters is 4")
            .And.Contain("ToolEnvelopePlanOptions.Limits")
            .And.Contain("shorten the value");
    }

    [TestCase("integer", "const", "\"const\":" + Huge, "/properties/v/const")]
    [TestCase("number", "const", "\"const\":" + Huge, "/properties/v/const")]
    [TestCase("integer", "enum", "\"enum\":[" + Huge + "]", "/properties/v/enum/0")]
    [TestCase("number", "enum", "\"enum\":[" + Huge + "]", "/properties/v/enum/0")]
    public void ValueOutsideTheDecimalRange_IsRefusedForThatReasonOnly(
        string type,
        string keyword,
        string constraint,
        string pointer)
    {
        var diagnostic = Diagnostics(type, constraint).Should().ContainSingle().Which;

        diagnostic.Code.Should().Be(ToolEnvelopePlanDiagnosticCode.InvalidConstraint);
        diagnostic.JsonPointer.Should().Be(pointer);
        diagnostic.Message.Should().Be(
            $"The {keyword} value '{Huge}' is outside the .NET decimal range that numbers are "
            + "limited to. Use a value inside that range, or declare the property as a string.");
    }

    [TestCase("integer")]
    [TestCase("number")]
    public void ConstAndEnumOutsideTheDecimalRange_AreNotAlsoCalledDifferent(string type)
    {
        var diagnostics = Diagnostics(type, "\"enum\":[" + Huge + "],\"const\":" + Huge);

        diagnostics.Select(diagnostic => diagnostic.JsonPointer)
            .Should().Equal("/properties/v/enum/0", "/properties/v/const");
    }

    [Test]
    public void EnumThatAlsoViolatesItsBounds_StillSaysNoValueSatisfiesThem()
    {
        var diagnostics = Diagnostics("integer", "\"enum\":[" + Huge + ",500],\"maximum\":10");

        diagnostics.Should().Contain(diagnostic =>
            diagnostic.Message == "No enum value satisfies the numeric bounds.");
    }

    [TestCase("integer", "\"const\":1.5")]
    [TestCase("integer", "\"enum\":[1.5]")]
    [TestCase("number", "\"const\":\"1\"")]
    public void ValueOfAnotherType_KeepsTheTypeMessage(string type, string constraint)
    {
        Diagnostics(type, constraint).Should().Contain(diagnostic =>
            diagnostic.Message.EndsWith(
                $"value does not match declared type {type}.",
                StringComparison.Ordinal));
    }

    // The limit applies to the reply's own characters, so the longer spelling is refused.
    [TestCase("\"const\":12345E-9")]
    [TestCase("\"enum\":[12345E-9]")]
    public void LiteralShorterAsDeclared_IsKeptAsWritten(string constraint)
    {
        var turn = Turn("number", constraint, maximumCharacters: 8);

        turn.Grammar.Should().Contain("\"12345E-9\"");
        turn.TryParse(Request("12345E-9"), out _, out _).Should().BeTrue();
        turn.TryParse(Request("0.000012345"), out _, out var error).Should().BeFalse();
        error!.Message.Should().Contain("within 8 characters");
    }

    [TestCase("number", "0.0011", "0.0019", 8)]
    [TestCase("number", "-0.0019", "-0.0011", 8)]
    [TestCase("number", "1e-70", "2e-70", 128)]
    [TestCase("number", "99.91", "99.99", 4)]
    [TestCase("number", "100.1", "100.9", 4)]
    [TestCase("integer", "1.2", "1.8", 128)]
    [TestCase("integer", "10000", null, 4)]
    [TestCase("integer", null, "-1000", 4)]
    public void RangeThatNoWritableNumberFitsIn_IsRefused(
        string type,
        string? minimum,
        string? maximum,
        int maximumCharacters)
    {
        var diagnostic = Diagnostics(type, Range(minimum, maximum), maximumCharacters)
            .Should().ContainSingle().Which;

        diagnostic.Code.Should().Be(ToolEnvelopePlanDiagnosticCode.InvalidConstraint);
        diagnostic.JsonPointer.Should().Be("/properties/v");
        diagnostic.Message.Should().StartWith($"No {type} with minimum ")
            .And.Contain($"MaxGeneratedNumberCharacters is {maximumCharacters}")
            .And.Contain("Widen the range");
        if (minimum is null)
            diagnostic.Message.Should().Contain($"minimum none and maximum {maximum}");
        if (maximum is null)
            diagnostic.Message.Should().Contain($"minimum {minimum} and maximum none");
    }

    // The model could start an optional property and not finish it, so it's refused as well.
    [TestCase("")]
    [TestCase("\"v\"")]
    public void RangeThatNoWritableNumberFitsIn_IsRefusedForOptionalAndRequired(string required)
    {
        var schema =
            "{\"type\":\"object\",\"properties\":{\"v\":{\"type\":\"integer\","
            + Range("1.2", "1.8") + "}},\"required\":[" + required
            + "],\"additionalProperties\":false}";

        Action compile = () => TestCatalog.Plan(tools: [ToolDefinition.Parse("t", "Test.", schema)]);

        compile.Should().Throw<ToolEnvelopePlanException>()
            .Which.Diagnostics.Should().ContainSingle()
            .Which.Message.Should().StartWith("No integer with minimum 1.2 and maximum 1.8");
    }

    [TestCase("number", "0.001", "0.001", 8, "0.001")]
    [TestCase("number", "0.001", "0.0019", 8, "0.001")]
    [TestCase("number", "-0.0019", "-0.001", 8, "-0.001")]
    [TestCase("number", "0.0019", "0.002", 8, "0.002")]
    [TestCase("number", "0", "1e-70", 128, "0")]
    [TestCase("number", "99.91", "100", 4, "100")]
    [TestCase("number", "100.1", "101", 4, "101")]
    [TestCase("integer", "1.2", "2", 128, "2")]
    [TestCase("integer", "9999", null, 4, "9999")]
    [TestCase("integer", null, "-999", 4, "-999")]
    public void RangeWithExactlyOneWritableNumber_Compiles(
        string type,
        string? minimum,
        string? maximum,
        int maximumCharacters,
        string value)
    {
        var turn = Turn(type, Range(minimum, maximum), maximumCharacters);

        GrammarMatcher.Matches(turn.Grammar, "root", Request(value)).Should().BeTrue();
        turn.TryParse(Request(value), out _, out _).Should().BeTrue();
    }

    [Test]
    public void EnumInsideARangeThatNoWritableNumberFitsIn_StillCompiles()
    {
        var turn = Turn("number", Range("0.0011", "0.0019") + ",\"enum\":[0.0015]", 8);

        turn.TryParse(Request("0.0015"), out _, out _).Should().BeTrue();
    }

    private static string Range(string? minimum, string? maximum) => string.Join(
        ',',
        new[] { ("minimum", minimum), ("maximum", maximum) }
            .Where(bound => bound.Item2 is not null)
            .Select(bound => $"\"{bound.Item1}\":{bound.Item2}"));

    private static IReadOnlyList<ToolEnvelopePlanDiagnostic> Diagnostics(
        string type,
        string constraint,
        int maximumCharacters = 128)
    {
        Action compile = () => Turn(type, constraint, maximumCharacters);
        return compile.Should().Throw<ToolEnvelopePlanException>().Which.Diagnostics;
    }

    private static string Request(string value) =>
        TestCatalog.ToolRequest("t", $"{{\"v\":{value}}}");

    private static ToolEnvelopeTurn Turn(string type, string constraint, int maximumCharacters)
    {
        var schema =
            $"{{\"type\":\"object\",\"properties\":{{\"v\":{{\"type\":\"{type}\","
            + $"{constraint}}}}},\"additionalProperties\":false}}";
        return TestCatalog.Turn(
            tools: [ToolDefinition.Parse("t", "Test.", schema)],
            limits: ToolEnvelopeLimits.Constrained with
            {
                MaxGeneratedNumberCharacters = maximumCharacters,
            });
    }
}
