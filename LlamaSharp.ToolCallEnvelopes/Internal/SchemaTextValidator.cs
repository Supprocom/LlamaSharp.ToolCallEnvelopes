using System.Text;
using System.Text.Json;

namespace LlamaSharp.ToolCallEnvelopes.Internal;

// Refuses every schema name and string that later reads would throw on.
internal static class SchemaTextValidator
{
    internal static void Validate(JsonElement schema, SchemaCompilationContext context)
    {
        // An explicit stack, because annotation values can nest far deeper than schema nodes.
        var pending = new Stack<PendingValue>();
        pending.Push(new PendingValue(schema, Path: null, Literal: null));
        while (pending.TryPop(out var current))
        {
            switch (current.Value.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (var property in current.Value.EnumerateObject())
                        PushProperty(pending, current.Path, property, context);
                    break;

                case JsonValueKind.Array:
                    var index = 0;
                    foreach (var item in current.Value.EnumerateArray())
                    {
                        pending.Push(new PendingValue(
                            item,
                            new PathSegment(current.Path, index++.ToString()),
                            current.Literal == "enum" ? "enum item" : null));
                    }

                    break;

                case JsonValueKind.String:
                    CheckString(current, context);
                    break;
            }
        }
    }

    private static void PushProperty(
        Stack<PendingValue> pending,
        PathSegment? parent,
        JsonProperty property,
        SchemaCompilationContext context)
    {
        if (!JsonStringUnicode.TryValidateName(property, out var problem))
        {
            context.Add(
                ToolEnvelopePlanDiagnosticCode.InvalidSchema,
                "A schema property name is not a valid Unicode scalar sequence. "
                + $"{problem} Replace the unpaired surrogate in that name.",
                Pointer(parent));
            return;
        }

        pending.Push(new PendingValue(
            property.Value,
            new PathSegment(parent, property.Name),
            property.Name is "enum" or "const" ? property.Name : null));
    }

    private static void CheckString(PendingValue current, SchemaCompilationContext context)
    {
        if (JsonStringUnicode.TryValidate(current.Value, out var problem))
            return;

        var literal = current.Literal switch
        {
            "const" => "const",
            "enum item" => "enum",
            _ => null,
        };
        context.Add(
            literal is null
                ? ToolEnvelopePlanDiagnosticCode.InvalidSchema
                : ToolEnvelopePlanDiagnosticCode.InvalidConstraint,
            literal is null
                ? "A schema string is not a valid Unicode scalar sequence. "
                  + $"{problem} Replace the unpaired surrogate in that string."
                : $"The {literal} string is not a valid Unicode scalar sequence. {problem}",
            Pointer(current.Path));
    }

    private static string Pointer(PathSegment? path)
    {
        var segments = new Stack<string>();
        for (; path is not null; path = path.Parent)
            segments.Push(path.Name);

        var pointer = new StringBuilder();
        foreach (var segment in segments)
            pointer.Append('/').Append(JsonPointers.Escape(segment));
        return pointer.ToString();
    }

    private sealed record PathSegment(PathSegment? Parent, string Name);

    // Literal marks an enum or const value, whose diagnostic differs from other strings.
    private readonly record struct PendingValue(
        JsonElement Value,
        PathSegment? Path,
        string? Literal);
}
