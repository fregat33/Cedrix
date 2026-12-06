namespace Cedrix.Conformance;

/// <summary>The only way the conformance runner reaches the engine. Null means "not implemented".</summary>
public static class EngineAdapter
{
    // A test with policyFormat json reads its policies with PolicySet.FromJson (Cedrix choice).
    public static bool? ParsePolicies(ConformanceTest test) => ReadPolicies(test)?.IsSuccess;

    // Null when the policy format is neither cedar nor json.
    private static Result<PolicySet>? ReadPolicies(ConformanceTest test) => test.PolicyFormat switch
    {
        "cedar" => PolicySet.Parse(test.PolicyText),
        "json" => PolicySet.FromJson(test.PolicyText),
        _ => null,
    };

    public static bool? LoadEntities(ConformanceTest test) => EntityStore.FromJson(test.EntitiesText).IsSuccess;

    public static bool? LoadContext(ConformanceRequest request) => Request.ContextFromJson(request.Context).IsSuccess;

    // Null when the policies do not parse, the format is not cedar, the entities or the context do not load
    // (Cedrix choice).
    public static EngineResponse? Authorize(ConformanceTest test, ConformanceRequest request) =>
        Authorize(Prepared.GetValue(test, Prepare), request, request.ValidateRequest);

    // The store of EntityStore.FromEntities for the entities of a test, with the test's schema when it parses.
    // Null when EntityStore.FromJson refuses the entities text.
    public static Result<EntityStore>? BuildFromEntities(ConformanceTest test)
    {
        var schema = ReadSchema(test) is { IsSuccess: true } read ? read.Value : null;
        var loaded = schema is null
            ? EntityStore.FromJson(test.EntitiesText)
            : EntityStore.FromJson(test.EntitiesText, schema);
        if (!loaded.IsSuccess)
        {
            return null;
        }
        var entities = EntityConverter.Convert(test.EntitiesText, loaded.Value!);
        return schema is null ? EntityStore.FromEntities(entities) : EntityStore.FromEntities(entities, schema);
    }

    // The responses to one request with the store of FromJson and with the given store. The request is not validated,
    // so that every request with a context that loads is decided. Both are null as for Authorize.
    public static (EngineResponse? FromJson, EngineResponse? FromEntities) AuthorizeBoth(
        ConformanceTest test, ConformanceRequest request, EntityStore fromEntities)
    {
        var prepared = Prepared.GetValue(test, Prepare);
        return (Authorize(prepared, request, false), Authorize(prepared with { Entities = fromEntities }, request, false));
    }

    private static EngineResponse? Authorize(PreparedTest prepared, ConformanceRequest request, bool validate)
    {
        if (prepared.Policies is null || prepared.Entities is null
            || request.Principal is null || request.Action is null || request.Resource is null)
        {
            return null;
        }
        // Cedrix choices: with a schema that parses (text or JSON), the context loads against the schema
        // and the request is validated when the test asks for it; otherwise (a schema that does not parse) as before.
        var action = Uid(request.Action);
        var context = prepared.Schema is { } schema
            ? Request.ContextFromJson(request.Context, schema, action)
            : Request.ContextFromJson(request.Context);
        if (!context.IsSuccess)
        {
            return null;
        }
        var authorizationRequest = new Request(Uid(request.Principal), action, Uid(request.Resource), context.Value!);
        if (prepared.Schema is { } validating && validate
            && !Validator.ValidateRequest(authorizationRequest, validating).IsValid)
        {
            return null;
        }
        var response = Authorizer.IsAuthorized(authorizationRequest, prepared.Policies, prepared.Entities);
        return new EngineResponse(response.Decision == Decision.Allow ? "allow" : "deny", response.Reason, response.Errors);
    }

    private static Cedrix.Model.EntityUid Uid(EntityRef r) => new(r.Type, r.Id);

    // The policies and entities of a test are parsed once for all its requests.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ConformanceTest, PreparedTest> Prepared = new();

    private sealed record PreparedTest(PolicySet? Policies, EntityStore? Entities, CedarSchema? Schema);

    private static PreparedTest Prepare(ConformanceTest test)
    {
        var policies = ReadPolicies(test);
        if (policies is null)
        {
            return new PreparedTest(null, null, null);
        }
        var schema = ReadSchema(test);
        var parsedSchema = schema is { IsSuccess: true } ? schema.Value : null;
        var entities = parsedSchema is null
            ? EntityStore.FromJson(test.EntitiesText)
            : EntityStore.FromJson(test.EntitiesText, parsedSchema);
        return new PreparedTest(
            policies.IsSuccess ? policies.Value : null, entities.IsSuccess ? entities.Value : null, parsedSchema);
    }

    // A test with schemaFormat json reads its schema with CedarSchema.FromJson (Cedrix choice).
    // Null when the schema format is neither cedar nor json.
    public static Result<CedarSchema>? ReadSchema(ConformanceTest test) => test.SchemaFormat switch
    {
        "cedar" => CedarSchema.Parse(test.SchemaText),
        "json" => CedarSchema.FromJson(test.SchemaText),
        _ => null,
    };

    public static bool? ParseSchema(ConformanceTest test) => ReadSchema(test)?.IsSuccess;

    // Null when the schema format is neither cedar nor json, the policy format is neither cedar nor json, or when either
    // does not parse (Cedrix choice).
    public static bool? Validate(ConformanceTest test)
    {
        var schema = ReadSchema(test);
        if (schema is null)
        {
            return null;
        }
        var policies = ReadPolicies(test);
        if (policies is null)
        {
            return null;
        }
        if (!policies.IsSuccess || !schema.IsSuccess)
        {
            return null;
        }
        return Validator.Validate(policies.Value!, schema.Value!).IsValid;
    }
}
