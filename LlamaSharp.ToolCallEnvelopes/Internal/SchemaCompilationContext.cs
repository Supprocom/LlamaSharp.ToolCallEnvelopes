namespace LlamaSharp.ToolCallEnvelopes.Internal;

internal sealed class SchemaCompilationContext
{
    private readonly List<ToolEnvelopePlanDiagnostic> _diagnostics;
    private readonly HashSet<DiagnosticIdentity> _seenDiagnostics = [];
    private long _listedPointerCharacters;
    private bool _leftOut;

    internal SchemaCompilationContext(
        ToolDefinition tool,
        ToolEnvelopeLimits limits,
        List<ToolEnvelopePlanDiagnostic> diagnostics)
    {
        Tool = tool;
        Limits = limits;
        _diagnostics = diagnostics;
    }

    internal ToolDefinition Tool { get; }
    internal ToolEnvelopeLimits Limits { get; }
    internal int DiagnosticCount => _diagnostics.Count;

    internal void Add(
        ToolEnvelopePlanDiagnosticCode code,
        string message,
        string pointer)
    {
        var identity = new DiagnosticIdentity(code, message, pointer);
        // A long name is part of every pointer below it, so the listing stops once the pointers
        // outgrow what a whole schema may hold.
        if (_listedPointerCharacters > Limits.MaxToolSchemaCharacters)
        {
            if (!_leftOut && !_seenDiagnostics.Contains(identity))
                AddLeftOutNotice();
            return;
        }

        if (_seenDiagnostics.Add(identity))
        {
            _diagnostics.Add(new ToolEnvelopePlanDiagnostic(code, message, pointer, Tool.Name));
            _listedPointerCharacters += pointer.Length;
        }
    }

    // For a problem in one keyword of the node at the pointer.
    internal void Add(
        ToolEnvelopePlanDiagnosticCode code,
        string message,
        string pointer,
        string keyword) =>
        Add(code, message, JsonPointers.Property(pointer, keyword));

    private void AddLeftOutNotice()
    {
        _leftOut = true;
        _diagnostics.Add(new ToolEnvelopePlanDiagnostic(
            ToolEnvelopePlanDiagnosticCode.InvalidSchema,
            "More problems were found in this schema and are not listed. Fix the listed ones and "
            + "compile the plan again.",
            string.Empty,
            Tool.Name));
    }

    private readonly record struct DiagnosticIdentity(
        ToolEnvelopePlanDiagnosticCode Code,
        string Message,
        string Pointer);
}
