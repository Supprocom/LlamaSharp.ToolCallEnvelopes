using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace LlamaSharp.ToolCallEnvelopes.Internal;

internal static class JsonStringUnicode
{
    internal static bool TryValidate(JsonElement value, [NotNullWhen(false)] out string? problem)
    {
        var raw = value.GetRawText();
        return TryValidateContent(raw.AsSpan(1, raw.Length - 2), out problem);
    }

    // For an element that the caller has found to be a JSON string.
    internal static string Text(JsonElement value) =>
        value.GetString()
        ?? throw new UnreachableException("JsonElement.GetString returns text for a JSON string.");

    // JsonProperty.Name throws on an unpaired escaped surrogate, so this reads the raw name.
    internal static bool TryValidateName(
        JsonProperty property,
        [NotNullWhen(false)] out string? problem) =>
        TryValidateContent(
            Encoding.UTF8.GetString(JsonMarshal.GetRawUtf8PropertyName(property)),
            out problem);

    // JsonDocument.Parse throws ArgumentException on an unpaired raw surrogate.
    internal static bool TryValidateResponse(
        string response,
        [NotNullWhen(false)] out string? problem)
    {
        var index = IndexOfUnpairedSurrogate(response);
        if (index < 0)
        {
            problem = null;
            return true;
        }

        problem =
            $"The response contains unpaired raw surrogate U+{(int)response[index]:X4} at index "
            + $"{index}, so it is not valid Unicode text.";
        return false;
    }

    // The same instance when the text is well formed. Otherwise each unpaired surrogate is
    // spelled out as its six-character code, which any JSON reader takes as ordinary text.
    internal static string ShowUnpairedSurrogates(string text)
    {
        var half = IndexOfUnpairedSurrogate(text);
        if (half < 0)
            return text;

        var shown = new StringBuilder();
        var start = 0;
        for (; half >= 0; start = half + 1, half = IndexOfUnpairedSurrogate(text, start))
            shown.Append(text, start, half - start).Append($"\\u{(int)text[half]:X4}");

        return shown.Append(text, start, text.Length - start).ToString();
    }

    internal static int IndexOfUnpairedSurrogate(string text, int start = 0)
    {
        for (var index = start; index < text.Length; index++)
        {
            var character = text[index];
            if (!char.IsSurrogate(character))
                continue;

            if (char.IsHighSurrogate(character)
                && index + 1 < text.Length
                && char.IsLowSurrogate(text[index + 1]))
            {
                index++;
                continue;
            }

            return index;
        }

        return -1;
    }

    // The content of one JSON string token, without its quotes.
    private static bool TryValidateContent(
        ReadOnlySpan<char> raw,
        [NotNullWhen(false)] out string? problem)
    {
        for (var index = 0; index < raw.Length; index++)
        {
            var character = raw[index];
            if (character == '\\')
            {
                index++;
                if (raw[index] != 'u')
                    continue;

                var escaped = ReadHexCodeUnit(raw, index + 1);
                index += 4;
                if (char.IsLowSurrogate((char)escaped))
                {
                    problem =
                        $"The JSON string contains escaped low surrogate U+{escaped:X4} without "
                        + "an immediately preceding escaped high surrogate.";
                    return false;
                }

                if (!char.IsHighSurrogate((char)escaped))
                    continue;

                if (index + 6 >= raw.Length
                    || raw[index + 1] != '\\'
                    || raw[index + 2] != 'u')
                {
                    problem =
                        $"The JSON string contains escaped high surrogate U+{escaped:X4} without "
                        + "an immediately following escaped low surrogate.";
                    return false;
                }

                var low = ReadHexCodeUnit(raw, index + 3);
                if (!char.IsLowSurrogate((char)low))
                {
                    problem =
                        $"The JSON string contains escaped high surrogate U+{escaped:X4} followed "
                        + $"by U+{low:X4}, which is not a low surrogate.";
                    return false;
                }

                index += 6;
                continue;
            }

            if (char.IsLowSurrogate(character))
            {
                problem =
                    $"The JSON string contains raw low surrogate U+{(int)character:X4} without an "
                    + "immediately preceding raw high surrogate.";
                return false;
            }

            if (!char.IsHighSurrogate(character))
                continue;

            if (index + 1 >= raw.Length || !char.IsLowSurrogate(raw[index + 1]))
            {
                problem =
                    $"The JSON string contains raw high surrogate U+{(int)character:X4} without an "
                    + "immediately following raw low surrogate.";
                return false;
            }

            index++;
        }

        problem = null;
        return true;
    }

    private static int ReadHexCodeUnit(ReadOnlySpan<char> raw, int start)
    {
        var value = 0;
        for (var index = start; index < start + 4; index++)
        {
            value = (value << 4) | raw[index] switch
            {
                >= '0' and <= '9' => raw[index] - '0',
                >= 'a' and <= 'f' => raw[index] - 'a' + 10,
                >= 'A' and <= 'F' => raw[index] - 'A' + 10,
                _ => throw new InvalidOperationException(
                    "A parsed JSON string contained a non-hexadecimal Unicode escape. This "
                    + "indicates a System.Text.Json or package defect because syntax validation "
                    + "must finish before Unicode scalar validation. Reject the response and "
                    + "report the exact model output to the package maintainer."),
            };
        }

        return value;
    }
}
