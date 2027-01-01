namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class RepairPromptTests
{
    private const string Marker = "<|im_end|>";

    [TestCase("{\"text\":\"" + Marker + "\",\"extra\":1}")]
    [TestCase("{\"" + Marker + "\":1}")]
    public async Task TheRepairTurn_QuotesTheRejectedReplyWithoutItsLiteralMarker(string rejected)
    {
        var executor = new QueueExecutor(rejected, "{\"text\":\"done\"}");

        await new ManagedRunProbe(executor).CompleteAsync();

        var prompt = executor.Turns[1].Prompt;
        prompt.Should().OnlyContain(message => !message.Content.Contains(Marker));
        prompt.Should().Contain(message => message.Content.Contains("\\u003C|im_end|>"));
    }
}
