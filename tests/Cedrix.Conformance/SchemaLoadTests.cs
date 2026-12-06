using Xunit;

namespace Cedrix.Conformance;

public class SchemaLoadTests
{
    [Fact]
    public void EverySchemaParses()
    {
        var tests = CorpusReader.LoadAll(CorpusReader.FindRepositoryRoot());
        var failures = new List<string>();
        var parsed = 0;
        var skipped = 0;
        foreach (var test in tests)
        {
            var result = EngineAdapter.ParseSchema(test);
            if (result is null)
            {
                skipped++;
            }
            else if (result == true)
            {
                parsed++;
            }
            else
            {
                var d = EngineAdapter.ReadSchema(test)!.Diagnostics[0];
                failures.Add($"{test.Suite}/{test.Id}: {d.Message} ({d.Line}:{d.Column})");
            }
        }

        Assert.True(failures.Count == 0,
            $"{failures.Count} schema(s) failed to parse. First five:\n" + string.Join("\n", failures.Take(5)));
        Assert.Equal(5485 + 24, parsed);
        Assert.Equal(0, skipped);
    }
}
