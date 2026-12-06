using Cedrix.Model;

namespace Cedrix.Extensions;

/// <summary>
/// A Cedar datetime: a 64-bit count of milliseconds since the Unix epoch, normalised to UTC. Equality and order are
/// those of the integer, so <c>datetime("2024-10-15")</c> equals <c>datetime("2024-10-15T00:00:00Z")</c>.
/// Source: spec/lean/Cedar/Spec/Ext/Datetime.lean, Datetime (an <c>Int64</c>), Datetime.lt and Datetime.le.
/// </summary>
/// <param name="Milliseconds">Milliseconds since <c>1970-01-01T00:00:00Z</c>.</param>
public sealed record DatetimeValue(long Milliseconds) : ExtensionValue
{
    /// <summary>
    /// spec/lean/Cedar/Spec/Ext/Datetime.lean, MAX_OFFSET_SECONDS: the absolute timezone offset is below this.
    /// </summary>
    private const int MaxOffsetSeconds = 86400;

    /// <summary>
    /// Parses datetime text. Source: spec/lean/Cedar/Spec/Ext/Datetime.lean, parse: one of the forms
    /// <c>yyyy-MM-dd</c>, <c>yyyy-MM-ddTHH:mm:ssZ</c>, <c>yyyy-MM-ddTHH:mm:ss.SSSZ</c>, <c>yyyy-MM-ddTHH:mm:ss±hhmm</c>
    /// and <c>yyyy-MM-ddTHH:mm:ss.SSS±hhmm</c> (DateOnly, DateUTC, DateUTCWithMillis, DateWithOffset,
    /// DateWithOffsetAndMillis); a leap second is rejected (dateContainsLeapSeconds); the offset has exactly four
    /// digits (checkOffsetLen), minutes below 60 (tzOffsetMinsLt60) and an absolute value below MAX_OFFSET_SECONDS;
    /// the result must fit an <c>Int64</c> (datetime?).
    /// </summary>
    /// <param name="text">The text. Must not be null.</param>
    /// <returns>The datetime, or null when the text is invalid.</returns>
    public static DatetimeValue? Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        // The field widths and ranges below belong to the Std.Time patterns named in Datetime.lean, which are not in
        // spec/. Taken from spec/docs/_policies/syntax-datatypes.md, "datetime" (examples; the range runs from year
        // 0000 to 9999, so the year has exactly four digits) and syntax-operators.md, "datetime()".
        if (text.Length < 10
            || !Digits(text, 0, 4, out var year)
            || text[4] != '-'
            || !Digits(text, 5, 2, out var month)
            || text[7] != '-'
            || !Digits(text, 8, 2, out var day))
        {
            return null;
        }
        // Cedrix choice: a month outside 1 to 12 or a day that does not exist in its month (proleptic Gregorian,
        // year 0 a leap year) is rejected.
        if (month is < 1 or > 12 || day < 1 || day > DaysInMonth(year, month))
        {
            return null;
        }
        long hour = 0, minute = 0, second = 0, millis = 0, offsetSeconds = 0;
        if (text.Length != 10)
        {
            if (text.Length < 20
                || text[10] != 'T'
                || !Digits(text, 11, 2, out hour)
                || text[13] != ':'
                || !Digits(text, 14, 2, out minute)
                || text[16] != ':'
                || !Digits(text, 17, 2, out second))
            {
                return null;
            }
            // dateContainsLeapSeconds: seconds "60" are rejected. Hours above 23, minutes and seconds above 59 are not
            // valid clock fields (spec/docs/_policies/syntax-datatypes.md, "datetime": "an instant of time").
            if (hour > 23 || minute > 59 || second > 59)
            {
                return null;
            }
            var pos = 19;
            if (text[pos] == '.')
            {
                if (!Digits(text, pos + 1, 3, out millis))
                {
                    return null;
                }
                pos += 4;
            }
            if (pos == text.Length)
            {
                // DateUTC and the other forms all end with a zone designator.
                return null;
            }
            if (text[pos] == 'Z')
            {
                if (pos + 1 != text.Length)
                {
                    return null;
                }
            }
            else if (text[pos] is '+' or '-')
            {
                // checkOffsetLen: exactly four digits; tzOffsetMinsLt60: minutes below 60.
                if (pos + 5 != text.Length
                    || !Digits(text, pos + 1, 2, out var offsetHours)
                    || !Digits(text, pos + 3, 2, out var offsetMinutes)
                    || offsetMinutes >= 60)
                {
                    return null;
                }
                offsetSeconds = (offsetHours * 3600) + (offsetMinutes * 60);
                // parse: the absolute offset must be below MAX_OFFSET_SECONDS.
                if (offsetSeconds >= MaxOffsetSeconds)
                {
                    return null;
                }
                if (text[pos] == '-')
                {
                    offsetSeconds = -offsetSeconds;
                }
            }
            else
            {
                return null;
            }
        }
        // parse: the zoned time is normalised to UTC (local time minus the offset); datetime? checks Int64 range.
        var value = ((Int128)DaysFromCivil(year, month, day) * DurationValue.MillisecondsPerDay)
            + (hour * DurationValue.MillisecondsPerHour)
            + (minute * DurationValue.MillisecondsPerMinute)
            + (second * DurationValue.MillisecondsPerSecond)
            + millis
            - (offsetSeconds * DurationValue.MillisecondsPerSecond);
        if (value < long.MinValue || value > long.MaxValue)
        {
            return null;
        }
        return new DatetimeValue((long)value);
    }

    private static bool Digits(string s, int start, int count, out long value)
    {
        value = 0;
        if (start + count > s.Length)
        {
            return false;
        }
        for (var i = start; i < start + count; i++)
        {
            var c = s[i];
            if (c is < '0' or > '9')
            {
                return false;
            }
            value = (value * 10) + (c - '0');
        }
        return true;
    }

    private static long DaysInMonth(long year, long month)
    {
        var leap = (year % 4 == 0 && year % 100 != 0) || year % 400 == 0;
        return month switch
        {
            2 => leap ? 29 : 28,
            4 or 6 or 9 or 11 => 30,
            _ => 31,
        };
    }

    /// <summary>Days from 1970-01-01 to the given proleptic Gregorian date (year 0 to 9999).</summary>
    private static long DaysFromCivil(long year, long month, long day)
    {
        var y = month <= 2 ? year - 1 : year;
        var era = (y >= 0 ? y : y - 399) / 400;
        var yoe = y - (era * 400);
        var doy = ((153 * (month > 2 ? month - 3 : month + 9)) + 2) / 5 + day - 1;
        var doe = (yoe * 365) + (yoe / 4) - (yoe / 100) + doy;
        return (era * 146097) + doe - 719468;
    }
}
