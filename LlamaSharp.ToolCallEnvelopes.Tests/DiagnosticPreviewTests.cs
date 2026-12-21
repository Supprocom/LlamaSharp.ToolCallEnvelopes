namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class DiagnosticPreviewTests
{
    [TestCase(5, "abcd")]
    [TestCase(6, "abcd😀")]
    public void Preview_NeverSplitsASurrogatePair(int maximum, string expected)
    {
        var turn = Turn(maximum);

        turn.TryParse("abcd😀 x", out _, out var error).Should().BeFalse();

        error!.PayloadPreview.Should().Be(expected);
    }

    // The envelope limit of one character makes the reader build the preview itself.
    [TestCase(5, "abcd")]
    [TestCase(6, "abcd😀")]
    public void StreamPreview_NeverSplitsASurrogatePair(int maximum, string expected)
    {
        var reader = Turn(maximum, envelope: 1).CreateStreamReader();

        Action feed = () => reader.Feed("abcd😀 x");

        feed.Should().Throw<ToolEnvelopeException>()
            .Which.Error.PayloadPreview.Should().Be(expected);
    }

    [Test]
    public void StreamPreview_NeverSplitsAPairSpanningTwoFragments()
    {
        var reader = Turn(5, envelope: 5).CreateStreamReader();
        reader.Feed("abcd\ud83d");

        Action feed = () => reader.Feed("\ude00 x");

        feed.Should().Throw<ToolEnvelopeException>()
            .Which.Error.PayloadPreview.Should().Be("abcd");
    }

    [Test]
    public void StreamPreview_EscapesAHighSurrogateWhoseLowHalfNeverArrived()
    {
        var reader = TestCatalog.Turn().CreateStreamReader();

        Action feed = () => reader.Feed("{\"text\":\"\n\ud83d");

        feed.Should().Throw<ToolEnvelopeException>()
            .Which.Error.PayloadPreview.Should().Be("{\"text\":\"\\n\\uD83D");
    }

    // An escaped half takes six characters of the maximum, as a control character does.
    [TestCase(7, "ab")]
    [TestCase(8, "ab\\uDC00")]
    public void Preview_CountsAnEscapedSurrogateAsSixCharacters(int maximum, string expected)
    {
        Turn(maximum).TryParse("ab\udc00c", out _, out var error).Should().BeFalse();

        error!.PayloadPreview.Should().Be(expected);
    }

    private static ToolEnvelopeTurn Turn(int maximum, int envelope = 65_536) =>
        TestCatalog.Turn(limits: ToolEnvelopeLimits.Constrained with
        {
            MaxDiagnosticPreviewCharacters = maximum,
            MaxEnvelopeCharacters = envelope,
        });
}
