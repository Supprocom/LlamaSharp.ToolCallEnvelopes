namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
[NonParallelizable]
public sealed class DuplicateEnumTests
{
    // Comparing every pair of these values takes many seconds; one pass takes milliseconds.
    [Test]
    [MaxTime(5_000)]
    public void Compile_RefusesAnEnumFarOverTheValueLimitQuickly()
    {
        var values = string.Join(",", Enumerable.Range(0, 6_700));

        var diagnostics = Diagnostics("number", values);

        diagnostics.Select(diagnostic => diagnostic.Code).Should().Equal(
            ToolEnvelopePlanDiagnosticCode.TooManyEnumValues,
            ToolEnvelopePlanDiagnosticCode.EnumTextTooLong);
    }

    [TestCase("number", "1,2,1.0,10E-1", "2:0,3:0")]
    [TestCase("string", "\"a\",\"b\",\"\\u0061\"", "2:0")]
    [TestCase("boolean", "true,false,true", "2:0")]
    [TestCase("null", "null,null", "1:0")]
    public void Compile_NamesTheFirstIndexOfEveryRepeatedValue(
        string type,
        string values,
        string repeats)
    {
        var observed = Diagnostics(type, values)
            .Where(diagnostic => diagnostic.Message.Contains("repeats", StringComparison.Ordinal))
            .Select(diagnostic => diagnostic.JsonPointer.Split('/')[^1] + ":"
                + diagnostic.Message.Split("at index ")[1].Split(';')[0]);

        string.Join(",", observed).Should().Be(repeats);
    }

    private static IReadOnlyList<ToolEnvelopePlanDiagnostic> Diagnostics(
        string type,
        string values)
    {
        var schema =
            $"{{\"type\":\"object\",\"properties\":{{\"v\":{{\"type\":\"{type}\","
            + $"\"enum\":[{values}]}}}},\"additionalProperties\":false}}";
        var tool = ToolDefinition.Parse("t", "Test.", schema);
        Action compile = () => TestCatalog.Plan(tools: [tool]);
        return compile.Should().Throw<ToolEnvelopePlanException>().Which.Diagnostics;
    }
}
