namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class CatalogLimitTests
{
    // Four levels of 32 references each describe over a million lines, about 60 MB of text.
    [TestCase(false)]
    [TestCase(true)]
    [MaxTime(5_000)]
    public void Compile_StopsWritingTheCatalogOnceItPassesTheLimit(bool throughArrays)
    {
        var tool = ToolDefinition.Parse("fan_out", "Multiplies definitions.", FanOut(throughArrays));
        Action compile = () => TestCatalog.Plan(tools: [tool]);
        var before = GC.GetAllocatedBytesForCurrentThread();

        var diagnostic = compile.Should().Throw<ToolEnvelopePlanException>()
            .Which.Diagnostics.Should().ContainSingle().Which;

        (GC.GetAllocatedBytesForCurrentThread() - before).Should().BeLessThan(10_000_000);
        diagnostic.Code.Should().Be(ToolEnvelopePlanDiagnosticCode.CatalogPromptTooLarge);
        diagnostic.JsonPointer.Should().BeEmpty();
        diagnostic.Message.Should().Contain("uses more than 4096 characters");
    }

    [Test]
    public void Compile_AcceptsACatalogOfExactlyTheLimit()
    {
        var whole = TestCatalog.Turn();
        var length = TestCatalog.Plan().Metrics.CatalogPromptCharacters;

        var exact = TestCatalog.Turn(limits: Limit(length));
        Action oneShort = () => TestCatalog.Plan(limits: Limit(length - 1));

        exact.Prompt[0].Content.Should().Be(whole.Prompt[0].Content);
        oneShort.Should().Throw<ToolEnvelopePlanException>()
            .Which.Diagnostics.Should().ContainSingle()
            .Which.Message.Should().Contain($"uses {length} characters");
    }

    private static ToolEnvelopeLimits Limit(int characters) =>
        ToolEnvelopeLimits.Constrained with { MaxCatalogPromptCharacters = characters };

    private static string FanOut(bool throughArrays)
    {
        var definitions = Enumerable.Range(1, 3).Select(level =>
            $"\"d{level}\":" + Node(level == 3 ? "{\"type\":\"string\"}" : Reference(level + 1)));
        return Node(Reference(1), "\"$defs\":{" + string.Join(',', definitions) + "},");

        string Reference(int level)
        {
            var reference = $"{{\"$ref\":\"#/$defs/d{level}\"}}";
            return throughArrays
                ? $"{{\"type\":\"array\",\"items\":{reference}}}"
                : reference;
        }

        static string Node(string property, string definitions = "") =>
            "{\"type\":\"object\"," + definitions + "\"properties\":{"
            + string.Join(',', Enumerable.Range(0, 32).Select(index => $"\"p{index}\":{property}"))
            + "},\"additionalProperties\":false}";
    }
}
