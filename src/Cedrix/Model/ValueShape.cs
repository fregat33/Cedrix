namespace Cedrix.Model;

/// <summary>
/// What a schema says about the JSON form of a value, as far as the reader needs it: where an entity reference or an
/// extension value may be written in the implicit form.
/// Source: spec/docs/_auth/entities-syntax.md, "Schema-based parsing" (Cedrix choice).
/// </summary>
internal abstract record ValueShape;

/// <summary>No information: the value is read as without a schema.</summary>
internal sealed record AnyShape : ValueShape
{
    /// <summary>The only instance.</summary>
    public static readonly AnyShape Instance = new();
}

/// <summary>An entity reference: <c>{"type": ..., "id": ...}</c> without <c>__entity</c> is allowed.</summary>
internal sealed record EntityShape : ValueShape
{
    /// <summary>The only instance.</summary>
    public static readonly EntityShape Instance = new();
}

/// <summary>
/// An extension value of constructor <paramref name="Function"/> (<c>decimal</c>, <c>ip</c>, <c>datetime</c> or
/// <c>duration</c>): <c>{"fn", "arg"}</c> without <c>__extn</c> and a bare string are allowed.
/// </summary>
internal sealed record ExtensionShape(string Function) : ValueShape;

/// <summary>A set whose elements have the shape <paramref name="Element"/>.</summary>
internal sealed record SetShape(ValueShape Element) : ValueShape;

/// <summary>A record; an attribute without an entry is read as without a schema.</summary>
internal sealed record RecordShape(IReadOnlyDictionary<string, ValueShape> Attributes) : ValueShape;
