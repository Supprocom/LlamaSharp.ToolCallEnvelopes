namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class EnumRepresentationTests
{
    private const string Long = "1.000000000000000000000000000000000000001";

    [Test]
    public void Compile_RefusesAStringEnumValueOverThePlanLimit()
    {
        var diagnostics = Diagnostics(
            "string",
            "\"enum\":[\"ab\",\"abcdef\"]",
            ToolEnvelopeLimits.Constrained with { MaxGeneratedStringCharacters = 4 });

        var diagnostic = diagnostics.Should().ContainSingle().Which;
        diagnostic.Code.Should().Be(ToolEnvelopePlanDiagnosticCode.InvalidConstraint);
        diagnostic.JsonPointer.Should().Be("/properties/v/enum/1");
        diagnostic.Message.Should().Contain("'abcdef'")
            .And.Contain("needs 6 characters")
            .And.Contain("MaxGeneratedStringCharacters is 4")
            .And.Contain("ToolEnvelopePlanOptions.Limits");
    }

    [Test]
    public void Compile_RefusesANumericEnumValueOverThePlanLimit()
    {
        var diagnostics = Diagnostics(
            "integer",
            "\"enum\":[2,12345]",
            ToolEnvelopeLimits.Constrained with { MaxGeneratedNumberCharacters = 4 });

        var diagnostic = diagnostics.Should().ContainSingle().Which;
        diagnostic.JsonPointer.Should().Be("/properties/v/enum/1");
        diagnostic.Message.Should().Contain("MaxGeneratedNumberCharacters is 4");
    }

    [Test]
    public void Compile_NamesAStringConstOverThePlanLimit()
    {
        var diagnostics = Diagnostics(
            "string",
            "\"const\":\"abcdef\",\"maxLength\":10",
            ToolEnvelopeLimits.Constrained with { MaxGeneratedStringCharacters = 4 });

        var diagnostic = diagnostics.Should().ContainSingle().Which;
        diagnostic.JsonPointer.Should().Be("/properties/v/const");
        diagnostic.Message.Should().Contain("MaxGeneratedStringCharacters is 4");
    }

    [TestCase("enum", "\"enum\":[" + Long + "]")]
    [TestCase("const", "\"const\":" + Long)]
    public void Literal_KeepsEveryDigit(string keyword, string constraint)
    {
        var turn = Turn("number", constraint);

        turn.Grammar.Should().Contain(Long, keyword);
        turn.AcceptsValue(Long).Should().BeTrue();
        turn.AcceptsValue("1").Should().BeFalse();
    }

    [Test]
    public void Literal_AcceptsTheDeclaredTextAndTheGrammarText(
        [Values("const", "enum")] string keyword,
        [Values(
            "1e-999999999",
            "0.12345678901234567890123456789012345",
            "-12345.678901234567890123456789012345")]
        string declared)
    {
        var turn = Turn("number", Literal(keyword, declared));
        var generated = System.Text.RegularExpressions.Regex.Match(
            turn.Grammar,
            "t0-schema-1 ::= \"([^\"]*)\"").Groups[1].Value;

        generated.Should().NotBeEmpty();
        turn.AcceptsValue(declared).Should().BeTrue("declared " + declared);
        turn.AcceptsValue(generated).Should().BeTrue("generated " + generated);
    }

    // decimal cannot hold a 40-digit integer, so the number range rule refuses the schema.
    [TestCase("const", "/properties/v/const")]
    [TestCase("enum", "/properties/v/enum/0")]
    public void Compile_RefusesAnIntegerOutsideTheDecimalRange(string keyword, string pointer)
    {
        var constraint = Literal(keyword, "1234567890123456789012345678901234567890");

        foreach (var type in new[] { "integer", "number" })
        {
            Diagnostics(type, constraint, ToolEnvelopeLimits.Constrained)
                .Should().Contain(diagnostic =>
                    diagnostic.Code == ToolEnvelopePlanDiagnosticCode.InvalidConstraint
                    && diagnostic.JsonPointer == pointer);
        }
    }

    [Test]
    public void Compile_LeavesOutValuesThatTheSchemaItselfExcludes()
    {
        var limits = ToolEnvelopeLimits.Constrained with { MaxGeneratedStringCharacters = 4 };

        var turn = Turn("string", "\"enum\":[\"ab\",\"abcdef\"],\"maxLength\":3", limits);

        turn.Grammar.Should().NotContain("abcdef");
    }

    private static string Literal(string keyword, string value) =>
        keyword == "enum" ? $"\"enum\":[{value}]" : $"\"const\":{value}";

    private static IReadOnlyList<ToolEnvelopePlanDiagnostic> Diagnostics(
        string type,
        string constraint,
        ToolEnvelopeLimits limits) =>
        TestCatalog.DiagnosticsFor(TestCatalog.Closed(Property(type, constraint)), limits);

    private static string Property(string type, string constraint) =>
        $"\"v\":{{\"type\":\"{type}\",{constraint}}}";

    private static ToolEnvelopeTurn Turn(
        string type,
        string constraint,
        ToolEnvelopeLimits? limits = null) =>
        TestCatalog.Turn(
            tools: [TestCatalog.Tool(TestCatalog.Closed(Property(type, constraint)))],
            limits: limits);
}
