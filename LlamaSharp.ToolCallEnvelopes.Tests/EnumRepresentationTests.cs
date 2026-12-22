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
        turn.TryParse(Request(Long), out _, out _).Should().BeTrue();
        turn.TryParse(Request("1"), out _, out _).Should().BeFalse();
    }

    public static IEnumerable<TestCaseData> RoundTrips
    {
        get
        {
            foreach (var keyword in new[] { "const", "enum" })
            {
                yield return RoundTrip(keyword, "tiny_exponent", "1e-999999999");
                yield return RoundTrip(
                    keyword,
                    "long_fraction",
                    "0.12345678901234567890123456789012345");
                yield return RoundTrip(
                    keyword,
                    "long_mixed_number",
                    "-12345.678901234567890123456789012345");
            }
        }
    }

    [TestCaseSource(nameof(RoundTrips))]
    public void Literal_AcceptsTheDeclaredTextAndTheGrammarText(string keyword, string declared)
    {
        var turn = Turn("number", Literal(keyword, declared));
        var generated = System.Text.RegularExpressions.Regex.Match(
            turn.Grammar,
            "t0-schema-1 ::= \"([^\"]*)\"").Groups[1].Value;

        generated.Should().NotBeEmpty();
        turn.TryParse(Request(declared), out _, out _).Should().BeTrue("declared " + declared);
        turn.TryParse(Request(generated), out _, out _).Should().BeTrue("generated " + generated);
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

    private static TestCaseData RoundTrip(string keyword, string name, string declared) =>
        new TestCaseData(keyword, declared).SetName($"{{m}}_{keyword}_{name}");

    private static IReadOnlyList<ToolEnvelopePlanDiagnostic> Diagnostics(
        string type,
        string constraint,
        ToolEnvelopeLimits limits)
    {
        Action compile = () => Turn(type, constraint, limits);
        return compile.Should().Throw<ToolEnvelopePlanException>().Which.Diagnostics;
    }

    private static string Request(string value) =>
        TestCatalog.ToolRequest("t", $"{{\"v\":{value}}}");

    private static ToolEnvelopeTurn Turn(
        string type,
        string constraint,
        ToolEnvelopeLimits? limits = null)
    {
        var schema =
            $"{{\"type\":\"object\",\"properties\":{{\"v\":{{\"type\":\"{type}\","
            + $"{constraint}}}}},\"additionalProperties\":false}}";
        return TestCatalog.Turn(
            tools: [ToolDefinition.Parse("t", "Test.", schema)],
            limits: limits);
    }
}
