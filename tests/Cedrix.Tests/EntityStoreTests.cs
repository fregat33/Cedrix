using Cedrix.Extensions;
using Cedrix.Model;
using Xunit;

namespace Cedrix.Tests;

public class EntityStoreTests
{
    private static string Entity(string type, string id, string attrs = "{}", string parents = "[]", string? tags = null) =>
        $"{{\"uid\": {{\"type\": \"{type}\", \"id\": \"{id}\"}}, \"attrs\": {attrs}, \"parents\": {parents}"
        + (tags is null ? "" : $", \"tags\": {tags}") + "}";

    private static EntityStore Load(string json)
    {
        var result = EntityStore.FromJson(json);
        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        return result.Value!;
    }

    [Fact]
    public void LoadsAllValueForms()
    {
        var attrs = "{\"n\": 1, \"s\": \"x\", \"b\": true, \"e\": {\"__entity\": {\"type\": \"Ns::User\", \"id\": \"bob\"}},"
            + " \"r\": {\"type\": \"User\", \"id\": \"y\"}, \"set\": [1, 1, 2],"
            + " \"ip\": {\"__extn\": {\"fn\": \"ip\", \"arg\": \"10.0.0.1\"}}}";
        var parents = "[{\"__entity\": {\"type\": \"G\", \"id\": \"g\"}}]";
        var store = Load("[" + Entity("User", "a", attrs, parents, "{\"t\": \"v\"}") + "]");

        Assert.Equal(1, store.Count);
        Assert.True(store.TryGet(new EntityUid("User", "a"), out var entity));
        Assert.Equal(new LongValue(1), Attr(entity, "n"));
        Assert.Equal(new StringValue("x"), Attr(entity, "s"));
        Assert.Equal(new BoolValue(true), Attr(entity, "b"));
        Assert.Equal(new EntityValue(new EntityUid("Ns::User", "bob")), Attr(entity, "e"));
        var record = Assert.IsType<RecordValue>(Attr(entity, "r"));
        Assert.Equal(["id", "type"], record.Attributes.Select(p => p.Key).ToArray());
        Assert.Equal(2, Assert.IsType<SetValue>(Attr(entity, "set")).Count);
        Assert.Equal(IpAddrValue.Parse("10.0.0.1"), Attr(entity, "ip"));
        Assert.True(entity.Tags.TryGetValue("t", out var tag));
        Assert.Equal(new StringValue("v"), tag);
        Assert.Equal([new EntityUid("G", "g")], entity.Ancestors.ToArray());
    }

    private static Value Attr(Entity entity, string key)
    {
        Assert.True(entity.Attributes.TryGetValue(key, out var value));
        return value!;
    }

    [Fact]
    public void EmptyArrayLoadsToEmptyStore()
    {
        Assert.Equal(0, Load("[]").Count);
    }

    [Fact]
    public void AncestorsAreTransitive()
    {
        var a = new EntityUid("T", "A");
        var b = new EntityUid("T", "B");
        var c = new EntityUid("T", "C");
        var store = Load("[" + Entity("T", "A", parents: "[{\"type\": \"T\", \"id\": \"B\"}]") + ","
            + Entity("T", "B", parents: "[{\"type\": \"T\", \"id\": \"C\"}]") + "]");
        Assert.True(store.TryGet(a, out var ea));
        Assert.True(store.TryGet(b, out var eb));
        Assert.True(ea.Ancestors.SetEquals([b, c]));
        Assert.True(eb.Ancestors.SetEquals([c]));
        Assert.False(store.TryGet(c, out _));
        Assert.Empty(ea.Tags.Attributes);
    }

    [Fact]
    public void CycleTerminates()
    {
        var x = new EntityUid("T", "X");
        var y = new EntityUid("T", "Y");
        var store = Load("[" + Entity("T", "X", parents: "[{\"type\": \"T\", \"id\": \"Y\"}]") + ","
            + Entity("T", "Y", parents: "[{\"type\": \"T\", \"id\": \"X\"}]") + "]");
        Assert.True(store.TryGet(x, out var ex));
        Assert.True(ex.Ancestors.SetEquals([x, y]));
    }

    [Theory]
    [InlineData("[" + "{\"uid\": {\"type\": \"A\", \"id\": \"a\"}, \"attrs\": {}}" + "]")]
    [InlineData("{}")]
    [InlineData("[{\"uid\": {\"type\": \"A\", \"id\": \"a\"}, \"attrs\": {}, \"parents\": [], \"extra\": 1}]")]
    [InlineData("[{\"uid\": {\"type\": \"A\", \"id\": \"a\"}, \"attrs\": {}, \"parents\": []}, {\"uid\": {\"type\": \"A\", \"id\": \"a\"}, \"attrs\": {}, \"parents\": []}]")]
    [InlineData("[{\"uid\": {\"type\": \"User \", \"id\": \"a\"}, \"attrs\": {}, \"parents\": []}]")]
    [InlineData("[{\"uid\": {\"type\": \"__cedar::X\", \"id\": \"a\"}, \"attrs\": {}, \"parents\": []}]")]
    [InlineData("[{\"uid\": {\"type\": \"A\", \"id\": \"a\"}, \"attrs\": {\"x\": 1.5}, \"parents\": []}]")]
    [InlineData("[{\"uid\": {\"type\": \"A\", \"id\": \"a\"}, \"attrs\": {\"x\": 9223372036854775808}, \"parents\": []}]")]
    [InlineData("[{\"uid\": {\"type\": \"A\", \"id\": \"a\"}, \"attrs\": {\"x\": null}, \"parents\": []}]")]
    [InlineData("[{\"uid\": {\"type\": \"A\", \"id\": \"a\"}, \"attrs\": {\"x\": {\"__entity\": {\"type\": \"A\", \"id\": \"a\"}, \"x\": 1}}, \"parents\": []}]")]
    [InlineData("[{\"uid\": {\"type\": \"A\", \"id\": \"a\"}, \"attrs\": {\"a\": 1, \"a\": 2}, \"parents\": []}]")]
    [InlineData("[{\"uid\": {\"type\": \"A\", \"id\": \"a\"}, \"uid\": {\"type\": \"A\", \"id\": \"b\"}, \"attrs\": {}, \"parents\": []}]")]
    [InlineData("[{\"uid\": {\"type\": \"A\", \"id\": \"a\", \"id\": \"b\"}, \"attrs\": {}, \"parents\": []}]")]
    [InlineData("[{\"uid\": {\"type\": \"A\", \"id\": \"a\"}, \"attrs\": {\"x\": {\"__extn\": {\"fn\": \"decimal\", \"arg\": \"1.x\"}}}, \"parents\": []}]")]
    [InlineData("[{\"uid\": {\"type\": \"A\", \"id\": \"a\"}, \"attrs\": {\"x\": {\"__extn\": {\"fn\": \"foo\", \"arg\": \"1\"}}}, \"parents\": []}]")]
    public void RejectsWithOneDiagnostic(string json)
    {
        var result = EntityStore.FromJson(json);
        Assert.False(result.IsSuccess);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.NotEmpty(diagnostic.Message);
    }

    [Fact]
    public void SyntaxErrorHasPosition()
    {
        var result = EntityStore.FromJson("{");
        Assert.False(result.IsSuccess);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(1, diagnostic.Line);
        Assert.True(diagnostic.Column > 0);
    }

    [Fact]
    public void AttributeErrorNamesEntityAndPath()
    {
        var result = EntityStore.FromJson(
            "[{\"uid\": {\"type\": \"User\", \"id\": \"a\"}, \"attrs\": {\"x\": {\"y\": null}}, \"parents\": []}]");
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.StartsWith("entity User::\"a\", attribute \"x.y\": ", diagnostic.Message);
        Assert.Equal(0, diagnostic.Line);
    }

    [Fact]
    public void NullArgumentThrows()
    {
        Assert.Throws<ArgumentNullException>(() => EntityStore.FromJson(null!));
        Assert.Throws<ArgumentNullException>(() => Request.ContextFromJson(null!));
    }

    [Fact]
    public void ContextLoads()
    {
        Assert.True(Request.ContextFromJson("{}").IsSuccess);
        var result = Request.ContextFromJson("{\"k\": [1, {\"__entity\": {\"type\": \"A\", \"id\": \"a\"}}]}");
        Assert.True(result.IsSuccess);
        Assert.True(result.Value!.TryGetValue("k", out var k));
        Assert.Equal(
            new SetValue([new LongValue(1), new EntityValue(new EntityUid("A", "a"))]),
            k);
    }

    [Fact]
    public void InvalidExtensionValueNamesEntityAndAttribute()
    {
        var result = EntityStore.FromJson(
            "[{\"uid\": {\"type\": \"User\", \"id\": \"a\"}, \"attrs\": {\"x\": {\"__extn\": {\"fn\": \"ip\", \"arg\": \"1.2.3\"}}}, \"parents\": []}]");
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("entity User::\"a\", attribute \"x\": invalid extension value ip(\"1.2.3\")", diagnostic.Message);
    }

    [Fact]
    public void ContextResolvesExtensionValues()
    {
        var result = Request.ContextFromJson("{\"d\": {\"__extn\": {\"fn\": \"decimal\", \"arg\": \"1.5\"}}}");
        Assert.True(result.IsSuccess);
        Assert.True(result.Value!.TryGetValue("d", out var d));
        Assert.Equal(new DecimalValue(15000), d);
        Assert.Equal(DecimalValue.Parse("1.5"), d);
    }

    [Fact]
    public void ContextResolvesDatetimeAndDuration()
    {
        var result = Request.ContextFromJson(
            "{\"t\": {\"__extn\": {\"fn\": \"datetime\", \"arg\": \"2024-01-01\"}}, \"u\": {\"__extn\": {\"fn\": \"duration\", \"arg\": \"1h\"}}}");
        Assert.True(result.IsSuccess);
        Assert.True(result.Value!.TryGetValue("t", out var t));
        Assert.True(result.Value!.TryGetValue("u", out var u));
        Assert.Equal(new DatetimeValue(1704067200000), t);
        Assert.Equal(new DurationValue(3600000), u);
    }

    [Fact]
    public void EntityStoreResolvesDatetimeAndDuration()
    {
        var result = EntityStore.FromJson(
            "[{\"uid\": {\"type\": \"User\", \"id\": \"a\"}, \"attrs\": {\"t\": {\"__extn\": {\"fn\": \"datetime\", \"arg\": \"2024-10-15\"}}, \"u\": {\"__extn\": {\"fn\": \"duration\", \"arg\": \"1h\"}}}, \"parents\": []}]");
        Assert.True(result.IsSuccess);
        Assert.True(result.Value!.TryGet(new EntityUid("User", "a"), out var entity));
        Assert.Equal(DatetimeValue.Parse("2024-10-15"), Attr(entity, "t"));
        Assert.Equal(new DatetimeValue(1728950400000), Attr(entity, "t"));
        Assert.Equal(new DurationValue(3600000), Attr(entity, "u"));
    }

    [Fact]
    public void EntityStoreRejectsInvalidDatetime()
    {
        var result = EntityStore.FromJson(
            "[{\"uid\": {\"type\": \"User\", \"id\": \"a\"}, \"attrs\": {\"t\": {\"__extn\": {\"fn\": \"datetime\", \"arg\": \"2024-13-01\"}}}, \"parents\": []}]");
        Assert.False(result.IsSuccess);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("entity User::\"a\", attribute \"t\": invalid extension value datetime(\"2024-13-01\")", diagnostic.Message);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("1")]
    [InlineData("{\"d\": {\"__extn\": {\"fn\": \"decimal\", \"arg\": \"1.x\"}}}")]
    [InlineData("{")]
    public void ContextRejects(string json)
    {
        var result = Request.ContextFromJson(json);
        Assert.False(result.IsSuccess);
        Assert.Single(result.Diagnostics);
    }
}
