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
