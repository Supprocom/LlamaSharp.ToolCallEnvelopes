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

    [TestCase("""{"a":1,"a":2}""", "$.tool_calls[0].arguments.a")]
    [TestCase("""{"a":1,"\u0061":2}""", "$.tool_calls[0].arguments.a")]
    [TestCase("""{"o":[0,{"k":1,"k":1}]}""", "$.tool_calls[0].arguments.o[1].k")]
    public void TryParse_RepeatedArgumentProperty_IsRefused(string arguments, string path)
    {
        var result = LlamaSharpToolEnvelopeParser.TryParse(Calls(("t", arguments)));

        result.Error!.Code.Should().Be("DuplicateProperty");
        result.Error.JsonPath.Should().Be(path);
    }

    [TestCase("""{"a":1,"A":2}""")]
    [TestCase("""{"a":{"a":1},"b":[{"a":1},{"a":2}]}""")]
    public void Parse_SameNameInDifferentObjects_IsAccepted(string arguments)
    {
        LlamaSharpToolEnvelopeParser.Parse(Calls(("t", arguments))).ToolCalls.Should().ContainSingle();
    }

    [Test]
    public async Task TryRunAsync_RepeatedArgumentProperty_RunsNothing()
    {
        var dispatched = 0;

        var result = await LlamaSharpToolCallRunner.TryRunAsync(
            new ScriptedExecutor(Calls(("t", """{"a":"x","a":"y"}"""))),
            [],
            [Tool("""{"type":"object","properties":{"a":{"type":"string"}}}""")],
            (_, _) => { dispatched++; return Task.FromResult("ok"); });

        result.Error!.Code.Should().Be("DuplicateProperty");
        dispatched.Should().Be(0);
    }

    [TestCase("c", "c")]
    [TestCase("c", "\\u0063")]
    public async Task TryRunAsync_RepeatedCallId_RunsNothing(string first, string second)
    {
        var dispatched = 0;
        var reply = """{"tool_calls":[{"id":"ID1","name":"t","arguments":{}},{"id":"ID2","name":"t","arguments":{}}]}"""
            .Replace("ID1", first, StringComparison.Ordinal)
            .Replace("ID2", second, StringComparison.Ordinal);

        var result = await LlamaSharpToolCallRunner.TryRunAsync(
            new ScriptedExecutor(reply),
            [],
            [Tool("""{"type":"object"}""")],
            (_, _) => { dispatched++; return Task.FromResult("ok"); });

        result.Error!.Code.Should().Be("DuplicateCallId");
        result.Error.JsonPath.Should().Be("$.tool_calls[1].id");
        dispatched.Should().Be(0);
    }

    [Test]
    public void Parse_IdsThatDifferInCase_AreAccepted()
    {
        LlamaSharpToolEnvelopeParser.Parse(
                """{"tool_calls":[{"id":"c","name":"t","arguments":{}},{"id":"C","name":"t","arguments":{}}]}""")
            .ToolCalls.Should().HaveCount(2);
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
