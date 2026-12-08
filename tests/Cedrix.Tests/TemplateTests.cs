using Cedrix.Model;
using Cedrix.Syntax;
using Xunit;

namespace Cedrix.Tests;

public class TemplateTests
{
    private const string Misplaced = "a template slot is allowed only after '==' or 'in' in the principal or resource scope";
    private const string PrincipalTemplate = "permit(principal == ?principal, action, resource);";

    private static readonly EntityUid Alice = new("User", "alice");
    private static readonly EntityUid Album = new("NS::Album", "a1");

    private static PolicySet Parsed(string text)
    {
        var result = PolicySet.Parse(text);
        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        return result.Value!;
    }

    private static PolicySet Linked(
        PolicySet set, string templateId, string newId, EntityUid? principal = null, EntityUid? resource = null)
    {
        var result = set.Link(templateId, newId, principal, resource);
        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        return result.Value!;
    }

    [Fact]
    public void ParseSeparatesTemplatesFromStaticPolicies()
    {
        var set = Parsed(
            "permit(principal, action, resource);\n"
            + "permit(principal in ?principal, action, resource is Photo in ?resource);\n"
            + "forbid(principal == ?principal, action, resource);");

        Assert.Equal("policy0", Assert.Single(set.Policies).Id);
        Assert.Equal(["policy1", "policy2"], set.Templates.Select(t => t.Id));
        Assert.Empty(set.TemplateLinks);
        Assert.Equal(
            "(permit (principal in ?principal) (action any) (resource is Photo in ?resource))",
            SyntaxPrinter.Print(set.Templates[0]));
    }

    [Theory]
    [InlineData("permit(principal == ?resource, action, resource);", "the slot '?resource' is not allowed in the principal scope")]
    [InlineData("permit(principal, action, resource == ?principal);", "the slot '?principal' is not allowed in the resource scope")]
    [InlineData("permit(principal, action == ?principal, resource);", Misplaced)]
    [InlineData("permit(principal is ?principal, action, resource);", Misplaced)]
    [InlineData("permit(principal, action, resource) when { principal == ?principal };", Misplaced)]
    [InlineData("permit(principal == ?user, action, resource);", "unknown template slot '?user', expected '?principal' or '?resource'")]
    [InlineData("permit(principal == ? , action, resource);", "unexpected character '?'")]
    public void RejectsAMisplacedOrUnknownSlot(string input, string message)
    {
        var result = PolicySet.Parse(input);

        Assert.False(result.IsSuccess);
        Assert.Equal(new Diagnostic(message, 1, input.IndexOf('?') + 1), Assert.Single(result.Diagnostics));
    }

    [Fact]
    public void LinkGivesANewSetWithTheLinkedPolicy()
    {
        var set = Parsed("permit(principal == ?principal, action, resource in ?resource);");

        var one = Linked(set, "policy0", "link1", Alice, Album);

        var policy = Assert.Single(one.Policies);
        Assert.Equal("link1", policy.Id);
        Assert.Equal(
            "(permit (principal == User::\"alice\") (action any) (resource in NS::Album::\"a1\"))",
            SyntaxPrinter.Print(policy));
        Assert.Equal(new TemplateLink("policy0", "link1", Alice, Album), Assert.Single(one.TemplateLinks));
        Assert.Same(Assert.Single(set.Templates), Assert.Single(one.Templates));
        Assert.Empty(set.Policies);
        Assert.Empty(set.TemplateLinks);

        var two = Linked(one, "policy0", "link2", Alice, Album);

        Assert.Equal(["link1", "link2"], two.Policies.Select(p => p.Id));
        Assert.Equal(["link1", "link2"], two.TemplateLinks.Select(l => l.NewId));
        Assert.Single(one.Policies);
    }

    [Theory]
    [InlineData("nope", "policy0", false, false, "template 'nope' not found")]
    // A static policy is no template.
    [InlineData("policy0", "link2", true, true, "template 'policy0' not found")]
    [InlineData("policy1", "policy0", false, false, "the policy id 'policy0' is already in use")]
    [InlineData("policy1", "policy2", true, true, "the policy id 'policy2' is already in use")]
    [InlineData("policy1", "link1", true, true, "the policy id 'link1' is already in use")]
    [InlineData("policy1", "new", false, false, "the template 'policy1' needs a value for ?principal")]
    [InlineData("policy1", "new", true, false, "the template 'policy1' needs a value for ?resource")]
    [InlineData("policy2", "new", false, true, "the template 'policy2' needs a value for ?principal")]
    [InlineData("policy2", "new", true, true, "the template 'policy2' has no slot ?resource")]
    [InlineData("policy3", "new", true, true, "the template 'policy3' has no slot ?principal")]
    public void LinkFailsWithOneDiagnostic(string templateId, string newId, bool principal, bool resource, string message)
    {
        var set = Parsed(
            "permit(principal, action, resource);\n"
            + "permit(principal == ?principal, action, resource == ?resource);\n"
            + PrincipalTemplate + "\n"
            + "permit(principal, action, resource == ?resource);");
        set = Linked(set, "policy2", "link1", Alice);

        var result = set.Link(templateId, newId, principal ? Alice : null, resource ? Album : null);

        Assert.False(result.IsSuccess);
        Assert.Equal(new Diagnostic(message, 0, 0), Assert.Single(result.Diagnostics));
    }

    [Fact]
    public void LinkThrowsForANullId()
    {
        var set = Parsed(PrincipalTemplate);

        Assert.Throws<ArgumentNullException>(() => set.Link(null!, "link1", Alice));
        Assert.Throws<ArgumentNullException>(() => set.Link("policy0", null!, Alice));
    }

    private static Response Authorize(PolicySet set, string user)
    {
        var request = new Request(
            new EntityUid("User", user), new EntityUid("Action", "r"), new EntityUid("Doc", "d"), RecordValue.Empty);
        return Authorizer.IsAuthorized(request, set, EntityStore.FromJson("[]").Value!);
    }

    [Fact]
    public void OnlyLinkedPoliciesAreAuthorized()
    {
        var set = Parsed(PrincipalTemplate);

        var unlinked = Authorize(set, "alice");
        var linked = Linked(set, "policy0", "link1", Alice);
        var alice = Authorize(linked, "alice");
        var bob = Authorize(linked, "bob");

        Assert.Equal(Decision.Deny, unlinked.Decision);
        Assert.Empty(unlinked.Reason);
        Assert.Equal(Decision.Allow, alice.Decision);
        Assert.Equal(["link1"], alice.Reason);
        Assert.Equal(Decision.Deny, bob.Decision);
        Assert.Empty(bob.Reason);
    }

    [Theory]
    [InlineData("alice", Decision.Allow, "policy1")]
    [InlineData("bob", Decision.Deny, "policy0")]
    public void ALinkedPolicyDecidesLikeTheStaticPolicy(string user, Decision decision, string staticReason)
    {
        const string Forbid = "forbid(principal == User::\"bob\", action, resource);\n";
        var linked = Linked(Parsed(Forbid + PrincipalTemplate), "policy1", "link1", new EntityUid("User", user));
        var written = Parsed(Forbid + "permit(principal == User::\"" + user + "\", action, resource);");

        var fromLink = Authorize(linked, user);
        var fromText = Authorize(written, user);

        Assert.Equal(decision, fromLink.Decision);
        Assert.Equal(decision, fromText.Decision);
        Assert.Equal([staticReason], fromText.Reason);
        Assert.Equal([staticReason == "policy1" ? "link1" : staticReason], fromLink.Reason);
    }

    private static CedarSchema Schema()
    {
        var schema = CedarSchema.Parse("entity User; action r appliesTo { principal: User, resource: User };");
        Assert.True(schema.IsSuccess, string.Join("; ", schema.Diagnostics.Select(d => d.Message)));
        return schema.Value!;
    }

    [Fact]
    public void ValidateChecksLinkedPoliciesAndNoTemplate()
    {
        var set = Parsed("permit(principal, action, resource);\n" + PrincipalTemplate);

        Assert.True(Validator.Validate(set, Schema()).IsValid);
        Assert.True(Validator.Validate(Linked(set, "policy1", "link1", Alice), Schema()).IsValid);

        var result = Validator.Validate(Linked(set, "policy1", "link1", new EntityUid("Nope", "x")), Schema());

        var error = Assert.Single(result.Errors);
        Assert.Equal(("link1", "unknownEntity", "unknown entity Nope::\"x\""), (error.PolicyId, error.Kind, error.Message));
        Assert.Equal(new SourcePosition(2, 1), error.Position);
    }

    [Theory]
    // In a condition: the position of the node. Elsewhere in the scope: the position of the statement.
    [InlineData("permit(principal == ?principal, action, resource)\nwhen { Nope::\"y\" == principal };", 3, 8)]
    [InlineData("permit(principal == ?principal, action == Action::\"nope\", resource);", 2, 1)]
    [InlineData("permit(principal == ?principal, action, resource == Nope::\"y\");", 2, 1)]
    public void ValidationErrorsOfALinkedPolicyArePlacedInTheTemplate(string template, int line, int column)
    {
        var set = Linked(Parsed("permit(principal, action, resource);\n" + template), "policy1", "link1", Alice);

        var error = Assert.Single(Validator.Validate(set, Schema()).Errors);

        Assert.Equal("link1", error.PolicyId);
        Assert.Equal(new SourcePosition(line, column), error.Position);
    }

    [Fact]
    public void ToJsonRejectsASetWithATemplate()
    {
        var set = Parsed(PrincipalTemplate);

        foreach (var candidate in new[] { set, Linked(set, "policy0", "link1", Alice) })
        {
            var exception = Assert.Throws<NotSupportedException>(() => candidate.ToJson());
            Assert.Equal("a policy set with templates has no JSON form yet", exception.Message);
        }

        var json = Parsed("permit(principal, action, resource);").ToJson();
        Assert.Equal("policy0", Assert.Single(PolicySet.FromJson(json).Value!.Policies).Id);
    }
}
