using System.Collections.ObjectModel;
using System.Diagnostics;

namespace LlamaSharp.ToolCallEnvelopes.Internal;

internal sealed class ManagedToolRun
{
    private readonly ILlamaSharpToolExecutor _executor;
    private readonly ToolEnvelopePlan _plan;
    private readonly string _systemPrompt;
    private readonly ToolEnvelopeTurn _firstTurn;
    private readonly ToolDispatcher _dispatch;
    private readonly ToolRunOptions _options;
    private readonly CancellationToken _cancellationToken;
    private readonly List<ToolMessage> _history;
    private readonly List<ToolExecution> _executions = [];
    private readonly Stopwatch _clock = new();
    private ToolChoice _choice;
    private RunPosition _lastPosition;

    internal ManagedToolRun(
        ILlamaSharpToolExecutor executor,
        ToolEnvelopePlan plan,
        string systemPrompt,
        IEnumerable<ToolMessage> history,
        ToolEnvelopeTurn firstTurn,
        ToolDispatcher dispatch,
        ToolRunOptions options,
        CancellationToken cancellationToken)
    {
        _executor = executor;
        _plan = plan;
        _systemPrompt = systemPrompt;
        _history = history.ToList();
        _firstTurn = firstTurn;
        _dispatch = dispatch;
        _options = options;
        _cancellationToken = cancellationToken;
        _choice = options.InitialChoice;
    }

    internal async Task<ToolRunResult> RunAsync()
    {
        _cancellationToken.ThrowIfCancellationRequested();
        _clock.Start();
        var lastPosition = default(RunPosition);

        try
        {
            for (var turnIndex = 0; turnIndex < _options.MaxModelTurns; turnIndex++)
            {
                var turn = turnIndex == 0
                    ? _firstTurn
                    : _plan.CreateTurn(_systemPrompt, _history, _choice);
                var accepted = await GenerateValidOutcomeAsync(turnIndex, turn)
                    .ConfigureAwait(false);
                lastPosition = accepted.Position;

                if (accepted.Outcome is ToolEnvelopeOutcome.Final final)
                {
                    AppendFinalMessage(final);
                    return Complete(final);
                }

                var request = (ToolEnvelopeOutcome.ToolRequest)accepted.Outcome;
                await DispatchAsync(request, accepted.Position).ConfigureAwait(false);
                _choice = _options.FollowUpChoice;
            }

            return Fail(
                ToolRunFailureCode.ModelTurnLimitReached,
                ToolRunFailureMessages.ModelTurnLimit(_options.MaxModelTurns, lastPosition),
                lastPosition).Result;
        }
        catch (RunStopped stopped)
        {
            return stopped.Result;
        }
    }

    private async Task<TurnResult> GenerateValidOutcomeAsync(
        int turnIndex,
        ToolEnvelopeTurn turn)
    {
        for (var attemptIndex = 0; ; attemptIndex++)
        {
            var position = new RunPosition(turnIndex, attemptIndex);
            var attempt = await InferAttemptAsync(turn, position).ConfigureAwait(false);
            if (attempt is AttemptResult.Accepted accepted)
            {
                await ObserveAsync(new ToolRunEvent.AttemptAccepted(
                    position,
                    accepted.Outcome)).ConfigureAwait(false);
                return new TurnResult(accepted.Outcome, position);
            }

            var rejected = (AttemptResult.Rejected)attempt;
            await ObserveAsync(new ToolRunEvent.AttemptRejected(
                position,
                rejected.Error)).ConfigureAwait(false);
            if (attemptIndex + 1 >= _options.MaxAttemptsPerTurn)
            {
                throw Fail(
                    ToolRunFailureCode.InvalidModelOutput,
                    ToolRunFailureMessages.InvalidModelOutput(
                        position,
                        _options.MaxAttemptsPerTurn,
                        rejected.Error),
                    position,
                    envelopeError: rejected.Error);
            }

            turn = _plan.CreateRepairTurn(
                _systemPrompt,
                _history,
                _choice,
                rejected.Error,
                rejected.Output);
        }
    }

    private async Task<AttemptResult> InferAttemptAsync(
        ToolEnvelopeTurn turn,
        RunPosition position)
    {
        await ObserveAsync(new ToolRunEvent.AttemptStarted(position, turn.Choice))
            .ConfigureAwait(false);

        var reader = turn.CreateStreamReader();
        using var inferenceCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            _cancellationToken);
        IAsyncEnumerator<string>? enumerator = null;
        Exception? readingException = null;
        Exception? closingException = null;
        RunStopped? stopped = null;
        ToolEnvelopeError? earlyError = null;

        try
        {
            var stream = _executor.InferAsync(turn, inferenceCancellation.Token)
                ?? throw new InvalidOperationException(
                    "ILlamaSharpToolExecutor.InferAsync returned null. Return an IAsyncEnumerable "
                    + "that yields only newly generated response fragments, even when it yields no "
                    + "fragments.");
            enumerator = stream.GetAsyncEnumerator(inferenceCancellation.Token)
                ?? throw new InvalidOperationException(
                    "ILlamaSharpToolExecutor.InferAsync returned a stream whose "
                    + "GetAsyncEnumerator method returned null. Return a real async enumerator "
                    + "that yields only newly generated non-null response fragments, or repair "
                    + "the model adapter before retrying this turn.");

            while (await enumerator.MoveNextAsync().ConfigureAwait(false))
            {
                if (enumerator.Current is null)
                {
                    throw new InvalidOperationException(
                        "ILlamaSharpToolExecutor.InferAsync yielded a null fragment. Yield non-null "
                        + "newly generated text fragments; use an empty fragment only when necessary.");
                }

                try
                {
                    foreach (var update in reader.Feed(enumerator.Current))
                        await ObserveAsync(MapUpdate(update, position)).ConfigureAwait(false);
                }
                catch (ToolEnvelopeException exception)
                {
                    earlyError = exception.Error;
                }
                catch (RunStopped stop)
                {
                    stopped = stop;
                }

                if (earlyError is not null || stopped is not null)
                {
                    await inferenceCancellation.CancelAsync().ConfigureAwait(false);
                    break;
                }
            }
        }
        catch (Exception exception)
        {
            readingException = exception;
        }

        if (enumerator is not null)
        {
            try
            {
                await enumerator.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                closingException = exception;
            }
        }

        // A cancellation says nothing by itself: what it holds, or else what closing the stream
        // threw, is the cause.
        var thrownWhileReading = readingException is OperationCanceledException cancellation
            ? cancellation.InnerException
            : readingException;
        ThrowIfCancelled(thrownWhileReading ?? closingException);

        // An early error or a failed observer means we cancelled the inference ourselves, so a
        // stream that ends its closing with a cancellation is only answering that.
        var weCancelled = earlyError is not null || stopped is not null;
        if (weCancelled && closingException is OperationCanceledException)
            closingException = null;

        if (stopped is not null)
            throw AddStopFailures(stopped, position, readingException, closingException);

        var inferenceException = readingException ?? closingException;
        if (inferenceException is not null)
        {
            var message = ToolRunFailureMessages.Inference(
                position,
                inferenceException,
                ExceptionDetail(inferenceException));
            if (readingException is not null && closingException is not null)
            {
                message += ToolRunFailureMessages.ClosingAlsoFailed(
                    closingException,
                    ExceptionDetail(closingException));
            }

            throw Fail(
                ToolRunFailureCode.InferenceFailed,
                message,
                position,
                exception: inferenceException);
        }
        if (earlyError is not null)
            return new AttemptResult.Rejected(earlyError, reader.RawOutput);

        return reader.TryComplete(out var outcome, out var error)
            ? new AttemptResult.Accepted(outcome)
            : new AttemptResult.Rejected(error, reader.RawOutput);
    }

    // After a failed observer, what is thrown while reading comes from cancelling the inference.
    private RunStopped AddStopFailures(
        RunStopped stopped,
        RunPosition position,
        Exception? cancellingException,
        Exception? closingException)
    {
        if (cancellingException is null && closingException is null)
            return stopped;

        var failure = stopped.Result.Failure;
        var message = failure.Message;
        if (cancellingException is not null)
        {
            message += ToolRunFailureMessages.CancellingAlsoFailed(
                cancellingException,
                ExceptionDetail(cancellingException));
        }

        if (closingException is not null)
        {
            message += ToolRunFailureMessages.ClosingAlsoFailed(
                closingException,
                ExceptionDetail(closingException));
        }

        return Fail(
            ToolRunFailureCode.ObserverFailed,
            message,
            position,
            exception: failure.Exception);
    }

    private async Task DispatchAsync(
        ToolEnvelopeOutcome.ToolRequest request,
        RunPosition position)
    {
        _history.Add(ToolMessage.AssistantCalls(request.Calls));

        foreach (var call in request.Calls)
        {
            await ObserveAsync(new ToolRunEvent.ToolDispatchStarted(position, call))
                .ConfigureAwait(false);

            string? result;
            try
            {
                result = await _dispatch(call, _cancellationToken).ConfigureAwait(false);
                _cancellationToken.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException) when (_cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                ThrowIfCancelled(exception);
                throw Fail(
                    ToolRunFailureCode.ToolExecutionFailed,
                    ToolRunFailureMessages.ToolExecution(
                        position,
                        call,
                        exception,
                        ExceptionDetail(exception)),
                    position,
                    exception: exception);
            }

            if (result is null)
            {
                throw Fail(
                    ToolRunFailureCode.ToolResultWasNull,
                    ToolRunFailureMessages.NullToolResult(position, call),
                    position);
            }

            var resultLimit = _plan.Options.Limits.MaxToolResultCharacters;
            if (result.Length > resultLimit)
            {
                throw Fail(
                    ToolRunFailureCode.ToolResultTooLarge,
                    ToolRunFailureMessages.ToolResultTooLarge(
                        position,
                        call,
                        result.Length,
                        resultLimit),
                    position);
            }

            var execution = new ToolExecution(position.TurnIndex, call, result);
            _executions.Add(execution);
            _history.Add(ToolMessage.ToolResult(call, result));

            await ObserveAsync(new ToolRunEvent.ToolDispatchCompleted(
                position,
                execution)).ConfigureAwait(false);
        }
    }

    private async ValueTask ObserveAsync(ToolRunEvent update)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        if (_options.Observer is null)
            return;

        try
        {
            await _options.Observer(update, _cancellationToken).ConfigureAwait(false);
            _cancellationToken.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (_cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            ThrowIfCancelled(exception);
            var position = new RunPosition(update.TurnIndex, update.AttemptIndex);
            throw Fail(
                ToolRunFailureCode.ObserverFailed,
                ToolRunFailureMessages.Observer(
                    position,
                    update,
                    exception,
                    ExceptionDetail(exception)),
                position,
                exception: exception);
        }
    }

    // Cancelled by the caller: that is the answer, with what a callback threw instead kept inside.
    private void ThrowIfCancelled(Exception? cause)
    {
        if (!_cancellationToken.IsCancellationRequested)
            return;
        if (cause is null or OperationCanceledException)
            _cancellationToken.ThrowIfCancellationRequested();

        throw new OperationCanceledException(
            "The run was cancelled, and what it had called then threw the inner exception.",
            cause,
            _cancellationToken);
    }

    private ToolRunResult.Completed Complete(ToolEnvelopeOutcome.Final outcome)
    {
        _clock.Stop();
        return new ToolRunResult.Completed(
            outcome,
            Snapshot(_executions),
            Snapshot(_history),
            _clock.Elapsed);
    }

    private void AppendFinalMessage(ToolEnvelopeOutcome.Final outcome)
    {
        switch (outcome)
        {
            case ToolEnvelopeOutcome.AssistantMessage message:
                _history.Add(ToolMessage.Assistant(message.Text));
                break;
            case ToolEnvelopeOutcome.Refusal refusal:
                _history.Add(ToolMessage.AssistantRefusal(refusal.Reason));
                break;
            default:
                throw new InvalidOperationException(
                    $"The parser returned unsupported final outcome type "
                    + $"'{outcome.GetType().FullName}'. This indicates a package defect because "
                    + "every final outcome must have an explicit conversation representation.");
        }
    }

    // Builds the failed result; whoever stops the run throws it.
    private RunStopped Fail(
        ToolRunFailureCode code,
        string message,
        RunPosition position,
        ToolEnvelopeError? envelopeError = null,
        Exception? exception = null)
    {
        _clock.Stop();
        var failure = new ToolRunFailure(
            code,
            message,
            position,
            envelopeError,
            exception);
        return new RunStopped(new ToolRunResult.Failed(
            failure,
            Snapshot(_executions),
            Snapshot(_history),
            _clock.Elapsed));
    }

    private static ToolRunEvent MapUpdate(
        ToolEnvelopeStreamUpdate update,
        RunPosition position) => update switch
        {
            ToolEnvelopeStreamUpdate.AssistantTextDelta text =>
                new ToolRunEvent.AssistantTextDelta(
                    position,
                    text.Text),
            ToolEnvelopeStreamUpdate.RefusalDelta refusal =>
                new ToolRunEvent.RefusalDelta(
                    position,
                    refusal.Text),
            ToolEnvelopeStreamUpdate.ToolArgumentsDelta arguments =>
                new ToolRunEvent.ToolArgumentsDelta(
                    position,
                    arguments.CallIndex,
                    arguments.Json),
            _ => throw new InvalidOperationException(
                $"The stream reader returned unsupported update type '{update.GetType().FullName}'. "
                + "This indicates a package defect because every public stream update must have a "
                + "managed-run event mapping."),
        };

    private static ReadOnlyCollection<T> Snapshot<T>(IEnumerable<T> values) =>
        Array.AsReadOnly(values.ToArray());

    private string ExceptionDetail(Exception exception)
    {
        string message;
        try
        {
            message = exception.Message;
        }
        // UGG override: UGG3106
        // Why: the returned text names both exception types, which is all that is known when the message can't be read.
        catch (Exception unreadable)
        {
            message = $"{exception.GetType().Name} has no readable message: "
                      + $"reading it threw {unreadable.GetType().Name}.";
        }

        return _plan.CreateDiagnosticPreview(
            string.IsNullOrWhiteSpace(message) ? "The exception supplied no message." : message);
    }

    // Carries a failed result out of whichever step failed; RunAsync returns it.
    private sealed class RunStopped(ToolRunResult.Failed result) : Exception
    {
        internal ToolRunResult.Failed Result { get; } = result;
    }

    private abstract record AttemptResult
    {
        private AttemptResult()
        {
        }

        internal sealed record Accepted(ToolEnvelopeOutcome Outcome) : AttemptResult;
        internal sealed record Rejected(ToolEnvelopeError Error, string Output) : AttemptResult;
    }

    private sealed record TurnResult(ToolEnvelopeOutcome Outcome, RunPosition Position);
}
