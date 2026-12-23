namespace LlamaSharp.ToolCallEnvelopes.Internal;

internal sealed record CompiledTurnVariant(
    ToolChoice Choice,
    IReadOnlyList<CompiledTool> Tools,
    PromptText Catalog,
    PromptText OutputContract,
    string Grammar,
    string GrammarCacheKey);
