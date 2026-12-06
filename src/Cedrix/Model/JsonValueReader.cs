using System.Text.Json;

namespace Cedrix.Model;

/// <summary>An error found while reading JSON into the value model. Internal control flow, never public.</summary>
internal sealed class ModelLoadException : Exception
{
    public ModelLoadException(string message, string path = "")
        : base(message)
    {
        Path = path;
    }

    /// <summary>The dotted attribute path of the error, empty when there is none.</summary>
    public string Path { get; }
}

/// <summary>An entity as read from JSON, before its ancestors are closed.</summary>
internal sealed record RawEntity(EntityUid Uid, RecordValue Attributes, IReadOnlyList<EntityUid> Parents, RecordValue Tags);

/// <summary>
/// Reads the JSON forms of values, entities and contexts.
/// Source: spec/docs/_auth/entities-syntax.md, "Entities" and "Schema-based parsing".
/// </summary>
internal static class JsonValueReader
{
    /// <summary>
    /// Parses JSON text; forwards to <see cref="StrictJson.ParseDocument"/>. Kept so that the callers outside the
    /// reader (EntityStore, Request) stay unchanged.
    /// </summary>
    public static JsonDocument? ParseDocument(string json, out Diagnostic? diagnostic) =>
        StrictJson.ParseDocument(json, out diagnostic);

    /// <summary>
    /// Reads a JSON object as a record (attrs, tags, context). <paramref name="resolve"/> turns an <c>__extn</c>
    /// function and argument into a value, or null when they are invalid (a load failure).
    /// </summary>
    public static RecordValue ReadRecord(
        JsonElement element, string path, Func<string, string, Value?> resolve, ValueShape? shape = null) =>
        ReadRecordWith(element, path, resolve, shape as RecordShape, null, null);

    /// <summary>
    /// Reads a JSON object as a record. The shape of an attribute is looked up in <paramref name="recordShape"/>, or is
    /// <paramref name="uniformShape"/> for every attribute when there is no record shape. <paramref name="names"/> are the
    /// names of the properties when the caller has already checked them for duplicates; null checks them while reading,
    /// so that an earlier attribute's value error wins over a later duplicate key.
    /// </summary>
    private static RecordValue ReadRecordWith(
        JsonElement element,
        string path,
        Func<string, string, Value?> resolve,
        RecordShape? recordShape,
        ValueShape? uniformShape,
        string[]? names)
    {
        var count = element.GetPropertyCount();
        var attributes = new List<KeyValuePair<string, Value>>(count);
        var keys = new KeyTracker(names is null ? count : 0);
        try
        {
            var position = 0;
            foreach (var property in element.EnumerateObject())
            {
                string name;
                if (names is null)
                {
                    if (!StrictJson.TryGetName(property, out name))
                    {
                        throw new ModelLoadException("string is not valid Unicode", path);
                    }
                    if (!keys.Add(name))
                    {
                        // Cedrix choice: duplicate keys in one JSON object are rejected.
                        throw new ModelLoadException($"duplicate key \"{name}\"", path);
                    }
                }
                else
                {
                    name = names[position++];
                }
                ValueShape? childShape = uniformShape;
                if (recordShape is not null && !recordShape.Attributes.TryGetValue(name, out childShape))
                {
                    childShape = null;
                }
                attributes.Add(new(name, ReadChild(property.Value, path, name, 0, resolve, childShape)));
            }
        }
        finally
        {
            keys.Release();
        }
        return new RecordValue(attributes);
    }

    /// <summary>
    /// Reads the value of an attribute (<paramref name="name"/>) or an array element (<paramref name="index"/>, when
    /// <paramref name="name"/> is null) of the container at <paramref name="parent"/>. The child path is built only when
    /// the value is a container or when it reports an error.
    /// </summary>
    private static Value ReadChild(
        JsonElement element, string parent, string? name, int index, Func<string, string, Value?> resolve, ValueShape? shape)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
            case JsonValueKind.Array:
                return ReadValue(element, ChildPath(parent, name, index), resolve, shape);
            default:
                try
                {
                    return ReadValue(element, string.Empty, resolve, shape);
                }
                catch (ModelLoadException e)
                {
                    // a scalar value has no inner path: every error of it is reported at its own path.
                    throw new ModelLoadException(e.Message, ChildPath(parent, name, index));
                }
        }
    }

    private static string ChildPath(string parent, string? name, int index) =>
        name is null ? parent + "[" + index + "]" : parent.Length == 0 ? name : parent + "." + name;

    /// <summary>
    /// Reads one JSON value; <paramref name="resolve"/> as in <see cref="ReadRecord"/>. Without a
    /// <paramref name="shape"/> (or with <see cref="AnyShape"/>) the value is read without a schema.
    /// </summary>
    public static Value ReadValue(
        JsonElement element, string path, Func<string, string, Value?> resolve, ValueShape? shape = null)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                if (shape is ExtensionShape bare)
                {
                    // spec/docs/_auth/entities-syntax.md, "Schema-based parsing": with a schema "fn" may be omitted and
                    // the string is the argument of the constructor the schema names.
                    var text = ReadString(element, path);
                    return resolve(bare.Function, text)
                        ?? throw new ModelLoadException($"invalid extension value {bare.Function}(\"{text}\")", path);
                }
                return new StringValue(ReadString(element, path));
            case JsonValueKind.Number:
                // spec/docs/_auth/entities-syntax.md: integers are 64-bit; Cedrix choice: anything else is rejected.
                if (element.TryGetInt64(out var number))
                {
                    return new LongValue(number);
                }
                throw new ModelLoadException($"number {element.GetRawText()} is not an integer in the 64-bit range", path);
            case JsonValueKind.True:
                return new BoolValue(true);
            case JsonValueKind.False:
                return new BoolValue(false);
            case JsonValueKind.Array:
            {
                // spec/docs/_auth/entities-syntax.md: an array is a set.
                var elements = new List<Value>(element.GetArrayLength());
                var index = 0;
                var elementShape = (shape as SetShape)?.Element;
                foreach (var item in element.EnumerateArray())
                {
                    elements.Add(ReadChild(item, path, null, index, resolve, elementShape));
                    index++;
                }
                return new SetValue(elements);
            }
            case JsonValueKind.Object:
                return ReadObjectValue(element, path, resolve, shape);
            default:
                // Cedrix choice: null is rejected.
                throw new ModelLoadException("null is not a Cedar value", path);
        }
    }

    private static Value ReadObjectValue(
        JsonElement element, string path, Func<string, string, Value?> resolve, ValueShape? shape)
    {
        // The whole object is checked for duplicate keys once, before anything else: that check wins over value errors
        // inside it. An object with only the keys __entity and __extn needs no names for it.
        if (AllKnownUnique(element, path, "__entity", "__extn", null))
        {
            return ReadCheckedObjectValue(element, path, resolve, shape, null);
        }
        var keys = new KeyTracker(element.GetPropertyCount());
        try
        {
            foreach (var property in element.EnumerateObject())
            {
                if (!StrictJson.TryGetName(property, out var name))
                {
                    throw new ModelLoadException("string is not valid Unicode", path);
                }
                if (!keys.Add(name))
                {
                    throw new ModelLoadException($"duplicate key \"{name}\"", path);
                }
            }
            return ReadCheckedObjectValue(element, path, resolve, shape, keys.Names);
        }
        finally
        {
            keys.Release();
        }
    }

    /// <summary>Reads an object value whose keys are known to be unique; <paramref name="names"/> are its keys, if kept.</summary>
    private static Value ReadCheckedObjectValue(
        JsonElement element, string path, Func<string, string, Value?> resolve, ValueShape? shape, string[]? names)
    {
        if (element.TryGetProperty("__entity", out var entity))
        {
            RequireOnlyKey(element, "__entity", path);
            return new EntityValue(ReadTypeAndId(entity, "__entity", path, false));
        }
        if (element.TryGetProperty("__extn", out var extension))
        {
            RequireOnlyKey(element, "__extn", path);
            return ReadExtension(extension, path, resolve, false);
        }
        switch (shape)
        {
            case EntityShape:
                // spec/docs/_auth/entities-syntax.md, "Schema-based parsing": with a schema "__entity" may be omitted
                // where the schema says the value is an entity reference.
                return new EntityValue(ReadTypeAndId(element, "entity reference", path, true));
            case ExtensionShape:
                // spec/docs/_auth/entities-syntax.md, "Schema-based parsing": with a schema "__extn" may be omitted
                // where the schema says the value is an extension value.
                return ReadExtension(element, path, resolve, true);
        }
        // spec/docs/_auth/entities-syntax.md, "Schema-based parsing": otherwise an object is a record.
        return ReadRecordWith(element, path, resolve, shape as RecordShape, null, names);
    }

    /// <summary>
    /// True when every key of the object is one of the (up to three) known names and none repeats; throws on the first
    /// repeated key. False at the first other key, without a verdict on the rest: the caller then checks every key.
    /// </summary>
    private static bool AllKnownUnique(JsonElement element, string path, string a, string b, string? c)
    {
        var seen = 0;
        foreach (var property in element.EnumerateObject())
        {
            var bit = StrictJson.NameEquals(property, a) ? 1
                : StrictJson.NameEquals(property, b) ? 2
                : c is not null && StrictJson.NameEquals(property, c) ? 4
                : 0;
            if (bit == 0)
            {
                return false;
            }
            if ((seen & bit) != 0)
            {
                throw new ModelLoadException($"duplicate key \"{(bit == 1 ? a : bit == 2 ? b : c)}\"", path);
            }
            seen |= bit;
        }
        return true;
    }

    /// <summary>Reads the <c>{"fn", "arg"}</c> object of an extension value and resolves it.</summary>
    private static Value ReadExtension(
        JsonElement extension, string path, Func<string, string, Value?> resolve, bool uniqueChecked)
    {
        if (!uniqueChecked && extension.ValueKind == JsonValueKind.Object && !AllKnownUnique(extension, path, "fn", "arg", null))
        {
            StrictJson.RequireUniqueKeys(extension, path);
        }
        if (extension.ValueKind != JsonValueKind.Object || extension.GetPropertyCount() != 2
            || !extension.TryGetProperty("fn", out var fn) || fn.ValueKind != JsonValueKind.String
            || !extension.TryGetProperty("arg", out var arg) || arg.ValueKind != JsonValueKind.String)
        {
            // Cedrix choice
            throw new ModelLoadException("__extn needs exactly the string fields \"fn\" and \"arg\"", path);
        }
        // spec/docs/_auth/entities-syntax.md, lines 89 to 91: fn "is called with the arg value to produce the
        // final attribute value"; Cedrix choice: resolved while reading, a null result is a load failure.
        var fnText = ReadString(fn, path);
        var argText = ReadString(arg, path);
        return resolve(fnText, argText)
            ?? throw new ModelLoadException($"invalid extension value {fnText}(\"{argText}\")", path);
    }

    /// <summary>Reads a uid or parent:<c>{"type","id"}</c> or <c>{"__entity": {"type","id"}}</c>.</summary>
    public static EntityUid ReadUid(JsonElement element, string path)
    {
        // spec/docs/_auth/entities-syntax.md, "Entities": "uid" and each parent are objects with "type" and "id".
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new ModelLoadException("an entity reference must be an object", path);
        }
        if (!AllKnownUnique(element, path, "type", "id", "__entity"))
        {
            StrictJson.RequireUniqueKeys(element, path);
        }
        if (element.TryGetProperty("__entity", out var inner))
        {
            RequireOnlyKey(element, "__entity", path);
            return ReadTypeAndId(inner, "__entity", path, false);
        }
        return ReadTypeAndId(element, "entity reference", path, true);
    }

    /// <summary>Reads one entity object of an entities array; <paramref name="resolve"/> as in <see cref="ReadRecord"/>.</summary>
    /// <remarks>
    /// <paramref name="shapeOf"/> gives, for the uid of the entity, the shape of its attribute record and the shape of
    /// each of its tags (spec/docs/_auth/entities-syntax.md, "Schema-based parsing"); null reads without a schema.
    /// </remarks>
    public static RawEntity ReadEntity(
        JsonElement element,
        int index,
        Func<string, string, Value?> resolve,
        Func<EntityUid, (ValueShape? Attributes, ValueShape? Tag)>? shapeOf = null)
    {
        // spec/docs/_auth/entities-syntax.md, "Entities": each entity is a JSON object.
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new ModelLoadException(Where(index) + ": an entity must be a JSON object");
        }
        // One pass over the keys. The duplicate key check comes before the unknown key and missing key checks, so the
        // first unknown key is only remembered while the rest of the keys are checked for duplicates.
        // Cedrix choice: keys are uid, attrs, parents and optional tags; nothing else.
        JsonElement uidElement = default, attributesElement = default, parentsElement = default, tagsElement = default;
        var seen = 0;
        string? firstUnknown = null;
        List<string>? unknown = null;
        foreach (var property in element.EnumerateObject())
        {
            var bit = StrictJson.NameEquals(property, "uid") ? 1
                : StrictJson.NameEquals(property, "attrs") ? 2
                : StrictJson.NameEquals(property, "parents") ? 4
                : StrictJson.NameEquals(property, "tags") ? 8
                : 0;
            if (bit == 0)
            {
                if (!StrictJson.TryGetName(property, out var other))
                {
                    throw new ModelLoadException($"{Where(index)}: string is not valid Unicode");
                }
                unknown ??= [];
                if (unknown.Contains(other))
                {
                    throw new ModelLoadException($"{Where(index)}: duplicate key \"{other}\"");
                }
                unknown.Add(other);
                firstUnknown ??= other;
                continue;
            }
            if ((seen & bit) != 0)
            {
                var repeated = bit == 1 ? "uid" : bit == 2 ? "attrs" : bit == 4 ? "parents" : "tags";
                throw new ModelLoadException($"{Where(index)}: duplicate key \"{repeated}\"");
            }
            seen |= bit;
            switch (bit)
            {
                case 1:
                    uidElement = property.Value;
                    break;
                case 2:
                    attributesElement = property.Value;
                    break;
                case 4:
                    parentsElement = property.Value;
                    break;
                default:
                    tagsElement = property.Value;
                    break;
            }
        }
        if (firstUnknown is not null)
        {
            throw new ModelLoadException($"{Where(index)}: unknown key \"{firstUnknown}\"");
        }
        if ((seen & 1) == 0)
        {
            throw new ModelLoadException($"{Where(index)}: missing key \"uid\"");
        }
        if ((seen & 2) == 0)
        {
            throw new ModelLoadException($"{Where(index)}: missing key \"attrs\"");
        }
        if ((seen & 4) == 0)
        {
            throw new ModelLoadException($"{Where(index)}: missing key \"parents\"");
        }

        EntityUid uid;
        try
        {
            uid = ReadUid(uidElement, string.Empty);
        }
        catch (ModelLoadException e)
        {
            throw new ModelLoadException(Describe(Where(index), "field", e));
        }
        var (attributeShape, tagShape) = shapeOf?.Invoke(uid) ?? (null, null);

        RecordValue attributes;
        try
        {
            attributes = ReadRecordWith(
                RequireObject(attributesElement, "attrs"), string.Empty, resolve, attributeShape as RecordShape, null, null);
        }
        catch (ModelLoadException e)
        {
            throw new ModelLoadException(Describe(Named(uid), "attribute", e));
        }

        var parents = new List<EntityUid>();
        try
        {
            // spec/docs/_auth/entities-syntax.md, "Entities": "parents" is an array of entity references.
            if (parentsElement.ValueKind != JsonValueKind.Array)
            {
                throw new ModelLoadException("\"parents\" must be an array");
            }
            foreach (var parent in parentsElement.EnumerateArray())
            {
                parents.Add(ReadUid(parent, string.Empty));
            }
        }
        catch (ModelLoadException e)
        {
            throw new ModelLoadException(Describe(Named(uid), "parent", e));
        }

        var tags = RecordValue.Empty;
        if ((seen & 8) != 0)
        {
            try
            {
                tags = ReadRecordWith(RequireObject(tagsElement, "tags"), string.Empty, resolve, null, tagShape, null);
            }
            catch (ModelLoadException e)
            {
                throw new ModelLoadException(Describe(Named(uid), "tag", e));
            }
        }
        return new RawEntity(uid, attributes, parents, tags);
    }

    private static string Where(int index) => "entities[" + index + "]";

    private static string Named(EntityUid uid) => $"entity {Format(uid)}";

    /// <summary>
    /// Closes parent lists transitively. Terminates on cycles: every uid reachable through parents is an ancestor.
    /// Source: spec/docs/_policies/syntax-operators.md, "in" (transitive).
    /// </summary>
    public static IReadOnlySet<EntityUid> CloseAncestors(
        IReadOnlyCollection<EntityUid> parents,
        IReadOnlyDictionary<EntityUid, IReadOnlyCollection<EntityUid>> parentsOf,
        Stack<EntityUid> pending,
        HashSet<EntityUid> visited)
    {
        // pending and visited are scratch structures of the caller, emptied here; the result is a set of its own.
        pending.Clear();
        visited.Clear();
        foreach (var parent in parents)
        {
            pending.Push(parent);
        }
        while (pending.Count > 0)
        {
            var next = pending.Pop();
            if (!visited.Add(next))
            {
                continue;
            }
            if (parentsOf.TryGetValue(next, out var further))
            {
                foreach (var parent in further)
                {
                    pending.Push(parent);
                }
            }
        }
        return new HashSet<EntityUid>(visited);
    }

    /// <summary>Formats a uid for messages, for example <c>User::"a"</c>.</summary>
    public static string Format(EntityUid uid) => $"{uid.Type}::\"{uid.Id}\"";

    private static EntityUid ReadTypeAndId(JsonElement element, string what, string path, bool uniqueChecked)
    {
        if (!uniqueChecked && element.ValueKind == JsonValueKind.Object && !AllKnownUnique(element, path, "type", "id", null))
        {
            StrictJson.RequireUniqueKeys(element, path);
        }
        if (element.ValueKind != JsonValueKind.Object || element.GetPropertyCount() != 2
            || !element.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String
            || !element.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String)
        {
            // Cedrix choice
            throw new ModelLoadException($"{what} needs exactly the string fields \"type\" and \"id\"", path);
        }
        var typeName = ReadString(type, path);
        RequireEntityType(typeName, path);
        return new EntityUid(typeName, ReadString(id, path));
    }

    private static void RequireEntityType(string typeName, string path)
    {
        if (!StrictJson.IsValidEntityType(typeName))
        {
            throw new ModelLoadException($"invalid entity type \"{typeName}\"", path);
        }
    }

    /// <summary>
    /// Makes, for an entity built from objects, the checks that otherwise only reading makes: the types of its uid, its
    /// parents and every nested entity reference, and the Unicode of every string. It also refuses an
    /// <see cref="UnresolvedExtensionValue"/>, which reading never produces. The messages are those of
    /// <see cref="ReadEntity"/>.
    /// </summary>
    public static void CheckEntity(RawEntity entity, int index)
    {
        try
        {
            RequireUid(entity.Uid, string.Empty);
        }
        catch (ModelLoadException e)
        {
            throw new ModelLoadException(Describe(Where(index), "field", e));
        }

        CheckEntityRecord(entity.Uid, entity.Attributes, "attribute");

        try
        {
            foreach (var parent in entity.Parents)
            {
                RequireUid(parent, string.Empty);
            }
        }
        catch (ModelLoadException e)
        {
            throw new ModelLoadException(Describe(Named(entity.Uid), "parent", e));
        }

        CheckEntityRecord(entity.Uid, entity.Tags, "tag");
    }

    /// <summary>Checks the attribute record or the tag record of an entity built from objects.</summary>
    private static void CheckEntityRecord(EntityUid owner, RecordValue record, string kind)
    {
        bool resolved;
        try
        {
            resolved = CheckRecord(record, string.Empty);
        }
        catch (ModelLoadException e)
        {
            throw new ModelLoadException(Describe(Named(owner), kind, e));
        }
        if (!resolved)
        {
            throw new ModelLoadException($"{Named(owner)}: unresolved extension value");
        }
    }

    /// <summary>False at the first unresolved extension value; throws on the first failed reader check.</summary>
    private static bool CheckRecord(RecordValue record, string path)
    {
        foreach (var (name, value) in record.Attributes)
        {
            RequireValidUnicode(name, path);
            if (!CheckChild(value, path, name, 0))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>The counterpart of <see cref="ReadChild"/> for a value built from objects, with the same paths.</summary>
    private static bool CheckChild(Value value, string parent, string? name, int index)
    {
        switch (value)
        {
            case RecordValue record:
                return CheckRecord(record, ChildPath(parent, name, index));
            case SetValue set:
                var path = ChildPath(parent, name, index);
                for (var i = 0; i < set.Count; i++)
                {
                    if (!CheckChild(set.Elements[i], path, null, i))
                    {
                        return false;
                    }
                }
                return true;
            case UnresolvedExtensionValue:
                return false;
            default:
                try
                {
                    if (value is StringValue text)
                    {
                        RequireValidUnicode(text.Value, string.Empty);
                    }
                    else if (value is EntityValue reference)
                    {
                        RequireUid(reference.Uid, string.Empty);
                    }
                }
                catch (ModelLoadException e)
                {
                    throw new ModelLoadException(e.Message, ChildPath(parent, name, index));
                }
                return true;
        }
    }

    /// <summary>The checks of <see cref="ReadTypeAndId"/> on a uid built from objects, in the same order.</summary>
    private static void RequireUid(EntityUid uid, string path)
    {
        RequireValidUnicode(uid.Type, path);
        RequireEntityType(uid.Type, path);
        RequireValidUnicode(uid.Id, path);
    }

    /// <summary>Rejects a string with an unpaired surrogate.</summary>
    private static void RequireValidUnicode(string text, string path)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (!char.IsSurrogate(text[i]))
            {
                continue;
            }
            if (i + 1 >= text.Length || !char.IsSurrogatePair(text[i], text[i + 1]))
            {
                throw InvalidUnicode(path);
            }
            i++;
        }
    }

    // Cedrix choice: a string that is not valid Unicode is rejected.
    private static ModelLoadException InvalidUnicode(string path) => new("string is not valid Unicode", path);

    private static string ReadString(JsonElement element, string path)
    {
        try
        {
            return element.GetString()!;
        }
        catch (InvalidOperationException)
        {
            throw InvalidUnicode(path);
        }
    }

    private static JsonElement RequireObject(JsonElement element, string what)
    {
        // spec/docs/_auth/entities-syntax.md, "Entities": "attrs" and "tags" are JSON objects (maps).
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new ModelLoadException($"\"{what}\" must be a JSON object");
        }
        return element;
    }

    private static void RequireOnlyKey(JsonElement element, string key, string path)
    {
        if (element.GetPropertyCount() != 1)
        {
            // Cedrix choice: an __entity or __extn object has no other key.
            throw new ModelLoadException($"an object with \"{key}\" must have no other key", path);
        }
    }

    /// <summary>Formats an error with its attribute path: <c>User::"a", attribute "x.y": message</c>.</summary>
    public static string Describe(string subject, string kind, ModelLoadException e) =>
        e.Path.Length == 0 ? $"{subject}: {e.Message}" : $"{subject}, {kind} \"{e.Path}\": {e.Message}";
}
