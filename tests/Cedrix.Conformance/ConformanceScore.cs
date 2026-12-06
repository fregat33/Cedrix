using System.Text;

namespace Cedrix.Conformance;

public static class ConformanceScore
{
    public static bool DecisionMatches(string expected, string? actual) =>
        actual is not null && expected == actual;

    public static bool ReasonMatches(IEnumerable<string> expected, IEnumerable<string>? actual) =>
        actual is not null && expected.ToHashSet(StringComparer.Ordinal).SetEquals(actual);

    public static bool ErrorsMatches(IEnumerable<string> expected, IEnumerable<string>? actual) =>
        actual is not null && expected.ToHashSet(StringComparer.Ordinal).SetEquals(actual);

    public static bool ValidationMatches(bool shouldValidate, bool? actual) =>
        actual is not null && actual == shouldValidate;
}

public sealed record Counter(int Passed, int Total);

public sealed record SuiteScore(
    int Tests, int Requests, Counter Parse, Counter Decision, Counter Reason, Counter Errors, Counter Validation);

public sealed record Measurement(
    SuiteScore Corpus,
    SuiteScore Handwritten,
    IReadOnlyList<string> PassingAuthorization,
    IReadOnlyList<string> PassingValidation)
{
    public static Measurement Measure(IReadOnlyList<ConformanceTest> all)
    {
        var auth = new List<string>();
        var validation = new List<string>();
        SuiteScore Suite(string suite)
        {
            int tests = 0, requests = 0, parse = 0, dec = 0, rea = 0, err = 0, val = 0;
            foreach (var t in all.Where(t => t.Suite == suite))
            {
                tests++;
                var parsed = EngineAdapter.ParsePolicies(t) == true;
                if (parsed) parse++;
                var allPass = parsed;
                foreach (var r in t.Requests)
                {
                    requests++;
                    var resp = EngineAdapter.Authorize(t, r);
                    var d = ConformanceScore.DecisionMatches(r.Decision, resp?.Decision);
                    var re = ConformanceScore.ReasonMatches(r.Reason, resp?.Reason);
                    var e = ConformanceScore.ErrorsMatches(r.Errors, resp?.Errors);
                    if (d) dec++;
                    if (re) rea++;
                    if (e) err++;
                    allPass &= d && re && e;
                }
                if (allPass) auth.Add(suite + "/" + t.Id);
                if (ConformanceScore.ValidationMatches(t.ShouldValidate, EngineAdapter.Validate(t)))
                {
                    val++;
                    validation.Add(suite + "/" + t.Id);
                }
            }
            return new SuiteScore(tests, requests, new(parse, tests), new(dec, requests), new(rea, requests),
                new(err, requests), new(val, tests));
        }

        var corpus = Suite("corpus");
        var hand = Suite("handwritten");
        auth.Sort(StringComparer.Ordinal);
        validation.Sort(StringComparer.Ordinal);
        return new Measurement(corpus, hand, auth, validation);
    }

    public string ToJson()
    {
        var sb = new StringBuilder();
        sb.Append("{\n");
        Append(sb, "corpus", Corpus, false);
        Append(sb, "handwritten", Handwritten, true);
        sb.Append("}\n");
        return sb.ToString();
    }

    private static void Append(StringBuilder sb, string name, SuiteScore s, bool last)
    {
        sb.Append($"  \"{name}\": {{\n");
        sb.Append($"    \"tests\": {s.Tests},\n");
        sb.Append($"    \"requests\": {s.Requests},\n");
        sb.Append($"    \"parse\": {C(s.Parse)},\n");
        sb.Append($"    \"decision\": {C(s.Decision)},\n");
        sb.Append($"    \"reason\": {C(s.Reason)},\n");
        sb.Append($"    \"errors\": {C(s.Errors)},\n");
        sb.Append($"    \"validation\": {C(s.Validation)}\n");
        sb.Append(last ? "  }\n" : "  },\n");
    }

    private static string C(Counter c) => $"{{ \"passed\": {c.Passed}, \"total\": {c.Total} }}";

    public static string ListText(IReadOnlyList<string> lines) =>
        lines.Count == 0 ? "" : string.Join("\n", lines) + "\n";
}

public static class Ratchet
{
    public static IReadOnlyList<string> Check(IReadOnlyCollection<string> committed, IReadOnlyCollection<string> measured)
    {
        var set = measured.ToHashSet(StringComparer.Ordinal);
        return committed.Where(c => !set.Contains(c)).Order(StringComparer.Ordinal).ToList();
    }
}
