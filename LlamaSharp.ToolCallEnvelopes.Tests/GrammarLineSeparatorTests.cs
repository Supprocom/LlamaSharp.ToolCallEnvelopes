namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class GrammarLineSeparatorTests
{
    [Test]
    public void ALineSeparatorInALiteral_StaysInTheGrammarAndSplitsNoRule(
        [Values("const", "enum")] string keyword,
        [Values('\u2028', '\u2029', '\u0085')] char separator)
    {
        var value = $"a{separator}b";
        var turn = Turn(keyword, value);

        turn.Grammar.Should().Contain($"\"\\\"{value}\\\"\"");
        turn.Grammar.Should().EndWith("\n");
        turn.Grammar[..^1].Split('\n').Should().OnlyContain(line => line.Contains(" ::= "));
        turn.TryParse(TestCatalog.ToolRequest("separate", $"{{\"v\":\"{value}\"}}"), out _, out _)
            .Should().BeTrue();
    }

    internal static ToolEnvelopeTurn Turn(string keyword, string value)
    {
        var constraint = keyword == "enum"
            ? $"\"enum\":[\"{value}\"]"
            : $"\"const\":\"{value}\"";
        var schema = "{\"type\":\"object\",\"properties\":{\"v\":{\"type\":\"string\","
                     + constraint + "}},\"required\":[\"v\"],\"additionalProperties\":false}";
        return TestCatalog.Turn(
            ToolChoice.Required,
            tools: [ToolDefinition.Parse("separate", "Checks separators.", schema)]);
    }
}
