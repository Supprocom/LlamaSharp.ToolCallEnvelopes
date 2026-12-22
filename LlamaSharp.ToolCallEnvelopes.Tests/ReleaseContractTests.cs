using System.Text.Json;
using System.Text.Json.Serialization;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

// Schemas, replies and saved calls as a released version handled them. A failure with an accepted
// schema, a reply or a saved call is fixed in the library. A refused schema may be accepted later
// on purpose, and then its case leaves the file.
[TestFixture]
public sealed class ReleaseContractTests
{
    private static readonly JsonElement Contract = Load("0.2.5.json");

    private static readonly JsonSerializerOptions OptionsFormat = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    public static IEnumerable<TestCaseData> Cases =>
        Contract.GetProperty("cases").EnumerateArray()
            .Select(entry => new TestCaseData(entry).SetName($"Release_0_2_5_{Text(entry, "name")}"));

    [TestCaseSource(nameof(Cases))]
    public void SavedContract_StillHolds(JsonElement entry)
    {
        if (entry.TryGetProperty("diagnostics", out var diagnostics))
        {
            Action compile = () => Compile(entry);

            compile.Should().Throw<ToolEnvelopePlanException>()
                .Which.Diagnostics
                .Select(diagnostic => $"{diagnostic.Code} {diagnostic.JsonPointer}")
                .Should().BeEquivalentTo(diagnostics.EnumerateArray()
                    .Select(expected => $"{Text(expected, "code")} {Text(expected, "pointer")}"));
            return;
        }

        var plan = Compile(entry);
        var differences = new List<string>();
        foreach (var reply in entry.GetProperty("replies").EnumerateArray())
            Replay(plan, reply, differences);

        if (entry.TryGetProperty("saved", out var saved))
        {
            foreach (var call in saved.EnumerateArray())
            {
                var loaded = plan.CreateCall(
                    call.GetProperty("index").GetInt32(),
                    Text(call, "name"),
                    call.GetProperty("arguments"));
                Compare(
                    differences,
                    $"saved call {call.GetRawText()}",
                    Describe(call.GetProperty("index").GetInt32(), call),
                    Describe(loaded));
            }
        }

        differences.Should().BeEmpty();
    }

    private static void Replay(
        ToolEnvelopePlan plan,
        JsonElement reply,
        List<string> differences)
    {
        var choice = reply.TryGetProperty("choice", out var name)
            ? Choice(name.GetString()!)
            : ToolChoice.Auto;
        var turn = plan.CreateTurn(string.Empty, [ToolMessage.User("Go.")], choice);
        var output = Text(reply, "reply");
        var expected = Expected(reply);
        var refused = reply.TryGetProperty("error", out _);
        var label = $"{choice} {JsonSerializer.Serialize(output)}";

        var whole = turn.TryParse(output, out var outcome, out var error)
            ? Describe(outcome)
            : $"error {error.Code} {error.JsonPointer}";
        Compare(differences, $"parse {label}", expected, whole);

        foreach (var size in new[] { 1, Math.Max(output.Length, 1) })
        {
            Compare(
                differences,
                $"stream by {size} {label}",
                refused ? "refused" : expected,
                Stream(turn, output, size));
        }
    }

    private static string Stream(ToolEnvelopeTurn turn, string output, int size)
    {
        var reader = turn.CreateStreamReader();
        try
        {
            foreach (var fragment in output.Chunk(size))
                reader.Feed(new string(fragment));
        }
        catch (ToolEnvelopeException)
        {
            return "refused";
        }

        return reader.TryComplete(out var outcome, out _) ? Describe(outcome) : "refused";
    }

    private static string Expected(JsonElement reply)
    {
        if (reply.TryGetProperty("error", out var error))
            return $"error {error.GetString()} {Text(reply, "pointer")}";
        if (reply.TryGetProperty("text", out var text))
            return $"text {JsonSerializer.Serialize(text)}";
        if (reply.TryGetProperty("refusal", out var refusal))
            return $"refusal {JsonSerializer.Serialize(refusal)}";
        return "calls " + string.Join(
            " ",
            reply.GetProperty("calls").EnumerateArray().Select((call, index) => Describe(index, call)));
    }

    private static string Describe(ToolEnvelopeOutcome outcome) => outcome switch
    {
        ToolEnvelopeOutcome.AssistantMessage message =>
            $"text {JsonSerializer.Serialize(message.Text)}",
        ToolEnvelopeOutcome.Refusal refusal =>
            $"refusal {JsonSerializer.Serialize(refusal.Reason)}",
        ToolEnvelopeOutcome.ToolRequest request =>
            "calls " + string.Join(" ", request.Calls.Select(Describe)),
        _ => outcome.GetType().Name,
    };

    // Serializing drops whitespace and escape spelling but keeps number spelling and order.
    private static string Describe(ToolCall call) =>
        $"{call.Index}:{call.Name} {JsonSerializer.Serialize(call.Arguments)}";

    private static string Describe(int index, JsonElement call) =>
        $"{index}:{Text(call, "name")} {JsonSerializer.Serialize(call.GetProperty("arguments"))}";

    private static void Compare(
        List<string> differences,
        string what,
        string expected,
        string actual)
    {
        if (!string.Equals(expected, actual, StringComparison.Ordinal))
            differences.Add($"{what}: expected {expected}, got {actual}");
    }

    private static ToolChoice Choice(string name) => name switch
    {
        "none" => ToolChoice.None,
        "required" => ToolChoice.Required,
        _ when name.StartsWith("named:", StringComparison.Ordinal) => ToolChoice.Named(name[6..]),
        _ => throw new InvalidDataException($"Unknown choice '{name}'."),
    };

    private static ToolEnvelopePlan Compile(JsonElement entry) =>
        ToolEnvelopePlan.Compile(
            entry.GetProperty("tools").EnumerateArray()
                .Select(tool => ToolDefinition.Parse(
                    Text(tool, "name"),
                    Text(tool, "description"),
                    tool.GetProperty("parameters").GetRawText()))
                .ToArray(),
            entry.TryGetProperty("options", out var options)
                ? options.Deserialize<ToolEnvelopePlanOptions>(OptionsFormat)
                : null);

    private static string Text(JsonElement element, string property) =>
        element.GetProperty(property).GetString()!;

    private static JsonElement Load(string file)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(
            RepositoryDocumentationTests.RepositoryRoot(),
            "LlamaSharp.ToolCallEnvelopes.Tests",
            "Contracts",
            file)));
        return document.RootElement.Clone();
    }
}
