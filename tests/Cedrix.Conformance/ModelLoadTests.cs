using Xunit;

namespace Cedrix.Conformance;

public class ModelLoadTests
{
    [Fact]
    public void EveryEntitiesTextAndContextLoads()
    {
        var tests = CorpusReader.LoadAll(CorpusReader.FindRepositoryRoot());
        var failures = new List<string>();
        var entitiesChecked = 0;
        var contextsChecked = 0;
        foreach (var test in tests)
        {
            entitiesChecked++;
            if (EngineAdapter.LoadEntities(test) != true)
            {
                failures.Add($"{test.Suite}/{test.Id} entities: " + Describe(test.EntitiesText, () => Cedrix.EntityStore.FromJson(test.EntitiesText).Diagnostics));
            }
            foreach (var request in test.Requests)
            {
                contextsChecked++;
                if (EngineAdapter.LoadContext(request) != true)
                {
                    failures.Add($"{test.Suite}/{test.Id} context of \"{request.Description}\": "
                        + Describe(request.Context, () => Cedrix.Request.ContextFromJson(request.Context).Diagnostics));
                }
            }
        }

        Assert.True(failures.Count == 0,
            $"{failures.Count} input(s) failed to load. First five:\n" + string.Join("\n", failures.Take(5)));
        Assert.Equal(5485 + 24, entitiesChecked);
        Assert.Equal(43880 + 78, contextsChecked);
    }

    private static string Describe(string text, Func<IReadOnlyList<Diagnostic>> diagnostics) =>
        string.Join("; ", diagnostics().Select(d => $"{d.Message} ({d.Line}:{d.Column})"));
}
