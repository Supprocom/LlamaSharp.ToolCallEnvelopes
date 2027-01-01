namespace ReleaseChecks;

internal static class Commands
{
    private const string Usage =
        "Usage: ReleaseChecks verify-coverage <coverage-directory> | " +
        "verify-package <package-directory> --expected-commit <sha> | " +
        "test-consumer <package-directory> | test-native <package-directory>";

    public static int Run(string[] args)
    {
        if (args.Length == 0)
        {
            throw new CheckFailedException(Usage);
        }

        switch (args[0])
        {
            case "verify-coverage" when args is [_, var directory]:
                CoverageCheck.Run(directory);
                return 0;
            case "verify-package" when args is [_, var directory]:
                PackageCheck.Run(directory, null);
                return 0;
            case "verify-package" when args is [_, var directory, "--expected-commit", var commit]:
                PackageCheck.Run(directory, commit);
                return 0;
            case "test-consumer" when args is [_, var directory]:
                ConsumerCheck.Run(directory);
                return 0;
            case "test-native" when args is [_, var directory]:
                ConsumerCheck.RunNative(directory);
                return 0;
            default:
                throw new CheckFailedException(Usage);
        }
    }
}
