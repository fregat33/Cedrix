using Cedrix.Syntax;
using Xunit;
using Xunit.Abstractions;

namespace Cedrix.Conformance;

public class PolicyJsonRoundTripTests
{
    private readonly ITestOutputHelper output;

    public PolicyJsonRoundTripTests(ITestOutputHelper output) => this.output = output;

    [Fact]
    public void EveryTextPolicyRoundTripsThroughJson()
    {
        var tests = CorpusReader.LoadAll(CorpusReader.FindRepositoryRoot())
            .Where(t => t.PolicyFormat == "cedar").ToList();
        var files = 0;
        var policies = 0;
        var roundTripped = 0;
        var failures = new List<string>();
        foreach (var test in tests)
        {
            var parsed = PolicySet.Parse(test.PolicyText);
            if (!parsed.IsSuccess)
            {
                failures.Add($"{test.Suite}/{test.Id}: the text does not parse: {parsed.Diagnostics[0].Message}");
                continue;
            }
            files++;
            var original = parsed.Value!.Policies;
            policies += original.Count;
            var file = $"{test.Suite}/{test.Id}";
            string json;
            try
            {
                json = parsed.Value!.ToJson();
            }
            catch (NotSupportedException e)
            {
                failures.Add($"{file}: no JSON form: {e.Message}");
                continue;
            }
            var read = PolicySet.FromJson(json);
            if (!read.IsSuccess)
            {
                failures.Add($"{file}: FromJson failed: {read.Diagnostics[0].Message}");
                continue;
            }
            var backs = read.Value!.Policies;
            if (backs.Count != original.Count)
            {
                failures.Add($"{file}: {original.Count} policies written, {backs.Count} read back");
                continue;
            }
            for (var i = 0; i < original.Count; i++)
            {
                var policy = original[i];
                var back = backs[i];
                var where = $"{file} {policy.Id}";
                if (back.Id != policy.Id
                    || !back.Annotations.SequenceEqual(policy.Annotations)
                    || SyntaxPrinter.Print(back) != SyntaxPrinter.Print(policy))
                {
                    failures.Add($"{where}: differs: {SyntaxPrinter.Print(policy)} vs {SyntaxPrinter.Print(back)}");
                    continue;
                }
                roundTripped++;
            }
        }

        var summary = $"policy round trip: {roundTripped} of {policies} policies in {files} files";
        output.WriteLine(summary);
        Assert.True(failures.Count == 0,
            summary + $"\n{failures.Count} policies failed. First five:\n" + string.Join("\n", failures.Take(5)));
        // 5,485 corpus tests and 23 hand-written tests with text policies; the corpus has no policy that calls an
        // unknown name in method form, so no policy is excepted.
        Assert.Equal(5485 + 23, files);
        Assert.Equal(5516, policies);
        Assert.Equal(policies, roundTripped);
    }

    [Fact]
    public void TheJsonAndTheTextFormOfPolicies2aPrintTheSame()
    {
        var directory = Path.Combine(CorpusReader.FindRepositoryRoot(), "tests", "corpus", "tests", "example_use_cases");
        var fromJson = PolicySet.FromJson(File.ReadAllText(Path.Combine(directory, "policies_2a.cedar.json")));
        var fromText = PolicySet.Parse(File.ReadAllText(Path.Combine(directory, "policies_2a.cedar")));
        Assert.True(fromJson.IsSuccess, fromJson.IsSuccess ? "" : fromJson.Diagnostics[0].Message);
        Assert.True(fromText.IsSuccess);
        var json = Assert.Single(fromJson.Value!.Policies);
        var text = Assert.Single(fromText.Value!.Policies);
        Assert.Equal("policy0", json.Id);
        Assert.Equal("policy0", text.Id);
        Assert.Equal(SyntaxPrinter.Print(text), SyntaxPrinter.Print(json));
        Assert.Equal(text.Annotations, json.Annotations);
    }
}
