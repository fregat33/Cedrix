using Cedrix.Model;

namespace Cedrix.Validation;

/// <summary>
/// The orders of the Lean model, used to enumerate the request environments in the order of the specification.
/// </summary>
internal static class LeanOrder
{
    /// <summary>
    /// spec/lean/Cedar/Spec/Value.lean, Name.lt (line 226): <c>(a.id :: a.path) &lt; (b.id :: b.path)</c>. A type name
    /// <c>A::B::C</c> is the list <c>[C, A, B]</c> (the last segment, then the namespace path in order); lists compare
    /// lexicographically, element by element, a proper prefix first; each segment is a Lean <c>String</c>, compared by
    /// code point.
    /// </summary>
    public static IComparer<string> EntityTypes { get; } = new EntityTypeComparer();

    /// <summary>
    /// spec/lean/Cedar/Spec/Value.lean, EntityUID.lt (line 235): by type (<see cref="EntityTypes"/>), then by
    /// <c>eid</c>, a Lean <c>String</c>, compared by code point.
    /// </summary>
    public static IComparer<EntityUid> EntityUids { get; } = new EntityUidComparer();

    private sealed class EntityTypeComparer : IComparer<string>
    {
        public int Compare(string? x, string? y)
        {
            var a = Segments(x!);
            var b = Segments(y!);
            var n = Math.Min(a.Length, b.Length);
            for (var i = 0; i < n; i++)
            {
                var c = CompareCodePoints(a[i], b[i]);
                if (c != 0)
                {
                    return c;
                }
            }
            return a.Length.CompareTo(b.Length);
        }

        /// <summary>The list <c>id :: path</c> of the name.</summary>
        private static string[] Segments(string name)
        {
            var parts = name.Split("::");
            var result = new string[parts.Length];
            result[0] = parts[^1];
            Array.Copy(parts, 0, result, 1, parts.Length - 1);
            return result;
        }
    }

    private sealed class EntityUidComparer : IComparer<EntityUid>
    {
        public int Compare(EntityUid? x, EntityUid? y)
        {
            var c = EntityTypes.Compare(x!.Type, y!.Type);
            return c != 0 ? c : CompareCodePoints(x.Id, y.Id);
        }
    }

    /// <summary>Lean <c>String</c> order: by Unicode code point; a lone surrogate counts as its own value.</summary>
    private static int CompareCodePoints(string a, string b)
    {
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            var (ca, la) = Next(a, i);
            var (cb, lb) = Next(b, j);
            if (ca != cb)
            {
                return ca < cb ? -1 : 1;
            }
            i += la;
            j += lb;
        }
        return (a.Length - i).CompareTo(b.Length - j);
    }

    private static (int CodePoint, int Length) Next(string s, int i) =>
        char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])
            ? (char.ConvertToUtf32(s[i], s[i + 1]), 2)
            : (s[i], 1);
}
