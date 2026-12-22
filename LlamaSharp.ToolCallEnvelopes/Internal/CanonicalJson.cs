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

    internal static string SerializeAssistantMessage(string text) =>
        Write(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("text", JsonStringUnicode.ShowUnpairedSurrogates(text));
            writer.WriteEndObject();
        });

    internal static string SerializeRefusal(string reason) =>
        Write(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("refusal", JsonStringUnicode.ShowUnpairedSurrogates(reason));
            writer.WriteEndObject();
        });

    internal static string SerializeToolRequest(IReadOnlyList<ToolCall> calls) =>
        Write(writer =>
        {
            writer.WriteStartObject();
            writer.WriteStartArray("tool_calls");
            foreach (var call in calls)
            {
                writer.WriteStartObject();
                writer.WriteString("name", call.Name);
                writer.WritePropertyName("arguments");
                call.Arguments.WriteTo(writer);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        });

    internal static string SerializeToolResult(ToolCall call, string content) =>
        Write(writer =>
        {
            writer.WriteStartObject();
            writer.WriteStartObject("tool_result");
            writer.WriteNumber("call_index", call.Index);
            writer.WriteString("name", call.Name);
            writer.WriteString("content", JsonStringUnicode.ShowUnpairedSurrogates(content));
            writer.WriteEndObject();
            writer.WriteEndObject();
        });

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
                WriteCanonical(writer, tool.Parameters);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Convert.ToHexString(SHA256.HashData(buffer.WrittenSpan));
    }

    // An explicit stack, because recursion over deeply nested annotations would overflow.
    internal static void WriteCanonical(Utf8JsonWriter writer, JsonElement value)
    {
        var pending = new Stack<CanonicalStep>();
        pending.Push(new CanonicalStep(value, Name: null, Closes: JsonValueKind.Undefined));
        while (pending.TryPop(out var step))
        {
            if (step.Closes == JsonValueKind.Object)
            {
                writer.WriteEndObject();
                continue;
            }

            if (step.Closes == JsonValueKind.Array)
            {
                writer.WriteEndArray();
                continue;
            }

            if (step.Name is not null)
                writer.WritePropertyName(step.Name);

            switch (step.Value.ValueKind)
            {
                case JsonValueKind.Object:
                    writer.WriteStartObject();
                    pending.Push(new CanonicalStep(default, null, JsonValueKind.Object));
                    // Pushed in reverse, so that the names are written in ordinal order.
                    foreach (var property in step.Value.EnumerateObject()
                                 .OrderBy(property => property.Name, StringComparer.Ordinal)
                                 .Reverse())
                    {
                        pending.Push(new CanonicalStep(
                            property.Value, property.Name, JsonValueKind.Undefined));
                    }

                    break;

                case JsonValueKind.Array:
                    writer.WriteStartArray();
                    pending.Push(new CanonicalStep(default, null, JsonValueKind.Array));
                    foreach (var item in step.Value.EnumerateArray().Reverse())
                        pending.Push(new CanonicalStep(item, null, JsonValueKind.Undefined));
                    break;

                default:
                    step.Value.WriteTo(writer);
                    break;
            }
        }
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

    // Either one value to write, under its name inside an object, or a container to close.
    private readonly record struct CanonicalStep(
        JsonElement Value,
        string? Name,
        JsonValueKind Closes);
}
