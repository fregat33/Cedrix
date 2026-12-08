using Cedrix.Extensions;
using Cedrix.Model;
using Xunit;

namespace Cedrix.Tests;

public class SchemaBasedLoadTests
{
    private const string SchemaText =
        "entity Group;\n"
        + "entity User in [Group] = { manager?: User, home: ipaddr, score: decimal, labels: Set<String> };\n"
        + "action view appliesTo { principal: [User], resource: [User], context: { ip: ipaddr, n: Long } };\n"
        + "action group;\n";

    private static readonly CedarSchema Schema = CedarSchema.Parse(SchemaText).Value!;

    private const string ValidEntities =
        "[{\"uid\":{\"type\":\"User\",\"id\":\"a\"},\"attrs\":{\"manager\":{\"type\":\"User\",\"id\":\"b\"},"
        + "\"home\":\"10.0.0.1\",\"score\":\"1.5\",\"labels\":[\"x\"]},\"parents\":[{\"type\":\"Group\",\"id\":\"g\"}]},"
        + "{\"uid\":{\"type\":\"User\",\"id\":\"b\"},\"attrs\":{\"home\":{\"__extn\":{\"fn\":\"ip\",\"arg\":\"10.0.0.2\"}},"
        + "\"score\":{\"fn\":\"decimal\",\"arg\":\"2.0\"},\"labels\":[]},\"parents\":[]}]";

    private static Value Attr(Entity entity, string key)
    {
        Assert.True(entity.Attributes.TryGetValue(key, out var value));
        return value!;
    }

    [Fact]
    public void ImplicitFormsLoadAgainstTheSchema()
    {
        var result = EntityStore.FromJson(ValidEntities, Schema);
        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        var store = result.Value!;

        Assert.True(store.TryGet(new EntityUid("User", "a"), out var a));
        Assert.Equal(new EntityValue(new EntityUid("User", "b")), Attr(a!, "manager"));
        Assert.Equal(IpAddrValue.Parse("10.0.0.1"), Attr(a!, "home"));
        Assert.Equal(DecimalValue.Parse("1.5"), Attr(a!, "score"));
        Assert.True(store.TryGet(new EntityUid("User", "b"), out var b));
        Assert.Equal(DecimalValue.Parse("2.0"), Attr(b!, "score"));

        foreach (var action in new[] { "view", "group" })
        {
            Assert.True(store.TryGet(new EntityUid("Action", action), out var entity));
            Assert.Equal(0, entity!.Attributes.Count);
            Assert.Equal(0, entity.Tags.Count);
        }
        Assert.Equal(4, store.Count);
    }

    [Fact]
    public void WithoutASchemaTheSameTextKeepsTheOldForms()
    {
        var result = EntityStore.FromJson(ValidEntities);
        Assert.True(result.IsSuccess);
        Assert.True(result.Value!.TryGet(new EntityUid("User", "a"), out var a));
        Assert.IsType<RecordValue>(Attr(a!, "manager"));
        Assert.Equal(new StringValue("10.0.0.1"), Attr(a!, "home"));
    }

    private static string User(string attrs, string parents = "[]") =>
        "[{\"uid\":{\"type\":\"User\",\"id\":\"a\"},\"attrs\":" + attrs + ",\"parents\":" + parents + "}]";

    public static TheoryData<string> InvalidEntities() => new()
    {
        // required attribute home is missing
        User("{\"score\":\"1.5\",\"labels\":[]}"),
        // undeclared attribute
        User("{\"home\":\"10.0.0.1\",\"score\":\"1.5\",\"labels\":[],\"x\":1}"),
        // undeclared entity type
        "[{\"uid\":{\"type\":\"Nope\",\"id\":\"a\"},\"attrs\":{},\"parents\":[]}]",
        // a parent of a type that is not an allowed parent type
        User("{\"home\":\"10.0.0.1\",\"score\":\"1.5\",\"labels\":[]}", "[{\"type\":\"User\",\"id\":\"b\"}]"),
        // an action entity with attributes
        "[{\"uid\":{\"type\":\"Action\",\"id\":\"view\"},\"attrs\":{\"a\":1},\"parents\":[]}]",
        // not an IP address
        User("{\"home\":\"not-an-ip\",\"score\":\"1.5\",\"labels\":[]}"),
        // a set of the wrong element type
        User("{\"home\":\"10.0.0.1\",\"score\":\"1.5\",\"labels\":[1]}"),
    };

    [Theory]
    [MemberData(nameof(InvalidEntities))]
    public void InvalidEntitiesFailWithOneDiagnostic(string json)
    {
        var result = EntityStore.FromJson(json, Schema);
        Assert.False(result.IsSuccess);
        Assert.Single(result.Diagnostics);
    }

    private static readonly CedarSchema EnumSchema = CedarSchema.Parse(
        "entity Group;\n"
        + "entity Color enum [\"red\", \"green\"];\n"
        + "action paint appliesTo { principal: [Group], resource: [Color] };\n").Value!;

    private static string ColorJson(string id, string attrs = "{}", string parents = "[]", string tags = "{}") =>
        "[{\"uid\":{\"type\":\"Color\",\"id\":\"" + id + "\"},\"attrs\":" + attrs + ",\"parents\":" + parents
        + ",\"tags\":" + tags + "}]";

    [Fact]
    public void EnumeratedEntityLoads()
    {
        var result = EntityStore.FromJson(ColorJson("red"), EnumSchema);

        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        Assert.True(result.Value!.TryGet(new EntityUid("Color", "red"), out var red));
        Assert.Equal(0, red!.Attributes.Count);
        Assert.Empty(red.Ancestors);
        Assert.Equal(0, red.Tags.Count);
    }

    public static TheoryData<string, string> InvalidEnumeratedEntities() => new()
    {
        { ColorJson("blue"), "invalid entity uid: Color::\"blue\"" },
        {
            ColorJson("red", parents: "[{\"type\":\"Group\",\"id\":\"g\"}]"),
            "entity Color::\"red\": ancestor Group::\"g\" is inconsistent with the schema"
        },
        { ColorJson("red", attrs: "{\"a\":1}"), "entity Color::\"red\": attributes do not match the schema" },
        { ColorJson("red", tags: "{\"k\":\"v\"}"), "entity Color::\"red\": the entity type has no tags" },
    };

    [Theory]
    [MemberData(nameof(InvalidEnumeratedEntities))]
    public void InvalidEnumeratedEntitiesFail(string json, string message)
    {
        var result = EntityStore.FromJson(json, EnumSchema);

        Assert.False(result.IsSuccess);
        Assert.Equal(message, Assert.Single(result.Diagnostics).Message);
    }

    [Fact]
    public void ContextLoadsWithTheActionRecordShape()
    {
        var view = new EntityUid("Action", "view");
        var result = Request.ContextFromJson("{\"ip\":\"1.2.3.4\",\"n\":1}", Schema, view);
        Assert.True(result.IsSuccess);
        Assert.True(result.Value!.TryGetValue("ip", out var ip));
        Assert.Equal(IpAddrValue.Parse("1.2.3.4"), ip);

        var plain = Request.ContextFromJson("{\"ip\":\"1.2.3.4\",\"n\":1}");
        Assert.True(plain.Value!.TryGetValue("ip", out var text));
        Assert.Equal(new StringValue("1.2.3.4"), text);
    }

    private static ValidationResult Validate(string principal, string action, string resource, string context)
    {
        var uid = (string s) => new EntityUid(s.Split("::")[0], s.Split("::")[1]);
        var request = new Request(uid(principal), uid(action), uid(resource), RecordOf(context));
        return Validator.ValidateRequest(request, Schema);
    }

    // The context is read against the schema of Action::"view", so that a row fails only for the rule it names.
    private static RecordValue RecordOf(string context)
    {
        var result = Request.ContextFromJson(context, Schema, new EntityUid("Action", "view"));
        Assert.True(result.IsSuccess);
        return result.Value!;
    }

    [Fact]
    public void ValidRequestValidates()
    {
        // The context carries an ip value, so it is read against the schema first.
        var view = new EntityUid("Action", "view");
        var context = Request.ContextFromJson("{\"ip\":\"1.2.3.4\",\"n\":1}", Schema, view).Value!;
        var request = new Request(new EntityUid("User", "a"), view, new EntityUid("User", "b"), context);
        Assert.True(Validator.ValidateRequest(request, Schema).IsValid);
    }

    [Theory]
    [InlineData("Group::g", "Action::view", "User::b", "{\"ip\":\"1.2.3.4\",\"n\":1}")]
    [InlineData("User::a", "Action::group", "User::b", "{}")]
    [InlineData("User::a", "Action::nope", "User::b", "{}")]
    public void RequestOutsideTheSchemaIsInvalid(string principal, string action, string resource, string context)
    {
        var result = Validate(principal, action, resource, context);
        Assert.False(result.IsValid);
        var error = Assert.Single(result.Errors);
        Assert.Equal("requestValidation", error.Kind);
        Assert.Equal(string.Empty, error.PolicyId);
    }

    [Fact]
    public void ValidateHelperAcceptsAMatchingRequest() =>
        Assert.True(Validate("User::a", "Action::view", "User::b", "{\"ip\":\"1.2.3.4\",\"n\":1}").IsValid);

    [Theory]
    [InlineData("{\"ip\":\"1.2.3.4\"}")]
    [InlineData("{\"ip\":\"1.2.3.4\",\"n\":1,\"z\":1}")]
    [InlineData("{\"ip\":\"1.2.3.4\",\"n\":\"1\"}")]
    public void InvalidContextIsInvalid(string contextJson)
    {
        var view = new EntityUid("Action", "view");
        var context = Request.ContextFromJson(contextJson, Schema, view).Value!;
        var request = new Request(new EntityUid("User", "a"), view, new EntityUid("User", "b"), context);
        Assert.False(Validator.ValidateRequest(request, Schema).IsValid);
    }
}
