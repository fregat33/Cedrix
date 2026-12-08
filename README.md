# Cedrix

Cedrix is a Cedar policy engine written in pure managed C#, with no native code.

## Status

Policy parsing (text and JSON), authorization and validation are implemented. Every request of the conformance corpus gets the decision, reasons and errors of the reference engine (43,880 of 43,880), and validation of the corpus policies against their schemas matches the reference engine (5,485 of 5,485); the measured numbers are in `conformance.json`.

Not implemented: policy templates, partial evaluation, the policy formatter, `external` declarations in schemas and schema linking (Cedar language 4.6).

## Usage

From policy text, entities and a request to a response:

```csharp
var policies = PolicySet.Parse(policyText).Value!;
var entities = EntityStore.FromJson(entitiesJson).Value!;
var context = Request.ContextFromJson("{}").Value!;

var request = new Request(
    new EntityUid("User", "alice"),
    new EntityUid("Action", "view"),
    new EntityUid("Photo", "vacation"),
    context);

Response response = Authorizer.IsAuthorized(request, policies, entities);
// response.Decision, response.Reason (policy ids), response.Errors (policy ids)
```

To check policies against a schema:

```csharp
var schema = CedarSchema.Parse(schemaText).Value!;
ValidationResult result = Validator.Validate(policies, schema);
// result.IsValid, result.Errors, result.Warnings
```

Policies and schemas can also be read from their JSON forms with `PolicySet.FromJson` and `CedarSchema.FromJson`, and written to them with `PolicySet.ToJson` and `CedarSchema.ToJson`.

Each parse method returns a `Result<T>`; check `IsSuccess` and read `Diagnostics` on failure. The complete program is in `samples/Cedrix.Sample`. It prints:

```
alice view vacation -> Allow (reasons: policy1; errors: none)
bob view vacation -> Deny (reasons: none; errors: none)
bob delete beach -> Deny (reasons: policy2; errors: none)
bob delete beach -> Allow (reasons: policy1; errors: policy2)
validation: valid (errors: 0; warnings: 0)
```

## Limits

Input beyond these limits is rejected with an error in the `Result`, not with an exception:

- Policy text: an expression nested more than 200 levels deep, or a policy whose `when` and `unless` clauses together are deeper than 200 levels; more than 100 nested brackets in a condition.
- Schema text: `Set<...>` or record types nested more than 100 levels deep.
- JSON input (policies, schemas, entities, contexts): more than 512 levels of JSON nesting.
- Parse errors: at most 100 diagnostics per text.

## Package

Cedrix targets .NET 10 and .NET Standard 2.0; the `netstandard2.0` build brings the packages `System.Text.Json`, `System.Collections.Immutable` and `Microsoft.Bcl.HashCode`.

In the `netstandard2.0` build, `IpAddrValue.Address` does not exist, and the set properties `Entity.Ancestors`, `EntityTypeSchema.MemberOfTypes` and `ActionSchema.MemberOf` are `ISet<T>` instead of `IReadOnlySet<T>`.

Install it from NuGet:

```
dotnet add package Cedrix
```

To build the package from source into a folder and install it from there:

```
dotnet pack src/Cedrix/Cedrix.csproj -c Release -o <folder>
dotnet add package Cedrix --version 0.3.1 --source <folder>
```

## Commands

- Build: `dotnet build Cedrix.slnx -m:1 -nr:false -warnaserror`
- Test: `dotnet test Cedrix.slnx -m:1 -nr:false`
- Benchmark: `dotnet run -c Release --project bench/Cedrix.Bench`

## Third-party files

These folders hold third-party files under the Apache 2.0 licence, committed unchanged. Each has its own `LICENSE`, `NOTICE` and `SOURCE.md`.

- `tests/corpus/`: the test corpus (Apache 2.0). See `tests/corpus/SOURCE.md`.
- `spec/docs/`: the Cedar documentation (Apache 2.0). See `spec/docs/SOURCE.md`.
- `spec/lean/`: the Lean model of Cedar (Apache 2.0). See `spec/lean/SOURCE.md`.
- `spec/rfcs/`: Cedar RFC texts (Apache 2.0). See `spec/rfcs/SOURCE.md`.

Cedrix's own code is MIT licensed (see `LICENSE`).

Cedrix is an independent project and is not affiliated with or endorsed by the Cedar project or its maintainers.
