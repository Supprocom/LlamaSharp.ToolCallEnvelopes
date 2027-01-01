using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace LlamaSharp.ToolCallEnvelopes.Internal;

internal static class CanonicalJson
{
    // Schema annotations may nest deeper than the writer's default cap of 1000.
    private static readonly JsonWriterOptions WriterOptions = new() { MaxDepth = int.MaxValue };

    internal static string SerializeValue(JsonElement value) => Write(value.WriteTo);

    // The encoder alone needs no reflection, so this also works in trimmed and native apps.
    internal static string SerializeString(string value) =>
        "\"" + JavaScriptEncoder.Default.Encode(value) + "\"";

    // For JSON text placed in a prompt. In JSON text these characters occur only inside
    // strings, so writing them as escapes leaves every value equal.
    internal static string EscapeForPrompt(string json)
    {
        var output = new StringBuilder(json.Length);
        foreach (var character in json)
        {
            if (character is '<' or (>= '\u007F' and <= '\u009F') or '\u2028' or '\u2029')
                output.Append($"\\u{(int)character:X4}");
            else
                output.Append(character);
        }

        return output.ToString();
    }

    internal static string ComputeCatalogFingerprint(
        IReadOnlyList<ToolDefinition> tools,
        ToolEnvelopePlanOptions options)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteBoolean("allow_refusal", options.AllowRefusal);
            writer.WriteNumber("max_calls_per_turn", options.MaxCallsPerTurn);
            WriteLimits(writer, options.Limits);
            // Written only when given, since only then can the prompt differ.
            if (options.SpecialTokens.Count > 0)
            {
                writer.WriteStartArray("special_tokens");
                foreach (var token in options.SpecialTokens)
                    writer.WriteStringValue(JsonStringUnicode.ShowUnpairedSurrogates(token));
                writer.WriteEndArray();
            }

            writer.WriteStartArray("tools");
            foreach (var tool in tools)
            {
                writer.WriteStartObject();
                writer.WriteString("name", tool.Name);
                writer.WriteString("description", tool.Description);
                writer.WritePropertyName("parameters");
                tool.Parameters.WriteTo(writer);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Convert.ToHexString(SHA256.HashData(buffer.WrittenSpan));
    }

    private static string Write(Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
            write(writer);
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void WriteLimits(Utf8JsonWriter writer, ToolEnvelopeLimits limits)
    {
        writer.WriteStartObject("limits");
        foreach (var (name, value) in limits.NamedValues())
            writer.WriteNumber(name, value);

        writer.WriteEndObject();
    }
}
