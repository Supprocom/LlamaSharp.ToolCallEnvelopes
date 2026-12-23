namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class CountKeywordTests
{
    [TestCase("5.0", 5)]
    [TestCase("1e1", 10)]
    [TestCase("1E+1", 10)]
    [TestCase("500e-2", 5)]
    [TestCase("-0.0", 0)]
    public void Compile_ReadsACountWithAZeroFractionAsAnInteger(string written, int count)
    {
        var text = Turn($$"""{"type":"string","maxLength":{{written}}}""");
        var array = Turn($$"""{"type":"array","items":{"type":"null"},"maxItems":{{written}}}""");

        Accepts(text, $"\"{new string('a', count)}\"").Should().BeTrue();
        Accepts(text, $"\"{new string('a', count + 1)}\"").Should().BeFalse();
        Accepts(array, Nulls(count)).Should().BeTrue();
        Accepts(array, Nulls(count + 1)).Should().BeFalse();
    }

    [TestCase("""{"type":"string","minLength":2.0}""", "\"ab\"", "\"a\"")]
    [TestCase("""{"type":"array","items":{"type":"null"},"minItems":2e0}""", "[null,null]", "[null]")]
    public void Compile_AppliesAMinimumWrittenWithAZeroFraction(
        string schema,
        string accepted,
        string refused)
    {
        var turn = Turn(schema);

        Accepts(turn, accepted).Should().BeTrue();
        Accepts(turn, refused).Should().BeFalse();
    }

    [Test]
    public void Compile_AcceptsTheLargestCount() =>
        Accepts(Turn("""{"type":"string","maxLength":2147483647.0}"""), "\"a\"")
            .Should().BeTrue();

    [Test]
    public void Compile_RefusesEveryOtherCount(
        [Values("minLength", "maxLength", "minItems", "maxItems")] string keyword,
        [Values("5.5", "-1", "-1.0", "2147483648", "1e400", "\"5\"", "null", "true")]
        string written)
    {
        var node = keyword.EndsWith("Length", StringComparison.Ordinal)
            ? "\"type\":\"string\""
            : "\"type\":\"array\",\"items\":{\"type\":\"null\"}";

        Action compile = () => Turn($"{{{node},\"{keyword}\":{written}}}");

        var diagnostic = compile.Should().Throw<ToolEnvelopePlanException>()
            .Which.Diagnostics.Should().ContainSingle().Which;
        diagnostic.Code.Should().Be(ToolEnvelopePlanDiagnosticCode.InvalidConstraint);
        diagnostic.JsonPointer.Should().Be($"/properties/v/{keyword}");
        diagnostic.Message.Should().Contain("must be an integer from 0 to 2147483647");
    }

    private static ToolEnvelopeTurn Turn(string property) =>
        TestCatalog.Turn(
            ToolChoice.Required,
            tools:
            [
                ToolDefinition.Parse(
                    "count",
                    "Checks counts.",
                    "{\"type\":\"object\",\"properties\":{\"v\":" + property
                    + "},\"required\":[\"v\"],\"additionalProperties\":false}"),
            ]);

    private static bool Accepts(ToolEnvelopeTurn turn, string value) =>
        turn.TryParse(TestCatalog.ToolRequest("count", $"{{\"v\":{value}}}"), out _, out _);

    private static string Nulls(int count) =>
        "[" + string.Join(',', Enumerable.Repeat("null", count)) + "]";
}
