using Xunit;
using Xunit.Abstractions;

namespace Cedrix.Conformance;

public class EntityFactoryParityTests(ITestOutputHelper output)
{
    [Fact]
    public void FromEntitiesDecidesEveryRequestAsFromJson()
    {
        var tests = CorpusReader.LoadAll(CorpusReader.FindRepositoryRoot());
        var failures = new List<string>();
        var stores = 0;
        var compared = 0;
        var undecided = 0;
        foreach (var test in tests)
        {
            if (test.EntitiesText.Length == 0 || EngineAdapter.BuildFromEntities(test) is not { } built)
            {
                continue;
            }
            if (!built.IsSuccess)
            {
                failures.Add($"{test.Suite}/{test.Id}: {built.Diagnostics[0].Message}");
                continue;
            }
            stores++;
            foreach (var request in test.Requests)
            {
                var (expected, actual) = EngineAdapter.AuthorizeBoth(test, request, built.Value!);
                if (expected is null && actual is null)
                {
                    undecided++;
                    continue;
                }
                compared++;
                if (expected is null || actual is null || expected.Decision != actual.Decision
                    || !expected.Reason.Order().SequenceEqual(actual.Reason.Order())
                    || !expected.Errors.Order().SequenceEqual(actual.Errors.Order()))
                {
                    failures.Add($"{test.Suite}/{test.Id} \"{request.Description}\": {expected?.Decision} != {actual?.Decision}");
                }
            }
        }

        output.WriteLine($"stores {stores}, compared requests {compared}, requests without a decision {undecided}");
        Assert.True(failures.Count == 0, $"{failures.Count} difference(s). First five:\n" + string.Join("\n", failures.Take(5)));
        Assert.True(compared > 0);
    }
}
