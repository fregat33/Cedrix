using Cedrix.Model;
using Xunit;

namespace Cedrix.Tests;

/// <summary>The <c>like</c> operator through <see cref="Authorizer.IsAuthorized"/> (spec/docs/_policies/syntax-operators.md).</summary>
public class LikeTests
{
    private static readonly string Long300 = new('x', 300);
    private static readonly string Long299 = new('x', 299);

    public static TheoryData<string, string, bool> Rows => new()
    {
        { "abc", "a*c", true },
        { "abd", "a*c", false },
        { "", "*", true },
        { "", "", true },
        { "a\U0001F600b", "a*b", true },
        { "a\U0001F600b", "a\U0001F600b", true },
        { "\U0001F600", "*\U0001F600*", true },
        { "a*", @"a\*", true },
        { "ab", @"a\*", false },
        { Long300, Long300, true },
        { Long300, Long299, false },
    };

    [Theory]
    [MemberData(nameof(Rows))]
    public void LikeGivesTheDocumentedDecision(string text, string pattern, bool allowed)
    {
        var policies = PolicySet.Parse(
            $"permit (principal, action, resource) when {{ context.s like \"{pattern}\" }};");
        Assert.True(policies.IsSuccess, string.Join("; ", policies.Diagnostics.Select(d => d.Message)));
        var context = Request.ContextFromJson("{\"s\": \"" + text + "\"}");
        Assert.True(context.IsSuccess, string.Join("; ", context.Diagnostics.Select(d => d.Message)));
        var request = new Request(
            new EntityUid("User", "a"), new EntityUid("Action", "r"), new EntityUid("Doc", "d"), context.Value!);

        var response = Authorizer.IsAuthorized(request, policies.Value!, EntityStore.FromJson("[]").Value!);

        Assert.Equal(allowed ? Decision.Allow : Decision.Deny, response.Decision);
        Assert.Empty(response.Errors);
    }
}
