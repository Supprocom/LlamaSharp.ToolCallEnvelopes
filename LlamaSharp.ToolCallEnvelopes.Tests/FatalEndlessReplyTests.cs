using System.Runtime.CompilerServices;
using FluentAssertions;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

/// <summary>
/// A reply of spaces with no end in sight. Run it on its own: without a limit
/// the runner reads all of it. The sizes are 1,200,000 characters in pieces of
/// 10,000, so that it also ends where there is no limit.
/// </summary>
[TestFixture]
public sealed class FatalEndlessReplyTests
{
    private const int Pieces = 120;
    private const int PieceLength = 10_000;

    [Test]
    public async Task ReplyWithoutAnEnd_IsStopped()
    {
        var executor = new SpacesExecutor();

        var result = await LlamaSharpToolCallRunner.TryRunAsync(
            executor,
            [],
            [],
            (_, _) => Task.FromResult("unused"));

        result.Error!.Code.Should().Be("OutputTooLarge");
        executor.Sent.Should().BeLessThan(Pieces);
        executor.Cancelled.Should().BeTrue();
    }

    private sealed class SpacesExecutor : ILlamaSharpToolExecutor
    {
        private CancellationToken _token;

        public int Sent { get; private set; }
        public bool Cancelled => _token.IsCancellationRequested;

        public async IAsyncEnumerable<string> InferAsync(
            ToolPromptHistory prompt,
            string grammar,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            _token = cancellationToken;
            var piece = new string(' ', PieceLength);
            await Task.Yield();
            while (Sent < Pieces)
            {
                Sent++;
                yield return piece;
            }
        }
    }
}
