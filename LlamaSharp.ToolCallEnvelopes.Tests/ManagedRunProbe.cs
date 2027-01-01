namespace LlamaSharp.ToolCallEnvelopes.Tests;

// One managed run with ordinary inputs, of which a test sets only what it is about. It records
// every event and every dispatched call.
internal sealed class ManagedRunProbe(ILlamaSharpToolExecutor executor)
{
    internal ToolEnvelopePlan Plan { get; init; } = TestCatalog.Plan();
    internal string SystemPrompt { get; init; } = "Policy.";
    internal IEnumerable<ToolMessage> History { get; init; } = [ToolMessage.User("Request.")];
    internal ToolDispatcher Dispatch { get; init; } = (_, _) => ValueTask.FromResult("{}");

    // Its observer is called after the event was recorded.
    internal ToolRunOptions Options { get; init; } = new();
    internal CancellationToken Cancellation { get; init; }

    // False for a run without an observer, which then records no events.
    internal bool Observes { get; init; } = true;

    internal List<ToolRunEvent> Events { get; } = [];
    internal List<ToolCall> Dispatched { get; } = [];

    internal Task<ToolRunResult> RunAsync() => ToolEnvelopeRunner.RunAsync(
        executor,
        Plan,
        SystemPrompt,
        History,
        (call, token) =>
        {
            Dispatched.Add(call);
            return Dispatch(call, token);
        },
        Options with { Observer = Observes ? RecordAsync : null },
        Cancellation);

    private ValueTask RecordAsync(ToolRunEvent update, CancellationToken token)
    {
        Events.Add(update);
        return Options.Observer?.Invoke(update, token) ?? ValueTask.CompletedTask;
    }

    internal async Task<ToolRunResult.Completed> CompleteAsync() =>
        (await RunAsync()).Should().BeOfType<ToolRunResult.Completed>().Which;

    internal async Task<ToolRunResult.Failed> FailAsync(ToolRunFailureCode code)
    {
        var failed = (await RunAsync()).Should().BeOfType<ToolRunResult.Failed>().Which;
        failed.Failure.Code.Should().Be(code);
        return failed;
    }
}

// The plan, choice and reply of a run in which the given event occurs in the first attempt.
internal sealed record RunReaching(
    ToolEnvelopePlan Plan,
    ToolChoice Choice,
    string Output,
    int MaxAttempts = 1)
{
    internal static readonly Type[] EventTypes =
    [
        typeof(ToolRunEvent.AttemptStarted),
        typeof(ToolRunEvent.AssistantTextDelta),
        typeof(ToolRunEvent.RefusalDelta),
        typeof(ToolRunEvent.ToolArgumentsDelta),
        typeof(ToolRunEvent.AttemptAccepted),
        typeof(ToolRunEvent.AttemptRejected),
        typeof(ToolRunEvent.ToolDispatchStarted),
        typeof(ToolRunEvent.ToolDispatchCompleted),
    ];

    internal static RunReaching Event(Type type) => type.Name switch
    {
        nameof(ToolRunEvent.RefusalDelta) => new(
            TestCatalog.Plan(allowRefusal: true), ToolChoice.None, """{"refusal":"declined"}"""),
        nameof(ToolRunEvent.AssistantTextDelta)
            or nameof(ToolRunEvent.AttemptAccepted)
            or nameof(ToolRunEvent.AttemptStarted) => new(
                TestCatalog.Plan(), ToolChoice.None, """{"text":"done"}"""),
        nameof(ToolRunEvent.AttemptRejected) => new(
            TestCatalog.Plan(), ToolChoice.Auto, "not json", MaxAttempts: 2),
        _ => new(TestCatalog.Plan(), ToolChoice.Required, TestCatalog.WeatherRequest()),
    };
}
