using Cedrix.Schema;

namespace Cedrix.Conformance;

/// <summary>
/// Test code (Cedrix choice): compares two schemas by content: entity types with parents, shapes, tags and
/// enums; actions with parents, principal and resource types and context. Returns the differences, empty when equal.
/// </summary>
public static class SchemaEquality
{
    public static List<string> Differences(CedarSchema expected, CedarSchema actual)
    {
        var differences = new List<string>();
        foreach (var name in expected.EntityTypes.Keys.Union(actual.EntityTypes.Keys).Order(StringComparer.Ordinal))
        {
            if (!expected.EntityTypes.TryGetValue(name, out var e))
            {
                differences.Add($"entity type {name}: only in the second schema");
            }
            else if (!actual.EntityTypes.TryGetValue(name, out var a))
            {
                differences.Add($"entity type {name}: only in the first schema");
            }
            else
            {
                if (!e.MemberOfTypes.SetEquals(a.MemberOfTypes))
                {
                    differences.Add($"entity type {name}: parents {Show(e.MemberOfTypes)} vs {Show(a.MemberOfTypes)}");
                }
                if (!e.Attributes.Equals(a.Attributes))
                {
                    differences.Add($"entity type {name}: shape {e.Attributes} vs {a.Attributes}");
                }
                if (!Equals(e.Tags, a.Tags))
                {
                    differences.Add($"entity type {name}: tags {e.Tags} vs {a.Tags}");
                }
                if (!(e.EnumIds is null && a.EnumIds is null
                      || e.EnumIds is not null && a.EnumIds is not null && e.EnumIds.SequenceEqual(a.EnumIds)))
                {
                    differences.Add($"entity type {name}: enum ids differ");
                }
                if (e.IsExternal != a.IsExternal)
                {
                    differences.Add($"entity type {name}: external {e.IsExternal} vs {a.IsExternal}");
                }
            }
        }
        foreach (var uid in expected.Actions.Keys.Union(actual.Actions.Keys)
                     .OrderBy(u => u.Type, StringComparer.Ordinal).ThenBy(u => u.Id, StringComparer.Ordinal))
        {
            var label = $"action {uid.Type}::\"{uid.Id}\"";
            if (!expected.Actions.TryGetValue(uid, out var e))
            {
                differences.Add($"{label}: only in the second schema");
            }
            else if (!actual.Actions.TryGetValue(uid, out var a))
            {
                differences.Add($"{label}: only in the first schema");
            }
            else
            {
                if (!e.MemberOf.SetEquals(a.MemberOf))
                {
                    differences.Add($"{label}: parents differ");
                }
                if (!e.PrincipalTypes.SequenceEqual(a.PrincipalTypes))
                {
                    differences.Add($"{label}: principal types {Show(e.PrincipalTypes)} vs {Show(a.PrincipalTypes)}");
                }
                if (!e.ResourceTypes.SequenceEqual(a.ResourceTypes))
                {
                    differences.Add($"{label}: resource types {Show(e.ResourceTypes)} vs {Show(a.ResourceTypes)}");
                }
                if (!e.Context.Equals(a.Context))
                {
                    differences.Add($"{label}: context {e.Context} vs {a.Context}");
                }
                if (e.IsExternal != a.IsExternal)
                {
                    differences.Add($"{label}: external {e.IsExternal} vs {a.IsExternal}");
                }
            }
        }
        return differences;
    }

    private static string Show(IEnumerable<string> names) => "[" + string.Join(", ", names) + "]";
}
