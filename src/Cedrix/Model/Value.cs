using System.Collections.ObjectModel;

namespace Cedrix.Model;

/// <summary>
/// A Cedar value. Equality is structural.
/// Source: spec/lean/Cedar/Spec/Value.lean, Value.
/// </summary>
public abstract record Value;

/// <summary>A Boolean value. Source: spec/lean/Cedar/Spec/Value.lean, Prim.bool.</summary>
/// <param name="Value">The Boolean.</param>
public sealed record BoolValue(bool Value) : Value;

/// <summary>A 64-bit integer value. Source: spec/lean/Cedar/Spec/Value.lean, Prim.int.</summary>
/// <param name="Value">The integer.</param>
public sealed record LongValue(long Value) : Value;

/// <summary>A string value. Source: spec/lean/Cedar/Spec/Value.lean, Prim.string.</summary>
/// <param name="Value">The string.</param>
public sealed record StringValue(string Value) : Value;

/// <summary>An entity reference value. Source: spec/lean/Cedar/Spec/Value.lean, Prim.entityUID.</summary>
/// <param name="Uid">The referenced entity.</param>
public sealed record EntityValue(EntityUid Uid) : Value;

/// <summary>
/// A set value. Elements are distinct; equality and hash ignore order.
/// Source: spec/lean/Cedar/Data/Set.lean, Set.make (sorts and removes duplicates), and Value.set.
/// </summary>
public sealed record SetValue : Value
{
    private readonly HashSet<Value> _lookup;

    /// <summary>Creates a set from <paramref name="elements"/>; duplicates are dropped.</summary>
    /// <param name="elements">The elements. Must not be null.</param>
    public SetValue(IEnumerable<Value> elements)
    {
        ArgumentNullException.ThrowIfNull(elements);
        var list = new List<Value>();
        _lookup = new HashSet<Value>();
        foreach (var element in elements)
        {
            ArgumentNullException.ThrowIfNull(element);
            if (_lookup.Add(element))
            {
                list.Add(element);
            }
        }
        Elements = new ReadOnlyCollection<Value>(list);
    }

    /// <summary>The distinct elements, in first-seen order.</summary>
    public IReadOnlyList<Value> Elements { get; }

    /// <summary>The number of distinct elements.</summary>
    public int Count => Elements.Count;

    /// <summary>True when the set contains <paramref name="value"/>.</summary>
    /// <param name="value">The value to look for.</param>
    /// <returns>Whether the value is an element.</returns>
    public bool Contains(Value value) => _lookup.Contains(value);

    /// <inheritdoc />
    public bool Equals(SetValue? other) =>
        other is not null && (ReferenceEquals(this, other) || (Count == other.Count && _lookup.SetEquals(other._lookup)));

    /// <inheritdoc />
    public override int GetHashCode()
    {
        // Order-independent: a sum of element hashes.
        var hash = 17;
        foreach (var element in Elements)
        {
            hash = unchecked(hash + element.GetHashCode());
        }
        return hash;
    }
}

/// <summary>
/// A record value. Attributes are sorted by key in ordinal order; equality and hash ignore source order.
/// Source: spec/lean/Cedar/Data/Map.lean, Map.make (sorts by key), and Value.record.
/// </summary>
public sealed record RecordValue : Value
{
    private readonly Dictionary<string, Value> _lookup;

    /// <summary>Creates a record from <paramref name="attributes"/>.</summary>
    /// <param name="attributes">The attributes. Must not be null and must not repeat a key.</param>
    public RecordValue(IEnumerable<KeyValuePair<string, Value>> attributes)
    {
        ArgumentNullException.ThrowIfNull(attributes);
        _lookup = new Dictionary<string, Value>(StringComparer.Ordinal);
        foreach (var pair in attributes)
        {
            ArgumentNullException.ThrowIfNull(pair.Value);
            if (!_lookup.TryAdd(pair.Key, pair.Value))
            {
                throw new ArgumentException($"Duplicate attribute key \"{pair.Key}\".", nameof(attributes));
            }
        }
        var sorted = _lookup.ToList();
        sorted.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
        Attributes = new ReadOnlyCollection<KeyValuePair<string, Value>>(sorted);
    }

    /// <summary>The empty record.</summary>
    public static RecordValue Empty { get; } = new(Array.Empty<KeyValuePair<string, Value>>());

    /// <summary>The attributes sorted by key in ordinal order.</summary>
    public IReadOnlyList<KeyValuePair<string, Value>> Attributes { get; }

    /// <summary>The number of attributes.</summary>
    public int Count => Attributes.Count;

    /// <summary>Looks up an attribute.</summary>
    /// <param name="key">The attribute key.</param>
    /// <param name="value">The value when found.</param>
    /// <returns>True when the attribute exists.</returns>
    public bool TryGetValue(string key, out Value? value) => _lookup.TryGetValue(key, out value);

    /// <inheritdoc />
    public bool Equals(RecordValue? other)
    {
        if (other is null || Count != other.Count)
        {
            return false;
        }
        if (ReferenceEquals(this, other))
        {
            return true;
        }
        for (var i = 0; i < Attributes.Count; i++)
        {
            if (Attributes[i].Key != other.Attributes[i].Key || !Attributes[i].Value.Equals(other.Attributes[i].Value))
            {
                return false;
            }
        }
        return true;
    }

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var pair in Attributes)
        {
            hash.Add(pair.Key, StringComparer.Ordinal);
            hash.Add(pair.Value);
        }
        return hash.ToHashCode();
    }
}

/// <summary>
/// An extension value (decimal, ip, datetime, duration). The concrete types live in the <c>Extensions</c> module.
/// Source: spec/lean/Cedar/Spec/Value.lean, Value.ext.
/// </summary>
public abstract record ExtensionValue : Value;

/// <summary>
/// An extension value as written in JSON, not yet interpreted. The loaders no longer produce it: <c>decimal</c>,
/// <c>ip</c>, <c>datetime</c> and <c>duration</c> are all resolved while reading (Cedrix choice); the type stays
/// for tests. Source: spec/docs/_auth/entities-syntax.md, "__extn" form.
/// </summary>
/// <param name="Function">The constructor function name, for example <c>ip</c>.</param>
/// <param name="Argument">The argument text.</param>
public sealed record UnresolvedExtensionValue(string Function, string Argument) : ExtensionValue;
