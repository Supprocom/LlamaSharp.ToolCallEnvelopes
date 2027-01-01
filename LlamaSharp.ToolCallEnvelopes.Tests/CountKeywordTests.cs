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

        text.AcceptsValue($"\"{new string('a', count)}\"").Should().BeTrue();
        text.AcceptsValue($"\"{new string('a', count + 1)}\"").Should().BeFalse();
        array.AcceptsValue(Nulls(count)).Should().BeTrue();
        array.AcceptsValue(Nulls(count + 1)).Should().BeFalse();
    }

    [TestCase("""{"type":"string","minLength":2.0}""", "\"ab\"", "\"a\"")]
    [TestCase("""{"type":"array","items":{"type":"null"},"minItems":2e0}""", "[null,null]", "[null]")]
    public void Compile_AppliesAMinimumWrittenWithAZeroFraction(
        string schema,
        string accepted,
        string refused)
    {
        var turn = Turn(schema);

        turn.AcceptsValue(accepted).Should().BeTrue();
        turn.AcceptsValue(refused).Should().BeFalse();
    }

    [Test]
    public void Compile_AcceptsTheLargestCount() =>
        Turn("""{"type":"string","maxLength":2147483647.0}""").AcceptsValue("\"a\"")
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

    private static ToolEnvelopeTurn Turn(string property) => TestCatalog.ValueTurn(property);

    private static string Nulls(int count) =>
        "[" + string.Join(',', Enumerable.Repeat("null", count)) + "]";
}
