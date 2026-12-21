namespace ReleaseChecks;

internal static class RepositoryPaths
{
    private const string SolutionName = "LlamaSharp.ToolCallEnvelopes.slnx";
    private const string PackageProjectRelativePath =
        "LlamaSharp.ToolCallEnvelopes/LlamaSharp.ToolCallEnvelopes.csproj";

    public static string Root()
    {
        for (var directory = new DirectoryInfo(Directory.GetCurrentDirectory());
            directory is not null;
            directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, SolutionName)))
            {
                return directory.FullName;
            }
        }

        throw new CheckFailedException(
            $"Repository root containing '{SolutionName}' was not found above the current directory.");
    }

    public static string ReadPackageVersion()
    {
        var projectPath = Path.Combine(Root(), PackageProjectRelativePath);
        if (!File.Exists(projectPath))
        {
            throw new CheckFailedException($"Package project '{projectPath}' does not exist.");
        }

        var version = System.Xml.Linq.XDocument.Load(projectPath)
            .Descendants("Version")
            .Select(element => element.Value.Trim())
            .FirstOrDefault();
        if (string.IsNullOrEmpty(version))
        {
            throw new CheckFailedException(
                $"Package project '{projectPath}' has no <Version> element to read the expected version from.");
        }

        return version;
    }
}
