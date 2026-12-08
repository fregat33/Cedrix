using Cedrix.Model;
using Xunit;

namespace Cedrix.Tests;

public class AuthorizerTests
{
    private const string DefaultEntities = """
        [
          {"uid": {"type": "User", "id": "a"}, "attrs": {"n": 1}, "parents": [{"__entity": {"type": "Group", "id": "m"}}], "tags": {"t": "v"}},
          {"uid": {"type": "Group", "id": "m"}, "attrs": {}, "parents": [{"__entity": {"type": "Group", "id": "g"}}]},
          {"uid": {"type": "Group", "id": "g"}, "attrs": {}, "parents": []},
          {"uid": {"type": "Doc", "id": "d"}, "attrs": {"a": {"b": 1}, "s": "abbc"}, "parents": []}
        ]
        """;

    public static TheoryData<string, string, string, string, string[], string[]> Rows => new()
    {
        { "A1", """permit(principal == User::"a", action, resource);""", DefaultEntities, "{}", ["policy0"], [] },
        { "A2", "permit(principal, action, resource); forbid(principal, action, resource);", DefaultEntities, "{}", ["policy1"], [] },
        { "A3", """permit(principal == User::"b", action, resource);""", DefaultEntities, "{}", [], [] },
        { "A4", """permit(principal in Group::"g", action == Action::"r", resource is Doc in Doc::"d");""", DefaultEntities, "{}", ["policy0"], [] },
        { "A5", "permit(principal, action, resource) when { principal.missing == 1 };", DefaultEntities, "{}", [], ["policy0"] },
        { "A6", """permit(principal, action, resource) when { 1 + "a" == 2 };""", DefaultEntities, "{}", [], ["policy0"] },
        { "A7", "permit(principal, action, resource) when { 9223372036854775807 + 1 > 0 };", DefaultEntities, "{}", [], ["policy0"] },
        {
            "A8",
            """permit(principal, action, resource) when { false && (1 + "a" == 2) }; permit(principal, action, resource) when { true || (1 + "a" == 2) };""",
            DefaultEntities, "{}", ["policy1"], []
        },
        { "A9", "permit(principal, action, resource) when { if 1 then true else false };", DefaultEntities, "{}", [], ["policy0"] },
        {
            "A10", "permit(principal, action, resource); forbid(principal, action, resource) when { principal.nope };",
            DefaultEntities, "{}", ["policy0"], ["policy1"]
        },
        {
            "A11",
            """permit(principal, action, resource) when { resource has a.b && !(resource has a.c) && resource.s like "a*c" && !(resource.s like "a\*c") };""",
            DefaultEntities, "{}", ["policy0"], []
        },
        {
            "A12",
            """permit(principal, action, resource) when { [1, 2].containsAll([2]) && [principal].contains(User::"a") && {} == {} && 2 > 1 && 1 >= 1 && 1 != 2 && [2, 1] == [1, 2, 2] };""",
            DefaultEntities, "{}", ["policy0"], []
        },
        {
            "A13",
            """permit(principal, action, resource) when { principal.hasTag("t") && principal.getTag("t") == "v" && !principal.hasTag("u") };""",
            DefaultEntities, "{}", ["policy0"], []
        },
        { "A14", """permit(principal, action, resource) when { principal.getTag("u") == "v" };""", DefaultEntities, "{}", [], ["policy0"] },
        { "A15", """permit(principal in User::"a", action, resource) when { principal.n == 1 };""", "[]", "{}", [], ["policy0"] },
        { "A16", """permit(principal in User::"a", action, resource);""", "[]", "{}", ["policy0"], [] },
        { "A17", """permit(principal, action, resource) when { ip("1.2.3.4").isIpv4() };""", DefaultEntities, "{}", ["policy0"], [] },
        {
            "A18", "permit(principal, action, resource) when { -context.k == 0 };", DefaultEntities,
            """{"k": -9223372036854775808}""", [], ["policy0"]
        },
    };

    private static readonly Dictionary<string, Decision> Decisions = new()
    {
        ["A1"] = Decision.Allow, ["A2"] = Decision.Deny, ["A3"] = Decision.Deny, ["A4"] = Decision.Allow,
        ["A5"] = Decision.Deny, ["A6"] = Decision.Deny, ["A7"] = Decision.Deny, ["A8"] = Decision.Allow,
        ["A9"] = Decision.Deny, ["A10"] = Decision.Allow, ["A11"] = Decision.Allow, ["A12"] = Decision.Allow,
        ["A13"] = Decision.Allow, ["A14"] = Decision.Deny, ["A15"] = Decision.Deny, ["A16"] = Decision.Allow,
        ["A17"] = Decision.Allow, ["A18"] = Decision.Deny,
    };

    [Theory]
    [MemberData(nameof(Rows))]
    public void IsAuthorizedGivesTheContractResult(
        string id, string policyText, string entitiesText, string contextText, string[] reason, string[] errors)
    {
        var policies = PolicySet.Parse(policyText);
        Assert.True(policies.IsSuccess, string.Join("; ", policies.Diagnostics.Select(d => d.Message)));
        var entities = EntityStore.FromJson(entitiesText);
        Assert.True(entities.IsSuccess, string.Join("; ", entities.Diagnostics.Select(d => d.Message)));
        var context = Request.ContextFromJson(contextText);
        Assert.True(context.IsSuccess, string.Join("; ", context.Diagnostics.Select(d => d.Message)));
        var request = new Request(
            new EntityUid("User", "a"), new EntityUid("Action", "r"), new EntityUid("Doc", "d"), context.Value!);

        var response = Authorizer.IsAuthorized(request, policies.Value!, entities.Value!);

        Assert.Equal(Decisions[id], response.Decision);
        Assert.Equal(reason, response.Reason);
        Assert.Equal(errors, response.Errors);
    }

    [Fact]
    public void NullArgumentsThrow()
    {
        var request = new Request(
            new EntityUid("User", "a"), new EntityUid("Action", "r"), new EntityUid("Doc", "d"), RecordValue.Empty);
        var policies = PolicySet.Parse("permit(principal, action, resource);").Value!;
        var entities = EntityStore.FromJson("[]").Value!;

        Assert.Throws<ArgumentNullException>(() => Authorizer.IsAuthorized(null!, policies, entities));
        Assert.Throws<ArgumentNullException>(() => Authorizer.IsAuthorized(request, null!, entities));
        Assert.Throws<ArgumentNullException>(() => Authorizer.IsAuthorized(request, policies, null!));
    }

    [Fact]
    public void SamePolicySetAnswersDifferentRequests()
    {
        var policies = PolicySet.Parse("""permit (principal == User::"a", action, resource);""").Value!;
        var entities = EntityStore.FromJson("[]").Value!;
        Request For(string id) => new(
            new EntityUid("User", id), new EntityUid("Action", "r"), new EntityUid("Doc", "d"), RecordValue.Empty);

        var first = Authorizer.IsAuthorized(For("a"), policies, entities);
        var second = Authorizer.IsAuthorized(For("b"), policies, entities);
        var third = Authorizer.IsAuthorized(For("a"), policies, entities);

        Assert.Equal(Decision.Allow, first.Decision);
        Assert.Equal(["policy0"], first.Reason);
        Assert.Equal(Decision.Deny, second.Decision);
        Assert.Empty(second.Reason);
        Assert.Equal(Decision.Allow, third.Decision);
        Assert.Equal(["policy0"], third.Reason);
    }

    private static Response Run(string policyText, string actionId = "r", string context = "{}")
    {
        var policies = PolicySet.Parse(policyText);
        Assert.True(policies.IsSuccess, string.Join("; ", policies.Diagnostics.Select(d => d.Message)));
        var ctx = Request.ContextFromJson(context);
        Assert.True(ctx.IsSuccess, string.Join("; ", ctx.Diagnostics.Select(d => d.Message)));
        var request = new Request(
            new EntityUid("User", "a"), new EntityUid("Action", actionId), new EntityUid("Doc", "d"), ctx.Value!);
        return Authorizer.IsAuthorized(request, policies.Value!, EntityStore.FromJson("[]").Value!);
    }

    [Theory]
    [InlineData("w", Decision.Allow)]
    [InlineData("x", Decision.Deny)]
    public void ActionInLiteralSet(string actionId, Decision expected)
    {
        var response = Run("""permit (principal, action in [Action::"r", Action::"w"], resource);""", actionId);

        Assert.Equal(expected, response.Decision);
        Assert.Empty(response.Errors);
    }

    [Fact]
    public void LiteralSetDropsDuplicates()
    {
        var response = Run("permit (principal, action, resource) when { [1, 2, 2] == [2, 1] };");

        Assert.Equal(Decision.Allow, response.Decision);
    }

    [Fact]
    public void LiteralRecordKeepsTheFirstOfTwoEqualKeys()
    {
        var response = Run("permit (principal, action, resource) when { {a: 1, a: 2}.a == 1 };");

        Assert.Equal(Decision.Allow, response.Decision);
        Assert.Empty(response.Errors);
    }

    [Fact]
    public void AdditionOverflowIsAnError()
    {
        var response = Run(
            "permit (principal, action, resource) when { context.n + 1 > 0 };", context: """{"n": 9223372036854775807}""");

        Assert.Equal(Decision.Deny, response.Decision);
        Assert.Equal(["policy0"], response.Errors);
    }

    [Theory]
    [InlineData("-9223372036854775807 - 2 < 0")]
    [InlineData("9223372036854775807 * 2 > 0")]
    [InlineData("-1 * (-9223372036854775807 - 1) > 0")]
    public void SubtractionAndMultiplicationOverflowAreErrors(string condition)
    {
        var response = Run("permit (principal, action, resource) when { " + condition + " };");

        Assert.Equal(Decision.Deny, response.Decision);
        Assert.Equal(["policy0"], response.Errors);
    }

    [Fact]
    public void LargeProductInsideInt64IsExact()
    {
        var response = Run("permit (principal, action, resource) when { 3037000499 * 3037000499 == 9223372030926249001 };");

        Assert.Equal(Decision.Allow, response.Decision);
        Assert.Equal(["policy0"], response.Reason);
        Assert.Empty(response.Errors);
    }

    [Fact]
    public void ReasonAndErrorsAreSortedOrdinally()
    {
        var text = string.Concat(Enumerable.Repeat("permit(principal, action, resource);", 11))
            + "forbid(principal, action, resource) when { principal.x };";
        var request = new Request(
            new EntityUid("User", "a"), new EntityUid("Action", "r"), new EntityUid("Doc", "d"), RecordValue.Empty);

        var response = Authorizer.IsAuthorized(request, PolicySet.Parse(text).Value!, EntityStore.FromJson("[]").Value!);

        Assert.Equal(Decision.Allow, response.Decision);
        Assert.Equal(
            ["policy0", "policy1", "policy10", "policy2", "policy3", "policy4", "policy5", "policy6", "policy7", "policy8", "policy9"],
            response.Reason);
        Assert.Equal(["policy11"], response.Errors);
    }
}
