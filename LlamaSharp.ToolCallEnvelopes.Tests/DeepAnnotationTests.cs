using System.Runtime.ExceptionServices;
using System.Text.Json;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class DeepAnnotationTests
{
    private const string Head =
        "{\"type\":\"object\",\"additionalProperties\":false,\"properties\":{\"v\":"
        + "{\"type\":\"null\",\"default\":";

    private const string Tail = "}}}";

    // The deepest nest of arrays that fits in the default MaxToolSchemaCharacters.
    private static readonly int Deepest = (32_768 - Head.Length - Tail.Length) / 2;

    [Test]
    public void Compile_RepresentsAnAnnotationBeyondTheWriterDefaultDepth()
    {
        var plan = Compile(995);

        plan.Metrics.CatalogFingerprint.Should().HaveLength(64)
            .And.NotBe(Compile(994).Metrics.CatalogFingerprint);
    }

    [Test]
    public void Compile_RepresentsTheDeepestAnnotationOnASmallStack()
    {
        ToolEnvelopePlan? plan = null;
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(
            () =>
            {
                try
                {
                    plan = Compile(Deepest);
                }
                catch (Exception exception)
                {
                    failure = ExceptionDispatchInfo.Capture(exception);
                }
            },
            maxStackSize: 256 * 1024);

        thread.Start();
        thread.Join();

        failure?.Throw();
        plan!.Metrics.ToolCount.Should().Be(1);
    }

    [Test]
    public void Parse_TakesAnAnnotationNestedThreeHundredDeep()
    {
        var json = Head + new string('[', 300) + new string(']', 300) + Tail;

        var plan = TestCatalog.Plan(tools: [ToolDefinition.Parse("t", "Test.", json)]);

        plan.Metrics.ToolCount.Should().Be(1);
    }

    // Pins the bytes of the schema as written: unsorted names, a repeated name, Unicode
    // and empty containers.
    [Test]
    public void Fingerprint_OfAnAnnotatedSchemaIsUnchanged()
    {
        var tool = ToolDefinition.Parse(
            "t",
            "Test.",
            """
            {
              "type":"object",
              "title":"ž😀",
              "default":{"b":[1,2.50,-0,1E+2,{},[],""],"a":{"z":null,"ć":true,"y":false},"b":0},
              "properties":{"zeta":{"type":"string"},"alpha":{"type":"integer","maximum":7.000}},
              "additionalProperties":false
            }
            """);

        TestCatalog.Plan(tools: [tool]).Metrics.CatalogFingerprint.Should().Be(
            "A8FC691FBE48DE79A538410579E24B21370B4D635836DD42C25F11A7A0B609BB");
    }

    private static ToolEnvelopePlan Compile(int levels)
    {
        var json = Head + new string('[', levels) + new string(']', levels) + Tail;
        using var document = JsonDocument.Parse(
            json,
            new JsonDocumentOptions { MaxDepth = levels + 10 });
        return TestCatalog.Plan(tools: [ToolDefinition.Create("t", "Test.", document.RootElement)]);
    }
}
