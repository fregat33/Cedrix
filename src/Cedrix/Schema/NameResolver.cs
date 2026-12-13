using Cedrix.Model;

namespace Cedrix.Schema;

/// <summary>
/// Turns the syntax tree into the resolved model: qualifies names, resolves type references, inlines common types and
/// reports the resolution errors (Cedrix choice). The first error is kept; nothing is thrown.
/// </summary>
internal sealed class NameResolver
{
    private sealed record CommonDecl(TypeDeclAst Decl, string Namespace);

    private readonly Dictionary<string, CommonDecl> commons = new();
    private readonly HashSet<string> entities = new();
    private readonly Dictionary<EntityUid, NameDecl> actions = new();
    private readonly Dictionary<string, SchemaType> resolvedCommons = new();
    private readonly HashSet<string> resolving = new();
    private SchemaError? error;

    private NameResolver()
    {
    }

    /// <summary>Resolves the namespaces. Returns the first error, or null.</summary>
    public static SchemaError? Resolve(
        IReadOnlyList<NamespaceAst> namespaces,
        out Dictionary<string, EntityTypeSchema> entityTypes,
        out Dictionary<EntityUid, ActionSchema> actionSchemas)
    {
        var resolver = new NameResolver();
        entityTypes = new Dictionary<string, EntityTypeSchema>();
        actionSchemas = new Dictionary<EntityUid, ActionSchema>();
        resolver.Collect(namespaces);
        if (resolver.error is null)
        {
            resolver.ResolveAll(namespaces, entityTypes, actionSchemas);
        }
        return resolver.error;
    }

    private static string NamespaceOf(NamespaceAst ns) => ns.Name?.Path ?? "";

    private static string Qualify(string ns, string name) => ns.Length == 0 ? name : ns + "::" + name;

    // spec/docs/_schema/human-readable-schema.md, "Actions": the action entity type is <namespace>::Action
    // (line 166); outside a namespace it is Action (line 30).
    private static string ActionType(string ns) => Qualify(ns, "Action");

    private void Fail(string message, int line, int column) => error ??= new SchemaError(message, line, column);

    // Declaration pass: finds duplicates and shadowing before any reference is resolved, because a type may be used
    // before it is declared (task constraint).
    private void Collect(IReadOnlyList<NamespaceAst> namespaces)
    {
        var seenNamespaces = new HashSet<string>();
        var declared = new List<(string Simple, string Namespace, NameDecl Name)>();
        foreach (var ns in namespaces)
        {
            var nsName = NamespaceOf(ns);
            // human-readable-schema.md line 34: multiple namespace declarations with the same name are disallowed.
            if (ns.Name is not null && !seenNamespaces.Add(nsName))
            {
                Fail($"duplicate namespace '{nsName}'", ns.Name.Line, ns.Name.Column);
                return;
            }
            foreach (var decl in ns.Decls)
            {
                switch (decl)
                {
                    case EntityDeclAst entity:
                        foreach (var name in entity.Names)
                        {
                            // human-readable-schema.md line 34: the rule on duplicate names applies to inner declarations.
                            if (!entities.Add(Qualify(nsName, name.Name)))
                            {
                                Fail($"duplicate entity type '{Qualify(nsName, name.Name)}'", name.Line, name.Column);
                                return;
                            }
                            declared.Add((name.Name, nsName, name));
                        }
                        break;
                    case TypeDeclAst type:
                        if (!commons.TryAdd(Qualify(nsName, type.Name.Name), new CommonDecl(type, nsName)))
                        {
                            Fail($"duplicate common type '{Qualify(nsName, type.Name.Name)}'", type.Name.Line, type.Name.Column);
                            return;
                        }
                        declared.Add((type.Name.Name, nsName, type.Name));
                        break;
                    case ActionDeclAst action:
                        foreach (var name in action.Names)
                        {
                            if (!actions.TryAdd(new EntityUid(ActionType(nsName), name.Name), name))
                            {
                                Fail($"duplicate action '{name.Name}'", name.Line, name.Column);
                                return;
                            }
                        }
                        break;
                }
            }
        }

        // human-readable-schema.md line 236: a definition must not shadow an entity type or common type of the empty namespace.
        foreach (var (simple, nsName, name) in declared)
        {
            if (nsName.Length > 0 && (entities.Contains(simple) || commons.ContainsKey(simple)))
            {
                Fail($"'{Qualify(nsName, simple)}' would shadow '{simple}' of the empty namespace", name.Line, name.Column);
                return;
            }
        }
    }

    private void ResolveAll(
        IReadOnlyList<NamespaceAst> namespaces,
        Dictionary<string, EntityTypeSchema> entityTypes,
        Dictionary<EntityUid, ActionSchema> actionSchemas)
    {
        var emptyRecord = new RecordType(new Dictionary<string, AttributeType>());
        foreach (var ns in namespaces)
        {
            var nsName = NamespaceOf(ns);
            foreach (var decl in ns.Decls)
            {
                if (error is not null)
                {
                    return;
                }
                switch (decl)
                {
                    case TypeDeclAst type:
                        ResolveCommon(Qualify(nsName, type.Name.Name), type.Name.Line, type.Name.Column);
                        break;
                    case EntityDeclAst entity:
                        ResolveEntity(entity, nsName, emptyRecord, entityTypes);
                        break;
                    case ActionDeclAst action:
                        ResolveAction(action, nsName, emptyRecord, actionSchemas);
                        break;
                }
            }
        }
        if (error is null)
        {
            CheckAcyclicActions(actionSchemas);
        }
        if (error is null)
        {
            CheckExternalAncestors(actionSchemas);
        }
    }

    // spec/lean/Cedar/Validation/EnvironmentValidator.lean, ActionSchema.validateAcyclicActionHierarchy: no action is
    // its own ancestor. Runs once every action is resolved.
    private void CheckAcyclicActions(Dictionary<EntityUid, ActionSchema> actionSchemas)
    {
        // Cedrix choice: one diagnostic, naming the first action in declaration order that is its own ancestor.
        foreach (var declared in actions)
        {
            var uid = declared.Key;
            // Each ancestor is pushed once, so the walk ends on every cycle.
            var ancestors = new HashSet<EntityUid>();
            var pending = new Stack<EntityUid>();
            pending.Push(uid);
            while (pending.Count > 0)
            {
                foreach (var parent in actionSchemas[pending.Pop()].MemberOf)
                {
                    if (parent.Equals(uid))
                    {
                        Fail($"action hierarchy is cyclic at {uid.Type}::\"{uid.Id}\"", declared.Value.Line, declared.Value.Column);
                        return;
                    }
                    if (ancestors.Add(parent))
                    {
                        pending.Push(parent);
                    }
                }
            }
        }
    }

    // spec/docs/_schema/human-readable-schema.md, "Actions": an external action declaration must list all of the action's
    // ancestors. Runs once every action is resolved, because a parent may be declared after its child.
    private void CheckExternalAncestors(Dictionary<EntityUid, ActionSchema> actionSchemas)
    {
        foreach (var declared in actions)
        {
            var uid = declared.Key;
            var action = actionSchemas[uid];
            if (!action.IsExternal)
            {
                continue;
            }
            // Runs only on an acyclic hierarchy (see the cycle check); each ancestor is pushed once.
            var ancestors = new HashSet<EntityUid>();
            var pending = new Stack<EntityUid>(action.MemberOf);
            while (pending.Count > 0)
            {
                foreach (var parent in actionSchemas[pending.Pop()].MemberOf)
                {
                    if (ancestors.Add(parent))
                    {
                        pending.Push(parent);
                    }
                }
            }
            // Cedrix choice: one diagnostic, naming the first missing ancestor in ordinal order of type, then id.
            var missing = ancestors
                .Where(a => !action.MemberOf.Contains(a))
                .OrderBy(a => a.Type, StringComparer.Ordinal)
                .ThenBy(a => a.Id, StringComparer.Ordinal)
                .ToList();
            if (missing.Count > 0)
            {
                Fail(
                    $"external action {uid.Type}::\"{uid.Id}\" must list all of its ancestors: {missing[0].Type}::\"{missing[0].Id}\" is missing",
                    declared.Value.Line,
                    declared.Value.Column);
                return;
            }
        }
    }

    private void ResolveEntity(EntityDeclAst entity, string nsName, RecordType emptyRecord, Dictionary<string, EntityTypeSchema> result)
    {
        // Types.lean, EntitySchemaEntry: .enum has no ancestors, attributes or tags; .standard has all three.
        var parents = new HashSet<string>();
        foreach (var parent in entity.Parents)
        {
            var resolved = ResolveEntityType(parent, nsName);
            if (resolved is null)
            {
                return;
            }
            parents.Add(resolved);
        }
        var attributes = emptyRecord;
        if (entity.Attributes is not null)
        {
            var shape = ResolveType(entity.Attributes, nsName);
            if (shape is null)
            {
                return;
            }
            // json-schema.md lines 166 and 585: the shape is a record, written out or named by a common type.
            if (shape is not RecordType shapeRecord)
            {
                Fail("the shape of an entity type must be a record type", entity.Attributes.Line, entity.Attributes.Column);
                return;
            }
            attributes = shapeRecord;
        }
        SchemaType? tags = null;
        if (entity.Tags is not null)
        {
            tags = ResolveType(entity.Tags, nsName);
            if (tags is null)
            {
                return;
            }
        }
        foreach (var name in entity.Names)
        {
            var fq = Qualify(nsName, name.Name);
            // PartialSchema.lean, the .external entry: parents only; the parser gives it no shape, tags or enum ids.
            result[fq] = new EntityTypeSchema(fq, parents, attributes, tags, entity.EnumIds) { IsExternal = entity.IsExternal };
        }
    }

    private void ResolveAction(ActionDeclAst action, string nsName, RecordType emptyRecord, Dictionary<EntityUid, ActionSchema> result)
    {
        var memberOf = new HashSet<EntityUid>();
        foreach (var parent in action.Parents)
        {
            // An action reference without a type names an action of the same namespace; a qualified one names that action
            // (Cedrix choice).
            var uid = new EntityUid(parent.Type ?? ActionType(nsName), parent.Id);
            if (!actions.ContainsKey(uid))
            {
                // Unknown parent action: the docs are silent on an undeclared action in 'in' (Cedrix choice).
                Fail($"unknown action {uid.Type}::\"{uid.Id}\"", parent.Line, parent.Column);
                return;
            }
            memberOf.Add(uid);
        }

        // human-readable-schema.md line 168: without appliesTo an action applies to no principal, resource or context.
        var principals = new List<string>();
        var resources = new List<string>();
        var context = emptyRecord;
        if (action.AppliesTo is { } applies)
        {
            foreach (var p in applies.Principals)
            {
                var resolved = ResolveEntityType(p, nsName);
                if (resolved is null)
                {
                    return;
                }
                principals.Add(resolved);
            }
            foreach (var r in applies.Resources)
            {
                var resolved = ResolveEntityType(r, nsName);
                if (resolved is null)
                {
                    return;
                }
                resources.Add(resolved);
            }
            if (applies.Context is not null)
            {
                var resolved = ResolveType(applies.Context, nsName);
                if (resolved is null)
                {
                    return;
                }
                // human-readable-schema.md line 168: the context must be a record.
                if (resolved is not RecordType record)
                {
                    Fail("the context of an action must be a record type", applies.Context.Line, applies.Context.Column);
                    return;
                }
                context = record;
            }
        }
        foreach (var name in action.Names)
        {
            var uid = new EntityUid(ActionType(nsName), name.Name);
            // PartialSchema.lean, the .external entry: parents only; the parser gives it no appliesTo.
            result[uid] = new ActionSchema(uid, memberOf, principals, resources, context) { IsExternal = action.IsExternal };
        }
    }

    // Candidate full names of a reference written in a namespace: the namespace's own declaration first, then the empty
    // namespace (human-readable-schema.md lines 28 to 30 and 236: shadowing the empty namespace is an error, so a name
    // that is not in the namespace refers to the empty namespace).
    private static IEnumerable<string> Candidates(string ns, string path)
    {
        if (ns.Length > 0)
        {
            yield return ns + "::" + path;
        }
        yield return path;
    }

    private string? ResolveEntityType(PathRef path, string ns)
    {
        foreach (var candidate in Candidates(ns, path.Path))
        {
            if (entities.Contains(candidate))
            {
                return candidate;
            }
        }
        // Unknown entity type: the docs are silent on an undeclared parent, principal or resource type (Cedrix choice);
        // the Lean model has only declared entity types in its schema entries (spec/lean/Cedar/Validation/Types.lean lines 84 to 193).
        Fail($"unknown entity type '{path.Path}'", path.Line, path.Column);
        return null;
    }

    private SchemaType? ResolveType(TypeAst type, string ns) => type switch
    {
        PathTypeAst p => ResolvePath(p, ns),
        SetTypeAst s => ResolveType(s.Element, ns) is { } element ? new SetType(element) : null,
        RecordTypeAst r => ResolveRecord(r, ns),
        // json-schema.md lines 221 and 223: "String", "Long" and "Boolean" (alias "Bool") are primitives.
        PrimitiveTypeAst primitive => Builtin(primitive.Name),
        // json-schema.md lines 265 to 282: an Entity reference names an entity type; no common type is consulted
        // (line 356 gives the common type precedence for EntityOrCommon only).
        EntityTypeAst e => ResolveEntityType(new PathRef(e.Path, e.Line, e.Column), ns) is { } entityType
            ? new EntityRefType(entityType)
            : null,
        // json-schema.md lines 308 to 331: an Extension reference names one of the extension types.
        ExtensionTypeAst x => ResolveExtension(x),
        _ => throw new InvalidOperationException("unknown type syntax node"),
    };

    private SchemaType? ResolveExtension(ExtensionTypeAst extension)
    {
        var type = Builtin(extension.Name) as ExtensionType;
        if (type is null)
        {
            Fail($"unknown extension type '{extension.Name}'", extension.Line, extension.Column);
        }
        return type;
    }

    private RecordType? ResolveRecord(RecordTypeAst record, string ns)
    {
        var attributes = new Dictionary<string, AttributeType>();
        foreach (var attribute in record.Attributes)
        {
            if (attributes.ContainsKey(attribute.Name))
            {
                // A record maps each attribute name to one type (Types.lean, RecordType as a map); the docs do not
                // describe a duplicate, so it is an error (Cedrix choice).
                Fail($"duplicate attribute '{attribute.Name}'", attribute.Line, attribute.Column);
                return null;
            }
            var type = ResolveType(attribute.Type, ns);
            if (type is null)
            {
                return null;
            }
            attributes.Add(attribute.Name, new AttributeType(type, attribute.Required));
        }
        return new RecordType(attributes);
    }

    // human-readable-schema.md lines 186 to 200: __cedar::X is the builtin only; otherwise common type, then entity type,
    // then primitive or extension type.
    private SchemaType? ResolvePath(PathTypeAst path, string ns)
    {
        const string builtinPrefix = "__cedar::";
        if (path.Path.StartsWith(builtinPrefix, StringComparison.Ordinal))
        {
            var builtin = Builtin(path.Path.Substring(builtinPrefix.Length));
            if (builtin is null)
            {
                // __cedar:: names only the builtin types (human-readable-schema.md line 192); any other name has no meaning.
                Fail($"unknown type '{path.Path}'", path.Line, path.Column);
            }
            return builtin;
        }
        foreach (var candidate in Candidates(ns, path.Path))
        {
            if (commons.ContainsKey(candidate))
            {
                return ResolveCommon(candidate, path.Line, path.Column);
            }
        }
        foreach (var candidate in Candidates(ns, path.Path))
        {
            if (entities.Contains(candidate))
            {
                return new EntityRefType(candidate);
            }
        }
        var primitive = path.Path.Contains("::") ? null : Builtin(path.Path);
        if (primitive is null)
        {
            // No common type, entity type or primitive/extension type matches (human-readable-schema.md lines 194 to 200):
            // the name is undeclared, which is an error (Cedrix choice).
            Fail($"unknown type '{path.Path}'", path.Line, path.Column);
        }
        return primitive;
    }

    // human-readable-schema.md, "Schema types" (Bool, String, Long) and "Type name disambiguation"; the extension type
    // names are those of spec/docs/_policies/syntax-datatypes.md, "extension types".
    private static SchemaType? Builtin(string name) => name switch
    {
        "Bool" => new BoolType(),
        "Long" => new LongType(),
        "String" => new StringType(),
        "decimal" or "ipaddr" or "datetime" or "duration" => new ExtensionType(name),
        _ => null,
    };

    // human-readable-schema.md line 182: a cycle among common types is an error.
    private SchemaType? ResolveCommon(string fq, int line, int column)
    {
        if (resolvedCommons.TryGetValue(fq, out var done))
        {
            return done;
        }
        if (!resolving.Add(fq))
        {
            Fail($"common type '{fq}' is defined in terms of itself", line, column);
            return null;
        }
        var decl = commons[fq];
        var type = ResolveType(decl.Decl.Type, decl.Namespace);
        resolving.Remove(fq);
        if (type is not null)
        {
            resolvedCommons[fq] = type;
        }
        return type;
    }
}
