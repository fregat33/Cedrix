namespace Cedrix.Model;

/// <summary>
/// The data of one entity.
/// Source: spec/lean/Cedar/Spec/Entities.lean, EntityData (attrs, ancestors, tags).
/// </summary>
/// <param name="Uid">The entity identifier.</param>
/// <param name="Attributes">The attributes.</param>
/// <param name="Ancestors">
/// The transitive closure of the parents (spec/docs/_policies/syntax-operators.md, "in": "The in operator is transitive.").
/// A parent that is no entity of the loaded text stays in the set.
/// </param>
/// <param name="Tags">The tags; empty when the entity has none.</param>
public sealed record Entity(
    EntityUid Uid,
    RecordValue Attributes,
#if NET
    IReadOnlySet<EntityUid> Ancestors,
#else
    ISet<EntityUid> Ancestors,
#endif
    RecordValue Tags);
