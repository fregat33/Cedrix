using System.Text;
using Xunit;

namespace Cedrix.Conformance;

/// <summary>Pins the complete result of Validator.Validate (policy id, kind, message, order) for every validated test.</summary>
public class ValidationResultsTests
{
    [Fact]
    public void ValidationResultsMatchCommittedFile()
    {
        var root = CorpusReader.FindRepositoryRoot();
        var path = Path.Combine(root, "tests", "conformance", "validation-results.txt");

        var validated = 0;
        var errorLines = 0;
        var warningLines = 0;
        var text = new StringBuilder();
        foreach (var test in CorpusReader.LoadAll(root))
        {
            // The same rule as EngineAdapter.Validate: both formats known, both parse.
            var schema = EngineAdapter.ReadSchema(test);
            var policies = test.PolicyFormat switch
            {
                "cedar" => PolicySet.Parse(test.PolicyText),
                "json" => PolicySet.FromJson(test.PolicyText),
                _ => null,
            };
            if (schema is null || policies is null || !policies.IsSuccess || !schema.IsSuccess)
            {
                continue;
            }
            var result = Validator.Validate(policies.Value!, schema.Value!);
            validated++;
            text.Append("# ").Append(Escape(test.Suite)).Append('/').Append(Escape(test.Id)).Append('\n');
            foreach (var e in result.Errors)
            {
                errorLines++;
                AppendLine(text, 'E', e);
            }
            foreach (var w in result.Warnings)
            {
                warningLines++;
                AppendLine(text, 'W', w);
            }
        }
        var actual = text.ToString();

        if (Environment.GetEnvironmentVariable("CEDRIX_UPDATE_CONFORMANCE") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, actual);
            return;
        }

        Assert.True(File.Exists(path), "Missing " + path + ". Run the test with CEDRIX_UPDATE_CONFORMANCE=1.");
        var expected = File.ReadAllText(path).Replace("\r\n", "\n");
        var expectedLines = expected.Split('\n');
        var actualLines = actual.Split('\n');
        var common = Math.Min(expectedLines.Length, actualLines.Length);
        for (var i = 0; i < common; i++)
        {
            Assert.True(expectedLines[i] == actualLines[i],
                $"Line {i + 1} differs.\nExpected: {expectedLines[i]}\nActual:   {actualLines[i]}\n"
                + $"Expected {expectedLines.Length} lines, actual {actualLines.Length} lines.");
        }
        Assert.True(expectedLines.Length == actualLines.Length,
            $"Line counts differ: expected {expectedLines.Length}, actual {actualLines.Length} (first {common} lines equal).");

        Assert.Equal(5509, validated);
        Assert.Equal(1336, errorLines);
        Assert.Equal(701, warningLines);
    }

    private static void AppendLine(StringBuilder sb, char tag, ValidationError e) =>
        sb.Append(tag).Append('\t').Append(Escape(e.PolicyId)).Append('\t').Append(Escape(e.Kind)).Append('\t')
            .Append(Escape(e.Message)).Append('\n');

    private static string Escape(string s)
    {
        var sb = new StringBuilder(s.Length);
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
            {
                sb.Append(c).Append(s[i + 1]);
                i++;
                continue;
            }
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '\t': sb.Append("\\t"); break;
                case '\r': sb.Append("\\r"); break;
                case '\n': sb.Append("\\n"); break;
                default:
                    if (char.IsControl(c) || char.IsSurrogate(c))
                    {
                        sb.Append("\\u").Append(((int)c).ToString("X4"));
                    }
                    else
                    {
                        sb.Append(c);
                    }
                    break;
            }
        }
        return sb.ToString();
    }
}
