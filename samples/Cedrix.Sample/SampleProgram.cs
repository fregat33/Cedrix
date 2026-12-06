using Cedrix.Model;

namespace Cedrix.Sample;

/// <summary>Usage example of the Cedrix package: three policies, four entities, four requests.</summary>
public static class SampleProgram
{
    private const string PolicyText = """
        permit (principal, action == Action::"view", resource is Photo) when { !resource.private };
        permit (principal, action, resource is Photo) when { resource.owner == principal };
        forbid (principal, action == Action::"delete", resource) unless { context.confirmed };
        """;

    private const string EntitiesJson = """
        [
          {"uid": {"type": "User", "id": "alice"}, "attrs": {}, "parents": []},
          {"uid": {"type": "User", "id": "bob"}, "attrs": {}, "parents": []},
          {"uid": {"type": "Photo", "id": "vacation"}, "attrs": {"owner": {"__entity": {"type": "User", "id": "alice"}}, "private": true}, "parents": []},
          {"uid": {"type": "Photo", "id": "beach"}, "attrs": {"owner": {"__entity": {"type": "User", "id": "bob"}}, "private": false}, "parents": []}
        ]
        """;

    private const string SchemaText = """
        entity User;
        entity Photo = { owner: User, private: Bool };
        action view appliesTo { principal: [User], resource: [Photo] };
        action delete appliesTo { principal: [User], resource: [Photo], context: { confirmed: Bool } };
        """;

    /// <summary>Asks four fixed requests and writes one line per answer, then the validation result of the policies, to <paramref name="output"/>.</summary>
    /// <param name="output">The writer that receives the result lines.</param>
    /// <returns>0 on success, 1 when the policies, entities, schema or a context cannot be read.</returns>
    public static int Run(TextWriter output)
    {
        var policies = PolicySet.Parse(PolicyText);
        if (!policies.IsSuccess)
        {
            return ReportFailure(output, policies.Diagnostics[0]);
        }

        var entities = EntityStore.FromJson(EntitiesJson);
        if (!entities.IsSuccess)
        {
            return ReportFailure(output, entities.Diagnostics[0]);
        }

        (string Principal, string Action, string Resource, string ContextJson)[] questions =
        [
            ("alice", "view", "vacation", "{}"),
            ("bob", "view", "vacation", "{}"),
            ("bob", "delete", "beach", """{"confirmed": false}"""),
            ("bob", "delete", "beach", "{}"),
        ];

        foreach (var (principal, action, resource, contextJson) in questions)
        {
            var context = Request.ContextFromJson(contextJson);
            if (!context.IsSuccess)
            {
                return ReportFailure(output, context.Diagnostics[0]);
            }

            var request = new Request(
                new EntityUid("User", principal),
                new EntityUid("Action", action),
                new EntityUid("Photo", resource),
                context.Value!);

            var response = Authorizer.IsAuthorized(request, policies.Value!, entities.Value!);

            output.WriteLine(
                $"{principal} {action} {resource} -> {response.Decision} " +
                $"(reasons: {Join(response.Reason)}; errors: {Join(response.Errors)})");
        }

        var schema = CedarSchema.Parse(SchemaText);
        if (!schema.IsSuccess)
        {
            return ReportFailure(output, schema.Diagnostics[0]);
        }

        var validation = Validator.Validate(policies.Value!, schema.Value!);
        output.WriteLine(
            $"validation: {(validation.IsValid ? "valid" : "invalid")} " +
            $"(errors: {validation.Errors.Count}; warnings: {validation.Warnings.Count})");

        return 0;
    }

    private static string Join(IReadOnlyList<string> ids) =>
        ids.Count == 0 ? "none" : string.Join(", ", ids);

    private static int ReportFailure(TextWriter output, Diagnostic diagnostic)
    {
        output.WriteLine($"error: {diagnostic.Message} (line {diagnostic.Line}, column {diagnostic.Column})");
        return 1;
    }
}
