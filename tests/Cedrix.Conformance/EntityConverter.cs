using System.Text.Json;
using Cedrix.Model;

namespace Cedrix.Conformance;

/// <summary>
/// Builds <see cref="Entity"/> objects from an entities text: the uid and the direct parents from the JSON, the
/// attributes and tags from the store loaded from that text. So the values are already typed.
/// </summary>
public static class EntityConverter
{
    public static IReadOnlyList<Entity> Convert(string entitiesText, EntityStore loaded)
    {
        using var document = JsonDocument.Parse(entitiesText, new JsonDocumentOptions { MaxDepth = 512 });
        var entities = new List<Entity>();
        foreach (var item in document.RootElement.EnumerateArray())
        {
            var uid = Uid(item.GetProperty("uid"));
            if (!loaded.TryGet(uid, out var stored))
            {
                throw new InvalidOperationException($"the loaded store has no entity {uid}");
            }
            var parents = item.GetProperty("parents").EnumerateArray().Select(Uid).ToHashSet();
            entities.Add(new Entity(uid, stored.Attributes, parents, stored.Tags));
        }
        return entities;
    }

    // {"type","id"} or {"__entity": {"type","id"}}
    private static EntityUid Uid(JsonElement element)
    {
        var inner = element.TryGetProperty("__entity", out var wrapped) ? wrapped : element;
        return new EntityUid(inner.GetProperty("type").GetString()!, inner.GetProperty("id").GetString()!);
    }
}
