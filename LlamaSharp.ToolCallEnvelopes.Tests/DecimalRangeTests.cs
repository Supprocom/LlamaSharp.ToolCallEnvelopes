namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class DecimalRangeTests
{
    private const string Maximum = "79228162514264337593543950335";

    // decimal.TryParse rounds these onto the limits.
    private const string AboveMaximum = Maximum + ".4";

    [TestCase(Maximum, true)]
    [TestCase("-" + Maximum, true)]
    [TestCase(AboveMaximum, false)]
    [TestCase("-" + AboveMaximum, false)]
    [TestCase("1e-999999999", true)]
    public void Reply_MustLieExactlyInsideTheDecimalRange(string value, bool accepted)
    {
        var turn = Turn(string.Empty);

        turn.TryParse(Request(value), out _, out var error).Should().Be(accepted);

        if (!accepted)
            error!.Message.Should().Contain("and the .NET decimal range");
    }

    [TestCase("minimum", Maximum)]
    [TestCase("minimum", "-" + Maximum)]
    [TestCase("const", Maximum)]
    [TestCase("const", "-" + Maximum)]
    [TestCase("enum", Maximum)]
    [TestCase("enum", "-" + Maximum)]
    [TestCase("const", "1e-999999999")]
    public void Schema_AcceptsALimitOfTheDecimalRange(string keyword, string value)
    {
        Turn(Constraint(keyword, value))
            .TryParse(Request(value), out _, out _).Should().BeTrue();
    }

    [TestCase("minimum", AboveMaximum, "minimum must be a finite number")]
    [TestCase("minimum", "-" + AboveMaximum, "minimum must be a finite number")]
    [TestCase("const", AboveMaximum, "outside the .NET decimal range")]
    [TestCase("const", "-" + AboveMaximum, "outside the .NET decimal range")]
    [TestCase("enum", AboveMaximum, "outside the .NET decimal range")]
    [TestCase("enum", "-" + AboveMaximum, "outside the .NET decimal range")]
    public void Schema_RefusesAValueJustOutsideTheDecimalRange(
        string keyword,
        string value,
        string message)
    {
        Action compile = () => Turn(Constraint(keyword, value));

        compile.Should().Throw<ToolEnvelopePlanException>()
            .Which.Diagnostics.Should().ContainSingle()
            .Which.Message.Should().Contain(message);
    }

    private static string Constraint(string keyword, string value) =>
        keyword == "enum" ? $",\"enum\":[{value}]" : $",\"{keyword}\":{value}";

    private static string Request(string value) =>
        TestCatalog.ToolRequest("t", $"{{\"v\":{value}}}");

    private static ToolEnvelopeTurn Turn(string constraint)
    {
        var schema =
            "{\"type\":\"object\",\"properties\":{\"v\":{\"type\":\"number\""
            + constraint + "}},\"additionalProperties\":false}";
        return TestCatalog.Turn(tools: [ToolDefinition.Parse("t", "Test.", schema)]);
    }
}
