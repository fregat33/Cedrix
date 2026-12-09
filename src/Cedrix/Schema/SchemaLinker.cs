using System.Collections.Frozen;
using Cedrix.Model;

namespace Cedrix.Schema;

/// <summary>
/// Links two schemas (spec/lean/Cedar/Validation/Linker.lean, link; spec/docs/_schema/schema-linking.md). The model
/// keeps declared parents, so ancestors are closed here where the Lean model stores them closed.
/// </summary>
internal static class SchemaLinker
{
    /// <summary>
    /// Links two schemas, each given as its entity types and actions. The steps run in the order of Linker.lean, link;
    /// inside a step names are visited in ordinal order, so the first error is deterministic.
    /// </summary>
    /// <returns>
    /// Null and the linked dictionaries, or the message of the first error (Linker.lean, ToString LinkError). The
    /// dictionaries are meaningful only without an error.
    /// </returns>
    public static string? Link(
        IReadOnlyDictionary<string, EntityTypeSchema> firstTypes,
        IReadOnlyDictionary<EntityUid, ActionSchema> firstActions,
        IReadOnlyDictionary<string, EntityTypeSchema> secondTypes,
        IReadOnlyDictionary<EntityUid, ActionSchema> secondActions,
        out Dictionary<string, EntityTypeSchema> entityTypes,
        out Dictionary<EntityUid, ActionSchema> actions)
    {
        entityTypes = new Dictionary<string, EntityTypeSchema>();
        actions = new Dictionary<EntityUid, ActionSchema>();

        // Linker.lean, link: no action entity type is the name of an entity type.
        foreach (var uid in Ordered(firstActions.Keys.Concat(secondActions.Keys)))
        {
            if (firstTypes.ContainsKey(uid.Type) || secondTypes.ContainsKey(uid.Type))
            {
                return $"entity type {uid.Type} is also the type of an action";
            }
        }

        // Linker.lean, linkMaps with PartialEntitySchemaEntry.link.
        foreach (var name in firstTypes.Keys.Concat(secondTypes.Keys).Distinct().OrderBy(n => n, StringComparer.Ordinal))
        {
            if (!firstTypes.TryGetValue(name, out var first))
            {
                entityTypes[name] = secondTypes[name];
                continue;
            }
            if (!secondTypes.TryGetValue(name, out var second))
            {
                entityTypes[name] = first;
                continue;
            }
            var error = LinkEntityType(firstTypes, first, secondTypes, second, out var linked);
            if (error is not null)
            {
                return error;
            }
            entityTypes[name] = linked;
        }

        // Linker.lean, linkMaps with PartialActionSchemaEntry.link.
        foreach (var uid in Ordered(firstActions.Keys.Concat(secondActions.Keys)))
        {
            if (!firstActions.TryGetValue(uid, out var first))
            {
                actions[uid] = secondActions[uid];
                continue;
            }
            if (!secondActions.TryGetValue(uid, out var second))
            {
                actions[uid] = first;
                continue;
            }
            var error = LinkAction(firstActions, first, secondActions, second, out var linked);
            if (error is not null)
            {
                return error;
            }
            actions[uid] = linked;
        }

        // Linker.lean, PartialEntitySchema.closeForLink: a defined standard entity type keeps its ancestors.
        foreach (var name in entityTypes.Keys.OrderBy(n => n, StringComparer.Ordinal))
        {
            var entry = entityTypes[name];
            if (entry.IsExternal || entry.EnumIds is not null)
            {
                continue;
            }
            var source = firstTypes.TryGetValue(name, out var first) && !first.IsExternal ? firstTypes : secondTypes;
            if (!Ancestors(entityTypes, name).SetEquals(Ancestors(source, name)))
            {
                return $"linking would add ancestors to defined entity type {name}";
            }
        }
        return null;
    }

    // Linker.lean, PartialEntitySchemaEntry.link.
    private static string? LinkEntityType(
        IReadOnlyDictionary<string, EntityTypeSchema> firstTypes,
        EntityTypeSchema first,
        IReadOnlyDictionary<string, EntityTypeSchema> secondTypes,
        EntityTypeSchema second,
        out EntityTypeSchema linked)
    {
        linked = first;
        if (first.IsExternal && second.IsExternal)
        {
            var parents = new HashSet<string>(first.MemberOfTypes);
            parents.UnionWith(second.MemberOfTypes);
            linked = first with { MemberOfTypes = parents.ToFrozenSet() };
            return null;
        }
        if (!first.IsExternal && !second.IsExternal)
        {
            if (first.EnumIds is null || second.EnumIds is null)
            {
                return $"entity type {first.Name} is defined twice";
            }
            // The ids are a set; the order of the first schema is kept.
            return new HashSet<string>(first.EnumIds).SetEquals(second.EnumIds)
                ? null
                : $"enumerated entity type {first.Name} has different values in different schemas";
        }
        var external = first.IsExternal ? first : second;
        var definition = first.IsExternal ? second : first;
        if (definition.EnumIds is not null)
        {
            return $"external entity type {first.Name} links to an enumerated entity type";
        }
        var ancestors = Ancestors(first.IsExternal ? secondTypes : firstTypes, definition.Name);
        if (!external.MemberOfTypes.All(ancestors.Contains))
        {
            return $"external entity type {first.Name} has ancestors absent from its definition";
        }
        linked = definition;
        return null;
    }

    // Linker.lean, PartialActionSchemaEntry.link.
    private static string? LinkAction(
        IReadOnlyDictionary<EntityUid, ActionSchema> firstActions,
        ActionSchema first,
        IReadOnlyDictionary<EntityUid, ActionSchema> secondActions,
        ActionSchema second,
        out ActionSchema linked)
    {
        linked = first;
        if (!first.IsExternal && !second.IsExternal)
        {
            return $"action {JsonValueReader.Format(first.Uid)} is defined twice";
        }
        if (!Ancestors(firstActions, first.Uid).SetEquals(Ancestors(secondActions, second.Uid)))
        {
            return $"declarations of action {JsonValueReader.Format(first.Uid)} have different parents";
        }
        if (first.IsExternal && second.IsExternal)
        {
            // The declared parents of both, so that the result does not depend on the order of the schemas.
            var parents = new HashSet<EntityUid>(first.MemberOf);
            parents.UnionWith(second.MemberOf);
            linked = first with { MemberOf = parents.ToFrozenSet() };
        }
        else if (first.IsExternal)
        {
            linked = second;
        }
        return null;
    }

    private static IEnumerable<EntityUid> Ordered(IEnumerable<EntityUid> uids) =>
        uids.Distinct().OrderBy(u => u.Type, StringComparer.Ordinal).ThenBy(u => u.Id, StringComparer.Ordinal);

    private static HashSet<string> Ancestors(IReadOnlyDictionary<string, EntityTypeSchema> types, string name) =>
        Closure(name, n => types.TryGetValue(n, out var entry) ? entry.MemberOfTypes : Enumerable.Empty<string>());

    private static HashSet<EntityUid> Ancestors(IReadOnlyDictionary<EntityUid, ActionSchema> actions, EntityUid uid) =>
        Closure(uid, u => actions.TryGetValue(u, out var entry) ? entry.MemberOf : Enumerable.Empty<EntityUid>());

    // Linker.lean, closeAncestors: everything reachable through parents. Terminates on cycles.
    private static HashSet<T> Closure<T>(T start, Func<T, IEnumerable<T>> parents)
    {
        var closure = new HashSet<T>();
        var pending = new Stack<T>();
        pending.Push(start);
        while (pending.Count > 0)
        {
            foreach (var parent in parents(pending.Pop()))
            {
                if (closure.Add(parent))
                {
                    pending.Push(parent);
                }
            }
        }
        return closure;
    }
}
