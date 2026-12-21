using System.Diagnostics;
using System.Security.Cryptography;

namespace ReleaseChecks;

internal static class ConsumerCheck
{
    private const string PackageId = "Supprocom.LlamaSharp.ToolCallEnvelopes";
    private static readonly string ExpectedVersion = RepositoryPaths.ReadPackageVersion();
    private const string WorkingDirectory = "artifacts/package-consumer";

    public static void Run(string packageDirectory)
    {
        var repositoryRoot = RepositoryPaths.Root();
        var template = Path.Combine(repositoryRoot, "eng", "package-consumer");
        var workingPath = Path.IsPathRooted(WorkingDirectory)
            ? Path.GetFullPath(WorkingDirectory)
            : Path.GetFullPath(Path.Combine(repositoryRoot, WorkingDirectory));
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
        if (Dotnet(["restore", project, versionProperty, "--source", sourcePath, "--packages", packagesPath, "--no-cache", "--force-evaluate"], null) != 0)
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

        if (Dotnet(["build", project, versionProperty, "--configuration", "Release", "--no-restore"], null) != 0)
        {
            throw new CheckFailedException(
                "The isolated net10.0 consumer restored the package but could not compile its public API.");
        }

        var output = new List<string>();
        var exitCode = Dotnet(["run", "--project", project, versionProperty, "--configuration", "Release", "--no-build"], output);
        if (exitCode != 0 || output.Any(line => !line.StartsWith("PACKAGE_CONSUMER_OK ", StringComparison.OrdinalIgnoreCase)))
        {
            throw new CheckFailedException(
                "The isolated net10.0 consumer did not complete the manual Required-to-None flow. " +
                $"Observed output: {string.Join(" ", output)}");
        }

        Console.WriteLine(string.Join(Environment.NewLine, output));
        Console.WriteLine("Package consumer validation passed.");
    }

    private static int Dotnet(string[] arguments, List<string>? capturedOutput)
    {
        var info = new ProcessStartInfo("dotnet") { RedirectStandardOutput = capturedOutput is not null };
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
