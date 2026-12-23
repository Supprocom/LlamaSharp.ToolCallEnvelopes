using System.Text;
using System.Text.Json;

namespace LlamaSharp.ToolCallEnvelopes.Internal;

internal static class SemanticPromptBuilder
{
    // Null when the text passed the limit before it was complete. Shared definitions multiply,
    // so a small schema can describe far more text than would fit in memory.
    internal static string? BuildCatalog(IReadOnlyList<CompiledTool> tools, int limit)
    {
        if (tools.Count == 0)
            return string.Empty;

        var output = new StringBuilder("TOOLS_DATA\n");
        foreach (var tool in tools)
        {
            output.Append("tool ")
                .Append(CanonicalJson.SerializeString(tool.Definition.Name))
                .Append(": ")
                .Append(CanonicalJson.SerializeString(tool.Definition.Description))
                .Append('\n');
            AppendProperties(output, tool.Arguments, path: "$", ancestorsRequired: true, limit);
            if (output.Length > limit)
                return null;
        }

        return output.Append("END_TOOLS_DATA").ToString();
    }

    internal static string BuildOutputContract(
        ToolChoice choice,
        IReadOnlyList<CompiledTool> tools,
        ToolEnvelopePlanOptions options)
    {
        var allowsAssistant = choice.Kind is ToolChoiceKind.Auto or ToolChoiceKind.None;
        var allowsTools =
            (choice.Kind is ToolChoiceKind.Auto or ToolChoiceKind.Required or ToolChoiceKind.Named)
            && tools.Count > 0;
        var output = new StringBuilder()
            .Append("OUTPUT_CONTRACT\n")
            .Append("Return exactly one compact JSON object and no surrounding text.\n");

        if (allowsAssistant)
            output.Append("Final answer: {\"text\":\"...\"}\n");

        if (allowsTools)
        {
            var name = choice.Kind == ToolChoiceKind.Named
                ? choice.RequiredToolName
                : tools[0].Definition.Name;
            output.Append("Tool request: {\"tool_calls\":[{\"name\":")
                .Append(CanonicalJson.SerializeString(name))
                .Append(",\"arguments\":{...}}]}\n");
            output.Append("Use one listed tool name and only that tool's listed arguments.\n");
            if (options.MaxCallsPerTurn > 1)
            {
                output.Append("Use between 1 and ")
                    .Append(options.MaxCallsPerTurn)
                    .Append(" tool calls in one request.\n");
            }
        }

        if (allowsAssistant && options.AllowRefusal)
            output.Append("Refusal: {\"refusal\":\"...\"}\n");

        return output.Append("END_OUTPUT_CONTRACT").ToString();
    }

    internal static string BuildSystemMessage(
        string systemPrompt,
        string catalog,
        string outputContract)
    {
        var output = new StringBuilder(systemPrompt.Trim());
        if (output.Length > 0)
            output.Append("\n\n");
        if (catalog.Length > 0)
            output.Append(catalog).Append("\n\n\n");
        output.Append(outputContract);
        return output.ToString();
    }

    private static void AppendPropertiesOnFreshStack(
        StringBuilder output,
        SchemaNode node,
        string path,
        bool ancestorsRequired,
        int limit) =>
        StackGuard.RunOnFreshStack(
            () => AppendProperties(output, node, path, ancestorsRequired, limit));

    private static void AppendProperties(
        StringBuilder output,
        SchemaNode node,
        string path,
        bool ancestorsRequired,
        int limit)
    {
        if (!StackGuard.HasRoom)
        {
            AppendPropertiesOnFreshStack(output, node, path, ancestorsRequired, limit);
            return;
        }

        if (node.Kind != SchemaKind.Object)
            return;

        foreach (var property in node.Properties)
        {
            if (output.Length > limit)
                return;

            var propertyPath = $"{path}[{CanonicalJson.SerializeString(property.Name)}]";
            var requirement = property.IsRequired
                ? ancestorsRequired ? "required" : "required when its parent is present"
                : "optional";
            AppendNode(output, "arg", propertyPath, property.Schema, requirement);

            var descendantsRequired = ancestorsRequired && property.IsRequired;
            if (property.Schema.Kind == SchemaKind.Array)
            {
                AppendArrayItems(
                    output,
                    property.Schema,
                    $"{propertyPath}[]",
                    descendantsRequired,
                    limit);
            }
            else
            {
                AppendProperties(
                    output,
                    property.Schema,
                    propertyPath,
                    descendantsRequired,
                    limit);
            }
        }
    }

    private static void AppendArrayItems(
        StringBuilder output,
        SchemaNode array,
        string itemPath,
        bool ancestorsRequired,
        int limit)
    {
        var item = array.ItemSchema;
        AppendNode(output, "item", itemPath, item, requirement: null);
        if (output.Length > limit)
            return;

        if (item.Kind == SchemaKind.Array)
        {
            AppendArrayItems(output, item, $"{itemPath}[]", ancestorsRequired, limit);
        }
        else
        {
            AppendProperties(output, item, itemPath, ancestorsRequired, limit);
        }
    }

    private static void AppendNode(
        StringBuilder output,
        string label,
        string path,
        SchemaNode node,
        string? requirement)
    {
        output.Append(label).Append(' ')
            .Append(path)
            .Append(": ")
            .Append(NodeKind(node));

        if (requirement is not null)
            output.Append(", ").Append(requirement);

        if (node.Constant is { } constant)
            output.Append(", exactly ").Append(CanonicalJson.EscapeForPrompt(constant.GetRawText()));
        else if (node.EnumValues.Count > 0)
        {
            var values = node.EnumValues.Select(
                value => CanonicalJson.EscapeForPrompt(value.GetRawText()));
            output.Append(", one of [").AppendJoin(",", values).Append(']');
        }

        switch (node.Kind)
        {
            case SchemaKind.String:
                output.Append(", length ")
                    .Append(node.MinimumLength)
                    .Append("..")
                    .Append(node.MaximumLength);
                break;
            case SchemaKind.Array:
                output.Append(", items ")
                    .Append(node.MinimumItems)
                    .Append("..")
                    .Append(node.MaximumItems);
                break;
            case SchemaKind.Integer:
            case SchemaKind.Number:
                if (node.MinimumText is not null)
                    output.Append(", min ").Append(node.MinimumText);
                if (node.MaximumText is not null)
                    output.Append(", max ").Append(node.MaximumText);
                break;
        }

        if (!string.IsNullOrWhiteSpace(node.Description))
            output.Append("; ").Append(CanonicalJson.SerializeString(node.Description));
        output.Append('\n');
    }

    // A loop, so that describing arrays nested n deep does not copy the inner text n times.
    private static string NodeKind(SchemaNode node)
    {
        var arrays = 0;
        while (node.Kind == SchemaKind.Array && node.Items is { } items)
        {
            arrays++;
            node = items;
        }

        return new StringBuilder()
            .Insert(0, "array of ", arrays)
            .Append(SchemaKinds.JsonName(node.Kind))
            .ToString();
    }
}
