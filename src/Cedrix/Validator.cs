using Cedrix.Validation;

namespace Cedrix;

/// <summary>
/// The Cedar policy validator: strict validation of a policy set against a schema
/// (spec/lean/Cedar/Validation/Validator.lean, validate; no levels, Cedrix choice).
/// </summary>
public static class Validator
{
    /// <summary>
    /// Typechecks every policy against the schema in every environment of the schema
    /// (spec/lean/Cedar/Validation/Validator.lean, validate). A template-linked policy is validated as the equivalent
    /// static policy; templates are not validated (Cedrix choice, spec/lean/Cedar/Spec/Template.lean, introduction).
    /// </summary>
    /// <param name="policies">The policies. Must not be null.</param>
    /// <param name="schema">The schema. Must not be null.</param>
    /// <returns>
    /// Valid, or the first error of each failing policy; impossible policies as warnings. For policies parsed from
    /// policy text, errors and warnings say where in the text they are (<see cref="ValidationError.Position"/>). For a
    /// template-linked policy that is the node in a condition of the template, else the template statement
    /// (Cedrix choice). A schema with external declarations (<see cref="CedarSchema.IsComplete"/> false) cannot validate
    /// policies: the result is one error with an empty policy id and the kind <c>incompleteSchema</c>.
    /// </returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public static ValidationResult Validate(PolicySet policies, CedarSchema schema)
    {
        Guard.ThrowIfNull(policies);
        Guard.ThrowIfNull(schema);
        // spec/docs/_schema/schema-linking.md, "Validation using external declarations";
        // spec/lean/Cedar/Validation/PartialSchema.lean, asSchema? (the error kind and message are Cedrix choices).
        if (!schema.IsComplete)
        {
            return new ValidationResult(
                [new ValidationError(string.Empty, "incompleteSchema", "the schema has external declarations and cannot validate policies")],
                []);
        }
        var warnings = new List<ValidationError>();
        var errors = PolicyValidator.Validate(
            policies.Policies, policies.LinkedTemplates, policies.Source, schema, warnings);
        return new ValidationResult(errors, warnings);
    }

    /// <summary>
    /// Validates a request against the schema: some environment of the schema matches the principal type, the action and
    /// the resource type, and the context is an instance of the context record of the action
    /// (spec/lean/Cedar/Validation/RequestEntityValidator.lean, validateRequest; Cedrix choice). In a schema with external
    /// declarations an external action applies to nothing, so a request for it is invalid, and an external entity type
    /// is accepted where a defined action lists it
    /// (spec/lean/Cedar/Validation/PartialRequestEntityValidator.lean, PartialSchema.validateRequest).
    /// </summary>
    /// <param name="request">The request. Must not be null.</param>
    /// <param name="schema">The schema. Must not be null.</param>
    /// <returns>Valid, or one error with an empty policy id and the kind <c>requestValidation</c>.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public static ValidationResult ValidateRequest(Request request, CedarSchema schema)
    {
        Guard.ThrowIfNull(request);
        Guard.ThrowIfNull(schema);
        var message = RequestEntityValidator.ValidateRequest(request, schema);
        return new ValidationResult(
            message is null ? [] : [new ValidationError(string.Empty, "requestValidation", message)],
            []);
    }
}
