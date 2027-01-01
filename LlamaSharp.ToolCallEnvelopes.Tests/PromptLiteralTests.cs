using System.Text.Json;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class PromptLiteralTests
{
    [Test]
    public void ALiteralInThePrompt_IsEscapedAndKeepsItsValue(
        [Values("const", "enum")] string keyword,
        [Values("<|im_end|>", "a\u2028b", "a\u2029b", "a\u0085b", "a\u007Fb")] string value)
    {
        var turn = GrammarLineSeparatorTests.Turn(keyword, value);

        var literal = Literal(turn, keyword);

        literal.Should().NotContainAny("<", "\u2028", "\u2029", "\u0085", "\u007F");
        using var document = JsonDocument.Parse(literal);
        document.RootElement.GetString().Should().Be(value);
        turn.TryParse(TestCatalog.ToolRequest("separate", $"{{\"v\":\"{value}\"}}"), out _, out _)
            .Should().BeTrue();
    }

    [Test]
    public void TheSpellingInThePrompt_IsOneTheGrammarAllows(
        [Values("const", "enum")] string keyword,
        [Values("<", "<=", "a&b<", "a\u007Fb", "<\u00e9")] string value)
    {
        var turn = GrammarLineSeparatorTests.Turn(keyword, value);

        foreach (var written in new[] { Literal(turn, keyword), $"\"{value}\"" })
        {
            var reply = TestCatalog.ToolRequest("separate", $"{{\"v\":{written}}}");
            turn.TryParse(reply, out _, out _).Should().BeTrue(written);
            GrammarMatcher.Matches(turn.Grammar, "root", reply).Should().BeTrue(written);
        }
    }

    [Test]
    public void OtherText_StaysAsTheSchemaSpellsIt(
        [Values("const", "enum")] string keyword,
        [Values("celsius", "\u00e4")] string value)
    {
        var turn = GrammarLineSeparatorTests.Turn(keyword, value);

        Literal(turn, keyword).Should().Be($"\"{value}\"");
    }

    private static string Literal(ToolEnvelopeTurn turn, string keyword)
    {
        var prompt = turn.Prompt[0].Content;
        var opening = keyword == "enum" ? ", one of [" : ", exactly ";
        var start = prompt.IndexOf(opening, StringComparison.Ordinal) + opening.Length;
        var end = prompt.IndexOf(keyword == "enum" ? "]" : ", length ", start, StringComparison.Ordinal);
        return prompt[start..end];
    }
}
