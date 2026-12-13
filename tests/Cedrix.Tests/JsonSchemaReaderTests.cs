using Cedrix.Model;
using Cedrix.Schema;
using Xunit;

namespace Cedrix.Tests;

/// <summary>Reads schemas in the JSON format (spec/docs/_schema/json-schema.md), one case per section of the page.</summary>
public class JsonSchemaReaderTests
{
    private static CedarSchema Json(string json)
    {
        var result = CedarSchema.FromJson(json);
        Assert.True(result.IsSuccess, result.IsSuccess ? "" : result.Diagnostics[0].Message);
        return result.Value!;
    }

    private static CedarSchema Text(string text)
    {
        var result = CedarSchema.Parse(text);
        Assert.True(result.IsSuccess, result.IsSuccess ? "" : result.Diagnostics[0].Message);
        return result.Value!;
    }

    // The same schema read from JSON and from text has the same entity types and actions.
    private static void AssertSame(string json, string text)
    {
        var fromJson = Json(json);
        var fromText = Text(text);
        Assert.Equal(fromText.EntityTypes.Keys.Order(), fromJson.EntityTypes.Keys.Order());
        foreach (var (name, expected) in fromText.EntityTypes)
        {
            var actual = fromJson.EntityTypes[name];
            Assert.True(expected.MemberOfTypes.SetEquals(actual.MemberOfTypes), $"{name}: parents");
            Assert.Equal(expected.Attributes, actual.Attributes);
            Assert.Equal(expected.Tags, actual.Tags);
            Assert.Equal(expected.EnumIds, actual.EnumIds);
        }
        Assert.Equal(
            fromText.Actions.Keys.OrderBy(u => u.Type).ThenBy(u => u.Id),
            fromJson.Actions.Keys.OrderBy(u => u.Type).ThenBy(u => u.Id));
        foreach (var (uid, expected) in fromText.Actions)
        {
            var actual = fromJson.Actions[uid];
            Assert.True(expected.MemberOf.SetEquals(actual.MemberOf), $"{uid.Id}: parents");
            Assert.Equal(expected.PrincipalTypes, actual.PrincipalTypes);
            Assert.Equal(expected.ResourceTypes, actual.ResourceTypes);
            Assert.Equal(expected.Context, actual.Context);
        }
    }

    private static void AssertError(string json, string message, int line = 0, int column = 0)
    {
        var result = CedarSchema.FromJson(json);
        Assert.False(result.IsSuccess);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(new Diagnostic(message, line, column), diagnostic);
    }

    [Fact]
    public void ActionCycleIsRejected()
    {
        AssertError(
            """{"": {"entityTypes": {}, "actions": {"a": {"memberOf": ["b"]}, "b": {"memberOf": ["a"]}}}}""",
            "action hierarchy is cyclic at Action::\"a\"");
    }

    [Fact]
    public void Namespace_QualifiesEntityTypesAndActions()
    {
        // json-schema.md line 57
        var schema = Json("""
            { "ExampleCo::Database": { "entityTypes": { "Table": {} }, "actions": { "createTable": {} } } }
            """);
        Assert.Equal(["ExampleCo::Database::Table"], schema.EntityTypes.Keys);
        var action = Assert.Single(schema.Actions);
        Assert.Equal(new EntityUid("ExampleCo::Database::Action", "createTable"), action.Key);
        Assert.Empty(action.Value.PrincipalTypes);
        Assert.Empty(action.Value.Context.Attributes);
    }

    [Fact]
    public void Namespace_TheEmptyNameIsTheEmptyNamespace()
    {
        var schema = Json("""{ "": { "entityTypes": { "User": {} }, "actions": { "read": {} } } }""");
        Assert.Equal(["User"], schema.EntityTypes.Keys);
        Assert.Equal([new EntityUid("Action", "read")], schema.Actions.Keys);
    }

    [Fact]
    public void Namespace_TwoNamespacesInOneDocument()
    {
        // json-schema.md lines 59 to 89: Furniture::Table refers to Clients::Manufacturer by its qualified name;
        // the annotations of a namespace are read and dropped.
        AssertSame("""
            {
              "ExampleCo::Clients": {
                "entityTypes": { "Manufacturer": {} },
                "actions": {},
                "annotations": { "doc": "the namespace representing clients" }
              },
              "ExampleCo::Furniture": {
                "entityTypes": {
                  "Table": { "shape": { "type": "Record", "attributes": {
                    "manufacturer": { "type": "Entity", "name": "ExampleCo::Clients::Manufacturer" } } } }
                },
                "actions": {}
              }
            }
            """, """
            namespace ExampleCo::Clients { entity Manufacturer; }
            namespace ExampleCo::Furniture { entity Table { manufacturer: ExampleCo::Clients::Manufacturer }; }
            """);
    }

    [Fact]
    public void Namespace_ShadowingTheEmptyNamespaceIsAnError()
    {
        // json-schema.md line 91
        AssertError(
            """{ "": { "entityTypes": { "Table": {} }, "actions": {} }, "A": { "entityTypes": { "Table": {} }, "actions": {} } }""",
            "'A::Table' would shadow 'Table' of the empty namespace");
    }

    [Fact]
    public void EntityTypes_MemberOfTypes()
    {
        // json-schema.md lines 143 to 162
        var schema = Json("""
            {
              "Aws::Cognito::UserPool_1": { "entityTypes": { "UserGroup": {} }, "actions": {} },
              "App": {
                "entityTypes": {
                  "UserGroup": {},
                  "User": { "memberOfTypes": [ "UserGroup", "Aws::Cognito::UserPool_1::UserGroup" ] },
                  "Root": { "memberOfTypes": [] }
                },
                "actions": {}
              }
            }
            """);
        Assert.True(schema.EntityTypes["App::User"].MemberOfTypes.SetEquals(["App::UserGroup", "Aws::Cognito::UserPool_1::UserGroup"]));
        Assert.Empty(schema.EntityTypes["App::Root"].MemberOfTypes);
        Assert.Empty(schema.EntityTypes["App::UserGroup"].MemberOfTypes);
    }

    [Fact]
    public void EntityTypes_ShapeAndOptionalAttributes()
    {
        // json-schema.md lines 169 to 186 and 208 to 217
        AssertSame("""
            { "": { "entityTypes": { "User": { "shape": { "type": "Record", "attributes": {
                "name": { "type": "String" },
                "age": { "type": "Long" },
                "jobLevel": { "type": "Long", "required": false },
                "admin": { "type": "Boolean", "required": true } } } } }, "actions": {} } }
            """, "entity User { name: String, age: Long, jobLevel?: Long, admin: Bool };");
    }

    [Fact]
    public void EntityTypes_NoShapeIsTheEmptyRecord()
    {
        var schema = Json("""{ "": { "entityTypes": { "User": {} }, "actions": {} } }""");
        Assert.Empty(schema.EntityTypes["User"].Attributes.Attributes);
        Assert.Null(schema.EntityTypes["User"].Tags);
    }

    [Fact]
    public void EntityTypes_Tags()
    {
        // json-schema.md line 190
        AssertSame("""
            { "": { "entityTypes": { "Doc": { "tags": { "type": "Set", "element": { "type": "String" } } } }, "actions": {} } }
            """, "entity Doc tags Set<String>;");
    }

    [Fact]
    public void EntityTypes_AnnotationsAreReadAndDropped()
    {
        // json-schema.md lines 192 and 263
        AssertSame("""
            { "": { "entityTypes": { "User": { "annotations": { "doc": "a user" }, "shape": { "type": "Record",
                "attributes": { "name": { "type": "String", "annotations": { "doc": "the name" } } } } } }, "actions": {} } }
            """, "entity User { name: String };");
    }

    [Fact]
    public void EntityTypes_Enum()
    {
        // json-schema.md lines 255 to 260
        var schema = Json("""
            { "": { "entityTypes": { "Group": { "enum": ["G1", "G2", "G3"], "annotations": { "doc": "three ids" } } }, "actions": {} } }
            """);
        Assert.Equal(["G1", "G2", "G3"], schema.EntityTypes["Group"].EnumIds);
        AssertSame("""{ "": { "entityTypes": { "Group": { "enum": ["G1", "G2"] } }, "actions": {} } }""",
            """entity Group enum ["G1", "G2"];""");
    }

    [Fact]
    public void AttributeTypes_Record()
    {
        // json-schema.md lines 228 to 253
        AssertSame("""
            { "": { "entityTypes": { "User": { "shape": { "type": "Record", "attributes": {
                "name": { "type": "String" },
                "features": { "type": "Record", "attributes": {
                    "age": { "type": "Long" }, "height": { "type": "Long" }, "eyecolor": { "type": "String" } } } } } } },
              "actions": {} } }
            """, "entity User { name: String, features: { age: Long, height: Long, eyecolor: String } };");
    }

    [Fact]
    public void AttributeTypes_Entity()
    {
        // json-schema.md lines 270 to 282
        AssertSame("""
            { "": { "entityTypes": { "User": {}, "Document": { "shape": { "type": "Record", "attributes": {
                "Owner": { "type": "Entity", "name": "User" } } } } }, "actions": {} } }
            """, "entity User; entity Document { Owner: User };");
    }

    [Fact]
    public void AttributeTypes_Set()
    {
        // json-schema.md lines 292 to 306
        AssertSame("""
            { "": { "entityTypes": { "User": {}, "Group": { "shape": { "type": "Record", "attributes": {
                "Admins": { "type": "Set", "element": { "type": "Entity", "name": "User" } } } } } }, "actions": {} } }
            """, "entity User; entity Group { Admins: Set<User> };");
    }

    [Fact]
    public void AttributeTypes_Extension()
    {
        // json-schema.md lines 316 to 331: the explicit form and the bare name are the same type.
        var explicitForm = Json("""
            { "": { "entityTypes": { "Network": { "shape": { "type": "Record", "attributes": {
                "gateway": { "type": "Extension", "name": "ipaddr" } } } } }, "actions": {} } }
            """);
        var bare = Json("""
            { "": { "entityTypes": { "Network": { "shape": { "type": "Record", "attributes": {
                "gateway": { "type": "ipaddr" } } } } }, "actions": {} } }
            """);
        Assert.Equal(new ExtensionType("ipaddr"), explicitForm.EntityTypes["Network"].Attributes.Attributes["gateway"].Type);
        Assert.Equal(explicitForm.EntityTypes["Network"].Attributes, bare.EntityTypes["Network"].Attributes);
        AssertSame("""
            { "": { "entityTypes": { "Network": { "shape": { "type": "Record", "attributes": {
                "gateway": { "type": "Extension", "name": "ipaddr" }, "d": { "type": "decimal" } } } } }, "actions": {} } }
            """, "entity Network { gateway: ipaddr, d: decimal };");
    }

    [Fact]
    public void AttributeTypes_ExtensionNamesNoExtensionType()
    {
        AssertError(
            """{ "": { "entityTypes": { "N": { "shape": { "type": "Record", "attributes": { "g": { "type": "Extension", "name": "ip" } } } } }, "actions": {} } }""",
            "unknown extension type 'ip'");
    }

    [Fact]
    public void AttributeTypes_EntityOrCommonPrefersTheCommonType()
    {
        // json-schema.md lines 342 to 356
        AssertSame("""
            { "": { "entityTypes": { "User": {}, "Document": { "shape": { "type": "Record", "attributes": {
                "Owner": { "type": "EntityOrCommon", "name": "User" } } } } }, "actions": {} } }
            """, "entity User; entity Document { Owner: User };");
        var both = Json("""
            { "": { "commonTypes": { "User": { "type": "String" } },
                    "entityTypes": { "User": {}, "Document": { "shape": { "type": "Record", "attributes": {
                        "viaEntity": { "type": "Entity", "name": "User" },
                        "viaEither": { "type": "EntityOrCommon", "name": "User" } } } } },
                    "actions": {} } }
            """);
        var attributes = both.EntityTypes["Document"].Attributes.Attributes;
        // An Entity reference is an entity type even when a common type has the same name; EntityOrCommon takes the common type.
        Assert.Equal(new EntityRefType("User"), attributes["viaEntity"].Type);
        Assert.Equal(new StringType(), attributes["viaEither"].Type);
    }

    [Fact]
    public void AttributeTypes_BoolAndBooleanAreTheSame()
    {
        // json-schema.md lines 221 to 223; EntityOrCommon "Bool" (as in schema_2a.json) is the boolean too
        var schema = Json("""
            { "": { "entityTypes": { "A": { "shape": { "type": "Record", "attributes": {
                "x": { "type": "Boolean" }, "y": { "type": "Bool" },
                "z": { "type": "EntityOrCommon", "name": "Bool" } } } } }, "actions": {} } }
            """);
        var attributes = schema.EntityTypes["A"].Attributes.Attributes;
        Assert.Equal(new BoolType(), attributes["x"].Type);
        Assert.Equal(new BoolType(), attributes["y"].Type);
        Assert.Equal(new BoolType(), attributes["z"].Type);
    }

    [Fact]
    public void Actions_MemberOfInBothForms()
    {
        // json-schema.md lines 404 to 421 and 431 to 464
        var schema = Json("""
            {
              "Other": { "entityTypes": {}, "actions": { "outside": {} } },
              "App": { "entityTypes": {}, "actions": {
                "read": {},
                "byString": { "memberOf": [ "read" ] },
                "byObject": { "memberOf": [ { "id": "read" } ] },
                "byTypedObject": { "memberOf": [ { "id": "outside", "type": "Other::Action" } ] },
                "mixed": { "memberOf": [ "read", { "id": "outside", "type": "Other::Action" } ] }
              } }
            }
            """);
        var read = new EntityUid("App::Action", "read");
        var outside = new EntityUid("Other::Action", "outside");
        Assert.Equal([read], schema.Actions[new EntityUid("App::Action", "byString")].MemberOf);
        Assert.Equal([read], schema.Actions[new EntityUid("App::Action", "byObject")].MemberOf);
        Assert.Equal([outside], schema.Actions[new EntityUid("App::Action", "byTypedObject")].MemberOf);
        Assert.True(schema.Actions[new EntityUid("App::Action", "mixed")].MemberOf.SetEquals([read, outside]));
        Assert.Empty(schema.Actions[read].MemberOf);
    }

    [Fact]
    public void Actions_AppliesToAndContext()
    {
        // json-schema.md lines 434 to 464 and 473 to 490
        AssertSame("""
            { "": { "entityTypes": { "User": {}, "Photo": {}, "Account": {} }, "actions": {
                "read": { "appliesTo": { "principalTypes": [], "resourceTypes": [] } },
                "viewPhoto": { "memberOf": [ { "id": "read" } ],
                    "appliesTo": { "principalTypes": [ "User" ], "resourceTypes": [ "Photo" ] } },
                "SomeAction": { "appliesTo": { "principalTypes": [ "User" ], "resourceTypes": [ "Account" ],
                    "context": { "type": "Record", "attributes": {
                        "field1": { "type": "Boolean" }, "field2": { "type": "Long" },
                        "field3": { "type": "String", "required": false } } } } }
            } } }
            """, """
            entity User; entity Photo; entity Account;
            action read;
            action viewPhoto in [read] appliesTo { principal: [User], resource: [Photo] };
            action SomeAction appliesTo { principal: [User], resource: [Account],
                context: { field1: Bool, field2: Long, field3?: String } };
            """);
    }

    [Fact]
    public void Actions_WithoutAppliesToApplyToNothing()
    {
        // appliesTo is optional, as in the text form
        var schema = Json("""{ "": { "entityTypes": { "User": {} }, "actions": { "read": {} } } }""");
        var read = schema.Actions[new EntityUid("Action", "read")];
        Assert.Empty(read.PrincipalTypes);
        Assert.Empty(read.ResourceTypes);
        Assert.Empty(read.Context.Attributes);
        AssertSame("""{ "": { "entityTypes": { "User": {} }, "actions": { "read": {} } } }""", "entity User; action read;");
    }

    [Fact]
    public void Actions_ActionNameCanBeAnyString()
    {
        // json-schema.md line 382
        var schema = Json("""{ "": { "entityTypes": {}, "actions": { "view photo/1": {}, "": {} } } }""");
        Assert.True(schema.Actions.ContainsKey(new EntityUid("Action", "view photo/1")));
        Assert.True(schema.Actions.ContainsKey(new EntityUid("Action", "")));
    }

    [Fact]
    public void Actions_ActionAnnotationsAreReadAndDropped()
    {
        // json-schema.md line 492
        var schema = Json("""{ "": { "entityTypes": {}, "actions": { "read": { "annotations": { "doc": "reads" } } } } }""");
        Assert.Single(schema.Actions);
    }

    [Fact]
    public void CommonTypes_RecordUsedByActions()
    {
        // json-schema.md lines 510 to 538
        AssertSame("""
            { "": {
                "commonTypes": { "ReusedContext": { "type": "Record", "attributes": {
                    "ip": { "type": "Extension", "name": "ipaddr" },
                    "is_authenticated": { "type": "Boolean" },
                    "timestamp": { "type": "Long" } } } },
                "entityTypes": { "User": {}, "Photo": {}, "Server": {} },
                "actions": {
                    "view": { "appliesTo": { "principalTypes": [ "User" ], "resourceTypes": [ "Photo" ],
                                             "context": { "type": "ReusedContext" } } },
                    "upload": { "appliesTo": { "principalTypes": [ "User" ], "resourceTypes": [ "Server" ],
                                               "context": { "type": "ReusedContext" } } } } } }
            """, """
            type ReusedContext = { ip: ipaddr, is_authenticated: Bool, timestamp: Long };
            entity User; entity Photo; entity Server;
            action view appliesTo { principal: [User], resource: [Photo], context: ReusedContext };
            action upload appliesTo { principal: [User], resource: [Server], context: ReusedContext };
            """);
    }

    [Fact]
    public void CommonTypes_NameUsedTwiceInAShape()
    {
        // json-schema.md lines 547 to 569
        AssertSame("""
            { "": { "commonTypes": { "name": { "type": "String" } },
                    "entityTypes": { "User": { "shape": { "type": "Record", "attributes": {
                        "firstName": { "type": "name" }, "lastName": { "type": "name" } } } } },
                    "actions": {} } }
            """, "type name = String; entity User { firstName: name, lastName: name };");
    }

    [Fact]
    public void CommonTypes_RecordAsTheShapeOfTwoEntityTypes()
    {
        // json-schema.md lines 573 to 588
        var schema = Json("""
            { "": { "commonTypes": { "Person": { "type": "Record", "attributes": {
                        "age": { "type": "Long" }, "name": { "type": "String" } } } },
                    "entityTypes": { "Employee": { "shape": { "type": "Person" } }, "Customer": { "shape": { "type": "Person" } } },
                    "actions": {} } }
            """);
        var expected = new RecordType(new Dictionary<string, AttributeType>
        {
            ["age"] = new(new LongType(), true),
            ["name"] = new(new StringType(), true),
        });
        Assert.Equal(expected, schema.EntityTypes["Employee"].Attributes);
        Assert.Equal(expected, schema.EntityTypes["Customer"].Attributes);
    }

    [Fact]
    public void CommonTypes_CanReferToOneAnotherInAnyOrder()
    {
        // json-schema.md lines 592 to 610
        var schema = Json("""
            { "": { "commonTypes": {
                        "Person": { "type": "Record", "attributes": { "age": { "type": "Long" }, "name": { "type": "Name" } } },
                        "Name": { "type": "String" } },
                    "entityTypes": { "Employee": { "shape": { "type": "Person" } } },
                    "actions": {} } }
            """);
        Assert.Equal(new StringType(), schema.EntityTypes["Employee"].Attributes.Attributes["name"].Type);
    }

    [Fact]
    public void ExampleSchema_PhotoFlash()
    {
        // json-schema.md lines 626 to 735
        AssertSame("""
            {
                "PhotoFlash": {
                    "entityTypes": {
                        "User": {
                            "memberOfTypes": [ "UserGroup" ],
                            "shape": { "type": "Record", "attributes": {
                                "department": { "type": "String" },
                                "jobLevel": { "type": "Long" } } }
                        },
                        "UserGroup": { },
                        "Photo": {
                            "memberOfTypes": [ "Album" ],
                            "shape": { "type": "Record", "attributes": {
                                "private": { "type": "Boolean" },
                                "account": { "type": "Entity", "name": "Account" } } }
                        },
                        "Album": {
                            "memberOfTypes": [ "Album" ],
                            "shape": { "type": "Record", "attributes": {
                                "private": { "type": "Boolean" },
                                "account": { "type": "Entity", "name": "Account" } } }
                        },
                        "Account": {
                            "memberOfTypes": [],
                            "shape": { "type": "Record", "attributes": {
                                "owner": { "type": "Entity", "name": "User" },
                                "admins": { "required": false, "type": "Set",
                                            "element": { "type": "Entity", "name": "User" } } } }
                        }
                    },
                    "actions": {
                        "viewPhoto": { "appliesTo": {
                            "principalTypes": [ "User" ], "resourceTypes": [ "Photo" ],
                            "context": { "type": "Record", "attributes": { "authenticated": { "type": "Boolean" } } } } },
                        "listAlbums": { "appliesTo": {
                            "principalTypes": [ "User" ], "resourceTypes": [ "Account" ],
                            "context": { "type": "Record", "attributes": { "authenticated": { "type": "Boolean" } } } } },
                        "uploadPhoto": { "appliesTo": {
                            "principalTypes": [ "User" ], "resourceTypes": [ "Album" ],
                            "context": { "type": "Record", "attributes": {
                                "authenticated": { "type": "Boolean" },
                                "photo": { "type": "Record", "attributes": {
                                    "file_size": { "type": "Long" },
                                    "file_type": { "type": "String" } } } } } } }
                    }
                }
            }
            """, """
            namespace PhotoFlash {
                entity User in [UserGroup] { department: String, jobLevel: Long };
                entity UserGroup;
                entity Photo in [Album] { private: Bool, account: Account };
                entity Album in [Album] { private: Bool, account: Account };
                entity Account { owner: User, admins?: Set<User> };
                action viewPhoto appliesTo { principal: [User], resource: [Photo], context: { authenticated: Bool } };
                action listAlbums appliesTo { principal: [User], resource: [Account], context: { authenticated: Bool } };
                action uploadPhoto appliesTo { principal: [User], resource: [Album], context: {
                    authenticated: Bool, photo: { file_size: Long, file_type: String } } };
            }
            """);
    }

    [Fact]
    public void Rejects_UnknownKey()
    {
        AssertError(
            """{ "App": { "entityTypes": { "User": { "memberOf": [] } }, "actions": {} } }""",
            "$.App.entityTypes.User: unknown key \"memberOf\"");
    }

    [Fact]
    public void Rejects_AdditionalAttributes()
    {
        AssertError(
            """{ "App": { "entityTypes": { "User": { "shape": { "type": "Record", "attributes": {}, "additionalAttributes": true } } }, "actions": {} } }""",
            "$.App.entityTypes.User.shape: unknown key \"additionalAttributes\"");
    }

    [Fact]
    public void Rejects_DuplicateKey()
    {
        AssertError(
            """{ "App": { "entityTypes": {}, "entityTypes": {}, "actions": {} } }""",
            "$.App: duplicate key \"entityTypes\"");
    }

    [Fact]
    public void Rejects_WrongJsonTypeForMemberOfTypes()
    {
        AssertError(
            """{ "App": { "entityTypes": { "User": { "memberOfTypes": "Group" } }, "actions": {} } }""",
            "$.App.entityTypes.User.memberOfTypes: expected an array, found a string");
        AssertError(
            """{ "App": { "entityTypes": { "User": { "memberOfTypes": null } }, "actions": {} } }""",
            "$.App.entityTypes.User.memberOfTypes: expected an array, found null");
        AssertError(
            """{ "App": { "entityTypes": { "User": { "memberOfTypes": [ 1 ] } }, "actions": {} } }""",
            "$.App.entityTypes.User.memberOfTypes[0]: expected a string, found a number");
    }

    [Fact]
    public void Rejects_MissingKey()
    {
        AssertError("""{ "App": { "entityTypes": {} } }""", "$.App: missing key \"actions\"");
    }

    [Fact]
    public void Rejects_UnknownTypeName()
    {
        AssertError(
            """{ "": { "entityTypes": { "User": { "shape": { "type": "Record", "attributes": { "a": { "type": "Nope" } } } } }, "actions": {} } }""",
            "unknown type 'Nope'");
    }

    [Fact]
    public void Rejects_UnknownEntityType()
    {
        AssertError(
            """{ "": { "entityTypes": { "User": { "memberOfTypes": [ "Group" ] } }, "actions": {} } }""",
            "unknown entity type 'Group'");
    }

    [Fact]
    public void Rejects_CommonTypeCycle()
    {
        AssertError(
            """{ "": { "commonTypes": { "A": { "type": "B" }, "B": { "type": "A" } }, "entityTypes": {}, "actions": {} } }""",
            "common type 'A' is defined in terms of itself");
    }

    [Fact]
    public void Rejects_InvalidJson()
    {
        var result = CedarSchema.FromJson("{ \"App\": ");
        Assert.False(result.IsSuccess);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(
            "Invalid JSON: Expected depth to be zero at the end of the JSON payload. There is an open JSON object or array "
            + "that should be closed. LineNumber: 0 | BytePositionInLine: 9.",
            diagnostic.Message);
        Assert.Equal(1, diagnostic.Line);
        Assert.Equal(10, diagnostic.Column);
    }
}
