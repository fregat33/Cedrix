using System.Collections.Frozen;
using Cedrix.Model;
using Cedrix.Schema;

namespace Cedrix;

/// <summary>
/// A Cedar schema read from the human-readable <c>.cedarschema</c> format: entity types, actions and attribute types,
/// with common types inlined. Immutable.
/// (The root type is not named <c>Schema</c>, which would clash with the namespace <c>Cedrix.Schema</c>; Cedrix choice.)
/// </summary>
public sealed class CedarSchema
{
    private CedarSchema(
        IReadOnlyDictionary<string, EntityTypeSchema> entityTypes,
        IReadOnlyDictionary<EntityUid, ActionSchema> actions)
    {
        EntityTypes = entityTypes;
        Actions = actions;
        IsComplete = !entityTypes.Values.Any(e => e.IsExternal) && !actions.Values.Any(a => a.IsExternal);
    }

    /// <summary>The entity types by fully qualified name, for example <c>App::User</c> or <c>User</c>.</summary>
    public IReadOnlyDictionary<string, EntityTypeSchema> EntityTypes { get; }

    /// <summary>The actions by action entity, for example <c>EntityUid("App::Action", "read")</c>.</summary>
    public IReadOnlyDictionary<EntityUid, ActionSchema> Actions { get; }

    /// <summary>
    /// True when no entity type and no action is external (spec/lean/Cedar/Validation/PartialSchema.lean,
    /// PartialSchema.isComplete).
    /// </summary>
    public bool IsComplete { get; }

    /// <summary>
    /// Parses a schema in the human-readable format (spec/docs/_schema/human-readable-schema-grammar.md).
    /// A type nested more than 100 levels deep is an error.
    /// </summary>
    /// <param name="text">The schema text. Must not be null.</param>
    /// <returns>
    /// The schema, or a failure. A text with syntax errors gives one diagnostic per syntax error found, in source order,
    /// at most 100; the first is the earliest error. Each is at the line and column of its token. Names are resolved only
    /// in a text without syntax errors; a name error gives one diagnostic.
    /// </returns>
    public static Result<CedarSchema> Parse(string text)
    {
        Guard.ThrowIfNull(text);
        var errors = SchemaParser.Parse(text, out var namespaces);
        if (errors.Count > 0)
        {
            return Result<CedarSchema>.Failure(errors.Select(e => new Diagnostic(e.Message, e.Line, e.Column)).ToList());
        }
        return Resolve(namespaces, null);
    }

    /// <summary>
    /// Reads a schema in the JSON format (spec/docs/_schema/json-schema.md). Names are resolved as for the text format,
    /// so the result equals the schema of the same declarations read with <see cref="Parse"/>. Annotations are checked and
    /// dropped. Unknown keys, duplicate keys, wrong JSON types and null are errors.
    /// </summary>
    /// <param name="json">The schema document. Must not be null.</param>
    /// <returns>
    /// The schema, or a failure with one diagnostic: a JSON syntax error with its line and column, or any other error at
    /// line 0, column 0, with a message that names the JSON path where there is one.
    /// </returns>
    public static Result<CedarSchema> FromJson(string json)
    {
        Guard.ThrowIfNull(json);
        var diagnostic = JsonSchemaReader.Read(json, out var namespaces);
        if (diagnostic is not null)
        {
            return Result<CedarSchema>.Failure(diagnostic);
        }
        return Resolve(namespaces, null);
    }

    /// <summary>
    /// Writes the schema in the JSON format (spec/docs/_schema/json-schema.md), indented. Lines end with <c>\n</c> on every platform. Namespaces are the name
    /// prefixes of the entity types and actions, sorted ordinally. Annotations are not written (the model has dropped them)
    /// and common types are written inlined.
    /// </summary>
    /// <returns>
    /// The JSON text. <see cref="FromJson"/> of it succeeds and gives an equal schema for every schema the corpus
    /// round-trip tests cover (every text schema of the conformance corpus).
    /// </returns>
    /// <exception cref="InvalidOperationException">The schema holds a type the writer does not know (an internal invariant).</exception>
    /// <exception cref="NotSupportedException">The schema has external declarations (<see cref="IsComplete"/> is false).</exception>
    public string ToJson()
    {
        // spec/docs/_schema/json-schema.md has no form for external declarations.
        if (!IsComplete)
        {
            throw new NotSupportedException("a schema with external declarations has no JSON form");
        }
        return JsonSchemaWriter.Write(this);
    }

    private static Result<CedarSchema> Resolve(IReadOnlyList<NamespaceAst> namespaces, SchemaError? error)
    {
        var entityTypes = new Dictionary<string, EntityTypeSchema>();
        var actions = new Dictionary<EntityUid, ActionSchema>();
        error ??= NameResolver.Resolve(namespaces, out entityTypes, out actions);
        if (error is not null)
        {
            return Result<CedarSchema>.Failure(new Diagnostic(error.Message, error.Line, error.Column));
        }
        return Result<CedarSchema>.Success(new CedarSchema(entityTypes.ToFrozenDictionary(), actions.ToFrozenDictionary()));
    }
}
