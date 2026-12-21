namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class NumberCheckOrderTests
{
    [TestCase("integer", "\"const\":1")]
    [TestCase("number", "\"const\":1")]
    [TestCase("integer", "\"enum\":[1,2]")]
    [TestCase("number", "\"enum\":[1,2]")]
    public void OverLongNumber_IsRefusedBeforeItIsComparedWithLiterals(
        string type,
        string constraint)
    {
        var schema =
            $"{{\"type\":\"object\",\"properties\":{{\"v\":{{\"type\":\"{type}\","
            + $"{constraint}}}}},\"additionalProperties\":false}}";
        var turn = TestCatalog.Turn(
            tools: [ToolDefinition.Parse("t", "Test.", schema)],
            limits: ToolEnvelopeLimits.Constrained with { MaxGeneratedNumberCharacters = 4 });

        turn.TryParse(TestCatalog.ToolRequest("t", "{\"v\":12345}"), out _, out var error)
            .Should().BeFalse();

        error!.Message.Should().Contain("The number must fit within 4 characters");
    }
}
