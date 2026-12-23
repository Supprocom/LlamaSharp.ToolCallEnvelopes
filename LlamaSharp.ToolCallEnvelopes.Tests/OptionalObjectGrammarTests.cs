namespace LlamaSharp.ToolCallEnvelopes.Tests;

// An object whose properties are all optional.
[TestFixture]
public sealed class OptionalObjectGrammarTests
{
    [Test]
    public void TheGrammar_GrowsWithTheNumberOfProperties()
    {
        var smaller = Turn(200).Grammar.Length;
        var larger = Turn(400).Grammar.Length;

        larger.Should().BeLessThan(smaller * 5 / 2);
    }

    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    [TestCase(4)]
    public void TheGrammar_AcceptsEverySubsetInOrderAndNothingElse(int count)
    {
        var grammar = Turn(count).Grammar;
        var sequences = new List<int[]> { Array.Empty<int>() };
        for (var length = 1; length <= count; length++)
        {
            sequences.AddRange(sequences
                .Where(sequence => sequence.Length == length - 1)
                .SelectMany(sequence => Enumerable.Range(0, count).Select(next => sequence.Append(next).ToArray()))
                .ToArray());
        }

        foreach (var sequence in sequences)
        {
            var inOrder = sequence.Zip(sequence.Skip(1)).All(pair => pair.First < pair.Second);

            Accepts(grammar, sequence).Should().Be(inOrder, string.Join(",", sequence));
        }
    }

    // Enough properties for runs inside runs.
    [Test]
    public void TheGrammarOfManyProperties_AcceptsEverySubsetInOrderAndNoPairOutOfOrder()
    {
        const int count = 11;
        var grammar = Turn(count).Grammar;

        for (var mask = 0; mask < 1 << count; mask++)
            Accepts(grammar, Enumerable.Range(0, count).Where(index => (mask & (1 << index)) != 0).ToArray())
                .Should().BeTrue($"subset {mask}");

        for (var first = 0; first < count; first++)
        {
            for (var second = 0; second < count; second++)
                Accepts(grammar, [first, second]).Should().Be(first < second, $"{first} then {second}");
        }
    }

    private static bool Accepts(string grammar, int[] sequence)
    {
        var arguments = "{" + string.Join(",", sequence.Select(index => $"\"p{index}\":null")) + "}";
        return GrammarMatcher.Matches(grammar, "root", $"{{\"tool_calls\":[{{\"name\":\"t\",\"arguments\":{arguments}}}]}}");
    }

    private static ToolEnvelopeTurn Turn(int count)
    {
        var properties = string.Join(",", Enumerable.Range(0, count).Select(index => $"\"p{index}\":{{\"type\":\"null\"}}"));
        var schema = $"{{\"type\":\"object\",\"properties\":{{{properties}}},\"additionalProperties\":false}}";
        var limits = ToolEnvelopeLimits.Constrained with
        {
            MaxPropertiesPerObject = count,
            MaxSchemaRules = count + 1,
            MaxCatalogPromptCharacters = 100_000,
        };
        return TestCatalog.Turn(ToolChoice.Required, limits: limits, tools: [ToolDefinition.Parse("t", "d", schema)]);
    }
}
