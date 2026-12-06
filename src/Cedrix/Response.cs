namespace Cedrix;

/// <summary>An authorization decision. Source: spec/lean/Cedar/Spec/Response.lean, Decision.</summary>
public enum Decision
{
    /// <summary>The request is allowed.</summary>
    Allow,

    /// <summary>The request is denied.</summary>
    Deny,
}

/// <summary>
/// The answer to an authorization request. Source: spec/lean/Cedar/Spec/Response.lean, Response.
/// </summary>
/// <param name="Decision">The decision.</param>
/// <param name="Reason">The determining policies (<c>determiningPolicies</c>), sorted in ordinal order.</param>
/// <param name="Errors">The erroring policies (<c>erroringPolicies</c>), sorted in ordinal order.</param>
public sealed record Response(Decision Decision, IReadOnlyList<string> Reason, IReadOnlyList<string> Errors);
