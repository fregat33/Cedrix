# Changelog

## 0.4.0 (2026-12-13)

- The library also targets `netstandard2.0`, where it depends on `System.Text.Json`, `System.Collections.Immutable` and `Microsoft.Bcl.HashCode`; the `net10.0` build still references no package. In the `netstandard2.0` build, `IpAddrValue.Address` does not exist, and `Entity.Ancestors`, `EntityTypeSchema.MemberOfTypes` and `ActionSchema.MemberOf` are `ISet<T>` instead of `IReadOnlySet<T>`.
- Policy templates: `PolicySet.Parse` and `PolicySet.FromJson` accept templates (the slots `?principal` and `?resource`), `PolicySet.Link` creates template-linked policies, `PolicySet.Templates` and `PolicySet.TemplateLinks` list them, and `PolicySet.ToJson` writes them. `ScopeConstraint.IsSlot` marks a slot.
- Schemas: `external entity` and `external action` declarations (Cedar language 4.6) are parsed; `EntityTypeSchema.IsExternal`, `ActionSchema.IsExternal` and `CedarSchema.IsComplete` mark them. A schema with external declarations validates requests and entities of defined types; `Validator.Validate` answers it with the error `incompleteSchema`, and `CedarSchema.ToJson` throws `NotSupportedException`. `CedarSchema.Link` links schemas and resolves external declarations. An external action must list all of its ancestors.
- A schema whose action hierarchy has a cycle (an action that is its own ancestor) is rejected with the error `action hierarchy is cyclic at` and the action, as in the Lean model; 0.3.1 accepted it.

## 0.3.1 (2026-12-06)

First public release.

- Policies: `PolicySet.Parse` reads Cedar policy text and `PolicySet.FromJson` reads the JSON policy format; `PolicySet.ToJson` writes it. A trailing comma is accepted at the end of the policy scope, a set, a record, an argument list and an `action in [...]` list (Cedar language 4.4, RFC 71).
- Schemas: `CedarSchema.Parse` reads the human-readable schema format and `CedarSchema.FromJson` the JSON format; `CedarSchema.ToJson` writes it.
- Entities and requests: `EntityStore.FromJson` and `Request.ContextFromJson` read JSON, with or without a schema; `EntityStore.FromEntities` builds a store from entity objects without going through JSON.
- Authorization: `Authorizer.IsAuthorized` returns the decision, the reasons and the errors.
- Validation: `Validator.Validate` checks policies against a schema and `Validator.ValidateRequest` checks a request against a schema. `ValidationError.Position` gives the line and column in the policy text; it is null for policies read from JSON.
- Errors are values: each parse method returns a `Result<T>` and reports every syntax error of a text in source order, at most 100. Input beyond the limits listed in the README is rejected with an error, not with an exception.
- Not implemented: see "Status" in the README.
