using System.Text.Json;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class PublicExceptionGuardTests
{
    private static readonly ToolEnvelopePlan Plan = TestCatalog.Plan(maxCalls: 2);
    private static readonly ToolCall Call0 = Plan.CreateCall(
        0, "get_weather", TestCatalog.Json("""{"city":"Zagreb","unit":"celsius"}"""));
    private static readonly ToolCall Call1 = Plan.CreateCall(
        1, "get_weather", TestCatalog.Json("""{"city":"Split","unit":"celsius"}"""));

    public static IEnumerable<TestCaseData> EveryPublicGuard
    {
        get
        {
            // Readers that have already reached the state their case is about.
            var invalid = Plan.CreateTurn("Policy.", []).CreateStreamReader();
            invalid.Feed("not json");
            var twice = Plan.CreateTurn("Policy.", []).CreateStreamReader();
            twice.Feed("""{"text":"done"}""");
            twice.Complete();
            var completed = Plan.CreateTurn("Policy.", []).CreateStreamReader();
            completed.Feed("""{"text":"done"}""");
            completed.Complete();
            var rejected = Plan.CreateTurn("Policy.", []).CreateStreamReader();
            rejected.Feed("not json");
            rejected.TryComplete(out _, out _);

            yield return Guard<ArgumentNullException>(
                "definition-null-name",
                () => ToolDefinition.Create(null!, "Description.", ObjectSchema),
                "tool name is required");
            yield return Guard<ArgumentException>(
                "definition-invalid-name",
                () => ToolDefinition.Create("bad name", "Description.", ObjectSchema),
                "tool name is invalid");
            yield return Guard<ArgumentNullException>(
                "definition-null-description",
                () => ToolDefinition.Create("tool", null!, ObjectSchema),
                "description is required");
            yield return Guard<ArgumentException>(
                "definition-blank-description",
                () => ToolDefinition.Create("tool", " ", ObjectSchema),
                "no visible text");
            yield return Guard<ArgumentException>(
                "definition-control-description",
                () => ToolDefinition.Create("tool", "bad\nline", ObjectSchema),
                "control character");
            yield return Guard<ArgumentException>(
                "definition-non-object-schema",
                () => ToolDefinition.Create("tool", "Description.", TestCatalog.Json("[]")),
                "must be a JSON object");
            yield return Guard<ArgumentException>(
                "definition-disposed-schema",
                () => ToolDefinition.Create(
                    "tool", "Description.", Disposed("""{"type":"object"}""")),
                "owning JsonDocument has already been disposed");
            yield return Guard<ArgumentNullException>(
                "definition-null-json",
                () => ToolDefinition.Parse("tool", "Description.", null!),
                "schema text cannot be null");
            yield return Guard<ArgumentException>(
                "definition-malformed-json",
                () => ToolDefinition.Parse("tool", "Description.", "{"),
                "not one complete strict JSON object");
            yield return Guard<ArgumentNullException>(
                "choice-null-name", () => ToolChoice.Named(null!), "tool name is required");
            yield return Guard<ArgumentException>(
                "choice-invalid-name", () => ToolChoice.Named("bad name"), "tool name is invalid");
            yield return Guard<ArgumentNullException>(
                "message-null-text", () => ToolMessage.User(null!), "Message text cannot be null");
            yield return Guard<ArgumentException>(
                "message-blank-text", () => ToolMessage.Assistant(" "), "no visible content");
            yield return Guard<ArgumentNullException>(
                "calls-null", () => ToolMessage.AssistantCalls(null!), "call collection cannot be null");
            yield return Guard<ArgumentException>(
                "calls-empty", () => ToolMessage.AssistantCalls([]), "at least one validated call");
            yield return Guard<ArgumentException>(
                "calls-null-entry", () => ToolMessage.AssistantCalls([null!]), "contains null at index 0");
            yield return Guard<ArgumentException>(
                "calls-noncontiguous", () => ToolMessage.AssistantCalls([Call1]), "reports call index 1");
            yield return Guard<ArgumentNullException>(
                "result-null-call",
                () => ToolMessage.ToolResult(null!, "{}"),
                "validated ToolCall is required");
            yield return Guard<ArgumentNullException>(
                "result-null-content", () => ToolMessage.ToolResult(Call0, null!), "content cannot be null");
            yield return Guard<ArgumentNullException>(
                "plan-null-catalog", () => ToolEnvelopePlan.Compile(null!), "tool catalog is required");
            yield return Guard<ArgumentException>(
                "plan-null-entry", () => ToolEnvelopePlan.Compile([null!]), "contains null at index 0");
            yield return Guard<ToolEnvelopePlanException>(
                "plan-null-limits",
                () => ToolEnvelopePlan.Compile([], new ToolEnvelopePlanOptions { Limits = null! }),
                "Limits cannot be null");
            yield return Guard<ArgumentNullException>(
                "turn-null-system", () => Plan.CreateTurn(null!, []), "system prompt cannot be null");
            yield return Guard<ArgumentNullException>(
                "turn-null-history", () => Plan.CreateTurn("Policy.", null!), "history cannot be null");
            yield return Guard<ArgumentException>(
                "turn-null-history-entry",
                () => Plan.CreateTurn("Policy.", [null!]),
                "contains null at index 0");
            yield return Guard<ArgumentException>(
                "turn-system-history",
                () => Plan.CreateTurn("Policy.", [Plan.CreateTurn("Old.", []).Prompt[0]]),
                "has the System role");
            yield return Guard<ArgumentException>(
                "turn-required-without-tools",
                () => TestCatalog.Plan(tools: []).CreateTurn("Policy.", [], ToolChoice.Required),
                "contains no tools");
            yield return Guard<ArgumentException>(
                "turn-unknown-named-tool",
                () => Plan.CreateTurn("Policy.", [], ToolChoice.Named("missing")),
                "not in this plan");
            yield return Guard<ArgumentOutOfRangeException>(
                "call-negative-index",
                () => Plan.CreateCall(-1, "get_weather", Call0.Arguments),
                "cannot be negative");
            yield return Guard<ArgumentOutOfRangeException>(
                "call-index-over-limit",
                () => Plan.CreateCall(2, "get_weather", Call0.Arguments),
                "between zero and 1");
            yield return Guard<ArgumentNullException>(
                "call-null-name",
                () => Plan.CreateCall(0, null!, Call0.Arguments),
                "exact catalog tool name");
            yield return Guard<ToolEnvelopeException>(
                "call-undefined-arguments",
                () => Plan.CreateCall(0, "get_weather", default),
                "supplied value was Undefined");
            yield return Guard<ArgumentException>(
                "call-disposed-arguments",
                () => Plan.CreateCall(
                    0, "get_weather", Disposed("""{"city":"Zagreb","unit":"celsius"}""")),
                "persisted call arguments cannot be read");
            yield return Guard<ArgumentNullException>(
                "parse-null-output",
                () => Plan.CreateTurn("Policy.", []).Parse(null!),
                "Model output cannot be null");
            yield return Guard<ArgumentNullException>(
                "stream-null-fragment",
                () => Plan.CreateTurn("Policy.", []).CreateStreamReader().Feed(null!),
                "fragment cannot be null");
            yield return Guard<ToolEnvelopeException>(
                "stream-complete-invalid-output", () => invalid.Complete(), "model response is invalid");
            yield return Guard<InvalidOperationException>(
                "stream-complete-twice", () => twice.Complete(), "already been called");
            yield return Guard<InvalidOperationException>(
                "stream-feed-after-completion",
                () => completed.Feed("more"),
                "already completed successfully");
            yield return Guard<InvalidOperationException>(
                "stream-feed-after-rejection", () => rejected.Feed("more"), "already rejected the response");
            yield return Guard<ArgumentNullException>(
                "runner-null-executor",
                () => ToolEnvelopeRunner.RunAsync(null!, Plan, "Policy.", [], Dispatch),
                "model executor is required");
            yield return Guard<ArgumentNullException>(
                "runner-null-plan",
                () => ToolEnvelopeRunner.RunAsync(Model, null!, "Policy.", [], Dispatch),
                "compiled ToolEnvelopePlan is required");
            yield return Guard<ArgumentNullException>(
                "runner-null-system",
                () => ToolEnvelopeRunner.RunAsync(Model, Plan, null!, [], Dispatch),
                "system prompt cannot be null");
            yield return Guard<ArgumentNullException>(
                "runner-null-history",
                () => ToolEnvelopeRunner.RunAsync(Model, Plan, "Policy.", null!, Dispatch),
                "messages are required");
            yield return Guard<ArgumentNullException>(
                "runner-null-dispatch",
                () => ToolEnvelopeRunner.RunAsync(Model, Plan, "Policy.", [], null!),
                "tool dispatcher is required");
            yield return Guard<ArgumentException>(
                "runner-null-initial-choice",
                () => Run(new ToolRunOptions { InitialChoice = null! }),
                "InitialChoice is required");
            yield return Guard<ArgumentException>(
                "runner-null-follow-up-choice",
                () => Run(new ToolRunOptions { FollowUpChoice = null! }),
                "FollowUpChoice is required");
            yield return Guard<ArgumentException>(
                "runner-invalid-follow-up-choice",
                () => Run(new ToolRunOptions { FollowUpChoice = ToolChoice.Required }),
                "accept only ToolChoice.Auto or ToolChoice.None");
            yield return Guard<ArgumentException>(
                "runner-zero-turns",
                () => Run(new ToolRunOptions { MaxModelTurns = 0 }),
                "MaxModelTurns must be greater than zero");
            yield return Guard<ArgumentException>(
                "runner-zero-attempts",
                () => Run(new ToolRunOptions { MaxAttemptsPerTurn = 0 }),
                "MaxAttemptsPerTurn must be greater than zero");
        }
    }

    [TestCaseSource(nameof(EveryPublicGuard))]
    public void EveryPublicGuard_ExplainsTheInvalidValueAndNextAction(
        Action guard,
        Type exceptionType,
        string requiredText)
    {
        Exception? exception = null;
        try
        {
            guard();
        }
        catch (Exception caught)
        {
            exception = caught;
        }

        var name = TestContext.CurrentContext.Test.Name;
        exception.Should().NotBeNull($"guard case '{name}' must throw");
        exceptionType.IsInstanceOfType(exception).Should().BeTrue(
            $"guard case '{name}' should throw {exceptionType.Name}, but threw "
            + exception!.GetType().Name);
        exception!.Message.Should().Contain(requiredText)
            .And.MatchRegex("(?i)(supply|use|pass|replace|remove|create|compile|return|retry|fix|"
                + "correct|rehydrate|report|set|raise|reduce|inspect|yield|apply|provide)");
        exception.Message.Length.Should().BeGreaterThan(60);
        if (exception is ArgumentException argument)
            argument.ParamName.Should().NotBeNullOrWhiteSpace();
    }

    private static TestCaseData Guard<TException>(string name, Action action, string requiredText) =>
        new TestCaseData(action, typeof(TException), requiredText).SetName($"Guard_{name}");

    private static QueueExecutor Model => new("""{"text":"done"}""");

    private static ToolDispatcher Dispatch => (_, _) => ValueTask.FromResult("{}");

    private static Task Run(ToolRunOptions options) =>
        ToolEnvelopeRunner.RunAsync(Model, Plan, "Policy.", [], Dispatch, options);

    private static JsonElement Disposed(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement;
    }

    private static JsonElement ObjectSchema => TestCatalog.Json("""
        {
          "type": "object",
          "properties": {},
          "additionalProperties": false
        }
        """);
}
