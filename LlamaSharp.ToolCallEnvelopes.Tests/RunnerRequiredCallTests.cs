using FluentAssertions;
using static LlamaSharp.ToolCallEnvelopes.Tests.SafetyTestSupport;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class RunnerRequiredCallTests
{
    private const string Text = """{"text":"ok"}""";
    private const string Refusal = """{"refusal":"no"}""";

    private static IEnumerable<TestCaseData> ForcedChoices()
    {
        foreach (var (name, choice) in new[] { ("required", ToolChoice.Required), ("named", ToolChoice.ForFunction("a")) })
        {
            yield return new TestCaseData(choice, Text).SetArgDisplayNames(name, "text");
            // The grammar allows no refusal where a call is forced.
            yield return new TestCaseData(choice, Refusal).SetArgDisplayNames(name, "refusal");
        }
    }

    [TestCaseSource(nameof(ForcedChoices))]
    public async Task ReplyWithoutACall_IsRefusedWhereOneIsForced(ToolChoice choice, string reply)
    {
        var (result, dispatched) = await Run(choice, new ScriptedExecutor(reply), repair: false);

        result.Error.Should().NotBeNull();
        result.Error!.Code.Should().Be("ToolCallRequired");
        dispatched.Should().Be(0);
    }

    [Test]
    public async Task RepairTurn_CanStillCallTheTool()
    {
        var (result, dispatched) = await Run(
            ToolChoice.Required,
            new ScriptedExecutor(Text, Calls(("a", "{}")), """{"text":"done"}"""),
            repair: true);

        result.Error.Should().BeNull();
        dispatched.Should().Be(1);
    }

    [TestCase(Text)]
    [TestCase(Refusal)]
    public async Task AfterTheCall_TheRunEndsAsBefore(string last)
    {
        var (result, dispatched) = await Run(
            ToolChoice.Required, new ScriptedExecutor(Calls(("a", "{}")), last), repair: false);

        result.Error.Should().BeNull();
        dispatched.Should().Be(1);
    }

    private static async Task<(LlamaSharpToolRunResult Result, int Dispatched)> Run(
        ToolChoice choice, ScriptedExecutor executor, bool repair)
    {
        var dispatched = 0;
        var result = await LlamaSharpToolCallRunner.TryRunAsync(
            executor,
            [],
            [Tool("""{"type":"object"}""", "a")],
            (_, _) => { dispatched++; return Task.FromResult("ok"); },
            new LlamaSharpToolRunOptions
            {
                ToolChoice = choice,
                AllowRefusal = true,
                StrictTools = false,
                RepairInvalidEnvelope = repair,
                MaxRepairAttempts = 1,
            });
        return (result, dispatched);
    }
}
