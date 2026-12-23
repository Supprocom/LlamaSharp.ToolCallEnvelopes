using System.Reflection;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class LimitListTests
{
    [Test]
    public void TheLimitList_HoldsEveryIntLimitWithItsOwnValueInOrdinalNameOrder()
    {
        var properties = typeof(ToolEnvelopeLimits)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property.PropertyType == typeof(int))
            .OrderBy(property => property.Name, StringComparer.Ordinal)
            .ToArray();
        var limits = new ToolEnvelopeLimits();
        for (var index = 0; index < properties.Length; index++)
            properties[index].SetValue(limits, 1_000 + index);

        var list = typeof(ToolEnvelopeLimits)
            .GetMethod("NamedValues", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(limits, null);

        list.Should().BeOfType<(string Name, int Value)[]>().Which.Should().Equal(
            properties.Select((property, index) => (property.Name, 1_000 + index)));
    }
}
