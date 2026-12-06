using System.Text.Json;
using Cedrix.Extensions;
using Cedrix.Model;
using Cedrix.Schema;

namespace Cedrix;

/// <summary>
/// An authorization request.
/// Source: spec/lean/Cedar/Spec/Request.lean, Request (principal, action, resource, context as a map).
/// </summary>
/// <param name="Principal">The principal.</param>
/// <param name="Action">The action.</param>
/// <param name="Resource">The resource.</param>
/// <param name="Context">The context record.</param>
public sealed record Request(EntityUid Principal, EntityUid Action, EntityUid Resource, RecordValue Context)
{
    /// <summary>Loads a request context JSON text into a record value.</summary>
    /// <param name="json">The JSON text. Must not be null. The root must be a JSON object (Cedrix choice).</param>
    /// <returns>The record, or one diagnostic.</returns>
    public static Result<RecordValue> ContextFromJson(string json) => ReadContext(json, null);

    /// <summary>
    /// Loads a request context JSON text against a schema: the shape is the context record of <paramref name="action"/>,
    /// so entity references and extension values may be written in the implicit form
    /// (spec/docs/_auth/entities-syntax.md, "Schema-based parsing"; Cedrix choice). An action the schema does not
    /// declare reads without a schema; <see cref="Validator.ValidateRequest"/> rejects such a request later.
    /// </summary>
    /// <param name="json">The JSON text. Must not be null. The root must be a JSON object (Cedrix choice).</param>
    /// <param name="schema">The schema. Must not be null.</param>
    /// <param name="action">The action of the request. Must not be null.</param>
    /// <returns>The record, or one diagnostic.</returns>
    public static Result<RecordValue> ContextFromJson(string json, CedarSchema schema, EntityUid action)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(action);
        return ReadContext(json, schema.Actions.TryGetValue(action, out var declared) ? ShapeMapper.FromSchema(declared.Context) : null);
    }

    private static Result<RecordValue> ReadContext(string json, ValueShape? shape)
    {
        ArgumentNullException.ThrowIfNull(json);
        using var document = JsonValueReader.ParseDocument(json, out var syntaxError);
        if (document is null)
        {
            return Result<RecordValue>.Failure(syntaxError!);
        }
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            return Result<RecordValue>.Failure(new Diagnostic("The context must be a JSON object.", 0, 0));
        }
        try
        {
            // Cedrix choice: __extn values are resolved while reading.
            return Result<RecordValue>.Success(
                JsonValueReader.ReadRecord(document.RootElement, string.Empty, ExtensionFunctions.Construct, shape));
        }
        catch (ModelLoadException e)
        {
            return Result<RecordValue>.Failure(new Diagnostic(JsonValueReader.Describe("context", "attribute", e), 0, 0));
        }
    }
}
