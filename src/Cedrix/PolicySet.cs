using Cedrix.Model;
using Cedrix.Syntax;

namespace Cedrix;

/// <summary>
/// An ordered set of Cedar policies and policy templates, parsed from policy text.
/// </summary>
public sealed class PolicySet
{
    private static readonly string[] PathSeparator = ["::"];

    // The statements of a text or a JSON document: those with a slot are templates, the others static policies.
    private PolicySet(IReadOnlyList<Policy> statements, SourceMap source)
    {
        var policies = new List<Policy>(statements.Count);
        var templates = new List<Policy>();
        foreach (var statement in statements)
        {
            (statement.Principal.IsSlot || statement.Resource.IsSlot ? templates : policies).Add(statement);
        }

        var lowered = new Evaluation.Expr[policies.Count];
        for (var i = 0; i < lowered.Length; i++)
        {
            lowered[i] = Evaluation.Lowering.Policy(policies[i]);
        }

        Policies = policies.AsReadOnly();
        Templates = templates.AsReadOnly();
        TemplateLinks = Array.Empty<TemplateLink>();
        LinkedTemplates = Array.Empty<Policy>();
        Lowered = lowered;
        Source = source;
    }

    // The set 'previous' with one more template-linked policy; only that policy is lowered.
    private PolicySet(PolicySet previous, Policy template, Policy linked, TemplateLink link)
    {
        Policies = Array.AsReadOnly(Append(previous.Policies, linked));
        Templates = previous.Templates;
        TemplateLinks = Array.AsReadOnly(Append(previous.TemplateLinks, link));
        LinkedTemplates = Append(previous.LinkedTemplates, template);
        Lowered = Append(previous.Lowered, Evaluation.Lowering.Policy(linked));
        Source = previous.Source;
    }

    /// <summary>The policies lowered once, in the order of <see cref="Policies"/>.</summary>
    internal IReadOnlyList<Evaluation.Expr> Lowered { get; }

    /// <summary>
    /// Where the syntax nodes of the static policies and the templates are in the text; empty without policy text.
    /// </summary>
    internal SourceMap Source { get; }

    /// <summary>The template of each linked policy, in the order of <see cref="TemplateLinks"/>.</summary>
    internal IReadOnlyList<Policy> LinkedTemplates { get; }

    /// <summary>
    /// The static policies in the order of the text, then the template-linked policies in the order they were linked
    /// (Cedrix choice). No policy here has a slot. Authorization and validation are defined over these
    /// (spec/lean/Cedar/Spec/Template.lean, introduction).
    /// </summary>
    public IReadOnlyList<Policy> Policies { get; }

    /// <summary>
    /// The policy templates (spec/docs/_policies/templates.md) in the order of the text. They are never evaluated and
    /// never validated (spec/lean/Cedar/Spec/Template.lean, introduction).
    /// </summary>
    public IReadOnlyList<Policy> Templates { get; }

    /// <summary>
    /// One entry per template-linked policy, in link order
    /// (spec/lean/Cedar/Spec/Template.lean, TemplateLinkedPolicies).
    /// </summary>
    public IReadOnlyList<TemplateLink> TemplateLinks { get; }

    /// <summary>
    /// Links a template: gives a new set with one more policy, the template with its slots replaced by the given uids,
    /// under the id <paramref name="newId"/> (spec/lean/Cedar/Spec/Template.lean, Template.link?). This set is not
    /// changed.
    /// </summary>
    /// <param name="templateId">The id of a template of the set. Must not be null.</param>
    /// <param name="newId">The id of the linked policy, not used by a policy or a template of the set. Must not be null.</param>
    /// <param name="principal">The value of <c>?principal</c>; null when the template has no such slot.</param>
    /// <param name="resource">The value of <c>?resource</c>; null when the template has no such slot.</param>
    /// <returns>
    /// The new set, or one diagnostic with line 0 and column 0 for the first of: an unknown template id
    /// (spec/lean/Cedar/Spec/Template.lean, linkPolicy?); an id already in use (Cedrix choice); a slot without a value
    /// (spec/lean/Cedar/Spec/Template.lean, EntityUIDOrSlot.link?); a value for a slot the template does not have
    /// (Cedrix choice).
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="templateId"/> or <paramref name="newId"/> is null.</exception>
    public Result<PolicySet> Link(string templateId, string newId, EntityUid? principal = null, EntityUid? resource = null)
    {
        Guard.ThrowIfNull(templateId);
        Guard.ThrowIfNull(newId);
        var template = Find(Templates, templateId);
        if (template is null)
        {
            return LinkError("template '" + templateId + "' not found");
        }
        if (Find(Policies, newId) is not null || Find(Templates, newId) is not null)
        {
            return LinkError("the policy id '" + newId + "' is already in use");
        }
        if (template.Principal.IsSlot && principal is null)
        {
            return LinkError("the template '" + templateId + "' needs a value for ?principal");
        }
        if (template.Resource.IsSlot && resource is null)
        {
            return LinkError("the template '" + templateId + "' needs a value for ?resource");
        }
        if (!template.Principal.IsSlot && principal is not null)
        {
            return LinkError("the template '" + templateId + "' has no slot ?principal");
        }
        if (!template.Resource.IsSlot && resource is not null)
        {
            return LinkError("the template '" + templateId + "' has no slot ?resource");
        }

        var linked = new Policy(
            newId,
            template.Effect,
            template.Annotations,
            Fill(template.Principal, principal),
            template.Action,
            Fill(template.Resource, resource),
            template.Conditions);
        return Result<PolicySet>.Success(
            new PolicySet(this, template, linked, new TemplateLink(templateId, newId, principal, resource)));
    }

    private static Result<PolicySet> LinkError(string message) => Result<PolicySet>.Failure(new Diagnostic(message, 0, 0));

    private static Policy? Find(IReadOnlyList<Policy> policies, string id)
    {
        foreach (var policy in policies)
        {
            if (string.Equals(policy.Id, id, StringComparison.Ordinal))
            {
                return policy;
            }
        }
        return null;
    }

    // spec/lean/Cedar/Spec/Template.lean, ScopeTemplate.link?: the slot becomes the uid; a constraint without a slot stays.
    private static ScopeConstraint Fill(ScopeConstraint scope, EntityUid? value) =>
        scope.IsSlot
            ? new ScopeConstraint(
                scope.Kind,
                scope.EntityType,
                new EntityReference(Array.AsReadOnly(value!.Type.Split(PathSeparator, StringSplitOptions.None)), value.Id))
            : scope;

    private static T[] Append<T>(IReadOnlyList<T> items, T last)
    {
        var result = new T[items.Count + 1];
        for (var i = 0; i < items.Count; i++)
        {
            result[i] = items[i];
        }
        result[items.Count] = last;
        return result;
    }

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
        Guard.ThrowIfNull(text);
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
        Guard.ThrowIfNull(json);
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
    /// the message names the cause. Also thrown for a set with templates (Cedrix choice).
    /// </exception>
    public string ToJson() => Templates.Count == 0
        ? JsonPolicyWriter.WriteSet(Policies)
        : throw new NotSupportedException("a policy set with templates has no JSON form yet");
}
