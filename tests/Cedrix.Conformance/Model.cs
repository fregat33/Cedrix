namespace Cedrix.Conformance;

public sealed record EntityRef(string Type, string Id);

public sealed record ConformanceRequest(
    string Description,
    EntityRef? Principal,
    EntityRef? Action,
    EntityRef? Resource,
    string Context,
    bool ValidateRequest,
    string Decision,
    IReadOnlyList<string> Reason,
    IReadOnlyList<string> Errors);

public sealed record ConformanceTest(
    string Suite,
    string Id,
    string PolicyText,
    string PolicyFormat,
    string EntitiesText,
    string SchemaText,
    string SchemaFormat,
    bool ShouldValidate,
    IReadOnlyList<ConformanceRequest> Requests);

public sealed record EngineResponse(string Decision, IReadOnlyList<string> Reason, IReadOnlyList<string> Errors);
