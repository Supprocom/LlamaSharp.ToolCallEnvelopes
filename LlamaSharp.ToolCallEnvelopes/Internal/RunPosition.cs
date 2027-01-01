namespace LlamaSharp.ToolCallEnvelopes.Internal;

internal readonly record struct RunPosition(int TurnIndex, int AttemptIndex)
{
    public override string ToString() => $"model turn {TurnIndex}, attempt {AttemptIndex}";
}
