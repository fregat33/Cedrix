using System.Text;
using System.Text.Json;

namespace Cedrix.Schema;

/// <summary>
/// Writes the resolved model as a schema in the JSON format of spec/docs/_schema/json-schema.md. Fully qualified names
/// are grouped into namespaces by their prefix; common types are already inlined, so none is written.
/// </summary>
internal static class JsonSchemaWriter
{
    internal static string Write(CedarSchema schema)
    {
        var namespaces = new SortedDictionary<string, (List<EntityTypeSchema> Entities, List<ActionSchema> Actions)>(
            StringComparer.Ordinal);
        foreach (var entity in schema.EntityTypes.Values)
        {
            Group(namespaces, NamespaceOf(entity.Name)).Entities.Add(entity);
        }
        foreach (var action in schema.Actions.Values)
        {
            // The action entity type is <namespace>::Action, or Action outside any namespace.
            var type = action.Uid.Type;
            var ns = type == "Action" ? "" : type.Substring(0, type.Length - "::Action".Length);
            Group(namespaces, ns).Actions.Add(action);
        }

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, NewLine = "\n" }))
        {
            writer.WriteStartObject();
            foreach (var (name, (entities, actions)) in namespaces)
            {
                writer.WriteStartObject(name);
                writer.WriteStartObject("entityTypes");
                foreach (var entity in entities.OrderBy(e => e.Name, StringComparer.Ordinal))
                {
                    WriteEntityType(writer, entity);
                }
                writer.WriteEndObject();
                writer.WriteStartObject("actions");
                foreach (var action in actions.OrderBy(a => a.Uid.Id, StringComparer.Ordinal))
                {
                    WriteAction(writer, action);
                }
                writer.WriteEndObject();
                writer.WriteEndObject();
            }
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static (List<EntityTypeSchema> Entities, List<ActionSchema> Actions) Group(
        SortedDictionary<string, (List<EntityTypeSchema> Entities, List<ActionSchema> Actions)> namespaces, string ns)
    {
        if (!namespaces.TryGetValue(ns, out var group))
        {
            group = ([], []);
            namespaces[ns] = group;
        }
        return group;
    }

    private static string NamespaceOf(string qualifiedName)
    {
        var index = qualifiedName.LastIndexOf("::", StringComparison.Ordinal);
        return index < 0 ? "" : qualifiedName.Substring(0, index);
    }

    private static string SimpleName(string qualifiedName)
    {
        var index = qualifiedName.LastIndexOf("::", StringComparison.Ordinal);
        return index < 0 ? qualifiedName : qualifiedName.Substring(index + 2);
    }

    private static void WriteEntityType(Utf8JsonWriter writer, EntityTypeSchema entity)
    {
        writer.WriteStartObject(SimpleName(entity.Name));
        if (entity.EnumIds is { } ids)
        {
            writer.WriteStartArray("enum");
            foreach (var id in ids)
            {
                writer.WriteStringValue(id);
            }
            writer.WriteEndArray();
        }
        else
        {
            if (entity.MemberOfTypes.Count > 0)
            {
                writer.WriteStartArray("memberOfTypes");
                foreach (var parent in entity.MemberOfTypes.OrderBy(p => p, StringComparer.Ordinal))
                {
                    writer.WriteStringValue(parent);
                }
                writer.WriteEndArray();
            }
            if (entity.Attributes.Attributes.Count > 0)
            {
                writer.WritePropertyName("shape");
                WriteType(writer, entity.Attributes);
            }
            if (entity.Tags is { } tags)
            {
                writer.WritePropertyName("tags");
                WriteType(writer, tags);
            }
        }
        writer.WriteEndObject();
    }

    private static void WriteAction(Utf8JsonWriter writer, ActionSchema action)
    {
        writer.WriteStartObject(action.Uid.Id);
        if (action.MemberOf.Count > 0)
        {
            writer.WriteStartArray("memberOf");
            foreach (var parent in action.MemberOf.OrderBy(p => p.Type, StringComparer.Ordinal)
                         .ThenBy(p => p.Id, StringComparer.Ordinal))
            {
                writer.WriteStartObject();
                writer.WriteString("id", parent.Id);
                writer.WriteString("type", parent.Type);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }
        writer.WriteStartObject("appliesTo");
        writer.WriteStartArray("principalTypes");
        foreach (var principal in action.PrincipalTypes)
        {
            writer.WriteStringValue(principal);
        }
        writer.WriteEndArray();
        writer.WriteStartArray("resourceTypes");
        foreach (var resource in action.ResourceTypes)
        {
            writer.WriteStringValue(resource);
        }
        writer.WriteEndArray();
        writer.WritePropertyName("context");
        WriteType(writer, action.Context);
        writer.WriteEndObject();
        writer.WriteEndObject();
    }

    private static void WriteType(Utf8JsonWriter writer, SchemaType type, bool required = true)
    {
        writer.WriteStartObject();
        switch (type)
        {
            case BoolType:
                writer.WriteString("type", "Boolean");
                break;
            case LongType:
                writer.WriteString("type", "Long");
                break;
            case StringType:
                writer.WriteString("type", "String");
                break;
            case EntityRefType entity:
                writer.WriteString("type", "Entity");
                writer.WriteString("name", entity.TypeName);
                break;
            case ExtensionType extension:
                writer.WriteString("type", "Extension");
                writer.WriteString("name", extension.Name);
                break;
            case SetType set:
                writer.WriteString("type", "Set");
                writer.WritePropertyName("element");
                WriteType(writer, set.Element);
                break;
            case RecordType record:
                writer.WriteString("type", "Record");
                writer.WriteStartObject("attributes");
                foreach (var (name, attribute) in record.Attributes.OrderBy(a => a.Key, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(name);
                    WriteType(writer, attribute.Type, attribute.Required);
                }
                writer.WriteEndObject();
                break;
            default:
                throw new InvalidOperationException("unknown schema type " + type);
        }
        if (!required)
        {
            writer.WriteBoolean("required", false);
        }
        writer.WriteEndObject();
    }
}
