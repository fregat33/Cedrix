using System.Runtime.CompilerServices;
using Cedrix.Model;
using Cedrix.Schema;

namespace Cedrix.Validation;

/// <summary>
/// spec/lean/Cedar/Validation/Types.lean, EntitySchemaEntry. <see cref="Tags"/> is the result of <c>tags?</c>:
/// null when the type has no tags (always for an enum type).
/// </summary>
internal sealed record EntityEntry(
    IReadOnlySet<string> Ancestors,
    RecordCedarType Attributes,
    CedarType? Tags,
    IReadOnlySet<string>? EnumIds);

/// <summary>spec/lean/Cedar/Validation/Types.lean, ActionSchemaEntry.</summary>
internal sealed record ActionEntry(
    IReadOnlyList<string> PrincipalTypes,
    IReadOnlyList<string> ResourceTypes,
    IReadOnlySet<EntityUid> Ancestors,
    RecordCedarType Context);

/// <summary>
/// spec/lean/Cedar/Validation/Types.lean, Schema: the entity schema and the action schema, with the ancestor sets
/// as the transitive closure of the declared parents (Cedrix choice).
/// </summary>
internal sealed class ValidationSchema
{
    private readonly HashSet<string> _actionTypes;

    public ValidationSchema(CedarSchema schema)
    {
        var entities = new Dictionary<string, EntityEntry>(StringComparer.Ordinal);
        foreach (var (name, et) in schema.EntityTypes)
        {
            // spec/lean/Cedar/Validation/Types.lean, EntitySchemaEntry: an enum entry has no ancestors, no
            // attributes and no tags.
            entities[name] = et.EnumIds is { } ids
                ? new EntityEntry(new HashSet<string>(), RecordCedarType.Empty, null, new HashSet<string>(ids, StringComparer.Ordinal))
                : new EntityEntry(
                    Closure(name, n => schema.EntityTypes.TryGetValue(n, out var e) ? e.MemberOfTypes : []),
                    CedarType.FromSchema(et.Attributes),
                    et.Tags is null ? null : CedarType.FromSchema(et.Tags),
                    null);
        }
        var actions = new Dictionary<EntityUid, ActionEntry>();
        foreach (var (uid, a) in schema.Actions)
        {
            actions[uid] = new ActionEntry(
                a.PrincipalTypes,
                a.ResourceTypes,
                Closure(uid, u => schema.Actions.TryGetValue(u, out var p) ? p.MemberOf : []),
                CedarType.FromSchema(a.Context));
        }
        EntityTypes = entities;
        Actions = actions;
        _actionTypes = new HashSet<string>(actions.Keys.Select(k => k.Type), StringComparer.Ordinal);
        Environments = BuildEnvironments();
    }

    private static readonly ConditionalWeakTable<CedarSchema, ValidationSchema> Views = new();

    private static readonly ConditionalWeakTable<CedarSchema, ValidationSchema>.CreateValueCallback Create =
        s => new ValidationSchema(s);

    /// <summary>The validation view of a schema, built once per schema and shared (thread-safe).</summary>
    internal static ValidationSchema For(CedarSchema schema) => Views.GetValue(schema, Create);

    public IReadOnlyDictionary<string, EntityEntry> EntityTypes { get; }

    public IReadOnlyDictionary<EntityUid, ActionEntry> Actions { get; }

    /// <summary>The transitive closure of the parents of <paramref name="start"/>, without the start itself unless a cycle reaches it.</summary>
    private static HashSet<T> Closure<T>(T start, Func<T, IEnumerable<T>> parents)
        where T : notnull
    {
        var result = new HashSet<T>();
        var stack = new Stack<T>(parents(start));
        while (stack.Count > 0)
        {
            var next = stack.Pop();
            if (result.Add(next))
            {
                foreach (var p in parents(next))
                {
                    stack.Push(p);
                }
            }
        }
        return result;
    }

    /// <summary>spec/lean/Cedar/Validation/Types.lean, EntitySchema.isValidEntityUID and EntitySchemaEntry.isValidEntityEID.</summary>
    public bool IsValidEntityUid(EntityUid uid) =>
        EntityTypes.TryGetValue(uid.Type, out var e) && (e.EnumIds is null || e.EnumIds.Contains(uid.Id));

    /// <summary>spec/lean/Cedar/Validation/Types.lean, EntitySchema.contains.</summary>
    public bool ContainsEntityType(string type) => EntityTypes.ContainsKey(type);

    /// <summary>spec/lean/Cedar/Validation/Types.lean, ActionSchema.contains.</summary>
    public bool ContainsAction(EntityUid uid) => Actions.ContainsKey(uid);

    /// <summary>spec/lean/Cedar/Validation/Types.lean, ActionSchema.actionType?.</summary>
    public bool IsActionType(string type) => _actionTypes.Contains(type);

    /// <summary>spec/lean/Cedar/Validation/Types.lean, ActionSchema.descendentOf.</summary>
    public bool ActionDescendentOf(EntityUid uid1, EntityUid uid2) =>
        uid1.Equals(uid2) || (Actions.TryGetValue(uid1, out var a) && a.Ancestors.Contains(uid2));

    /// <summary>spec/lean/Cedar/Validation/Types.lean, ActionSchema.maybeDescendentOf.</summary>
    private bool ActionMaybeDescendentOf(string ety1, string ety2) =>
        Actions.Any(a => a.Key.Type == ety1 && a.Value.Ancestors.Any(u => u.Type == ety2));

    /// <summary>spec/lean/Cedar/Validation/Types.lean, TypeEnv.descendentOf.</summary>
    public bool DescendentOf(string ety1, string ety2) =>
        ety1 == ety2
        || (EntityTypes.TryGetValue(ety1, out var e) ? e.Ancestors.Contains(ety2) : ActionMaybeDescendentOf(ety1, ety2));

    /// <summary>
    /// spec/lean/Cedar/Validation/Validator.lean, Schema.environments and ActionSchemaEntry.requestTypes: one
    /// environment per action, principal type and resource type of the action. The order is Lean's: <c>acts</c> is a
    /// <c>Map</c> sorted by <c>EntityUID.lt</c>, <c>appliesToPrincipal</c> and <c>appliesToResource</c> are <c>Set</c>s
    /// sorted by <c>Name.lt</c>, and <c>requestTypes</c> takes their product with the principal as the outer loop
    /// (spec/lean/Cedar/Validation/Validator.lean lines 36 to 53; Types.lean line 172; see <see cref="LeanOrder"/>).
    /// </summary>
    public IReadOnlyList<TypeEnvironment> Environments { get; }

    private List<TypeEnvironment> BuildEnvironments()
    {
        var result = new List<TypeEnvironment>();
        foreach (var (uid, a) in Actions.OrderBy(p => p.Key, LeanOrder.EntityUids))
        {
            foreach (var principal in a.PrincipalTypes.Order(LeanOrder.EntityTypes))
            {
                foreach (var resource in a.ResourceTypes.Order(LeanOrder.EntityTypes))
                {
                    result.Add(new TypeEnvironment(this, principal, uid, resource, a.Context));
                }
            }
        }
        return result;
    }
}

/// <summary>spec/lean/Cedar/Validation/Types.lean, TypeEnv and RequestType.</summary>
internal sealed record TypeEnvironment(
    ValidationSchema Schema,
    string Principal,
    EntityUid Action,
    string Resource,
    RecordCedarType Context);
