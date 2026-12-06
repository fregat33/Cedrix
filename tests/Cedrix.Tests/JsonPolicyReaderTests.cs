using Cedrix.Syntax;
using Xunit;

namespace Cedrix.Tests;

/// <summary>
/// Cases of spec/docs/_policies/json-format.md: a text policy and its JSON form print the same.
/// </summary>
public class JsonPolicyReaderTests
{
    // A policy with the scope All, up to the value of its "conditions" key.
    private const string AllScope = """{"effect":"permit","principal":{"op":"All"},"action":{"op":"All"},"resource":{"op":"All"},"conditions":""";

    private static string Print(Result<PolicySet> result)
    {
        Assert.True(result.IsSuccess, result.IsSuccess ? "" : result.Diagnostics[0].Message);
        return SyntaxPrinter.Print(Assert.Single(result.Value!.Policies));
    }

    private static void Same(string text, string json) =>
        Assert.Equal(Print(PolicySet.Parse(text)), Print(PolicySet.FromJson(json)));

    // A policy with the scope All and one when condition.
    private static void SameBody(string textExpr, string jsonBody) =>
        Same(
            $"permit(principal, action, resource) when {{ {textExpr} }};",
            AllScope + "[{\"kind\":\"when\",\"body\":" + jsonBody + "}]}");

    private static Diagnostic Fails(string json)
    {
        var result = PolicySet.FromJson(json);
        Assert.False(result.IsSuccess);
        return Assert.Single(result.Diagnostics);
    }

    private static void FailsWith(string json, string message)
    {
        var diagnostic = Fails(json);
        Assert.Equal(message, diagnostic.Message);
        Assert.Equal(0, diagnostic.Line);
        Assert.Equal(0, diagnostic.Column);
    }

    [Fact]
    public void ReadsTheOverviewPolicy()
    {
        Same(
            """
            permit (
                principal == User::"12UA45",
                action == Action::"view",
                resource in Folder::"abc"
            ) when {
                context.tls_version == "1.3"
            };
            """,
            """
            {
                "effect": "permit",
                "principal": { "op": "==", "entity": { "type": "User", "id": "12UA45" } },
                "action": { "op": "==", "entity": { "type": "Action", "id": "view" } },
                "resource": { "op": "in", "entity": { "type": "Folder", "id": "abc" } },
                "conditions": [
                    { "kind": "when", "body": { "==": {
                        "left": { ".": { "left": { "Var": "context" }, "attr": "tls_version" } },
                        "right": { "Value": "1.3" } } } }
                ]
            }
            """);
    }

    [Fact]
    public void ReadsTheEffect()
    {
        Same("forbid(principal, action, resource);", """{"effect":"forbid","principal":{"op":"All"},"action":{"op":"All"},"resource":{"op":"All"},"conditions":[]}""");
    }

    [Theory]
    [InlineData("principal", """{"op":"All"}""")]
    [InlineData("principal == User::\"12UA45\"", """{"op":"==","entity":{"type":"User","id":"12UA45"}}""")]
    [InlineData("principal == User::\"12UA45\"", """{"op":"==","entity":{"__entity":{"type":"User","id":"12UA45"}}}""")]
    [InlineData("principal in Group::\"Admins\"", """{"op":"in","entity":{"type":"Group","id":"Admins"}}""")]
    [InlineData("principal is User", """{"op":"is","entity_type":"User"}""")]
    [InlineData("principal is User in Group::\"Admins\"", """{"op":"is","entity_type":"User","in":{"entity":{"type":"Group","id":"Admins"}}}""")]
    [InlineData("principal is Ns::User", """{"op":"is","entity_type":"Ns::User"}""")]
    public void ReadsThePrincipalScope(string text, string json) =>
        Same($"permit({text}, action, resource);", $$"""{"effect":"permit","principal":{{json}},"action":{"op":"All"},"resource":{"op":"All"},"conditions":[]}""");

    [Theory]
    [InlineData("action", """{"op":"All"}""")]
    [InlineData("action == Action::\"readFile\"", """{"op":"==","entity":{"type":"Action","id":"readFile"}}""")]
    [InlineData("action in Action::\"readOnly\"", """{"op":"in","entity":{"type":"Action","id":"readOnly"}}""")]
    [InlineData(
        "action in [Action::\"ManageFiles\", Action::\"readFile\"]",
        """{"op":"in","entities":[{"type":"Action","id":"ManageFiles"},{"type":"Action","id":"readFile"}]}""")]
    [InlineData("action in []", """{"op":"in","entities":[]}""")]
    public void ReadsTheActionScope(string text, string json) =>
        Same($"permit(principal, {text}, resource);", $$"""{"effect":"permit","principal":{"op":"All"},"action":{{json}},"resource":{"op":"All"},"conditions":[]}""");

    [Theory]
    [InlineData("resource", """{"op":"All"}""")]
    [InlineData("resource == file::\"vacationphoto.jpg\"", """{"op":"==","entity":{"type":"file","id":"vacationphoto.jpg"}}""")]
    [InlineData("resource in folder::\"Public\"", """{"op":"in","entity":{"type":"folder","id":"Public"}}""")]
    [InlineData("resource is file", """{"op":"is","entity_type":"file"}""")]
    [InlineData("resource is file in folder::\"Public\"", """{"op":"is","entity_type":"file","in":{"entity":{"type":"folder","id":"Public"}}}""")]
    public void ReadsTheResourceScope(string text, string json) =>
        Same($"permit(principal, action, {text});", $$"""{"effect":"permit","principal":{"op":"All"},"action":{"op":"All"},"resource":{{json}},"conditions":[]}""");

    [Fact]
    public void ReadsConditionsAndAnnotations()
    {
        Same(
            """@id("p1") @shadow_mode permit(principal, action, resource) when { true } unless { false };""",
            """
            {"effect":"permit","principal":{"op":"All"},"action":{"op":"All"},"resource":{"op":"All"},
             "conditions":[{"kind":"when","body":{"Value":true}},{"kind":"unless","body":{"Value":false}}],
             "annotations":{"id":"p1","shadow_mode":null}}
            """);
    }

    [Fact]
    public void ReadsAnAnnotationWithTheValueNullAsTheEmptyString()
    {
        var result = PolicySet.FromJson(AllScope + """[],"annotations":{"shadow_mode":null,"id":"x"}}""");
        var policy = Assert.Single(result.Value!.Policies);
        Assert.Equal(new[] { new Annotation("shadow_mode", ""), new Annotation("id", "x") }, policy.Annotations);
    }

    [Fact]
    public void ReadsValuesOfNumbersEntitiesSetsAndRecords()
    {
        SameBody("1 == 2", """{"==":{"left":{"Value":1},"right":{"Value":2}}}""");
        SameBody(
            "User::\"alice\" == Namespace::Type::\"SomePrincipal\"",
            """{"==":{"left":{"Value":{"__entity":{"type":"User","id":"alice"}}},"right":{"Value":{"__entity":{"type":"Namespace::Type","id":"SomePrincipal"}}}}}""");
        SameBody(
            "[1, 2, \"something\"] == [4, 5, \"otherthing\"]",
            """{"==":{"left":{"Set":[{"Value":1},{"Value":2},{"Value":"something"}]},"right":{"Set":[{"Value":4},{"Value":5},{"Value":"otherthing"}]}}}""");
        SameBody(
            "{something: \"spam\", otherthing: false} == {}",
            """{"==":{"left":{"Record":{"something":{"Value":"spam"},"otherthing":{"Value":false}}},"right":{"Record":{}}}}""");
        SameBody("-5", """{"Value":-5}""");
        SameBody("[1, \"a\"]", """{"Value":[1,"a"]}""");
        SameBody("{k: 1}", """{"Value":{"k":1}}""");
        SameBody("ip(\"1.2.3.4\")", """{"Value":{"__extn":{"fn":"ip","arg":"1.2.3.4"}}}""");
    }

    [Fact]
    public void ReadsVariables()
    {
        SameBody(
            "principal == action && resource == context",
            """{"&&":{"left":{"==":{"left":{"Var":"principal"},"right":{"Var":"action"}}},"right":{"==":{"left":{"Var":"resource"},"right":{"Var":"context"}}}}}""");
    }

    [Fact]
    public void ReadsNotNegAndIsEmpty()
    {
        SameBody("!context.something", """{"!":{"arg":{".":{"left":{"Var":"context"},"attr":"something"}}}}""");
        SameBody("-context.n", """{"neg":{"arg":{".":{"left":{"Var":"context"},"attr":"n"}}}}""");
        SameBody("principal.owners.isEmpty()", """{"isEmpty":{"arg":{".":{"left":{"Var":"principal"},"attr":"owners"}}}}""");
    }

    [Fact]
    public void ReadsBinaryOperators()
    {
        SameBody(
            "principal.owners.contains(\"something\")",
            """{"contains":{"left":{".":{"left":{"Var":"principal"},"attr":"owners"}},"right":{"Value":"something"}}}""");
        SameBody("principal.tags.containsAll(context.x)", """{"containsAll":{"left":{".":{"left":{"Var":"principal"},"attr":"tags"}},"right":{".":{"left":{"Var":"context"},"attr":"x"}}}}""");
        SameBody("principal.hasTag(\"t\")", """{"hasTag":{"left":{"Var":"principal"},"right":{"Value":"t"}}}""");
        SameBody("principal.getTag(\"t\")", """{"getTag":{"left":{"Var":"principal"},"right":{"Value":"t"}}}""");
        SameBody("1 + 2 * 3", """{"+":{"left":{"Value":1},"right":{"*":{"left":{"Value":2},"right":{"Value":3}}}}}""");
        SameBody("1 - 2 < 3 || true", """{"||":{"left":{"<":{"left":{"-":{"left":{"Value":1},"right":{"Value":2}}},"right":{"Value":3}}},"right":{"Value":true}}}""");
        SameBody("principal in Group::\"g\" && 1 != 2 && 1 <= 2 && 2 > 1 && 2 >= 1",
            """{"&&":{"left":{"&&":{"left":{"&&":{"left":{"&&":{"left":{"in":{"left":{"Var":"principal"},"right":{"Value":{"__entity":{"type":"Group","id":"g"}}}}},"right":{"!=":{"left":{"Value":1},"right":{"Value":2}}}}},"right":{"<=":{"left":{"Value":1},"right":{"Value":2}}}}},"right":{">":{"left":{"Value":2},"right":{"Value":1}}}}},"right":{">=":{"left":{"Value":2},"right":{"Value":1}}}}}""");
    }

    [Fact]
    public void ReadsAttributeAccess()
    {
        SameBody("context.something", """{".":{"left":{"Var":"context"},"attr":"something"}}""");
    }

    [Fact]
    public void ReadsHas()
    {
        SameBody("context has something.nested", """{"has":{"left":{"Var":"context"},"attr":["something","nested"]}}""");
        SameBody("context has something", """{"has":{"left":{"Var":"context"},"attr":"something"}}""");
        SameBody("principal has \"-78/%$!\"", """{"has":{"left":{"Var":"principal"},"attr":"-78/%$!"}}""");
    }

    [Fact]
    public void ReadsIs()
    {
        SameBody(
            "principal is User in Group::\"friends\"",
            """{"is":{"left":{"Var":"principal"},"entity_type":"User","in":{"Value":{"__entity":{"type":"Group","id":"friends"}}}}}""");
        SameBody("principal is Ns::User", """{"is":{"left":{"Var":"principal"},"entity_type":"Ns::User"}}""");
    }

    [Fact]
    public void ReadsLike()
    {
        SameBody(
            "resource.path like \"/home/alice/docs/*.txt\"",
            """{"like":{"left":{".":{"left":{"Var":"resource"},"attr":"path"}},"pattern":[{"Literal":"/home/alice/docs/"},"Wildcard",{"Literal":".txt"}]}}""");
        // line 1035: a literal may be split into one object per character.
        SameBody(
            "resource.path like \"a*b\"",
            """{"like":{"left":{".":{"left":{"Var":"resource"},"attr":"path"}},"pattern":[{"Literal":"a"},"Wildcard",{"Literal":"b"}]}}""");
        SameBody(
            "resource.path like \"a\\*b\"",
            """{"like":{"left":{".":{"left":{"Var":"resource"},"attr":"path"}},"pattern":[{"Literal":"a*b"}]}}""");
    }

    [Fact]
    public void ReadsIfThenElse()
    {
        SameBody(
            """
            if context.something
            then principal has "-78/%$!"
            else resource.email like "*@amazon.com"
            """,
            """
            {"if-then-else":{
              "if":{".":{"left":{"Var":"context"},"attr":"something"}},
              "then":{"has":{"left":{"Var":"principal"},"attr":"-78/%$!"}},
              "else":{"like":{"left":{".":{"left":{"Var":"resource"},"attr":"email"}},"pattern":["Wildcard",{"Literal":"@amazon.com"}]}}}}
            """);
    }

    [Fact]
    public void ReadsSetAndRecord()
    {
        SameBody("[1, 2, \"something\"] == []", """{"==":{"left":{"Set":[{"Value":1},{"Value":2},{"Value":"something"}]},"right":{"Set":[]}}}""");
        SameBody(
            "{something: \"spam\", somethingelse: false} == {}",
            """{"==":{"left":{"Record":{"something":{"Value":"spam"},"somethingelse":{"Value":false}}},"right":{"Record":{}}}}""");
    }

    [Fact]
    public void ReadsFunctionsAndMethods()
    {
        SameBody("decimal(\"10.0\") == decimal(\"10.0\")", """{"==":{"left":{"decimal":[{"Value":"10.0"}]},"right":{"decimal":[{"Value":"10.0"}]}}}""");
        SameBody(
            "context.source_ip.isInRange(ip(\"222.222.222.0/24\"))",
            """{"isInRange":[{".":{"left":{"Var":"context"},"attr":"source_ip"}},{"ip":[{"Value":"222.222.222.0/24"}]}]}""");
        SameBody("ip(\"1.2.3.4\").isIpv4()", """{"isIpv4":[{"ip":[{"Value":"1.2.3.4"}]}]}""");
        SameBody("Ns::fn(1, 2)", """{"Ns::fn":[{"Value":1},{"Value":2}]}""");
    }

    [Fact]
    public void ReadsASinglePolicyAsPolicy0()
    {
        var result = PolicySet.FromJson(AllScope + "[]}");
        var policy = Assert.Single(result.Value!.Policies);
        Assert.Equal("policy0", policy.Id);
    }

    [Fact]
    public void ReadsTheStaticPoliciesOfAPolicySetWithTheirKeysAsIds()
    {
        const string json = """
            {
              "staticPolicies": {
                "zeta": { "effect": "permit", "principal": {"op":"All"}, "action": {"op":"All"}, "resource": {"op":"All"}, "conditions": [] },
                "alpha": { "effect": "forbid", "principal": {"op":"==","entity":{"type":"User","id":"a"}}, "action": {"op":"All"}, "resource": {"op":"All"}, "conditions": [] }
              },
              "templates": {},
              "templateLinks": []
            }
            """;
        var result = PolicySet.FromJson(json);
        Assert.True(result.IsSuccess);
        Assert.Equal(new[] { "zeta", "alpha" }, result.Value!.Policies.Select(p => p.Id));
        Assert.Equal("(permit (principal any) (action any) (resource any))", SyntaxPrinter.Print(result.Value.Policies[0]));
        Assert.Equal("(forbid (principal == User::\"a\") (action any) (resource any))", SyntaxPrinter.Print(result.Value.Policies[1]));
    }

    [Fact]
    public void ReadsTheDocumentedPolicySetWithoutItsTemplate()
    {
        const string json = """
            {
              "staticPolicies": {
                "policy0": {
                  "effect": "permit",
                  "principal": { "op": "==", "entity": { "type": "User", "id": "12UA45" } },
                  "action": { "op": "==", "entity": { "type": "Action", "id": "view" } },
                  "resource": { "op": "in", "entity": { "type": "Folder", "id": "abc" } },
                  "conditions": []
                }
              }
            }
            """;
        var result = PolicySet.FromJson(json);
        Assert.Equal(
            "(permit (principal == User::\"12UA45\") (action == Action::\"view\") (resource in Folder::\"abc\"))",
            Print(result));
    }

    [Fact]
    public void RejectsAnUnknownKey() =>
        FailsWith(AllScope + """[],"foo":1}""", "$: unknown key \"foo\"");

    [Fact]
    public void RejectsAnUnknownKeyInAnExpression() =>
        FailsWith(
            AllScope + """[{"kind":"when","body":{".":{"left":{"Var":"context"},"attr":"a","extra":1}}}]}""",
            "conditions[0].body[\".\"]: unknown key \"extra\"");

    [Fact]
    public void RejectsAnUnknownKeyUnderAnOperator() =>
        FailsWith(
            AllScope + """[{"kind":"when","body":{"==":{"left":{"Var":"context"},"right":{"Var":"principal"},"extra":1}}}]}""",
            "conditions[0].body[\"==\"]: unknown key \"extra\"");

    [Fact]
    public void RejectsADuplicateKey() =>
        FailsWith(
            """{"effect":"permit","effect":"forbid","principal":{"op":"All"},"action":{"op":"All"},"resource":{"op":"All"},"conditions":[]}""",
            "$: duplicate key \"effect\"");

    [Fact]
    public void RejectsAMissingEffect() =>
        FailsWith(
            """{"staticPolicies":{"policy0":{"principal":{"op":"All"},"action":{"op":"All"},"resource":{"op":"All"},"conditions":[]}}}""",
            "staticPolicies.policy0: missing key \"effect\"");

    [Fact]
    public void RejectsAJsonExprObjectWithTwoKeys() =>
        FailsWith(
            """{"staticPolicies":{"policy0":""" + AllScope + """[{"kind":"when","body":{"Value":1,"Var":"context"}}]}}}""",
            "staticPolicies.policy0.conditions[0].body: a JsonExpr object must have exactly one key, found 2");

    [Fact]
    public void RejectsAnEmptyHasPath() =>
        FailsWith(
            AllScope + """[{"kind":"when","body":{"has":{"left":{"Var":"context"},"attr":[]}}}]}""",
            "conditions[0].body.has.attr: the attribute path must not be empty");

    [Fact]
    public void RejectsNonEmptyTemplates() =>
        FailsWith(
            """{"staticPolicies":{},"templates":{"t":""" + AllScope + """[]}},"templateLinks":[]}""",
            "templates: templates are not supported");

    [Fact]
    public void RejectsNonEmptyTemplateLinks() =>
        FailsWith(
            """{"staticPolicies":{},"templateLinks":[{"templateId":"t","newId":"p","values":{}}]}""",
            "templateLinks: templates are not supported");

    [Fact]
    public void RejectsASlotInTheBodyOfAStaticPolicy() =>
        FailsWith(
            AllScope + """[{"kind":"when","body":{"Slot":"?principal"}}]}""",
            "conditions[0].body.Slot: slots are not supported (templates are not supported)");

    [Fact]
    public void RejectsASlotInTheScopeOfAStaticPolicy() =>
        FailsWith(
            """{"effect":"permit","principal":{"op":"==","slot":"?principal"},"action":{"op":"All"},"resource":{"op":"All"},"conditions":[]}""",
            "principal.slot: the slot ?principal is not supported (templates are not supported)");

    [Fact]
    public void RejectsAnInvalidEntityTypeName() =>
        FailsWith(
            """{"effect":"permit","principal":{"op":"==","entity":{"type":"not a type","id":"a"}},"action":{"op":"All"},"resource":{"op":"All"},"conditions":[]}""",
            "principal.entity.type: invalid entity type \"not a type\"");

    [Fact]
    public void RejectsANumberThatIsNotAnInteger() =>
        FailsWith(
            AllScope + """[{"kind":"when","body":{"Value":1.5}}]}""",
            "conditions[0].body.Value: number 1.5 is not an integer in the 64-bit range");

    [Fact]
    public void RejectsInvalidJson()
    {
        var diagnostic = Fails("{");
        Assert.Equal(
            "Invalid JSON: Expected depth to be zero at the end of the JSON payload. There is an open JSON object or array that should be closed. LineNumber: 0 | BytePositionInLine: 1.",
            diagnostic.Message);
        Assert.Equal(1, diagnostic.Line);
        Assert.Equal(2, diagnostic.Column);
    }

    [Fact]
    public void RejectsADocumentThatIsNeitherASetNorAPolicy() =>
        FailsWith("{}", "$: expected an object with the key \"staticPolicies\" or \"effect\"");

    [Fact]
    public void RejectsNullOutsideAnnotations() =>
        FailsWith(
            AllScope + """[{"kind":"when","body":{"Value":null}}]}""",
            "conditions[0].body.Value: null is not a Cedar value");

    [Fact]
    public void RejectsANullArgument() => Assert.Throws<ArgumentNullException>(() => PolicySet.FromJson(null!));
}
