using Cedrix.Model;
using Xunit;

namespace Cedrix.Tests;

public class ValueTests
{
    private static LongValue L(long n) => new(n);

    [Fact]
    public void SetsIgnoreOrderAndDuplicates()
    {
        var a = new SetValue([L(1), L(2), L(2)]);
        var b = new SetValue([L(2), L(1)]);
        Assert.Equal(2, a.Count);
        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
    }

    [Fact]
    public void RecordsIgnoreSourceOrder()
    {
        var a = new RecordValue([new("a", L(1)), new("b", L(2))]);
        var b = new RecordValue([new("b", L(2)), new("a", L(1))]);
        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.Equal(["a", "b"], a.Attributes.Select(p => p.Key).ToArray());
    }

    [Fact]
    public void DifferentValuesAreNotEqual()
    {
        Assert.NotEqual<Value>(new SetValue([L(1)]), new SetValue([new StringValue("1")]));
        Assert.NotEqual<Value>(L(1), new StringValue("1"));
        Assert.NotEqual(
            new RecordValue([new("a", L(1))]),
            new RecordValue([new("a", L(2))]));
    }

    [Fact]
    public void UnresolvedExtensionsCompareByBothStrings()
    {
        var ip = new UnresolvedExtensionValue("ip", "10.0.0.1");
        Assert.Equal(ip, new UnresolvedExtensionValue("ip", "10.0.0.1"));
        Assert.NotEqual(ip, new UnresolvedExtensionValue("ip", "10.0.0.2"));
        Assert.NotEqual(ip, new UnresolvedExtensionValue("decimal", "10.0.0.1"));
    }

    [Fact]
    public void NestedSetsInRecordsCompareStructurally()
    {
        var a = new RecordValue([new("s", new SetValue([L(1), L(2)]))]);
        var b = new RecordValue([new("s", new SetValue([L(2), L(1)]))]);
        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
    }
}
