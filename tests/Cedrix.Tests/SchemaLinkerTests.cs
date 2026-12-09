using Cedrix.Model;
using Xunit;

namespace Cedrix.Tests;

// The schema texts are those of spec/docs/_schema/schema-linking.md.
public class SchemaLinkerTests
{
    private const string Documents = "external entity User; entity Document { owner: User };";
    private const string Users = "entity User;";
    private const string Folders = "external entity User; entity Folder { owner: User };";
    private const string MutualUsers = "external entity Document; entity User { lastRead: Document };";
    private const string AccountFolder = "external entity Account; external entity Folder in Account;";
    private const string TeamFolder = "external entity Team; external entity Folder in Team;";
    private const string Readers = "entity User; entity Document; external action viewDocument;";
    private const string Actions =
        "external entity User; external entity Document; action viewDocument appliesTo { principal: User, resource: Document };";

    [Theory]
    [InlineData(Documents, Users)]
    [InlineData(Users, Documents)]
    [InlineData(Documents, MutualUsers)]
    [InlineData(MutualUsers, Documents)]
    public void ExternalTypesAreResolved(string first, string second)
    {
        var schema = Linked(first, second);

        Assert.Equal(["Document", "User"], Names(schema));
        Assert.False(schema.EntityTypes["User"].IsExternal);
        Assert.False(schema.EntityTypes["Document"].IsExternal);
        Assert.True(schema.IsComplete);
        var policies = PolicySet.Parse("permit(principal, action, resource);").Value!;
        Assert.DoesNotContain(Validator.Validate(policies, schema).Errors, e => e.Kind == "incompleteSchema");
    }

    [Fact]
    public void UnresolvedTypeStaysExternal()
    {
        var schema = Linked(Documents, Folders);

        Assert.Equal(["Document", "Folder", "User"], Names(schema));
        Assert.True(schema.EntityTypes["User"].IsExternal);
        Assert.False(schema.IsComplete);
    }

    [Theory]
    [InlineData(AccountFolder, TeamFolder)]
    [InlineData(TeamFolder, AccountFolder)]
    public void ExternalDeclarationsUniteTheirParents(string first, string second)
    {
        var schema = Linked(first, second);

        Assert.Equal(["Account", "Folder", "Team"], Names(schema));
        Assert.True(schema.EntityTypes["Folder"].IsExternal);
        Assert.Equal(["Account", "Team"], schema.EntityTypes["Folder"].MemberOfTypes.OrderBy(n => n, StringComparer.Ordinal));
        Assert.False(schema.IsComplete);
    }

    [Theory]
    [InlineData(Readers, Actions)]
    [InlineData(Actions, Readers)]
    public void ExternalActionIsResolved(string first, string second)
    {
        var schema = Linked(first, second);

        var action = schema.Actions[new EntityUid("Action", "viewDocument")];
        Assert.False(action.IsExternal);
        Assert.Equal(["User"], action.PrincipalTypes);
        Assert.Equal(["Document"], action.ResourceTypes);
        Assert.Empty(action.MemberOf);
        Assert.True(schema.IsComplete);
    }

    [Fact]
    public void EnumsWithEqualValuesMergeInTheOrderOfTheFirst()
    {
        var schema = Linked(
            "entity DocumentType enum [\"contract\", \"invoice\"];",
            "entity DocumentType enum [\"invoice\", \"contract\"];");

        Assert.Equal(["contract", "invoice"], schema.EntityTypes["DocumentType"].EnumIds);
        Assert.True(schema.IsComplete);
    }

    [Fact]
    public void ExternalTypeMayHaveAnEnumParent()
    {
        var schema = Linked(
            "entity Group enum [\"admins\", \"readers\"]; external entity User in Group;",
            "entity Group enum [\"admins\", \"readers\"]; entity User in Group;");

        Assert.False(schema.EntityTypes["User"].IsExternal);
        Assert.Equal(["Group"], schema.EntityTypes["User"].MemberOfTypes);
        Assert.True(schema.IsComplete);
    }

    [Theory]
    [InlineData(
        "entity DocumentType enum [\"contract\"];",
        "entity DocumentType enum [\"invoice\"];",
        "enumerated entity type DocumentType has different values in different schemas")]
    [InlineData(
        "external entity DocumentType;",
        "entity DocumentType enum [\"contract\", \"invoice\"];",
        "external entity type DocumentType links to an enumerated entity type")]
    [InlineData(Users, Users, "entity type User is defined twice")]
    [InlineData("action view;", "action view;", "action Action::\"view\" is defined twice")]
    [InlineData(
        "external entity Group; external entity User in Group;",
        "entity Group; entity User;",
        "external entity type User has ancestors absent from its definition")]
    [InlineData(
        "external entity Folder; entity Document in Folder;",
        AccountFolder,
        "linking would add ancestors to defined entity type Document")]
    [InlineData(
        "external action viewDocument;",
        "external action readActions; external action viewDocument in readActions;",
        "declarations of action Action::\"viewDocument\" have different parents")]
    [InlineData("entity Action;", "action view;", "entity type Action is also the type of an action")]
    public void LinkFails(string first, string second, string message)
    {
        var result = CedarSchema.Link(Parse(first), Parse(second));

        Assert.False(result.IsSuccess);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(message, diagnostic.Message);
        Assert.Equal(0, diagnostic.Line);
        Assert.Equal(0, diagnostic.Column);
    }

    [Fact]
    public void OneSchemaIsReturnedAsItIs()
    {
        var schema = Parse(Documents);

        Assert.Same(schema, CedarSchema.Link(schema).Value);
    }

    [Fact]
    public void ThirdSchemaDefinesWhatTheFirstTwoDeclare()
    {
        var result = CedarSchema.Link(Parse(Documents), Parse(Folders), Parse(Users));

        Assert.True(result.IsSuccess);
        Assert.Equal(["Document", "Folder", "User"], Names(result.Value!));
        Assert.True(result.Value!.IsComplete);
    }

    [Fact]
    public void BadArgumentsThrow()
    {
        Assert.Throws<ArgumentException>(() => CedarSchema.Link());
        Assert.Throws<ArgumentNullException>(() => CedarSchema.Link(null!));
        Assert.Throws<ArgumentNullException>(() => CedarSchema.Link(Parse(Users), null!));
    }

    [Fact]
    public void NamespacedTypeIsResolved()
    {
        var schema = Linked(
            "namespace N { external entity User; entity Doc { owner: User }; }",
            "namespace N { entity User; }");

        Assert.Equal(["N::Doc", "N::User"], Names(schema));
        Assert.False(schema.EntityTypes["N::User"].IsExternal);
        Assert.True(schema.IsComplete);
    }

    private static CedarSchema Parse(string text) => CedarSchema.Parse(text).Value!;

    private static CedarSchema Linked(string first, string second)
    {
        var result = CedarSchema.Link(Parse(first), Parse(second));
        Assert.True(result.IsSuccess);
        return result.Value!;
    }

    private static IEnumerable<string> Names(CedarSchema schema) =>
        schema.EntityTypes.Keys.OrderBy(n => n, StringComparer.Ordinal);
}
