namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class StreamDetectionTests
{
    // Reading the whole buffer at every fragment would take about 2,000,000 x 2,000,000 / 2
    // character reads here, which no machine finishes within the time limit.
    private const int Characters = 2_000_000;

    [TestCase("", " ")]
    [TestCase("", "\n")]
    [TestCase("{\"", "n")]
    public void FragmentsThatDecideNothing_DoNotMakeTheReaderStartOver(string start, string fragment)
    {
        var reader = TestCatalog.Turn(limits: ToolEnvelopeLimits.Constrained with
        {
            MaxEnvelopeCharacters = Characters + 2,
        }).CreateStreamReader();
        var updates = 0;
        var thread = new Thread(() =>
        {
            updates += reader.Feed(start).Count;
            for (var index = 0; index < Characters; index++)
                updates += reader.Feed(fragment).Count;
        })
        {
            IsBackground = true,
        };
        thread.Start();

        thread.Join(TimeSpan.FromMinutes(2)).Should().BeTrue();
        updates.Should().Be(0);
    }

    [Test]
    public void AReplyAfterManySpaces_StreamsAndCompletesAsUsual()
    {
        var reader = TestCatalog.Turn().CreateStreamReader();
        for (var index = 0; index < 1_000; index++)
            reader.Feed(" ").Should().BeEmpty();

        Text(reader, "{\"text\":\"done\"}").Should().Be("done");

        reader.Complete().Should().BeOfType<ToolEnvelopeOutcome.AssistantMessage>()
            .Which.Text.Should().Be("done");
    }

    [Test]
    public void WhitespaceBetweenAnyTwoTokens_LeavesTheUpdatesAsTheyWere()
    {
        var reader = TestCatalog.Turn().CreateStreamReader();

        Text(reader, " \n{ \t\"text\" \r\n : \n \"do ne\" }").Should().Be("do ne");

        reader.Complete().Should().BeOfType<ToolEnvelopeOutcome.AssistantMessage>();
    }

    // Fed one character at a time.
    private static string Text(ToolEnvelopeStreamReader reader, string reply) =>
        string.Concat(reply
            .SelectMany(character => reader.Feed(character.ToString()))
            .OfType<ToolEnvelopeStreamUpdate.AssistantTextDelta>()
            .Select(update => update.Text));
}
