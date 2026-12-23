using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace ReleaseChecks;

internal static partial class ConsumerCheck
{
    private const string PackageId = "Supprocom.LlamaSharp.ToolCallEnvelopes";
    private const string AssemblyName = "LlamaSharp.ToolCallEnvelopes";
    private static readonly string ExpectedVersion = RepositoryPaths.ReadPackageVersion();
    private const string WorkingDirectory = "artifacts/package-consumer";
    private const string NativeWorkingDirectory = "artifacts/package-native";

    // A native publish also needs the compiler packages, which only nuget.org has.
    private const string CompilerSource = "https://api.nuget.org/v3/index.json";

    [GeneratedRegex(@"(warning|error) (IL|AOT)\d+")]
    private static partial Regex TrimOrAotFinding();

    public static void Run(string packageDirectory)
    {
        var (project, versionProperty) = Restore(packageDirectory, WorkingDirectory, null, []);

        if (Dotnet(["build", project, versionProperty, "--configuration", "Release", "--no-restore"], null) != 0)
        {
            throw new CheckFailedException(
                "The isolated net10.0 consumer restored the package but could not compile its public API.");
        }

        var output = new List<string>();
        var exitCode = Dotnet(["run", "--project", project, versionProperty, "--configuration", "Release", "--no-build"], output);
        RequireSingleOkLine(exitCode, output, "The isolated net10.0 consumer");

        Console.WriteLine("Package consumer validation passed.");
    }

    public static void RunNative(string packageDirectory)
    {
        var runtime = RuntimeInformation.RuntimeIdentifier;
        string[] native = ["-r", runtime, "-p:PublishAot=true"];
        var (project, versionProperty) = Restore(
            packageDirectory, NativeWorkingDirectory, CompilerSource, native);

        var published = Path.Combine(Path.GetDirectoryName(project)!, "native");
        var log = new List<string>();
        var publishExitCode = Dotnet(
            ["publish", project, versionProperty, "--configuration", "Release", "--no-restore", .. native, "--output", published],
            log);
        Console.WriteLine(string.Join(Environment.NewLine, log));

        // The repository treats warnings as errors, so the same codes can arrive as errors.
        var findings = log.Where(line => TrimOrAotFinding().IsMatch(line)).Distinct().ToList();
        var ours = findings.Where(NamesOurAssembly).ToList();
        if (ours.Count > 0)
        {
            throw new CheckFailedException(
                "The native publish reported trim or AOT findings that name the package's assembly:"
                + Environment.NewLine + string.Join(Environment.NewLine, ours));
        }

        if (findings.Count > 0)
        {
            throw new CheckFailedException(
                "The native publish reported trim or AOT findings:"
                + Environment.NewLine + string.Join(Environment.NewLine, findings));
        }

        if (publishExitCode != 0)
        {
            throw new CheckFailedException(
                $"The consumer could not be published as a native {runtime} app. A C compiler and "
                + "linker (clang) and the zlib development files must be installed.");
        }

        var binary = Path.Combine(
            published, OperatingSystem.IsWindows() ? "PackageConsumer.exe" : "PackageConsumer");
        var output = new List<string>();
        var exitCode = Start(binary, [], output);
        RequireSingleOkLine(exitCode, output, "The native consumer");

        Console.WriteLine("Native package consumer validation passed.");
    }

    private static bool NamesOurAssembly(string line)
    {
        // Only the message counts: build paths may contain the repository's name.
        var message = line[TrimOrAotFinding().Match(line).Index..];
        var project = message.LastIndexOf(" [", StringComparison.Ordinal);
        return (project < 0 ? message : message[..project])
            .Contains(AssemblyName, StringComparison.Ordinal);
    }

    private static void RequireSingleOkLine(int exitCode, List<string> output, string consumer)
    {
        if (exitCode != 0
            || output is not [var line]
            || !line.StartsWith("PACKAGE_CONSUMER_OK ", StringComparison.Ordinal))
        {
            throw new CheckFailedException(
                $"{consumer} did not finish with exactly one PACKAGE_CONSUMER_OK line. "
                + $"Exit code {exitCode}, {output.Count} output line(s): {string.Join(" ", output)}");
        }

        Console.WriteLine(line);
    }

    private static (string Project, string VersionProperty) Restore(
        string packageDirectory,
        string workingDirectory,
        string? compilerSource,
        string[] options)
    {
        var repositoryRoot = RepositoryPaths.Root();
        var template = Path.Combine(repositoryRoot, "eng", "package-consumer");
        var workingPath = Path.GetFullPath(Path.Combine(repositoryRoot, workingDirectory));
        var artifactsRoot = Path.GetFullPath(Path.Combine(repositoryRoot, "artifacts"));
        var artifactsPrefix = artifactsRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        if (!workingPath.StartsWith(artifactsPrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new CheckFailedException(
                $"Working directory '{workingPath}' is outside the repository artifacts directory " +
                $"'{artifactsRoot}'. Choose an artifacts child path so the isolated cleanup cannot remove " +
                "source or user files.");
        }

        var sourcePath = Path.GetFullPath(packageDirectory);
        if (!Directory.Exists(sourcePath))
        {
            throw new CheckFailedException($"Cannot find path '{sourcePath}' because it does not exist.");
        }

        if (Directory.Exists(workingPath))
        {
            Directory.Delete(workingPath, recursive: true);
        }

        Directory.CreateDirectory(workingPath);
        File.Copy(Path.Combine(template, "PackageConsumer.csproj"), Path.Combine(workingPath, "PackageConsumer.csproj"));
        File.Copy(Path.Combine(template, "Program.cs"), Path.Combine(workingPath, "Program.cs"));

        var versionProperty = $"-p:PackageVersionUnderTest={ExpectedVersion}";
        var project = Path.Combine(workingPath, "PackageConsumer.csproj");
        var packagesPath = Path.Combine(workingPath, "packages");
        var configPath = Path.Combine(workingPath, "nuget.config");
        WriteSources(configPath, sourcePath, compilerSource);
        if (Dotnet(["restore", project, versionProperty, "--configfile", configPath, "--packages", packagesPath, "--no-cache", "--force-evaluate", .. options], null) != 0)
        {
            throw new CheckFailedException(
                "The isolated net10.0 consumer could not restore the packed release from " +
                $"'{sourcePath}'. Inspect the package identity, version, and NuGet source before publishing.");
        }

        var packageName = $"{PackageId}.{ExpectedVersion}.nupkg";
        var sourcePackage = Path.Combine(sourcePath, packageName);
        var restoredPackage = Path.Combine(
            packagesPath, PackageId.ToLowerInvariant(), ExpectedVersion, packageName.ToLowerInvariant());
        if (!File.Exists(restoredPackage))
        {
            throw new CheckFailedException(
                $"The private consumer cache does not contain restored package '{restoredPackage}'. " +
                "The restore did not prove which release artifact supplied the public API.");
        }

        var sourceHash = Sha256(sourcePackage);
        var restoredHash = Sha256(restoredPackage);
        if (!string.Equals(restoredHash, sourceHash, StringComparison.OrdinalIgnoreCase))
        {
            throw new CheckFailedException(
                $"The isolated consumer restored package hash '{restoredHash}', but the release artifact " +
                $"hash is '{sourceHash}'. Clear the package directory and restore only the exact artifact " +
                "that will be published.");
        }

        return (project, versionProperty);
    }

    // A config file, because on Windows dotnet restore read an address given as a second --source
    // as a path.
    private static void WriteSources(string path, string packageSource, string? compilerSource)
    {
        var sources = new XElement("packageSources", new XElement("clear"), Source("release", packageSource));
        var configuration = new XElement("configuration", sources);
        if (compilerSource is not null)
        {
            sources.Add(Source("nuget.org", compilerSource));
            // The package under test can then come from nowhere but the folder.
            configuration.Add(new XElement(
                "packageSourceMapping", Mapping("release", PackageId), Mapping("nuget.org", "*")));
        }

        new XDocument(configuration).Save(path);

        static XElement Source(string key, string value) =>
            new("add", new XAttribute("key", key), new XAttribute("value", value));

        static XElement Mapping(string key, string pattern) =>
            new(
                "packageSource",
                new XAttribute("key", key),
                new XElement("package", new XAttribute("pattern", pattern)));
    }

    private static int Dotnet(string[] arguments, List<string>? capturedOutput) =>
        Start("dotnet", arguments, capturedOutput);

    private static int Start(string program, string[] arguments, List<string>? capturedOutput)
    {
        var info = new ProcessStartInfo(program) { RedirectStandardOutput = capturedOutput is not null };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        using var process = Process.Start(info)!;
        if (capturedOutput is not null)
        {
            string? line;
            while ((line = process.StandardOutput.ReadLine()) is not null)
            {
                capturedOutput.Add(line);
            }
        }

        process.WaitForExit();
        return process.ExitCode;
    }

    private static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}
