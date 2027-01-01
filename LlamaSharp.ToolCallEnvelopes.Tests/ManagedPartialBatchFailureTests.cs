namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class ManagedPartialBatchFailureTests
{
    [Test]
    public async Task FailureAtEveryBatchPosition_PreservesOnlyCommittedResults(
        [Values] DispatchFailure failure,
        [Values(0, 1, 2)] int failingIndex)
    {
        var probe = new ManagedRunProbe(new QueueExecutor(ThreeCallRequest()))
        {
            Plan = TestCatalog.Plan(
                maxCalls: 3,
                limits: ToolEnvelopeLimits.Constrained with { MaxToolResultCharacters = 8 }),
            Dispatch = (call, _) =>
            {
                if (call.Index != failingIndex)
                    return ValueTask.FromResult($"ok-{call.Index}");

                return failure switch
                {
                    DispatchFailure.Throws => throw new TestAdapterException("dispatch"),
                    DispatchFailure.Null => ValueTask.FromResult<string>(null!),
                    DispatchFailure.TooLarge => ValueTask.FromResult("123456789"),
                    _ => throw new ArgumentOutOfRangeException(nameof(failure)),
                };
            },
            Options = new() { InitialChoice = ToolChoice.Required, MaxModelTurns = 1 },
        };

        var failed = await probe.FailAsync(failure switch
        {
            DispatchFailure.Throws => ToolRunFailureCode.ToolExecutionFailed,
            DispatchFailure.Null => ToolRunFailureCode.ToolResultWasNull,
            DispatchFailure.TooLarge => ToolRunFailureCode.ToolResultTooLarge,
            _ => throw new ArgumentOutOfRangeException(nameof(failure)),
        });

        probe.Dispatched.Select(call => call.Index)
            .Should().Equal(Enumerable.Range(0, failingIndex + 1));
        failed.Executions.Select(execution => execution.Call.Index)
            .Should().Equal(Enumerable.Range(0, failingIndex));

        failed.Conversation.Should().HaveCount(2 + failingIndex);
        failed.Conversation[0].Role.Should().Be(ToolMessageRole.User);
        failed.Conversation[1].Role.Should().Be(ToolMessageRole.Assistant);
        failed.Conversation[1].Calls.Select(call => call.Index).Should().Equal(0, 1, 2);
        failed.Conversation.Skip(2).Select(message => message.AnsweredCall!.Index)
            .Should().Equal(Enumerable.Range(0, failingIndex));
    }

    private static string ThreeCallRequest() =>
        """
        {"tool_calls":[
          {"name":"get_weather","arguments":{"city":"Zagreb","unit":"celsius"}},
          {"name":"get_weather","arguments":{"city":"Split","unit":"celsius"}},
          {"name":"get_weather","arguments":{"city":"Rijeka","unit":"celsius"}}
        ]}
        """;

    public enum DispatchFailure
    {
        Throws,
        Null,
        TooLarge,
    }
}
