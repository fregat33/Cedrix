using System.Globalization;
using System.Numerics;
using Cedrix.Model;

namespace Cedrix.Extensions;

/// <summary>
/// A Cedar duration: a 64-bit count of milliseconds. Equality and order are those of the integer.
/// Source: spec/lean/Cedar/Spec/Ext/Datetime.lean, Duration (an <c>Int64</c>), Duration.lt and Duration.le.
/// </summary>
/// <param name="Milliseconds">The duration in milliseconds.</param>
public sealed record DurationValue(long Milliseconds) : ExtensionValue
{
    /// <summary>Milliseconds per second. Source: spec/lean/Cedar/Spec/Ext/Datetime.lean, MILLISECONDS_PER_SECOND.</summary>
    public const long MillisecondsPerSecond = 1000;

    /// <summary>Milliseconds per minute. Source: spec/lean/Cedar/Spec/Ext/Datetime.lean, MILLISECONDS_PER_MINUTE.</summary>
    public const long MillisecondsPerMinute = 60000;

    /// <summary>Milliseconds per hour. Source: spec/lean/Cedar/Spec/Ext/Datetime.lean, MILLISECONDS_PER_HOUR.</summary>
    public const long MillisecondsPerHour = 3600000;

    /// <summary>Milliseconds per day. Source: spec/lean/Cedar/Spec/Ext/Datetime.lean, MILLISECONDS_PER_DAY.</summary>
    public const long MillisecondsPerDay = 86400000;

    /// <summary>
    /// Parses duration text. Source: spec/lean/Cedar/Spec/Ext/Datetime.lean, Duration.parse, isNegativeDuration,
    /// parseDuration? and parseUnit?: an optional leading <c>-</c> is removed; the rest must be non-empty; the units
    /// <c>ms</c>, <c>s</c>, <c>m</c>, <c>h</c>, <c>d</c> are stripped from the end in that order, each a non-empty run
    /// of ASCII digits before its suffix (durationUnits?: the signed quantity must fit an <c>Int64</c>); nothing may
    /// remain, and the sum must fit an <c>Int64</c> (duration?).
    /// </summary>
    /// <param name="text">The text. Must not be null.</param>
    /// <returns>The duration, or null when the text is invalid.</returns>
    public static DurationValue? Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        // isNegativeDuration.
        var negative = text.StartsWith('-');
        var rest = negative ? text[1..] : text;
        // parseDuration?: the empty string fails.
        if (rest.Length == 0)
        {
            return null;
        }
        var total = BigInteger.Zero;
        foreach (var (suffix, factor) in Units)
        {
            if (!ParseUnit(negative, ref rest, suffix, factor, out var units))
            {
                return null;
            }
            total += units;
        }
        if (rest.Length != 0 || total < long.MinValue || total > long.MaxValue)
        {
            return null;
        }
        return new DurationValue((long)total);
    }

    /// <summary>The units in the order parseDuration? strips them, with their factor (durationUnits?).</summary>
    private static readonly (string Suffix, long Factor)[] Units =
    [
        ("ms", 1),
        ("s", MillisecondsPerSecond),
        ("m", MillisecondsPerMinute),
        ("h", MillisecondsPerHour),
        ("d", MillisecondsPerDay),
    ];

    /// <summary>spec/lean/Cedar/Spec/Ext/Datetime.lean, parseUnit? and durationUnits?.</summary>
    private static bool ParseUnit(bool negative, ref string rest, string suffix, long factor, out BigInteger units)
    {
        units = BigInteger.Zero;
        if (!rest.EndsWith(suffix, StringComparison.Ordinal))
        {
            // parseUnit?: no suffix is a zero quantity and the text unchanged.
            return true;
        }
        var body = rest[..^suffix.Length];
        var start = body.Length;
        while (start > 0 && body[start - 1] is >= '0' and <= '9')
        {
            start--;
        }
        if (start == body.Length)
        {
            // parseUnit?: a suffix without digits is none.
            return false;
        }
        var n = BigInteger.Parse(body[start..], NumberStyles.None, CultureInfo.InvariantCulture);
        if (negative)
        {
            n = -n;
        }
        // durationUnits?: the signed quantity must fit an Int64; the product is an Int.
        if (n < long.MinValue || n > long.MaxValue)
        {
            return false;
        }
        units = n * factor;
        rest = body[..start];
        return true;
    }
}
