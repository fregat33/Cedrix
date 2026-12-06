using System.Text;

namespace Cedrix.Bench;

/// <summary>The synthetic large workload of B6: generated with a fixed seed, so every run sees the same data.</summary>
internal static class Synthetic
{
    private const int UserCount = 10_000;
    private const int GroupCount = 1_000;
    private const int DocumentCount = 2_000;
    private const int Levels = 5;
    private const int RequestCount = 1_000;

    public sealed record Workload(string EntitiesJson, string[] Policies, (string Principal, string Action, string Document)[] Requests);

    public static Workload Generate(int policyCount)
    {
        // One Random for the entities and one for the requests, both seeded 42, keep the entity text
        // identical for N = 100 and N = 1000.
        var random = new Random(42);
        var json = new StringBuilder(8 * 1024 * 1024);
        json.Append('[');
        var first = true;

        void Separator()
        {
            if (!first)
            {
                json.Append(',');
            }
            first = false;
        }

        // Groups: level l holds GroupCount / Levels groups; the parent is a random group of the level above.
        var perLevel = GroupCount / Levels;
        for (var g = 0; g < GroupCount; g++)
        {
            Separator();
            var level = g / perLevel;
            json.Append("{\"uid\":{\"type\":\"Group\",\"id\":\"g").Append(g).Append("\"},\"attrs\":{},\"parents\":[");
            if (level > 0)
            {
                var parent = (level - 1) * perLevel + random.Next(perLevel);
                json.Append("{\"type\":\"Group\",\"id\":\"g").Append(parent).Append("\"}");
            }
            json.Append("]}");
        }

        for (var u = 0; u < UserCount; u++)
        {
            Separator();
            json.Append("{\"uid\":{\"type\":\"User\",\"id\":\"u").Append(u).Append("\"},\"attrs\":{},\"parents\":[");
            var memberships = 1 + random.Next(3);
            var chosen = new List<int>();
            while (chosen.Count < memberships)
            {
                var g = random.Next(GroupCount);
                if (!chosen.Contains(g))
                {
                    chosen.Add(g);
                }
            }
            for (var i = 0; i < chosen.Count; i++)
            {
                json.Append(i == 0 ? "" : ",").Append("{\"type\":\"Group\",\"id\":\"g").Append(chosen[i]).Append("\"}");
            }
            json.Append("]}");
        }

        for (var d = 0; d < DocumentCount; d++)
        {
            Separator();
            json.Append("{\"uid\":{\"type\":\"Document\",\"id\":\"d").Append(d).Append("\"},\"attrs\":{")
                .Append("\"owner\":{\"__entity\":{\"type\":\"User\",\"id\":\"u").Append(random.Next(UserCount)).Append("\"}},")
                .Append("\"public\":").Append(random.Next(2) == 0 ? "true" : "false").Append(",\"tags\":[");
            var tags = new List<int>();
            while (tags.Count < 3)
            {
                var t = random.Next(GroupCount);
                if (!tags.Contains(t))
                {
                    tags.Add(t);
                }
            }
            for (var i = 0; i < tags.Count; i++)
            {
                json.Append(i == 0 ? "" : ",").Append("\"secret").Append(tags[i]).Append('"');
            }
            json.Append("]},\"parents\":[]}");
        }
        json.Append(']');

        var policies = new string[policyCount];
        for (var i = 0; i < policyCount; i++)
        {
            policies[i] = (i % 4) switch
            {
                0 => $"permit (principal == User::\"u{i % UserCount}\", action == Action::\"read\", resource);",
                1 => $"permit (principal in Group::\"g{i % GroupCount}\", action == Action::\"read\", resource) when {{ resource.public }};",
                2 => "permit (principal, action == Action::\"edit\", resource) when { resource.owner == principal };",
                _ => $"forbid (principal, action, resource) when {{ resource.tags.contains(\"secret{i % GroupCount}\") && !(principal in Group::\"g{i % GroupCount}\") }};",
            };
        }

        var requestRandom = new Random(42);
        var requests = new (string, string, string)[RequestCount];
        for (var i = 0; i < RequestCount; i++)
        {
            requests[i] = ("u" + requestRandom.Next(UserCount), requestRandom.Next(2) == 0 ? "read" : "edit",
                "d" + requestRandom.Next(DocumentCount));
        }
        return new Workload(json.ToString(), policies, requests);
    }
}
