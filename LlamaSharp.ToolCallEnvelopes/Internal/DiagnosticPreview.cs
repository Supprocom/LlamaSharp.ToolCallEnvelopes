using System.Buffers;
using System.Text;

namespace LlamaSharp.ToolCallEnvelopes.Internal;

internal static class DiagnosticPreview
{
    // Escapes control characters and unpaired surrogates, and cuts to the maximum without splitting anything.
    internal static string Create(string payload, int maximum)
    {
        var escaped = new StringBuilder(Math.Min(payload.Length, maximum));
        var index = 0;
        while (index < payload.Length)
        {
            var character = payload[index];
            // A surrogate without its other half decodes to nothing and takes one character.
            var whole = Rune.DecodeFromUtf16(payload.AsSpan(index), out _, out var taken)
                == OperationStatus.Done;
            var replacement = character switch
            {
                '\b' => "\\b",
                '\f' => "\\f",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                _ when char.IsControl(character) || !whole =>
                    $"\\u{(int)character:X4}",
                _ => null,
            };
            // A surrogate pair is taken whole, so it needs room for both halves.
            var required = replacement?.Length ?? taken;
            if (escaped.Length + required > maximum)
                break;
            if (replacement is null)
                escaped.Append(payload, index, taken);
            else
                escaped.Append(replacement);
            index += taken;
        }

        return escaped.ToString();
    }
}
