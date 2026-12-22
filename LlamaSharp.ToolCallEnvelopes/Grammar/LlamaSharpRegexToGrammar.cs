using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;

namespace LlamaSharp.ToolCallEnvelopes;

/// <summary>
/// Converts a conservative subset of regular expressions into a GBNF
/// body that matches the same language when wrapped in JSON string
/// delimiters. Used by <see cref="LlamaSharpJsonSchemaConverter"/> to
/// honour the <c>pattern</c> keyword without pulling in a full regex
/// engine.
/// </summary>
/// <remarks>
/// <para>
/// Supported surface: literal ASCII characters, character classes
/// <c>[abc]</c> with optional <c>^</c> negation and single-char
/// ranges, the dot metachar (any valid unescaped JSON character),
/// quantifiers <c>? * + {n} {n,} {n,m}</c> with numeric bounds no greater
/// than 10,000, alternation with top-level
/// <c>|</c>, non-capturing groups <c>(?:…)</c> and simple capturing
/// groups <c>(…)</c>, and the anchors <c>^</c> and <c>$</c> which are
/// implicit anyway because the grammar matches the full string.
/// </para>
/// <para>
/// Anything else — backreferences, lookarounds, named groups, inline
/// flags, unicode properties, the <c>\d\w\s</c> shorthand classes and
/// their negations — returns <c>false</c> so the caller can fall back
/// to the generic string rule.
/// </para>
/// </remarks>
public static class LlamaSharpRegexToGrammar
{
    // What one schema conversion may write in repetitions, all added up.
    internal const int MaxQuantifierBound = 10_000;

    // llama.cpp's MAX_REPETITION_THRESHOLD. It refuses a grammar in which a
    // count, times the number of rules inside what is repeated, reaches this,
    // and LLamaSharp then ends the process.
    internal const int LlamaRepetitionThreshold = 2000;

    /// <summary>
    /// Attempts to convert <paramref name="pattern"/> to a GBNF body
    /// matching the same language surrounded by JSON string delimiters.
    /// </summary>
    /// <returns><c>true</c> on success; otherwise <c>false</c>.</returns>
    public static bool TryConvert(string pattern, out string grammarBody) =>
        TryConvert(pattern, out grammarBody, out _, out _, out _);

    // Also gives the upper bounds of the pattern's repetitions, added up,
    // what a call's argument is checked with, and whether llama.cpp can load
    // the body. The public method promises the body either way.
    internal static bool TryConvert(
        string pattern,
        out string grammarBody,
        out long repetitions,
        out LlamaSharpPatternMatcher? matcher,
        out bool loads)
    {
        loads = false;
        matcher = null;
        grammarBody = string.Empty;
        repetitions = 0;
        if (string.IsNullOrEmpty(pattern))
            return false;

        try
        {
            _ = new System.Text.RegularExpressions.Regex(
                pattern,
                System.Text.RegularExpressions.RegexOptions.CultureInvariant,
                TimeSpan.FromMilliseconds(100));
        }
        catch (ArgumentException)
        {
            return false;
        }

        // Strip anchors — the outer rule always matches the full string.
        var span = pattern;
        if (span.StartsWith('^')) span = span[1..];
        if (span.EndsWith('$')) span = span[..^1];

        try
        {
            var parser = new Parser(span);
            var body = parser.ParseAlternation(out var whole);
            if (!parser.AtEnd) return false;
            matcher = whole;
            grammarBody = "\"\\\"\" " + body + " \"\\\"\"";
            repetitions = parser.Repetitions;
            loads = parser.Loads;
            return true;
        }
        catch (ConversionFailed)
        {
            return false;
        }
    }

    private sealed class ConversionFailed : Exception { }

    private ref struct Parser
    {
        private readonly ReadOnlySpan<char> _src;
        private int _pos;

        public Parser(string src)
        {
            _src = src.AsSpan();
            _pos = 0;
            Repetitions = 0;
            _rules = 0;
            _writesNothing = false;
            Loads = true;
        }

        public bool AtEnd => _pos >= _src.Length;

        public long Repetitions { get; private set; }

        // False once something is read that llama.cpp refuses.
        public bool Loads { get; private set; }

        // The rules llama.cpp makes for what has been read so far: one for
        // each group, and one for each optional copy of a repetition.
        private long _rules;

        // Whether llama.cpp gets no element from the branch read last.
        private bool _writesNothing;

        private void CountRepetition(bool empty, long inside, int lower, int upper, bool open)
        {
            // Without an end, a group that writes nothing is left recursion to
            // llama.cpp, which it does not load either.
            if (open && empty)
                Loads = false;
            var copies = !open && upper > 0 ? upper : Math.Max(lower, 1);
            if (Math.Max(inside, 1) * copies >= LlamaRepetitionThreshold)
                Loads = false;
            _rules += open ? 1 : upper - lower;
        }

        public string ParseAlternation(out LlamaSharpPatternMatcher matcher)
        {
            var branches = new List<string> { ParseConcatenation(out var first) };
            var matchers = new List<LlamaSharpPatternMatcher> { first };
            while (!AtEnd && _src[_pos] == '|')
            {
                _pos++;
                branches.Add(ParseConcatenation(out var next));
                matchers.Add(next);
            }
            if (matchers.Count > 1)
            {
                _rules++;
                // The branches are read as a rule of their own.
                _writesNothing = false;
            }
            matcher = matchers.Count == 1 ? first : new LlamaSharpPatternMatcher.Choice([.. matchers]);
            return branches.Count == 1 ? branches[0] : "( " + string.Join(" | ", branches) + " )";
        }

        private string ParseConcatenation(out LlamaSharpPatternMatcher matcher)
        {
            var sb = new StringBuilder();
            var parts = new List<LlamaSharpPatternMatcher>();
            var writesNothing = true;
            while (!AtEnd)
            {
                var c = _src[_pos];
                if (c == '|' || c == ')') break;
                var before = _rules;
                var atom = ParseAtom(out var part);
                var empty = atom.StartsWith('(') && _writesNothing;
                var quantified = ParseQuantifier(atom, empty, _rules - before, ref part);
                // Only a part repeated no times adds no element.
                writesNothing &= quantified.EndsWith("{0}", StringComparison.Ordinal)
                    || quantified.EndsWith("{0,0}", StringComparison.Ordinal);
                parts.Add(part);
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(quantified);
            }
            _writesNothing = writesNothing;
            matcher = parts.Count == 1 ? parts[0] : new LlamaSharpPatternMatcher.Sequence([.. parts]);
            return sb.Length == 0 ? "\"\"" : sb.ToString();
        }

        private string ParseQuantifier(string atom, bool empty, long inside, ref LlamaSharpPatternMatcher matcher)
        {
            if (AtEnd) return atom;
            var c = _src[_pos];
            switch (c)
            {
                case '?': _pos++; CountRepetition(empty, inside, 0, 1, false); matcher = new LlamaSharpPatternMatcher.Repeat(matcher, 0, 1); return atom + "?";
                case '*': _pos++; CountRepetition(empty, inside, 0, 0, true); matcher = new LlamaSharpPatternMatcher.Repeat(matcher, 0, null); return atom + "*";
                case '+': _pos++; CountRepetition(empty, inside, 1, 1, true); matcher = new LlamaSharpPatternMatcher.Repeat(matcher, 1, null); return atom + "+";
                case '{':
                    _pos++;
                    var numsStart = _pos;
                    while (!AtEnd && _src[_pos] != '}') _pos++;
                    if (AtEnd) throw new ConversionFailed();
                    var written = _src.Slice(numsStart, _pos - numsStart);
                    if (!TryParseQuantifier(written, out var quantifier, out var lower, out var upper, out var open))
                        throw new ConversionFailed();
                    CountRepetition(empty, inside, lower, upper, open);
                    Repetitions += upper;
                    matcher = new LlamaSharpPatternMatcher.Repeat(matcher, lower, open ? null : upper);
                    _pos++; // consume '}'
                    return atom + quantifier;
                default:
                    return atom;
            }
        }

        private static LlamaSharpPatternMatcher One(char expected) =>
            new LlamaSharpPatternMatcher.Character(value => value == expected);

        // What no character of a JSON string can be without an escape.
        private static bool IsPlain(int value) => value >= 0x20 && value != '"' && value != '\\';

        private string ParseAtom(out LlamaSharpPatternMatcher matcher)
        {
            if (AtEnd) throw new ConversionFailed();
            var c = _src[_pos];
            switch (c)
            {
                case '(':
                    return ParseGroup(out matcher);
                case '[':
                    return ParseCharClass(out matcher);
                case '.':
                    _pos++;
                    matcher = new LlamaSharpPatternMatcher.Character(IsPlain);
                    return "[^\"\\\\\\x00-\\x1F]";
                case '\\':
                    return ParseEscape(out matcher);
                case '$' or '^':
                    // Mid-expression anchors — unsupported.
                    throw new ConversionFailed();
                default:
                    if (!IsSafeLiteral(c))
                        throw new ConversionFailed();
                    _pos++;
                    matcher = One(c);
                    return "\"" + EscapeLiteral(c) + "\"";
            }
        }

        private string ParseGroup(out LlamaSharpPatternMatcher matcher)
        {
            // Groups nest by recursion, and a stack overflow cannot be caught.
            if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
                throw new ConversionFailed();

            _pos++; // consume '('
            _rules++;
            // Allow (?: but reject any other (? form.
            if (!AtEnd && _src[_pos] == '?')
            {
                if (_pos + 1 >= _src.Length || _src[_pos + 1] != ':')
                    throw new ConversionFailed();
                _pos += 2;
            }
            var inner = ParseAlternation(out matcher);
            if (AtEnd || _src[_pos] != ')') throw new ConversionFailed();
            _pos++;
            return "( " + inner + " )";
        }

        private string ParseCharClass(out LlamaSharpPatternMatcher matcher)
        {
            _pos++; // consume '['
            var negated = !AtEnd && _src[_pos] == '^';
            if (negated) _pos++;

            var sb = new StringBuilder();
            sb.Append('[');
            if (negated) sb.Append('^');
            if (negated)
            {
                // A negated source class also excludes characters that cannot
                // appear unescaped inside the surrounding JSON string.
                sb.Append('"');
                sb.Append(@"\\");
                sb.Append(@"\x00-\x1F");
            }

            // The listed characters. A dash written bare can make a range; as
            // in .NET, an escaped one does not start a range.
            var items = new List<(char Value, bool Bare)>();

            while (!AtEnd && _src[_pos] != ']')
            {
                var c = _src[_pos];
                if (c == '\\')
                {
                    if (_pos + 1 >= _src.Length) throw new ConversionFailed();
                    var esc = _src[_pos + 1];
                    if (!IsSafeEscapeInClass(esc)) throw new ConversionFailed();
                    sb.Append('\\');
                    sb.Append(esc);
                    items.Add((esc, esc != '-'));
                    _pos += 2;
                    continue;
                }
                if (!IsSafeClassChar(c)) throw new ConversionFailed();
                sb.Append(c);
                items.Add((c, true));
                _pos++;
            }
            if (AtEnd) throw new ConversionFailed();
            _pos++; // consume ']'
            sb.Append(']');

            // A bare dash between two characters makes a range.
            var ranges = new List<(char Low, char High)>();
            for (var i = 0; i < items.Count; i++)
            {
                var startsRange = i + 2 < items.Count
                    && items[i + 1] == ('-', true)
                    && (items[i].Value != '-' || items[i].Bare);
                if (startsRange)
                {
                    ranges.Add((items[i].Value, items[i + 2].Value));
                    i += 2;
                }
                else
                {
                    ranges.Add((items[i].Value, items[i].Value));
                }
            }

            var listed = ranges.ToArray();
            matcher = new LlamaSharpPatternMatcher.Character(value =>
            {
                var found = false;
                foreach (var (low, high) in listed)
                    found |= value >= low && value <= high;
                return negated ? !found && IsPlain(value) : found;
            });
            return sb.ToString();
        }

        private static bool TryParseQuantifier(
            ReadOnlySpan<char> source,
            out string quantifier,
            out int lower,
            out int upper,
            out bool open)
        {
            quantifier = string.Empty;
            lower = 0;
            upper = 0;
            open = false;
            var comma = source.IndexOf(',');
            if (comma < 0)
            {
                if (!TryParseBound(source, out var exact))
                    return false;

                lower = exact;
                upper = exact;
                quantifier = $"{{{exact.ToString(CultureInfo.InvariantCulture)}}}";
                return true;
            }

            if (source[(comma + 1)..].IndexOf(',') >= 0
                || !TryParseBound(source[..comma], out var minimum))
            {
                return false;
            }

            var maximumSource = source[(comma + 1)..];
            if (maximumSource.IsEmpty)
            {
                lower = minimum;
                upper = minimum;
                open = true;
                quantifier = $"{{{minimum.ToString(CultureInfo.InvariantCulture)},}}";
                return true;
            }

            if (!TryParseBound(maximumSource, out var maximum)
                || maximum < minimum)
            {
                return false;
            }

            lower = minimum;
            upper = maximum;
            quantifier = $"{{{minimum.ToString(CultureInfo.InvariantCulture)},{maximum.ToString(CultureInfo.InvariantCulture)}}}";
            return true;
        }

        private static bool TryParseBound(ReadOnlySpan<char> source, out int value)
        {
            value = 0;
            if (source.IsEmpty)
                return false;

            foreach (var character in source)
            {
                if (character is < '0' or > '9')
                    return false;
            }

            return int.TryParse(
                source,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out value)
                && value <= MaxQuantifierBound;
        }

        private string ParseEscape(out LlamaSharpPatternMatcher matcher)
        {
            _pos++; // consume backslash
            if (AtEnd) throw new ConversionFailed();
            var c = _src[_pos];
            _pos++;
            // Only allow escapes to literal metacharacters. No \d\w\s
            // shorthands — grammar has no Unicode category machinery.
            if (!IsEscapableMeta(c)) throw new ConversionFailed();
            matcher = One(c);
            return "\"" + EscapeLiteral(c) + "\"";
        }

        private static bool IsSafeLiteral(char c) =>
            c >= 0x20 && c < 0x7F && c != '"' && c != '\\'
            && c != '(' && c != ')' && c != '[' && c != ']'
            && c != '{' && c != '}' && c != '|' && c != '*'
            && c != '+' && c != '?' && c != '.' && c != '^'
            && c != '$';

        private static bool IsSafeClassChar(char c) =>
            c >= 0x20 && c < 0x7F && c != '"' && c != '\\' && c != ']';

        private static bool IsSafeEscapeInClass(char c) =>
            c == '\\' || c == ']' || c == '^' || c == '-' || c == '/';

        private static bool IsEscapableMeta(char c) =>
            c == '.' || c == '\\' || c == '/' || c == '(' || c == ')'
            || c == '[' || c == ']' || c == '{' || c == '}' || c == '|'
            || c == '*' || c == '+' || c == '?' || c == '^' || c == '$'
            || c == '-';

        private static string EscapeLiteral(char c) => c switch
        {
            '\\' => "\\\\",
            '"' => "\\\"",
            _ => c.ToString(),
        };
    }
}
