using System.Text.Json;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class PromptTextTests
{
    [Test]
    public void ANumberOutsideAString_StaysAndTheSameDigitsInsideOneAreEscaped()
    {
        var system = SystemMessage(
            "Takes numbers.",
            """
            {
              "type": "object",
              "properties": {
                "n": { "type": "integer", "minimum": 1234 },
                "s": { "type": "string", "enum": ["1234"] }
              },
              "additionalProperties": false
            }
            """,
            "23");

        system.Should().Contain("min 1234").And.Contain("\"1\\u003234\"");
    }

    [Test]
    public void ABracketInAPropertyName_IsEscapedAndThePathKeepsItsOwn()
    {
        var system = SystemMessage(
            "Takes a list.",
            """
            {
              "type": "object",
              "properties": {
                "a[b]": {
                  "type": "array",
                  "items": {
                    "type": "object",
                    "properties": { "c": { "type": "string" } },
                    "additionalProperties": false
                  }
                }
              },
              "additionalProperties": false
            }
            """,
            "[");

        system.Should().Contain("arg $[\"a\\u005Bb]\"]: array of object")
            .And.Contain("item $[\"a\\u005Bb]\"][]: object")
            .And.Contain("arg $[\"a\\u005Bb]\"][][\"c\"]: string");
    }

    [Test]
    public void TheCallersTextAndTheFixedWords_StayAsWrittenAndADescriptionIsEscaped()
    {
        var system = SystemMessage(
            "Follow the Policy in TOOLS_DATA.",
            "{\"type\":\"object\",\"properties\":{},\"additionalProperties\":false}",
            "Policy",
            "TOOLS_DATA");

        system.Should().StartWith("Policy.\n\nTOOLS_DATA\n")
            .And.Contain("END_TOOLS_DATA")
            .And.Contain("Follow the \\u0050olicy in \\u0054OOLS_DATA.");
    }

    [Test]
    public void AHole_IsWrittenAsTheJsonSerializerWritesIt()
    {
        var text = new string(Enumerable.Range(0, char.MaxValue)
            .Select(code => (char)code)
            .Where(character => !char.IsSurrogate(character))
            .ToArray()) + "\ud83d\ude00";

        ToolMessage.Assistant(text).Content.Should().Be(
            "{\"text\":" + JsonSerializer.Serialize(text) + "}");
    }

    private static string SystemMessage(
        string description,
        string schema,
        params string[] tokens) =>
        ToolEnvelopePlan.Compile(
                [ToolDefinition.Parse("t", description, schema)],
                new ToolEnvelopePlanOptions { SpecialTokens = tokens })
            .CreateTurn("Policy.", [ToolMessage.User("Go.")])
            .Prompt[0].Content;
}
