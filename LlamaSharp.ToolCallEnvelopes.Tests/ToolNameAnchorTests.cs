namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class ToolNameAnchorTests
{
    private const string Schema = """{"type":"object","additionalProperties":false}""";

    private static readonly TestCaseData[] Refusals =
    [
        Refusal("Parse", () => ToolDefinition.Parse("abc\n", "Test.", Schema), "name"),
        Refusal("Create", () => ToolDefinition.Create("abc\n", "Test.", TestCatalog.Json(Schema)), "name"),
        Refusal("Named", () => ToolChoice.Named("abc\n"), "toolName"),
    ];

    [TestCaseSource(nameof(Refusals))]
    public void ATrailingNewline_IsRejected(Action refused, string parameter) =>
        refused.Should().Throw<ArgumentException>().Which.ParamName.Should().Be(parameter);

    private static TestCaseData Refusal(string factory, Action refused, string parameter) =>
        new TestCaseData(refused, parameter).SetName($"{factory}_RejectsATrailingNewline");
}
