using System.Text;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class InvalidUnicodeOutputTests
{
    private const string Schema =
        """
        {
          "type":"object",
          "properties":{"a":{"type":"string"}},
          "additionalProperties":false
        }
        """;

    private const string Valid = """{"tool_calls":[{"name":"t","arguments":{"a":"x"}}]}""";

    // Built here, not in attributes: attribute metadata cannot hold an unpaired surrogate.
    public static IEnumerable<TestCaseData> BadOutputs
    {
        get
        {
            foreach (var unit in new[] { "d800", "dc00" })
            {
                var escaped = "\\u" + unit;
                var raw = ((char)Convert.ToInt32(unit, 16)).ToString();
                foreach (var (kind, bad) in new[] { ("escaped", escaped), ("raw", raw) })
                {
                    yield return Case(
                        $"{kind}_{unit}_tool_name",
                        $$$"""{"tool_calls":[{"name":"{{{bad}}}","arguments":{}}]}""",
                        ToolEnvelopeErrorCode.MalformedJson,
                        kind == "raw" ? "" : "/tool_calls/0/name");
                    yield return Case(
                        $"{kind}_{unit}_root_name",
                        $$"""{"{{bad}}":1}""",
                        ToolEnvelopeErrorCode.MalformedJson,
                        "");
                    yield return Case(
                        $"{kind}_{unit}_call_field_name",
                        $$"""{"tool_calls":[{"{{bad}}":1}]}""",
                        ToolEnvelopeErrorCode.MalformedJson,
                        kind == "raw" ? "" : "/tool_calls/0");
                    yield return Case(
                        $"{kind}_{unit}_argument_name",
                        Request($$"""{"{{bad}}":1}"""),
                        kind == "raw"
                            ? ToolEnvelopeErrorCode.MalformedJson
                            : ToolEnvelopeErrorCode.SchemaViolation,
                        kind == "raw" ? "" : "/tool_calls/0/arguments");
                }

                yield return Case(
                    $"raw_{unit}_between_tokens",
                    "{" + raw + "\"text\":\"a\"}",
                    ToolEnvelopeErrorCode.MalformedJson,
                    "");
                yield return Case(
                    $"raw_{unit}_in_text",
                    "{\"text\":\"a" + raw + "\"}",
                    ToolEnvelopeErrorCode.MalformedJson,
                    "");
            }
        }
    }

    [TestCaseSource(nameof(BadOutputs))]
    public void TryParse_RejectsInvalidUnicode(
        string output,
        ToolEnvelopeErrorCode code,
        string pointer)
    {
        Turn().TryParse(output, out var outcome, out var error).Should().BeFalse();

        outcome.Should().BeNull();
        error!.Code.Should().Be(code);
        error.JsonPointer.Should().Be(pointer);
        error.Message.Should().Contain("surrogate");
    }

    [TestCaseSource(nameof(BadOutputs))]
    public void StreamReader_RejectsInvalidUnicodeWholeAndCharacterByCharacter(
        string output,
        ToolEnvelopeErrorCode code,
        string pointer)
    {
        Stream(Turn(), [output]).Should().BeFalse($"{code} at '{pointer}' is expected");
        Stream(Turn(), output.Select(character => character.ToString())).Should().BeFalse();
    }

    [TestCase("enum", "d800")]
    [TestCase("enum", "dc00")]
    [TestCase("const", "d800")]
    [TestCase("const", "dc00")]
    public void TryParse_RejectsInvalidArgumentStringBeforeComparingLiterals(
        string keyword,
        string unit)
    {
        var literal = keyword == "enum" ? "\"enum\":[\"x\"]" : "\"const\":\"x\"";
        var turn = Turn(Schema.Replace("\"type\":\"string\"", "\"type\":\"string\"," + literal));

        turn.TryParse(Request($$"""{"a":"\u{{unit}}"}"""), out _, out var error)
            .Should().BeFalse();

        error!.Code.Should().Be(ToolEnvelopeErrorCode.SchemaViolation);
        error.JsonPointer.Should().Be("/tool_calls/0/arguments/a");
        error.Message.Should().Contain("surrogate");
    }

    [Test]
    public void CreateCall_RejectsInvalidArgumentName()
    {
        Action create = () => Plan().CreateCall(0, "t", TestCatalog.Json("""{"\ud800":1}"""));

        create.Should().Throw<ToolEnvelopeException>()
            .Which.Error.JsonPointer.Should().Be("/arguments");
    }

    [Test]
    public async Task RunAsync_RetriesAfterAnInvalidNameWithoutDispatch()
    {
        var executor = new QueueExecutor(
            """{"tool_calls":[{"name":"\ud800","arguments":{}}]}""",
            """{"text":"ok"}""");
        var dispatches = 0;

        var result = await ToolEnvelopeRunner.RunAsync(
            executor,
            Plan(),
            "Answer.",
            [ToolMessage.User("Go.")],
            (_, _) =>
            {
                dispatches++;
                return ValueTask.FromResult(string.Empty);
            });

        result.Should().BeOfType<ToolRunResult.Completed>();
        executor.CallCount.Should().Be(2);
        dispatches.Should().Be(0);
    }

    [Test]
    public void TryParse_AcceptsAValidCallWithTheLargestSchemaDepth()
    {
        var limits = ToolEnvelopeLimits.Constrained with { MaxSchemaDepth = int.MaxValue };

        Turn(limits: limits).TryParse(Valid, out _, out var error).Should().BeTrue();

        error.Should().BeNull();
    }

    [Test]
    public void TryParse_NeverThrowsAndAgreesWithStreamingOnMutatedEnvelopes()
    {
        string[] seeds =
        [
            Valid,
            """{"text":"hello"}""",
            """{"refusal":"no"}""",
            """{"tool_calls":[{"name":"t","arguments":{}}]}""",
        ];
        string[] fragments =
        [
            "\\ud800", "\\udc00", "\ud800", "\udc00", "\ud83d\ude00", "{", "}", "[", "]",
            "\"", "\\", ":", ",", "0", "-1.5e3", "null", " ", "a",
        ];
        var random = new Random(1234);
        var turn = TestCatalog.Turn(allowRefusal: true, tools: [Tool(Schema)]);
        var accepted = 0;
        var rejected = 0;

        for (var iteration = 0; iteration < 1_000; iteration++)
        {
            var output = new StringBuilder(seeds[random.Next(seeds.Length)]);
            for (var mutation = random.Next(1, 4); mutation > 0; mutation--)
            {
                var at = random.Next(output.Length + 1);
                if (random.Next(3) == 0 && at < output.Length)
                    output.Remove(at, 1);
                output.Insert(at, fragments[random.Next(fragments.Length)]);
            }

            var text = output.ToString();
            var shown = string.Join(' ', text.Select(character => ((int)character).ToString("X4")));
            var whole = false;
            Action parse = () => whole = turn.TryParse(text, out _, out _);

            parse.Should().NotThrow($"iteration {iteration}, UTF-16 units {shown}");
            Stream(turn, text.Select(character => character.ToString()))
                .Should().Be(whole, $"iteration {iteration}, UTF-16 units {shown}");
            if (whole)
                accepted++;
            else
                rejected++;
        }

        accepted.Should().BePositive();
        rejected.Should().BePositive();
    }

    private static bool Stream(ToolEnvelopeTurn turn, IEnumerable<string> fragments)
    {
        var reader = turn.CreateStreamReader();
        try
        {
            foreach (var fragment in fragments)
                reader.Feed(fragment);
        }
        catch (ToolEnvelopeException)
        {
            return false;
        }

        return reader.TryComplete(out _, out _);
    }

    private static string Request(string arguments) => TestCatalog.ToolRequest("t", arguments);

    private static ToolDefinition Tool(string schema) => ToolDefinition.Parse("t", "Test.", schema);

    private static ToolEnvelopePlan Plan(
        string schema = Schema,
        ToolEnvelopeLimits? limits = null) =>
        TestCatalog.Plan(limits: limits, tools: [Tool(schema)]);

    private static ToolEnvelopeTurn Turn(
        string schema = Schema,
        ToolEnvelopeLimits? limits = null) =>
        TestCatalog.Turn(tools: [Tool(schema)], limits: limits);

    private static TestCaseData Case(
        string name,
        string output,
        ToolEnvelopeErrorCode code,
        string pointer) =>
        new TestCaseData(output, code, pointer).SetName($"{{m}}_{name}");
}
