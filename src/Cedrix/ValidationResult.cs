namespace Cedrix;

/// <summary>
/// The result of <see cref="Validator.Validate"/>: valid, or one error per failing policy, plus warnings. Immutable.
/// </summary>
public sealed class ValidationResult
{
    internal ValidationResult(IReadOnlyList<ValidationError> errors, IReadOnlyList<ValidationError> warnings)
    {
        Errors = errors;
        Warnings = warnings;
    }

    /// <summary>The errors, one per failing policy (its first), in the order of the policies.</summary>
    public IReadOnlyList<ValidationError> Errors { get; }

    /// <summary>
    /// The warnings, in the order of the policies: an <c>impossiblePolicy</c> for each policy that is false in every
    /// environment of the schema. spec/docs/_policies/validation.md lines 127 to 129 report "cases that always
    /// evaluate to false" as warnings, not errors (Cedrix choice). Warnings do not affect <see cref="IsValid"/>.
    /// </summary>
    public IReadOnlyList<ValidationError> Warnings { get; }

    /// <summary>True when there are no errors, whatever <see cref="Warnings"/> holds (Cedrix choice).</summary>
    public bool IsValid => Errors.Count == 0;
}

/// <summary>
/// A validation error or warning of one policy (spec/lean/Cedar/Validation/Validator.lean, ValidationError).
/// </summary>
/// <param name="PolicyId">
/// The id of the policy, for example <c>policy0</c>; empty for a <c>requestValidation</c> or <c>incompleteSchema</c>
/// error.
/// </param>
/// <param name="Kind">
/// The Lean constructor name: <c>impossiblePolicy</c> (a warning, Cedrix choice), or for a type error the
/// TypeError constructor (spec/lean/Cedar/Validation/Typechecker.lean, TypeError), for example <c>unknownEntity</c> or
/// <c>emptySetErr</c>. Cedrix kinds, with no Lean constructor: <c>requestValidation</c>, and <c>incompleteSchema</c>
/// for policy validation against a schema with external declarations.
/// </param>
/// <param name="Message">A human-readable description.</param>
public sealed record ValidationError(string PolicyId, string Kind, string Message)
{
    /// <summary>
    /// Where in the policy text the error or warning is: the first token of the expression or entity it is about, or
    /// the <c>permit</c> or <c>forbid</c> keyword when it is about the whole policy. Null for a policy read from JSON,
    /// for a <c>requestValidation</c> or <c>incompleteSchema</c> error and wherever there is no source text.
    /// </summary>
    public SourcePosition? Position { get; init; }
}
