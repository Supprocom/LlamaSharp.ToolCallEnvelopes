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
        var property = $"{{\"type\":\"{type}\",{constraint}}}";
        var turn = TestCatalog.Turn(
            tools: [TestCatalog.ValueTool(property, required: false)],
            limits: ToolEnvelopeLimits.Constrained with { MaxGeneratedNumberCharacters = 4 });

        var error = turn.ErrorFor(TestCatalog.ValueRequest("12345"));

        error.Message.Should().Contain("The number must fit within 4 characters");
    }
}
