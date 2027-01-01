using System.Globalization;
using System.Numerics;

namespace LlamaSharp.ToolCallEnvelopes.Internal;

// The exact value Digits x 10^Exponent of a JSON number. Digits has no leading or trailing
// zeros and zero is always (false, "", 0), so record equality is numeric equality.
internal readonly record struct ExactNumber(bool Negative, string Digits, BigInteger Exponent)
{
    internal bool IsInteger => Digits.Length == 0 || Exponent >= 0;

    private static readonly ExactNumber DecimalMinimum =
        Parse(decimal.MinValue.ToString(CultureInfo.InvariantCulture));

    private static readonly ExactNumber DecimalMaximum =
        Parse(decimal.MaxValue.ToString(CultureInfo.InvariantCulture));

    internal int Sign => Digits.Length == 0 ? 0 : Negative ? -1 : 1;

    // The argument must be the raw text of a valid JSON number. decimal.TryParse is the cheap
    // first test, but it rounds, so the exact value is also held to the decimal range.
    internal static bool TryParseInDecimalRange(string json, out ExactNumber number)
    {
        number = default;
        if (!decimal.TryParse(json, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
            return false;

        number = Parse(json);
        return number.CompareTo(DecimalMinimum) >= 0 && number.CompareTo(DecimalMaximum) <= 0;
    }

    // The argument must be the raw text of a valid JSON number.
    internal static ExactNumber Parse(string json)
    {
        var negative = json[0] == '-';
        var start = negative ? 1 : 0;
        var exponentAt = json.AsSpan().IndexOfAny('e', 'E');
        var end = exponentAt < 0 ? json.Length : exponentAt;
        var exponent = exponentAt < 0
            ? BigInteger.Zero
            : BigInteger.Parse(
                json.AsSpan(exponentAt + 1),
                NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture);

        var digits = json[start..end];
        var point = digits.IndexOf('.', StringComparison.Ordinal);
        if (point >= 0)
        {
            exponent -= digits.Length - point - 1;
            digits = digits.Remove(point, 1);
        }

        digits = digits.TrimStart('0');
        var significant = digits.TrimEnd('0');
        exponent += digits.Length - significant.Length;
        return significant.Length == 0
            ? new ExactNumber(false, string.Empty, BigInteger.Zero)
            : new ExactNumber(negative, significant, exponent);
    }

    // The exponent is never expanded, so a value such as 1e-999999999 stays cheap.
    internal int CompareTo(ExactNumber other)
    {
        if (Sign != other.Sign)
            return Sign.CompareTo(other.Sign);
        if (Sign == 0)
            return 0;

        var magnitude = (Digits.Length + Exponent).CompareTo(other.Digits.Length + other.Exponent);
        if (magnitude == 0)
            magnitude = Math.Sign(string.CompareOrdinal(Digits, other.Digits));
        return Sign * magnitude;
    }

    // The lowest number with this many decimals that isn't below this one, which is positive.
    internal ExactNumber RoundUp(int decimals)
    {
        var kept = Digits.Length + Exponent + decimals;
        if (kept >= Digits.Length)
            return this;

        var below = kept > 0
            ? BigInteger.Parse(Digits[..(int)kept], CultureInfo.InvariantCulture)
            : BigInteger.Zero;
        return Parse(string.Create(CultureInfo.InvariantCulture, $"{below + 1}E-{decimals}"));
    }

    // Messages and prompts keep the decimal spelling whenever decimal holds the value exactly.
    internal string DisplayText(decimal rounded)
    {
        var text = rounded.ToString(CultureInfo.InvariantCulture);
        return Parse(text) == this ? text : ToJsonText();
    }

    // The value has to be a whole number in the decimal range, so these are 29 digits at most.
    internal string WholeText() =>
        Digits.Length == 0
            ? "0"
            : (Negative ? "-" : string.Empty) + Digits + new string('0', (int)Exponent);

    // The shorter of exact fixed and exact scientific notation; fixed wins a tie.
    internal string ToJsonText()
    {
        if (Digits.Length == 0)
            return "0";

        var sign = Negative ? "-" : string.Empty;
        // UGG override: UGG7001
        // Why: a mantissa of one digit is written without a decimal point.
        var mantissa = Digits.Length == 1 ? Digits : $"{Digits[0]}.{Digits[1..]}";
        var scientific = mantissa + "E"
            + (Exponent + Digits.Length - 1).ToString(CultureInfo.InvariantCulture);
        var pointPosition = Digits.Length + Exponent;
        var fixedLength = Exponent >= 0
            ? pointPosition
            : pointPosition > 0 ? Digits.Length + 1 : 2 - Exponent;
        if (scientific.Length < fixedLength)
            return sign + scientific;

        // Fixed notation is built only when it is no longer than the scientific text.
        if (Exponent >= 0)
            return WholeText();
        return pointPosition > 0
            ? $"{sign}{Digits[..(int)pointPosition]}.{Digits[(int)pointPosition..]}"
            : $"{sign}0.{new string('0', (int)-pointPosition)}{Digits}";
    }
}
