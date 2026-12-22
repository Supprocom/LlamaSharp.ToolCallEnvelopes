namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class NestedDefinitionTests
{
    private const int Levels = 60;

    [Test]
    public void Compile_EndsWhenNodesWithoutATypeShareTheirDefinitions()
    {
        var diagnostics = Refusal(next => $"{{\"$defs\":{{\"a\":{next},\"b\":{next}}}}}");

        diagnostics.Select(diagnostic => diagnostic.Code).Distinct()
            .Should().Equal(ToolEnvelopePlanDiagnosticCode.InvalidSchema);
    }

    [Test]
    public void Compile_EndsWhenReferenceNodesCarryDefinitions()
    {
        var diagnostics = Refusal(next => $"{{\"$ref\":\"{Target(next)}\",\"$defs\":{{\"a\":{next}}}}}");

        diagnostics.Select(diagnostic => diagnostic.Code).Distinct().Should().BeEquivalentTo(
            [
                ToolEnvelopePlanDiagnosticCode.UnsupportedKeyword,
                ToolEnvelopePlanDiagnosticCode.InvalidSchema,
            ]);

        static string Target(string reference) => reference.Split('"')[3];
    }

    // Each level is built from the reference to the next one; the last level has no type.
    private static IReadOnlyList<ToolEnvelopePlanDiagnostic> Refusal(Func<string, string> level)
    {
        var definitions = Enumerable.Range(0, Levels)
            .Select(index => $"\"x{index}\":" + level($"{{\"$ref\":\"#/$defs/x{index + 1}\"}}"))
            .Append($"\"x{Levels}\":{{}}");
        var tool = ToolDefinition.Parse(
            "nested",
            "Nests definitions.",
            "{\"type\":\"object\",\"additionalProperties\":false,\"$defs\":{"
            + string.Join(',', definitions) + "}}");

        // The time limit only tells a compilation that ends from one that does not.
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                TestCatalog.Plan(tools: [tool]);
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        })
        {
            IsBackground = true,
        };
        thread.Start();

        thread.Join(TimeSpan.FromMinutes(2)).Should().BeTrue();
        return failure.Should().BeOfType<ToolEnvelopePlanException>().Which.Diagnostics;
    }
}
