namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class StreamSurrogateEscapeTests
{
    [Test]
    public void ASimpleEscapeAfterAHighSurrogate_IsRejectedWhereItStands(
        [Values("\\n", "\\t", "\\r", "\\b", "\\f", "\\/", "\\\\", "\\\"")] string escape)
    {
        var raw = "{\"text\":\"\\uD83D" + escape + "\\uDE00\"}";
        var turn = TestCatalog.Turn();
        var whole = turn.CreateStreamReader();
        var single = turn.CreateStreamReader();

        Action feedWhole = () => whole.Feed(raw);
        var accepted = 0;
        Action feedSingle = () =>
        {
            foreach (var character in raw)
            {
                single.Feed(character.ToString()).Should().BeEmpty();
                accepted++;
            }
        };

        foreach (var feed in new[] { feedWhole, feedSingle })
        {
            var error = feed.Should().Throw<ToolEnvelopeException>().Which.Error;
            error.Code.Should().Be(ToolEnvelopeErrorCode.MalformedJson);
            error.JsonPointer.Should().Be("/text");
        }

        accepted.Should().Be(raw.IndexOf(escape, StringComparison.Ordinal) + 1);
    }
}
