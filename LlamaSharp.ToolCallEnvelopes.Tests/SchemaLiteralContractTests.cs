namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class SchemaLiteralContractTests
{
    [Test]
    public void Compile_RejectsUnpairedSurrogatesInEveryStringLiteralConstraint(
        [Values("enum", "const")] string keyword,
        [Values("\\uD800", "\\uDC00")] string escapedCodeUnit)
    {
        var constraint = keyword == "enum"
            ? $"\"enum\":[\"{escapedCodeUnit}\"]"
            : $"\"const\":\"{escapedCodeUnit}\"";
        var schema = Closed($"\"value\":{{\"type\":\"string\",{constraint}}}");

        var diagnostics = TestCatalog.DiagnosticsFor(schema);
        var expectedPointer = keyword == "enum"
            ? "/properties/value/enum/0"
            : "/properties/value/const";
        var expectedCodeUnit = escapedCodeUnit[2..];
        diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolEnvelopePlanDiagnosticCode.InvalidConstraint
            && diagnostic.JsonPointer == expectedPointer
            && diagnostic.Message.Contains("valid Unicode scalar sequence", StringComparison.Ordinal)
            && diagnostic.Message.Contains(
                expectedCodeUnit,
                StringComparison.OrdinalIgnoreCase));
    }

    [TestCase("enum", "integer", "10000", "1E4")]
    [TestCase("enum", "integer", "-10000", "-1E4")]
    [TestCase("enum", "number", "0.0001", "1E-4")]
    [TestCase("const", "integer", "10000", "1E4")]
    [TestCase("const", "integer", "-10000", "-1E4")]
    [TestCase("const", "number", "0.0001", "1E-4")]
    public void Compile_WritesTheShortestExactNumberWhenItsDigitsDontFitTheLimit(
        string keyword,
        string type,
        string declared,
        string canonical)
    {
        var constraint = keyword == "enum"
            ? $"\"enum\":[{declared}]"
            : $"\"const\":{declared}";
        var schema = Closed($"\"value\":{{\"type\":\"{type}\",{constraint}}}", required: true);
        var turn = Turn(schema, maximumNumberCharacters: 4);

        turn.Grammar.Should().Contain(canonical).And.NotContain(declared);
        turn.Prompt[0].Content.Should().Contain(canonical).And.NotContain(declared);
        turn.Parse(TestCatalog.ToolRequest("t", $"{{\"value\":{canonical}}}"))
            .Should().BeOfType<ToolEnvelopeOutcome.ToolRequest>();
        turn.ErrorFor(TestCatalog.ToolRequest("t", $"{{\"value\":{declared}}}")).Code
            .Should().Be(ToolEnvelopeErrorCode.SchemaViolation);
    }

    [TestCase("\"enum\":[1000,2000]", "1000", 1000)]
    [TestCase("\"enum\":[1e3,2000]", "1000", 1000)]
    [TestCase("\"const\":2000000000", "2000000000", 2_000_000_000)]
    [TestCase("\"const\":-20000.0", "-20000", -20_000)]
    [TestCase("\"const\":0", "0", 0)]
    public void Compile_WritesAWholeNumberInDigitsThatGetInt32Reads(
        string constraint,
        string written,
        int value)
    {
        var turn = Turn(
            Closed($"\"value\":{{\"type\":\"integer\",{constraint}}}", required: true),
            ToolEnvelopeLimits.Constrained.MaxGeneratedNumberCharacters);
        var reply = TestCatalog.ToolRequest("t", $"{{\"value\":{written}}}");

        GrammarMatcher.Matches(turn.Grammar, "root", reply).Should().BeTrue();
        turn.Prompt[0].Content.Should().Contain(written);
        turn.Parse(reply).Should().BeOfType<ToolEnvelopeOutcome.ToolRequest>()
            .Which.Calls[0].Arguments.GetProperty("value").GetInt32().Should().Be(value);
    }

    [Test]
    public void Compile_TakesTheSchemasOwnSpellingWhenOnlyThatFitsTheLimit()
    {
        var schema = Closed("\"value\":{\"type\":\"integer\",\"const\":12e3}", required: true);

        Turn(schema, maximumNumberCharacters: 4).Grammar.Should().Contain("\"12e3\"");
    }

    [Test]
    public void Compile_RejectsNumericLiteralWhenNoExactRepresentationFitsTheLimit(
        [Values("enum", "const")] string keyword,
        [Values("integer", "number")] string type)
    {
        var constraint = keyword == "enum"
            ? "\"enum\":[12345]"
            : "\"const\":12345";
        var schema = Closed($"\"value\":{{\"type\":\"{type}\",{constraint}}}");

        Action compile = () => Turn(schema, maximumNumberCharacters: 4);

        compile.Should().Throw<ToolEnvelopePlanException>()
            .Which.Diagnostics.Should().Contain(diagnostic =>
                diagnostic.Code == ToolEnvelopePlanDiagnosticCode.InvalidConstraint
                && diagnostic.JsonPointer.StartsWith("/properties/value", StringComparison.Ordinal)
                && diagnostic.Message.Contains(
                    nameof(ToolEnvelopeLimits.MaxGeneratedNumberCharacters),
                    StringComparison.Ordinal));
    }

    [Test]
    public void Compile_RefusesANumericEnumMemberOverTheCharacterLimit()
    {
        var schema = Closed(
            "\"value\":{\"type\":\"integer\",\"enum\":[12345,2]}",
            required: true);

        Action compile = () => Turn(schema, maximumNumberCharacters: 4);

        var diagnostic = compile.Should().Throw<ToolEnvelopePlanException>()
            .Which.Diagnostics.Should().ContainSingle().Which;
        diagnostic.Code.Should().Be(ToolEnvelopePlanDiagnosticCode.InvalidConstraint);
        diagnostic.JsonPointer.Should().Be("/properties/value/enum/0");
        diagnostic.Message.Should().Contain("'12345'")
            .And.Contain("MaxGeneratedNumberCharacters is 4")
            .And.Contain("ToolEnvelopePlanOptions.Limits")
            .And.Contain("shorten the value");
    }

    [Test]
    public void Compile_KeepsEveryNumericEnumMemberThatFitsTheCharacterLimit()
    {
        var schema = Closed(
            "\"value\":{\"type\":\"integer\",\"enum\":[1234,2]}",
            required: true);

        var turn = Turn(schema, maximumNumberCharacters: 4);

        turn.Grammar.Should().Contain("\"1234\"").And.Contain("\"2\"");
        turn.Parse(TestCatalog.ToolRequest("t", "{\"value\":1234}"))
            .Should().BeOfType<ToolEnvelopeOutcome.ToolRequest>();
    }

    private static ToolEnvelopeTurn Turn(string schema, int maximumNumberCharacters) =>
        TestCatalog.Turn(
            ToolChoice.Required,
            tools: [TestCatalog.Tool(schema)],
            limits: ToolEnvelopeLimits.Constrained with
            {
                MaxGeneratedNumberCharacters = maximumNumberCharacters,
            });

    private static string Closed(string properties, bool required = false) =>
        TestCatalog.Closed(properties, required ? ",\"required\":[\"value\"]" : "");
}
