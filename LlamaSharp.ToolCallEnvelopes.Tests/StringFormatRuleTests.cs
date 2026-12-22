using System.Text.RegularExpressions;
using FluentAssertions;
using static LlamaSharp.ToolCallEnvelopes.Tests.SafetyTestSupport;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class StringFormatRuleTests
{
    [SetUp]
    public void ResetCache() => LlamaSharpJsonSchemaConverter.ResetCache();

    [TestCase("email")]
    [TestCase("time")]
    [TestCase("ipv4")]
    [TestCase("uri")]
    [TestCase("hostname")]
    public void Fragment_EveryHelperThatIsUsedIsDefined(string format)
    {
        var schema = Json(
            """{"type":"object","properties":{"a":{"type":"string","format":"F"},"b":{"type":"string","format":"F"}}}"""
                .Replace("F", format, StringComparison.Ordinal));

        foreach (var prefix in new[] { "t0-", "t1-", "" })
        {
            LlamaSharpJsonSchemaConverter.TryConvertFragment(schema, prefix, out _, out var body, out var unsupported)
                .Should().BeTrue();
            unsupported.Should().BeEmpty();
            AssertDefined(body);
        }
    }

    [Test]
    public void ToolGrammar_TwoToolsWithTheSameFormat_DefineTheirOwnHelpers()
    {
        const string schema = """{"type":"object","properties":{"a":{"type":"string","format":"email"}}}""";

        var grammar = LlamaSharpToolGrammar.Build(
            ToolChoice.Auto, true, [Tool(schema, "one"), Tool(schema, "two")], strict: true);

        grammar.Should().Contain("t0-fmt-email-local ::=").And.Contain("t1-fmt-email-local ::=");
        AssertDefined(grammar);
    }

    private static void AssertDefined(string grammar)
    {
        var defined = Regex.Matches(grammar, @"(?m)^([A-Za-z0-9-]+) +::=")
            .Select(match => match.Groups[1].Value)
            .ToHashSet(StringComparer.Ordinal);
        var used = Regex.Matches(grammar, @"[A-Za-z0-9-]*fmt-[a-z0-9-]+")
            .Select(match => match.Value);

        used.Should().OnlyContain(name => defined.Contains(name));
    }
}
