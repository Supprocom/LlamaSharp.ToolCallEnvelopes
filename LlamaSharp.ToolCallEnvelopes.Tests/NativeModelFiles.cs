namespace LlamaSharp.ToolCallEnvelopes.Tests;

// The models the NativeModel tests run against, read from a folder the person running them names.
internal static class NativeModelFiles
{
    private const string FolderVariable = "LLAMASHARP_TEST_MODELS";

    internal static readonly string[] Names =
    [
        "qwen2.5-0.5b-instruct-q4_0.gguf",
        "Llama-3.2-1B-Instruct-Q4_0.gguf",
        "gemma-3-1b-it-Q4_K_M.gguf",
        "granite-4.0-1b-Q4_0.gguf",
    ];

    internal static string Require(string fileName)
    {
        var folder = Environment.GetEnvironmentVariable(FolderVariable);
        if (string.IsNullOrWhiteSpace(folder))
        {
            throw new AssertionException(
                $"NativeModel tests require {FolderVariable} to name the folder that holds "
                + $"{string.Join(", ", Names)}.");
        }

        if (!Directory.Exists(folder))
            Assert.Fail($"{FolderVariable} points to '{folder}', but that folder does not exist.");

        var path = Path.Combine(folder, fileName);
        if (!File.Exists(path))
        {
            Assert.Fail(
                $"The model file '{fileName}' is not in '{folder}', the folder that "
                + $"{FolderVariable} names.");
        }

        return path;
    }
}
