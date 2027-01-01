namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class ManualHistoryCombinationTests
{
    [Test]
    public void EveryNonSystemHistoryOrder_RemainsAvailableToManualControl(
        [ValueSource(nameof(HistorySequences))] string sequence,
        [Values(
            ToolChoiceKind.Auto,
            ToolChoiceKind.None,
            ToolChoiceKind.Required,
            ToolChoiceKind.Named)] ToolChoiceKind kind)
    {
        var choice = kind switch
        {
            ToolChoiceKind.Auto => ToolChoice.Auto,
            ToolChoiceKind.None => ToolChoice.None,
            ToolChoiceKind.Required => ToolChoice.Required,
            _ => ToolChoice.Named("get_weather"),
        };
        var plan = TestCatalog.Plan();
        var call = WeatherCall(plan);
        var messages = sequence.Select(symbol => Message(symbol, call)).ToArray();

        var turn = plan.CreateTurn("Policy.", messages, choice);

        turn.Choice.Should().Be(choice);
        turn.Prompt[0].Role.Should().Be(ToolMessageRole.System);
        turn.Prompt.Skip(1).Should().Equal(messages);
    }

    [Test]
    public void SystemMessagesAreRejectedAtEveryHistoryPosition(
        [Range(0, 4)] int insertionIndex)
    {
        var plan = TestCatalog.Plan();
        var call = WeatherCall(plan);
        var messages = new List<ToolMessage>
        {
            ToolMessage.User("User."),
            ToolMessage.Assistant("Assistant."),
            ToolMessage.AssistantCalls([call]),
            ToolMessage.ToolResult(call, "{}"),
        };
        messages.Insert(insertionIndex, plan.CreateTurn("Old policy.", []).Prompt[0]);

        Action create = () => plan.CreateTurn("Policy.", messages);

        create.Should().Throw<ArgumentException>()
            .WithParameterName("messages")
            .WithMessage($"*message {insertionIndex} has the System role*");
    }

    private static ToolCall WeatherCall(ToolEnvelopePlan plan) => plan.CreateCall(
        0, "get_weather", TestCatalog.Json("""{"city":"Zagreb","unit":"celsius"}"""));

    private static ToolMessage Message(char symbol, ToolCall call) => symbol switch
    {
        'U' => ToolMessage.User("User message."),
        'A' => ToolMessage.Assistant("Assistant message."),
        'C' => ToolMessage.AssistantCalls([call]),
        'R' => ToolMessage.ToolResult(call, "{}"),
        _ => throw new ArgumentOutOfRangeException(
            nameof(symbol),
            symbol,
            "The manual-history matrix contains an unknown message symbol."),
    };

    // The empty history and every order of up to three of the four message kinds.
    private static IEnumerable<string> HistorySequences()
    {
        string[] longest = [string.Empty];
        IEnumerable<string> all = longest;
        for (var length = 1; length <= 3; length++)
        {
            longest = longest
                .SelectMany(prefix => "UACR".Select(symbol => prefix + symbol))
                .ToArray();
            all = all.Concat(longest);
        }

        return all;
    }
}
