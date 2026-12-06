using Cedrix.Extensions;
using Cedrix.Model;
using Xunit;

namespace Cedrix.Tests;

/// <summary>Datetime and duration expressions through <see cref="Authorizer.IsAuthorized"/>.</summary>
public class DatetimeAuthorizerTests
{
    private const string DefaultEntities = """
        [
          {"uid": {"type": "User", "id": "a"}, "attrs": {"n": 1}, "parents": [{"__entity": {"type": "Group", "id": "m"}}], "tags": {"t": "v"}},
          {"uid": {"type": "Group", "id": "m"}, "attrs": {}, "parents": [{"__entity": {"type": "Group", "id": "g"}}]},
          {"uid": {"type": "Group", "id": "g"}, "attrs": {}, "parents": []},
          {"uid": {"type": "Doc", "id": "d"}, "attrs": {"a": {"b": 1}, "s": "abbc"}, "parents": []}
        ]
        """;

    public static TheoryData<string, ExtensionAuthorizerTests.Outcome> Rows => new()
    {
        // True.
        { """datetime("2024-10-15") == datetime("2024-10-15T00:00:00Z")""", ExtensionAuthorizerTests.Outcome.True },
        { """datetime("2024-10-15T11:38:02+0100") == datetime("2024-10-15T10:38:02Z")""", ExtensionAuthorizerTests.Outcome.True },
        { """datetime("2024-10-15T10:38:02.123Z").toTime() == duration("10h38m2s123ms")""", ExtensionAuthorizerTests.Outcome.True },
        { """datetime("2024-10-15T10:38:02Z").toDate() == datetime("2024-10-15")""", ExtensionAuthorizerTests.Outcome.True },
        { """datetime("1969-12-31T23:59:59Z").toDate() == datetime("1969-12-31")""", ExtensionAuthorizerTests.Outcome.True },
        { """datetime("1969-12-31T23:59:59Z").toTime() == duration("23h59m59s")""", ExtensionAuthorizerTests.Outcome.True },
        { """datetime("2024-10-15").offset(duration("1d")) == datetime("2024-10-16")""", ExtensionAuthorizerTests.Outcome.True },
        { """datetime("2024-10-16").durationSince(datetime("2024-10-15")) == duration("24h")""", ExtensionAuthorizerTests.Outcome.True },
        { """duration("1h30m").toMinutes() == 90""", ExtensionAuthorizerTests.Outcome.True },
        { """duration("100ms").toSeconds() == 0""", ExtensionAuthorizerTests.Outcome.True },
        { """duration("1d2h3m4s5ms").toMilliseconds() == 93784005""", ExtensionAuthorizerTests.Outcome.True },
        { """duration("-9223372036854775808ms").toMilliseconds() == -9223372036854775808""", ExtensionAuthorizerTests.Outcome.True },
        { """duration("-1d") < duration("0ms")""", ExtensionAuthorizerTests.Outcome.True },
        { """datetime("2024-01-01") <= datetime("2024-01-01")""", ExtensionAuthorizerTests.Outcome.True },
        { """datetime("2024-01-02") > datetime("2024-01-01")""", ExtensionAuthorizerTests.Outcome.True },
        { """duration("2h") >= duration("120m")""", ExtensionAuthorizerTests.Outcome.True },
        // False.
        { """datetime("2024-01-01") < datetime("2024-01-01")""", ExtensionAuthorizerTests.Outcome.False },
        { """duration("1s") == duration("1001ms")""", ExtensionAuthorizerTests.Outcome.False },
        // Error.
        { """datetime("2024-10-15Z") == datetime("2024-10-15")""", ExtensionAuthorizerTests.Outcome.Error },
        { """datetime("2024-10-15T10:38:02") == datetime("2024-10-15")""", ExtensionAuthorizerTests.Outcome.Error },
        { """datetime("2024-10-15T10:38Z") == datetime("2024-10-15")""", ExtensionAuthorizerTests.Outcome.Error },
        { """datetime("12024-10-15") == datetime("2024-10-15")""", ExtensionAuthorizerTests.Outcome.Error },
        { """datetime("2024-10-15T10:38:60Z") == datetime("2024-10-15")""", ExtensionAuthorizerTests.Outcome.Error },
        { """datetime("2024-10-15T10:38:02+01") == datetime("2024-10-15")""", ExtensionAuthorizerTests.Outcome.Error },
        { """datetime("2024-10-15T10:38:02+0160") == datetime("2024-10-15")""", ExtensionAuthorizerTests.Outcome.Error },
        { """duration("1d-1s") == duration("1d")""", ExtensionAuthorizerTests.Outcome.Error },
        { """duration("") == duration("1d")""", ExtensionAuthorizerTests.Outcome.Error },
        { """duration("-") == duration("1d")""", ExtensionAuthorizerTests.Outcome.Error },
        { """duration("1s1d") == duration("1d")""", ExtensionAuthorizerTests.Outcome.Error },
        { """duration("1d1d") == duration("1d")""", ExtensionAuthorizerTests.Outcome.Error },
        { """duration("d") == duration("1d")""", ExtensionAuthorizerTests.Outcome.Error },
        { """datetime("2024-01-01") < duration("1d")""", ExtensionAuthorizerTests.Outcome.Error },
        { """datetime("2024-01-01").offset(duration("9223372036854775807ms")) == datetime("2024-01-01")""", ExtensionAuthorizerTests.Outcome.Error },
        { """duration("1d").toDays(1) == 1""", ExtensionAuthorizerTests.Outcome.Error },
    };

    [Theory]
    [MemberData(nameof(Rows))]
    public void ExpressionGivesTheContractOutcome(string expression, ExtensionAuthorizerTests.Outcome outcome)
    {
        var policies = PolicySet.Parse($"permit(principal, action, resource) when {{ {expression} }};");
        Assert.True(policies.IsSuccess, string.Join("; ", policies.Diagnostics.Select(d => d.Message)));
        var entities = EntityStore.FromJson(DefaultEntities);
        Assert.True(entities.IsSuccess, string.Join("; ", entities.Diagnostics.Select(d => d.Message)));
        var request = new Request(
            new EntityUid("User", "a"), new EntityUid("Action", "r"), new EntityUid("Doc", "d"), RecordValue.Empty);

        var response = Authorizer.IsAuthorized(request, policies.Value!, entities.Value!);

        switch (outcome)
        {
            case ExtensionAuthorizerTests.Outcome.True:
                Assert.Equal(Decision.Allow, response.Decision);
                Assert.Equal(["policy0"], response.Reason);
                Assert.Empty(response.Errors);
                break;
            case ExtensionAuthorizerTests.Outcome.False:
                Assert.Equal(Decision.Deny, response.Decision);
                Assert.Empty(response.Reason);
                Assert.Empty(response.Errors);
                break;
            default:
                Assert.Equal(Decision.Deny, response.Decision);
                Assert.Empty(response.Reason);
                Assert.Equal(["policy0"], response.Errors);
                break;
        }
    }

    [Theory]
    [InlineData("1970-01-01", 0L)]
    [InlineData("2024-10-15", 1728950400000L)]
    [InlineData("2024-10-15T11:35:00.000+0100", 1728988500000L)]
    [InlineData("1969-12-31T23:59:59.999Z", -1L)]
    [InlineData("0000-01-01T00:00:00+2359", -62167305540000L)]
    [InlineData("9999-12-31T23:59:59-2359", 253402387139000L)]
    [InlineData("2024-02-29", 1709164800000L)]
    public void DatetimeParsesToMilliseconds(string text, long milliseconds) =>
        Assert.Equal(new DatetimeValue(milliseconds), DatetimeValue.Parse(text));

    [Theory]
    [InlineData("2024-02-30")]
    [InlineData("2023-02-29")]
    [InlineData("2024-13-01")]
    [InlineData("2024-00-01")]
    [InlineData("2024-01-00")]
    [InlineData("2024-01-01T24:00:00Z")]
    [InlineData("2024-01-01T00:00:00+2400")]
    [InlineData("2024-01-01T00:00:00.12Z")]
    [InlineData("2024-01-01T00:00:00Zx")]
    [InlineData("2024-1-01")]
    public void DatetimeRejects(string text) => Assert.Null(DatetimeValue.Parse(text));

    [Theory]
    [InlineData("2h30m", 9000000L)]
    [InlineData("-1d12h", -129600000L)]
    [InlineData("1h30m45s", 5445000L)]
    [InlineData("9223372036854775807ms", long.MaxValue)]
    [InlineData("0d", 0L)]
    public void DurationParsesToMilliseconds(string text, long milliseconds) =>
        Assert.Equal(new DurationValue(milliseconds), DurationValue.Parse(text));

    [Theory]
    [InlineData("9223372036854775808ms")]
    [InlineData("106751991167301d")]
    [InlineData("1h-")]
    [InlineData("--1d")]
    [InlineData("ms")]
    [InlineData("1x")]
    [InlineData("1ms1s")]
    public void DurationRejects(string text) => Assert.Null(DurationValue.Parse(text));
}
