using System.Text.Json;
using Cedrix.Model;

namespace Cedrix.Schema;

/// <summary>
/// Reads a schema in the JSON format (spec/docs/_schema/json-schema.md, grammar json-schema-grammar.md) into the syntax
/// tree that <see cref="NameResolver"/> resolves. Cedrix choices: where the prose and the grammar disagree the
/// prose wins; an unknown key, a duplicate key, a wrong JSON type and null are errors, and the message names the
/// JSON path (<c>$.Ns.entityTypes.User</c>). Annotations are checked and discarded, as in the text form.
/// </summary>
internal static class JsonSchemaReader
{
    private sealed class SchemaJsonException(string message) : Exception(message);

    // json-schema-grammar.md, "CommonTypes": RESERVED
    private static readonly HashSet<string> ReservedTypeNames =
        ["Bool", "Boolean", "Entity", "Extension", "Long", "Record", "Set", "String"];

    /// <summary>Reads the document. Returns the error as a diagnostic, or null.</summary>
    public static Diagnostic? Read(string json, out IReadOnlyList<NamespaceAst> namespaces)
    {
        namespaces = [];
        using var document = StrictJson.ParseDocument(json, out var syntax);
        if (document is null)
        {
            return syntax;
        }
        try
        {
            namespaces = Schema(document.RootElement);
            return null;
        }
        catch (SchemaJsonException e)
        {
            // Line 0; the message names the JSON path.
            return new Diagnostic(e.Message, 0, 0);
        }
    }

    // json-schema.md line 23: a schema is an object of namespaces; the empty name is the empty namespace.
    private static List<NamespaceAst> Schema(JsonElement root)
    {
        const string path = "$";
        ObjectOf(root, path);
        var result = new List<NamespaceAst>();
        foreach (var property in root.EnumerateObject())
        {
            var name = NameOf(property, path);
            var where = Child(path, name);
            // json-schema.md line 37: the namespace is an identifier path without the reserved __cedar.
            if (name.Length > 0 && !StrictJson.IsValidEntityType(name))
            {
                throw Fail(where, $"invalid namespace name \"{name}\"");
            }
            result.Add(Namespace(property.Value, where, name));
        }
        return result;
    }

    private static readonly string[] NamespaceKeys = ["entityTypes", "actions", "commonTypes", "annotations"];
    private static readonly string[] EnumEntityKeys = ["enum", "annotations"];
    private static readonly string[] EntityTypeKeys = ["memberOfTypes", "shape", "tags", "annotations"];
    private static readonly string[] ActionKeys = ["memberOf", "appliesTo", "annotations"];
    private static readonly string[] ActionRefKeys = ["id", "type"];
    private static readonly string[] AppliesToKeys = ["principalTypes", "resourceTypes", "context"];
    private static readonly string[] RecordTypeKeys = ["attributes", "type", "annotations"];
    private static readonly string[] RecordAttributeKeys = ["attributes", "type", "annotations", "required"];
    private static readonly string[] SetTypeKeys = ["element", "type", "annotations"];
    private static readonly string[] SetAttributeKeys = ["element", "type", "annotations", "required"];
    private static readonly string[] NamedTypeKeys = ["name", "type", "annotations"];
    private static readonly string[] NamedAttributeKeys = ["name", "type", "annotations", "required"];
    private static readonly string[] PlainTypeKeys = ["type", "annotations"];
    private static readonly string[] PlainAttributeKeys = ["type", "annotations", "required"];

    // json-schema.md lines 23 to 35: entityTypes and actions are mandatory, commonTypes is optional, any order;
    // line 93: a namespace may carry annotations.
    private static NamespaceAst Namespace(JsonElement element, string path, string name)
    {
        Object(element, path, NamespaceKeys);
        var decls = new List<DeclAst>();
        if (element.TryGetProperty("annotations", out var annotations))
        {
            Annotations(annotations, Child(path, "annotations"));
        }
        if (element.TryGetProperty("commonTypes", out var commonTypes))
        {
            CommonTypes(commonTypes, Child(path, "commonTypes"), decls);
        }
        EntityTypes(Require(element, "entityTypes", path), Child(path, "entityTypes"), decls);
        Actions(Require(element, "actions", path), Child(path, "actions"), decls);
        return new NamespaceAst(name.Length == 0 ? null : new PathRef(name, 0, 0), decls);
    }

    // json-schema.md lines 99 to 195
    private static void EntityTypes(JsonElement element, string path, List<DeclAst> decls)
    {
        ObjectOf(element, path);
        foreach (var property in element.EnumerateObject())
        {
            var name = NameOf(property, path);
            var where = Child(path, name);
            // json-schema.md line 120: the entity type name is an identifier (no namespace path).
            if (name.Contains("::") || !StrictJson.IsValidEntityType(name))
            {
                throw Fail(where, $"invalid entity type name \"{name}\"");
            }
            decls.Add(EntityType(property.Value, where, new NameDecl(name, 0, 0)));
        }
    }

    private static EntityDeclAst EntityType(JsonElement element, string path, NameDecl name)
    {
        // json-schema.md line 256 and grammar "EntityType": an enum entity type has only enum (and annotations).
        // A key that is not valid Unicode makes the lookup throw; the keys are checked (and reported) by Object below.
        JsonElement enumElement = default;
        var isEnum = false;
        if (element.ValueKind == JsonValueKind.Object)
        {
            try
            {
                isEnum = element.TryGetProperty("enum", out enumElement);
            }
            catch (InvalidOperationException)            {
                throw Fail(path, NotUnicode);
            }
        }
        if (isEnum)
        {
            Object(element, path, EnumEntityKeys);
            if (element.TryGetProperty("annotations", out var enumAnnotations))
            {
                Annotations(enumAnnotations, Child(path, "annotations"));
            }
            var ids = new List<string>();
            RequireArray(enumElement, path, "enum");
            var index = 0;
            foreach (var item in enumElement.EnumerateArray())
            {
                ids.Add(StrAt(item, path, "enum", index++));
            }
            if (ids.Count == 0)
            {
                throw Fail(Child(path, "enum"), "an enum needs at least one entity id");
            }
            return new EntityDeclAst([name], [], null, null, ids);
        }

        Object(element, path, EntityTypeKeys);
        if (element.TryGetProperty("annotations", out var annotations))
        {
            Annotations(annotations, Child(path, "annotations"));
        }
        // json-schema.md line 141: memberOfTypes empty or absent means no parents.
        var parents = new List<PathRef>();
        if (element.TryGetProperty("memberOfTypes", out var memberOfTypes))
        {
            RequireArray(memberOfTypes, path, "memberOfTypes");
            var index = 0;
            foreach (var item in memberOfTypes.EnumerateArray())
            {
                parents.Add(new PathRef(StrAt(item, path, "memberOfTypes", index++), 0, 0));
            }
        }
        // json-schema.md lines 166 and 186: the shape is a record (or a common type that is one); absent means {}.
        TypeAst? shape = null;
        if (element.TryGetProperty("shape", out var shapeElement))
        {
            shape = Type(shapeElement, Child(path, "shape"), false, out _);
        }
        // json-schema.md line 190: tags take any attribute type; absent means no tags.
        TypeAst? tags = null;
        if (element.TryGetProperty("tags", out var tagsElement))
        {
            tags = Type(tagsElement, Child(path, "tags"), false, out _);
        }
        return new EntityDeclAst([name], parents, shape, tags, null);
    }

    // json-schema.md lines 360 to 494
    private static void Actions(JsonElement element, string path, List<DeclAst> decls)
    {
        ObjectOf(element, path);
        foreach (var property in element.EnumerateObject())
        {
            // json-schema.md line 382: an action name is any string.
            var name = NameOf(property, path);
            decls.Add(Action(property.Value, Child(path, name), new NameDecl(name, 0, 0)));
        }
    }

    private static ActionDeclAst Action(JsonElement element, string path, NameDecl name)
    {
        Object(element, path, ActionKeys);
        if (element.TryGetProperty("annotations", out var annotations))
        {
            Annotations(annotations, Child(path, "annotations"));
        }
        // json-schema.md line 404: memberOf is optional; lines 412 and 444: an entry is an id string, or an
        // object with "id" and an optional "type".
        var parents = new List<ActionRefAst>();
        if (element.TryGetProperty("memberOf", out var memberOf))
        {
            RequireArray(memberOf, path, "memberOf");
            var index = 0;
            foreach (var item in memberOf.EnumerateArray())
            {
                parents.Add(ActionRef(item, path, "memberOf", index++));
            }
        }
        // appliesTo is optional; absent, the action applies to nothing (json-schema.md line 429 for the empty lists).
        AppliesToAst? appliesTo = null;
        if (element.TryGetProperty("appliesTo", out var appliesElement))
        {
            appliesTo = AppliesTo(appliesElement, Child(path, "appliesTo"));
        }
        return new ActionDeclAst([name], parents, appliesTo);
    }

    private static ActionRefAst ActionRef(JsonElement element, string arrayParent, string arrayKey, int index)
    {
        if (element.ValueKind == JsonValueKind.String)
        {
            return new ActionRefAst(null, TextOf(element, arrayParent, arrayKey, index), 0, 0);
        }
        var path = Index(Child(arrayParent, arrayKey), index);
        Object(element, path, ActionRefKeys);
        var id = StrIn(Require(element, "id", path), path, "id");
        string? type = null;
        if (element.TryGetProperty("type", out var typeElement))
        {
            type = StrIn(typeElement, path, "type");
        }
        return new ActionRefAst(type, id, 0, 0);
    }

    // json-schema.md lines 427 to 490: principalTypes, resourceTypes (grammar: both required), context optional.
    private static AppliesToAst AppliesTo(JsonElement element, string path)
    {
        Object(element, path, AppliesToKeys);
        var principals = EntityTypeNames(Require(element, "principalTypes", path), path, "principalTypes");
        var resources = EntityTypeNames(Require(element, "resourceTypes", path), path, "resourceTypes");
        // json-schema.md line 470: the context is optional and is a record type (the resolver checks that).
        TypeAst? context = null;
        if (element.TryGetProperty("context", out var contextElement))
        {
            context = Type(contextElement, Child(path, "context"), false, out _);
        }
        return new AppliesToAst(principals, resources, context);
    }

    private static List<PathRef> EntityTypeNames(JsonElement element, string parent, string key)
    {
        RequireArray(element, parent, key);
        var names = new List<PathRef>(element.GetArrayLength());
        var index = 0;
        foreach (var item in element.EnumerateArray())
        {
            names.Add(new PathRef(StrAt(item, parent, key, index++), 0, 0));
        }
        return names;
    }

    // json-schema.md lines 496 to 612: a common type is named and defined like an attribute type.
    private static void CommonTypes(JsonElement element, string path, List<DeclAst> decls)
    {
        ObjectOf(element, path);
        foreach (var property in element.EnumerateObject())
        {
            var name = NameOf(property, path);
            var where = Child(path, name);
            // json-schema-grammar.md, "CommonType": TYPENAME is an identifier that is not reserved.
            if (name.Contains("::") || !StrictJson.IsValidEntityType(name)
                || ReservedTypeNames.Contains(name))
            {
                throw Fail(where, $"invalid common type name \"{name}\"");
            }
            var type = Type(property.Value, where, false, out _);
            decls.Add(new TypeDeclAst(new NameDecl(name, 0, 0), type));
        }
    }

    // json-schema.md lines 196 to 356: an attribute type is an object with "type" and the keys that type needs.
    // isAttribute: json-schema.md lines 208 to 217, "required" belongs to an attribute of a record only.
    private static TypeAst Type(JsonElement element, string path, bool isAttribute, out bool required)
    {
        required = true;
        ObjectOf(element, path);
        var typeName = StrIn(Require(element, "type", path), path, "type");
        var keys = typeName switch
        {
            "Record" => isAttribute ? RecordAttributeKeys : RecordTypeKeys,
            "Set" => isAttribute ? SetAttributeKeys : SetTypeKeys,
            "Entity" or "Extension" or "EntityOrCommon" => isAttribute ? NamedAttributeKeys : NamedTypeKeys,
            _ => isAttribute ? PlainAttributeKeys : PlainTypeKeys,
        };
        UnknownKeys(element, path, keys);
        if (element.TryGetProperty("annotations", out var annotations))
        {
            Annotations(annotations, Child(path, "annotations"));
        }
        if (isAttribute && element.TryGetProperty("required", out var requiredElement))
        {
            required = requiredElement.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => throw Fail(Child(path, "required"), $"expected a boolean, found {Kind(requiredElement)}"),
            };
        }
        switch (typeName)
        {
            case "Record":
                return RecordType(Require(element, "attributes", path), Child(path, "attributes"));
            case "Set":
                // json-schema.md line 287: "element" describes the members.
                return new SetTypeAst(Type(Require(element, "element", path), Child(path, "element"), false, out _), 0, 0);
            case "Entity":
                // json-schema.md line 268: "name" is the entity type.
                return new EntityTypeAst(StrIn(Require(element, "name", path), path, "name"), 0, 0);
            case "Extension":
                // json-schema.md line 311: "name" is the extension type.
                return new ExtensionTypeAst(StrIn(Require(element, "name", path), path, "name"), 0, 0);
            case "EntityOrCommon":
                // json-schema.md lines 355 and 356: a common type, else an entity type; Bool, String, Long and the
                // extension names are found by the same rule as the text form.
                return new PathTypeAst(StrIn(Require(element, "name", path), path, "name"), 0, 0);
            case "String" or "Long":
                return new PrimitiveTypeAst(typeName, 0, 0);
            case "Boolean" or "Bool":
                // json-schema.md line 223: Bool is identical to Boolean.
                return new PrimitiveTypeAst("Bool", 0, 0);
            default:
                // json-schema.md lines 221 and 329: any other name is a common type name, or an extension type name.
                return new PathTypeAst(typeName, 0, 0);
        }
    }

    // json-schema.md lines 225 to 263: the attributes of a record.
    private static RecordTypeAst RecordType(JsonElement element, string path)
    {
        ObjectOf(element, path);
        var attributes = new List<AttributeAst>();
        foreach (var property in element.EnumerateObject())
        {
            var name = NameOf(property, path);
            var type = Type(property.Value, Child(path, name), true, out var required);
            attributes.Add(new AttributeAst(name, required, type, 0, 0));
        }
        return new RecordTypeAst(attributes, 0, 0);
    }

    // json-schema.md lines 192, 263, 494, 612: an annotation is a key-value pair of strings; checked, then dropped.
    private static void Annotations(JsonElement element, string path)
    {
        ObjectOf(element, path);
        foreach (var property in element.EnumerateObject())
        {
            var name = NameOf(property, path);
            if (property.Value.ValueKind != JsonValueKind.String)
            {
                throw Fail(Child(path, name), $"expected a string, found {Kind(property.Value)}");
            }
            // the text is dropped, but it is still decoded as before (an invalid string fails here, as it did)
            _ = TextOf(property.Value, path, name);
        }
    }

    // ---- helpers ----

    private static SchemaJsonException Fail(string path, string message) => new($"{path}: {message}");

    private const string NotUnicode = "string is not valid Unicode";

    /// <summary>The name of a property of the object at <paramref name="path"/>; fails when it is not valid Unicode.</summary>
    private static string NameOf(JsonProperty property, string path) =>
        StrictJson.TryGetName(property, out var name) ? name : throw Fail(path, NotUnicode);

    /// <summary>The text of a string element at <paramref name="parent"/>.<paramref name="key"/>[<paramref name="index"/>] (no index when negative); fails when it is not valid Unicode. The path is built only on failure.</summary>
    private static string TextOf(JsonElement element, string parent, string key, int index = -1)
    {
        try
        {
            return element.GetString()!;
        }
        catch (InvalidOperationException)
        {
            var path = Child(parent, key);
            throw Fail(index < 0 ? path : Index(path, index), NotUnicode);
        }
    }

    private static string Child(string path, string key) => path + "." + (key.Length == 0 ? "\"\"" : key);

    private static string Index(string path, int index) => $"{path}[{index}]";

    private static string Kind(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Null => "null",
        JsonValueKind.True or JsonValueKind.False => "a boolean",
        JsonValueKind.Number => "a number",
        JsonValueKind.String => "a string",
        JsonValueKind.Array => "an array",
        _ => "an object",
    };

    private static void ObjectOf(JsonElement element, string path)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw Fail(path, $"expected an object, found {Kind(element)}");
        }
        try
        {
            StrictJson.RequireUniqueKeys(element, path);
        }
        catch (ModelLoadException e)
        {
            throw Fail(path, e.Message);
        }
    }

    /// <summary>
    /// An object with only the <paramref name="allowed"/> keys, in one pass. The duplicate key check comes first: the
    /// first unknown key is only remembered while the rest of the keys are checked for duplicates.
    /// </summary>
    private static void Object(JsonElement element, string path, string[] allowed)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw Fail(path, $"expected an object, found {Kind(element)}");
        }
        var seen = 0;
        string? firstUnknown = null;
        List<string>? unknown = null;
        foreach (var property in element.EnumerateObject())
        {
            var slot = SlotOf(property, allowed);
            if (slot < 0)
            {
                var other = NameOf(property, path);
                unknown ??= [];
                if (unknown.Contains(other))
                {
                    throw Fail(path, $"duplicate key \"{other}\"");
                }
                unknown.Add(other);
                firstUnknown ??= other;
                continue;
            }
            var bit = 1 << slot;
            if ((seen & bit) != 0)
            {
                throw Fail(path, $"duplicate key \"{allowed[slot]}\"");
            }
            seen |= bit;
        }
        if (firstUnknown is not null)
        {
            throw Fail(path, $"unknown key \"{firstUnknown}\"");
        }
    }

    /// <summary>The unknown key check of an object that <see cref="ObjectOf"/> has already checked for duplicates.</summary>
    private static void UnknownKeys(JsonElement element, string path, string[] allowed)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (SlotOf(property, allowed) < 0)
            {
                throw Fail(path, $"unknown key \"{NameOf(property, path)}\"");
            }
        }
    }

    private static int SlotOf(JsonProperty property, string[] allowed)
    {
        for (var i = 0; i < allowed.Length; i++)
        {
            if (StrictJson.NameEquals(property, allowed[i]))
            {
                return i;
            }
        }
        return -1;
    }

    private static JsonElement Require(JsonElement element, string key, string path)
    {
        try
        {
            return element.TryGetProperty(key, out var value) ? value : throw Fail(path, $"missing key \"{key}\"");
        }
        catch (InvalidOperationException)        {
            // Another key of the object is not valid Unicode: the lookup compares it.
            throw Fail(path, NotUnicode);
        }
    }

    /// <summary>A string at <paramref name="parent"/>.<paramref name="key"/>; the path is built when it is wrong.</summary>
    private static string StrIn(JsonElement element, string parent, string key) =>
        element.ValueKind == JsonValueKind.String
            ? TextOf(element, parent, key)
            : throw Fail(Child(parent, key), $"expected a string, found {Kind(element)}");

    /// <summary>A string at <paramref name="parent"/>.<paramref name="key"/>[<paramref name="index"/>].</summary>
    private static string StrAt(JsonElement element, string parent, string key, int index) =>
        element.ValueKind == JsonValueKind.String
            ? TextOf(element, parent, key, index)
            : throw Fail(Index(Child(parent, key), index), $"expected a string, found {Kind(element)}");

    /// <summary>Requires an array at <paramref name="parent"/>.<paramref name="key"/>.</summary>
    private static void RequireArray(JsonElement element, string parent, string key)
    {
        if (element.ValueKind != JsonValueKind.Array)
        {
            throw Fail(Child(parent, key), $"expected an array, found {Kind(element)}");
        }
    }
}
