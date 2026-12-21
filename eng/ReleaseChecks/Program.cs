using ReleaseChecks;

try
{
    return Commands.Run(args);
}
catch (CheckFailedException exception)
{
    Console.Error.WriteLine(exception.Message);
    return 1;
}
