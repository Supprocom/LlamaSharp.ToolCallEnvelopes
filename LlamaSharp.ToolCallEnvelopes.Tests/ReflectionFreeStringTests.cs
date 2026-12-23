using System.Text;
using System.Text.Json;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

// The library writes JSON strings without JsonSerializer. JsonSerializer is the reference here.
[TestFixture]
public sealed class ReflectionFreeStringTests
{
    // The default property limit. The grammar grows with the square of the property count.
    private const int NamesPerPlan = 32;

    // Every BMP scalar, and a few hundred supplementary ones up to the last.
    private static readonly string[] Scalars = Enumerable.Range(0, 0x10000)
        .Where(value => !char.IsSurrogate((char)value))
        .Concat(Enumerable.Range(0, 271).Select(step => 0x10000 + (step * 3_869)))
        .Append(0x10FFFF)
        .Select(char.ConvertFromUtf32)
        .ToArray();

    [Test]
    public void EachScalar_IsWrittenAsJsonSerializerWritesIt()
    {
        foreach (var names in Scalars.Chunk(NamesPerPlan))
            AssertNamesWrittenAsReference(names);
    }

    [Test]
    public void MixedScalars_AreWrittenAsJsonSerializerWritesThem()
    {
        var shuffled = Scalars.ToArray();
        new Random(1_000).Shuffle(shuffled);

        var mixed = shuffled.Chunk(64).Select(chunk => string.Concat(chunk));
        foreach (var names in mixed.Chunk(NamesPerPlan))
            AssertNamesWrittenAsReference(names);
    }

    [Test]
    public void PromptAndGrammar_WriteANameAndADescriptionAsJsonSerializerDoes()
    {
        const string text = "a \"b\" \\ <c> &'+` \u010d \u20ac \u2028 \ud83d\ude00";
        var json = JsonSerializer.Serialize(text);
        var schema = "{\"type\":\"object\",\"additionalProperties\":false,\"properties\":{"
            + json + ":{\"type\":\"null\"}}}";

        var turn = TestCatalog.Turn(tools: [ToolDefinition.Parse("t", text, schema)]);

        turn.Prompt[0].Content.Should()
            .Contain("tool \"t\": " + json)
            .And.Contain("arg $[" + json + "]:");
        // The grammar writes the name as the serializer does, and with every character that JSON
        // allows as it is.
        var direct = "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        foreach (var name in new[] { json, direct })
        {
            var request = TestCatalog.ToolRequest("t", "{" + name + ":null}");
            GrammarMatcher.Matches(turn.Grammar, "root", request).Should().BeTrue(name);
        }
    }

    private static void AssertNamesWrittenAsReference(string[] names)
    {
        var schema = new StringBuilder("{\"type\":\"object\",\"additionalProperties\":false,")
            .Append("\"properties\":{")
            .AppendJoin(',', names.Select(name =>
                JsonSerializer.Serialize(name) + ":{\"type\":\"null\"}"))
            .Append("}}")
            .ToString();
        var plan = TestCatalog.Plan(
            limits: ToolEnvelopeLimits.Constrained with
            {
                MaxToolSchemaCharacters = int.MaxValue,
                MaxCatalogPromptCharacters = int.MaxValue,
            },
            tools: [ToolDefinition.Parse("t", "Test.", schema)]);

        var prompt = plan.CreateTurn("Policy.", [ToolMessage.User("Request.")]).Prompt[0].Content;

        var missing = names.Where(name => !prompt.Contains(
            "arg $[" + JsonSerializer.Serialize(name) + "]:", StringComparison.Ordinal));
        missing.Should().BeEmpty();
    }
}
