using System.Buffers;
using Cedrix.Syntax;

namespace Cedrix.Evaluation;

/// <summary>
/// The <c>like</c> operator. Source: spec/lean/Cedar/Spec/Wildcard.lean, wildcardMatch.
/// The text is compared as a list of characters (Lean <c>String.toList</c>: Unicode scalar values), so a
/// surrogate pair of the .NET string is one code point; a lone surrogate is kept as its value, as the parser
/// keeps it in a pattern.
/// </summary>
internal static class Wildcard
{
    /// <summary>
    /// spec/lean/Cedar/Spec/Wildcard.lean, wildcardMatchIdx, computed bottom-up instead of memoised:
    /// <c>m(i, j)</c> is whether text[i..] matches pattern[j..].
    /// </summary>
    public static bool Match(string text, IReadOnlyList<PatternElement> pattern)
    {
        const int StackLimit = 256;

        // Without a surrogate every char is a code point and the string is indexed directly.
        var hasSurrogate = false;
        foreach (var c in text)
        {
            if (char.IsSurrogate(c))
            {
                hasSurrogate = true;
                break;
            }
        }

        int[]? rentedCodes = null;
        try
        {
            if (!hasSurrogate)
            {
                return Run(text, default, text.Length, pattern);
            }

            Span<int> codes = text.Length <= StackLimit
                ? stackalloc int[StackLimit]
                : (rentedCodes = ArrayPool<int>.Shared.Rent(text.Length));
            var count = CodePoints(text, codes);
            return Run(text, codes, count, pattern);
        }
        finally
        {
            if (rentedCodes is not null)
            {
                ArrayPool<int>.Shared.Return(rentedCodes);
            }
        }
    }

    /// <summary>
    /// The bottom-up rows over <paramref name="n"/> code points: <paramref name="codes"/> when the text has a
    /// surrogate, else the chars of <paramref name="text"/>.
    /// </summary>
    private static bool Run(string text, ReadOnlySpan<int> codes, int n, IReadOnlyList<PatternElement> pattern)
    {
        const int StackLimit = 256;
        var direct = codes.IsEmpty && n == text.Length;
        var m = pattern.Count;

        bool[]? rentedRows = null;
        try
        {
            // next[j] holds m(i + 1, j); current[j] holds m(i, j).
            Span<bool> rows = m + 1 <= StackLimit
                ? stackalloc bool[2 * StackLimit]
                : (rentedRows = ArrayPool<bool>.Shared.Rent(2 * (m + 1)));
            var next = rows.Slice(0, m + 1);
            var current = rows.Slice(m + 1, m + 1);
            return Rows(text, codes, direct, n, pattern, next, current);
        }
        finally
        {
            if (rentedRows is not null)
            {
                ArrayPool<bool>.Shared.Return(rentedRows);
            }
        }
    }

    private static bool Rows(
        string text, ReadOnlySpan<int> codes, bool direct, int n, IReadOnlyList<PatternElement> pattern,
        Span<bool> next, Span<bool> current)
    {
        var m = pattern.Count;

        // Row i = n (end of text): m(n, m) = true; m(n, j) = pattern[j] is star && m(n, j + 1).
        next[m] = true;
        for (var j = m - 1; j >= 0; j--)
        {
            next[j] = pattern[j] is PatternWildcard && next[j + 1];
        }

        for (var i = n - 1; i >= 0; i--)
        {
            // j = pattern.length: r := i = text.length, false here.
            current[m] = false;
            for (var j = m - 1; j >= 0; j--)
            {
                current[j] = pattern[j] switch
                {
                    // star: m(i, j + 1) || m(i + 1, j).
                    PatternWildcard => current[j + 1] || next[j],
                    // justChar: charMatch && m(i + 1, j + 1).
                    PatternChar c => c.CodePoint == (direct ? text[i] : codes[i]) && next[j + 1],
                    _ => false,
                };
            }
            var swap = next;
            next = current;
            current = swap;
        }
        return next[0];
    }

    private static int CodePoints(string text, Span<int> codes)
    {
        var count = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                codes[count++] = char.ConvertToUtf32(c, text[i + 1]);
                i++;
            }
            else
            {
                codes[count++] = c;
            }
        }
        return count;
    }
}
