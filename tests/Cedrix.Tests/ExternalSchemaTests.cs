using Cedrix.Model;
using Xunit;

namespace Cedrix.Tests;

public class ExternalSchemaTests
{
    private const string TeamSchema =
        "external entity Team; entity User { team: Team }; entity Doc; action view appliesTo { principal: User, resource: Doc };";

    private const string ShareSchema =
        "entity User; entity Doc; external entity Team; action view appliesTo { principal: [User, Team], resource: Doc }; external action share;";

    private const string ExternalTeamError = "entity Team::\"t\" has an external type and cannot be validated";

    private const string TeamJson = "[{\"uid\": {\"type\": \"Team\", \"id\": \"t\"}, \"attrs\": {}, \"parents\": []}]";

    private static readonly EntityUid Team = new("Team", "t");
    private static readonly EntityUid User = new("User", "a");

    private static CedarSchema Schema(string text)
    {
        var result = CedarSchema.Parse(text);
        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        return result.Value!;
    }

    private static Entity Make(EntityUid uid, RecordValue? attributes = null) =>
        new(uid, attributes ?? RecordValue.Empty, new HashSet<EntityUid>(), RecordValue.Empty);

    private static EntityStore Success(Result<EntityStore> result)
    {
        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        return result.Value!;
    }

    private static void Failure(string message, Result<EntityStore> result)
    {
        Assert.False(result.IsSuccess);
        Assert.Equal(new Diagnostic(message, 0, 0), Assert.Single(result.Diagnostics));
    }

    [Theory]
    [InlineData(TeamSchema, "permit(principal, action, resource);")]
    [InlineData(TeamSchema, "")]
    [InlineData("entity User; external action share;", "permit(principal, action, resource);")]
    public void PoliciesAreNotValidated(string schema, string policies)
    {
        var result = Validator.Validate(PolicySet.Parse(policies).Value!, Schema(schema));

        Assert.False(result.IsValid);
        Assert.Empty(result.Warnings);
        var error = Assert.Single(result.Errors);
        Assert.Equal(string.Empty, error.PolicyId);
        Assert.Equal("incompleteSchema", error.Kind);
        Assert.Equal("the schema has external declarations and cannot validate policies", error.Message);
        Assert.Null(error.Position);
    }

    [Theory]
    [InlineData("User", "a")]
    [InlineData("Team", "t")]
    public void RequestForADefinedActionIsValid(string principalType, string principalId)
    {
        var request = new Request(
            new(principalType, principalId), new("Action", "view"), new("Doc", "d"), RecordValue.Empty);

        var result = Validator.ValidateRequest(request, Schema(ShareSchema));

        Assert.True(result.IsValid);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void RequestForAnExternalActionIsInvalid()
    {
        var request = new Request(User, new("Action", "share"), new("Doc", "d"), RecordValue.Empty);

        var result = Validator.ValidateRequest(request, Schema(ShareSchema));

        Assert.Equal(
            new ValidationError(string.Empty, "requestValidation", "request could not be validated in any environment"),
            Assert.Single(result.Errors));
    }

    [Fact]
    public void FromJsonAcceptsAnAttributeOfAnExternalType()
    {
        var json = "[{\"uid\": {\"type\": \"User\", \"id\": \"a\"},"
            + " \"attrs\": {\"team\": {\"type\": \"Team\", \"id\": \"t\"}}, \"parents\": []}]";

        var store = Success(EntityStore.FromJson(json, Schema(TeamSchema)));

        Assert.True(store.TryGet(User, out var user));
        Assert.True(user.Attributes.TryGetValue("team", out var team));
        Assert.Equal(new EntityValue(Team), team);
    }

    [Theory]
    [InlineData(TeamSchema)]
    [InlineData("external entity Team; external action share;")]
    public void FromJsonRefusesAnEntityOfAnExternalType(string schema)
    {
        Failure(ExternalTeamError, EntityStore.FromJson(TeamJson, Schema(schema)));
    }

    [Fact]
    public void CompleteSchemaWithoutEnvironmentsStillLoads()
    {
        var store = Success(EntityStore.FromJson(TeamJson, Schema("entity Team;")));

        Assert.Equal(1, store.Count);
    }

    [Fact]
    public void FromEntitiesRefusesAnEntityOfAnExternalType()
    {
        Failure(ExternalTeamError, EntityStore.FromEntities([Make(Team)], Schema(TeamSchema)));
    }

    [Fact]
    public void FromEntitiesAcceptsAnAttributeOfAnExternalType()
    {
        var user = Make(User, new([new("team", new EntityValue(Team))]));

        var store = Success(EntityStore.FromEntities([user], Schema(TeamSchema)));

        Assert.True(store.TryGet(User, out _));
    }

    [Fact]
    public void ExternalActionsAreValidatedWithTheirAncestors()
    {
        var schema = Schema("entity User; external action ReadActions; external action view in [ReadActions];");

        var store = Success(EntityStore.FromJson("[]", schema));

        Assert.True(store.TryGet(new("Action", "view"), out var view));
        Assert.Equal(new EntityUid("Action", "ReadActions"), Assert.Single(view.Ancestors));
    }

    [Fact]
    public void IncompleteSchemaHasNoJsonForm()
    {
        var schema = Schema(TeamSchema);

        var exception = Assert.Throws<NotSupportedException>(() => schema.ToJson());

        Assert.Equal("a schema with external declarations has no JSON form", exception.Message);
    }

    [Fact]
    public void CompleteSchemaIsWrittenAsJson()
    {
        var json = Schema("entity Team;").ToJson();

        var read = CedarSchema.FromJson(json);
        Assert.True(read.IsSuccess);
        Assert.Equal(["Team"], read.Value!.EntityTypes.Keys);
    }
}
