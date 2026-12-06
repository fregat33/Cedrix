using Xunit;

namespace Cedrix.Conformance;

public class ConformanceGate
{
    [Fact]
    public void MeasuredResultMatchesCommittedFiles()
    {
        var root = CorpusReader.FindRepositoryRoot();
        var jsonPath = Path.Combine(root, "conformance.json");
        var authPath = Path.Combine(root, "tests", "conformance", "passing-authorization.txt");
        var valPath = Path.Combine(root, "tests", "conformance", "passing-validation.txt");

        var m = Measurement.Measure(CorpusReader.LoadAll(root));
        var json = m.ToJson();
        var authText = Measurement.ListText(m.PassingAuthorization);
        var valText = Measurement.ListText(m.PassingValidation);

        var regressions = Ratchet.Check(Lines(authPath), m.PassingAuthorization).Concat(
            Ratchet.Check(Lines(valPath), m.PassingValidation)).ToList();
        Assert.True(regressions.Count == 0,
            $"{regressions.Count} test(s) passed before and no longer pass: " + string.Join(", ", regressions.Take(20)));

        if (Environment.GetEnvironmentVariable("CEDRIX_UPDATE_CONFORMANCE") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(authPath)!);
            File.WriteAllText(jsonPath, json);
            File.WriteAllText(authPath, authText);
            File.WriteAllText(valPath, valText);
            return;
        }

        var differs = new List<string>();
        if (Read(jsonPath) != json) differs.Add("conformance.json");
        if (Read(authPath) != authText) differs.Add("tests/conformance/passing-authorization.txt");
        if (Read(valPath) != valText) differs.Add("tests/conformance/passing-validation.txt");
        Assert.True(differs.Count == 0,
            "Committed files differ from the measured result: " + string.Join(", ", differs)
            + ". Run the test command with CEDRIX_UPDATE_CONFORMANCE=1 and commit the three files.");
    }

    private static string? Read(string path) => File.Exists(path) ? File.ReadAllText(path) : null;

    private static List<string> Lines(string path) =>
        (Read(path) ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
}
