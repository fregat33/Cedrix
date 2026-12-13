using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Cedrix.Extensions;
using Cedrix.Model;
using Cedrix.Schema;
using Cedrix.Validation;

namespace Cedrix;

/// <summary>
/// An immutable set of entities, loaded from the entities JSON format or built from entity objects.
/// Source: spec/docs/_auth/entities-syntax.md; spec/lean/Cedar/Spec/Entities.lean, Entities.
/// </summary>
public sealed class EntityStore
{
    private readonly Dictionary<EntityUid, Entity> _entities;

    private EntityStore(Dictionary<EntityUid, Entity> entities)
    {
        _entities = entities;
    }

    /// <summary>The number of entities.</summary>
    public int Count => _entities.Count;

    /// <summary>Loads an entities JSON text: an array of entity objects.</summary>
    /// <param name="json">The JSON text. Must not be null.</param>
    /// <returns>The store, or one diagnostic on the first error.</returns>
    public static Result<EntityStore> FromJson(string json) => Load(json, null);

    /// <summary>
    /// Loads an entities JSON text against a schema: entity references and extension values may be written in the
    /// implicit form (spec/docs/_auth/entities-syntax.md, "Schema-based parsing"); every schema action that the text
    /// does not list is added with no attributes, no tags and the ancestors of the schema (Cedrix choice); the
    /// store is validated as spec/lean/Cedar/Validation/RequestEntityValidator.lean, validateEntities does (Cedrix
    /// choice). When the schema has external declarations, an entity of an external entity type is refused, and the
    /// check that every schema action exists is not applied
    /// (spec/lean/Cedar/Validation/PartialRequestEntityValidator.lean, validateEntities).
    /// </summary>
    /// <param name="json">The JSON text. Must not be null.</param>
    /// <param name="schema">The schema. Must not be null.</param>
    /// <returns>The store, or one diagnostic on the first error or the first validation failure.</returns>
    public static Result<EntityStore> FromJson(string json, CedarSchema schema)
    {
        Guard.ThrowIfNull(schema);
        return Load(json, schema);
    }

    /// <summary>Builds a store from entity objects, with the checks of <see cref="FromJson(string)"/>.</summary>
    /// <remarks>
    /// The values are taken as given: nothing is converted, and an <see cref="UnresolvedExtensionValue"/> anywhere in
    /// attributes or tags is refused. <see cref="Entity.Ancestors"/> is read as the direct parents and closed over the
    /// given entities; input that is already closed gives the same store. The input is enumerated once, and the store
    /// keeps none of the caller's sets.
    /// </remarks>
    /// <param name="entities">The entities. Must not be null and must not hold null.</param>
    /// <returns>The store, or one diagnostic on the first error.</returns>
    public static Result<EntityStore> FromEntities(IEnumerable<Entity> entities) => Build(entities, null);

    /// <summary>
    /// Builds a store from entity objects against a schema, with the checks of
    /// <see cref="FromJson(string, CedarSchema)"/>: every schema action that the input does not list is added, and the
    /// store is validated against the schema. An entity of an external entity type is refused, as in
    /// <see cref="FromJson(string, CedarSchema)"/>.
    /// </summary>
    /// <remarks>
    /// The values are taken as given: nothing is converted to the type the schema names, so a value of another type (a
    /// string where the schema has an extension type, a record where it has an entity) fails validation, and an
    /// <see cref="UnresolvedExtensionValue"/> anywhere in attributes or tags is refused.
    /// <see cref="Entity.Ancestors"/> is read as the direct parents and closed over the given entities and the schema
    /// actions; input that is already closed gives the same store. The input is enumerated once, and the store keeps
    /// none of the caller's sets.
    /// </remarks>
    /// <param name="entities">The entities. Must not be null and must not hold null.</param>
    /// <param name="schema">The schema. Must not be null.</param>
    /// <returns>The store, or one diagnostic on the first error or the first validation failure.</returns>
    public static Result<EntityStore> FromEntities(IEnumerable<Entity> entities, CedarSchema schema)
    {
        Guard.ThrowIfNull(schema);
        return Build(entities, schema);
    }

    private static Result<EntityStore> Load(string json, CedarSchema? schema)
    {
        Guard.ThrowIfNull(json);
        using var document = JsonValueReader.ParseDocument(json, out var syntaxError);
        if (document is null)
        {
            return Result<EntityStore>.Failure(syntaxError!);
        }
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Array)
        {
            // Cedrix choice: the root is an array.
            return Result<EntityStore>.Failure(new Diagnostic("The entities text must be a JSON array.", 0, 0));
        }

        return Assemble(ReadEntities(root, schema), schema);
    }

    /// <summary>Reads the entities of the array one by one, as the caller enumerates.</summary>
    private static IEnumerable<RawEntity> ReadEntities(JsonElement root, CedarSchema? schema)
    {
        var shapes = new Dictionary<string, (ValueShape?, ValueShape?)>(StringComparer.Ordinal);
        Func<EntityUid, (ValueShape?, ValueShape?)>? shapeOf = schema is null ? null : uid => ShapesOf(uid.Type, schema, shapes);
        var index = 0;
        foreach (var item in root.EnumerateArray())
        {
            // Cedrix choice: __extn values are resolved while reading.
            yield return JsonValueReader.ReadEntity(item, index++, ExtensionFunctions.Construct, shapeOf);
        }
    }

    private static Result<EntityStore> Build(IEnumerable<Entity> entities, CedarSchema? schema)
    {
        Guard.ThrowIfNull(entities);
        // The input is enumerated once, and each ancestor set is copied while its entity is the current one.
        var given = new List<RawEntity>();
        foreach (var entity in entities)
        {
            Guard.ThrowIfNull(entity, nameof(entities));
            given.Add(new RawEntity(entity.Uid, entity.Attributes, entity.Ancestors.ToArray(), entity.Tags));
        }
        return Assemble(CheckEntities(given), schema);
    }

    /// <summary>Checks the given entities one by one, as the caller enumerates.</summary>
    private static IEnumerable<RawEntity> CheckEntities(List<RawEntity> given)
    {
        for (var index = 0; index < given.Count; index++)
        {
            JsonValueReader.CheckEntity(given[index], index);
            yield return given[index];
        }
    }

    /// <summary>
    /// Builds the store: rejects a duplicate uid, adds the schema actions, closes the ancestors and validates against
    /// the schema. <paramref name="source"/> is enumerated lazily, so the first failure in input order wins, whether it
    /// is an entity's own or a duplicate uid.
    /// </summary>
    private static Result<EntityStore> Assemble(IEnumerable<RawEntity> source, CedarSchema? schema)
    {
        var raw = new List<RawEntity>();
        var parentsOf = new Dictionary<EntityUid, IReadOnlyCollection<EntityUid>>();
        try
        {
            foreach (var entity in source)
            {
                if (!parentsOf.TryAdd(entity.Uid, entity.Parents))
                {
                    // Cedrix choice: a duplicate uid is rejected.
                    throw new ModelLoadException($"duplicate entity {JsonValueReader.Format(entity.Uid)}");
                }
                raw.Add(entity);
            }
        }
        catch (ModelLoadException e)
        {
            return Result<EntityStore>.Failure(new Diagnostic(e.Message, 0, 0));
        }

        if (schema is not null)
        {
            // Cedrix choice: the parents of an action that the text does not list are those of the schema,
            // so that the ancestors of a listed action are closed over the whole action hierarchy.
            foreach (var (uid, action) in schema.Actions)
            {
                parentsOf.TryAdd(uid, action.MemberOf.ToArray());
            }
        }

        // Scratch structures of CloseAncestors, emptied for each entity.
        var pending = new Stack<EntityUid>();
        var visited = new HashSet<EntityUid>();
        var entities = new Dictionary<EntityUid, Entity>(raw.Count);
        foreach (var r in raw)
        {
            var ancestors = JsonValueReader.CloseAncestors(r.Parents, parentsOf, pending, visited);
            entities.Add(r.Uid, new Entity(r.Uid, r.Attributes, ancestors, r.Tags));
        }
        if (schema is not null)
        {
            // Cedrix choice: spec/lean/Cedar/Validation/RequestEntityValidator.lean, instanceOfSchema requires
            // every schema action in the store (actionExists), and the text may list fewer.
            foreach (var uid in schema.Actions.Keys)
            {
                if (!entities.ContainsKey(uid))
                {
                    entities.Add(uid, new Entity(uid, RecordValue.Empty, JsonValueReader.CloseAncestors(parentsOf[uid], parentsOf, pending, visited), RecordValue.Empty));
                }
            }
            if (RequestEntityValidator.ValidateEntities(entities, schema) is { } message)
            {
                return Result<EntityStore>.Failure(new Diagnostic(message, 0, 0));
            }
        }
        return Result<EntityStore>.Success(new EntityStore(entities));
    }

    /// <summary>The shapes of the attributes and of each tag of an entity type; none for a type the schema does not declare.</summary>
    private static (ValueShape?, ValueShape?) ShapesOf(
        string type, CedarSchema schema, Dictionary<string, (ValueShape?, ValueShape?)> cache)
    {
        if (!cache.TryGetValue(type, out var shapes))
        {
            shapes = (null, null);
            if (schema.EntityTypes.TryGetValue(type, out var entityType))
            {
                ValueShape? tagShape = entityType.Tags is { } tags ? ShapeMapper.FromSchema(tags) : null;
                shapes = (ShapeMapper.FromSchema(entityType.Attributes), tagShape);
            }
            cache[type] = shapes;
        }
        return shapes;
    }

    /// <summary>Looks up an entity.</summary>
    /// <param name="uid">The entity identifier. Must not be null.</param>
    /// <param name="entity">The entity when found.</param>
    /// <returns>True when the store has the entity.</returns>
    public bool TryGet(EntityUid uid, [NotNullWhen(true)] out Entity? entity)
    {
        Guard.ThrowIfNull(uid);
        return _entities.TryGetValue(uid, out entity);
    }
}
