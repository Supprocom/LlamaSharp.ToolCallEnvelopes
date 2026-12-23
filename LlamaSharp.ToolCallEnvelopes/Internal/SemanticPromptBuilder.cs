using System.Diagnostics;

namespace LlamaSharp.ToolCallEnvelopes.Internal;

internal static class SemanticPromptBuilder
{
    // Null when the text passed the limit before it was complete. Shared definitions multiply,
    // so a small schema can describe far more text than would fit in memory.
    internal static PromptText? BuildCatalog(IReadOnlyList<CompiledTool> tools, int limit)
    {
        var output = new PromptText.Writer();
        if (tools.Count == 0)
            return output.Finish();

        output.Write($"TOOLS_DATA\n");
        var path = new SchemaPath();
        foreach (var tool in tools)
        {
            output.Write($"tool {tool.Definition.Name}: {tool.Definition.Description}\n");
            AppendProperties(output, tool.Arguments, path, ancestorsRequired: true, limit);
            if (output.Length > limit)
                return null;
        }

        output.Write($"END_TOOLS_DATA");
        return output.Finish();
    }

    internal static PromptText BuildOutputContract(
        ToolChoice choice,
        IReadOnlyList<CompiledTool> tools,
        ToolEnvelopePlanOptions options)
    {
        var allowsAssistant = choice.Kind is ToolChoiceKind.Auto or ToolChoiceKind.None;
        var allowsTools = tools.Count > 0;
        var output = new PromptText.Writer();
        output.Write(
            $"OUTPUT_CONTRACT\nReturn exactly one compact JSON object and no surrounding text.\n");

        if (allowsAssistant)
            output.Write($"Final answer: {{\"text\":\"...\"}}\n");

        if (allowsTools)
        {
            var name = choice.Kind == ToolChoiceKind.Named
                ? choice.RequiredToolName
                : tools[0].Definition.Name;
            output.Write(
                $"Tool request: {{\"tool_calls\":[{{\"name\":{name},\"arguments\":{{...}}}}]}}\n");
            output.Write($"Use one listed tool name and only that tool's listed arguments.\n");
            // UGG override: UGG7001
            // Why: the sentence about several calls is needed only when a turn may hold more than one.
            if (options.MaxCallsPerTurn > 1)
            {
                output.Write(
                    $"Use between 1 and {options.MaxCallsPerTurn} tool calls in one request.\n");
            }
        }

        if (allowsAssistant && options.AllowRefusal)
            output.Write($"Refusal: {{\"refusal\":\"...\"}}\n");

        output.Write($"END_OUTPUT_CONTRACT");
        return output.Finish();
    }

    internal static PromptText BuildSystemMessage(
        string systemPrompt,
        PromptText catalog,
        PromptText outputContract)
    {
        var output = new PromptText.Writer();
        output.Write($"{new CallerText(systemPrompt.Trim())}");
        if (output.Length > 0)
            output.Write($"\n\n");
        if (!catalog.IsEmpty)
            output.Write($"{catalog}\n\n\n");
        output.Write($"{outputContract}");
        return output.Finish();
    }

    private static void AppendPropertiesOnFreshStack(
        PromptText.Writer output,
        SchemaNode node,
        SchemaPath path,
        bool ancestorsRequired,
        int limit) =>
        StackGuard.RunOnFreshStack(
            () => AppendProperties(output, node, path, ancestorsRequired, limit));

    private static void AppendProperties(
        PromptText.Writer output,
        SchemaNode node,
        SchemaPath path,
        bool ancestorsRequired,
        int limit)
    {
        if (!StackGuard.HasRoom)
        {
            AppendPropertiesOnFreshStack(output, node, path, ancestorsRequired, limit);
            return;
        }

        // UGG override: UGG3105
        // Why: only an object has properties to list.
        if (node.Kind != SchemaKind.Object)
            return;

        foreach (var property in node.Properties)
        {
            if (output.Length > limit)
                return;

            path.Push(property.Name);
            output.Write($"arg {path}: ");
            AppendKind(output, property.Schema);
            if (!property.IsRequired)
                output.Write($", optional");
            else if (ancestorsRequired)
                output.Write($", required");
            else
                output.Write($", required when its parent is present");
            AppendConstraints(output, property.Schema);

            // Inside a value that may be null, nothing is required in every reply.
            var descendantsRequired =
                ancestorsRequired && property.IsRequired && !property.Schema.AllowsNull;
            if (property.Schema.Kind == SchemaKind.Array)
                AppendArrayItems(output, property.Schema, path, descendantsRequired, limit);
            else
                AppendProperties(output, property.Schema, path, descendantsRequired, limit);
            path.Pop();
        }
    }

    private static void AppendArrayItems(
        PromptText.Writer output,
        SchemaNode array,
        SchemaPath path,
        bool ancestorsRequired,
        int limit)
    {
        var item = array.ItemSchema;
        path.Push(null);
        output.Write($"item {path}: ");
        AppendKind(output, item);
        AppendConstraints(output, item);
        if (output.Length <= limit)
        {
            if (item.Kind == SchemaKind.Array)
                AppendArrayItems(output, item, path, ancestorsRequired && !item.AllowsNull, limit);
            else
                AppendProperties(output, item, path, ancestorsRequired && !item.AllowsNull, limit);
        }

        path.Pop();
    }

    // A loop, so that describing arrays nested n deep does not copy the inner text n times.
    private static void AppendKind(PromptText.Writer output, SchemaNode node)
    {
        while (node.Kind == SchemaKind.Array && node.Items is { } items)
        {
            // Before "array", so that it is not read as the items' own "or null".
            if (node.AllowsNull)
                output.Write($"null or ");
            output.Write($"array of ");
            node = items;
        }

        output.Write($"{node.Kind}");
        if (node.AllowsNull)
            output.Write($" or null");
    }

    // The rest of a catalog line, its end included.
    private static void AppendConstraints(PromptText.Writer output, SchemaNode node)
    {
        if (node.Constant is { } constant)
        {
            output.Write($", exactly {new SchemaLiteral(constant.GetRawText())}");
        }
        else if (node.EnumValues.Count > 0)
        {
            output.Write($", one of [");
            for (var index = 0; index < node.EnumValues.Count; index++)
            {
                if (index > 0)
                    output.Write($",");
                output.Write($"{new SchemaLiteral(node.EnumValues[index].GetRawText())}");
            }

            output.Write($"]");
        }

        switch (node.Kind)
        {
            case SchemaKind.String:
                output.Write($", length {node.MinimumLength}..{node.MaximumLength}");
                break;
            case SchemaKind.Array:
                output.Write($", items {node.MinimumItems}..{node.MaximumItems}");
                break;
            case SchemaKind.Integer:
            case SchemaKind.Number:
                if (node.MinimumText is not null)
                    output.Write($", min {new SchemaLiteral(node.MinimumText)}");
                if (node.MaximumText is not null)
                    output.Write($", max {new SchemaLiteral(node.MaximumText)}");
                break;
            case SchemaKind.Object:
            case SchemaKind.Boolean:
            case SchemaKind.Null:
                break;
            default:
                throw new UnreachableException($"Schema kind '{node.Kind}' has no catalog text.");
        }

        if (!string.IsNullOrWhiteSpace(node.Description))
            output.Write($"; {node.Description}");
        output.Write($"\n");
    }
}
