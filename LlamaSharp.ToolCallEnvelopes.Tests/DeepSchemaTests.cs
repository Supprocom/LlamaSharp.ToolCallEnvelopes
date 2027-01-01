using System.Runtime.ExceptionServices;
using System.Text.Json;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

// Every run starts on a thread with a small stack; an overflow would end the test host.
[TestFixture]
[NonParallelizable]
public sealed class DeepSchemaTests
{
    private const int SmallStack = 256 * 1024;

    // $defs restart the schema depth, so only the rule limit refuses this nesting.
    [Test]
    public void Compile_RefusesDeeplyNestedDefinitionsByTheRuleLimit()
    {
        const string open = "{\"type\":\"null\",\"$defs\":{\"a\":";
        var schema = "{\"type\":\"object\",\"additionalProperties\":false,\"$defs\":{\"a\":"
            + Repeat(open, 1_089) + "{\"type\":\"null\"}" + Repeat("}}", 1_089) + "}}";

        Action compile = () => OnThread(
            SmallStack,
            () => Compile(schema, ToolEnvelopeLimits.Constrained));

        compile.Should().Throw<ToolEnvelopePlanException>()
            .Which.Diagnostics.Should().Contain(diagnostic =>
                diagnostic.Code == ToolEnvelopePlanDiagnosticCode.TooManySchemaRules);
    }

    [Test]
    public void DeeplyNestedArrays_CompileAndParseAReply() =>
        OnThread(SmallStack, () => RoundTrip(
            "{\"type\":\"array\",\"items\":", "}", "[", "]", levels: 500));

    [Test]
    public void DeeplyNestedObjects_CompileAndParseAReply() =>
        OnThread(SmallStack, () => RoundTrip(
            "{\"type\":\"object\",\"additionalProperties\":false,\"properties\":{\"p\":",
            "}}",
            "{\"p\":",
            "}",
            levels: 500));

    // A thread this small has no spare room from the start and must still be served.
    [Test]
    public void AnOrdinaryDepth_WorksOnAThreadWithA128KilobyteStack() =>
        OnThread(128 * 1024, () => RoundTrip(
            "{\"type\":\"array\",\"items\":", "}", "[", "]", levels: 8));

    private static void RoundTrip(
        string open,
        string close,
        string valueOpen,
        string valueClose,
        int levels)
    {
        var schema = "{\"type\":\"object\",\"additionalProperties\":false,\"properties\":{\"v\":"
            + Repeat(open, levels) + "{\"type\":\"string\"}" + Repeat(close, levels) + "}}";
        var plan = Compile(schema, ToolEnvelopeLimits.Constrained with
        {
            MaxSchemaDepth = 100_000,
            MaxSchemaRules = 100_000,
            MaxToolSchemaCharacters = 1_000_000,
            MaxCatalogPromptCharacters = int.MaxValue,
        });
        var reply = TestCatalog.ToolRequest(
            "t",
            "{\"v\":" + Repeat(valueOpen, levels) + "\"x\"" + Repeat(valueClose, levels) + "}");

        var turn = plan.CreateTurn("Policy.", [ToolMessage.User("Request.")]);

        turn.Parse(reply).Should().BeOfType<ToolEnvelopeOutcome.ToolRequest>();
    }

    private static ToolEnvelopePlan Compile(string schema, ToolEnvelopeLimits limits)
    {
        using var document = JsonDocument.Parse(
            schema,
            new JsonDocumentOptions { MaxDepth = 100_000 });
        return TestCatalog.Plan(
            limits: limits,
            tools: [ToolDefinition.Create("t", "Test.", document.RootElement)]);
    }

    private static string Repeat(string text, int count) =>
        string.Concat(Enumerable.Repeat(text, count));

    internal static void OnThread(int stackBytes, Action run)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(
            () =>
            {
                try
                {
                    run();
                }
                catch (Exception exception)
                {
                    failure = ExceptionDispatchInfo.Capture(exception);
                }
            },
            stackBytes);

        thread.Start();
        thread.Join();
        failure?.Throw();
    }
}
