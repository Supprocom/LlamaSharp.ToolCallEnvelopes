using System.Text;

namespace LlamaSharp.ToolCallEnvelopes.Internal;

internal static class DiagnosticPreview
{
    // Escapes control characters and unpaired surrogates, and cuts to the maximum without splitting anything.
    internal static string Create(string payload, int maximum)
    {
        var escaped = new StringBuilder(Math.Min(payload.Length, maximum));
        for (var index = 0; index < payload.Length; index++)
        {
            var character = payload[index];
            var startsPair = char.IsHighSurrogate(character)
                && index + 1 < payload.Length
                && char.IsLowSurrogate(payload[index + 1]);
            var endsPair = char.IsLowSurrogate(character)
                && index > 0
                && char.IsHighSurrogate(payload[index - 1]);
            var replacement = character switch
            {
                '\b' => "\\b",
                '\f' => "\\f",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                _ when char.IsControl(character)
                       || char.IsSurrogate(character) && !startsPair && !endsPair =>
                    $"\\u{(int)character:X4}",
                _ => null,
            };
            // A surrogate pair is kept whole, so its high half needs room for both.
            var required = replacement?.Length ?? (startsPair ? 2 : 1);
            if (escaped.Length + required > maximum)
                break;
            if (replacement is null)
                escaped.Append(character);
            else
                escaped.Append(replacement);
        }

        return escaped.ToString();
    }
}
