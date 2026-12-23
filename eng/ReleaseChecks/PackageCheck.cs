using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace ReleaseChecks;

internal static class PackageCheck
{
    private const string PackageId = "Supprocom.LlamaSharp.ToolCallEnvelopes";

    public static void Run(string packageDirectory, string? expectedCommit)
    {
        var expectedVersion = RepositoryPaths.ReadPackageVersion();
        var mainName = $"{PackageId}.{expectedVersion}.nupkg";
        var symbolsName = $"{PackageId}.{expectedVersion}.snupkg";
        var mainPath = Path.Combine(packageDirectory, mainName);
        var symbolsPath = Path.Combine(packageDirectory, symbolsName);

        foreach (var path in new[] { mainPath, symbolsPath })
        {
            if (!File.Exists(path))
            {
                throw new CheckFailedException(
                    $"Expected release artifact '{path}' does not exist. Pack version {expectedVersion} " +
                    "once and pass the directory containing both the nupkg and snupkg.");
            }
        }

        var unexpected = new DirectoryInfo(packageDirectory).GetFiles()
            .Where(f => (f.Extension.Equals(".nupkg", StringComparison.OrdinalIgnoreCase)
                    || f.Extension.Equals(".snupkg", StringComparison.OrdinalIgnoreCase))
                && !f.Name.Equals(mainName, StringComparison.OrdinalIgnoreCase)
                && !f.Name.Equals(symbolsName, StringComparison.OrdinalIgnoreCase))
            .Select(f => f.Name)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (unexpected.Length > 0)
        {
            throw new CheckFailedException(
                $"Package directory '{packageDirectory}' contains unexpected package artifacts: " +
                string.Join(", ", unexpected) +
                ". Use a fresh directory so publication cannot select a stale version.");
        }

        using (var main = ZipFile.OpenRead(mainPath))
        {
            var entries = main.Entries.Select(e => e.FullName).ToArray();
            bool Has(string name) => entries.Contains(name, StringComparer.OrdinalIgnoreCase);

            string[] required =
            [
                $"{PackageId}.nuspec",
                "README.md",
                "lib/net10.0/LlamaSharp.ToolCallEnvelopes.dll",
                "lib/net10.0/LlamaSharp.ToolCallEnvelopes.xml",
            ];
            foreach (var entry in required)
            {
                if (!Has(entry))
                {
                    throw new CheckFailedException(
                        $"Package '{mainName}' is missing required entry '{entry}'. Rebuild the package " +
                        "before publication.");
                }
            }

            var invalidLibraryEntries = entries
                .Where(e => e.StartsWith("lib/", StringComparison.OrdinalIgnoreCase)
                    && !e.StartsWith("lib/net10.0/", StringComparison.OrdinalIgnoreCase))
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (invalidLibraryEntries.Length > 0)
            {
                throw new CheckFailedException(
                    $"Package '{mainName}' contains non-net10.0 library assets: " +
                    string.Join(", ", invalidLibraryEntries) +
                    ". The package contract is intentionally net10.0 only.");
            }

            var forbiddenEntries = entries
                .Where(e => Regex.IsMatch(e, "(?i)(test|demo|docs/internal|legacy)")
                    || e.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase))
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (forbiddenEntries.Length > 0)
            {
                throw new CheckFailedException(
                    $"Package '{mainName}' contains forbidden implementation or symbol entries: " +
                    string.Join(", ", forbiddenEntries) +
                    ". Publish only the runtime assembly, XML documentation, and README.");
            }

            var nuspec = XDocument.Parse(ReadZipText(main, mainName, $"{PackageId}.nuspec"));
            var nuspecRoot = nuspec.Root
                ?? throw new CheckFailedException($"The nuspec of '{mainName}' has no root element.");
            var metadata = nuspecRoot.Elements().First(e => e.Name.LocalName == "metadata");
            XElement? Child(XElement? parent, string name) =>
                parent?.Elements().FirstOrDefault(e => e.Name.LocalName == name);
            string Text(XElement? element) => element?.Value ?? string.Empty;
            string Attr(XElement? element, string name) => (string?)element?.Attribute(name) ?? string.Empty;
            bool Differs(string left, string right) => !string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

            var id = Text(Child(metadata, "id"));
            var version = Text(Child(metadata, "version"));
            if (Differs(id, PackageId) || Differs(version, expectedVersion))
            {
                throw new CheckFailedException(
                    $"Package identity is '{id}' version '{version}', expected '{PackageId}' version " +
                    $"'{expectedVersion}'. Correct the project metadata and repack.");
            }

            var license = Child(metadata, "license");
            if (Differs(Attr(license, "type"), "file") || Differs(Text(license), "PACKAGE-LICENSE.txt"))
            {
                throw new CheckFailedException(
                    $"Package license is '{Text(license)}', expected the PACKAGE-LICENSE.txt file.");
            }

            var readmeName = Text(Child(metadata, "readme"));
            if (Differs(readmeName, "README.md"))
            {
                throw new CheckFailedException($"Package readme is '{readmeName}', expected README.md.");
            }

            var repository = Child(metadata, "repository");
            var repositoryUrl = Attr(repository, "url");
            if (Differs(repositoryUrl, "https://github.com/Supprocom/LlamaSharp.ToolCallEnvelopes"))
            {
                throw new CheckFailedException(
                    $"Package repository URL is '{repositoryUrl}', which does not identify the canonical " +
                    "GitHub repository.");
            }

            if (!string.IsNullOrWhiteSpace(expectedCommit) && Differs(Attr(repository, "commit"), expectedCommit))
            {
                throw new CheckFailedException(
                    $"Package repository commit is '{Attr(repository, "commit")}', expected tested " +
                    $"commit '{expectedCommit}'. Commit first, then pack the exact release artifact again.");
            }

            var branch = Attr(repository, "branch");
            if (!string.IsNullOrWhiteSpace(branch))
            {
                throw new CheckFailedException(
                    $"Package names the branch '{branch}'. A released package names only the repository " +
                    "and the commit. Remove PublishRepositoryUrl from the project, then pack again.");
            }

            var dependencies = Child(metadata, "dependencies");
            var groups = dependencies?.Elements().Where(e => e.Name.LocalName == "group").ToArray() ?? [];
            if (groups.Length != 1 || Differs(Attr(groups[0], "targetFramework"), "net10.0"))
            {
                throw new CheckFailedException(
                    "Package dependency groups do not contain exactly one net10.0 group. The observed " +
                    $"groups are '{string.Join(", ", groups.Select(g => Attr(g, "targetFramework")))}'.");
            }

            if (Child(groups[0], "dependency") is not null)
            {
                throw new CheckFailedException(
                    $"Package '{mainName}' unexpectedly declares runtime dependencies. Keep the runtime " +
                    "package dependency-free or review the new dependency explicitly before release.");
            }

            var readme = ReadZipText(main, mainName, "README.md");
            if (!Regex.IsMatch(
                    readme,
                    Regex.Escape($"dotnet add package {PackageId} --version {expectedVersion}"),
                    RegexOptions.IgnoreCase))
            {
                throw new CheckFailedException(
                    $"Packaged README does not install exact version {expectedVersion}. Update the public " +
                    "example and repack before publication.");
            }

            if (Regex.IsMatch(readme, @"(?i)\blegacy\b"))
            {
                throw new CheckFailedException(
                    "Packaged README contains a historical mode label. Keep the " +
                    $"{expectedVersion} documentation " +
                    "descriptive and current.");
            }
        }

        using (var symbols = ZipFile.OpenRead(symbolsPath))
        {
            var symbolEntries = symbols.Entries.Select(e => e.FullName).ToArray();
            const string expectedPdb = "lib/net10.0/LlamaSharp.ToolCallEnvelopes.pdb";
            if (!symbolEntries.Contains(expectedPdb, StringComparer.OrdinalIgnoreCase))
            {
                throw new CheckFailedException(
                    $"Symbol package '{symbolsName}' is missing '{expectedPdb}'. Enable portable symbols " +
                    "and repack before publication.");
            }

            if (symbolEntries.Any(e => e.StartsWith("lib/", StringComparison.OrdinalIgnoreCase)
                    && !e.Equals(expectedPdb, StringComparison.OrdinalIgnoreCase)))
            {
                throw new CheckFailedException(
                    $"Symbol package '{symbolsName}' contains unexpected framework or binary entries.");
            }
        }

        Console.WriteLine($"PACKAGE_NUPKG_SHA256={Sha256(mainPath)}");
        Console.WriteLine($"PACKAGE_SNUPKG_SHA256={Sha256(symbolsPath)}");
        Console.WriteLine("Package validation passed.");
    }

    private static string ReadZipText(ZipArchive archive, string packageName, string entryName)
    {
        var entry = archive.GetEntry(entryName)
            ?? throw new CheckFailedException($"Package '{packageName}' is missing required entry '{entryName}'.");
        using var reader = new StreamReader(entry.Open());
        return reader.ReadToEnd();
    }

    private static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}
