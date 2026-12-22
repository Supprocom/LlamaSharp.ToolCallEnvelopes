using System.Runtime.CompilerServices;
using System.Text.Json;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

/// <summary>Replies with the given outputs in turn, so no model is needed.</summary>
internal sealed class ScriptedExecutor : ILlamaSharpToolExecutor
{
    private readonly IReadOnlyList<string> _outputs;
    private int _next;

    public ScriptedExecutor(params string[] outputs) => _outputs = outputs;

    public List<ToolPromptHistory> Prompts { get; } = [];

    public async IAsyncEnumerable<string> InferAsync(
        ToolPromptHistory prompt,
        string grammar,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        Prompts.Add(prompt);
        var output = _outputs[Math.Min(_next++, _outputs.Count - 1)];
        await Task.Yield();
        for (var start = 0; start < output.Length; start += 16)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return output.Substring(start, Math.Min(16, output.Length - start));
        }
    }
}

internal static class SafetyTestSupport
{
    public static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    public static ToolDefinition Tool(string schemaJson, string name = "t") =>
        new(name, "Tool " + name, Json(schemaJson));

    public static IReadOnlyList<string> Unsupported(string schemaJson)
    {
        var converted = LlamaSharpJsonSchemaConverter.TryConvertFragment(
            Json(schemaJson), "t0-", out _, out _, out var unsupported);
        return converted || unsupported.Count > 0 ? unsupported : ["(not converted)"];
    }

    public static string Grammar(string schemaJson)
    {
        LlamaSharpJsonSchemaConverter.TryConvertFragment(
            Json(schemaJson), "t0-", out _, out var body, out _);
        return body;
    }

    /// <summary>One inferred-mode call per argument object, with ids c0, c1 and so on.</summary>
    public static string Calls(params (string Name, string Arguments)[] calls) =>
        "{\"tool_calls\":[" + string.Join(",", calls.Select((call, i) =>
            $$"""{"id":"c{{i}}","name":"{{call.Name}}","arguments":{{call.Arguments}}}""")) + "]}";
}
