namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class ToolNameAnchorTests
{
    private const string Schema = """{"type":"object","additionalProperties":false}""";

    [Test]
    public void Parse_RejectsATrailingNewline()
    {
        Action parse = () => ToolDefinition.Parse("abc\n", "Test.", Schema);

        parse.Should().Throw<ArgumentException>().Which.ParamName.Should().Be("name");
    }

    [Test]
    public void Create_RejectsATrailingNewline()
    {
        Action create = () => ToolDefinition.Create("abc\n", "Test.", TestCatalog.Json(Schema));

        create.Should().Throw<ArgumentException>().Which.ParamName.Should().Be("name");
    }

    [Test]
    public void Named_RejectsATrailingNewline()
    {
        Action named = () => ToolChoice.Named("abc\n");

        named.Should().Throw<ArgumentException>().Which.ParamName.Should().Be("toolName");
    }
}
