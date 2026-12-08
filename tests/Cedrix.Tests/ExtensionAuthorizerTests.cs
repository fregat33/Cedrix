using Cedrix.Model;
using Xunit;

namespace Cedrix.Tests;

/// <summary>Decimal and IP expressions through <see cref="Authorizer.IsAuthorized"/>.</summary>
public class ExtensionAuthorizerTests
{
    private const string DefaultEntities = """
        [
          {"uid": {"type": "User", "id": "a"}, "attrs": {"n": 1}, "parents": [{"__entity": {"type": "Group", "id": "m"}}], "tags": {"t": "v"}},
          {"uid": {"type": "Group", "id": "m"}, "attrs": {}, "parents": [{"__entity": {"type": "Group", "id": "g"}}]},
          {"uid": {"type": "Group", "id": "g"}, "attrs": {}, "parents": []},
          {"uid": {"type": "Doc", "id": "d"}, "attrs": {"a": {"b": 1}, "s": "abbc"}, "parents": []}
        ]
        """;

    public enum Outcome
    {
        True,
        False,
        Error,
    }

    public static TheoryData<string, Outcome> Rows => new()
    {
        // Decimal: true.
        { """decimal("1.0") == decimal("1.00")""", Outcome.True },
        { """decimal("-0.5") == decimal("-0.50")""", Outcome.True },
        { """decimal("1.5").greaterThan(decimal("1.0"))""", Outcome.True },
        { """decimal("-1.0").lessThan(decimal("0.0"))""", Outcome.True },
        { """decimal("2.0").lessThanOrEqual(decimal("2.0"))""", Outcome.True },
        { """decimal("2.0").greaterThanOrEqual(decimal("2.0"))""", Outcome.True },
        { """decimal("922337203685477.5807").greaterThan(decimal("0.0"))""", Outcome.True },
        { """decimal("-922337203685477.5808").lessThan(decimal("0.0"))""", Outcome.True },
        { """decimal("00.000") == decimal("0.0")""", Outcome.True },
        // Decimal: error.
        { """decimal(".1") == decimal("0.1")""", Outcome.Error },
        { """decimal("1.") == decimal("1.0")""", Outcome.Error },
        { """decimal("1.0.") == decimal("1.0")""", Outcome.Error },
        { """decimal("1.a") == decimal("1.0")""", Outcome.Error },
        { """decimal("0.12345") == decimal("0.1")""", Outcome.Error },
        { """decimal("-.") == decimal("0.0")""", Outcome.Error },
        { """decimal("922337203685477.5808") == decimal("0.0")""", Outcome.Error },
        { """decimal(1) == decimal("1.0")""", Outcome.Error },
        { """decimal("1.0").lessThan(1)""", Outcome.Error },
        { """ip("1.2.3.4").lessThan(ip("1.2.3.4"))""", Outcome.Error },
        // IP: true.
        { """ip("1.2.3.4").isIpv4()""", Outcome.True },
        { """ip("::1").isIpv6()""", Outcome.True },
        { """ip("1.2.3.4") == ip("1.2.3.4/32")""", Outcome.True },
        { """ip("::1") == ip("::1/128")""", Outcome.True },
        { """ip("2001:DB8::1") == ip("2001:db8:0:0:0:0:0:1")""", Outcome.True },
        { """ip("127.0.0.1").isLoopback()""", Outcome.True },
        { """ip("::1").isLoopback()""", Outcome.True },
        { """ip("224.0.0.1").isMulticast()""", Outcome.True },
        { """ip("ff02::1").isMulticast()""", Outcome.True },
        { """ip("10.1.2.3").isInRange(ip("10.0.0.0/8"))""", Outcome.True },
        { """ip("1.2.3.4").isInRange(ip("0.0.0.0/0"))""", Outcome.True },
        { """ip("::1").isInRange(ip("::/0"))""", Outcome.True },
        { """ip("10.1.2.3").isInRange(ip("192.168.0.0/16"), ip("10.0.0.0/8"))""", Outcome.True },
        { """ip("10.1.2.3").isInRange(ip("192.168.0.0/16"), ip("172.16.0.0/12"))""", Outcome.False },
        { """ip("10.1.2.3").isInRange(ip("10.0.0.0/8"), 1)""", Outcome.Error },
        { """ip("1:2:3:4:5:6:7:8").isIpv6()""", Outcome.True },
        { """ip("::").isIpv6()""", Outcome.True },
        // IP: false.
        { """ip("192.168.0.1/24") == ip("192.168.0.8/24")""", Outcome.False },
        { """ip("10.0.0.0/8").isInRange(ip("10.1.0.0/16"))""", Outcome.False },
        { """ip("1.2.3.4").isInRange(ip("::/0"))""", Outcome.False },
        { """ip("1.2.3.4").isIpv6()""", Outcome.False },
        { """ip("128.0.0.1").isLoopback()""", Outcome.False },
        // IP: error.
        { """ip("01.2.3.4").isIpv4()""", Outcome.Error },
        { """ip("1.2.3.4/033").isIpv4()""", Outcome.Error },
        { """ip("1.2.3").isIpv4()""", Outcome.Error },
        { """ip("256.0.0.0").isIpv4()""", Outcome.Error },
        { """ip("1.2.3.4/33").isIpv4()""", Outcome.Error },
        { """ip("::ffff:1.2.3.4").isIpv6()""", Outcome.Error },
        { """ip("1::2::3").isIpv6()""", Outcome.Error },
        { """ip("1:2:3:4:5:6:7:8:9").isIpv6()""", Outcome.Error },
        { """ip("1:2:3:4:5:6:7::8").isIpv6()""", Outcome.Error },
        { """ip(" 1.2.3.4").isIpv4()""", Outcome.Error },
        { """ip("1.2.3.4").isInRange()""", Outcome.Error },
        { """ip("1.2.3.4").isInRange(1)""", Outcome.Error },
        // Unknown names stay errors; datetime is implemented (DatetimeAuthorizerTests).
        { """foo("1")""", Outcome.Error },
        { """datetime("2024-01-01") == datetime("2024-01-01")""", Outcome.True },
    };

    [Theory]
    [MemberData(nameof(Rows))]
    public void ExpressionGivesTheContractOutcome(string expression, Outcome outcome)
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
            case Outcome.True:
                Assert.Equal(Decision.Allow, response.Decision);
                Assert.Equal(["policy0"], response.Reason);
                Assert.Empty(response.Errors);
                break;
            case Outcome.False:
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

    [Fact]
    public void EntityAttributeExtensionValuesCompare()
    {
        var entities = EntityStore.FromJson("""
            [{"uid": {"type": "User", "id": "a"}, "parents": [],
              "attrs": {"ip": {"__extn": {"fn": "ip", "arg": "10.0.0.1"}}, "d": {"__extn": {"fn": "decimal", "arg": "1.5"}}}}]
            """);
        Assert.True(entities.IsSuccess, string.Join("; ", entities.Diagnostics.Select(d => d.Message)));
        var policies = PolicySet.Parse(
            """permit(principal, action, resource) when { principal.ip == ip("10.0.0.1") && principal.ip.isInRange(ip("10.0.0.0/24")) && principal.d.greaterThan(decimal("1.4999")) };""");
        Assert.True(policies.IsSuccess);
        var request = new Request(
            new EntityUid("User", "a"), new EntityUid("Action", "r"), new EntityUid("Doc", "d"), RecordValue.Empty);

        var response = Authorizer.IsAuthorized(request, policies.Value!, entities.Value!);

        Assert.Equal(Decision.Allow, response.Decision);
        Assert.Empty(response.Errors);
    }
}
