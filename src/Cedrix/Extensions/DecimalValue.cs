using System.Numerics;
using Cedrix.Model;

namespace Cedrix.Extensions;

/// <summary>
/// A Cedar decimal: a 64-bit integer holding the value times 10^4. Equality and order are those of the integer,
/// so <c>decimal("1.0")</c> equals <c>decimal("1.00")</c>.
/// Source: spec/lean/Cedar/Spec/Ext/Decimal.lean, Decimal (an <c>Int64</c>) and DECIMAL_DIGITS.
/// </summary>
/// <param name="Scaled">The value times 10^4.</param>
public sealed record DecimalValue(long Scaled) : ExtensionValue
{
    /// <summary>The number of digits after the point. Source: spec/lean/Cedar/Spec/Ext/Decimal.lean, DECIMAL_DIGITS.</summary>
    public const int Digits = 4;

    /// <summary>
    /// Parses decimal text. Source: spec/lean/Cedar/Spec/Ext/Decimal.lean, parse: the text splits on <c>.</c> into
    /// exactly two parts; the left is an optional <c>-</c> and digits (<c>-</c> alone is rejected), the right is 1 to 4
    /// digits; the value is <c>l*10^4 ± r*10^(4-len)</c> and must fit an <c>Int64</c> (Decimal.decimal?).
    /// </summary>
    /// <param name="text">The text. Must not be null.</param>
    /// <returns>The decimal, or null when the text is invalid.</returns>
    public static DecimalValue? Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var parts = text.Split('.');
        if (parts.Length != 2 || parts[0] == "-")
        {
            return null;
        }
        var left = parts[0];
        var right = parts[1];
        if (right.Length is < 1 or > Digits)
        {
            return null;
        }
        // spec/lean/Cedar/Spec/Ext/Util.lean, toInt?' and toNat?' (String.toInt?: an optional leading '-', then a
        // non-empty run of ASCII digits; '_' is rejected).
        var negative = left.StartsWith('-');
        var leftDigits = negative ? left[1..] : left;
        if (!IsDigits(leftDigits) || !IsDigits(right))
        {
            return null;
        }
        var l = BigInteger.Parse(leftDigits, System.Globalization.CultureInfo.InvariantCulture);
        var r = BigInteger.Parse(right, System.Globalization.CultureInfo.InvariantCulture);
        var scaledLeft = (negative ? -l : l) * BigInteger.Pow(10, Digits);
        var scaledRight = r * BigInteger.Pow(10, Digits - right.Length);
        var value = negative ? scaledLeft - scaledRight : scaledLeft + scaledRight;
        // spec/lean/Cedar/Spec/Ext/Decimal.lean, decimal? (Int64.ofInt?): out of range is none.
        if (value < long.MinValue || value > long.MaxValue)
        {
            return null;
        }
        return new DecimalValue((long)value);
    }

    private static bool IsDigits(string s)
    {
        if (s.Length == 0)
        {
            return false;
        }
        foreach (var c in s)
        {
            if (c is < '0' or > '9')
            {
                return false;
            }
        }
        return true;
    }
}
