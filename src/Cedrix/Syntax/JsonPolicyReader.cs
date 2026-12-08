using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Cedrix.Syntax;

/// <summary>
/// Reads the JSON policy format into the syntax tree the text parser builds (ADR-003: spec/docs only).
/// Source: spec/docs/_policies/json-format.md. Every error is one <see cref="Diagnostic"/> at line 0 whose message names
/// the JSON path of the error (Cedrix choice: the doc is silent on strictness, so unknown keys, duplicate keys,
/// wrong JSON types, numbers that are not 64-bit integers and <c>null</c> outside annotations are errors).
/// </summary>
internal static class JsonPolicyReader
{
    // spec/docs/_policies/json-format.md, "Any other key" (line 1141): these names are methods, the receiver is the
    // first argument. The list is the one the evaluator and the typechecker dispatch on (Cedrix choice).
    private static readonly HashSet<string> ExtensionMethods = new(StringComparer.Ordinal)
    {
        "lessThan", "lessThanOrEqual", "greaterThan", "greaterThanOrEqual",
        "isIpv4", "isIpv6", "isLoopback", "isMulticast", "isInRange",
        "offset", "durationSince", "toDate", "toTime",
        "toMilliseconds", "toSeconds", "toMinutes", "toHours", "toDays",
    };

    /// <summary>Applies one template link; gives null, or the message that says why the link is refused.</summary>
    internal delegate string? Linker(string templateId, string newId, EntityReference? principal, EntityReference? resource);

    /// <summary>
    /// Reads a policy set or a single policy; the failure carries one diagnostic. Gives the static policies and the
    /// templates (those with a slot). When the document has template links, <paramref name="startLinking"/> is called
    /// once with these statements, and the linker it returns once per link, in array order.
    /// </summary>
    public static Result<IReadOnlyList<Policy>> ReadPolicySet(string json, Func<IReadOnlyList<Policy>, Linker> startLinking)
    {
        using var document = StrictJson.ParseDocument(json, out var syntaxError);
        if (document is null)
        {
            return Result<IReadOnlyList<Policy>>.Failure(syntaxError!);
        }
        try
        {
            var policies = ReadRoot(document.RootElement, startLinking);
            return Result<IReadOnlyList<Policy>>.Success(policies.AsReadOnly());
        }
        catch (JsonPolicyException e)
        {
            return Result<IReadOnlyList<Policy>>.Failure(new Diagnostic(e.Message, 0, 0));
        }
    }

    private static List<Policy> ReadRoot(JsonElement root, Func<IReadOnlyList<Policy>, Linker> startLinking)
    {
        var fields = Fields.Read(root, string.Empty);
        // Cedrix choice: "staticPolicies" makes a policy set, "effect" a single policy.
        if (fields.Has("staticPolicies"))
        {
            return ReadSet(fields, startLinking);
        }
        if (fields.Has("effect"))
        {
            // spec/docs/_policies/json-format.md, "Representing a policy with JSON" (line 22): one policy; id policy0.
            return [ReadPolicy("policy0", root, string.Empty)];
        }
        throw new JsonPolicyException(string.Empty, "expected an object with the key \"staticPolicies\" or \"effect\"");
    }

    // spec/docs/_policies/json-format.md, "Representing a policy set with JSON" (line 1204).
    private static List<Policy> ReadSet(Fields fields, Func<IReadOnlyList<Policy>, Linker> startLinking)
    {
        fields.Only("staticPolicies", "templates", "templateLinks");

        // line 1285, "staticPolicies": a map from policy id to policy; the ids are the keys in document order.
        var map = Fields.Read(fields.Get("staticPolicies"), "staticPolicies");
        var policies = new List<Policy>();
        foreach (var (id, element) in map.Entries)
        {
            var path = Join("staticPolicies", id);
            var policy = ReadPolicy(id, element, path);
            // spec/docs/_policies/json-format.md, "staticPolicies": a template here is an error.
            RejectStaticSlot(policy.Principal, path, "principal");
            RejectStaticSlot(policy.Resource, path, "resource");
            policies.Add(policy);
        }

        // spec/docs/_policies/json-format.md, "templates": a map from policy id to template.
        if (fields.Has("templates"))
        {
            var templates = Fields.Read(fields.Get("templates"), "templates").Entries;
            if (templates.Count > 0)
            {
                var staticIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (var policy in policies)
                {
                    staticIds.Add(policy.Id);
                }
                foreach (var (id, element) in templates)
                {
                    var path = Join("templates", id);
                    // Cedrix choice: an id names one static policy or one template.
                    if (staticIds.Contains(id))
                    {
                        throw new JsonPolicyException(path, $"the policy id '{id}' is already in use");
                    }
                    var template = ReadPolicy(id, element, path);
                    // Cedrix choice: an entry of "templates" without a slot is an error.
                    if (!template.Principal.IsSlot && !template.Resource.IsSlot)
                    {
                        throw new JsonPolicyException(path, "a template needs a slot");
                    }
                    policies.Add(template);
                }
            }
        }

        if (fields.Has("templateLinks"))
        {
            ReadLinks(fields.Get("templateLinks"), policies, startLinking);
        }
        return policies;
    }

    // spec/docs/_policies/json-format.md, "staticPolicies": the error names the "slot" key.
    private static void RejectStaticSlot(ScopeConstraint scope, string path, string key)
    {
        if (scope.IsSlot)
        {
            var at = Join(path, key);
            if (scope.Kind == ScopeConstraintKind.IsIn)
            {
                at = Join(at, "in");
            }
            throw new JsonPolicyException(Join(at, "slot"), "a static policy must not have a slot");
        }
    }

    // spec/docs/_policies/json-format.md, "templateLinks": an array of objects with templateId, newId and values.
    private static void ReadLinks(JsonElement links, List<Policy> statements, Func<IReadOnlyList<Policy>, Linker> startLinking)
    {
        if (links.ValueKind != JsonValueKind.Array)
        {
            throw new JsonPolicyException("templateLinks", "expected a JSON array");
        }
        Linker? link = null;
        var index = 0;
        foreach (var item in links.EnumerateArray())
        {
            var path = "templateLinks[" + index + "]";
            index++;
            var fields = Fields.Read(item, path);
            fields.Only("templateId", "newId", "values");
            var templateId = ReadString(fields.Require("templateId"), path, "templateId");
            var newId = ReadString(fields.Require("newId"), path, "newId");

            // spec/docs/_policies/json-format.md, "templateLinks": values maps ?principal or ?resource to an entity.
            var valuesPath = Join(path, "values");
            EntityReference? principal = null;
            EntityReference? resource = null;
            foreach (var (slot, value) in Fields.Read(fields.Require("values"), valuesPath).Entries)
            {
                if (slot != "?principal" && slot != "?resource")
                {
                    throw new JsonPolicyException(valuesPath, $"unknown slot \"{slot}\"");
                }
                var entity = ReadEntity(value, valuesPath + "." + slot);
                if (slot == "?principal")
                {
                    principal = entity;
                }
                else
                {
                    resource = entity;
                }
            }

            // A link is refused for the reasons PolicySet.Link has (spec/lean/Cedar/Spec/Template.lean, linkPolicy?).
            link ??= startLinking(statements);
            if (link(templateId, newId, principal, resource) is { } error)
            {
                throw new JsonPolicyException(path, error);
            }
        }
    }

    // spec/docs/_policies/json-format.md, "Overview" (line 85): the keys of a policy.
    private static Policy ReadPolicy(string id, JsonElement element, string path)
    {
        var fields = Fields.Read(element, path);
        fields.Only("effect", "principal", "action", "resource", "conditions", "annotations");

        var effect = ReadEffect(fields.Require("effect"), path, "effect");
        var principal = ReadScope(fields.Require("principal"), Join(path, "principal"), "?principal");
        var action = ReadAction(fields.Require("action"), Join(path, "action"));
        var resource = ReadScope(fields.Require("resource"), Join(path, "resource"), "?resource");

        // line 610, "conditions": required, an array.
        var conditionsElement = fields.Require("conditions");
        if (conditionsElement.ValueKind != JsonValueKind.Array)
        {
            throw new JsonPolicyException(Join(path, "conditions"), "expected a JSON array");
        }
        var conditions = new List<Condition>(conditionsElement.GetArrayLength());
        var index = 0;
        string? conditionsPath = null;
        foreach (var item in conditionsElement.EnumerateArray())
        {
            conditionsPath ??= Join(path, "conditions");
            conditions.Add(ReadCondition(item, conditionsPath + "[" + index + "]"));
            index++;
        }

        var annotations = fields.Has("annotations")
            ? ReadAnnotations(fields.Get("annotations"), Join(path, "annotations"))
            : new List<Annotation>();
        return new Policy(id, effect, annotations.AsReadOnly(), principal, action, resource, conditions.AsReadOnly());
    }

    // spec/docs/_policies/json-format.md, "effect" (line 94): the string permit or forbid.
    private static Effect ReadEffect(JsonElement element, string parent, string key) => ReadString(element, parent, key) switch
    {
        "permit" => Effect.Permit,
        "forbid" => Effect.Forbid,
        var other => throw new JsonPolicyException(Join(parent, key), $"expected \"permit\" or \"forbid\", found \"{other}\""),
    };

    // spec/docs/_policies/json-format.md, "annotations" (line 639): an object; values are strings or null,
    // and null is the same as "".
    private static List<Annotation> ReadAnnotations(JsonElement element, string path)
    {
        var annotations = new List<Annotation>();
        foreach (var (key, value) in Fields.Read(element, path).Entries)
        {
            annotations.Add(value.ValueKind == JsonValueKind.Null
                ? new Annotation(key, string.Empty)
                : new Annotation(key, ReadString(value, path, key)));
        }
        return annotations;
    }

    // spec/docs/_policies/json-format.md, "conditions" (line 608): exactly the keys kind and body.
    private static Condition ReadCondition(JsonElement element, string path)
    {
        var fields = Fields.Read(element, path);
        fields.Only("kind", "body");
        var kind = ReadString(fields.Require("kind"), path, "kind") switch
        {
            "when" => ConditionKind.When,
            "unless" => ConditionKind.Unless,
            var other => throw new JsonPolicyException(Join(path, "kind"), $"expected \"when\" or \"unless\", found \"{other}\""),
        };
        return new Condition(kind, ReadExpr(fields.Require("body"), Join(path, "body")));
    }

    // spec/docs/_policies/json-format.md, "principal" (line 105) and "resource" (line 389): op All, ==, in, is.
    private static ScopeConstraint ReadScope(JsonElement element, string path, string slotName)
    {
        var fields = Fields.Read(element, path);
        var op = ReadString(fields.Require("op"), path, "op");
        switch (op)
        {
            case "All":
                // line 117: no further key.
                fields.Only("op");
                return new ScopeConstraint(ScopeConstraintKind.Any, null, null);
            case "==":
                // line 135: entity (or slot).
                fields.Only("op", "entity", "slot");
                return Constraint(ScopeConstraintKind.Equal, null, ReadEntityOrSlot(fields, path, slotName));
            case "in":
                // line 176: entity (or slot).
                fields.Only("op", "entity", "slot");
                return Constraint(ScopeConstraintKind.In, null, ReadEntityOrSlot(fields, path, slotName));
            case "is":
                {
                    // line 218: entity_type, and optionally "in" with entity (or slot).
                    fields.Only("op", "entity_type", "in");
                    var type = ReadEntityType(fields.Require("entity_type"), path, "entity_type");
                    if (!fields.Has("in"))
                    {
                        return new ScopeConstraint(ScopeConstraintKind.Is, type, null);
                    }
                    var inPath = Join(path, "in");
                    var inFields = Fields.Read(fields.Get("in"), inPath);
                    inFields.Only("entity", "slot");
                    return Constraint(ScopeConstraintKind.IsIn, type, ReadEntityOrSlot(inFields, inPath, slotName));
                }
            default:
                throw new JsonPolicyException(Join(path, "op"), $"unknown op \"{op}\"");
        }
    }

    // spec/docs/_policies/json-format.md, "action" (line 285): op All, ==, in (entity or entities).
    private static ActionConstraint ReadAction(JsonElement element, string path)
    {
        var fields = Fields.Read(element, path);
        var op = ReadString(fields.Require("op"), path, "op");
        switch (op)
        {
            case "All":
                // line 299: no further key.
                fields.Only("op");
                return new ActionConstraint(ActionConstraintKind.Any, Array.Empty<EntityReference>());
            case "==":
                // line 317: entity.
                fields.Only("op", "entity");
                return new ActionConstraint(
                    ActionConstraintKind.Equal,
                    new[] { ReadEntity(fields.Require("entity"), Join(path, "entity")) }.AsReadOnly());
            case "in":
                {
                    // line 340: entity or entities.
                    fields.Only("op", "entity", "entities");
                    if (fields.Has("entity") == fields.Has("entities"))
                    {
                        throw new JsonPolicyException(path, "expected exactly one of \"entity\" and \"entities\"");
                    }
                    if (fields.Has("entity"))
                    {
                        return new ActionConstraint(
                            ActionConstraintKind.In,
                            new[] { ReadEntity(fields.Get("entity"), Join(path, "entity")) }.AsReadOnly());
                    }
                    // line 596, "entities": an array of entity objects.
                    var list = fields.Get("entities");
                    if (list.ValueKind != JsonValueKind.Array)
                    {
                        throw new JsonPolicyException(Join(path, "entities"), "expected a JSON array");
                    }
                    var entities = new List<EntityReference>(list.GetArrayLength());
                    var index = 0;
                    string? listPath = null;
                    foreach (var item in list.EnumerateArray())
                    {
                        listPath ??= Join(path, "entities");
                        entities.Add(ReadEntity(item, listPath + "[" + index + "]"));
                        index++;
                    }
                    return new ActionConstraint(ActionConstraintKind.InSet, entities.AsReadOnly());
                }
            default:
                throw new JsonPolicyException(Join(path, "op"), $"unknown op \"{op}\"");
        }
    }

    // A constraint after == or in: without an entity it holds a slot.
    // spec/docs/_policies/json-format.md, "Entity and slot values" (line 572).
    private static ScopeConstraint Constraint(ScopeConstraintKind kind, string[]? type, EntityReference? entity) =>
        new(kind, type, entity) { IsSlot = entity is null };

    // spec/docs/_policies/json-format.md, "Entity and slot values" (line 572): one of entity and slot; null for the slot.
    private static EntityReference? ReadEntityOrSlot(Fields fields, string path, string slotName)
    {
        if (fields.Has("entity") == fields.Has("slot"))
        {
            throw new JsonPolicyException(path, "expected exactly one of \"entity\" and \"slot\"");
        }
        if (fields.Has("entity"))
        {
            return ReadEntity(fields.Get("entity"), Join(path, "entity"));
        }
        // line 586, "slot": a template slot; line 589: ?principal only in principal, ?resource only in resource.
        var slot = ReadString(fields.Get("slot"), path, "slot");
        return slot == slotName ? null : throw new JsonPolicyException(Join(path, "slot"), $"unknown slot \"{slot}\"");
    }

    // spec/docs/_policies/json-format.md, "entity" (line 576): an object with the string keys type and id;
    // line 584: the escaped form { "__entity": { "type": ..., "id": ... } } is equivalent.
    private static EntityReference ReadEntity(JsonElement element, string path)
    {
        var fields = Fields.Read(element, path);
        if (fields.Has("__entity"))
        {
            fields.Only("__entity");
            path = Join(path, "__entity");
            fields = Fields.Read(fields.Get("__entity"), path);
        }
        fields.Only("type", "id");
        var type = ReadEntityType(fields.Require("type"), path, "type");
        return new EntityReference(type, ReadString(fields.Require("id"), path, "id"));
    }

    // A namespaced entity type name Namespace::Type (spec/docs/_policies/json-format.md, line 584), checked as for entities.
    private static string[] ReadEntityType(JsonElement element, string parent, string key)
    {
        var name = ReadString(element, parent, key);
        if (!StrictJson.IsValidEntityType(name))
        {
            throw new JsonPolicyException(Join(parent, key), $"invalid entity type \"{name}\"");
        }
        return name.Split("::");
    }

    // spec/docs/_policies/json-format.md, "JsonExpr objects" (line 644): an object with a single key.
    private static Expr ReadExpr(JsonElement element, string path)
    {
        if (!StackGuard.TryEnsureSufficientExecutionStack())
        {
            throw new JsonPolicyException(path, "nesting too deep");
        }
        var fields = Fields.Read(element, path);
        if (fields.Entries.Count != 1)
        {
            throw new JsonPolicyException(path, $"a JsonExpr object must have exactly one key, found {fields.Entries.Count}");
        }
        var (key, value) = fields.Entries[0];
        // line 662: a Cedar value. Its path is built only when the value is a container or has an error.
        if (key == "Value")
        {
            return ReadValueAt(value, path, key, 0);
        }
        // line 799: one of the four variables.
        if (key == "Var")
        {
            return new VariableExpr(ReadString(value, path, key) switch
            {
                "principal" => Variable.Principal,
                "action" => Variable.Action,
                "resource" => Variable.Resource,
                "context" => Variable.Context,
                var other => throw new JsonPolicyException(Join(path, key), $"unknown variable \"{other}\""),
            });
        }
        var at = Join(path, key);
        switch (key)
        {
            case "Slot":
                // spec/docs/_policies/json-format.md, lines 845-847: a slot is not valid in a condition.
                throw new JsonPolicyException(at, "a slot is not valid in a condition");
            case "!":
                // line 850.
                return new UnaryExpr(UnaryOperator.Not, ReadArg(value, at));
            case "neg":
                // line 850.
                return new UnaryExpr(UnaryOperator.Negate, ReadArg(value, at));
            case "isEmpty":
                // line 850: the text form is the method call x.isEmpty().
                return new MethodCallExpr(ReadArg(value, at), "isEmpty", Array.Empty<Expr>());
            case "==" or "!=" or "<" or "<=" or ">" or ">=" or "in" or "&&" or "||" or "+" or "-" or "*":
                {
                    // line 884: left and right.
                    var (left, right) = ReadLeftRight(value, at);
                    return new BinaryExpr(BinaryOperatorOf(key), left, right);
                }
            case "contains" or "containsAll" or "containsAny" or "hasTag" or "getTag":
                {
                    // line 884: left and right; the text form is the method call left.name(right).
                    var (left, right) = ReadLeftRight(value, at);
                    return new MethodCallExpr(left, key, new[] { right }.AsReadOnly());
                }
            case ".":
                {
                    // line 922: left and attr (a string).
                    var members = Fields.Read(value, at);
                    members.Only("left", "attr");
                    return new AttributeAccessExpr(
                        ReadExpr(members.Require("left"), Join(at, "left")),
                        ReadString(members.Require("attr"), at, "attr"));
                }
            case "has":
                return ReadHas(value, at);
            case "is":
                {
                    // line 987: left, entity_type (a string) and optionally in (a JsonExpr object).
                    var members = Fields.Read(value, at);
                    members.Only("left", "entity_type", "in");
                    var target = ReadExpr(members.Require("left"), Join(at, "left"));
                    var type = ReadEntityType(members.Require("entity_type"), at, "entity_type");
                    Expr? inExpr = members.Has("in") ? ReadExpr(members.Get("in"), Join(at, "in")) : null;
                    return new IsExpr(target, type, inExpr);
                }
            case "like":
                {
                    // line 1011: left and pattern.
                    var members = Fields.Read(value, at);
                    members.Only("left", "pattern");
                    return new LikeExpr(
                        ReadExpr(members.Require("left"), Join(at, "left")),
                        ReadPattern(members.Require("pattern"), Join(at, "pattern")));
                }
            case "if-then-else":
                {
                    // line 1038: if, then and else.
                    var members = Fields.Read(value, at);
                    members.Only("if", "then", "else");
                    return new IfExpr(
                        ReadExpr(members.Require("if"), Join(at, "if")),
                        ReadExpr(members.Require("then"), Join(at, "then")),
                        ReadExpr(members.Require("else"), Join(at, "else")));
                }
            case "Set":
                // line 1097: an array of JsonExpr objects.
                return new SetExpr(ReadExprList(value, at));
            case "Record":
                {
                    // line 1121: an object whose keys are arbitrary and whose values are JsonExpr objects.
                    var entries = new List<RecordEntry>();
                    var members = Fields.Read(value, at);
                    foreach (var (name, item) in members.Entries)
                    {
                        entries.Add(new RecordEntry(name, ReadExpr(item, Join(at, name))));
                    }
                    return new RecordExpr(entries.AsReadOnly());
                }
            default:
                return ReadCall(key, value, at);
        }
    }

    // spec/docs/_policies/json-format.md, "Any other key" (line 1141): an extension function or method; the value is an
    // array of JsonExpr objects and the receiver of a method is the first argument.
    private static Expr ReadCall(string name, JsonElement value, string path)
    {
        var arguments = ReadExprList(value, path);
        if (ExtensionMethods.Contains(name))
        {
            if (arguments.Count == 0)
            {
                throw new JsonPolicyException(path, $"the method \"{name}\" needs a receiver as its first argument");
            }
            var rest = new List<Expr>(arguments.Count - 1);
            for (var i = 1; i < arguments.Count; i++)
            {
                rest.Add(arguments[i]);
            }
            return new MethodCallExpr(arguments[0], name, rest.AsReadOnly());
        }
        return new FunctionCallExpr(name.Split("::"), arguments);
    }

    // spec/docs/_policies/json-format.md, "has" (line 945): left and attr, a string or a non-empty list of identifiers.
    private static Expr ReadHas(JsonElement value, string path)
    {
        var members = Fields.Read(value, path);
        members.Only("left", "attr");
        var target = ReadExpr(members.Require("left"), Join(path, "left"));
        var attr = members.Require("attr");
        if (attr.ValueKind != JsonValueKind.Array)
        {
            return new HasExpr(target, new[] { ReadString(attr, path, "attr") }.AsReadOnly());
        }
        var attributes = new List<string>(attr.GetArrayLength());
        foreach (var item in attr.EnumerateArray())
        {
            attributes.Add(ReadString(item, path, "attr", attributes.Count));
        }
        if (attributes.Count == 0)
        {
            throw new JsonPolicyException(Join(path, "attr"), "the attribute path must not be empty");
        }
        return new HasExpr(target, attributes.AsReadOnly());
    }

    // spec/docs/_policies/json-format.md, "like" (line 1011): "Wildcard" or { "Literal": string }; line 1035: a literal
    // may be split into several elements, one code point per PatternChar.
    private static IReadOnlyList<PatternElement> ReadPattern(JsonElement value, string path)
    {
        if (value.ValueKind != JsonValueKind.Array)
        {
            throw new JsonPolicyException(path, "expected a JSON array");
        }
        var pattern = new List<PatternElement>();
        var index = 0;
        foreach (var item in value.EnumerateArray())
        {
            var current = index++;
            if (item.ValueKind == JsonValueKind.String)
            {
                if (ReadString(item, path, null, current) != "Wildcard")
                {
                    throw new JsonPolicyException(path + "[" + current + "]", "expected \"Wildcard\" or an object with the key \"Literal\"");
                }
                pattern.Add(PatternWildcard.Instance);
                continue;
            }
            var at = path + "[" + current + "]";
            var literal = Fields.Read(item, at);
            literal.Only("Literal");
            var text = ReadString(literal.Require("Literal"), at, "Literal");
            for (var i = 0; i < text.Length; i++)
            {
                if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    pattern.Add(new PatternChar(char.ConvertToUtf32(text[i], text[i + 1])));
                    i++;
                }
                else
                {
                    pattern.Add(new PatternChar(text[i]));
                }
            }
        }
        return pattern.AsReadOnly();
    }

    // spec/docs/_policies/json-format.md, "Value" (line 662): a Cedar value in the entity-attribute syntax of
    // spec/docs/_auth/entities-syntax.md; the nodes are those the text parser builds for the same text.
    // The value is the attribute <paramref name="key"/> of the object at <paramref name="parent"/>, or its element
    // number <paramref name="index"/> (key null); its path is built only for a container or for an error.
    private static Expr ReadValueAt(JsonElement element, string parent, string? key, int index)
    {
        if (!StackGuard.TryEnsureSufficientExecutionStack())
        {
            throw new JsonPolicyException(PathOf(parent, key, key is null ? index : -1), "nesting too deep");
        }
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                return new StringLiteral(ReadString(element, parent, key, key is null ? index : -1));
            case JsonValueKind.Number:
                // Integers are 64-bit, anything else is rejected.
                if (element.TryGetInt64(out var number))
                {
                    return new LongLiteral(number);
                }
                throw new JsonPolicyException(
                    PathOf(parent, key, key is null ? index : -1),
                    $"number {element.GetRawText()} is not an integer in the 64-bit range");
            case JsonValueKind.True:
                return new BoolLiteral(true);
            case JsonValueKind.False:
                return new BoolLiteral(false);
            case JsonValueKind.Array:
                {
                    var path = PathOf(parent, key, key is null ? index : -1);
                    var elements = new List<Expr>(element.GetArrayLength());
                    foreach (var item in element.EnumerateArray())
                    {
                        elements.Add(ReadValueAt(item, path, null, elements.Count));
                    }
                    return new SetExpr(elements.AsReadOnly());
                }
            case JsonValueKind.Object:
                return ReadObjectValue(element, PathOf(parent, key, key is null ? index : -1));
            default:
                throw new JsonPolicyException(PathOf(parent, key, key is null ? index : -1), "null is not a Cedar value");
        }
    }

    // The path of the key of the object at parent (or parent itself when key is null), followed by [index] when index
    // is at least 0: an element of the array at parent (key null) or of the array at that key.
    private static string PathOf(string parent, string? key, int index)
    {
        var path = key is null ? parent : Join(parent, key);
        return index < 0 ? path : path + "[" + index + "]";
    }

    private static Expr ReadObjectValue(JsonElement element, string path)
    {
        var fields = Fields.Read(element, path);
        if (fields.Has("__entity"))
        {
            // spec/docs/_auth/entities-syntax.md, "Entities": the escape for an entity reference.
            fields.Only("__entity");
            return new EntityLiteral(ReadEntity(element, path));
        }
        if (fields.Has("__extn"))
        {
            // spec/docs/_auth/entities-syntax.md, "Entities": the escape for an extension value; the text form is the
            // call fn("arg"). The argument is not checked here.
            fields.Only("__extn");
            var extnPath = Join(path, "__extn");
            var extn = Fields.Read(fields.Get("__extn"), extnPath);
            extn.Only("fn", "arg");
            var fn = ReadString(extn.Require("fn"), extnPath, "fn");
            var arg = ReadString(extn.Require("arg"), extnPath, "arg");
            return new FunctionCallExpr(fn.Split("::"), new Expr[] { new StringLiteral(arg) }.AsReadOnly());
        }
        // spec/docs/_auth/entities-syntax.md: any other object is a record.
        var entries = new List<RecordEntry>(fields.Entries.Count);
        foreach (var (name, item) in fields.Entries)
        {
            entries.Add(new RecordEntry(name, ReadValueAt(item, path, name, -1)));
        }
        return new RecordExpr(entries.AsReadOnly());
    }

    // spec/docs/_policies/json-format.md, line 850: an object with the single key arg.
    private static Expr ReadArg(JsonElement value, string path)
    {
        var members = Fields.Read(value, path);
        members.Only("arg");
        return ReadExpr(members.Require("arg"), Join(path, "arg"));
    }

    // spec/docs/_policies/json-format.md, line 886: an object with the keys left and right.
    private static (Expr Left, Expr Right) ReadLeftRight(JsonElement value, string path)
    {
        var members = Fields.Read(value, path);
        members.Only("left", "right");
        return (ReadExpr(members.Require("left"), Join(path, "left")), ReadExpr(members.Require("right"), Join(path, "right")));
    }

    private static IReadOnlyList<Expr> ReadExprList(JsonElement value, string path)
    {
        if (value.ValueKind != JsonValueKind.Array)
        {
            throw new JsonPolicyException(path, "expected a JSON array");
        }
        var list = new List<Expr>();
        foreach (var item in value.EnumerateArray())
        {
            list.Add(ReadExpr(item, path + "[" + list.Count + "]"));
        }
        return list.AsReadOnly();
    }

    // spec/docs/_policies/json-format.md, line 652: the operator keys of the binary form.
    private static BinaryOperator BinaryOperatorOf(string key) => key switch
    {
        "==" => BinaryOperator.Equal,
        "!=" => BinaryOperator.NotEqual,
        "<" => BinaryOperator.Less,
        "<=" => BinaryOperator.LessEqual,
        ">" => BinaryOperator.Greater,
        ">=" => BinaryOperator.GreaterEqual,
        "in" => BinaryOperator.In,
        "&&" => BinaryOperator.And,
        "||" => BinaryOperator.Or,
        "+" => BinaryOperator.Add,
        "-" => BinaryOperator.Subtract,
        _ => BinaryOperator.Multiply,
    };

    // A wrong JSON type is an error. The string is the key of the object at parent (or the element number index of the array at parent, key null, or of
    // the array at key); the path is built only for an error.
    private static string ReadString(JsonElement element, string parent, string? key, int index = -1)
    {
        if (element.ValueKind != JsonValueKind.String)
        {
            throw new JsonPolicyException(PathOf(parent, key, index), "expected a JSON string");
        }
        try
        {
            return element.GetString()!;
        }
        catch (InvalidOperationException)
        {
            throw new JsonPolicyException(PathOf(parent, key, index), "string is not valid Unicode");
        }
    }

    private static string Join(string path, string key)
    {
        if (!IsIdentifier(key))
        {
            return path + "[\"" + key + "\"]";
        }

        return path.Length == 0 ? key : path + "." + key;
    }

    private static bool IsIdentifier(string key)
    {
        if (key.Length == 0)
        {
            return false;
        }

        for (var i = 0; i < key.Length; i++)
        {
            var c = key[i];
            var letter = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || c == '_';
            if (!letter && !(i > 0 && c >= '0' && c <= '9'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The keys of one JSON object in document order (duplicate and unknown keys are errors).</summary>
    private sealed class Fields
    {
        private readonly string path;

        private Fields(string path, List<KeyValuePair<string, JsonElement>> entries)
        {
            this.path = path;
            Entries = entries;
        }

        public List<KeyValuePair<string, JsonElement>> Entries { get; }

        public static Fields Read(JsonElement element, string path)
        {
            if (element.ValueKind != JsonValueKind.Object)
            {
                throw new JsonPolicyException(path, "expected a JSON object");
            }
            var count = element.GetPropertyCount();
            var entries = new List<KeyValuePair<string, JsonElement>>(count);
            var keys = new KeyTracker(count);
            try
            {
                foreach (var property in element.EnumerateObject())
                {
                    if (!StrictJson.TryGetName(property, out var name))
                    {
                        throw new JsonPolicyException(path, "string is not valid Unicode");
                    }
                    if (!keys.Add(name))
                    {
                        throw new JsonPolicyException(path, $"duplicate key \"{name}\"");
                    }
                    entries.Add(new(name, property.Value));
                }
            }
            finally
            {
                keys.Release();
            }
            return new Fields(path, entries);
        }

        public bool Has(string key)
        {
            foreach (var entry in Entries)
            {
                if (entry.Key == key)
                {
                    return true;
                }
            }
            return false;
        }

        public JsonElement Get(string key)
        {
            foreach (var entry in Entries)
            {
                if (entry.Key == key)
                {
                    return entry.Value;
                }
            }
            throw new InvalidOperationException($"no key \"{key}\"");
        }

        public JsonElement Require(string key)
        {
            foreach (var entry in Entries)
            {
                if (entry.Key == key)
                {
                    return entry.Value;
                }
            }
            throw new JsonPolicyException(path, $"missing key \"{key}\"");
        }

        public void Only(params ReadOnlySpan<string> allowed)
        {
            foreach (var entry in Entries)
            {
                var known = false;
                foreach (var name in allowed)
                {
                    if (name == entry.Key)
                    {
                        known = true;
                        break;
                    }
                }
                if (!known)
                {
                    throw new JsonPolicyException(path, $"unknown key \"{entry.Key}\"");
                }
            }
        }
    }

    /// <summary>An error of the JSON policy reader. Internal control flow, never public.</summary>
    private sealed class JsonPolicyException : Exception
    {
        public JsonPolicyException(string path, string message)
            : base((path.Length == 0 ? "$" : path) + ": " + message)
        {
        }
    }
}
