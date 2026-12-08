using Cedrix.Model;
using Cedrix.Syntax;
using Xunit;

namespace Cedrix.Tests;

public class TemplateJsonTests
{
    private const string All = """{"op":"All"}""";
    private const string PrincipalSlot = """{"op":"==","slot":"?principal"}""";
    private const string UserA = """{"type":"User","id":"a"}""";

    // A static policy "s" and a template "t" with the slot ?principal.
    private static readonly string Base =
        "\"staticPolicies\":{\"s\":" + Body(All, All) + "},\"templates\":{\"t\":" + Body(PrincipalSlot, All) + "}";

    private static string Body(string principal, string resource, string conditions = "[]") =>
        "{\"effect\":\"permit\",\"principal\":" + principal + ",\"action\":" + All + ",\"resource\":" + resource
        + ",\"conditions\":" + conditions + "}";

    private static string WithLinks(params string[] links) =>
        "{" + Base + ",\"templateLinks\":[" + string.Join(",", links) + "]}";

    private static string Link(string templateId, string newId, string values) =>
        "{\"templateId\":\"" + templateId + "\",\"newId\":\"" + newId + "\",\"values\":" + values + "}";

    private static PolicySet Read(string json)
    {
        var result = PolicySet.FromJson(json);
        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        return result.Value!;
    }

    private static void FailsWith(string json, string message)
    {
        var result = PolicySet.FromJson(json);

        Assert.False(result.IsSuccess);
        Assert.Equal(new Diagnostic(message, 0, 0), Assert.Single(result.Diagnostics));
    }

    [Fact]
    public void ReadsTheDocumentedPolicySet()
    {
        // spec/docs/_policies/json-format.md, "Representing a policy set with JSON".
        const string json = """
            {
                "staticPolicies": {
                    "policy0": {
                        "effect": "permit",
                        "principal": {
                            "op": "==",
                            "entity": { "type": "User", "id": "12UA45" }
                        },
                        "action": {
                            "op": "==",
                            "entity": { "type": "Action", "id": "view" }
                        },
                        "resource": {
                            "op": "in",
                            "entity": { "type": "Folder", "id": "abc" }
                        },
                        "conditions": []
                    }
                },
                "templates": {
                    "template0": {
                        "effect": "forbid",
                        "principal": {
                            "op": "==",
                            "entity": { "type": "User", "id": "12UA45" }
                        },
                        "action": {
                            "op": "==",
                            "entity": { "type": "Action", "id": "view" }
                        },
                        "resource": {
                            "op": "in",
                            "slot": "?resource"
                        },
                        "conditions": []
                    }
                },
                "templateLinks": [
                    {
                        "templateId": "template0",
                        "newId": "policy1",
                        "values": {
                            "?resource": {
                                "type": "Folder",
                                "id": "def"
                            }
                        }
                    }
                ]
            }
            """;

        var set = Read(json);

        Assert.Equal(["policy0", "policy1"], set.Policies.Select(p => p.Id));
        var template = Assert.Single(set.Templates);
        Assert.Equal("template0", template.Id);
        Assert.True(template.Resource.IsSlot);
        Assert.Equal(
            new TemplateLink("template0", "policy1", null, new EntityUid("Folder", "def")),
            Assert.Single(set.TemplateLinks));
        var linked = set.Policies[1];
        Assert.Equal(Effect.Forbid, linked.Effect);
        Assert.Equal(["Folder"], linked.Resource.Entity!.TypePath);
        Assert.Equal("def", linked.Resource.Entity.Id);
    }

    [Theory]
    [InlineData("""{"op":"==","slot":"?principal"}""", """{"op":"All"}""", "principal.slot")]
    [InlineData("""{"op":"All"}""", """{"op":"in","slot":"?resource"}""", "resource.slot")]
    [InlineData("""{"op":"All"}""", """{"op":"is","entity_type":"Photo","in":{"slot":"?resource"}}""", "resource.in.slot")]
    public void RejectsASlotInAStaticPolicy(string principal, string resource, string path) =>
        FailsWith(
            "{\"staticPolicies\":{\"s\":" + Body(principal, resource) + "}}",
            "staticPolicies.s." + path + ": a static policy must not have a slot");

    [Fact]
    public void RejectsATemplateWithoutASlot() =>
        FailsWith(
            "{\"staticPolicies\":{},\"templates\":{\"t\":" + Body(All, All) + "}}",
            "templates.t: a template needs a slot");

    [Fact]
    public void RejectsATemplateWithTheIdOfAStaticPolicy() =>
        FailsWith(
            "{\"staticPolicies\":{\"t\":" + Body(All, All) + "},\"templates\":{\"t\":" + Body(PrincipalSlot, All) + "}}",
            "templates.t: the policy id 't' is already in use");

    [Theory]
    [InlineData("t", "new", """{"?user":{"type":"User","id":"a"}}""", ".values: unknown slot \"?user\"")]
    [InlineData("nope", "new", """{"?principal":{"type":"User","id":"a"}}""", ": template 'nope' not found")]
    [InlineData("t", "s", """{"?principal":{"type":"User","id":"a"}}""", ": the policy id 's' is already in use")]
    [InlineData("t", "new", "{}", ": the template 't' needs a value for ?principal")]
    [InlineData(
        "t", "new", """{"?principal":{"type":"User","id":"a"},"?resource":{"type":"User","id":"a"}}""",
        ": the template 't' has no slot ?resource")]
    [InlineData("t", "new", """{"?principal":{"type":"User"}}""", ".values.?principal: missing key \"id\"")]
    public void RejectsABadLink(string templateId, string newId, string values, string error) =>
        FailsWith(WithLinks(Link(templateId, newId, values)), "templateLinks[0]" + error);

    [Theory]
    [InlineData("""{"templateId":"t","newId":"new"}""", "templateLinks[0]: missing key \"values\"")]
    [InlineData("""{"templateId":"t","newId":"new","values":{},"x":1}""", "templateLinks[0]: unknown key \"x\"")]
    public void RejectsALinkWithAMissingOrUnknownKey(string link, string message) => FailsWith(WithLinks(link), message);

    [Fact]
    public void RejectsALinkWithTheIdOfAnEarlierLink()
    {
        var values = "{\"?principal\":" + UserA + "}";

        FailsWith(
            WithLinks(Link("t", "new", values), Link("t", "new", values)),
            "templateLinks[1]: the policy id 'new' is already in use");
    }

    [Fact]
    public void RejectsTheResourceSlotInThePrincipalScope() =>
        FailsWith(
            Body("""{"op":"==","slot":"?resource"}""", All),
            "principal.slot: unknown slot \"?resource\"");

    [Fact]
    public void RejectsASlotExpression() =>
        FailsWith(
            Body(All, All, """[{"kind":"when","body":{"Slot":"?principal"}}]"""),
            "conditions[0].body.Slot: a slot is not valid in a condition");

    [Fact]
    public void ReadsASingleTemplate()
    {
        var set = Read(
            """{"effect":"permit","principal":{"op":"==","slot":"?principal"},"action":{"op":"All"},"resource":{"op":"is","entity_type":"Photo","in":{"slot":"?resource"}},"conditions":[]}""");

        Assert.Empty(set.Policies);
        var template = Assert.Single(set.Templates);
        Assert.Equal("policy0", template.Id);
        Assert.Equal(
            "(permit (principal == ?principal) (action any) (resource is Photo in ?resource))",
            SyntaxPrinter.Print(template));
    }

    [Fact]
    public void WritesTemplatesAndLinksAndReadsThemBack()
    {
        var parsed = PolicySet.Parse(
            "permit(principal, action, resource);\n"
            + "permit(principal == ?principal, action, resource in ?resource);").Value!;
        var set = parsed
            .Link("policy1", "link1", new EntityUid("User", "alice"), new EntityUid("NS::Album", "a1")).Value!
            .Link("policy1", "link2", new EntityUid("User", "bob"), new EntityUid("NS::Album", "a2")).Value!;

        var json = set.ToJson();

        using var document = System.Text.Json.JsonDocument.Parse(json);
        var root = document.RootElement;
        Assert.Equal(["policy0"], root.GetProperty("staticPolicies").EnumerateObject().Select(p => p.Name));
        var template = Assert.Single(root.GetProperty("templates").EnumerateObject());
        Assert.Equal("policy1", template.Name);
        Assert.Equal("?principal", template.Value.GetProperty("principal").GetProperty("slot").GetString());
        Assert.Equal("?resource", template.Value.GetProperty("resource").GetProperty("slot").GetString());
        var links = root.GetProperty("templateLinks").EnumerateArray().ToList();
        Assert.Equal(["link1", "link2"], links.Select(l => l.GetProperty("newId").GetString()));
        foreach (var link in links)
        {
            Assert.Equal(["templateId", "newId", "values"], link.EnumerateObject().Select(p => p.Name));
            Assert.Equal("policy1", link.GetProperty("templateId").GetString());
            var values = link.GetProperty("values");
            Assert.Equal(["?principal", "?resource"], values.EnumerateObject().Select(p => p.Name));
            Assert.Equal(["type", "id"], values.GetProperty("?resource").EnumerateObject().Select(p => p.Name));
            Assert.Equal("NS::Album", values.GetProperty("?resource").GetProperty("type").GetString());
        }

        var read = Read(json);

        Assert.Equal(["policy0", "link1", "link2"], read.Policies.Select(p => p.Id));
        Assert.Equal(["policy1"], read.Templates.Select(t => t.Id));
        Assert.Equal(set.TemplateLinks, read.TemplateLinks);
        Assert.Equal(set.Policies.Select(SyntaxPrinter.Print), read.Policies.Select(SyntaxPrinter.Print));
        Assert.Equal(set.Templates.Select(SyntaxPrinter.Print), read.Templates.Select(SyntaxPrinter.Print));
        Assert.Equal(json, read.ToJson());

        var response = Authorizer.IsAuthorized(
            new Request(
                new EntityUid("User", "bob"), new EntityUid("Action", "r"), new EntityUid("NS::Album", "a2"),
                RecordValue.Empty),
            read,
            EntityStore.FromJson("[]").Value!);
        Assert.Equal(["link2", "policy0"], response.Reason.OrderBy(id => id, StringComparer.Ordinal));
    }

    [Fact]
    public void WritesASetWithoutTemplatesAsBefore()
    {
        var json = PolicySet.Parse("permit(principal, action, resource);").Value!.ToJson();

        Assert.Equal(
            """
            {
              "staticPolicies": {
                "policy0": {
                  "effect": "permit",
                  "principal": {
                    "op": "All"
                  },
                  "action": {
                    "op": "All"
                  },
                  "resource": {
                    "op": "All"
                  },
                  "conditions": []
                }
              },
              "templates": {},
              "templateLinks": []
            }
            """.ReplaceLineEndings("\n"),
            json);
    }
}
