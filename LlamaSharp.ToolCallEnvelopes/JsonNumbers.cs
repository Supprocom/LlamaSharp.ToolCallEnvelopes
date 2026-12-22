using System.Globalization;
using System.Text.Json;

namespace LlamaSharp.ToolCallEnvelopes;

/// <summary>
/// Reads JSON numbers by their digits, so that nothing is rounded.
/// </summary>
internal static class JsonNumbers
{
    // Whole however it is written: 10, 10.0 and 1e1 are, 10.5 is not. A value
    // beyond 18 digits is reported as the end of the long range on its side.
    public static bool TryGetWhole(JsonElement number, out long value)
    {
        value = 0;
        if (number.ValueKind != JsonValueKind.Number)
            return false;

        var text = number.GetRawText();
        var negative = text[0] == '-';
        var exponentAt = text.IndexOfAny(['e', 'E']);
        var mantissa = (exponentAt < 0 ? text : text[..exponentAt]).TrimStart('-');
        var exponent = 0L;
        if (exponentAt >= 0)
        {
            if (!long.TryParse(
                    text.AsSpan(exponentAt + 1),
                    NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture,
                    out exponent))
            {
                exponent = text[exponentAt + 1] == '-' ? int.MinValue : int.MaxValue;
            }

            exponent = Math.Clamp(exponent, int.MinValue, int.MaxValue);
        }

        var point = mantissa.IndexOf('.');
        if (point >= 0)
            exponent -= mantissa.Length - point - 1;
        var digits = point < 0 ? mantissa : mantissa.Remove(point, 1);
        var significant = digits.TrimEnd('0');
        exponent += digits.Length - significant.Length;
        significant = significant.TrimStart('0');

        if (significant.Length == 0)
            return true;
        if (exponent < 0)
            return false;
        if (significant.Length + exponent > 18)
        {
            value = negative ? long.MinValue : long.MaxValue;
            return true;
        }

        value = long.Parse(significant, CultureInfo.InvariantCulture);
        for (var i = 0; i < exponent; i++)
            value *= 10;
        if (negative)
            value = -value;
        return true;
    }
}
