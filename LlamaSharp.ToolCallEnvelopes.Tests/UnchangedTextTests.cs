using System.Security.Cryptography;
using System.Text;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

// What version 0.2.6 writes for a schema without null, plain ASCII names and values. Compiled
// grammars and saved plans are told apart by these, so they stay byte for byte.
[TestFixture]
public sealed class UnchangedTextTests
{
    private const string Schema =
        """
        {
          "type": "object",
          "properties": {
            "city": { "type": "string", "maxLength": 1, "description": "Where." },
            "unit": { "type": "string", "enum": ["c", "f"] },
            "fixed": { "type": "string", "const": "ok" },
            "flag": { "type": "boolean" },
            "tags": { "type": "array", "items": { "type": "boolean" }, "maxItems": 2 },
            "at": {
              "type": "object",
              "properties": { "on": { "type": "null" } },
              "required": ["on"],
              "additionalProperties": false
            }
          },
          "required": ["city", "unit", "fixed", "tags", "at"],
          "additionalProperties": false
        }
        """;

    private const string SystemMessage =
        """
        Policy.

        TOOLS_DATA
        tool "t": "Does one thing."
        arg $["city"]: string, required, length 0..1; "Where."
        arg $["unit"]: string, required, one of ["c","f"], length 0..2048
        arg $["fixed"]: string, required, exactly "ok", length 0..2048
        arg $["flag"]: boolean, optional
        arg $["tags"]: array of boolean, required, items 0..2
        item $["tags"][]: boolean
        arg $["at"]: object, required
        arg $["at"]["on"]: null, required
        END_TOOLS_DATA


        OUTPUT_CONTRACT
        Return exactly one compact JSON object and no surrounding text.
        Tool request: {"tool_calls":[{"name":"t","arguments":{...}}]}
        Use one listed tool name and only that tool's listed arguments.
        END_OUTPUT_CONTRACT
        """;

    private const string Grammar =
        """
        root ::= tool-request
        t0-schema-1 ::= "\"" ( json-char )? "\""
        t0-schema-2 ::= "\"c\"" | "\"f\""
        t0-schema-3 ::= "\"ok\""
        t0-schema-6 ::= "true" | "false"
        t0-schema-5 ::= "[" gap "]" | "[" gap t0-schema-6 ( ( gap "," gap t0-schema-6 ) )? gap "]"
        t0-schema-8 ::= "null"
        t0-schema-7 ::= "{" gap "\"on\"" gap ":" gap t0-schema-8 gap "}"
        t0-schema-4 ::= "true" | "false"
        t0-schema-0 ::= "{" gap "\"city\"" gap ":" gap t0-schema-1 gap "," gap "\"unit\"" gap ":" gap t0-schema-2 gap "," gap "\"fixed\"" gap ":" gap t0-schema-3 gap "," gap "\"tags\"" gap ":" gap t0-schema-5 gap "," gap "\"at\"" gap ":" gap t0-schema-7 ( gap "," gap "\"flag\"" gap ":" gap t0-schema-4 )? gap "}"
        tool-call-0 ::= "{" gap "\"name\"" gap ":" gap "\"t\"" gap "," gap "\"arguments\"" gap ":" gap t0-schema-0 gap "}"
        tool-call ::= tool-call-0
        tool-request ::= "{" gap "\"tool_calls\"" gap ":" gap "[" gap tool-call gap "]" gap "}"
        json-char ::= [^"\\\x00-\x1F] | "\\" ( "\"" | "\\" | "/" | "b" | "f" | "n" | "r" | "t" ) | unicode-bmp | unicode-pair
        unicode-bmp ::= "\\" "u" ( [0-9a-cA-C] hex hex hex | [dD] [0-7] hex hex | [e-fE-F] hex hex hex )
        unicode-pair ::= "\\" "u" [dD] [89aAbB] hex hex "\\" "u" [dD] [c-fC-F] hex hex
        hex ::= [0-9a-fA-F]
        gap ::= [ \t]?

        """;

    // The text the catalog fingerprint is the SHA-256 of.
    private const string Catalog =
        """
        {"allow_refusal":false,"max_calls_per_turn":1,"limits":{"MaxCatalogPromptCharacters":4096,"MaxDiagnosticPreviewCharacters":512,"MaxEnumTextCharacters":4096,"MaxEnumValues":64,"MaxEnvelopeCharacters":65536,"MaxFinalTextCharacters":8192,"MaxGeneratedArrayItems":32,"MaxGeneratedNumberCharacters":128,"MaxGeneratedStringCharacters":2048,"MaxParameterDescriptionCharacters":512,"MaxPropertiesPerObject":32,"MaxRefusalCharacters":1024,"MaxSchemaDepth":8,"MaxSchemaRules":256,"MaxToolDescriptionCharacters":512,"MaxToolResultCharacters":32768,"MaxToolSchemaCharacters":32768,"MaxTools":16},"tools":[{"name":"t","description":"Does one thing.","parameters":{"additionalProperties":false,"properties":{"at":{"additionalProperties":false,"properties":{"on":{"type":"null"}},"required":["on"],"type":"object"},"city":{"description":"Where.","maxLength":1,"type":"string"},"fixed":{"const":"ok","type":"string"},"flag":{"type":"boolean"},"tags":{"items":{"type":"boolean"},"maxItems":2,"type":"array"},"unit":{"enum":["c","f"],"type":"string"}},"required":["city","unit","fixed","tags","at"],"type":"object"}}]}
        """;

    [Test]
    public void ASchemaWithoutNull_KeepsItsPromptGrammarFingerprintAndCacheKey()
    {
        var plan = TestCatalog.Plan(tools: [ToolDefinition.Parse("t", "Does one thing.", Schema)]);

        var turn = plan.CreateTurn("Policy.", [ToolMessage.User("Go.")], ToolChoice.Required);

        var fingerprint = Hash(Catalog);
        turn.Prompt[0].Content.Should().Be(Unix(SystemMessage));
        turn.Grammar.Should().Be(Unix(Grammar));
        plan.Metrics.CatalogFingerprint.Should().Be(fingerprint);
        turn.GrammarCacheKey.Should().Be(Hash($"{fingerprint}|Required"));
    }

    private static string Hash(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    // A checkout may give this file Windows line ends; the library writes Unix ones.
    private static string Unix(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);
}
