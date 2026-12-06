using Xunit;

namespace Cedrix.Tests;

/// <summary>A JSON key or a JSON schema string with an unpaired surrogate is a failed Result, never an exception.</summary>
public class JsonInvalidUnicodeTests
{
    private const string Lone = "\\uD800";
    private const string Uid = "{\"type\":\"User\",\"id\":\"alice\"}";
    private const string Policy =
        "{\"effect\":\"permit\",\"principal\":{\"op\":\"All\"},\"action\":{\"op\":\"All\"},\"resource\":{\"op\":\"All\"},\"conditions\":[]}";

    private static string Failure<T>(Result<T> result)
    {
        Assert.False(result.IsSuccess);
        return Assert.Single(result.Diagnostics).Message;
    }

    [Fact]
    public void AttributeKey() =>
        Assert.Equal("entity User::\"alice\": string is not valid Unicode",
            Failure(EntityStore.FromJson($"[{{\"uid\":{Uid},\"attrs\":{{\"k{Lone}\":1}},\"parents\":[]}}]")));

    [Fact]
    public void TagKey() =>
        Assert.Equal("entity User::\"alice\": string is not valid Unicode",
            Failure(EntityStore.FromJson($"[{{\"uid\":{Uid},\"attrs\":{{}},\"parents\":[],\"tags\":{{\"k{Lone}\":1}}}}]")));

    [Fact]
    public void NestedRecordKey() =>
        Assert.Equal("entity User::\"alice\", attribute \"r\": string is not valid Unicode",
            Failure(EntityStore.FromJson($"[{{\"uid\":{Uid},\"attrs\":{{\"r\":{{\"k{Lone}\":1}}}},\"parents\":[]}}]")));

    [Fact]
    public void EntityLevelKey() =>
        Assert.Equal("entities[0]: string is not valid Unicode",
            Failure(EntityStore.FromJson($"[{{\"uid\":{Uid},\"attrs\":{{}},\"parents\":[],\"x{Lone}\":1}}]")));

    [Fact]
    public void ContextKey() =>
        Assert.Equal("context: string is not valid Unicode", Failure(Request.ContextFromJson($"{{\"k{Lone}\":1}}")));

    [Fact]
    public void SchemaNamespaceKey() =>
        Assert.Equal("$: string is not valid Unicode",
            Failure(CedarSchema.FromJson($"{{\"N{Lone}\":{{\"entityTypes\":{{}},\"actions\":{{}}}}}}")));

    [Fact]
    public void SchemaAttributeKey() =>
        Assert.Equal("$.\"\".entityTypes.U.shape.attributes: string is not valid Unicode",
            Failure(CedarSchema.FromJson(
                $"{{\"\":{{\"entityTypes\":{{\"U\":{{\"shape\":{{\"type\":\"Record\",\"attributes\":{{\"k{Lone}\":{{\"type\":\"Long\"}}}}}}}}}},\"actions\":{{}}}}}}")));

    [Fact]
    public void PolicyJsonKey() =>
        Assert.Equal("staticPolicies: string is not valid Unicode",
            Failure(PolicySet.FromJson($"{{\"staticPolicies\":{{\"p{Lone}\":{Policy}}}}}")));

    [Fact]
    public void SchemaActionMemberOfPlainString() =>
        Assert.Equal("$.\"\".actions.a.memberOf[0]: string is not valid Unicode",
            Failure(CedarSchema.FromJson(
                $"{{\"\":{{\"entityTypes\":{{}},\"actions\":{{\"a\":{{\"memberOf\":[\"g{Lone}\"]}}}}}}}}")));

    [Fact]
    public void SchemaActionMemberOfIdString() =>
        Assert.Equal("$.\"\".actions.a.memberOf[0].id: string is not valid Unicode",
            Failure(CedarSchema.FromJson(
                $"{{\"\":{{\"entityTypes\":{{}},\"actions\":{{\"a\":{{\"memberOf\":[{{\"id\":\"g{Lone}\"}}]}}}}}}}}")));

    [Fact]
    public void SchemaAnnotationValue() =>
        Assert.Equal("$.\"\".annotations.doc: string is not valid Unicode",
            Failure(CedarSchema.FromJson(
                $"{{\"\":{{\"entityTypes\":{{}},\"actions\":{{}},\"annotations\":{{\"doc\":\"x{Lone}\"}}}}}}")));

    [Fact]
    public void SurrogatePairKeyLoadsAsAttributeKey()
    {
        var result = EntityStore.FromJson($"[{{\"uid\":{Uid},\"attrs\":{{\"k\\uD83D\\uDE00\":1}},\"parents\":[]}}]");
        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
    }

    [Fact]
    public void SurrogatePairKeyLoadsAsContextKey()
    {
        var result = Request.ContextFromJson("{\"k\\uD83D\\uDE00\":1}");
        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
    }
}
