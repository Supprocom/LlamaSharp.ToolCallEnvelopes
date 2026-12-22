using System.Text;

namespace LlamaSharp.ToolCallEnvelopes;

/// <summary>
/// Checks a string against a pattern, as the grammar written for that pattern
/// would. The same parser builds both, so no pattern has a grammar and no
/// check. A .NET expression cannot do this: without backtracking it refuses
/// repetition counts that the grammar takes.
/// </summary>
internal abstract class LlamaSharpPatternMatcher
{
    public bool IsMatch(string text)
    {
        // By code point, as the grammar counts.
        var runes = new List<int>(text.Length);
        foreach (var rune in text.EnumerateRunes())
            runes.Add(rune.Value);

        return Step(runes, [0]).Contains(runes.Count);
    }

    // The places in the text where a match can end, when it starts at any of
    // the given places. No place is listed twice.
    protected abstract List<int> Step(List<int> text, List<int> from);

    public sealed class Character(Func<int, bool> accepts) : LlamaSharpPatternMatcher
    {
        protected override List<int> Step(List<int> text, List<int> from)
        {
            var to = new List<int>(from.Count);
            foreach (var at in from)
            {
                if (at < text.Count && accepts(text[at]))
                    to.Add(at + 1);
            }

            return to;
        }
    }

    public sealed class Sequence(LlamaSharpPatternMatcher[] parts) : LlamaSharpPatternMatcher
    {
        protected override List<int> Step(List<int> text, List<int> from)
        {
            foreach (var part in parts)
            {
                if (from.Count == 0)
                    break;
                from = part.Step(text, from);
            }

            return from;
        }
    }

    public sealed class Choice(LlamaSharpPatternMatcher[] branches) : LlamaSharpPatternMatcher
    {
        protected override List<int> Step(List<int> text, List<int> from)
        {
            var to = new HashSet<int>();
            foreach (var branch in branches)
                to.UnionWith(branch.Step(text, from));
            return [.. to];
        }
    }

    public sealed class Repeat(LlamaSharpPatternMatcher part, int minimum, int? maximum)
        : LlamaSharpPatternMatcher
    {
        protected override List<int> Step(List<int> text, List<int> from)
        {
            var rounds = 0;
            var fresh = from;
            var growing = false;
            while (!growing && rounds < minimum && from.Count > 0)
            {
                var next = part.Step(text, from);
                rounds++;
                // Once a round loses no place, later ones lose none either,
                // and only the new places need another round.
                growing = next.Count >= from.Count && new HashSet<int>(next).IsSupersetOf(from);
                fresh = growing ? next.Except(from).ToList() : next;
                from = next;
            }

            var reached = new HashSet<int>(from);
            for (; fresh.Count > 0 && (maximum is null || rounds < maximum); rounds++)
                fresh = part.Step(text, fresh).Where(reached.Add).ToList();
            return [.. reached];
        }
    }
}
