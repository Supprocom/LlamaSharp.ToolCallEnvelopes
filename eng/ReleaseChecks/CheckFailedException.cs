namespace ReleaseChecks;

/// <summary>A release check failed; the message is printed to standard error.</summary>
internal sealed class CheckFailedException(string message) : Exception(message)
{
}
