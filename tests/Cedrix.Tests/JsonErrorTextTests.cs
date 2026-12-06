using Cedrix.Model;
using Cedrix.Schema;
using Xunit;

namespace Cedrix.Tests;

/// <summary>
/// Pins the complete diagnostics (line, column, message, count and order) of the four JSON entry points
/// for malformed input. The expected texts are the behaviour at the time of writing; each expected value
/// is one string, every diagnostic rendered as "Line:Column: Message" and joined with a line feed.
/// </summary>
public class JsonErrorTextTests
{
    private const string SchemaText =
        "entity Group;\n"
        + "entity User in [Group] = { manager?: User, home: ipaddr, score: decimal, labels: Set<String> };\n"
        + "action view appliesTo { principal: [User], resource: [User], context: { ip: ipaddr, n: Long } };\n"
        + "action group;\n";

    private static readonly CedarSchema Schema = CedarSchema.Parse(SchemaText).Value!;

    // A policy with the scope All, up to the value of its "conditions" key.
    private const string AllScope = """{"effect":"permit","principal":{"op":"All"},"action":{"op":"All"},"resource":{"op":"All"},"conditions":""";

    private const string SyntaxError =
        "1:2: Invalid JSON: Expected depth to be zero at the end of the JSON payload. "
        + "There is an open JSON object or array that should be closed. LineNumber: 0 | BytePositionInLine: 1.";

    private static string Render<T>(Result<T> result)
    {
        Assert.False(result.IsSuccess);
        return string.Join("\n", result.Diagnostics.Select(d => $"{d.Line}:{d.Column}: {d.Message}"));
    }

    [Theory]
    // the 15 inputs of EntityStoreTests.RejectsWithOneDiagnostic
    [InlineData("""[{"uid": {"type": "A", "id": "a"}, "attrs": {}}]""", "0:0: entities[0]: missing key \"parents\"")]
    [InlineData("""{}""", "0:0: The entities text must be a JSON array.")]
    [InlineData("""[{"uid": {"type": "A", "id": "a"}, "attrs": {}, "parents": [], "extra": 1}]""", "0:0: entities[0]: unknown key \"extra\"")]
    [InlineData("""[{"uid": {"type": "A", "id": "a"}, "attrs": {}, "parents": []}, {"uid": {"type": "A", "id": "a"}, "attrs": {}, "parents": []}]""", "0:0: duplicate entity A::\"a\"")]
    [InlineData("""[{"uid": {"type": "User ", "id": "a"}, "attrs": {}, "parents": []}]""", "0:0: entities[0]: invalid entity type \"User \"")]
    [InlineData("""[{"uid": {"type": "__cedar::X", "id": "a"}, "attrs": {}, "parents": []}]""", "0:0: entities[0]: invalid entity type \"__cedar::X\"")]
    [InlineData("""[{"uid": {"type": "A", "id": "a"}, "attrs": {"x": 1.5}, "parents": []}]""", "0:0: entity A::\"a\", attribute \"x\": number 1.5 is not an integer in the 64-bit range")]
    [InlineData("""[{"uid": {"type": "A", "id": "a"}, "attrs": {"x": 9223372036854775808}, "parents": []}]""", "0:0: entity A::\"a\", attribute \"x\": number 9223372036854775808 is not an integer in the 64-bit range")]
    [InlineData("""[{"uid": {"type": "A", "id": "a"}, "attrs": {"x": null}, "parents": []}]""", "0:0: entity A::\"a\", attribute \"x\": null is not a Cedar value")]
    [InlineData("""[{"uid": {"type": "A", "id": "a"}, "attrs": {"x": {"__entity": {"type": "A", "id": "a"}, "x": 1}}, "parents": []}]""", "0:0: entity A::\"a\", attribute \"x\": an object with \"__entity\" must have no other key")]
    [InlineData("""[{"uid": {"type": "A", "id": "a"}, "attrs": {"a": 1, "a": 2}, "parents": []}]""", "0:0: entity A::\"a\": duplicate key \"a\"")]
    [InlineData("""[{"uid": {"type": "A", "id": "a"}, "uid": {"type": "A", "id": "b"}, "attrs": {}, "parents": []}]""", "0:0: entities[0]: duplicate key \"uid\"")]
    [InlineData("""[{"uid": {"type": "A", "id": "a", "id": "b"}, "attrs": {}, "parents": []}]""", "0:0: entities[0]: duplicate key \"id\"")]
    [InlineData("""[{"uid": {"type": "A", "id": "a"}, "attrs": {"x": {"__extn": {"fn": "decimal", "arg": "1.x"}}}, "parents": []}]""", "0:0: entity A::\"a\", attribute \"x\": invalid extension value decimal(\"1.x\")")]
    [InlineData("""[{"uid": {"type": "A", "id": "a"}, "attrs": {"x": {"__extn": {"fn": "foo", "arg": "1"}}}, "parents": []}]""", "0:0: entity A::\"a\", attribute \"x\": invalid extension value foo(\"1\")")]
    // nested values, tags, parents
    [InlineData("""[{"uid": {"type": "User", "id": "a"}, "attrs": {"x": {"y": null}}, "parents": []}]""", "0:0: entity User::\"a\", attribute \"x.y\": null is not a Cedar value")]
    [InlineData("""[{"uid": {"type": "User", "id": "a"}, "attrs": {"x": [1, null]}, "parents": []}]""", "0:0: entity User::\"a\", attribute \"x[1]\": null is not a Cedar value")]
    [InlineData("""[{"uid": {"type": "User", "id": "a"}, "attrs": {"x": [{"a": 1, "a": 2}]}, "parents": []}]""", "0:0: entity User::\"a\", attribute \"x[0]\": duplicate key \"a\"")]
    [InlineData("""[{"uid": {"type": "User", "id": "a"}, "attrs": {}, "parents": [], "tags": {"t": null}}]""", "0:0: entity User::\"a\", tag \"t\": null is not a Cedar value")]
    [InlineData("""[{"uid": {"type": "User", "id": "a"}, "attrs": {}, "parents": [{"type": "A"}]}]""", "0:0: entity User::\"a\": entity reference needs exactly the string fields \"type\" and \"id\"")]
    // second entity of the array
    [InlineData("""[{"uid": {"type": "User", "id": "a"}, "attrs": {}, "parents": []}, {"uid": {"type": "User", "id": "b"}, "attrs": {"x": null}, "parents": []}]""", "0:0: entity User::\"b\", attribute \"x\": null is not a Cedar value")]
    // structural error in the second and third entity of a three-entity array
    [InlineData("""[{"uid": {"type": "User", "id": "a"}, "attrs": {}, "parents": []}, {"uid": {"type": "User", "id": "b"}, "attrs": {}}, {"uid": {"type": "User", "id": "c"}, "attrs": {}, "parents": []}]""", "0:0: entities[1]: missing key \"parents\"")]
    [InlineData("""[{"uid": {"type": "User", "id": "a"}, "attrs": {}, "parents": []}, {"uid": {"type": "User", "id": "b"}, "attrs": {}, "parents": []}, {"uid": {"type": "User", "id": "c"}, "attrs": {}}]""", "0:0: entities[2]: missing key \"parents\"")]
    // syntax error
    [InlineData("{", SyntaxError)]
    // check order: duplicate key before unknown key
    [InlineData("""[{"uid": {"type": "A", "id": "a"}, "attrs": {}, "parents": [], "extra": 1, "uid": {"type": "A", "id": "b"}}]""", "0:0: entities[0]: duplicate key \"uid\"")]
    // check order: earlier value error wins over a later duplicate key
    [InlineData("""[{"uid": {"type": "A", "id": "a"}, "attrs": {"a": null, "a": 1}, "parents": []}]""", "0:0: entity A::\"a\", attribute \"a\": null is not a Cedar value")]
    // check order: whole-object duplicate check wins over value errors inside the object
    [InlineData("""[{"uid": {"type": "A", "id": "a"}, "attrs": {"x": {"a": null, "a": 1}}, "parents": []}]""", "0:0: entity A::\"a\", attribute \"x\": duplicate key \"a\"")]
    public void EntitiesFromJson(string json, string expected)
    {
        Assert.Equal(expected, Render(EntityStore.FromJson(json)));
    }

    [Theory]
    // attribute of the wrong type
    [InlineData("""[{"uid":{"type":"User","id":"a"},"attrs":{"home":"10.0.0.1","score":"1.5","labels":[1]},"parents":[]}]""", "0:0: entity User::\"a\": attributes do not match the schema")]
    // missing required attribute
    [InlineData("""[{"uid":{"type":"User","id":"a"},"attrs":{"score":"1.5","labels":[]},"parents":[]}]""", "0:0: entity User::\"a\": attributes do not match the schema")]
    // entity type the schema does not declare
    [InlineData("""[{"uid":{"type":"Nope","id":"a"},"attrs":{},"parents":[]}]""", "0:0: entity type of Nope::\"a\" is not defined in the schema")]
    public void EntitiesFromJsonWithSchema(string json, string expected)
    {
        Assert.Equal(expected, Render(EntityStore.FromJson(json, Schema)));
    }

    [Theory]
    [InlineData("""{"a": null}""", false, "0:0: context, attribute \"a\": null is not a Cedar value")]
    [InlineData("""{"a": {"b": [null]}}""", false, "0:0: context, attribute \"a.b[0]\": null is not a Cedar value")]
    [InlineData("""{"a": 1, "a": 2}""", false, "0:0: context: duplicate key \"a\"")]
    [InlineData("[]", false, "0:0: The context must be a JSON object.")]
    [InlineData("{", false, SyntaxError)]
    // schema and action view: context is { ip: ipaddr, n: Long }
    [InlineData("""{"ip":"not-an-ip","n":1}""", true, "0:0: context, attribute \"ip\": invalid extension value ip(\"not-an-ip\")")]
    public void ContextFromJson(string json, bool withSchema, string expected)
    {
        var result = withSchema
            ? Request.ContextFromJson(json, Schema, new EntityUid("Action", "view"))
            : Request.ContextFromJson(json);
        Assert.Equal(expected, Render(result));
    }

    [Theory]
    // duplicate key at the top level
    [InlineData("""{"effect":"permit","effect":"forbid"}""", "0:0: $: duplicate key \"effect\"")]
    // duplicate key nested one and two objects deep
    [InlineData("""{"effect":"permit","principal":{"op":"All","op":"All"}}""", "0:0: principal: duplicate key \"op\"")]
    [InlineData(AllScope + """[{"kind":"when","body":{"Value":{"k":1,"k":2}}}]}""", "0:0: conditions[0].body.Value: duplicate key \"k\"")]
    // unknown key
    [InlineData(AllScope + """[],"bogus":1}""", "0:0: $: unknown key \"bogus\"")]
    // missing key
    [InlineData("""{"effect":"permit","principal":{"op":"All"},"action":{"op":"All"},"resource":{"op":"All"}}""", "0:0: $: missing key \"conditions\"")]
    // syntax error
    [InlineData("{", SyntaxError)]
    // non-integer number in a condition
    [InlineData(AllScope + """[{"kind":"when","body":{"Value":1.5}}]}""", "0:0: conditions[0].body.Value: number 1.5 is not an integer in the 64-bit range")]
    public void PolicySetFromJson(string json, string expected)
    {
        Assert.Equal(expected, Render(PolicySet.FromJson(json)));
    }

    [Theory]
    // duplicate key at the top level
    [InlineData("""{"App":{"entityTypes":{}},"App":{"entityTypes":{}}}""", "0:0: $: duplicate key \"App\"")]
    // duplicate key nested one, two and five objects deep
    [InlineData("""{"App":{"entityTypes":{},"entityTypes":{}}}""", "0:0: $.App: duplicate key \"entityTypes\"")]
    [InlineData("""{"App":{"entityTypes":{"U":{},"U":{}},"actions":{}}}""", "0:0: $.App.entityTypes: duplicate key \"U\"")]
    [InlineData("""{"App":{"entityTypes":{"U":{"shape":{"type":"Record","attributes":{"a":{"type":"Long"},"a":{"type":"Long"}}}}},"actions":{}}}""", "0:0: $.App.entityTypes.U.shape.attributes: duplicate key \"a\"")]
    // unknown key
    [InlineData("""{"App":{"entityTypes":{},"actions":{},"bogus":1}}""", "0:0: $.App: unknown key \"bogus\"")]
    // missing key
    [InlineData("""{"App":{"actions":{}}}""", "0:0: $.App: missing key \"entityTypes\"")]
    // syntax error
    [InlineData("{", SyntaxError)]
    public void SchemaFromJson(string json, string expected)
    {
        Assert.Equal(expected, Render(CedarSchema.FromJson(json)));
    }
}
