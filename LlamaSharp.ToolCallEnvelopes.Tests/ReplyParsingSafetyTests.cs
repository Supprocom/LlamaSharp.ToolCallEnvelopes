using FluentAssertions;
using static LlamaSharp.ToolCallEnvelopes.Tests.SafetyTestSupport;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class ReplyParsingSafetyTests
{
    [TestCase("""{"text":"\ud800"}""")]
    [TestCase("""{"text":"a\udc00b"}""")]
    [TestCase("""{"\ud800":"x"}""")]
    [TestCase("""{"text":"x","\ud800":1}""")]
    [TestCase("""{"tool_calls":[{"id":"\ud800","name":"t","arguments":{}}]}""")]
    [TestCase("""{"tool_calls":[{"id":"c","name":"t","arguments":{"a":["\ud800"]}}]}""")]
    [TestCase("""{"tool_calls":[{"id":"c","name":"t","arguments":{"\ud800":1}}]}""")]
    public void TryParse_EscapedUnpairedSurrogate_IsInvalidJson(string reply)
    {
        var result = LlamaSharpToolEnvelopeParser.TryParse(reply);

        result.Success.Should().BeFalse();
        result.Error!.Code.Should().Be("InvalidJson");
    }

    [Test]
    public void TryParse_RawUnpairedSurrogate_IsInvalidJson()
    {
        var result = LlamaSharpToolEnvelopeParser.TryParse("{\"text\":\"" + '\ud800' + "\"}");

        result.Success.Should().BeFalse();
        result.Error!.Code.Should().Be("InvalidJson");
    }

    [TestCase("""{"text":"\ud83d\ude00"}""")]
    [TestCase("""{"text":"\\ud800"}""")]
    public void Parse_PairedOrEscapedBackslash_IsAccepted(string reply)
    {
        LlamaSharpToolEnvelopeParser.Parse(reply).Kind.Should().Be(ToolEnvelopeResultMode.Message);
    }

    [TestCase("""{"text":"\ud800"}""")]
    [TestCase("""{"tool_calls":[{"id":"c","name":"t","arguments":{"a":"\ud800"}}]}""")]
    public async Task TryRunAsync_UnpairedSurrogate_IsAnOrdinaryError(string reply)
    {
        var dispatched = 0;

        var result = await LlamaSharpToolCallRunner.TryRunAsync(
            new ScriptedExecutor(reply),
            [],
            [Tool("""{"type":"object","properties":{"a":{"type":"string"}}}""")],
            (_, _) => { dispatched++; return Task.FromResult("ok"); });

        result.Error!.Code.Should().Be("InvalidJson");
        dispatched.Should().Be(0);
    }

    [Test]
    public async Task RunAsync_UnpairedSurrogate_CanBeRepaired()
    {
        var result = await LlamaSharpToolCallRunner.RunAsync(
            new ScriptedExecutor("""{"text":"\ud800"}""", """{"text":"fine"}"""),
            [],
            [],
            (_, _) => Task.FromResult("unused"),
            new LlamaSharpToolRunOptions { RepairInvalidEnvelope = true, MaxRepairAttempts = 1 });

        result.AssistantText.Should().Be("fine");
        result.Metadata.RepairCount.Should().Be(1);
    }
}
