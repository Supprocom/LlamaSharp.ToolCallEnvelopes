namespace LlamaSharp.ToolCallEnvelopes.Tests;

// The model may write a name or a fixed text in any way that the parser reads as that text.
[TestFixture]
public sealed class GrammarSpellingTests
{
    // U+1F600 as it is and as escapes.
    private const string Raw = "\ud83d\ude00";
    private const string Escaped = "\\uD83D\\uDE00";
    private const string Lowercase = "\\ud83d\\ude00";

    // A reply that the parser accepted and the grammar of version 0.2.6 refused.
    [Test]
    public void AReplyWithEmojiNames_IsWrittenByTheGrammar()
    {
        var first = ToolDefinition.Parse(
            "y4",
            "Test.",
            "{\"type\":\"object\",\"properties\":{"
            + "\"id5\":{\"type\":\"string\",\"const\":\"Z\u00df/a" + Raw + "\"},"
            + "\"required4\":{\"type\":\"string\",\"const\":\"\\u000a\u00e9Z\\u0001\"}},"
            + "\"required\":[\"id5\",\"required4\"],\"additionalProperties\":false}");
        var second = ToolDefinition.Parse(
            "QbqsfnEM",
            "Test.",
            "{\"type\":\"object\",\"properties\":{"
            + "\"a/b\":{\"type\":\"boolean\",\"enum\":[true]},"
            + "\"" + Raw + "\":{\"type\":\"array\",\"items\":{\"type\":\"string\",\"enum\":[\""
            + Raw + "\"]},\"maxItems\":2},"
            + "\"city7\":{\"type\":\"string\",\"maxLength\":3}},"
            + "\"required\":[\"" + Raw + "\"],\"additionalProperties\":false}");
        var turn = TestCatalog.Turn(ToolChoice.Required, maxCalls: 2, tools: [first, second]);
        var reply = "{\"tool_calls\":[{\"name\":\"y4\",\"arguments\":{\"id5\":\"Z\u00df/a" + Raw
                    + "\",\"required4\":\"\\u000a\u00e9Z\\u0001\"}},{\"name\":\"QbqsfnEM\","
                    + "\"arguments\":{\"" + Raw + "\":[\"" + Raw + "\"]}}]}";

        turn.TryParse(reply, out _, out var error).Should().BeTrue($"{error?.Message}");
        GrammarMatcher.Matches(turn.Grammar, "root", reply).Should().BeTrue();
    }

    [Test]
    public void AName_MayBeWrittenAsItIsOrEscaped(
        [Values(Raw, Escaped)] string declared,
        [Values(Raw, Escaped, Lowercase)] string written)
    {
        var turn = Turn($"\"{declared}\":{{\"type\":\"null\"}}");

        AssertWritten(turn, $"{{\"{written}\":null}}");
    }

    [Test]
    public void AFixedText_MayBeWrittenAsItIsOrEscaped(
        [Values("const", "enum")] string keyword,
        [Values(Raw, Escaped)] string declared,
        [Values(Raw, Escaped, Lowercase)] string written)
    {
        var constraint = keyword == "enum"
            ? $"\"enum\":[\"{declared}\"]"
            : $"\"const\":\"{declared}\"";
        var turn = Turn($"\"v\":{{\"type\":\"string\",{constraint}}}");

        AssertWritten(turn, $"{{\"v\":\"{written}\"}}");
    }

    [TestCase("a\\\"b", "a\\\"b")]
    [TestCase("a\\\"b", "a\\u0022b")]
    [TestCase("a\\\\b", "a\\\\b")]
    [TestCase("a'+<b", "a'+<b")]
    [TestCase("\u010d\u0107", "\u010d\u0107")]
    [TestCase("\u010d\u0107", "\\u010D\\u0107")]
    [TestCase("\u010d\u0107", "\\u010d\\u0107")]
    [TestCase("a\\u001Bb", "a\\u001bb")]
    public void OtherCharactersInAName_AreWrittenTheSameWay(string declared, string written)
    {
        var turn = Turn($"\"{declared}\":{{\"type\":\"null\"}}");

        AssertWritten(turn, $"{{\"{written}\":null}}");
    }

    [Test]
    public void ANameWithChoices_IsSpelledOutOnce()
    {
        var codes = Enumerable.Range(0x100, 32).ToArray();
        var turn = Turn(string.Join(
            ",",
            codes.Select(code => $"\"{(char)code}\":{{\"type\":\"null\"}}")));

        foreach (var code in codes)
        {
            // The escape as a grammar literal.
            turn.Grammar.Split($"\"\\\\u{code:X4}\"").Should().HaveCount(2, $"U+{code:X4}");
        }

        AssertWritten(turn, $"{{\"{(char)codes[0]}\":null,\"{(char)codes[^1]}\":null}}");
    }

    [Test]
    public void AFixedTextAsTheSchemaSpellsIt_IsStillWritten()
    {
        var turn = Turn("\"v\":{\"type\":\"string\",\"const\":\"a\\/b\\u0041\"}");

        AssertWritten(turn, "{\"v\":\"a\\/b\\u0041\"}");
    }

    private static ToolEnvelopeTurn Turn(string property) =>
        TestCatalog.Turn(
            ToolChoice.Required,
            tools:
            [
                ToolDefinition.Parse(
                    "t",
                    "Test.",
                    "{\"type\":\"object\",\"properties\":{" + property
                    + "},\"additionalProperties\":false}"),
            ]);

    private static void AssertWritten(ToolEnvelopeTurn turn, string arguments)
    {
        var request = TestCatalog.ToolRequest("t", arguments);

        turn.TryParse(request, out _, out var error).Should().BeTrue($"{error?.Message}");
        GrammarMatcher.Matches(turn.Grammar, "root", request).Should().BeTrue(arguments);
    }
}
