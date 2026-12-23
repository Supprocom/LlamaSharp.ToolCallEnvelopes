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

    // llama.cpp reads a grammar by calling itself at each "(", and ends the
    // process when the stack runs out. On a 256 KB thread, the smallest tried
    // with LLamaSharp 0.27.0, it loads 527 levels and not 547.
    private const int LlamaNestingLimit = 500;

    // It also calls itself along the optional copies of a part that can match
    // nothing. On the same thread (?:){0,N} loads at N = 1983 and not at 1999.
    // Such counts inside each other did not add up.
    private const int LlamaEmptyCopyLimit = 500;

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

        // Strip anchors — the outer rule always matches the full string.
        var span = pattern;
        if (span.StartsWith('^')) span = span[1..];
        if (span.EndsWith('$')) span = span[..^1];

        try
        {
            var parser = new Parser(span);
            var whole = parser.ParseAlternation();
            if (!parser.AtEnd) return false;
            matcher = whole;
            grammarBody = "\"\\\"\" " + parser.Body() + " \"\\\"\"";
            repetitions = parser.Repetitions;
            loads = parser.Loads && parser.Nesting() <= LlamaNestingLimit;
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
            _pieces = new List<string>();
            Loads = true;
        }

        // The grammar text, in pieces that are put together once. Joining them
        // at every group would copy a nested body once for each level.
        private readonly List<string> _pieces;

        public string Body() => string.Concat(_pieces);

        // How deep the brackets of the body go. A literal piece is quoted, so
        // it is never taken for one.
        public int Nesting()
        {
            var open = 0;
            var deepest = 0;
            foreach (var piece in _pieces)
            {
                if (piece == "( ")
                    deepest = Math.Max(deepest, ++open);
                else if (piece == " )")
                    open--;
            }

            return deepest;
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

        private void CountRepetition(
            bool empty, bool canBeEmpty, long inside, int lower, int upper, bool open)
        {
            if (canBeEmpty && !open && upper - lower > LlamaEmptyCopyLimit)
                Loads = false;
            // Without an end, a group that writes nothing is left recursion to
            // llama.cpp, which it does not load either.
            if (open && empty)
                Loads = false;
            var copies = !open && upper > 0 ? upper : Math.Max(lower, 1);
            if (Math.Max(inside, 1) * copies >= LlamaRepetitionThreshold)
                Loads = false;
            _rules += open ? 1 : upper - lower;
        }

        public LlamaSharpPatternMatcher ParseAlternation()
        {
            // Filled in if there turns out to be more than one branch.
            var opening = _pieces.Count;
            _pieces.Add(string.Empty);
            var first = ParseConcatenation();
            var matchers = new List<LlamaSharpPatternMatcher> { first };
            while (!AtEnd && _src[_pos] == '|')
            {
                _pos++;
                _pieces.Add(" | ");
                matchers.Add(ParseConcatenation());
            }
            if (matchers.Count > 1)
            {
                _rules++;
                // The branches are read as a rule of their own.
                _writesNothing = false;
                _pieces[opening] = "( ";
                _pieces.Add(" )");
            }
            return matchers.Count == 1 ? first : new LlamaSharpPatternMatcher.Choice([.. matchers]);
        }

        private LlamaSharpPatternMatcher ParseConcatenation()
        {
            var parts = new List<LlamaSharpPatternMatcher>();
            var writesNothing = true;
            while (!AtEnd)
            {
                var c = _src[_pos];
                if (c == '|' || c == ')') break;
                var before = _rules;
                if (parts.Count > 0) _pieces.Add(" ");
                var part = ParseAtom();
                var empty = c == '(' && _writesNothing;
                var quantifier = ParseQuantifier(empty, _rules - before, ref part);
                // Only a part repeated no times adds no element.
                writesNothing &= quantifier is "{0}" or "{0,0}";
                parts.Add(part);
            }
            _writesNothing = writesNothing;
            if (parts.Count == 0) _pieces.Add("\"\"");
            return parts.Count == 1 ? parts[0] : new LlamaSharpPatternMatcher.Sequence([.. parts]);
        }

        // Writes the quantifier after the part just written, and returns it.
        private string ParseQuantifier(bool empty, long inside, ref LlamaSharpPatternMatcher matcher)
        {
            var quantifier = ReadQuantifier(empty, inside, ref matcher);
            if (quantifier.Length > 0) _pieces.Add(quantifier);
            return quantifier;
        }

        private string ReadQuantifier(bool empty, long inside, ref LlamaSharpPatternMatcher matcher)
        {
            if (AtEnd) return string.Empty;
            var c = _src[_pos];
            switch (c)
            {
                case '?': _pos++; CountRepetition(empty, matcher.CanBeEmpty, inside, 0, 1, false); matcher = new LlamaSharpPatternMatcher.Repeat(matcher, 0, 1); return "?";
                case '*': _pos++; CountRepetition(empty, matcher.CanBeEmpty, inside, 0, 0, true); matcher = new LlamaSharpPatternMatcher.Repeat(matcher, 0, null); return "*";
                case '+': _pos++; CountRepetition(empty, matcher.CanBeEmpty, inside, 1, 1, true); matcher = new LlamaSharpPatternMatcher.Repeat(matcher, 1, null); return "+";
                case '{':
                    _pos++;
                    var numsStart = _pos;
                    while (!AtEnd && _src[_pos] != '}') _pos++;
                    if (AtEnd) throw new ConversionFailed();
                    var written = _src.Slice(numsStart, _pos - numsStart);
                    if (!TryParseQuantifier(written, out var quantifier, out var lower, out var upper, out var open))
                        throw new ConversionFailed();
                    CountRepetition(empty, matcher.CanBeEmpty, inside, lower, upper, open);
                    Repetitions += upper;
                    matcher = new LlamaSharpPatternMatcher.Repeat(matcher, lower, open ? null : upper);
                    _pos++; // consume '}'
                    return quantifier;
                default:
                    return string.Empty;
            }
        }

        private static LlamaSharpPatternMatcher One(char expected) =>
            new LlamaSharpPatternMatcher.Character(value => value == expected);

        // What no character of a JSON string can be without an escape.
        private static bool IsPlain(int value) => value >= 0x20 && value != '"' && value != '\\';

        private LlamaSharpPatternMatcher ParseAtom()
        {
            if (AtEnd) throw new ConversionFailed();
            var c = _src[_pos];
            switch (c)
            {
                case '(':
                    return ParseGroup();
                case '[':
                    return ParseCharClass();
                case '.':
                    _pos++;
                    _pieces.Add("[^\"\\\\\\x00-\\x1F]");
                    return new LlamaSharpPatternMatcher.Character(IsPlain);
                case '\\':
                    return ParseEscape();
                case '$' or '^':
                    // Mid-expression anchors — unsupported.
                    throw new ConversionFailed();
                default:
                    if (!IsSafeLiteral(c))
                        throw new ConversionFailed();
                    _pos++;
                    _pieces.Add("\"" + EscapeLiteral(c) + "\"");
                    return One(c);
            }
        }

        private LlamaSharpPatternMatcher ParseGroup()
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
            _pieces.Add("( ");
            var matcher = ParseAlternation();
            if (AtEnd || _src[_pos] != ')') throw new ConversionFailed();
            _pos++;
            _pieces.Add(" )");
            return matcher;
        }

        // Refuses a class that .NET does not take. A class that .NET reads past
        // its first ']' is refused too: an empty one, or one that ends in a
        // [:name:]. The grammar would not mean what the pattern says. Whether a
        // range runs the right way is for .NET to say, and each class is put to
        // it alone: it holds no groups, so this stays one pass over the pattern.
        private void CheckClass()
        {
            var end = _pos + 1;
            if (end < _src.Length && _src[end] == '^') end++;
            var first = end;
            while (end < _src.Length && _src[end] != ']')
                end += _src[end] == '\\' ? 2 : 1;
            if (end >= _src.Length || end == first) throw new ConversionFailed();

            if (_src[end - 1] == ':')
            {
                var name = end - 2;
                while (name > first && (char.IsLetterOrDigit(_src[name]) || _src[name] == '_')) name--;
                if (name > first && _src[name] == ':' && _src[name - 1] == '[')
                    throw new ConversionFailed();
            }

            try
            {
                _ = new System.Text.RegularExpressions.Regex(
                    _src[_pos..(end + 1)].ToString(),
                    System.Text.RegularExpressions.RegexOptions.CultureInvariant);
            }
            catch (ArgumentException)
            {
                throw new ConversionFailed();
            }
        }

        private LlamaSharpPatternMatcher ParseCharClass()
        {
            CheckClass();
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
            _pieces.Add(sb.ToString());
            return new LlamaSharpPatternMatcher.Character(value =>
            {
                var found = false;
                foreach (var (low, high) in listed)
                    found |= value >= low && value <= high;
                return negated ? !found && IsPlain(value) : found;
            });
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

        private LlamaSharpPatternMatcher ParseEscape()
        {
            _pos++; // consume backslash
            if (AtEnd) throw new ConversionFailed();
            var c = _src[_pos];
            _pos++;
            // Only allow escapes to literal metacharacters. No \d\w\s
            // shorthands — grammar has no Unicode category machinery.
            if (!IsEscapableMeta(c)) throw new ConversionFailed();
            _pieces.Add("\"" + EscapeLiteral(c) + "\"");
            return One(c);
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
