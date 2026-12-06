using System.Text.RegularExpressions;
using Xunit;
using Xunit.Abstractions;

namespace Cedrix.Conformance;

/// <summary>
/// Lists the corpus tests that fail, split by extension use (Cedrix choice). It reaches the library only
/// through <see cref="EngineAdapter"/>.
/// </summary>
public class MissReport
{
    private static readonly Regex ExtensionCall = new(
        @"\b(decimal|ip|datetime|duration)\s*\(|\.(lessThan|lessThanOrEqual|greaterThan|greaterThanOrEqual|isIpv4|isIpv6|isLoopback|isMulticast|isInRange|offset|durationSince|toDate|toTime|toMilliseconds|toSeconds|toMinutes|toHours|toDays)\s*\(",
        RegexOptions.CultureInvariant);

    /// <summary>Cedrix choice: the datetime subset, by policy text.</summary>
    private static readonly Regex DatetimeCall = new(
        @"\b(datetime|duration)\s*\(|\.(offset|durationSince|toDate|toTime|toMilliseconds|toSeconds|toMinutes|toHours|toDays)\s*\(",
        RegexOptions.CultureInvariant);

    /// <summary>Cedrix choice: the datetime subset, by entities or context text.</summary>
    private static readonly Regex DatetimeExtn = new(
        @"""fn""\s*:\s*""(datetime|duration)""",
        RegexOptions.CultureInvariant);

    private readonly ITestOutputHelper _output;

    public MissReport(ITestOutputHelper output) => _output = output;

    public static bool UsesExtension(ConformanceTest test) =>
        ExtensionCall.IsMatch(test.PolicyText)
        || test.EntitiesText.Contains("__extn", StringComparison.Ordinal)
        || test.Requests.Any(r => r.Context.Contains("__extn", StringComparison.Ordinal));

    /// <summary>Cedrix choice: an extension test that uses datetime or duration.</summary>
    public static bool UsesDatetime(ConformanceTest test) =>
        UsesExtension(test)
        && (DatetimeCall.IsMatch(test.PolicyText)
            || DatetimeExtn.IsMatch(test.EntitiesText)
            || test.Requests.Any(r => DatetimeExtn.IsMatch(r.Context)));

    [Fact]
    public void ListMisses()
    {
        var corpus = CorpusReader.LoadCorpus(CorpusReader.FindRepositoryRoot());
        var plain = corpus.Where(t => !UsesExtension(t)).ToList();
        var extension = corpus.Where(UsesExtension).ToList();
        var datetime = extension.Where(UsesDatetime).ToList();
        var decimalIp = extension.Where(t => !UsesDatetime(t)).ToList();

        var plainMisses = new List<string>();
        var decimalIpMisses = new List<string>();
        var plainPassed = Count(plain, plainMisses);
        var extensionPassed = Count(extension, null);
        var decimalIpPassed = Count(decimalIp, decimalIpMisses);
        var datetimePassed = Count(datetime, null);

        _output.WriteLine($"no-extension subset: {plainPassed} of {plain.Count} tests");
        _output.WriteLine($"extension subset: {extensionPassed} of {extension.Count} tests");
        _output.WriteLine($"decimal-ip subset: {decimalIpPassed} of {decimalIp.Count} tests");
        _output.WriteLine($"datetime subset: {datetimePassed} of {datetime.Count} tests");
        // Cedrix choice: the misses of the decimal-ip subset come first, all of them.
        foreach (var line in decimalIpMisses.Concat(plainMisses).Take(Math.Max(50, decimalIpMisses.Count)))
        {
            _output.WriteLine(line);
        }

        Assert.Equal(3719, plain.Count);
        Assert.Equal(905, decimalIp.Count);
        Assert.Equal(861, datetime.Count);
    }

    private static int Count(IReadOnlyList<ConformanceTest> tests, List<string>? misses)
    {
        var passed = 0;
        foreach (var test in tests)
        {
            var allPass = EngineAdapter.ParsePolicies(test) == true;
            string? firstMiss = allPass ? null : $"{test.Id} policies do not parse";
            for (var i = 0; i < test.Requests.Count; i++)
            {
                var r = test.Requests[i];
                var resp = EngineAdapter.Authorize(test, r);
                var ok = ConformanceScore.DecisionMatches(r.Decision, resp?.Decision)
                    && ConformanceScore.ReasonMatches(r.Reason, resp?.Reason)
                    && ConformanceScore.ErrorsMatches(r.Errors, resp?.Errors);
                if (!ok)
                {
                    allPass = false;
                    firstMiss ??= $"{test.Id} request {i}: expected {r.Decision} [{Join(r.Reason)}] errors [{Join(r.Errors)}],"
                        + (resp is null
                            ? " actual null"
                            : $" actual {resp.Decision} [{Join(resp.Reason)}] errors [{Join(resp.Errors)}]");
                }
            }
            if (allPass)
            {
                passed++;
            }
            else if (firstMiss is not null)
            {
                misses?.Add(firstMiss);
            }
        }
        return passed;
    }

    private static string Join(IEnumerable<string> ids) => string.Join(", ", ids.Order(StringComparer.Ordinal));
}
