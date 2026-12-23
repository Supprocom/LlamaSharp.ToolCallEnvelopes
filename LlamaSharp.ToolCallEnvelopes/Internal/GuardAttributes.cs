// The attributes UnnecessaryGuardGuard matches by full name.
namespace UnnecessaryGuardGuard
{
    [System.AttributeUsage(System.AttributeTargets.Method | System.AttributeTargets.Constructor)]
    internal sealed class GuardBoundaryAttribute : System.Attribute { }

    [System.AttributeUsage(System.AttributeTargets.Class | System.AttributeTargets.Struct)]
    internal sealed class ConfigurationAttribute : System.Attribute { }
}
