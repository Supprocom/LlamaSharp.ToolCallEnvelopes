using System.Text;
using LLama;
using LLama.Common;
using LLama.Native;
using LLama.Sampling;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

// The models run side by side and share the processors: the threads of a single model wait for
// each other at every step, which took longer than one thread on a busy machine.
[TestFixtureSource(nameof(EveryModel))]
[Category("NativeModel")]
[Parallelizable(ParallelScope.Self)]
public sealed class NativeModelInferenceTests(string modelFile)
{
    private LLamaWeights _weights = null!;
    private ModelParams _modelParameters = null!;
    private List<string> _specialTokens = [];

    public static IEnumerable<TestFixtureData> EveryModel =>
        NativeModelFiles.Names.Select(name =>
            new TestFixtureData(name).SetArgDisplayNames(Path.GetFileNameWithoutExtension(name)));

    public static IEnumerable<TestCaseData> EveryPolicyAndRefusalSetting
    {
        get
        {
            foreach (var allowRefusal in new[] { false, true })
            {
                yield return Case(ToolChoice.Auto, allowRefusal);
                yield return Case(ToolChoice.None, allowRefusal);
                yield return Case(ToolChoice.Required, allowRefusal);
                yield return Case(ToolChoice.Named("echo"), allowRefusal);
            }
        }
    }

    [OneTimeSetUp]
    public void LoadModel()
    {
        var path = NativeModelFiles.Require(modelFile);
        var threads = Math.Max(1, Environment.ProcessorCount / NativeModelFiles.Names.Length);

        _modelParameters = new ModelParams(path)
        {
            ContextSize = 1_024,
            BatchSize = 128,
            GpuLayerCount = 0,
            Threads = threads,
            BatchThreads = threads,
        };
        _weights = LLamaWeights.LoadFromFile(_modelParameters);
        _specialTokens = ReadSpecialTokens();
    }

    [OneTimeTearDown]
    public void DisposeModel() => _weights?.Dispose();

    // A test's own name does not carry the fixture's model; its output does.
    [SetUp]
    public void NameTheModel() => TestContext.Out.WriteLine($"Model: {modelFile}");

    [TestCaseSource(nameof(EveryPolicyAndRefusalSetting))]
    public async Task EveryPolicyAndRefusalSetting_GeneratesAnEnvelopeAcceptedByItsTurn(
        ToolChoice choice,
        bool allowRefusal)
    {
        var limits = ToolEnvelopeLimits.Constrained with
        {
            MaxEnvelopeCharacters = 512,
            MaxFinalTextCharacters = 64,
            MaxRefusalCharacters = 64,
            MaxGeneratedStringCharacters = 32,
        };
        var plan = ToolEnvelopePlan.Compile(
            [EchoTool(), LookupTool()],
            new ToolEnvelopePlanOptions
            {
                AllowRefusal = allowRefusal,
                Limits = limits,
                SpecialTokens = _specialTokens,
            });
        var turn = plan.CreateTurn(
            "Return the shortest useful response allowed by OUTPUT_CONTRACT.",
            [ToolMessage.User(RequestFor(choice))],
            choice);
        var output = await InferAsync(turn);

        var outcome = turn.Parse(output);
        output.Should().EndWith("}", "no text follows the reply");
        switch (choice.Kind)
        {
            case ToolChoiceKind.None:
                outcome.Should().BeAssignableTo<ToolEnvelopeOutcome.Final>();
                break;
            case ToolChoiceKind.Required:
                outcome.Should().BeOfType<ToolEnvelopeOutcome.ToolRequest>();
                break;
            case ToolChoiceKind.Named:
                outcome.Should().BeOfType<ToolEnvelopeOutcome.ToolRequest>()
                    .Which.Calls.Should().OnlyContain(call => call.Name == choice.ToolName);
                break;
            case ToolChoiceKind.Auto:
                outcome.Should().BeAssignableTo<ToolEnvelopeOutcome>();
                break;
            default:
                throw new ArgumentOutOfRangeException(
                    nameof(choice),
                    choice,
                    "The native policy matrix has no assertion for this ToolChoiceKind. Add the "
                    + "new policy's legal outcome before running release validation.");
        }
    }

    [Test]
    public void AToolResultHoldingEverySpecialToken_TokenisesToNoSpecialToken()
    {
        var content = string.Concat(_specialTokens);
        SpecialTokensIn(content).Should().NotBeEmpty();
        var plan = ToolEnvelopePlan.Compile(
            [EchoTool()],
            new ToolEnvelopePlanOptions
            {
                Limits = ToolEnvelopeLimits.Constrained with
                {
                    MaxToolResultCharacters = content.Length,
                },
                SpecialTokens = _specialTokens,
            });
        var call = plan.CreateCall(0, "echo", TestCatalog.Json("{\"value\":\"ok\"}"));

        var turn = plan.CreateTurn(
            "Policy.",
            [
                ToolMessage.User("Request."),
                ToolMessage.AssistantCalls([call]),
                ToolMessage.ToolResult(call, content),
            ]);

        SpecialTokensIn(turn.Prompt[^1].Content).Should().BeEmpty();
    }

    // The example in docs/llamasharp-adapter.md, line by line; RepositoryDocumentationTests
    // compares the two.
    [Test]
    public void TheDocumentedExample_ReadsEverySpecialToken()
    {
        var weights = _weights;
        ToolDefinition[] tools = [EchoTool()];

        const LLamaTokenAttr special =
            LLamaTokenAttr.Control | LLamaTokenAttr.UserDefined | LLamaTokenAttr.Unknown;
        var vocabulary = weights.Vocab;
        var tokens = new List<string>();
        for (var index = 0; index < vocabulary.Count; index++)
        {
            LLamaToken token = index;
            if ((token.GetAttributes(vocabulary) & special) != 0
                && vocabulary.LLamaTokenToString(token, true) is { } text
                && !string.IsNullOrWhiteSpace(text))
            {
                tokens.Add(text);
            }
        }

        var plan = ToolEnvelopePlan.Compile(
            tools,
            new ToolEnvelopePlanOptions { SpecialTokens = tokens });

        tokens.Should().NotBeEmpty().And.Equal(_specialTokens);
        plan.Options.SpecialTokens.Should().Equal(tokens);
    }

    private List<string> ReadSpecialTokens()
    {
        var texts = new List<string>();
        for (var index = 0; index < _weights.Vocab.Count; index++)
        {
            if (MarkerText(index) is { } text)
                texts.Add(text);
        }

        return texts;
    }

    // The text of a token of a kind llama.cpp looks for inside ordinary text. Some vocabularies
    // list runs of spaces and line breaks, which are no marker.
    private string? MarkerText(LLamaToken token)
    {
        const LLamaTokenAttr special =
            LLamaTokenAttr.Control | LLamaTokenAttr.UserDefined | LLamaTokenAttr.Unknown;
        var vocabulary = _weights.Vocab;
        if ((token.GetAttributes(vocabulary) & special) == 0)
            return null;

        var text = vocabulary.LLamaTokenToString(token, true);
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private LLamaToken[] SpecialTokensIn(string text) =>
        _weights.Tokenize(text, false, true, Encoding.UTF8)
            .Where(token => MarkerText(token) is not null)
            .ToArray();

    private async Task<string> InferAsync(ToolEnvelopeTurn turn)
    {
        // InteractiveExecutor turns the end token into a line break and writes on.
        var executor = new StatelessExecutor(_weights, _modelParameters);
        var inference = new InferenceParams
        {
            MaxTokens = 128,
            SamplingPipeline = new DefaultSamplingPipeline
            {
                Grammar = new Grammar(turn.Grammar, "root"),
                Temperature = 0.1f,
                TopP = 0.9f,
                Seed = 42,
            },
        };
        var output = new StringBuilder();
        await foreach (var fragment in executor.InferAsync(
                           ApplyNativeTemplate(turn.Prompt),
                           inference))
        {
            output.Append(fragment);
        }

        return output.ToString();
    }

    private string ApplyNativeTemplate(IReadOnlyList<ToolMessage> messages)
    {
        var template = new LLamaTemplate(_weights, strict: true)
        {
            AddAssistant = true,
        };
        foreach (var message in messages)
            template.Add(Role(message.Role), message.Content);
        return Encoding.UTF8.GetString(template.Apply());
    }

    private static string Role(ToolMessageRole role) => role switch
    {
        ToolMessageRole.System => "system",
        ToolMessageRole.User => "user",
        ToolMessageRole.Assistant => "assistant",
        ToolMessageRole.Tool => "tool",
        _ => throw new ArgumentOutOfRangeException(
            nameof(role),
            role,
            "The native integration adapter cannot map this ToolMessageRole. Update the test "
            + "adapter and its release assertions before accepting a new public role."),
    };

    private static string RequestFor(ToolChoice choice) => choice.Kind switch
    {
        ToolChoiceKind.None => "Reply with OK.",
        ToolChoiceKind.Required => "Use one tool with its fixed valid value.",
        ToolChoiceKind.Named => "Call echo with its fixed valid value.",
        _ => "Reply with OK or use one suitable tool.",
    };

    private static ToolDefinition EchoTool() => ToolDefinition.Parse(
        "echo",
        "Returns the supplied fixed test value.",
        FixedValueSchema);

    private static ToolDefinition LookupTool() => ToolDefinition.Parse(
        "lookup",
        "Looks up the supplied fixed test value.",
        FixedValueSchema);

    private static TestCaseData Case(ToolChoice choice, bool allowRefusal) =>
        new TestCaseData(choice, allowRefusal).SetName(
            $"Native_inference_{choice.ToString().Replace('(', '_').Replace(")", string.Empty)}_"
            + $"refusal_{allowRefusal}");

    private const string FixedValueSchema =
        "{\"type\":\"object\",\"properties\":{\"value\":{\"type\":\"string\","
        + "\"const\":\"ok\"}},\"required\":[\"value\"],\"additionalProperties\":false}";
}

// Apart from the model fixture, so that checking the matrix loads no model.
[TestFixture]
[Category("NativeModel")]
public sealed class NativeModelInferenceMatrixTests
{
    [Test]
    public void NativeInferenceMatrix_CoversEveryPolicyAndRefusalCombinationExactlyOnce()
    {
        var cases = NativeModelInferenceTests.EveryPolicyAndRefusalSetting.ToArray();

        cases.Should().HaveCount(8);
        cases.Select(test => test.TestName).Should().OnlyHaveUniqueItems();
    }

    [Test]
    public void NativeInferenceMatrix_CoversEveryModelExactlyOnce()
    {
        var models = NativeModelInferenceTests.EveryModel.ToArray();

        models.Should().HaveCount(4);
        models.Select(model => model.Arguments[0]).Should().OnlyHaveUniqueItems();
    }
}
