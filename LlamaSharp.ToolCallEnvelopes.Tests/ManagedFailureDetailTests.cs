namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class ManagedFailureDetailTests
{
    private const string ExceptionMessage = "detail\nwith\tcontrol-and-long-suffix";
    private const string SanitizedPreview = "detail\\nwith\\tcontro";

    public static IEnumerable<TestCaseData> EveryHostCallbackBoundary =>
        new[] { "inference", "dispatcher", "observer" }
            .Select(boundary => new TestCaseData(boundary).SetName($"Details_{boundary}"));

    [TestCaseSource(nameof(EveryHostCallbackBoundary))]
    public async Task EveryHostCallbackFailure_PreservesTypeAndBoundedSanitizedDetail(
        string boundary)
    {
        var plan = TestCatalog.Plan(
            limits: ToolEnvelopeLimits.Constrained with
            {
                MaxDiagnosticPreviewCharacters = 20,
            });
        var executor = boundary == "inference"
            ? new QueueExecutor((_, _) => throw new TestAdapterException(ExceptionMessage))
            : new QueueExecutor(boundary == "dispatcher"
                ? TestCatalog.ToolRequest(
                    "get_weather",
                    "{\"city\":\"Zagreb\",\"unit\":\"celsius\"}")
                : "{\"text\":\"done\"}");
        ToolDispatcher dispatcher = boundary == "dispatcher"
            ? (_, _) => throw new TestAdapterException(ExceptionMessage)
            : (_, _) => ValueTask.FromResult("{}");
        ToolRunObserver? observer = boundary == "observer"
            ? (_, _) => throw new TestAdapterException(ExceptionMessage)
            : null;

        var result = await ToolEnvelopeRunner.RunAsync(
            executor,
            plan,
            "Policy.",
            [ToolMessage.User("Request.")],
            dispatcher,
            new ToolRunOptions
            {
                InitialChoice = boundary == "dispatcher"
                    ? ToolChoice.Required
                    : ToolChoice.Auto,
                MaxAttemptsPerTurn = 1,
                Observer = observer,
            });

        var failure = result.Should().BeOfType<ToolRunResult.Failed>().Which.Failure;
        failure.Exception.Should().BeOfType<TestAdapterException>()
            .Which.Message.Should().Be(ExceptionMessage);
        failure.Message.Should().Contain($"TestAdapterException: {SanitizedPreview}")
            .And.NotContain("control-and-long-suffix")
            .And.NotContain("\n")
            .And.NotContain("\t");
        failure.Code.Should().Be(boundary switch
        {
            "inference" => ToolRunFailureCode.InferenceFailed,
            "dispatcher" => ToolRunFailureCode.ToolExecutionFailed,
            "observer" => ToolRunFailureCode.ObserverFailed,
            _ => throw new ArgumentOutOfRangeException(nameof(boundary)),
        });
    }

    // The last argument is the event the observer throws at: one inside the stream, one outside.
    [TestCase("inference", null, ToolRunFailureCode.InferenceFailed)]
    [TestCase("dispatcher", null, ToolRunFailureCode.ToolExecutionFailed)]
    [TestCase("observer", typeof(ToolRunEvent.AssistantTextDelta), ToolRunFailureCode.ObserverFailed)]
    [TestCase("observer", typeof(ToolRunEvent.AttemptStarted), ToolRunFailureCode.ObserverFailed)]
    public async Task AnExceptionWhoseMessageCannotBeRead_IsStillTheFailure(
        string boundary,
        Type? eventType,
        ToolRunFailureCode code)
    {
        var thrown = new UnreadableException();
        var executor = boundary == "inference"
            ? new QueueExecutor((_, _) => throw thrown)
            : new QueueExecutor(boundary == "dispatcher"
                ? TestCatalog.ToolRequest(
                    "get_weather",
                    "{\"city\":\"Zagreb\",\"unit\":\"celsius\"}")
                : "{\"text\":\"done\"}");

        var result = await ToolEnvelopeRunner.RunAsync(
            executor,
            TestCatalog.Plan(),
            "Policy.",
            [ToolMessage.User("Request.")],
            (_, _) => boundary == "dispatcher" ? throw thrown : ValueTask.FromResult("{}"),
            new ToolRunOptions
            {
                InitialChoice = boundary == "dispatcher" ? ToolChoice.Required : ToolChoice.Auto,
                MaxAttemptsPerTurn = 1,
                Observer = (update, _) => update.GetType() == eventType
                    ? throw thrown
                    : ValueTask.CompletedTask,
            });

        var failure = result.Should().BeOfType<ToolRunResult.Failed>().Which.Failure;
        failure.Code.Should().Be(code);
        failure.Exception.Should().BeSameAs(thrown);
        failure.Message.Should().Contain(nameof(UnreadableException))
            .And.Contain(nameof(InvalidOperationException));
    }

    private sealed class UnreadableException : Exception
    {
        public override string Message => throw new InvalidOperationException("unreadable");
    }
}
