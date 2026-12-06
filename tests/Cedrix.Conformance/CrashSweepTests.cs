using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Cedrix.Model;
using Xunit;
using Xunit.Abstractions;

namespace Cedrix.Conformance;

/// <summary>
/// A deterministic, bounded sweep: damaged inputs derived from corpus files go to every public text and JSON entry
/// point, and the test fails when any exception escapes or when a successful read does not survive a JSON round trip.
/// </summary>
public class CrashSweepTests
{
    private const int Seed = 20261206;

    // The tests of the corpus that feed the sweep. Chosen so that the whole sweep stays well under 20 s in Debug.
    private const int SampleSize = 1200;

    private const int SeededPositions = 4;

    /// <summary>Mutation ids ("&lt;kind&gt;|&lt;mutation&gt;") excluded from the sweep because their crash is deferred.</summary>
    private static readonly HashSet<string> DeferredCrashes = new(StringComparer.Ordinal);

    private static readonly string[] ReplacementPool =
    {
        "\"", "\\", "{", "}", "[", "]", "(", ")", ",", ":", ";", "@", "\0", "\uD800", "\uDC00", "￿", "\u0085",
        "é", "0", "-", ".", "e",
    };

    private static readonly string[] Numbers =
    {
        "9223372036854775807", "9223372036854775808", "-9223372036854775809", new string('7', 400), "1e400", "-0",
        "0x10",
    };

    private readonly ITestOutputHelper output;
    private readonly Random random = new(Seed);
    private readonly List<Crash> crashes = new();
    private readonly List<string> findings = new();
    private int inputs;
    private int calls;

    public CrashSweepTests(ITestOutputHelper output) => this.output = output;

    private sealed record Crash(string Entry, string Mutation, string Source, string Type, string Message, string Frame);

    private enum Kind { PolicyText, PolicyJson, SchemaText, SchemaJson, Entities, Context }

    [Fact]
    public void DamagedInputsNeverThrow()
    {
        var clock = Stopwatch.StartNew();
        var root = CorpusReader.FindRepositoryRoot();
        var tests = CorpusReader.LoadCorpus(root);
        var order = Enumerable.Range(0, tests.Count).ToList();
        for (var i = order.Count - 1; i > 0; i--)
        {
            var j = random.Next(i + 1);
            (order[i], order[j]) = (order[j], order[i]);
        }

        foreach (var index in order.Take(SampleSize))
        {
            SweepTest(tests[index]);
        }

        SweepGlobal();
        clock.Stop();

        var line = string.Format(CultureInfo.InvariantCulture,
            "crash sweep: {0} inputs, {1} calls, {2} exceptions, {3} findings, {4:F1} s",
            inputs, calls, crashes.Count, findings.Count, clock.Elapsed.TotalSeconds);
        output.WriteLine(line);

        var groups = crashes
            .GroupBy(c => (c.Entry, c.Type, c.Frame))
            .Select(g =>
            {
                var first = g.First();
                return $"{g.Key.Entry} | {g.Key.Type} | {g.Key.Frame} | {g.Count()}x | first: {first.Mutation} in {first.Source}: "
                    + $"{first.Message}";
            })
            .Concat(findings.Take(10))
            .ToList();
        Assert.True(crashes.Count == 0 && findings.Count == 0, line + "\n" + string.Join("\n", groups));
    }

    private void SweepTest(ConformanceTest test)
    {
        var id = $"{test.Suite}/{test.Id}";
        CedarSchema? schema = null;
        string? schemaJson = null;
        string? schemaText = null;
        if (test.SchemaText.Length > 0)
        {
            Result<CedarSchema>? read = test.SchemaFormat switch
            {
                "cedar" => Quiet(() => CedarSchema.Parse(test.SchemaText)),
                "json" => Quiet(() => CedarSchema.FromJson(test.SchemaText)),
                _ => null,
            };
            if (read is { IsSuccess: true })
            {
                schema = read.Value;
            }
            if (test.SchemaFormat == "cedar")
            {
                schemaText = test.SchemaText;
                schemaJson = schema is null ? null : Quiet(() => schema.ToJson());
            }
            else if (test.SchemaFormat == "json")
            {
                schemaJson = test.SchemaText;
            }
        }

        string? policyText = null;
        string? policyJson = null;
        if (test.PolicyText.Length > 0)
        {
            if (test.PolicyFormat == "cedar")
            {
                policyText = test.PolicyText;
                var parsed = Quiet(() => PolicySet.Parse(test.PolicyText));
                if (parsed is { IsSuccess: true })
                {
                    try
                    {
                        policyJson = parsed.Value!.ToJson();
                    }
                    catch (NotSupportedException)
                    {
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            else if (test.PolicyFormat == "json")
            {
                policyJson = test.PolicyText;
            }
        }

        Sweep(Kind.PolicyText, policyText, id, schema, null);
        Sweep(Kind.PolicyJson, policyJson, id, schema, null);
        Sweep(Kind.SchemaText, schemaText, id, schema, null);
        Sweep(Kind.SchemaJson, schemaJson, id, schema, null);
        Sweep(Kind.Entities, test.EntitiesText.Length > 0 ? test.EntitiesText : null, id, schema, null);
        foreach (var request in test.Requests.Take(2))
        {
            var action = request.Action is null ? (EntityUid?)null : new EntityUid(request.Action.Type, request.Action.Id);
            Sweep(Kind.Context, request.Context, id, schema, action);
        }
    }

    private static T? Quiet<T>(Func<T> f)
    {
        try
        {
            return f();
        }
        catch (Exception)
        {
            return default;
        }
    }

    private void SweepGlobal()
    {
        const string id = "synthetic";
        foreach (var depth in new[] { 1_000, 100_000 })
        {
            foreach (var (name, text) in DeepPolicies(depth))
            {
                Run(Kind.PolicyText, "deep-" + name + "-" + depth, text, id, null, null);
            }
            foreach (var (name, text) in DeepJson(depth))
            {
                foreach (var kind in new[] { Kind.PolicyJson, Kind.SchemaJson, Kind.Entities, Kind.Context })
                {
                    Run(kind, "deep-" + name + "-" + depth, text, id, null, null);
                }
            }
            foreach (var (name, text) in DeepSchemaText(depth))
            {
                Run(Kind.SchemaText, "deep-" + name + "-" + depth, text, id, null, null);
            }
            foreach (var (name, text) in DeepSchemaJson(depth))
            {
                Run(Kind.SchemaJson, "deep-" + name + "-" + depth, text, id, null, null);
            }
        }

        foreach (var function in new[] { "decimal", "ip", "datetime", "duration" })
        {
            foreach (var number in Numbers)
            {
                var text = $"permit(principal, action, resource) when {{ {function}(\"{number}\") == {function}(\"{number}\") }};\n"
                    + $"permit(principal, action, resource) when {{ {function}({number}) == {function}({number}) }};";
                Run(Kind.PolicyText, "ext-" + function + "-" + number.Length, text, id, null, null);
            }
        }
    }

    private static string Repeat(string unit, int count) => new StringBuilder(unit.Length * count).Insert(0, unit, count).ToString();

    private static string Rule(string expression) => $"permit(principal, action, resource) when {{ {expression} }};";

    private static IEnumerable<(string, string)> DeepPolicies(int d)
    {
        yield return ("paren", Rule(Repeat("(", d) + "true" + Repeat(")", d)));
        yield return ("bracket", Rule(Repeat("[", d) + Repeat("]", d)));
        yield return ("not", Rule(Repeat("!", d) + "true"));
        yield return ("neg", Rule(Repeat("-", d) + "1"));
        yield return ("if", Rule(Repeat("if true then ", d) + "true" + Repeat(" else true", d)));
        yield return ("record", Rule(Repeat("{\"a\": ", d) + "true" + Repeat("}", d)));
        yield return ("member", Rule("context" + Repeat(".a", d)));
        yield return ("or", Rule("true" + Repeat(" || true", d)));
        yield return ("clauses", "permit(principal, action, resource)" + Repeat(" when { true }", d) + ";");
    }

    private static IEnumerable<(string, string)> DeepJson(int d)
    {
        yield return ("array", Repeat("[", d) + Repeat("]", d));
        yield return ("object", Repeat("{\"a\":", d) + "1" + Repeat("}", d));
    }

    private static IEnumerable<(string, string)> DeepSchemaText(int d)
    {
        yield return ("set", "entity E { a: " + Repeat("Set<", d) + "String" + Repeat(">", d) + " };");
        yield return ("record", "entity E { a: " + Repeat("{ a: ", d) + "String" + Repeat(" }", d) + " };");
    }

    private static IEnumerable<(string, string)> DeepSchemaJson(int d)
    {
        const string Head = "{\"\":{\"entityTypes\":{\"E\":{\"shape\":";
        const string Tail = "}},\"actions\":{}}}";
        yield return ("set", Head + Repeat("{\"type\":\"Set\",\"element\":", d) + "{\"type\":\"String\"}" + Repeat("}", d) + Tail);
        yield return ("record",
            Head + Repeat("{\"type\":\"Record\",\"attributes\":{\"a\":", d) + "{\"type\":\"String\"}" + Repeat("}}", d) + Tail);
    }

    private void Sweep(Kind kind, string? source, string id, CedarSchema? schema, EntityUid? action)
    {
        if (source is null)
        {
            return;
        }
        foreach (var (name, text) in Mutations(kind, source))
        {
            Run(kind, name, text, id, schema, action);
        }
    }

    private IEnumerable<(string, string)> Mutations(Kind kind, string s)
    {
        yield return ("empty", "");
        yield return ("whitespace", " \t\r\n ");
        yield return ("bom", "﻿" + s);
        if (s.Length == 0)
        {
            yield break;
        }

        yield return ("truncate-1", s[..1]);
        yield return ("truncate-minus-1", s[..^1]);
        for (var i = 0; i < SeededPositions; i++)
        {
            yield return ("truncate", s[..random.Next(s.Length)]);
        }

        for (var i = 0; i < SeededPositions * 2; i++)
        {
            var at = random.Next(s.Length);
            var c = ReplacementPool[random.Next(ReplacementPool.Length)];
            yield return ("replace", s[..at] + c + s[(at + 1)..]);
        }

        for (var i = 0; i < 2; i++)
        {
            var at = random.Next(s.Length + 1);
            foreach (var (name, lone) in new[]
                     {
                         ("insert-high", "\uD800"), ("insert-low", "\uDC00"),
                         ("insert-high-escaped", "\\uD800"), ("insert-low-escaped", "\\uDC00"),
                     })
            {
                yield return (name, s[..at] + lone + s[at..]);
            }
        }

        var digits = Regex.Matches(s, "[0-9]+");
        if (digits.Count > 0)
        {
            var m = digits[random.Next(digits.Count)];
            foreach (var n in Numbers)
            {
                yield return ("number", s[..m.Index] + n + s[(m.Index + m.Length)..]);
            }
        }
    }

    private void Run(Kind kind, string mutation, string text, string source, CedarSchema? schema, EntityUid? action)
    {
        if (DeferredCrashes.Contains(kind + "|" + mutation))
        {
            return;
        }
        inputs++;
        string Where(string entry) => entry;
        switch (kind)
        {
            case Kind.PolicyText:
                RoundTripPolicy(Where("PolicySet.Parse"), mutation, source, Call("PolicySet.Parse", mutation, source, () => PolicySet.Parse(text)));
                break;
            case Kind.PolicyJson:
                RoundTripPolicy(Where("PolicySet.FromJson"), mutation, source, Call("PolicySet.FromJson", mutation, source, () => PolicySet.FromJson(text)));
                break;
            case Kind.SchemaText:
                RoundTripSchema("CedarSchema.Parse", mutation, source, Call("CedarSchema.Parse", mutation, source, () => CedarSchema.Parse(text)));
                break;
            case Kind.SchemaJson:
                RoundTripSchema("CedarSchema.FromJson", mutation, source, Call("CedarSchema.FromJson", mutation, source, () => CedarSchema.FromJson(text)));
                break;
            case Kind.Entities:
                Call("EntityStore.FromJson", mutation, source, () => EntityStore.FromJson(text));
                if (schema is not null)
                {
                    Call("EntityStore.FromJson(schema)", mutation, source, () => EntityStore.FromJson(text, schema));
                }
                break;
            case Kind.Context:
                Call("Request.ContextFromJson", mutation, source, () => Request.ContextFromJson(text));
                if (schema is not null && action is { } a)
                {
                    Call("Request.ContextFromJson(schema)", mutation, source, () => Request.ContextFromJson(text, schema, a));
                }
                break;
        }
    }

    private void RoundTripPolicy(string entry, string mutation, string source, Result<PolicySet>? read)
    {
        if (read is not { IsSuccess: true })
        {
            return;
        }
        string json;
        try
        {
            calls++;
            json = read.Value!.ToJson();
        }
        catch (NotSupportedException)
        {
            return;
        }
        catch (Exception e)
        {
            Record(entry + " -> PolicySet.ToJson", mutation, source, e);
            return;
        }
        var back = Call("PolicySet.FromJson", mutation, source, () => PolicySet.FromJson(json));
        if (back is { IsSuccess: false })
        {
            findings.Add($"{entry} -> ToJson -> PolicySet.FromJson rejects its own output ({mutation} in {source}): "
                + (back.Diagnostics.Count > 0 ? back.Diagnostics[0].Message : "failed Result without diagnostics"));
        }
    }

    private void RoundTripSchema(string entry, string mutation, string source, Result<CedarSchema>? read)
    {
        if (read is not { IsSuccess: true })
        {
            return;
        }
        string json;
        try
        {
            calls++;
            json = read.Value!.ToJson();
        }
        catch (Exception e)
        {
            Record(entry + " -> CedarSchema.ToJson", mutation, source, e);
            return;
        }
        var back = Call("CedarSchema.FromJson", mutation, source, () => CedarSchema.FromJson(json));
        if (back is { IsSuccess: false })
        {
            findings.Add($"{entry} -> ToJson -> CedarSchema.FromJson rejects its own output ({mutation} in {source}): "
                + (back.Diagnostics.Count > 0 ? back.Diagnostics[0].Message : "failed Result without diagnostics"));
        }
    }

    private Result<T>? Call<T>(string entry, string mutation, string source, Func<Result<T>> f)
    {
        calls++;
        try
        {
            return f();
        }
        catch (Exception e)
        {
            Record(entry, mutation, source, e);
            return null;
        }
    }

    private void Record(string entry, string mutation, string source, Exception e)
    {
        var frame = new StackTrace(e, false).GetFrames()
            .Select(f => f.GetMethod())
            .Where(m => m?.DeclaringType?.FullName is { } n && n.StartsWith("Cedrix", StringComparison.Ordinal)
                && !n.StartsWith("Cedrix.Conformance", StringComparison.Ordinal))
            .Select(m => $"{m!.DeclaringType!.FullName}.{m.Name}")
            .FirstOrDefault() ?? "(none)";
        var message = e.Message.Length > 200 ? e.Message[..200] : e.Message;
        crashes.Add(new Crash(entry, mutation, source, e.GetType().Name, message, frame));
    }
}
