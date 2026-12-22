using System.Runtime.CompilerServices;

namespace LlamaSharp.ToolCallEnvelopes.Internal;

// Recursion over a schema continues on a fresh thread-pool stack when this one runs low, as
// .NET's Regex engine does, so that nesting depth neither crashes the process nor is refused.
internal static class StackGuard
{
    internal static bool HasRoom => RuntimeHelpers.TryEnsureSufficientExecutionStack();

    internal static void RunOnFreshStack(Action call) =>
        RunOnFreshStack(() =>
        {
            call();
            return true;
        });

    internal static T RunOnFreshStack<T>(Func<T> call)
    {
        var task = Task.Run(call);
        // Waiting on the handle, unlike Task.Wait, can never run the task on this stack.
        ((IAsyncResult)task).AsyncWaitHandle.WaitOne();
        return task.GetAwaiter().GetResult();
    }
}
