using Cedrix.Syntax;

namespace Cedrix;

/// <summary>
/// An ordered set of Cedar policies, parsed from policy text.
/// </summary>
public sealed class PolicySet
{
    private PolicySet(IReadOnlyList<Policy> policies, SourceMap source)
    {
        Policies = policies;
        Source = source;
        var lowered = new Evaluation.Expr[policies.Count];
        for (var i = 0; i < lowered.Length; i++)
        {
            lowered[i] = Evaluation.Lowering.Policy(policies[i]);
        }

        Lowered = lowered;
    }

    /// <summary>The policies lowered once at construction, in the order of <see cref="Policies"/>.</summary>
    internal IReadOnlyList<Evaluation.Expr> Lowered { get; }

    /// <summary>Where the syntax nodes of <see cref="Policies"/> are in the text; empty without policy text.</summary>
    internal SourceMap Source { get; }

    /// <summary>The policies in the order of the text. Their ids are <c>policy0</c>, <c>policy1</c>, ...</summary>
    public IReadOnlyList<Policy> Policies { get; }

    /// <summary>
    /// Parses Cedar policy text (spec/docs/_policies/syntax-grammar.md) into syntax trees.
    /// On failure, reports one diagnostic per syntax error found, in source order, at most 100; the first is the
    /// earliest error. After an error the parser resumes at the next policy.
    /// An expression nested more than 200 levels deep is an error.
    /// </summary>
    /// <param name="text">The policy text. Must not be null.</param>
    /// <returns>
    /// The policy set, or one diagnostic per syntax error found, in source order, at most 100; the first is the earliest
    /// error. Each diagnostic has a line and column.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
    public static Result<PolicySet> Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var parsed = PolicyParser.ParsePolicies(text, out var source);
        return parsed.IsSuccess
            ? Result<PolicySet>.Success(new PolicySet(parsed.Value!, source))
            : Result<PolicySet>.Failure(parsed.Diagnostics);
    }

    /// <summary>
    /// Reads policies in the Cedar JSON policy format (spec/docs/_policies/json-format.md) into the same syntax trees
    /// as <see cref="Parse"/>. Two shapes are accepted: a policy set, an object with the key <c>staticPolicies</c>
    /// (the ids are its keys in document order; <c>templates</c> and <c>templateLinks</c> must be missing or empty),
    /// and a single policy, an object with the key <c>effect</c> (id <c>policy0</c>). Slots and templates are not supported.
    /// Stops at the first error and reports it as exactly one diagnostic: invalid JSON has a 1-based line and column;
    /// any other error has line 0 and column 0 and a message that starts with the JSON path of the error
    /// (for example <c>staticPolicies.policy0.conditions[0].body: ...</c>, <c>$</c> for the document itself).
    /// </summary>
    /// <param name="json">The JSON text. Must not be null.</param>
    /// <returns>The policy set, or one diagnostic.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="json"/> is null.</exception>
    public static Result<PolicySet> FromJson(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        var read = JsonPolicyReader.ReadPolicySet(json);
        return read.IsSuccess
            ? Result<PolicySet>.Success(new PolicySet(read.Value!, SourceMap.Empty))
            : Result<PolicySet>.Failure(read.Diagnostics[0]);
    }

    /// <summary>
    /// Writes the set in the Cedar JSON policy format (spec/docs/_policies/json-format.md), indented. Lines end with <c>\n</c> on every platform. Every policy of the
    /// set is written as a static policy under its <see cref="Policy.Id"/>, in the order of <see cref="Policies"/>,
    /// followed by <c>"templates": {}</c> and <c>"templateLinks": []</c>. An empty set gives those three keys with empty values.
    /// </summary>
    /// <returns>
    /// The JSON text. <see cref="FromJson"/> of it succeeds for every policy set the corpus round-trip tests cover
    /// (every policy of the conformance corpus that has a text form) and gives the same ids, annotations and printed policies.
    /// </returns>
    /// <exception cref="NotSupportedException">
    /// A policy has no JSON form, for example it calls an unknown name in method form (<c>unknown method 'foo'</c>);
    /// the message names the cause.
    /// </exception>
    public string ToJson() => JsonPolicyWriter.WriteSet(Policies);
}
