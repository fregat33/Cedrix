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
    /// Links schemas and resolves each external declaration against a definition of the same name
    /// (spec/docs/_schema/schema-linking.md; spec/lean/Cedar/Validation/Linker.lean, link). Several schemas are linked
    /// left to right. The inputs are not changed. A declaration that no schema defines stays external.
    /// </summary>
    /// <param name="schemas">The schemas. Must not be null or empty, and no element may be null.</param>
    /// <returns>
    /// The linked schema (a single schema is returned as it is), or a failure with one diagnostic at line 0, column 0 for
    /// the first of these cases: an entity type is also the type of an action; an entity type is defined twice (two
    /// enumerated definitions with the same ids merge); an action is defined twice; an external entity type links to an
    /// enumerated entity type; an enumerated entity type has different values in different schemas; an external entity
    /// type has ancestors absent from its definition; linking would add ancestors to a defined entity type; declarations
    /// of an action have different parents.
    /// </returns>
    /// <exception cref="ArgumentNullException">The array or one of its elements is null.</exception>
    /// <exception cref="ArgumentException">The array is empty.</exception>
    public static Result<CedarSchema> Link(params CedarSchema[] schemas)
    {
        Guard.ThrowIfNull(schemas);
        foreach (var schema in schemas)
        {
            Guard.ThrowIfNull(schema, nameof(schemas));
        }
        if (schemas.Length == 0)
        {
            throw new ArgumentException("at least one schema is required", nameof(schemas));
        }
        var result = schemas[0];
        for (var i = 1; i < schemas.Length; i++)
        {
            var error = SchemaLinker.Link(
                result.EntityTypes,
                result.Actions,
                schemas[i].EntityTypes,
                schemas[i].Actions,
                out var entityTypes,
                out var actions);
            if (error is not null)
            {
                return Result<CedarSchema>.Failure(new Diagnostic(error, 0, 0));
            }
            result = new CedarSchema(entityTypes.ToFrozenDictionary(), actions.ToFrozenDictionary());
        }
        return Result<CedarSchema>.Success(result);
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
