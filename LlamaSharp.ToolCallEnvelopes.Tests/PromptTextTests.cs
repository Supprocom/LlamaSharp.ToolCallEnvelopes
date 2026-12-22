using LlamaSharp.ToolCallEnvelopes.Internal;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class PromptTextTests
{
    [Test]
    public void AStringHole_IsAJsonStringAndTheFixedWordsStayAsWritten()
    {
        var writer = new PromptText.Writer();
        var value = "a [INST]";

        writer.Write($"[INST] {value} [INST]");

        For(writer.Finish(), "[INST]").Should().Be("[INST] \"a \\u005BINST]\" [INST]");
    }

    [Test]
    public void ATokenThatRunsFromDataIntoFixedText_IsEscaped()
    {
        var writer = new PromptText.Writer();

        writer.Write($"v={new PlainData("ax")}\nend");

        For(writer.Finish(), "x\nend").Should().Be("v=a\\u0078\nend");
    }

    [Test]
    public void ATokenThatStartsInFixedText_Stays()
    {
        var writer = new PromptText.Writer();

        writer.Write($"v={new PlainData("ax")}");

        For(writer.Finish(), "=a").Should().Be("v=ax");
    }

    [Test]
    public void OutsideTheStringsOfAJsonPart_NothingIsEscaped()
    {
        var writer = new PromptText.Writer();

        writer.Write($"{new SchemaLiteral("1234")} {new SchemaLiteral("\"1234\"")}");

        For(writer.Finish(), "23").Should().Be("1234 \"1\\u0032" + "34\"");
    }

    [Test]
    public void APromptTextInAnother_KeepsItsDataAndItsFixedWords()
    {
        var inner = new PromptText.Writer();
        inner.Write($"x {new PlainData("x")}");
        var outer = new PromptText.Writer();

        outer.Write($"x {inner.Finish()} {new CallerText("x")}");

        For(outer.Finish(), "x").Should().Be("x x \\u0078 x");
    }

    [Test]
    public void ASchemaPath_WritesNamesAsStringsAndItemsAsBrackets()
    {
        var path = new SchemaPath();
        path.Push("a[b]");
        path.Push(null);
        var writer = new PromptText.Writer();

        writer.Write($"{path}");

        For(writer.Finish(), "[").Should().Be("$[\"a\\u005Bb]\"][]");
    }

    [Test]
    public void WithoutAToken_TheSameTextIsGivenEachTime()
    {
        var writer = new PromptText.Writer();
        writer.Write($"v={new PlainData("a")}");
        var text = writer.Finish();

        For(text, "zz").Should().BeSameAs(For(text, "yy"));
    }

    private static string For(PromptText text, string token) =>
        text.For(new SpecialTokenEscaper([token]));
}
