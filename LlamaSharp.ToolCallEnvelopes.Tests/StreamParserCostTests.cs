using FluentAssertions;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class StreamParserCostTests
{
    [Test]
    public void Feed_SpacesBeforeTheModeIsKnown_DoNotCopyTheBufferEachTime()
    {
        var parser = new LlamaSharpToolEnvelopeStreamParser();
        parser.Feed("{");

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 20_000; i++)
            parser.Feed(" ");
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        // A copy per token would allocate about 400 MB here.
        allocated.Should().BeLessThan(20_000_000);
    }

    [TestCase("""{"text":"hi"}""", "hi")]
    [TestCase("""{"mode":"refusal","text":"no","calls":[]}""", "no")]
    [TestCase("""{"refusal":"no"}""", "no")]
    public void Feed_TextAfterManySpaces_IsStillStreamed(string reply, string expected)
    {
        var parser = new LlamaSharpToolEnvelopeStreamParser();
        var streamed = string.Empty;

        foreach (var character in new string(' ', 100) + reply)
        {
            foreach (var chunk in parser.Feed(character.ToString()))
                streamed += chunk.TextDelta;
        }

        streamed.Should().Be(expected);
    }
}
