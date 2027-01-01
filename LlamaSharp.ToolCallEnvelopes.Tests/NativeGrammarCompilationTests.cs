using System.Text;
using LLama;
using LLama.Common;
using LLama.Native;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
[Category("NativeModel")]
[NonParallelizable]
public sealed class NativeGrammarCompilationTests
{
    private LLamaWeights _weights = null!;

    public static IEnumerable<TestCaseData> EveryLegalPolicyGrammar =>
        from toolCount in new[] { 0, 1, 2 }
        from allowRefusal in new[] { false, true }
        from maxCalls in new[] { 1, 3 }
        from choice in LegalChoices(toolCount)
        select new TestCaseData(toolCount, allowRefusal, maxCalls, choice);

    [OneTimeSetUp]
    public void LoadVocabulary()
    {
        // Grammar compilation needs only a vocabulary, so one model serves.
        var path = NativeModelFiles.Require(NativeModelFiles.Names[0]);

        _weights = LLamaWeights.LoadFromFile(new ModelParams(path)
        {
            GpuLayerCount = 0,
            VocabOnly = true,
        });
    }

    [OneTimeTearDown]
    public void DisposeVocabulary() => _weights?.Dispose();

    [TestCaseSource(nameof(EveryLegalPolicyGrammar))]
    public void EveryLegalPolicyGrammar_CompilesInLlamaCppAgainstARealVocabulary(
        int toolCount,
        bool allowRefusal,
        int maxCalls,
        ToolChoice choice)
    {
        var plan = TestCatalog.Plan(
            allowRefusal: allowRefusal,
            maxCalls: maxCalls,
            tools: Tools(toolCount));
        var turn = plan.CreateTurn("Policy.", [], choice);
        AssertLoads(turn.Grammar);
    }

    [Test]
    public void SpellingChoicesAndNull_CompileInLlamaCpp()
    {
        const string schema =
            """
            {
              "type":"object",
              "properties":{
                "\ud83d\ude00 \u010d \"'":{"type":["string","null"]},
                "pick":{"type":["string","null"],"enum":["\u000a\ud83d\ude00",null]},
                "list":{"type":["array","null"],"items":{"type":["integer","null"]}}
              },
              "additionalProperties":false
            }
            """;
        var turn = TestCatalog.Turn(
            ToolChoice.Required,
            tools: [ToolDefinition.Parse("spell", "Compiles.", schema)]);
        AssertLoads(turn.Grammar);
    }

    [TestCase(32)]
    [TestCase(1000)]
    public void ObjectOfOptionalProperties_LoadsInLlamaCppAndAcceptsAReply(int count)
    {
        var properties = string.Join(",", Enumerable.Range(0, count).Select(index => $"\"p{index}\":{{\"type\":\"null\"}}"));
        var schema = $"{{\"type\":\"object\",\"properties\":{{{properties}}},\"additionalProperties\":false}}";
        var defaults = ToolEnvelopeLimits.Constrained;
        var limits = count <= defaults.MaxPropertiesPerObject
            ? defaults
            : defaults with
            {
                MaxPropertiesPerObject = count,
                MaxSchemaRules = count + 1,
                MaxCatalogPromptCharacters = 100_000,
            };
        var turn = TestCatalog.Turn(
            ToolChoice.Required,
            limits: limits,
            tools: [ToolDefinition.Parse("wide", "Compiles.", schema)]);
        AssertLoads(turn.Grammar);
        var reply = "{\"tool_calls\":[{\"name\":\"wide\",\"arguments\":{\"p1\":null,\"p" + (count - 2) + "\":null}}]}";
        GrammarMatcher.Matches(turn.Grammar, "root", reply).Should().BeTrue();
        LlamaCppAccepts(turn.Grammar, reply).Should().BeTrue();
    }

    [Test]
    public void LargeConfiguredBounds_CompileWithoutNativeRepetitionExpansion()
    {
        const string schema =
            """
            {
              "type":"object",
              "properties":{
                "text":{"type":"string"},
                "items":{"type":"array","items":{"type":"integer"}},
                "score":{"type":"number"}
              },
              "required":["text","items","score"],
              "additionalProperties":false
            }
            """;
        var limits = ToolEnvelopeLimits.Constrained with
        {
            MaxEnvelopeCharacters = 100_000,
            MaxFinalTextCharacters = 8_192,
            MaxRefusalCharacters = 4_096,
            MaxGeneratedStringCharacters = 8_192,
            MaxGeneratedArrayItems = 4_096,
            MaxGeneratedNumberCharacters = 4_096,
        };
        var plan = TestCatalog.Plan(
            allowRefusal: true,
            maxCalls: 4_096,
            limits: limits,
            tools:
            [
                ToolDefinition.Parse(
                    "large_bounds",
                    "Exercises large native grammar bounds.",
                    schema),
            ]);

        foreach (var choice in new[]
                 {
                     ToolChoice.Auto,
                     ToolChoice.None,
                     ToolChoice.Required,
                     ToolChoice.Named("large_bounds"),
                 })
        {
            var turn = plan.CreateTurn("Policy.", [], choice);
            AssertLoads(turn.Grammar, choice.ToString());
            turn.Grammar.Should().NotMatchRegex(
                "\\{[0-9]{4,}(?:,[0-9]*)?\\}",
                choice.ToString());
        }
    }

    [Test]
    public void LineSeparatorsInLiterals_CompileInLlamaCpp(
        [Values("const", "enum")] string keyword,
        [Values('\u2028', '\u2029', '\u0085')] char separator)
    {
        var turn = GrammarLineSeparatorTests.Turn(keyword, $"a{separator}b");
        AssertLoads(turn.Grammar);
    }

    private void AssertLoads(string grammar, string because = "")
    {
        using var chain = SafeLLamaSamplerChainHandle.Create(LLamaSamplerChainParams.Default());

        chain.AddGrammar(_weights.Vocab, grammar, "root");

        chain.Count.Should().Be(1, because);
        chain.GetName(0).Should().Contain("grammar", because);
    }

    // Whether llama.cpp's own grammar sampler takes every token of the text and then the end.
    private bool LlamaCppAccepts(string grammar, string text)
    {
        using var chain = SafeLLamaSamplerChainHandle.Create(LLamaSamplerChainParams.Default());
        chain.AddGrammar(_weights.Vocab, grammar, "root");
        foreach (var token in _weights.Tokenize(text, false, false, Encoding.UTF8))
        {
            if (!Allows(chain, token))
                return false;
            chain.Accept(token);
        }

        return Allows(chain, _weights.Vocab.EOS!.Value);
    }

    private static bool Allows(SafeLLamaSamplerChainHandle chain, LLamaToken token)
    {
        var candidates = new LLamaTokenDataArray(new LLamaTokenData[] { new(token, 0f, 0f) });
        using var pin = LLamaTokenDataArrayNative.Create(candidates, out var native);
        chain.Apply(ref native);
        return !float.IsNegativeInfinity(native.Data[0].Logit);
    }

    private static ToolDefinition[] Tools(int count) => count switch
    {
        0 => [],
        1 => [TestCatalog.Weather()],
        2 => [TestCatalog.Weather(), TestCatalog.Search()],
        _ => throw new ArgumentOutOfRangeException(nameof(count)),
    };

    private static ToolChoice[] LegalChoices(int toolCount) => toolCount switch
    {
        0 => [ToolChoice.Auto, ToolChoice.None],
        1 => [ToolChoice.Auto, ToolChoice.None, ToolChoice.Required, ToolChoice.Named("get_weather")],
        _ =>
        [
            ToolChoice.Auto, ToolChoice.None, ToolChoice.Required,
            ToolChoice.Named("get_weather"), ToolChoice.Named("search"),
        ],
    };
}
