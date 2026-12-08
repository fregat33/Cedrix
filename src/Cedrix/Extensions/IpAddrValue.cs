using Cedrix.Model;

namespace Cedrix.Extensions;

/// <summary>
/// A Cedar IP address or range: a version, the address bits (host bits kept) and an optional prefix length.
/// A prefix equal to the address width is stored as no prefix. Equality is structural on all three.
/// Source: spec/lean/Cedar/Spec/Ext/IPAddr.lean, IPNet, CIDR and IPNetPrefix.ofNat.
/// </summary>
public sealed record IpAddrValue : ExtensionValue
{
    private readonly Bits _address;

    private IpAddrValue(int version, Bits address, int? prefix)
    {
        Version = version;
        _address = address;
        Prefix = prefix;
    }

    /// <summary>4 or 6. Source: spec/lean/Cedar/Spec/Ext/IPAddr.lean, IPNet.V4 and IPNet.V6.</summary>
    public int Version { get; }

#if NET
    /// <summary>The address bits; an IPv4 address uses the low 32 bits. Source: spec/lean/Cedar/Spec/Ext/IPAddr.lean, CIDR.addr.</summary>
    public UInt128 Address => new(_address.High, _address.Low);
#endif

    /// <summary>
    /// The prefix length, or null when the value is a single address (a prefix equal to the width).
    /// Source: spec/lean/Cedar/Spec/Ext/IPAddr.lean, IPNetPrefix.ofNat.
    /// </summary>
    public int? Prefix { get; }

    private int Width => Version == 4 ? 32 : 128;

    /// <summary>True for an IPv4 value. Source: spec/lean/Cedar/Spec/Ext/IPAddr.lean, IPNet.isV4.</summary>
    public bool IsIpv4 => Version == 4;

    /// <summary>True for an IPv6 value. Source: spec/lean/Cedar/Spec/Ext/IPAddr.lean, IPNet.isV6.</summary>
    public bool IsIpv6 => Version == 6;

    /// <summary>
    /// True when the value lies in <c>127.0.0.0/8</c> or <c>::1/128</c>.
    /// Source: spec/lean/Cedar/Spec/Ext/IPAddr.lean, IPNet.isLoopback, LOOP_BACK_CIDR_V4 and LOOP_BACK_CIDR_V6.
    /// </summary>
    public bool IsLoopback => IsIpv4
        ? InRange(new IpAddrValue(4, new Bits(0, 0x7F000000u), 8))
        : InRange(new IpAddrValue(6, new Bits(0, 1), null));

    /// <summary>
    /// True when the value lies in <c>224.0.0.0/4</c> or <c>ff00::/8</c>.
    /// Source: spec/lean/Cedar/Spec/Ext/IPAddr.lean, IPNet.isMulticast, MULTICAST_CIDR_V4 and MULTICAST_CIDR_V6.
    /// </summary>
    public bool IsMulticast => IsIpv4
        ? InRange(new IpAddrValue(4, new Bits(0, 0xE0000000u), 4))
        : InRange(new IpAddrValue(6, new Bits(0xFF00_0000_0000_0000UL, 0), 8));

    /// <summary>
    /// True when this range lies inside <paramref name="range"/>; false across versions.
    /// Source: spec/lean/Cedar/Spec/Ext/IPAddr.lean, IPNet.inRange and CIDR.inRange.
    /// </summary>
    /// <param name="range">The enclosing range. Must not be null.</param>
    /// <returns>Whether the range is included.</returns>
    public bool InRange(IpAddrValue range)
    {
        Guard.ThrowIfNull(range);
        if (Version != range.Version)
        {
            return false;
        }
        var (lo1, hi1) = Range();
        var (lo2, hi2) = range.Range();
        return hi2.IsAtLeast(hi1) && lo1.IsAtLeast(lo2);
    }

    /// <summary>
    /// The lowest and highest address of the range, host bits masked.
    /// Source: spec/lean/Cedar/Spec/Ext/IPAddr.lean, CIDR.subnetWidth and CIDR.range.
    /// </summary>
    private (Bits Lo, Bits Hi) Range()
    {
        var hostBits = Prefix is { } p ? Width - p : 0;
        var mask = Bits.LowOnes(hostBits);
        var lo = new Bits(_address.High & ~mask.High, _address.Low & ~mask.Low);
        return (lo, new Bits(lo.High | mask.High, lo.Low | mask.Low));
    }

    /// <summary>
    /// Parses IP text: IPv4 first, then IPv6. Source: spec/lean/Cedar/Spec/Ext/IPAddr.lean, parse.
    /// </summary>
    /// <param name="text">The text. Must not be null.</param>
    /// <returns>The value, or null when the text is invalid.</returns>
    public static IpAddrValue? Parse(string text)
    {
        Guard.ThrowIfNull(text);
        return ParseNet(text, 4) ?? ParseNet(text, 6);
    }

    /// <summary>spec/lean/Cedar/Spec/Ext/IPAddr.lean, parseIPv4Net and parseIPv6Net.</summary>
    private static IpAddrValue? ParseNet(string text, int version)
    {
        var width = version == 4 ? 32 : 128;
        var parts = text.Split('/');
        if (parts.Length > 2)
        {
            return null;
        }
        var prefix = width;
        if (parts.Length == 2)
        {
            // parsePrefixNat: 2 digits for IPv4, 3 for IPv6.
            if (ParseDecimal(parts[1], version == 4 ? 2 : 3) is not { } p || p > width)
            {
                return null;
            }
            prefix = p;
        }
        var address = version == 4 ? ParseSegsV4(parts[0]) : ParseSegsV6(parts[0]);
        if (address is not { } a)
        {
            return null;
        }
        // IPNetPrefix.ofNat: a prefix below the width is kept, the width itself is none.
        return new IpAddrValue(version, a, prefix < width ? prefix : null);
    }

    /// <summary>
    /// spec/lean/Cedar/Spec/Ext/IPAddr.lean, parsePrefixNat and parseNumV4: 1 to <paramref name="maxDigits"/>
    /// ASCII digits, no leading zero unless the text is <c>0</c>.
    /// </summary>
    private static int? ParseDecimal(string s, int maxDigits)
    {
        if (s.Length < 1 || s.Length > maxDigits || (s[0] == '0' && s != "0"))
        {
            return null;
        }
        var n = 0;
        foreach (var c in s)
        {
            if (c is < '0' or > '9')
            {
                return null;
            }
            n = n * 10 + (c - '0');
        }
        return n;
    }

    /// <summary>spec/lean/Cedar/Spec/Ext/IPAddr.lean, parseSegsV4: exactly 4 octets of at most 255.</summary>
    private static Bits? ParseSegsV4(string s)
    {
        var segs = s.Split('.');
        if (segs.Length != 4)
        {
            return null;
        }
        uint address = 0;
        foreach (var seg in segs)
        {
            if (ParseDecimal(seg, 3) is not { } n || n > 0xFF)
            {
                return null;
            }
            address = (address << 8) | (uint)n;
        }
        return new Bits(0, address);
    }

    /// <summary>
    /// spec/lean/Cedar/Spec/Ext/IPAddr.lean, parseSegsV6: at most one <c>::</c>; fewer than 8 groups beside a
    /// <c>::</c>, which stands for the missing zero groups; exactly 8 groups without one.
    /// </summary>
    private static Bits? ParseSegsV6(string s)
    {
        var halves = s.Split("::");
        List<ushort>? groups;
        switch (halves.Length)
        {
            case 1:
                groups = ParseNumSegsV6(halves[0]);
                break;
            case 2:
            {
                var first = ParseNumSegsV6(halves[0]);
                var second = ParseNumSegsV6(halves[1]);
                if (first is null || second is null || first.Count + second.Count >= 8)
                {
                    return null;
                }
                groups = new List<ushort>(first);
                groups.AddRange(Enumerable.Repeat((ushort)0, 8 - first.Count - second.Count));
                groups.AddRange(second);
                break;
            }
            default:
                return null;
        }
        if (groups is null || groups.Count != 8)
        {
            return null;
        }
        ulong high = 0, low = 0;
        foreach (var g in groups)
        {
            high = (high << 16) | (low >> 48);
            low = (low << 16) | g;
        }
        return new Bits(high, low);
    }

    /// <summary>spec/lean/Cedar/Spec/Ext/IPAddr.lean, parseNumSegsV6: empty text is no group; otherwise split on <c>:</c>.</summary>
    private static List<ushort>? ParseNumSegsV6(string s)
    {
        var result = new List<ushort>();
        if (s.Length == 0)
        {
            return result;
        }
        foreach (var seg in s.Split(':'))
        {
            if (ParseNumV6(seg) is not { } n)
            {
                return null;
            }
            result.Add(n);
        }
        return result;
    }

    /// <summary>spec/lean/Cedar/Spec/Ext/IPAddr.lean, parseNumV6 and isHexDigit: 1 to 4 hex digits, either case.</summary>
    private static ushort? ParseNumV6(string s)
    {
        if (s.Length is < 1 or > 4)
        {
            return null;
        }
        var n = 0;
        foreach (var c in s)
        {
            int d;
            if (c is >= '0' and <= '9')
            {
                d = c - '0';
            }
            else if (c is >= 'a' and <= 'f')
            {
                d = c - 'a' + 10;
            }
            else if (c is >= 'A' and <= 'F')
            {
                d = c - 'A' + 10;
            }
            else
            {
                return null;
            }
            n = n * 16 + d;
        }
        return (ushort)n;
    }

    /// <summary>128 address bits as two halves: netstandard2.0 has no 128-bit integer.</summary>
    private readonly record struct Bits(ulong High, ulong Low)
    {
        /// <summary>The value whose lowest <paramref name="count"/> bits (0 to 128) are ones.</summary>
        public static Bits LowOnes(int count) => count switch
        {
            // C# masks a ulong shift count to 6 bits: a full half is handled explicitly.
            128 => new Bits(ulong.MaxValue, ulong.MaxValue),
            >= 64 => new Bits((1UL << (count - 64)) - 1, ulong.MaxValue),
            _ => new Bits(0, (1UL << count) - 1),
        };

        public bool IsAtLeast(Bits other) => High != other.High ? High > other.High : Low >= other.Low;
    }
}
