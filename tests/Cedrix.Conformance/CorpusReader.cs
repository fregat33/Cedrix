using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace Cedrix.Conformance;

public static class CorpusReader
{
    public static string FindRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Cedrix.slnx")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Cedrix.slnx not found above " + AppContext.BaseDirectory);
    }

    public static IReadOnlyList<ConformanceTest> LoadAll(string root) =>
        LoadCorpus(root).Concat(LoadHandwritten(root)).ToList();

    public static IReadOnlyList<ConformanceTest> LoadCorpus(string root)
    {
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        using (var file = File.OpenRead(Path.Combine(root, "tests", "corpus", "corpus-tests.tar.gz")))
        using (var gz = new GZipStream(file, CompressionMode.Decompress))
        using (var tar = new TarReader(gz))
        {
            TarEntry? entry;
            while ((entry = tar.GetNextEntry()) is not null)
            {
                if (entry.EntryType is TarEntryType.Directory || entry.DataStream is null)
                {
                    continue;
                }
                using var reader = new StreamReader(entry.DataStream, new UTF8Encoding(false));
                entries[entry.Name] = reader.ReadToEnd();
            }
        }

        var tests = new List<ConformanceTest>();
        foreach (var name in entries.Keys.Where(n => n.EndsWith(".json", StringComparison.Ordinal)
                     && !n.EndsWith(".entities.json", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            var id = Path.GetFileNameWithoutExtension(name);
            tests.Add(Build("corpus", id, entries[name], fileName =>
                entries.TryGetValue(fileName, out var text) ? text : null));
        }
        return tests;
    }

    public static IReadOnlyList<ConformanceTest> LoadHandwritten(string root)
    {
        var corpusDir = Path.Combine(root, "tests", "corpus");
        var testsDir = Path.Combine(corpusDir, "tests");
        var tests = new List<ConformanceTest>();
        foreach (var path in Directory.EnumerateFiles(testsDir, "*.json", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(path);
            using (var doc = JsonDocument.Parse(text))
            {
                if (doc.RootElement.ValueKind != JsonValueKind.Object
                    || !doc.RootElement.TryGetProperty("requests", out var r)
                    || r.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }
            }
            var rel = Path.GetRelativePath(testsDir, path).Replace('\\', '/');
            var id = rel[..^".json".Length];
            tests.Add(Build("handwritten", id, text, fileName =>
            {
                var full = Path.Combine(corpusDir, fileName);
                return File.Exists(full) ? File.ReadAllText(full) : null;
            }));
        }
        return tests.OrderBy(t => t.Id, StringComparer.Ordinal).ToList();
    }

    private static ConformanceTest Build(string suite, string id, string json, Func<string, string?> resolve)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        string File_(string property)
        {
            if (!root.TryGetProperty(property, out var p) || p.ValueKind != JsonValueKind.String)
            {
                return "";
            }
            var name = p.GetString()!;
            return resolve(name)
                ?? throw new FileNotFoundException($"Test '{suite}/{id}' names a missing file: {name}", name);
        }

        string Format(string property) =>
            root.TryGetProperty(property, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString()! : "cedar";

        var requests = new List<ConformanceRequest>();
        foreach (var r in root.GetProperty("requests").EnumerateArray())
        {
            requests.Add(new ConformanceRequest(
                r.TryGetProperty("description", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString()! : "",
                Ref(r, "principal"),
                Ref(r, "action"),
                Ref(r, "resource"),
                r.TryGetProperty("context", out var c) ? c.GetRawText() : "{}",
                !r.TryGetProperty("validateRequest", out var v) || v.ValueKind != JsonValueKind.False,
                r.TryGetProperty("decision", out var dec) ? dec.GetString()! : "",
                Strings(r, "reason"),
                Strings(r, "errors")));
        }

        return new ConformanceTest(
            suite,
            id,
            File_("policies"),
            Format("policyFormat"),
            File_("entities"),
            File_("schema"),
            Format("schemaFormat"),
            root.TryGetProperty("shouldValidate", out var sv) && sv.ValueKind == JsonValueKind.True,
            requests);
    }

    private static EntityRef? Ref(JsonElement request, string property)
    {
        if (!request.TryGetProperty(property, out var p) || p.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        return new EntityRef(p.GetProperty("type").GetString()!, p.GetProperty("id").GetString()!);
    }

    private static List<string> Strings(JsonElement request, string property)
    {
        var list = new List<string>();
        if (request.TryGetProperty(property, out var p) && p.ValueKind == JsonValueKind.Array)
        {
            foreach (var e in p.EnumerateArray())
            {
                list.Add(e.GetString()!);
            }
        }
        return list;
    }
}
