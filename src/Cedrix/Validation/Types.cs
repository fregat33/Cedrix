using System.Collections.Frozen;
using S = Cedrix.Schema;

namespace Cedrix.Validation;

// The types of the typechecker: spec/lean/Cedar/Validation/Types.lean, BoolType, ExtType, Qualified, CedarType.

/// <summary>spec/lean/Cedar/Validation/Types.lean, BoolType.</summary>
internal enum BoolKind
{
    AnyBool,
    True,
    False,
}

/// <summary>spec/lean/Cedar/Validation/Types.lean, CedarType.</summary>
internal abstract record CedarType
{
    public static readonly CedarType AnyBool = new BoolCedarType(BoolKind.AnyBool);
    public static readonly CedarType True = new BoolCedarType(BoolKind.True);
    public static readonly CedarType False = new BoolCedarType(BoolKind.False);
    public static readonly CedarType Int = new IntCedarType();
    public static readonly CedarType String = new StringCedarType();

    public static CedarType Bool(BoolKind kind) => kind switch
    {
        BoolKind.True => True,
        BoolKind.False => False,
        _ => AnyBool,
    };

    /// <summary>
    /// A schema type as a typechecker type: <c>Bool</c> is <c>anyBool</c>, the other forms map one to one
    /// (spec/lean/Cedar/Validation/Types.lean, CedarType; the schema stores only <c>anyBool</c>).
    /// </summary>
    public static CedarType FromSchema(S.SchemaType type) => type switch
    {
        S.BoolType => AnyBool,
        S.LongType => Int,
        S.StringType => String,
        S.EntityRefType e => new EntityCedarType(e.TypeName),
        S.SetType s => new SetCedarType(FromSchema(s.Element)),
        S.RecordType r => FromSchema(r),
        S.ExtensionType x => new ExtCedarType(x.Name),
        _ => throw new ArgumentOutOfRangeException(nameof(type), type.GetType().Name),
    };

    public static RecordCedarType FromSchema(S.RecordType record) =>
        new(record.Attributes.ToDictionary(
            a => a.Key,
            a => new QualifiedType(FromSchema(a.Value.Type), a.Value.Required),
            StringComparer.Ordinal));

    /// <summary>A short display form for error messages.</summary>
    public abstract string Show();
}

internal sealed record BoolCedarType(BoolKind Kind) : CedarType
{
    public override string Show() => Kind switch
    {
        BoolKind.True => "True",
        BoolKind.False => "False",
        _ => "Bool",
    };
}

internal sealed record IntCedarType : CedarType
{
    public override string Show() => "Long";
}

internal sealed record StringCedarType : CedarType
{
    public override string Show() => "String";
}

internal sealed record EntityCedarType(string EntityType) : CedarType
{
    public override string Show() => EntityType;
}

internal sealed record SetCedarType(CedarType Element) : CedarType
{
    public override string Show() => "Set<" + Element.Show() + ">";
}

/// <summary>spec/lean/Cedar/Validation/Types.lean, ExtType: <c>decimal</c>, <c>ipaddr</c>, <c>datetime</c>, <c>duration</c>.</summary>
internal sealed record ExtCedarType(string Name) : CedarType
{
    public override string Show() => Name;
}

/// <summary>spec/lean/Cedar/Validation/Types.lean, Qualified: an optional or a required attribute type.</summary>
internal sealed record QualifiedType(CedarType Type, bool Required);

/// <summary>spec/lean/Cedar/Validation/Types.lean, RecordType: a map from attribute to qualified type.</summary>
internal sealed record RecordCedarType : CedarType
{
    public static readonly RecordCedarType Empty = new(new Dictionary<string, QualifiedType>());

    public RecordCedarType(IReadOnlyDictionary<string, QualifiedType> attributes) =>
        Attributes = attributes.ToFrozenDictionary(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, QualifiedType> Attributes { get; }

    // Map equality is equality of the key-value lists (Types.lean, decAttrQualifiedCedarTypeMap).
    public bool Equals(RecordCedarType? other)
    {
        if (other is null || other.Attributes.Count != Attributes.Count)
        {
            return false;
        }
        foreach (var (name, attribute) in Attributes)
        {
            if (!other.Attributes.TryGetValue(name, out var o) || !attribute.Equals(o))
            {
                return false;
            }
        }
        return true;
    }

    public override int GetHashCode()
    {
        var hash = 0;
        foreach (var (name, attribute) in Attributes)
        {
            hash ^= HashCode.Combine(name, attribute);
        }
        return hash;
    }

    public override string Show() =>
        "{" + string.Join(", ", Attributes.OrderBy(a => a.Key, StringComparer.Ordinal)
            .Select(a => a.Key + (a.Value.Required ? "" : "?") + ": " + a.Value.Type.Show())) + "}";
}

/// <summary>spec/lean/Cedar/Validation/Subtyping.lean: least upper bound and subtyping.</summary>
internal static class Subtyping
{
    /// <summary>spec/lean/Cedar/Validation/Subtyping.lean, lubBool.</summary>
    private static BoolKind LubBool(BoolKind b1, BoolKind b2) => b1 == b2 ? b1 : BoolKind.AnyBool;

    /// <summary>
    /// spec/lean/Cedar/Validation/Subtyping.lean, lub?: booleans join, sets and records recurse, every other pair
    /// must be equal. Null when there is no least upper bound.
    /// </summary>
    public static CedarType? Lub(CedarType t1, CedarType t2)
    {
        switch (t1, t2)
        {
            case (BoolCedarType b1, BoolCedarType b2):
                return CedarType.Bool(LubBool(b1.Kind, b2.Kind));
            case (SetCedarType s1, SetCedarType s2):
                return Lub(s1.Element, s2.Element) is { } e ? new SetCedarType(e) : null;
            case (RecordCedarType r1, RecordCedarType r2):
                return LubRecord(r1, r2);
            default:
                return t1.Equals(t2) ? t1 : null;
        }
    }

    /// <summary>
    /// spec/lean/Cedar/Validation/Subtyping.lean, lubRecordType and lubQualifiedType: the same keys, each with the
    /// same qualifier and a least upper bound of the types.
    /// </summary>
    private static RecordCedarType? LubRecord(RecordCedarType r1, RecordCedarType r2)
    {
        if (r1.Attributes.Count != r2.Attributes.Count)
        {
            return null;
        }
        var result = new Dictionary<string, QualifiedType>(StringComparer.Ordinal);
        foreach (var (name, q1) in r1.Attributes)
        {
            if (!r2.Attributes.TryGetValue(name, out var q2) || q1.Required != q2.Required)
            {
                return null;
            }
            if (Lub(q1.Type, q2.Type) is not { } t)
            {
                return null;
            }
            result[name] = new QualifiedType(t, q1.Required);
        }
        return new RecordCedarType(result);
    }

    /// <summary>spec/lean/Cedar/Validation/Subtyping.lean, subty: the least upper bound exists and is the second type.</summary>
    public static bool IsSubtype(CedarType t1, CedarType t2) => Lub(t1, t2) is { } t && t.Equals(t2);
}
