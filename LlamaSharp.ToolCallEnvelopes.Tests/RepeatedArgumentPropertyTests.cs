namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class RepeatedArgumentPropertyTests
{
    private const string Schema =
        """
        {
          "type": "object",
          "properties": {
            "a": { "type": "integer" },
            "o": {
              "type": "object",
              "properties": { "a": { "type": "integer" } },
              "additionalProperties": false
            },
            "list": {
              "type": "array",
              "items": {
                "type": "object",
                "properties": { "a": { "type": "integer" } },
                "additionalProperties": false
              }
            }
          },
          "additionalProperties": false
        }
        """;

    [TestCase("""{"a":1,"a":2}""", "/a")]
    [TestCase("""{"a":1,"\u0061":2}""", "/a")]
    [TestCase("""{"a":1,"a":"wrong"}""", "/a")]
    [TestCase("""{"o":{"a":1,"a":1}}""", "/o/a")]
    [TestCase("""{"list":[{},{"a":1,"\u0061":1}]}""", "/list/1/a")]
    [TestCase("""{"o":{},"o":{}}""", "/o")]
    public void EveryRoute_ReportsARepeatedArgumentAsADuplicateProperty(
        string arguments,
        string pointer)
    {
        var turn = Turn();
        var output = TestCatalog.ToolRequest("repeat", arguments);
        var reader = turn.CreateStreamReader();
        reader.Feed(output);

        turn.TryParse(output, out _, out var parsed).Should().BeFalse();
        reader.TryComplete(out _, out var streamed).Should().BeFalse();
        Action load = () => Plan().CreateCall(0, "repeat", TestCatalog.Json(arguments));

        foreach (var error in new[] { parsed!, streamed! })
        {
            error.Code.Should().Be(ToolEnvelopeErrorCode.DuplicateProperty);
            error.JsonPointer.Should().Be($"/tool_calls/0/arguments{pointer}");
        }

        var loaded = load.Should().Throw<ToolEnvelopeException>().Which.Error;
        loaded.Code.Should().Be(ToolEnvelopeErrorCode.DuplicateProperty);
        loaded.JsonPointer.Should().Be($"/arguments{pointer}");
    }

    [Test]
    public void TheMessage_NamesThePropertyAndAdvisesOnArguments()
    {
        Turn().TryParse(
            TestCatalog.ToolRequest("repeat", """{"a":1,"a":2}"""),
            out _,
            out var error).Should().BeFalse();

        error!.Message.Should().Contain("Property 'a' is repeated.")
            .And.Contain("(DuplicateProperty)")
            .And.Contain("return an arguments object");
    }

    [Test]
    public void TheSameNameInDifferentObjects_IsNotARepeat() =>
        Turn().TryParse(
            TestCatalog.ToolRequest("repeat", """{"a":1,"o":{"a":1},"list":[{"a":1},{"a":1}]}"""),
            out _,
            out _).Should().BeTrue();

    private static ToolEnvelopePlan Plan() =>
        TestCatalog.Plan(tools: [ToolDefinition.Parse("repeat", "Checks repeats.", Schema)]);

    private static ToolEnvelopeTurn Turn() =>
        Plan().CreateTurn("", [ToolMessage.User("Go.")], ToolChoice.Required);
}
