namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class SystemLineEndTests
{
    [Test]
    public void PromptsAndGrammars_HoldNoCarriageReturn()
    {
        var plan = TestCatalog.Plan(
            allowRefusal: true,
            maxCalls: 2,
            tools: [TestCatalog.Weather(), TestCatalog.Search()]);

        foreach (var choice in new[]
                 {
                     ToolChoice.Auto,
                     ToolChoice.None,
                     ToolChoice.Required,
                     ToolChoice.Named("search"),
                 })
        {
            var turn = plan.CreateTurn("Policy.", [ToolMessage.User("Request.")], choice);

            turn.Prompt[0].Content.Should().NotContain("\r", choice.ToString());
            turn.Grammar.Should().NotContain("\r", choice.ToString());
        }
    }

    // Text written with the system's line end would differ on Windows, and so would the catalog
    // length held against MaxCatalogPromptCharacters.
    [Test]
    public void TheLibrary_NeverWritesTheSystemLineEnd()
    {
        var library = Path.Combine(
            RepositoryDocumentationTests.RepositoryRoot(),
            "LlamaSharp.ToolCallEnvelopes");
        var sources = Directory
            .EnumerateFiles(library, "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains(
                $"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}",
                StringComparison.Ordinal))
            .ToArray();

        sources.Should().NotBeEmpty();
        foreach (var path in sources)
        {
            File.ReadAllText(path).Should().NotContain("AppendLine", path)
                .And.NotContain("Environment.NewLine", path);
        }
    }
}
