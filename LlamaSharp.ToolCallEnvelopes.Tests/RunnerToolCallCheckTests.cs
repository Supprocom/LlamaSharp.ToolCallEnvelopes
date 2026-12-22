using FluentAssertions;
using static LlamaSharp.ToolCallEnvelopes.Tests.SafetyTestSupport;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class RunnerToolCallCheckTests
{
    private const string Open = """{"type":"object"}""";

    private const string Files = """
        {"type":"object","properties":{"path":{"type":"string","maxLength":8},"depth":{"type":"integer","minimum":1,"maximum":3}},
         "required":["path"],"additionalProperties":false}
        """;

    private static async Task<(LlamaSharpToolRunResult Result, List<string> Dispatched)> Run(
        string reply,
        LlamaSharpToolRunOptions? options,
        params ToolDefinition[] tools)
    {
        var dispatched = new List<string>();
        var result = await LlamaSharpToolCallRunner.TryRunAsync(
            new ScriptedExecutor(reply, """{"text":"done"}"""),
            [],
            tools,
            (call, _) =>
            {
                dispatched.Add(call.Name);
                return Task.FromResult("ok");
            },
            options);
        return (result, dispatched);
    }

    private static async Task Refused(
        string reply,
        LlamaSharpToolRunOptions? options,
        string code,
        string path,
        params ToolDefinition[] tools)
    {
        var (result, dispatched) = await Run(reply, options, tools);

        result.Success.Should().BeFalse();
        result.Error!.Code.Should().Be(code);
        result.Error.JsonPath.Should().Be(path);
        dispatched.Should().BeEmpty();
    }

    [Test]
    public Task CallWhenToolsAreOff_IsRefused() => Refused(
        Calls(("a", "{}")),
        new LlamaSharpToolRunOptions { ToolChoice = ToolChoice.None },
        "ToolCallsNotAllowed",
        "$.tool_calls",
        Tool(Open, "a"));

    [Test]
    public Task CallOfAnotherToolThanTheNamedOne_IsRefused() => Refused(
        Calls(("b", "{}")),
        new LlamaSharpToolRunOptions { ToolChoice = ToolChoice.ForFunction("a") },
        "WrongTool",
        "$.tool_calls[0].name",
        Tool(Open, "a"),
        Tool(Open, "b"));

    [TestCase("delete_all")]
    [TestCase("A")]
    [TestCase("a ")]
    public Task UnknownName_IsRefused(string name) => Refused(
        Calls(("a", "{}"), (name, "{}")),
        null,
        "UnknownTool",
        "$.tool_calls[1].name",
        Tool(Open, "a"));

    [Test]
    public Task SecondCallWithoutParallelCalls_IsRefused() => Refused(
        Calls(("a", "{}"), ("a", "{}")),
        new LlamaSharpToolRunOptions { ParallelToolCalls = false },
        "TooManyToolCalls",
        "$.tool_calls",
        Tool(Open, "a"));

    [Test]
    public Task SecondCallOfTheNamedTool_IsRefused() => Refused(
        Calls(("a", "{}"), ("a", "{}")),
        new LlamaSharpToolRunOptions { ToolChoice = ToolChoice.ForFunction("a") },
        "TooManyToolCalls",
        "$.tool_calls",
        Tool(Open, "a"));

    [TestCase("{}", ".path")]
    [TestCase("""{"path":1}""", ".path")]
    [TestCase("""{"path":"123456789"}""", ".path")]
    [TestCase("""{"path":"a","depth":4}""", ".depth")]
    [TestCase("""{"path":"a","depth":0}""", ".depth")]
    [TestCase("""{"path":"a","depth":1.5}""", ".depth")]
    [TestCase("""{"path":"a","depth":1e0}""", ".depth")]
    [TestCase("""{"path":"a","depth":3.0000000000000000000000000001}""", ".depth")]
    [TestCase("""{"path":"a","depth":10000000000000000000000000001}""", ".depth")]
    [TestCase("""{"path":"a","force":true}""", ".force")]
    public Task ArgumentsOutsideTheSchema_AreRefused(string arguments, string below) => Refused(
        Calls(("a", arguments)),
        null,
        "SchemaViolation",
        "$.tool_calls[0].arguments" + below,
        Tool(Files, "a"));

    [TestCase("""{"path":""}""")]
    [TestCase("""{"path":"12345678","depth":3}""")]
    [TestCase("""{"depth":1.000,"path":"a"}""")]
    [TestCase("""{"path":"\ud83d\ude00\ud83d\ude00\ud83d\ude00\ud83d\ude00\ud83d\ude00\ud83d\ude00\ud83d\ude00\ud83d\ude00"}""")]
    public async Task ArgumentsInsideTheSchema_AreCarriedOut(string arguments)
    {
        var (result, dispatched) = await Run(Calls(("a", arguments)), null, Tool(Files, "a"));

        result.Success.Should().BeTrue();
        dispatched.Should().Equal("a");
    }

    [TestCase("""{"type":"string","pattern":"^a.c$"}""", "\"a\\ud83d\\ude00c\"", "\"abbc\"")]
    [TestCase("""{"type":"string","pattern":"[^x]{2}"}""", "\"ab\"", "\"a\\\"\"")]
    [TestCase("""{"type":"string","pattern":"[^-a]+"}""", "\"bc\"", "\"b-\"")]
    [TestCase("""{"type":"string","pattern":"ab|cd"}""", "\"cd\"", "\"abx\"")]
    [TestCase("""{"type":"string","format":"uuid"}""", "\"01234567-89ab-cdef-0123-456789abcdef\"", "\"0123\"")]
    [TestCase("""{"type":"string","format":"email"}""", "\"a@b.hr\"", "\"a@b\"")]
    [TestCase("""{"type":"string","format":"date"}""", "\"2026-12-22\"", "\"2026-12-22\\n\"")]
    [TestCase("""{"type":"string","format":"date-time"}""", "\"2026-12-22T10:00:00Z\"", "\"2026-12-22T10:00:00\"")]
    [TestCase("""{"type":"string","format":"time"}""", "\"10:00:00\"", "\"10:00\"")]
    [TestCase("""{"type":"string","format":"ipv4"}""", "\"10.0.0.1\"", "\"10.0.0\"")]
    [TestCase("""{"type":"string","format":"uri"}""", "\"a:b\"", "\"ab\"")]
    [TestCase("""{"type":"string","format":"hostname"}""", "\"a-b.hr\"", "\"-a.hr\"")]
    [TestCase("""{"type":["string","null"]}""", "null", "1")]
    [TestCase("""{"enum":["a",{"k":[1]}]}""", "{\"k\":[1.0]}", "{\"k\":[2]}")]
    [TestCase("""{"const":1}""", "1.0", "\"1\"")]
    [TestCase("""{"anyOf":[{"type":"integer"},{"type":"null"}]}""", "null", "\"x\"")]
    [TestCase("""{"type":"array","items":{"type":"boolean"},"minItems":1,"maxItems":2}""", "[true]", "[true,true,true]")]
    [TestCase("""{"type":"array","items":[{"type":"boolean"},{"type":"null"}]}""", "[true,null]", "[true]")]
    [TestCase("""{"type":"array","maxItems":0}""", "[]", "[1]")]
    [TestCase("""{"type":"object","additionalProperties":false}""", "{}", "{\"a\":1}")]
    [TestCase("""{"type":"object","properties":{"a":{"type":"string"}},"additionalProperties":{"type":"integer"}}""", "{\"a\":\"x\",\"b\":1}", "{\"b\":\"x\"}")]
    [TestCase("""{"type":"object","properties":{"a":{"type":"string"}},"additionalProperties":true}""", "{\"b\":[1]}", "{\"a\":1}")]
    [TestCase("""{"properties":{"a":{"type":"string"}}}""", "{}", "{\"b\":1}")]
    [TestCase("""{"allOf":[{"properties":{"a":{"type":"string"}}},{"required":["a"],"properties":{"a":{"type":"string"}}}]}""", "{\"a\":\"x\"}", "{}")]
    public async Task EachAcceptedForm_IsChecked(string valueSchema, string fits, string breaks)
    {
        var schema = """{"type":"object","properties":{"v":SCHEMA},"required":["v"]}"""
            .Replace("SCHEMA", valueSchema, StringComparison.Ordinal);

        var accepted = await Run(Calls(("a", "{\"v\":" + fits + "}")), null, Tool(schema, "a"));
        var refused = await Run(Calls(("a", "{\"v\":" + breaks + "}")), null, Tool(schema, "a"));

        accepted.Dispatched.Should().Equal("a");
        refused.Result.Error!.Code.Should().Be("SchemaViolation");
        refused.Result.Error.JsonPath.Should().StartWith("$.tool_calls[0].arguments.v");
        refused.Dispatched.Should().BeEmpty();
    }

    // Two branches per level that both go on: 2 to the 30th ways without
    // remembering what a reference has already answered.
    [Test, CancelAfter(30_000)]
    public async Task BranchesThatReferToEachOther_AreTriedOncePerPlace()
    {
        const string schema = """
            {"type":"object","properties":{"v":{"$ref":"#/$defs/n"}},"required":["v"],
             "$defs":{"n":{"anyOf":[
               {"type":"object","properties":{"c":{"$ref":"#/$defs/n"},"x":{"type":"null"}},"additionalProperties":false},
               {"type":"object","properties":{"c":{"$ref":"#/$defs/n"},"y":{"type":"null"}},"additionalProperties":false}]}}}
            """;
        var value = "1";
        for (var i = 0; i < 30; i++)
            value = "{\"c\":" + value + "}";

        var (result, dispatched) = await Run(Calls(("a", "{\"v\":" + value + "}")), null, Tool(schema, "a"));

        result.Error!.Code.Should().Be("SchemaViolation");
        dispatched.Should().BeEmpty();
    }

    [TestCase("1", true)]
    [TestCase("3", true)]
    [TestCase("4", false)]
    public async Task RangeWrittenWithAFraction_IsChecked(string value, bool allowed)
    {
        const string schema =
            """{"type":"object","properties":{"n":{"type":"integer","minimum":1.0,"maximum":3.0}},"required":["n"]}""";

        var (result, dispatched) = await Run(Calls(("a", "{\"n\":" + value + "}")), null, Tool(schema, "a"));

        result.Success.Should().Be(allowed);
        dispatched.Should().HaveCount(allowed ? 1 : 0);
        if (!allowed)
            result.Error!.Code.Should().Be("SchemaViolation");
    }

    [Test]
    public async Task ArgumentsAreNotCheckedWithoutStrictTools()
    {
        var (result, dispatched) = await Run(
            Calls(("a", """{"path":1}""")),
            new LlamaSharpToolRunOptions { StrictTools = false },
            Tool(Files, "a"));

        result.Success.Should().BeTrue();
        dispatched.Should().Equal("a");
    }

    [Test]
    public async Task RefusedCall_CanBeRepaired()
    {
        var executor = new ScriptedExecutor(
            Calls(("b", "{}")),
            Calls(("a", "{}")),
            """{"text":"done"}""");
        var dispatched = new List<string>();

        var result = await LlamaSharpToolCallRunner.RunAsync(
            executor,
            [],
            [Tool(Open, "a")],
            (call, _) =>
            {
                dispatched.Add(call.Name);
                return Task.FromResult("ok");
            },
            new LlamaSharpToolRunOptions { RepairInvalidEnvelope = true, MaxRepairAttempts = 1 });

        result.Metadata.RepairCount.Should().Be(1);
        dispatched.Should().Equal("a");
        executor.Prompts[1].Messages.Should().Contain(message =>
            message.Content.Contains("UnknownTool", StringComparison.Ordinal));
    }
}
