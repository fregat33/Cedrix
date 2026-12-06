namespace Cedrix.Model;

/// <summary>
/// The unique identifier of a Cedar entity: an entity type name and an entity id.
/// </summary>
/// <param name="Type">The entity type name, for example <c>User</c> or <c>Photo::Album</c>.</param>
/// <param name="Id">The entity id, the text between the quotes of <c>User::"alice"</c>.</param>
public sealed record EntityUid(string Type, string Id);
