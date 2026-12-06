using System.Text;
using Cedrix.Model;
using Xunit;

namespace Cedrix.Tests;

/// <summary>
/// Inputs that made a public entry point throw (or overflow the stack) instead of returning a failed Result, found by
/// the crash sweep (tests/Cedrix.Conformance/CrashSweepTests.cs). Each is reduced to the smallest input that crashed.
/// </summary>
public class CrashRegressionTests
{
    private const string Lone = "\\uD800";
    private const string NotUnicode = "string is not valid Unicode";

    private static string Repeat(string unit, int count) => new StringBuilder(unit.Length * count).Insert(0, unit, count).ToString();

    private static string Failure<T>(Result<T> result)
    {
        Assert.False(result.IsSuccess);
        return Assert.Single(result.Diagnostics).Message;
    }

    // Stack overflow in Cedrix.Evaluation.Lowering.Lower (host crash at 1,500 chained accesses; 1,000 was fine).
    [Fact]
    public void PolicySetParse_ChainedAttributeAccessDeeperThanTheLimitFails() =>
        Assert.Equal("nesting too deep", Failure(PolicySet.Parse(
            "permit(principal, action, resource) when { context" + Repeat(".a", 1500) + " };")));

    // Stack overflow in Cedrix.Schema.SchemaParser.Type (host crash at 3,000 nested records; 2,000 was fine).
    [Fact]
    public void CedarSchemaParse_NestedRecordTypesDeeperThanTheLimitFail() =>
        Assert.Equal("nesting too deep", Failure(CedarSchema.Parse(
            "entity E { a: " + Repeat("{ a: ", 3000) + "String" + Repeat(" }", 3000) + " };")));

    // The largest expression depth (ExprDepth.Max) that every consumer survives on a 1 MB stack (the Windows default).
    private const int MaxDepth = 200;

    private static void OnSmallStack(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(
            () =>
            {
                try
                {
                    action();
                }
                catch (Exception e)
                {
                    failure = e;
                }
            },
            maxStackSize: 1024 * 1024);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            throw new Xunit.Sdk.XunitException("thread failed: " + failure);
        }
    }

    private static string Chain(string kind, int levels) => "permit(principal, action, resource) when { " + kind switch
    {
        "or" => "true" + Repeat(" || true", levels - 1),
        "and" => "true" + Repeat(" && true", levels - 1),
        "plus" => "1" + Repeat(" + 1", levels - 1),
        "times" => "1 * " + Repeat("1 * ", levels - 2) + "1",
        "method" => "context" + Repeat(".offset(1)", levels - 1),
        "if" => Repeat("if true then true else ", levels - 1) + "true",
        _ => "context" + Repeat(".a", levels - 1),
    } + " };";

    [Theory]
    [InlineData("or")]
    [InlineData("access")]
    [InlineData("and")]
    [InlineData("plus")]
    [InlineData("times")]
    [InlineData("method")]
    [InlineData("if")]
    public void PolicySet_ChainOfMaxLevelsWorksEverywhereOnASmallStack(string kind) => OnSmallStack(() =>
    {
        var parsed = PolicySet.Parse(Chain(kind, MaxDepth));
        Assert.True(parsed.IsSuccess, string.Join("; ", parsed.Diagnostics.Select(d => d.Message)));
        var schema = CedarSchema.Parse("entity User; entity Doc; action r appliesTo { principal: User, resource: Doc };");
        Assert.True(schema.IsSuccess);
        _ = Validator.Validate(parsed.Value!, schema.Value!);
        var request = new Request(
            new EntityUid("User", "a"), new EntityUid("Action", "r"), new EntityUid("Doc", "d"), RecordValue.Empty);
        _ = Authorizer.IsAuthorized(request, parsed.Value!, EntityStore.FromJson("[]").Value!).Decision;
        var json = parsed.Value!.ToJson();
        _ = PolicySet.FromJson(json).IsSuccess;
    });

    // Stack overflow in Cedrix.Validation.PolicyValidator.CheckEntities (Validator.Validate) on 100,000 'when' clauses:
    // the clauses are joined into one conjunction that is as deep as their count.
    [Fact]
    public void PolicySetParse_ManyWhenClausesFailAtTheEffect()
    {
        var diagnostic = Assert.Single(PolicySet.Parse(
            "permit(principal, action, resource)" + Repeat(" when { true }", 100_000) + ";").Diagnostics);
        Assert.Equal("nesting too deep", diagnostic.Message);
        Assert.Equal((1, 1), (diagnostic.Line, diagnostic.Column));
        Assert.Equal("nesting too deep", Assert.Single(PolicySet.Parse(
            "permit(principal, action, resource)" + Repeat(" when { true }", MaxDepth + 1) + ";").Diagnostics).Message);
    }

    [Fact]
    public void PolicySet_MaxWhenClausesWorkEverywhereOnASmallStack() => OnSmallStack(() =>
    {
        var parsed = PolicySet.Parse("permit(principal, action, resource)" + Repeat(" when { true }", MaxDepth) + ";");
        Assert.True(parsed.IsSuccess, string.Join("; ", parsed.Diagnostics.Select(d => d.Message)));
        var schema = CedarSchema.Parse("entity User; entity Doc; action r appliesTo { principal: User, resource: Doc };");
        _ = Validator.Validate(parsed.Value!, schema.Value!);
        var request = new Request(
            new EntityUid("User", "a"), new EntityUid("Action", "r"), new EntityUid("Doc", "d"), RecordValue.Empty);
        Assert.Equal(Decision.Allow, Authorizer.IsAuthorized(request, parsed.Value!, EntityStore.FromJson("[]").Value!).Decision);
        _ = parsed.Value!.ToJson();
    });

    // 'decimal(' is a node that the parser creates without 'Located': it must count towards the depth too.
    // 100 calls around 'context' with 150 accesses: 251 levels, but only 151 nodes passed to 'Located'.
    [Fact]
    public void PolicySetParse_NestedFunctionCallsAreCountedInTheDepth()
    {
        var text = "permit(principal, action, resource) when { " + Repeat("decimal(", 100) + "context" + Repeat(")", 100)
            + Repeat(".a", 150) + " };";
        var diagnostic = Assert.Single(PolicySet.Parse(text).Diagnostics);
        Assert.Equal("nesting too deep", diagnostic.Message);
        Assert.Equal((1, 42), (diagnostic.Line, diagnostic.Column));
    }

    [Theory]
    [InlineData("or")]
    [InlineData("access")]
    [InlineData("and")]
    [InlineData("plus")]
    [InlineData("times")]
    [InlineData("method")]
    [InlineData("if")]
    public void PolicySetParse_ChainOneLevelOverTheLimitFailsAtTheBrace(string kind)
    {
        var text = Chain(kind, MaxDepth + 1);
        var diagnostic = Assert.Single(PolicySet.Parse(text).Diagnostics);
        Assert.Equal("nesting too deep", diagnostic.Message);
        Assert.Equal((1, 42), (diagnostic.Line, diagnostic.Column));
    }

    // ArgumentException "Cannot transcode invalid UTF-16 string to UTF-8 JSON text." from JsonDocument.Parse.
    [Fact]
    public void PolicySetFromJson_RawUnpairedSurrogate() =>
        Assert.Equal("Invalid JSON: " + NotUnicode, Failure(PolicySet.FromJson("\"\uD800\"")));

    [Fact]
    public void CedarSchemaFromJson_RawUnpairedSurrogate() =>
        Assert.Equal("Invalid JSON: " + NotUnicode, Failure(CedarSchema.FromJson("\"\uD800\"")));

    [Fact]
    public void EntityStoreFromJson_RawUnpairedSurrogate() =>
        Assert.Equal("Invalid JSON: " + NotUnicode, Failure(EntityStore.FromJson("\"\uD800\"")));

    [Fact]
    public void RequestContextFromJson_RawUnpairedSurrogate() =>
        Assert.Equal("Invalid JSON: " + NotUnicode, Failure(Request.ContextFromJson("\"\uD800\"")));

    // InvalidOperationException "Cannot read incomplete UTF-16 JSON text as string with missing low surrogate."
    // from JsonProperty.NameEquals (JsonValueReader.ReadEntity).
    [Fact]
    public void EntityStoreFromJson_EntityKeyWithEscapedUnpairedSurrogate() =>
        Assert.Equal("entities[0]: " + NotUnicode, Failure(EntityStore.FromJson($"[{{\"{Lone}\":1}}]")));

    // ... from JsonValueReader.AllKnownUnique.
    [Fact]
    public void RequestContextFromJson_NestedKeyWithEscapedUnpairedSurrogate() =>
        Assert.Equal("context, attribute \"k\": " + NotUnicode, Failure(Request.ContextFromJson($"{{\"k\":{{\"{Lone}\":1}}}}")));

    // ... from JsonSchemaReader.SlotOf.
    [Fact]
    public void CedarSchemaFromJson_NamespaceKeyWithEscapedUnpairedSurrogate() =>
        Assert.Equal("$.\"\": " + NotUnicode, Failure(CedarSchema.FromJson($"{{\"\":{{\"entity{Lone}Types\":{{}}}}}}")));

    // ... from the lookup of "enum" in JsonSchemaReader.EntityType.
    [Fact]
    public void CedarSchemaFromJson_EntityTypeKeyWithEscapedUnpairedSurrogate() =>
        Assert.Equal("$.\"\".entityTypes.E: " + NotUnicode, Failure(CedarSchema.FromJson($"{{\"\":{{\"entityTypes\":{{\"E\":{{\"{Lone}\":1}}}},\"actions\":{{}}}}}}")));

    // ... from the lookup of a required key in JsonSchemaReader.Require.
    [Fact]
    public void CedarSchemaFromJson_TypeKeyWithEscapedUnpairedSurrogate() =>
        Assert.Equal("$.\"\".commonTypes.T: " + NotUnicode, Failure(CedarSchema.FromJson($"{{\"\":{{\"commonTypes\":{{\"T\":{{\"{Lone}\":1}}}},\"entityTypes\":{{}},\"actions\":{{}}}}}}")));
}
