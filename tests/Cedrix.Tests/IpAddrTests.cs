using Cedrix.Extensions;
using Xunit;

namespace Cedrix.Tests;

public class IpAddrTests
{
    [Fact]
    public void ParsesIpv4WithAndWithoutPrefix()
    {
        var a = IpAddrValue.Parse("192.168.0.1/24")!;
        Assert.Equal(4, a.Version);
#if !CEDRIX_NETSTANDARD
        Assert.Equal((UInt128)0xC0A80001u, a.Address);
#else
        // netstandard2.0 has no Address: the address bits show through ranges and equality, host bits kept.
        Assert.True(IpAddrValue.Parse("192.168.0.1")!.InRange(IpAddrValue.Parse("192.168.0.1/32")!));
        Assert.True(IpAddrValue.Parse("192.168.0.1")!.InRange(a));
        Assert.False(IpAddrValue.Parse("192.168.1.1")!.InRange(a));
        Assert.NotEqual(IpAddrValue.Parse("192.168.0.2/24"), a);
#endif
        Assert.Equal(24, a.Prefix);

        var b = IpAddrValue.Parse("1.2.3.4")!;
        Assert.Null(b.Prefix);
        Assert.Equal(b, IpAddrValue.Parse("1.2.3.4/32"));
        Assert.Equal(0, IpAddrValue.Parse("0.0.0.0/0")!.Prefix);
    }

    [Fact]
    public void ParsesIpv6Forms()
    {
        var a = IpAddrValue.Parse("2001:DB8::1/64")!;
        Assert.Equal(6, a.Version);
#if !CEDRIX_NETSTANDARD
        Assert.Equal(new UInt128(0x2001_0DB8_0000_0000UL, 1UL), a.Address);
#else
        Assert.Equal(IpAddrValue.Parse("2001:db8:0:0:0:0:0:1/64"), a);
        Assert.NotEqual(IpAddrValue.Parse("2001:db8::2/64"), a);
#endif
        Assert.Equal(64, a.Prefix);
#if !CEDRIX_NETSTANDARD
        Assert.Equal(UInt128.Zero, IpAddrValue.Parse("::")!.Address);
        Assert.Equal(new UInt128(0x0001_0002_0003_0004UL, 0x0005_0006_0007_0008UL), IpAddrValue.Parse("1:2:3:4:5:6:7:8")!.Address);
        Assert.Equal(new UInt128(0x0001_0000_0000_0000UL, 0UL), IpAddrValue.Parse("1::")!.Address);
#else
        Assert.Equal(IpAddrValue.Parse("0:0:0:0:0:0:0:0"), IpAddrValue.Parse("::"));
        var full = IpAddrValue.Parse("1:2:3:4:5:6:7:8")!;
        Assert.True(full.InRange(IpAddrValue.Parse("1:2:3:4::/64")!));
        Assert.False(full.InRange(IpAddrValue.Parse("1:2:3:5::/64")!));
        Assert.True(full.InRange(IpAddrValue.Parse("1:2:3:4:5:6:7:0/112")!));
        Assert.False(full.InRange(IpAddrValue.Parse("1:2:3:4:5:6:8:0/112")!));
        Assert.Equal(IpAddrValue.Parse("1:0:0:0:0:0:0:0"), IpAddrValue.Parse("1::"));
        Assert.NotEqual(IpAddrValue.Parse("::1"), IpAddrValue.Parse("1::"));
#endif
        Assert.Null(IpAddrValue.Parse("::1/128")!.Prefix);
    }

    [Theory]
    [InlineData("01.2.3.4")]
    [InlineData("1.2.3.4/033")]
    [InlineData("1.2.3.4/01")]
    [InlineData("1.2.3")]
    [InlineData("256.0.0.0")]
    [InlineData("1.2.3.4/33")]
    [InlineData("1.2.3.4/")]
    [InlineData("1.2.3.4/8/8")]
    [InlineData("::ffff:1.2.3.4")]
    [InlineData("1::2::3")]
    [InlineData(":::")]
    [InlineData("1:2:3:4:5:6:7:8:9")]
    [InlineData("1:2:3:4:5:6:7")]
    [InlineData("1:2:3:4:5:6:7::8")]
    [InlineData("12345::")]
    [InlineData("::1/129")]
    [InlineData("::1/0128")]
    [InlineData("fe80::1%eth0")]
    [InlineData(" 1.2.3.4")]
    [InlineData("1.2.3.4 ")]
    [InlineData("")]
    public void RejectsInvalidText(string text)
    {
        Assert.Null(IpAddrValue.Parse(text));
    }

    [Fact]
    public void RangesMaskHostBits()
    {
        var host = IpAddrValue.Parse("10.1.2.3")!;
        Assert.True(host.InRange(IpAddrValue.Parse("10.255.0.0/8")!));
        Assert.True(IpAddrValue.Parse("10.1.0.0/16")!.InRange(IpAddrValue.Parse("10.0.0.0/8")!));
        Assert.False(IpAddrValue.Parse("10.0.0.0/8")!.InRange(IpAddrValue.Parse("10.1.0.0/16")!));
        Assert.True(IpAddrValue.Parse("::/0")!.InRange(IpAddrValue.Parse("::/0")!));
        Assert.True(IpAddrValue.Parse("ffff::1")!.InRange(IpAddrValue.Parse("::/0")!));
        Assert.False(IpAddrValue.Parse("::/0")!.InRange(IpAddrValue.Parse("::/1")!));
        Assert.True(IpAddrValue.Parse("255.255.255.255")!.InRange(IpAddrValue.Parse("0.0.0.0/0")!));
        Assert.False(host.InRange(IpAddrValue.Parse("::/0")!));
    }

    [Fact]
    public void LoopbackAndMulticast()
    {
        Assert.True(IpAddrValue.Parse("127.255.0.1")!.IsLoopback);
        Assert.False(IpAddrValue.Parse("127.0.0.0/7")!.IsLoopback);
        Assert.False(IpAddrValue.Parse("::2")!.IsLoopback);
        Assert.True(IpAddrValue.Parse("239.1.1.1")!.IsMulticast);
        Assert.False(IpAddrValue.Parse("240.0.0.1")!.IsMulticast);
        Assert.True(IpAddrValue.Parse("ff00::/8")!.IsMulticast);
        Assert.False(IpAddrValue.Parse("fe00::1")!.IsMulticast);
    }

    [Fact]
    public void EqualityKeepsHostBitsAndPrefix()
    {
        Assert.NotEqual(IpAddrValue.Parse("192.168.0.1/24"), IpAddrValue.Parse("192.168.0.8/24"));
        Assert.NotEqual(IpAddrValue.Parse("10.0.0.0/8"), IpAddrValue.Parse("10.0.0.0/16"));
        Assert.Equal(IpAddrValue.Parse("2001:DB8::1"), IpAddrValue.Parse("2001:db8:0:0:0:0:0:1"));
        Assert.Equal(IpAddrValue.Parse("::1")!.GetHashCode(), IpAddrValue.Parse("0:0::1/128")!.GetHashCode());
    }
}
