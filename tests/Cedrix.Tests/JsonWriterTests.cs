using Cedrix.Syntax;
using Xunit;

namespace Cedrix.Tests;

public class JsonWriterTests
{
    private static PolicySet Parse(string text)
    {
        var parsed = PolicySet.Parse(text);
        Assert.True(parsed.IsSuccess);
        return parsed.Value!;
    }

    [Fact]
    public void ToJsonWritesEveryPolicyAndFromJsonReadsThemBack()
    {
        var set = Parse("""
            @id("a") permit(principal, action, resource) when { true };
            forbid(principal, action, resource) unless { false };
            """);
        var json = set.ToJson();

        const string expected = """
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
                  "conditions": [
                    {
                      "kind": "when",
                      "body": {
                        "Value": true
                      }
                    }
                  ],
                  "annotations": {
                    "id": "a"
                  }
                },
                "policy1": {
                  "effect": "forbid",
                  "principal": {
                    "op": "All"
                  },
                  "action": {
                    "op": "All"
                  },
                  "resource": {
                    "op": "All"
                  },
                  "conditions": [
                    {
                      "kind": "unless",
                      "body": {
                        "Value": false
                      }
                    }
                  ]
                }
              },
              "templates": {},
              "templateLinks": []
            }
            """;
        Assert.Equal(expected, json);
        Assert.DoesNotContain('\r', json);

        var read = PolicySet.FromJson(json);
        Assert.True(read.IsSuccess);
        var back = read.Value!.Policies;
        Assert.Equal(2, back.Count);
        Assert.Equal(new[] { "policy0", "policy1" }, back.Select(p => p.Id));
        for (var i = 0; i < 2; i++)
        {
            Assert.Equal(set.Policies[i].Annotations, back[i].Annotations);
            Assert.Equal(SyntaxPrinter.Print(set.Policies[i]), SyntaxPrinter.Print(back[i]));
        }
    }

    [Fact]
    public void AnEmptySetGivesThreeEmptyKeysAndToJsonIsRepeatable()
    {
        var set = Parse("");
        var json = set.ToJson();

        const string expected = """
            {
              "staticPolicies": {},
              "templates": {},
              "templateLinks": []
            }
            """;
        Assert.Equal(expected, json);
        Assert.Equal(json, set.ToJson());
        Assert.True(PolicySet.FromJson(json).IsSuccess);
    }

    [Fact]
    public void APolicyWithoutJsonFormMakesToJsonThrow()
    {
        var set = Parse("permit(principal, action, resource) when { context.foo() };");
        var e = Assert.Throws<NotSupportedException>(() => set.ToJson());
        Assert.Equal("unknown method 'foo'", e.Message);
    }

    [Fact]
    public void SchemaToJsonWritesTheResolvedModelAndFromJsonReadsItBack()
    {
        var parsed = CedarSchema.Parse("""
            namespace App {
              entity User { name: String };
              action read appliesTo { principal: User, resource: User };
            }
            """);
        Assert.True(parsed.IsSuccess);
        var json = parsed.Value!.ToJson();

        const string expected = """
            {
              "App": {
                "entityTypes": {
                  "User": {
                    "shape": {
                      "type": "Record",
                      "attributes": {
                        "name": {
                          "type": "String"
                        }
                      }
                    }
                  }
                },
                "actions": {
                  "read": {
                    "appliesTo": {
                      "principalTypes": [
                        "App::User"
                      ],
                      "resourceTypes": [
                        "App::User"
                      ],
                      "context": {
                        "type": "Record",
                        "attributes": {}
                      }
                    }
                  }
                }
              }
            }
            """;
        Assert.Equal(expected, json);
        Assert.DoesNotContain('\r', json);
        Assert.True(CedarSchema.FromJson(json).IsSuccess);
    }
}
