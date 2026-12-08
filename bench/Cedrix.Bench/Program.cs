using System.Diagnostics;
using System.Globalization;
using Cedrix;
using Cedrix.Bench;
using Cedrix.Conformance;
using Cedrix.Model;

#if DEBUG
Console.WriteLine("run with -c Release");
return 2;
#else
const int TimedPasses = 5;
const int BuildOps = 100_000;
var only = args.Length > 0 ? args[0] : null;
var corpus = new Lazy<Corpus>(() => Corpus.Prepare());
var allowChecksum = (Allowed: 0, Requests: 0, Expected: 0);
var checksumRan = false;

var scenarios = new (string Name, Func<(int Ops, Action Pass)> Prepare)[]
{
    ("parse-corpus", () =>
    {
        var texts = corpus.Value.CedarPolicyTexts;
        return (texts.Length, () => { foreach (var t in texts) { Sink.Add(PolicySet.Parse(t).IsSuccess); } });
    }),
    ("parse-json", () =>
    {
        // Deviation from B5: one JSON policy set repeated 5,000 times (a JSON writer would exceed about 150 lines).
        var text = File.ReadAllText(Path.Combine(corpus.Value.Root, "tests", "corpus", "tests", "example_use_cases", "policies_2a.cedar.json"));
        return (5000, () => { for (var i = 0; i < 5000; i++) { Sink.Add(PolicySet.FromJson(text).IsSuccess); } });
    }),
    ("load-entities", () =>
    {
        var texts = corpus.Value.EntityTexts;
        return (texts.Length, () => { foreach (var t in texts) { Sink.Add(EntityStore.FromJson(t).IsSuccess); } });
    }),
    ("load-entities-schema", () =>
    {
        var items = corpus.Value.EntitiesWithSchema;
        return (items.Length, () => { foreach (var (t, s) in items) { Sink.Add(EntityStore.FromJson(t, s).IsSuccess); } });
    }),
    ("load-context", () =>
    {
        var texts = corpus.Value.ContextTexts;
        return (texts.Length, () => { foreach (var t in texts) { Sink.Add(Request.ContextFromJson(t).IsSuccess); } });
    }),
    ("authorize-corpus", () =>
    {
        var items = corpus.Value.Authorizations;
        allowChecksum.Expected = items.Count(i => i.ExpectAllow);
        allowChecksum.Requests = items.Length;
        return (items.Length, () =>
        {
            var allowed = 0;
            foreach (var i in items)
            {
                if (Authorizer.IsAuthorized(i.Request, i.Policies, i.Entities).Decision == Decision.Allow)
                {
                    allowed++;
                }
            }
            allowChecksum.Allowed = allowed;
            checksumRan = true;
        });
    }),
    ("parse-schema", () =>
    {
        var items = corpus.Value.SchemaTexts;
        return (items.Length, () =>
        {
            foreach (var (text, json) in items)
            {
                Sink.Add((json ? CedarSchema.FromJson(text) : CedarSchema.Parse(text)).IsSuccess);
            }
        });
    }),
    ("validate-corpus", () =>
    {
        var items = corpus.Value.PolicyValidations;
        return (items.Length, () => { foreach (var (p, s) in items) { Sink.Add(Validator.Validate(p, s).IsValid); } });
    }),
    ("validate-request", () =>
    {
        var items = corpus.Value.RequestValidations;
        return (items.Length, () => { foreach (var (r, s) in items) { Sink.Add(Validator.ValidateRequest(r, s).IsValid); } });
    }),
    ("authorize-scale-100", () => Scale(100)),
    ("authorize-scale-1000", () => Scale(1000)),
    ("entities-json-3", () =>
    {
        const string json = """
            [{"uid": {"type": "User", "id": "alice"}, "attrs": {}, "parents": [{"type": "Group", "id": "staff"}]},
             {"uid": {"type": "User", "id": "mike"}, "attrs": {}, "parents": [{"type": "Group", "id": "staff"}]},
             {"uid": {"type": "Expense", "id": "e1"},
              "attrs": {"owner": {"__entity": {"type": "User", "id": "alice"}}, "amount": 100}, "parents": []}]
            """;
        return (BuildOps, () => { for (var i = 0; i < BuildOps; i++) { Sink.Add(EntityStore.FromJson(json).IsSuccess); } });
    }),
    ("entities-objects-3", () => (BuildOps, () => { for (var i = 0; i < BuildOps; i++) { Sink.Add(EntityStore.FromEntities(ThreeEntities()).IsSuccess); } })),
    ("write-json", () =>
    {
        // Policy sets with a policy that has no JSON form are left out here, not in the timed pass.
        var items = corpus.Value.PolicyValidations.Select(v => v.Item1).Where(HasJsonForm).ToArray();
        return (items.Length, () => { foreach (var p in items) { Sink.Add(p.ToJson().Length > 0); } });
    }),
    ("write-schema-json", () =>
    {
        var items = corpus.Value.PolicyValidations;
        return (items.Length, () => { foreach (var (_, s) in items) { Sink.Add(s.ToJson().Length > 0); } });
    }),
};

static bool HasJsonForm(PolicySet policies)
{
    try
    {
        policies.ToJson();
        return true;
    }
    catch (NotSupportedException)
    {
        return false;
    }
}

// The entities of entities-json-3 as objects; building the objects is part of the timed operation.
static Entity[] ThreeEntities()
{
    var alice = new EntityUid("User", "alice");
    var staff = new EntityUid("Group", "staff");
    return
    [
        new Entity(alice, RecordValue.Empty, new HashSet<EntityUid> { staff }, RecordValue.Empty),
        new Entity(new EntityUid("User", "mike"), RecordValue.Empty, new HashSet<EntityUid> { staff }, RecordValue.Empty),
        new Entity(new EntityUid("Expense", "e1"),
            new RecordValue([new("owner", new EntityValue(alice)), new("amount", new LongValue(100))]),
            new HashSet<EntityUid>(), RecordValue.Empty),
    ];
}

static (int Ops, Action Pass) Scale(int policyCount)
{
    var workload = Synthetic.Generate(policyCount);
    var entities = EntityStore.FromJson(workload.EntitiesJson);
    var policies = PolicySet.Parse(string.Join("\n", workload.Policies));
    var context = Request.ContextFromJson("{}");
    if (!entities.IsSuccess || !policies.IsSuccess || !context.IsSuccess)
    {
        throw new InvalidOperationException("synthetic workload does not load");
    }
    var requests = workload.Requests
        .Select(r => new Request(new EntityUid("User", r.Principal), new EntityUid("Action", r.Action),
            new EntityUid("Document", r.Document), context.Value!))
        .ToArray();
    return (requests.Length, () =>
    {
        foreach (var r in requests)
        {
            Sink.Add(Authorizer.IsAuthorized(r, policies.Value!, entities.Value!).Decision == Decision.Allow);
        }
    });
}

if (only is not null && !scenarios.Any(s => s.Name == only))
{
    Console.WriteLine("unknown scenario " + only);
    return 2;
}

foreach (var (name, prepare) in scenarios)
{
    if (only is not null && only != name)
    {
        continue;
    }
    var (ops, pass) = prepare();
    pass();
    var results = new List<(double Ms, long Bytes, int G0, int G1, int G2)>();
    for (var i = 0; i < TimedPasses; i++)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        var g0 = GC.CollectionCount(0);
        var g1 = GC.CollectionCount(1);
        var g2 = GC.CollectionCount(2);
        var bytes = GC.GetAllocatedBytesForCurrentThread();
        var start = Stopwatch.GetTimestamp();
        pass();
        var elapsed = Stopwatch.GetElapsedTime(start);
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        results.Add((elapsed.TotalMilliseconds, bytes, GC.CollectionCount(0) - g0, GC.CollectionCount(1) - g1, GC.CollectionCount(2) - g2));
    }
    var median = results.OrderBy(r => r.Ms).ToList()[TimedPasses / 2];
    Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
        $"{name} | ops {ops} | total {median.Ms:F1} ms | per op {median.Ms * 1000.0 / ops:F2} us | alloc per op {(double)median.Bytes / ops:F0} B | gen0 {median.G0} gen1 {median.G1} gen2 {median.G2}"));
    if (name == "authorize-corpus" && checksumRan)
    {
        Console.WriteLine($"checksum allow {allowChecksum.Allowed} of {allowChecksum.Requests} requests; expected {allowChecksum.Expected}");
        if (allowChecksum.Allowed != allowChecksum.Expected)
        {
            return 1;
        }
    }
}
return 0;
#endif

namespace Cedrix.Bench
{
    /// <summary>Keeps the result of every operation alive so the work is not optimized away.</summary>
    internal static class Sink
    {
        private static int count;

        public static void Add(bool value)
        {
            if (value)
            {
                count++;
            }
        }
    }

    /// <summary>The corpus, prepared the way EngineAdapter prepares a test; nothing here is timed.</summary>
    internal sealed class Corpus
    {
        public required string Root { get; init; }
        public required string[] CedarPolicyTexts { get; init; }
        public required string[] EntityTexts { get; init; }
        public required (string Text, CedarSchema Schema)[] EntitiesWithSchema { get; init; }
        public required string[] ContextTexts { get; init; }
        public required Authorization[] Authorizations { get; init; }
        public required (string Text, bool Json)[] SchemaTexts { get; init; }
        public required (PolicySet, CedarSchema)[] PolicyValidations { get; init; }
        public required (Request, CedarSchema)[] RequestValidations { get; init; }

        public sealed record Authorization(Request Request, PolicySet Policies, EntityStore Entities, bool ExpectAllow);

        private static Result<PolicySet>? ReadPolicies(ConformanceTest t) => t.PolicyFormat switch
        {
            "cedar" => PolicySet.Parse(t.PolicyText),
            "json" => PolicySet.FromJson(t.PolicyText),
            _ => null,
        };

        private static Result<CedarSchema>? ReadSchema(ConformanceTest t) => t.SchemaFormat switch
        {
            "cedar" => CedarSchema.Parse(t.SchemaText),
            "json" => CedarSchema.FromJson(t.SchemaText),
            _ => null,
        };

        private static EntityUid Uid(EntityRef r) => new(r.Type, r.Id);

        public static Corpus Prepare()
        {
            var root = CorpusReader.FindRepositoryRoot();
            var tests = CorpusReader.LoadCorpus(root);
            var cedarPolicies = new List<string>();
            var entityTexts = new List<string>();
            var entitiesWithSchema = new List<(string, CedarSchema)>();
            var contexts = new List<string>();
            var authorizations = new List<Authorization>();
            var schemaTexts = new List<(string, bool)>();
            var policyValidations = new List<(PolicySet, CedarSchema)>();
            var requestValidations = new List<(Request, CedarSchema)>();

            foreach (var test in tests)
            {
                if (test.PolicyFormat == "cedar" && test.PolicyText.Length > 0)
                {
                    cedarPolicies.Add(test.PolicyText);
                }
                if (test.EntitiesText.Length > 0)
                {
                    entityTexts.Add(test.EntitiesText);
                }
                foreach (var request in test.Requests)
                {
                    contexts.Add(request.Context);
                }
                if (test.SchemaText.Length > 0 && test.SchemaFormat is "cedar" or "json")
                {
                    schemaTexts.Add((test.SchemaText, test.SchemaFormat == "json"));
                }

                var schemaResult = test.SchemaText.Length > 0 ? ReadSchema(test) : null;
                var schema = schemaResult is { IsSuccess: true } ? schemaResult.Value : null;
                var policyResult = ReadPolicies(test);
                var policies = policyResult is { IsSuccess: true } ? policyResult.Value : null;

                if (schema is not null && test.EntitiesText.Length > 0)
                {
                    entitiesWithSchema.Add((test.EntitiesText, schema));
                }
                if (schema is not null && policies is not null)
                {
                    policyValidations.Add((policies, schema));
                }
                if (policies is null || test.PolicyFormat != "cedar")
                {
                    continue;
                }
                var entityResult = schema is null ? EntityStore.FromJson(test.EntitiesText) : EntityStore.FromJson(test.EntitiesText, schema);
                if (!entityResult.IsSuccess)
                {
                    continue;
                }
                foreach (var request in test.Requests)
                {
                    if (request.Principal is null || request.Action is null || request.Resource is null)
                    {
                        continue;
                    }
                    var action = Uid(request.Action);
                    var context = schema is null
                        ? Request.ContextFromJson(request.Context)
                        : Request.ContextFromJson(request.Context, schema, action);
                    if (!context.IsSuccess)
                    {
                        continue;
                    }
                    var prepared = new Request(Uid(request.Principal), action, Uid(request.Resource), context.Value!);
                    if (schema is not null)
                    {
                        requestValidations.Add((prepared, schema));
                        // As EngineAdapter does, a request that the test wants validated and that fails is not authorized.
                        if (request.ValidateRequest && !Validator.ValidateRequest(prepared, schema).IsValid)
                        {
                            continue;
                        }
                    }
                    authorizations.Add(new Authorization(prepared, policies, entityResult.Value!, request.Decision == "allow"));
                }
            }

            return new Corpus
            {
                Root = root,
                CedarPolicyTexts = cedarPolicies.ToArray(),
                EntityTexts = entityTexts.ToArray(),
                EntitiesWithSchema = entitiesWithSchema.ToArray(),
                ContextTexts = contexts.ToArray(),
                Authorizations = authorizations.ToArray(),
                SchemaTexts = schemaTexts.ToArray(),
                PolicyValidations = policyValidations.ToArray(),
                RequestValidations = requestValidations.ToArray(),
            };
        }
    }
}
