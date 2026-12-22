using System.Text;

namespace LlamaSharp.ToolCallEnvelopes;

/// <summary>
/// Checks a string against a pattern, as the grammar written for that pattern
/// would. The same parser builds both, so no pattern has a grammar and no
/// check. A .NET expression cannot do this: without backtracking it refuses
/// repetition counts that the grammar takes.
/// </summary>
/// <remarks>
/// The text is read once, one character at a time, keeping every distinct way
/// of going on. Nothing is read twice and nothing here recurses, so neither a
/// long reply nor a deeply nested pattern can hold up or end the process.
/// </remarks>
internal abstract class LlamaSharpPatternMatcher
{
    // A pattern can be written so that the ways of going on multiply with
    // the text. Such a check is given up, and the call refused, rather than
    // going on without end: a fixed number of steps, and more for each
    // character. llama.cpp loads no pattern with as many optional copies as
    // its repetition threshold, so about that many ways can be open at one
    // character of a pattern that it does load.
    private const long StepsForAnyText = 4_000_000;
    private const long StepsPerCharacter = LlamaSharpRegexToGrammar.LlamaRepetitionThreshold;

    // Below this the ways that have ended are not worth clearing out.
    private const int RestsKeptAnyway = 10_000;

    private LlamaSharpPatternMatcher(bool canBeEmpty) => CanBeEmpty = canBeEmpty;

    private bool CanBeEmpty { get; }

    public bool IsMatch(string text, CancellationToken cancellationToken = default)
    {
        var search = new Search(StepsForAnyText + StepsPerCharacter * text.Length);
        var ways = new List<Rest?> { search.Before(this, null) };
        var waiting = new List<Rest>();

        // By code point, as the grammar counts.
        foreach (var rune in text.EnumerateRunes())
        {
            cancellationToken.ThrowIfCancellationRequested();
            search.Expand(ways, waiting);
            ways.Clear();
            foreach (var rest in waiting)
            {
                if (((Character)rest.Part).Accepts(rune.Value))
                    ways.Add(rest.Then);
            }

            if (ways.Count == 0 || search.GivenUp)
                return false;

            waiting.Clear();
            search.Forget(ways);
        }

        return search.Expand(ways, waiting) && !search.GivenUp;
    }

    // What is left to match: a part, then whatever comes after it. Null is the
    // end of the pattern. Minimum and maximum are what is left of a repetition.
    private sealed record Rest(
        LlamaSharpPatternMatcher Part, int Minimum, int? Maximum, Rest? Then);

    private sealed class Search(long allowed)
    {
        // One object for each distinct rest, so that equal ways are one way.
        private readonly Dictionary<(LlamaSharpPatternMatcher, int, int?, Rest?), Rest> _made =
            new(new ByReference());
        private readonly HashSet<Rest> _seen = new(ReferenceEqualityComparer.Instance);
        private readonly Stack<Rest?> _open = new();
        private long _steps;

        private int _left;

        public bool GivenUp => _steps > allowed;

        // Every rest ever made is held so that equal ways stay one. Those
        // that no way leads to any more are dropped once they are the most.
        public void Forget(List<Rest?> ways)
        {
            if (_made.Count <= Math.Max(RestsKeptAnyway, 2L * _left))
                return;

            var reachable = new HashSet<Rest>(ReferenceEqualityComparer.Instance);
            foreach (var way in ways)
            {
                for (var rest = way; rest is not null && reachable.Add(rest); rest = rest.Then)
                {
                }
            }

            _made.Clear();
            _seen.Clear();
            foreach (var rest in reachable)
                _made.Add((rest.Part, rest.Minimum, rest.Maximum, rest.Then), rest);
            _left = reachable.Count;
        }

        public Rest Make(LlamaSharpPatternMatcher part, int minimum, int? maximum, Rest? then)
        {
            var key = (part, minimum, maximum, then);
            if (!_made.TryGetValue(key, out var rest))
                _made.Add(key, rest = new Rest(part, minimum, maximum, then));
            return rest;
        }

        public Rest Before(LlamaSharpPatternMatcher part, Rest? then)
        {
            if (part is not Repeat repeat)
                return Make(part, 0, 0, then);

            // Rounds that can be empty need not be made at all.
            var minimum = repeat.Part.CanBeEmpty ? 0 : repeat.Minimum;
            return Make(part, minimum, repeat.Maximum, then);
        }

        // Follows every way up to the next character it needs. Returns whether
        // one of them is at the end of the pattern.
        public bool Expand(List<Rest?> ways, List<Rest> waiting)
        {
            var atEnd = false;
            waiting.Clear();
            _seen.Clear();
            foreach (var way in ways)
                _open.Push(way);

            while (_open.TryPop(out var rest))
            {
                if (rest is null)
                {
                    atEnd = true;
                    continue;
                }

                if (++_steps > allowed)
                {
                    _open.Clear();
                    break;
                }

                if (!_seen.Add(rest))
                    continue;

                switch (rest.Part)
                {
                    case Character:
                        waiting.Add(rest);
                        break;
                    case Sequence sequence:
                        var next = rest.Then;
                        for (var i = sequence.Parts.Length - 1; i >= 0; i--)
                            next = Before(sequence.Parts[i], next);
                        _open.Push(next);
                        break;
                    case Choice choice:
                        foreach (var branch in choice.Branches)
                            _open.Push(Before(branch, rest.Then));
                        break;
                    case Repeat repeat:
                        if (rest.Minimum == 0)
                            _open.Push(rest.Then);
                        if (rest.Maximum != 0)
                        {
                            var again = Make(
                                repeat,
                                Math.Max(rest.Minimum - 1, 0),
                                rest.Maximum - 1,
                                rest.Then);
                            _open.Push(Before(repeat.Part, again));
                        }

                        break;
                }
            }

            return atEnd;
        }

        private sealed class ByReference : IEqualityComparer<(LlamaSharpPatternMatcher, int, int?, Rest?)>
        {
            public bool Equals(
                (LlamaSharpPatternMatcher, int, int?, Rest?) x,
                (LlamaSharpPatternMatcher, int, int?, Rest?) y) =>
                ReferenceEquals(x.Item1, y.Item1) && x.Item2 == y.Item2 && x.Item3 == y.Item3
                && ReferenceEquals(x.Item4, y.Item4);

            public int GetHashCode((LlamaSharpPatternMatcher, int, int?, Rest?) value) =>
                HashCode.Combine(
                    System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(value.Item1),
                    value.Item2,
                    value.Item3,
                    System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(value.Item4));
        }
    }

    public sealed class Character(Func<int, bool> accepts) : LlamaSharpPatternMatcher(false)
    {
        public Func<int, bool> Accepts { get; } = accepts;
    }

    public sealed class Sequence(LlamaSharpPatternMatcher[] parts)
        : LlamaSharpPatternMatcher(Array.TrueForAll(parts, part => part.CanBeEmpty))
    {
        public LlamaSharpPatternMatcher[] Parts { get; } = parts;
    }

    public sealed class Choice(LlamaSharpPatternMatcher[] branches)
        : LlamaSharpPatternMatcher(Array.Exists(branches, branch => branch.CanBeEmpty))
    {
        public LlamaSharpPatternMatcher[] Branches { get; } = branches;
    }

    public sealed class Repeat(LlamaSharpPatternMatcher part, int minimum, int? maximum)
        : LlamaSharpPatternMatcher(minimum == 0 || part.CanBeEmpty)
    {
        public LlamaSharpPatternMatcher Part { get; } = part;
        public int Minimum { get; } = minimum;
        public int? Maximum { get; } = maximum;
    }
}
