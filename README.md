# Cedrix

Cedrix is a Cedar policy engine written in pure managed C#, with no native code.

## Status

Policy parsing (text and JSON), authorization and validation are implemented. Every request of the conformance corpus gets the decision, reasons and errors of the reference engine (43,880 of 43,880), and validation of the corpus policies against their schemas matches the reference engine (5,485 of 5,485); the measured numbers are in `conformance.json`. Policy templates are supported: a template is linked with `PolicySet.Link`, and a template-linked policy is authorized and validated like the equivalent static policy; a template without a link is not validated.

Not implemented: partial evaluation and the policy formatter.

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

A template is linked into a policy with its own id:

```csharp
var templates = PolicySet.Parse("permit(principal == ?principal, action, resource in ?resource);").Value!;
var linked = templates.Link("policy0", "alice-album", new EntityUid("User", "alice"), new EntityUid("Album", "a1")).Value!;
```

To check policies against a schema:

```csharp
var schema = CedarSchema.Parse(schemaText).Value!;
ValidationResult result = Validator.Validate(policies, schema);
// result.IsValid, result.Errors, result.Warnings
```

A schema may declare an entity type or an action `external` and leave its definition to another schema; `CedarSchema.Link` combines the schemas (Cedar language 4.6):

```csharp
var documents = CedarSchema.Parse("external entity User; entity Document { owner: User };").Value!;
var users = CedarSchema.Parse("entity User;").Value!;
var combined = CedarSchema.Link(documents, users).Value!;
// combined.IsComplete is true
```

A schema with external declarations can validate requests and entities of defined types, but it cannot validate policies.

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

## Performance

`bench/Cedrix.Bench` measures the public entry points on the conformance corpus and on a synthetic workload. Run it with `dotnet run -c Release --project bench/Cedrix.Bench`; pass a scenario name to run only that scenario. Each scenario runs once to warm up and then five times; the printed line is the median pass, as time and allocated bytes per operation.

The median of three runs of the `net10.0` build on 2026-12-13, on a desktop x64 processor with 12 logical cores (Windows 11, .NET 10). The allocated bytes differ by a few percent at most between runs. The times differ more, between runs and machines: compare times only within one run.

| Scenario | One operation | Time | Allocated |
|---|---|---|---|
| `parse-corpus` | Parse one policy file of the corpus (`PolicySet.Parse`) | 24.17 µs | 7929 B |
| `parse-json` | Parse one JSON policy set (`PolicySet.FromJson`) | 10.28 µs | 4984 B |
| `load-entities` | Load one entities file (`EntityStore.FromJson`) | 14.59 µs | 9584 B |
| `load-entities-schema` | Load one entities file with its schema (`EntityStore.FromJson`) | 19.83 µs | 12476 B |
| `load-context` | Load one request context (`Request.ContextFromJson`) | 1.09 µs | 750 B |
| `authorize-corpus` | Decide one request of the corpus (`Authorizer.IsAuthorized`) | 0.73 µs | 709 B |
| `parse-schema` | Parse one schema, text or JSON (`CedarSchema.Parse`, `CedarSchema.FromJson`) | 15.71 µs | 30858 B |
| `validate-corpus` | Validate one policy file against its schema (`Validator.Validate`) | 9.32 µs | 6024 B |
| `validate-request` | Validate one request against its schema (`Validator.ValidateRequest`) | 0.49 µs | 224 B |
| `authorize-scale-100` | Decide one request against 100 synthetic policies | 10.56 µs | 179 B |
| `authorize-scale-1000` | Decide one request against 1,000 synthetic policies | 107.48 µs | 252 B |
| `entities-json-3` | Load three entities from JSON (`EntityStore.FromJson`) | 4.38 µs | 3936 B |
| `entities-objects-3` | Build the same three entities from objects (`EntityStore.FromEntities`) | 1.37 µs | 3352 B |
| `write-json` | Write one policy set as JSON (`PolicySet.ToJson`) | 11.16 µs | 23062 B |
| `write-schema-json` | Write one schema as JSON (`CedarSchema.ToJson`) | 10.97 µs | 18269 B |

The two `authorize-scale` rows show how a decision scales: the time grows with the number of policies, the allocation does not.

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
dotnet add package Cedrix --version 0.4.0 --source <folder>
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
