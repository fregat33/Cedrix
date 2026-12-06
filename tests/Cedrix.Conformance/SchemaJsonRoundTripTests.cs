using Xunit;
using Xunit.Abstractions;

namespace Cedrix.Conformance;

public class SchemaJsonRoundTripTests
{
    private readonly ITestOutputHelper output;

    public SchemaJsonRoundTripTests(ITestOutputHelper output) => this.output = output;

    [Fact]
    public void EveryTextSchemaRoundTripsThroughJson()
    {
        var tests = CorpusReader.LoadAll(CorpusReader.FindRepositoryRoot())
            .Where(t => t.SchemaFormat == "cedar").ToList();
        var schemas = 0;
        var roundTripped = 0;
        var failures = new List<string>();
        foreach (var test in tests)
        {
            var parsed = CedarSchema.Parse(test.SchemaText);
            if (!parsed.IsSuccess)
            {
                failures.Add($"{test.Suite}/{test.Id}: the text does not parse: {parsed.Diagnostics[0].Message}");
                continue;
            }
            schemas++;
            var where = $"{test.Suite}/{test.Id}";
            var json = parsed.Value!.ToJson();
            var read = CedarSchema.FromJson(json);
            if (!read.IsSuccess)
            {
                failures.Add($"{where}: FromJson failed: {read.Diagnostics[0].Message}");
                continue;
            }
            var differences = SchemaEquality.Differences(parsed.Value!, read.Value!);
            if (differences.Count > 0)
            {
                failures.Add($"{where}: differs: {differences[0]}");
                continue;
            }
            roundTripped++;
        }

        var summary = $"schema round trip: {roundTripped} of {schemas} schemas";
        output.WriteLine(summary);
        Assert.True(failures.Count == 0,
            summary + $"\n{failures.Count} schemas failed. First five:\n" + string.Join("\n", failures.Take(5)));
        // 5,485 corpus tests and 23 hand-written tests have a text schema.
        Assert.Equal(5485 + 23, schemas);
        Assert.Equal(schemas, roundTripped);
    }

    [Fact]
    public void TheJsonAndTheTextFormOfSchema2aAreEqual()
    {
        var root = CorpusReader.FindRepositoryRoot();
        var fromJson = CedarSchema.FromJson(File.ReadAllText(
            Path.Combine(root, "tests", "corpus", "tests", "example_use_cases", "schema_2a.json")));
        var fromText = CedarSchema.Parse(File.ReadAllText(
            Path.Combine(root, "tests", "corpus", "sample-data", "sandbox_a", "schema.cedarschema")));
        Assert.True(fromJson.IsSuccess, fromJson.IsSuccess ? "" : fromJson.Diagnostics[0].Message);
        Assert.True(fromText.IsSuccess);
        Assert.Equal(8, fromJson.Value!.EntityTypes.Count);
        Assert.Equal(7, fromJson.Value!.Actions.Count);
        Assert.Equal(new List<string>(), SchemaEquality.Differences(fromText.Value!, fromJson.Value!));
    }
}
