using System.Text;

namespace LlamaSharp.ToolCallEnvelopes.Internal;

internal static class DiagnosticPreview
{
    // Escapes control characters and cuts to the maximum without splitting anything.
    internal static string Create(string payload, int maximum)
    {
        var escaped = new StringBuilder(Math.Min(payload.Length, maximum));
        for (var index = 0; index < payload.Length; index++)
        {
            var character = payload[index];
            var replacement = character switch
            {
                '\b' => "\\b",
                '\f' => "\\f",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                _ when char.IsControl(character) => $"\\u{(int)character:X4}",
                _ => null,
            };
            // A surrogate pair is kept whole, so its high half needs room for both.
            var startsPair = char.IsHighSurrogate(character)
                && index + 1 < payload.Length
                && char.IsLowSurrogate(payload[index + 1]);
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
