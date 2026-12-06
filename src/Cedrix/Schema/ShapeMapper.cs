using Cedrix.Model;

namespace Cedrix.Schema;

/// <summary>
/// Maps a schema type to the shape the JSON reader uses.
/// Source: spec/docs/_auth/entities-syntax.md, "Schema-based parsing" (Cedrix choice).
/// </summary>
internal static class ShapeMapper
{
    /// <summary>The shape of a schema type: entity references and extension values are the implicit forms.</summary>
    public static ValueShape FromSchema(SchemaType type) => type switch
    {
        EntityRefType => EntityShape.Instance,
        // The schema name of the IP type is ipaddr, its constructor is ip (spec/docs/_schema/human-readable-schema.md).
        ExtensionType x => new ExtensionShape(x.Name == "ipaddr" ? "ip" : x.Name),
        SetType s => new SetShape(FromSchema(s.Element)),
        RecordType r => FromSchema(r),
        _ => AnyShape.Instance,
    };

    /// <summary>The shape of a record type.</summary>
    public static RecordShape FromSchema(RecordType record) =>
        new(record.Attributes.ToDictionary(a => a.Key, a => FromSchema(a.Value.Type), StringComparer.Ordinal));
}
