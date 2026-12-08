using Xunit;

namespace Cedrix.Tests;

public class ValidatorTests
{
    private const string SchemaText = """
        entity User in [Group] = { name: String, level: Long, nick?: String };
        entity Group;
        entity Doc = { owner: User, private: Bool };
        entity Tagged tags String;
        entity Color enum ["red", "green"];
        action view appliesTo { principal: [User], resource: [Doc], context: { ok: Bool } };
        action paint appliesTo { principal: [User], resource: [Color] };
        action tag appliesTo { principal: [Tagged], resource: [Doc] };
        """;

    private static CedarSchema Schema()
    {
        var result = CedarSchema.Parse(SchemaText);
        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        return result.Value!;
    }

    private static ValidationResult Validate(string policyText)
    {
        var policies = PolicySet.Parse(policyText);
        Assert.True(policies.IsSuccess, string.Join("; ", policies.Diagnostics.Select(d => d.Message)));
        return Validator.Validate(policies.Value!, Schema());
    }

    [Theory]
    [InlineData("permit(principal, action == Action::\"view\", resource) when { context.ok && resource.owner == principal };")]
    [InlineData("permit(principal in Group::\"g\", action, resource);")]
    [InlineData("permit(principal, action == Action::\"view\", resource) when { principal has nick && principal.nick like \"a*\" };")]
    [InlineData("permit(principal, action == Action::\"view\", resource) when { true || (1 + \"a\" == 2) };")]
    [InlineData("permit(principal, action == Action::\"view\", resource) when { (if true then 1 else \"a\") == 1 };")]
    [InlineData("permit(principal, action == Action::\"tag\", resource) when { principal.hasTag(\"k\") && principal.getTag(\"k\") == \"v\" };")]
    [InlineData("permit(principal, action == Action::\"paint\", resource == Color::\"red\");")]
    [InlineData("permit(principal, action == Action::\"view\", resource) when { [1, 2].contains(principal.level) && ip(\"10.0.0.1\").isInRange(ip(\"10.0.0.0/8\")) };")]
    [InlineData("forbid(principal, action in [Action::\"view\", Action::\"paint\"], resource) unless { principal.name == \"x\" };")]
    [InlineData("permit(principal, action == Action::\"view\", resource) when { ip(\"10.0.0.1\").isInRange(ip(\"10.0.0.0/8\"), ip(\"192.168.0.0/16\")) };")]
    public void ValidPolicies(string policy)
    {
        var result = Validate(policy);
        Assert.True(result.IsValid, string.Join("; ", result.Errors.Select(e => e.Kind + ": " + e.Message)));
        Assert.Empty(result.Errors);
    }

    [Theory]
    [InlineData("permit(principal, action == Action::\"view\", resource) when { principal.level == \"x\" };", "lubErr")]
    [InlineData("permit(principal, action == Action::\"view\", resource) when { 1 + \"a\" == 2 };", "unexpectedType")]
    [InlineData("permit(principal, action == Action::\"view\", resource) when { principal.missing == 1 };", "attrNotFound")]
    [InlineData("permit(principal, action == Action::\"view\", resource) when { principal.nick == \"a\" };", "attrNotFound")]
    [InlineData("permit(principal, action == Action::\"view\", resource) when { [].contains(1) };", "emptySetErr")]
    [InlineData("permit(principal, action == Action::\"view\", resource) when { [1, \"a\"].contains(1) };", "incompatibleSetTypes")]
    [InlineData("permit(principal == Nope::\"x\", action, resource);", "unknownEntity")]
    [InlineData("permit(principal, action == Action::\"paint\", resource == Color::\"blue\");", "unknownEntity")]
    [InlineData("permit(principal, action == Action::\"tag\", resource) when { principal.getTag(\"k\") == \"v\" };", "tagNotFound")]
    [InlineData("permit(principal, action == Action::\"view\", resource) when { principal.level like \"a*\" };", "unexpectedType")]
    [InlineData("permit(principal, action == Action::\"view\", resource) when { ip(\"not-an-ip\").isIpv4() };", "extensionErr")]
    [InlineData("permit(principal, action == Action::\"view\", resource) when { ip(principal.name).isIpv4() };", "extensionErr")]
    [InlineData("permit(principal, action == Action::\"view\", resource) when { ip(\"10.0.0.1\").isInRange(ip(\"10.0.0.0/8\"), \"x\") };", "extensionErr")]
    [InlineData("permit(principal, action == Action::\"view\", resource) when { principal == 1 };", "lubErr")]
    public void InvalidPolicies(string policy, string kind)
    {
        var result = Validate(policy);
        Assert.False(result.IsValid);
        var error = Assert.Single(result.Errors);
        Assert.Equal("policy0", error.PolicyId);
        Assert.Equal(kind, error.Kind);
    }

    // Impossible policies are a warning, not an error (Cedrix choice).
    [Theory]
    [InlineData("permit(principal, action == Action::\"view\", resource) when { false };")]
    [InlineData("permit(principal is Doc, action == Action::\"view\", resource);")]
    [InlineData("permit(principal, action == Action::\"view\", resource) when { principal == resource };")]
    [InlineData("permit(principal, action == Action::\"view\", resource) when { principal in resource };")]
    [InlineData("permit(principal, action == Action::\"view\", resource) when { principal.hasTag(\"k\") };")]
    [InlineData("permit(principal, action == Action::\"view\", resource) when { Action::\"view\".hasTag(\"k\") };")]
    public void ImpossiblePoliciesAreValidWithOneWarning(string policy)
    {
        var result = Validate(policy);
        Assert.True(result.IsValid);
        Assert.Empty(result.Errors);
        var warning = Assert.Single(result.Warnings);
        Assert.Equal("impossiblePolicy", warning.Kind);
        Assert.Equal("policy0", warning.PolicyId);
    }

    private const string ThreePolicies =
        "permit(principal, action == Action::\"view\", resource) when { context.ok };\n"
        + "permit(principal in Group::\"g\", action, resource);\n"
        + "permit(principal, action == Action::\"view\", resource)\n"
        + "when { principal.level > 0 && decimal(\"500\") == decimal(\"1.0\") };";

    private const string ThreePoliciesJson = """
        {"staticPolicies": {
          "policy0": {"effect": "permit", "principal": {"op": "All"},
            "action": {"op": "==", "entity": {"type": "Action", "id": "view"}}, "resource": {"op": "All"},
            "conditions": [{"kind": "when", "body": {".": {"left": {"Var": "context"}, "attr": "ok"}}}]},
          "policy1": {"effect": "permit", "principal": {"op": "in", "entity": {"type": "Group", "id": "g"}},
            "action": {"op": "All"}, "resource": {"op": "All"}, "conditions": []},
          "policy2": {"effect": "permit", "principal": {"op": "All"},
            "action": {"op": "==", "entity": {"type": "Action", "id": "view"}}, "resource": {"op": "All"},
            "conditions": [{"kind": "when", "body": {"&&": {
              "left": {">": {"left": {".": {"left": {"Var": "principal"}, "attr": "level"}}, "right": {"Value": 0}}},
              "right": {"==": {"left": {"decimal": [{"Value": "500"}]}, "right": {"decimal": [{"Value": "1.0"}]}}}}}}]}
        }}
        """;

    [Fact]
    public void ATypeErrorSaysWhereItIs()
    {
        var error = Assert.Single(Validate(ThreePolicies).Errors);
        Assert.Equal("policy2", error.PolicyId);
        Assert.Equal("extensionErr", error.Kind);
        Assert.Equal(new SourcePosition(4, 31), error.Position);
    }

    [Fact]
    public async Task ValidatingANeverValidatedPolicySetFromManyThreadsGivesTheSamePositions()
    {
        const string text = "permit(principal == Nope::\"x\", action, resource);\n"
            + "permit(principal, action, resource)\nwhen { principal == Other::\"y\" };";
        var expected = new SourcePosition?[] { new SourcePosition(1, 21), new SourcePosition(3, 21) };
        var schema = Schema();
        Assert.Equal(expected, Validator.Validate(PolicySet.Parse(text).Value!, schema).Errors.Select(e => e.Position));

        var policies = PolicySet.Parse(text);
        Assert.True(policies.IsSuccess);
        const int threads = 8;
        using var barrier = new Barrier(threads);
        var tasks = Enumerable.Range(0, threads).Select(_ => Task.Factory.StartNew(
            () =>
            {
                barrier.SignalAndWait();
                return Validator.Validate(policies.Value!, schema).Errors.Select(e => e.Position).ToList();
            },
            TaskCreationOptions.LongRunning)).ToArray();
        foreach (var positions in await Task.WhenAll(tasks))
        {
            Assert.Equal(expected, positions);
        }
    }

    [Fact]
    public void AnErrorOfAPolicyReadFromJsonHasNoPosition()
    {
        var policies = PolicySet.FromJson(ThreePoliciesJson);
        Assert.True(policies.IsSuccess, string.Join("; ", policies.Diagnostics.Select(d => d.Message)));
        var error = Assert.Single(Validator.Validate(policies.Value!, Schema()).Errors);
        var fromText = Assert.Single(Validate(ThreePolicies).Errors);
        Assert.Equal(fromText.PolicyId, error.PolicyId);
        Assert.Equal(fromText.Kind, error.Kind);
        Assert.Equal(fromText.Message, error.Message);
        Assert.Null(error.Position);
    }

    [Theory]
    [InlineData("permit(principal == Nope::\"x\", action, resource);", 1, 21)]
    [InlineData("permit(principal, action in [Action::\"view\", Action::\"nope\"], resource);", 1, 46)]
    [InlineData("permit(principal, action, resource)\r\nwhen { principal == Nope::\"x\" };", 2, 21)]
    [InlineData("permit(principal, action, resource)\rwhen { principal is Nope };", 2, 8)]
    public void AnUnknownEntitySaysWhereItIsNamed(string policy, int line, int column)
    {
        var error = Assert.Single(Validate(policy).Errors);
        Assert.Equal("unknownEntity", error.Kind);
        Assert.Equal(new SourcePosition(line, column), error.Position);
    }

    // The position is that of the innermost expression being typed: its first token, inside any parentheses.
    [Theory]
    [InlineData("context.ok && principal.missing == 1", 15)]
    [InlineData("context.ok && (principal.level + \"a\") == 1", 16)]
    [InlineData("context.ok && !principal.level", 15)]
    [InlineData("context.ok && -context.ok == 1", 15)]
    [InlineData("context.ok && (if principal.level then true else false)", 16)]
    [InlineData("context.ok && (principal.level) like \"a*\"", 15)]
    [InlineData("context.ok && [1, [].contains(1)].contains(true)", 19)]
    public void ATypeErrorIsAtTheInnermostExpression(string condition, int column)
    {
        const string Head = "permit(principal, action == Action::\"view\", resource) when {\n";
        var error = Assert.Single(Validate(Head + condition + " };").Errors);
        Assert.Equal(new SourcePosition(2, column), error.Position);
    }

    // No source node of these errors has a position: it is that of the effect keyword.
    [Theory]
    [InlineData("permit(principal, action == Action::\"view\", resource) when { 1 };", "unexpectedType")]
    [InlineData("permit(principal, action == Action::\"view\", resource) when { principal.level };", "unexpectedType")]
    [InlineData("permit(principal is Nope, action, resource);", "unknownEntity")]
    public void AnErrorWithoutASourceNodeIsAtTheEffect(string policy, string kind)
    {
        var error = Assert.Single(Validate(policy).Errors);
        Assert.Equal(kind, error.Kind);
        Assert.Equal(new SourcePosition(1, 1), error.Position);
    }

    [Fact]
    public void AnImpossiblePolicyWarningIsAtTheEffect()
    {
        var result = Validate("@id(\"a\")\npermit(principal, action == Action::\"view\", resource) when { false };");
        var warning = Assert.Single(result.Warnings);
        Assert.Equal("impossiblePolicy", warning.Kind);
        Assert.Equal(new SourcePosition(2, 1), warning.Position);
    }

    [Fact]
    public void OneErrorForTheFailingPolicyOfTwo()
    {
        var result = Validate(
            "permit(principal, action == Action::\"view\", resource) when { context.ok && resource.owner == principal };\n"
            + "permit(principal, action == Action::\"view\", resource) when { principal.level == \"x\" };");
        Assert.False(result.IsValid);
        var error = Assert.Single(result.Errors);
        Assert.Equal("policy1", error.PolicyId);
        Assert.Equal("lubErr", error.Kind);
    }

    private static ValidationResult ValidateWith(string schemaText, string policyText)
    {
        var schema = CedarSchema.Parse(schemaText);
        Assert.True(schema.IsSuccess, string.Join("; ", schema.Diagnostics.Select(d => d.Message)));
        var policies = PolicySet.Parse(policyText);
        Assert.True(policies.IsSuccess, string.Join("; ", policies.Diagnostics.Select(d => d.Message)));
        return Validator.Validate(policies.Value!, schema.Value!);
    }

    // spec/lean/Cedar/Validation/Validator.lean, Schema.environments: the actions are in the sorted order of the
    // Map; the first failing environment gives the one error. Declaration order is the reverse of the Lean order.
    [Fact]
    public void FirstErrorIsOfTheFirstActionInLeanOrder()
    {
        var ids = new[] { "h", "g", "f", "e", "d", "c", "b", "a" };
        var schema = "entity User; entity Doc;\n" + string.Concat(ids.Select(id =>
            $"action {id} appliesTo {{ principal: [User], resource: [Doc], context: {{ v: Long, only_{id}: Bool }} }};\n"));
        var result = ValidateWith(schema, "permit(principal, action, resource) when { context.v like \"a*\" };");
        Assert.False(result.IsValid);
        var error = Assert.Single(result.Errors);
        Assert.Equal("unexpectedType", error.Kind);
        Assert.EndsWith("(action a)", error.Message);
    }

    // spec/lean/Cedar/Spec/Value.lean, Name.lt: the last segment first, so B::A < A::B.
    [Fact]
    public void FirstErrorIsOfThePrincipalTypeFirstInLeanOrder()
    {
        const string schema = """
            namespace A { entity B = { x: Long }; }
            namespace B { entity A = { x: Bool }; }
            namespace C { entity R; action act appliesTo { principal: [A::B, B::A], resource: [R] }; }
            """;
        var result = ValidateWith(schema, "permit(principal, action, resource) when { principal.x like \"a*\" };");
        Assert.False(result.IsValid);
        var error = Assert.Single(result.Errors);
        Assert.Equal("unexpectedType", error.Kind);
        Assert.StartsWith("unexpected type Bool", error.Message);
    }
}
