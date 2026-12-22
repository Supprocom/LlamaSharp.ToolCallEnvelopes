namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class GrammarRuleNameTests
{
    private const string EveryKind =
        """
        {
          "type": "object",
          "properties": {
            "text": { "type": "string", "minLength": 3, "maxLength": 17 },
            "same_text": { "type": "string", "minLength": 3, "maxLength": 17 },
            "whole": { "type": "integer", "minimum": -5, "maximum": 5 },
            "amount": { "type": "number" },
            "flag": { "type": "boolean" },
            "nothing": { "type": "null" },
            "pick": { "type": "string", "enum": ["a", "b"] },
            "fixed": { "type": "integer", "const": 7 },
            "grid": {
              "type": "array",
              "minItems": 1,
              "maxItems": 5,
              "items": {
                "type": "array",
                "minItems": 2,
                "maxItems": 6,
                "items": { "type": "string", "maxLength": 17 }
              }
            },
            "point": {
              "type": "object",
              "properties": { "x": { "type": "number" }, "y": { "type": "integer" } },
              "required": ["x"],
              "additionalProperties": false
            },
            "empty": { "type": "object", "properties": {}, "additionalProperties": false }
          },
          "required": ["text", "grid"],
          "additionalProperties": false
        }
        """;

    [Test]
    public void EveryRuleName_IsDefinedOnce()
    {
        ToolDefinition[] tools =
        [
            ToolDefinition.Parse("every_kind", "Holds every schema kind.", EveryKind),
            ToolDefinition.Parse("every_kind_again", "Holds every schema kind.", EveryKind),
            TestCatalog.Weather(),
            TestCatalog.Search(),
        ];
        var plan = TestCatalog.Plan(allowRefusal: true, maxCalls: 4, tools: tools);
        var choices = new[] { ToolChoice.Auto, ToolChoice.None, ToolChoice.Required }
            .Concat(tools.Select(tool => ToolChoice.Named(tool.Name)));

        foreach (var choice in choices)
        {
            var turn = plan.CreateTurn("Go.", [ToolMessage.User("Go.")], choice);

            turn.Grammar
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line[..line.IndexOf(" ::= ", StringComparison.Ordinal)])
                .Should().OnlyHaveUniqueItems($"the choice is {choice}");
        }
    }
}
