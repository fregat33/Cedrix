using Cedrix.Evaluation;
using Cedrix.Model;
using Cedrix.Syntax;

namespace Cedrix;

/// <summary>
/// The Cedar authorizer. Source: spec/lean/Cedar/Spec/Authorizer.lean, isAuthorized.
/// </summary>
public static class Authorizer
{
    /// <summary>
    /// Answers <paramref name="request"/> against <paramref name="policies"/> and <paramref name="entities"/>.
    /// A policy whose evaluation errors is listed in <see cref="Response.Errors"/> and is not satisfied; no policy
    /// error is thrown.
    /// </summary>
    /// <param name="request">The request. Must not be null.</param>
    /// <param name="policies">The policies. Must not be null.</param>
    /// <param name="entities">The entities. Must not be null.</param>
    /// <returns>The decision with the determining and the erroring policy ids, each sorted in ordinal order.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public static Response IsAuthorized(Request request, PolicySet policies, EntityStore entities)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(policies);
        ArgumentNullException.ThrowIfNull(entities);

        List<string>? forbids = null;
        List<string>? permits = null;
        List<string>? errors = null;
        var all = policies.Policies;
        var lowered = policies.Lowered;
        var env = new EvalEnv(request, entities);
        for (var i = 0; i < all.Count; i++)
        {
            var policy = all[i];
            var result = Evaluator.Evaluate(lowered[i], env);
            if (!result.IsOk)
            {
                // errorPolicies: a policy whose evaluation is an error, whatever its effect.
                (errors ??= new List<string>()).Add(policy.Id);
            }
            else if (result.Value is BoolValue { Value: true })
            {
                // satisfied: evaluate policy.toExpr = .ok true; satisfiedPolicies by effect.
                if (policy.Effect == Effect.Forbid)
                {
                    (forbids ??= new List<string>()).Add(policy.Id);
                }
                else
                {
                    (permits ??= new List<string>()).Add(policy.Id);
                }
            }
        }

        // isAuthorized: allow when no forbid and some permit is satisfied; the determining policies follow the decision.
        return forbids is null && permits is not null
            ? new Response(Decision.Allow, Finish(permits), Finish(errors))
            : new Response(Decision.Deny, Finish(forbids), Finish(errors));
    }

    private static IReadOnlyList<string> Finish(List<string>? ids)
    {
        if (ids is null)
        {
            return Array.Empty<string>();
        }

        ids.Sort(StringComparer.Ordinal);
        return ids;
    }
}
