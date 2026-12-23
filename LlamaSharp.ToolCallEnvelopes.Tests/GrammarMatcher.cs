using System.Globalization;
using System.Text;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

// Reads the grammar language as far as the library writes it: literals, character classes, rule
// names, groups, "?" and alternatives. A class takes one code point, as in llama.cpp.
internal static class GrammarMatcher
{
    internal static bool Matches(string grammar, string rule, string text)
    {
        var rules = grammar.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split(" ::= ", 2))
            .ToDictionary(parts => parts[0], parts => parts[1], StringComparer.Ordinal);
        var known = new Dictionary<(string Rule, int Start), HashSet<int>>();

        return Rule(rule, 0).Contains(text.Length);

        HashSet<int> Rule(string name, int start)
        {
            if (!known.TryGetValue((name, start), out var ends))
            {
                var at = 0;
                ends = Alternatives(rules[name], ref at, [start]);
                known.Add((name, start), ends);
            }

            return ends;
        }

        HashSet<int> Alternatives(string body, ref int at, HashSet<int> starts)
        {
            var ends = Sequence(body, ref at, starts);
            while (at < body.Length && body[at] == '|')
            {
                at++;
                ends.UnionWith(Sequence(body, ref at, starts));
            }

            return ends;
        }

        HashSet<int> Sequence(string body, ref int at, HashSet<int> starts)
        {
            var ends = new HashSet<int>(starts);
            while (true)
            {
                while (at < body.Length && body[at] == ' ')
                    at++;
                if (at >= body.Length || body[at] is '|' or ')')
                    return ends;

                var before = ends;
                ends = Item(body, ref at, before);
                if (at < body.Length && body[at] == '?')
                {
                    at++;
                    ends.UnionWith(before);
                }
            }
        }

        HashSet<int> Item(string body, ref int at, HashSet<int> starts)
        {
            if (body[at] == '(')
            {
                at++;
                var ends = Alternatives(body, ref at, starts);
                at++;
                return ends;
            }

            if (body[at] == '"')
            {
                var literal = new StringBuilder();
                for (at++; body[at] != '"'; at++)
                    literal.Append(body[at] == '\\' ? body[++at] : body[at]);
                at++;
                var value = literal.ToString();
                return starts
                    .Where(start => start + value.Length <= text.Length
                                    && string.CompareOrdinal(text, start, value, 0, value.Length) == 0)
                    .Select(start => start + value.Length)
                    .ToHashSet();
            }

            if (body[at] == '[')
                return Class(body, ref at, starts);

            var from = at;
            while (at < body.Length && (char.IsAsciiLetterOrDigit(body[at]) || body[at] == '-'))
                at++;
            var name = body[from..at];
            return starts.SelectMany(start => Rule(name, start)).ToHashSet();
        }

        HashSet<int> Class(string body, ref int at, HashSet<int> starts)
        {
            at++;
            var negated = body[at] == '^';
            if (negated)
                at++;
            var ranges = new List<(int Lowest, int Highest)>();
            while (body[at] != ']')
            {
                var lowest = Character(body, ref at);
                var highest = lowest;
                if (body[at] == '-' && body[at + 1] != ']')
                {
                    at++;
                    highest = Character(body, ref at);
                }

                ranges.Add((lowest, highest));
            }

            at++;
            var ends = new HashSet<int>();
            foreach (var start in starts.Where(start => start < text.Length))
            {
                var rune = Rune.GetRuneAt(text, start);
                if (ranges.Any(range => rune.Value >= range.Lowest && rune.Value <= range.Highest)
                    != negated)
                {
                    ends.Add(start + rune.Utf16SequenceLength);
                }
            }

            return ends;
        }

        // One character of a class: as it is, or escaped.
        static int Character(string body, ref int at)
        {
            if (body[at] != '\\')
                return body[at++];

            var escaped = body[at + 1];
            at += 2;
            if (escaped == 't')
                return '\t';
            if (escaped != 'x')
                return escaped;

            at += 2;
            return int.Parse(
                body.AsSpan(at - 2, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        }
    }
}
