using FluentAssertions;
using static LlamaSharp.ToolCallEnvelopes.Tests.SafetyTestSupport;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class RunnerOutputLimitTests
{
    private const string Reply = """{"text":"0123456789012345678901234567890123456789"}""";

    private static Task<LlamaSharpToolRunResult> Run(
        LlamaSharpToolRunOptions options,
        params string[] replies) =>
        LlamaSharpToolCallRunner.TryRunAsync(
            new ScriptedExecutor(replies),
            [],
            [],
            (_, _) => Task.FromResult("unused"),
            options);

    [Test]
    public async Task ReplyAtTheLimit_IsAccepted()
    {
        var result = await Run(new LlamaSharpToolRunOptions { MaxOutputCharacters = Reply.Length }, Reply);

        result.Success.Should().BeTrue();
    }

    [Test]
    public async Task ReplyOverTheLimit_IsOutputTooLarge()
    {
        var result = await Run(new LlamaSharpToolRunOptions { MaxOutputCharacters = Reply.Length - 1 }, Reply);

        result.Error!.Code.Should().Be("OutputTooLarge");
    }

    [Test]
    public async Task ReplyOverTheLimit_CanBeRepaired()
    {
        var result = await Run(
            new LlamaSharpToolRunOptions
            {
                MaxOutputCharacters = 30,
                RepairInvalidEnvelope = true,
                MaxRepairAttempts = 1,
            },
            Reply,
            """{"text":"short"}""");

        result.Value!.AssistantText.Should().Be("short");
        result.Value.Metadata.RepairCount.Should().Be(1);
    }

    [TestCase(0)]
    [TestCase(-1)]
    public async Task LimitThatIsNotPositive_Throws(int limit)
    {
        var act = () => Run(new LlamaSharpToolRunOptions { MaxOutputCharacters = limit }, Reply);

        await act.Should().ThrowAsync<ArgumentOutOfRangeException>();
    }

    [Test]
    public void DefaultLimit_IsOneMebiCharacter()
    {
        new LlamaSharpToolRunOptions().MaxOutputCharacters.Should().Be(1_048_576);
    }
}
