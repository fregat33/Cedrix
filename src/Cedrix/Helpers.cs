using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text;

// Internal helpers for methods that not every target framework of the library has.
namespace Cedrix;

/// <summary>
/// Methods netstandard2.0 lacks. A call site has one form on both targets: where net10.0 has an instance method of
/// the same shape, the compiler binds to that method and not to the one here.
/// </summary>
internal static class CompatExtensions
{
    public static bool TryAdd<TKey, TValue>(this Dictionary<TKey, TValue> dictionary, TKey key, TValue value)
        where TKey : notnull
    {
        if (dictionary.ContainsKey(key))
        {
            return false;
        }
        dictionary.Add(key, value);
        return true;
    }

    public static void Deconstruct<TKey, TValue>(this KeyValuePair<TKey, TValue> pair, out TKey key, out TValue value)
    {
        key = pair.Key;
        value = pair.Value;
    }

    public static bool StartsWith(this string text, char value) => text.Length > 0 && text[0] == value;

    public static string[] Split(this string text, string separator) => text.Split([separator], StringSplitOptions.None);

    public static ReadOnlyCollection<T> AsReadOnly<T>(this T[] array) => Array.AsReadOnly(array);

    public static HashSet<T> ToHashSet<T>(this IEnumerable<T> source) => new(source);

    public static IEnumerable<(TFirst First, TSecond Second)> Zip<TFirst, TSecond>(
        this IEnumerable<TFirst> first,
        IEnumerable<TSecond> second) => first.Zip(second, (a, b) => (a, b));

    public static StringBuilder AppendJoin(this StringBuilder builder, string separator, IEnumerable<string> values) =>
        builder.Append(string.Join(separator, values));

    /// <summary>A capacity hint only: netstandard2.0 cannot reserve room in a set, so nothing happens there.</summary>
    public static void EnsureCapacity<T>(this HashSet<T> set, int capacity)
    {
    }
}

/// <summary>Compares objects by reference.</summary>
internal sealed class ByReferenceComparer : IEqualityComparer<object>
{
    public static readonly ByReferenceComparer Instance = new();

    public new bool Equals(object? x, object? y) => ReferenceEquals(x, y);

    public int GetHashCode(object obj) => RuntimeHelpers.GetHashCode(obj);
}

internal static class Guard
{
    public static void ThrowIfNull(
        [NotNull] object? argument,
        [CallerArgumentExpression(nameof(argument))] string? paramName = null)
    {
        if (argument is null)
        {
            throw new ArgumentNullException(paramName);
        }
    }
}

/// <summary>Int64 operations that report an overflow as false, without exceptions.</summary>
internal static class CheckedMath
{
    public static bool TryAdd(long a, long b, out long result)
    {
        result = unchecked(a + b);
        // Overflow: both operands have the sign the result does not have.
        return ((a ^ result) & (b ^ result)) >= 0;
    }

    public static bool TrySubtract(long a, long b, out long result)
    {
        result = unchecked(a - b);
        // Overflow: the operands differ in sign and the result does not have the sign of the first.
        return ((a ^ b) & (a ^ result)) >= 0;
    }

    public static bool TryMultiply(long a, long b, out long result)
    {
        result = unchecked(a * b);
        if (a == 0)
        {
            return true;
        }
        // -1 * MinValue is tested first: the division below would throw for it.
        return !(a == -1 && b == long.MinValue) && result / a == b;
    }
}

internal static class StackGuard
{
    /// <summary>True when enough execution stack is left for another level of recursion.</summary>
    public static bool TryEnsureSufficientExecutionStack()
    {
#if NETSTANDARD2_0
        try
        {
            RuntimeHelpers.EnsureSufficientExecutionStack();
            return true;
        }
        catch (InsufficientExecutionStackException)
        {
            return false;
        }
#else
        return RuntimeHelpers.TryEnsureSufficientExecutionStack();
#endif
    }
}
