namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class DiagnosticVolumeTests
{
    [Test]
    public void Compile_StopsListingOnceThePointersOutgrowTheSchemaLimit()
    {
        var name = new string('n', 16_000);
        var parent = "/properties/" + name + "/properties";
        var invalid = Enumerable.Range(0, 2_000).Select(index => $"\"{index:x3}\":1");
        var limit = ToolEnvelopeLimits.Constrained.MaxToolSchemaCharacters;

        var diagnostics = Diagnostics(
            $"\"{name}\":{{\"type\":\"object\",\"additionalProperties\":false,\"properties\":{{"
            + string.Join(',', invalid) + "}}");

        diagnostics.Sum(diagnostic => diagnostic.JsonPointer.Length)
            .Should().BeLessThan((2 * limit) + parent.Length + 4);
        diagnostics[0].JsonPointer.Should().Be(parent);
        diagnostics[0].Code.Should().Be(ToolEnvelopePlanDiagnosticCode.TooManyProperties);
        diagnostics[1].JsonPointer.Should().Be(parent + "/000");
        diagnostics[^1].Code.Should().Be(ToolEnvelopePlanDiagnosticCode.InvalidSchema);
        diagnostics[^1].JsonPointer.Should().BeEmpty();
        diagnostics[^1].Message.Should().Contain("More problems were found");
        diagnostics.Count(diagnostic => diagnostic.Message.Contains("More problems were found"))
            .Should().Be(1);
    }

    [Test]
    public void Compile_ListsEveryOneOfAFewProblems()
    {
        var diagnostics = Diagnostics("\"a\":1,\"b\":2,\"c\":3");

        diagnostics.Select(diagnostic => diagnostic.JsonPointer)
            .Should().Equal("/properties/a", "/properties/b", "/properties/c");
        diagnostics.Should().NotContain(diagnostic =>
            diagnostic.Message.Contains("More problems were found"));
    }

    private static IReadOnlyList<ToolEnvelopePlanDiagnostic> Diagnostics(string properties)
    {
        var tool = ToolDefinition.Parse(
            "wide",
            "Holds invalid properties.",
            "{\"type\":\"object\",\"additionalProperties\":false,\"properties\":{"
            + properties + "}}");
        Action compile = () => TestCatalog.Plan(tools: [tool]);
        return compile.Should().Throw<ToolEnvelopePlanException>().Which.Diagnostics;
    }
}
