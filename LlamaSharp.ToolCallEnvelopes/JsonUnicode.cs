using System.Text.Json;

namespace LlamaSharp.ToolCallEnvelopes;

/// <summary>
/// JSON can escape half a surrogate pair. It parses, and then throws when the
/// name or string is read, so it has to be found before anything reads it.
/// </summary>
internal static class JsonUnicode
{
    public static bool IsValid(JsonElement element)
    {
        // A stack of our own, so that deep nesting cannot overflow.
        var pending = new Stack<JsonElement>();
        pending.Push(element);
        try
        {
            while (pending.Count > 0)
            {
                var current = pending.Pop();
                switch (current.ValueKind)
                {
                    case JsonValueKind.Object:
                        foreach (var property in current.EnumerateObject())
                        {
                            _ = property.Name;
                            pending.Push(property.Value);
                        }
                        break;
                    case JsonValueKind.Array:
                        foreach (var item in current.EnumerateArray())
                            pending.Push(item);
                        break;
                    case JsonValueKind.String:
                        _ = current.GetString();
                        break;
                }
            }
        }
        catch (InvalidOperationException)
        {
            return false;
        }

        return true;
    }
}
