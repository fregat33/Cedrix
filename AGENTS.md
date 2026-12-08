# Cedrix conventions

Cedrix is a Cedar policy engine in pure managed C#. These rules bind every change.

## Commands
- Build: `dotnet build Cedrix.slnx -m:1 -nr:false -warnaserror`
- Test: `dotnet test Cedrix.slnx -m:1 -nr:false`

## Layout
- `src/Cedrix/`: the library. One folder per module: `Syntax`, `Model`, `Extensions`, `Evaluation`, `Schema`, `Validation`. Files directly in `src/Cedrix/` are the public entry points.
- `tests/Cedrix.Tests/`: unit tests.
- `tests/Cedrix.Tests.NetStandard/`, `tests/Cedrix.Conformance.NetStandard/`: run the test sources of `Cedrix.Tests` and `Cedrix.Conformance` against the `netstandard2.0` build; they hold no source files.
- `tests/corpus/`, `spec/docs/`, `spec/lean/`, `spec/rfcs/`: third-party files (Apache 2.0). Never edit them.

## Dependency rule
`Syntax` and `Model` refer to no other module. `Extensions` refers to `Model`. `Evaluation` refers to `Syntax`, `Model`, `Extensions`. `Schema` refers to `Syntax`, `Model`. `Validation` refers to `Syntax`, `Model`, `Schema`, `Extensions`. The test `LibrarySourcesFollowTheDependencyRule` enforces it.

## Dependencies
The library references no other project. Its `net10.0` build references no package; its `netstandard2.0` build references `System.Text.Json`, `System.Collections.Immutable` and `Microsoft.Bcl.HashCode`, and no other. Test projects may reference packages with a permissive licence (MIT, BSD, Apache 2.0); versions are exact and live in `Directory.Packages.props`. The three packages of the `netstandard2.0` build are minimum versions, because they become the package's dependencies; test packages are exact.

## Specification sources
- The specification is `spec/docs/` (the Cedar documentation), `spec/lean/` (the Lean model) and `spec/rfcs/` (single RFC texts that the documentation cites but does not spell out). Nothing else.
- Never read, search for or fetch the source code of an existing Cedar implementation (the Rust engine, cedar-go or any other), and do not write one from memory.
- Every behaviour in the library cites its source in a comment: a documentation file and heading (`spec/docs/_policies/syntax-grammar.md, "Policy"`) or a Lean file and definition (`spec/lean/Cedar/Spec/Evaluator.lean, evaluate`).
- A behaviour that a test needs and no source describes is reported, not guessed.

## Tests
- Conformance tests under `tests/corpus/` are never edited, skipped or weakened. A failing case is reported with its test id.
- A unit test asserts exact values.

## Style
- Nullable reference types are on; warnings are errors.
- Public types are immutable. Errors that the specification defines are returned as values, never thrown; exceptions are for programming errors such as a null argument.
- Every public member has an XML doc comment; the build enforces it.
- Parser methods are named after the grammar rule they implement.

## Conformance gate
- `tests/Cedrix.Conformance` runs every test of `tests/corpus/` through `EngineAdapter` and compares the result with three committed files: `conformance.json`, `tests/conformance/passing-authorization.txt`, `tests/conformance/passing-validation.txt`.
- A change that makes more tests pass regenerates the three files: set the environment variable `CEDRIX_UPDATE_CONFORMANCE` to `1`, run the test command, commit the files with the change.
- A line never leaves a passing list. A test that passed before and fails now is a defect of the change, not of the list.
- The three files are generated. Never edit them by hand.
