using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace ReleaseChecks;

internal static class CoverageCheck
{
    // UGG override: UGG7001
    // Why: the release rule itself; a lower rate fails the check, which prints both numbers.
    private const double ReleaseGate = 0.90;

    private static readonly string[] CoreFiles =
    [
        "ToolEnvelopePlan.cs",
        "Internal/ToolEnvelopeParser.cs",
        "Internal/SchemaValidator.cs",
        "ToolEnvelopeStreamReader.cs",
        "Internal/ManagedToolRun.cs",
    ];

    public static void Run(string coverageDirectory)
    {
        var reportPath = Directory
            .EnumerateFiles(coverageDirectory, "coverage.cobertura.xml", SearchOption.AllDirectories)
            .FirstOrDefault()
            ?? throw new CheckFailedException("The test run produced no Cobertura coverage report.");
        reportPath = Path.GetFullPath(reportPath);

        var coverage = XDocument.Load(reportPath).Root
            ?? throw new CheckFailedException($"Coverage report '{reportPath}' has no root element.");
        var failures = new List<string>();

        void AssertMinimumRate(string name, double actual, double minimum)
        {
            var percent = Math.Round(actual * 100, 2);
            Console.WriteLine($"{name} coverage: {percent.ToString(CultureInfo.InvariantCulture)}%");
            if (actual < minimum)
            {
                failures.Add(
                    $"{name} coverage is {percent.ToString(CultureInfo.InvariantCulture)}%, below the " +
                    $"required {(minimum * 100).ToString(CultureInfo.InvariantCulture)}% release gate.");
            }
        }

        double FileBranchRate(string file)
        {
            var normalizedFile = file.Replace('\\', '/');
            var classes = coverage
                .Descendants("packages").SelectMany(p => p.Elements("package"))
                .SelectMany(p => p.Elements("classes")).SelectMany(c => c.Elements("class"))
                .Where(c =>
                {
                    var sourcePath = ((string?)c.Attribute("filename") ?? string.Empty).Replace('\\', '/');
                    return string.Equals(sourcePath, normalizedFile, StringComparison.OrdinalIgnoreCase)
                        || sourcePath.EndsWith("/" + normalizedFile, StringComparison.Ordinal);
                })
                .ToArray();
            if (classes.Length == 0)
            {
                throw new CheckFailedException(
                    $"Coverage report '{reportPath}' contains no source entry for '{file}'. Ensure the " +
                    "package project was instrumented and the source path has not changed.");
            }

            var matchedPaths = classes
                .Select(c => ((string?)c.Attribute("filename") ?? string.Empty).Replace('\\', '/'))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (matchedPaths.Length != 1)
            {
                throw new CheckFailedException(
                    $"Coverage report '{reportPath}' contains multiple source entries that could match " +
                    $"'{file}': {string.Join(", ", matchedPaths)}. Keep source paths unique so the " +
                    "release gate cannot combine coverage from unrelated files.");
            }

            var covered = 0;
            var total = 0;
            foreach (var line in classes.SelectMany(c => c.Elements("lines")).SelectMany(l => l.Elements("line")))
            {
                if (!string.Equals((string?)line.Attribute("branch"), "true", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var condition = (string?)line.Attribute("condition-coverage") ?? string.Empty;
                var match = Regex.Match(condition, @"\((\d+)/(\d+)\)");
                if (!match.Success)
                {
                    throw new CheckFailedException(
                        $"Coverage line {(string?)line.Attribute("number")} in '{file}' has an unreadable " +
                        $"condition count: '{condition}'. Update the verifier before trusting this report.");
                }

                covered += int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
                total += int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
            }

            if (total == 0)
            {
                throw new CheckFailedException(
                    $"Coverage report '{reportPath}' contains no branch conditions for '{file}'. The " +
                    "release gate cannot prove this control-flow component.");
            }

            return (double)covered / total;
        }

        AssertMinimumRate(
            "Whole-library line",
            double.Parse((string?)coverage.Attribute("line-rate") ?? string.Empty, CultureInfo.InvariantCulture),
            ReleaseGate);
        AssertMinimumRate(
            "Whole-library branch",
            double.Parse((string?)coverage.Attribute("branch-rate") ?? string.Empty, CultureInfo.InvariantCulture),
            ReleaseGate);

        foreach (var file in CoreFiles)
        {
            AssertMinimumRate($"{file} branch", FileBranchRate(file), ReleaseGate);
        }

        if (failures.Count > 0)
        {
            throw new CheckFailedException("Coverage validation failed. " + string.Join(" ", failures));
        }

        Console.WriteLine("Coverage validation passed.");
    }
}
