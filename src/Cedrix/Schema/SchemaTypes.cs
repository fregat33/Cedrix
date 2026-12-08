using System.Collections.Frozen;
using Cedrix.Model;

namespace Cedrix.Schema;

// The model follows spec/lean/Cedar/Validation/Types.lean lines 84 to 193 (CedarType, Qualified, EntitySchemaEntry,
// ActionSchemaEntry). Common types are inlined during resolution (Cedrix choice) and are not part of the model.

/// <summary>A type of the Cedar schema, with common types already inlined.</summary>
public abstract record SchemaType;

/// <summary>The primitive type <c>Bool</c> (spec/docs/_schema/human-readable-schema.md, "Schema types").</summary>
public sealed record BoolType : SchemaType;

/// <summary>The primitive type <c>Long</c> (spec/docs/_schema/human-readable-schema.md, "Schema types").</summary>
public sealed record LongType : SchemaType;

/// <summary>The primitive type <c>String</c> (spec/docs/_schema/human-readable-schema.md, "Schema types").</summary>
public sealed record StringType : SchemaType;

/// <summary>An entity type reference.</summary>
/// <param name="TypeName">The fully qualified entity type name, for example <c>App::User</c>.</param>
public sealed record EntityRefType(string TypeName) : SchemaType;

/// <summary>A set type, <c>Set&lt;T&gt;</c>.</summary>
/// <param name="Element">The type of the elements.</param>
public sealed record SetType(SchemaType Element) : SchemaType;

/// <summary>An extension type: <c>decimal</c>, <c>ipaddr</c>, <c>datetime</c> or <c>duration</c>.</summary>
/// <param name="Name">The unqualified name of the extension type.</param>
public sealed record ExtensionType(string Name) : SchemaType;

/// <summary>A record type. Two record types are equal when their attributes are equal by content.</summary>
public sealed record RecordType : SchemaType
{
    /// <summary>Creates a record type.</summary>
    /// <param name="attributes">The attributes by name. Copied; later changes to the argument have no effect.</param>
    public RecordType(IReadOnlyDictionary<string, AttributeType> attributes)
    {
        Guard.ThrowIfNull(attributes);
        Attributes = attributes.ToFrozenDictionary();
    }

    /// <summary>The attributes by name.</summary>
    public IReadOnlyDictionary<string, AttributeType> Attributes { get; }

    /// <inheritdoc />
    public bool Equals(RecordType? other)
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

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = 0;
        foreach (var (name, attribute) in Attributes)
        {
            hash ^= HashCode.Combine(name, attribute);
        }
        return hash;
    }
}

/// <summary>An attribute of a record type (Types.lean, Qualified).</summary>
/// <param name="Type">The type of the attribute.</param>
/// <param name="Required">False for an optional attribute (<c>name?: T</c>).</param>
public sealed record AttributeType(SchemaType Type, bool Required);

/// <summary>An entity type definition (Types.lean, EntitySchemaEntry).</summary>
/// <param name="Name">The fully qualified name of the entity type.</param>
/// <param name="MemberOfTypes">The parent entity types as declared (direct), fully qualified.</param>
/// <param name="Attributes">The attributes; empty for an enum type.</param>
/// <param name="Tags">The type of the tags, or null when the entity type has none.</param>
/// <param name="EnumIds">The allowed entity ids, non-null only for an enum entity type.</param>
public sealed record EntityTypeSchema(
    string Name,
#if NET
    IReadOnlySet<string> MemberOfTypes,
#else
    ISet<string> MemberOfTypes,
#endif
    RecordType Attributes,
    SchemaType? Tags,
    IReadOnlyList<string>? EnumIds)
{
    /// <summary>
    /// True for an <c>external entity</c> declaration: the schema uses the type without defining it
    /// (spec/docs/_schema/human-readable-schema.md, "Entity type"). Such a type has parents only.
    /// </summary>
    public bool IsExternal { get; init; }
}

/// <summary>An action definition (Types.lean, ActionSchemaEntry).</summary>
/// <param name="Uid">The action entity, for example <c>EntityUid("App::Action", "read")</c>.</param>
/// <param name="MemberOf">The parent actions as declared (direct).</param>
/// <param name="PrincipalTypes">The principal entity types, fully qualified; empty without <c>appliesTo</c>.</param>
/// <param name="ResourceTypes">The resource entity types, fully qualified; empty without <c>appliesTo</c>.</param>
/// <param name="Context">The context record type; empty when none is declared.</param>
public sealed record ActionSchema(
    EntityUid Uid,
#if NET
    IReadOnlySet<EntityUid> MemberOf,
#else
    ISet<EntityUid> MemberOf,
#endif
    IReadOnlyList<string> PrincipalTypes,
    IReadOnlyList<string> ResourceTypes,
    RecordType Context)
{
    /// <summary>
    /// True for an <c>external action</c> declaration: the schema uses the action without defining it
    /// (spec/docs/_schema/human-readable-schema.md, "Actions"). Such an action has parents only.
    /// </summary>
    public bool IsExternal { get; init; }
}
