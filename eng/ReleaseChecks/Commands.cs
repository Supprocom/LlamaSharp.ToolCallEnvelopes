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
            case "verify-coverage" when args.Length == 2:
                CoverageCheck.Run(args[1]);
                return 0;
            case "verify-package" when args.Length == 2 || args is [_, _, "--expected-commit", _]:
                PackageCheck.Run(args[1], args.Length == 4 ? args[3] : null);
                return 0;
            case "test-consumer" when args.Length == 2:
                ConsumerCheck.Run(args[1]);
                return 0;
            case "test-native" when args.Length == 2:
                ConsumerCheck.RunNative(args[1]);
                return 0;
            default:
                throw new CheckFailedException(Usage);
        }
    }
}
