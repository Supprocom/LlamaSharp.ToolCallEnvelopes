namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class ManagedFailureDetailTests
{
    private const string ExceptionMessage = "detail\nwith\tcontrol-and-long-suffix";
    private const string SanitizedPreview = "detail\\nwith\\tcontro";

    [TestCase("inference", null, ToolRunFailureCode.InferenceFailed)]
    [TestCase("dispatcher", null, ToolRunFailureCode.ToolExecutionFailed)]
    [TestCase("observer", typeof(ToolRunEvent.AttemptStarted), ToolRunFailureCode.ObserverFailed)]
    public async Task EveryHostCallbackFailure_PreservesTypeAndBoundedSanitizedDetail(
        string boundary,
        Type? eventType,
        ToolRunFailureCode code)
    {
        var plan = TestCatalog.Plan(
            limits: ToolEnvelopeLimits.Constrained with { MaxDiagnosticPreviewCharacters = 20 });
        var probe = Throwing(
            boundary, new TestAdapterException(ExceptionMessage), eventType, plan);

        var failure = (await probe.FailAsync(code)).Failure;

        failure.Exception.Should().BeOfType<TestAdapterException>()
            .Which.Message.Should().Be(ExceptionMessage);
        failure.Message.Should().Contain($"TestAdapterException: {SanitizedPreview}")
            .And.NotContain("control-and-long-suffix")
            .And.NotContain("\n")
            .And.NotContain("\t");
    }

    // The second argument is the event the observer throws at: one inside the stream, one outside.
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

        var failure = (await Throwing(boundary, thrown, eventType).FailAsync(code)).Failure;

        failure.Exception.Should().BeSameAs(thrown);
        failure.Message.Should().Contain(nameof(UnreadableException))
            .And.Contain(nameof(InvalidOperationException));
    }

    // A run in which the callback at the boundary throws; the observer does so at eventType.
    private static ManagedRunProbe Throwing(
        string boundary,
        Exception thrown,
        Type? eventType,
        ToolEnvelopePlan? plan = null)
    {
        var executor = boundary == "inference"
            ? new QueueExecutor((_, _) => throw thrown)
            : new QueueExecutor(boundary == "dispatcher"
                ? TestCatalog.WeatherRequest()
                : """{"text":"done"}""");
        return new(executor)
        {
            Plan = plan ?? TestCatalog.Plan(),
            Dispatch = (_, _) =>
                boundary == "dispatcher" ? throw thrown : ValueTask.FromResult("{}"),
            Options = new()
            {
                InitialChoice = boundary == "dispatcher" ? ToolChoice.Required : ToolChoice.Auto,
                MaxAttemptsPerTurn = 1,
                Observer = (update, _) => update.GetType() == eventType
                    ? throw thrown
                    : ValueTask.CompletedTask,
            },
        };
    }

    private sealed class UnreadableException : Exception
    {
        public override string Message => throw new InvalidOperationException("unreadable");
    }
}
