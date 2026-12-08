using Cedrix.Extensions;
using Cedrix.Model;
using Xunit;

namespace Cedrix.Tests;

public class EntityStoreFactoryTests
{
    private static readonly EntityUid A = new("A", "a");
    private static readonly EntityUid B = new("B", "b");
    private static readonly EntityUid C = new("C", "c");

    private static Entity Make(EntityUid uid, RecordValue? attributes = null, RecordValue? tags = null, params EntityUid[] parents) =>
        new(uid, attributes ?? RecordValue.Empty, new HashSet<EntityUid>(parents), tags ?? RecordValue.Empty);

    private static RecordValue Record(string name, Value value) => new([new(name, value)]);

    private static CedarSchema Schema(string text)
    {
        var result = CedarSchema.Parse(text);
        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        return result.Value!;
    }

    private static EntityStore Success(Result<EntityStore> result)
    {
        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        return result.Value!;
    }

    private static void Failure(string message, Result<EntityStore> result)
    {
        Assert.False(result.IsSuccess);
        Assert.Equal(new Diagnostic(message, 0, 0), Assert.Single(result.Diagnostics));
    }

    private static Entity Get(EntityStore store, EntityUid uid)
    {
        Assert.True(store.TryGet(uid, out var entity));
        return entity;
    }

    private const string UserSchema = "entity User { name: String }; action view appliesTo { principal: User, resource: User };";

    [Fact]
    public void DuplicateUidFailsAsFromJson()
    {
        var json = "[{\"uid\": {\"type\": \"A\", \"id\": \"a\"}, \"attrs\": {}, \"parents\": []},"
            + " {\"uid\": {\"type\": \"A\", \"id\": \"a\"}, \"attrs\": {}, \"parents\": []}]";

        var result = EntityStore.FromEntities([Make(A), Make(A)]);

        Failure("duplicate entity A::\"a\"", result);
        Assert.Equal(EntityStore.FromJson(json).Diagnostics, result.Diagnostics);
    }

    [Fact]
    public void ValueOfAnotherTypeFailsTheSchema()
    {
        var user = Make(new("User", "a"), Record("name", new LongValue(1)));

        Failure("entity User::\"a\": attributes do not match the schema", EntityStore.FromEntities([user], Schema(UserSchema)));
    }

    [Fact]
    public void TypeTheSchemaLacksFails()
    {
        Failure(
            "entity type of Nope::\"a\" is not defined in the schema",
            EntityStore.FromEntities([Make(new("Nope", "a"))], Schema(UserSchema)));
    }

    [Fact]
    public void StringIsNotConvertedToAnExtensionValue()
    {
        var schema = Schema("entity User { limit: decimal }; action view appliesTo { principal: User, resource: User };");
        var user = new EntityUid("User", "a");

        Failure(
            "entity User::\"a\": attributes do not match the schema",
            EntityStore.FromEntities([Make(user, Record("limit", new StringValue("1.0")))], schema));
        Success(EntityStore.FromEntities([Make(user, Record("limit", DecimalValue.Parse("1.0")!))], schema));
    }

    [Fact]
    public void AncestorsAreClosedAndCopied()
    {
        var parentsOfA = new HashSet<EntityUid> { B };
        var a = new Entity(A, RecordValue.Empty, parentsOfA, RecordValue.Empty);

        var store = Success(EntityStore.FromEntities([a, Make(B, parents: C)]));
        parentsOfA.Add(new("D", "d"));
        parentsOfA.Remove(B);

        Assert.True(Get(store, A).Ancestors.SetEquals([B, C]));
        Assert.NotSame(parentsOfA, Get(store, A).Ancestors);
    }

    [Fact]
    public void ClosedInputGivesTheSameAncestors()
    {
        var closed = new HashSet<EntityUid> { B, C };
        var a = new Entity(A, RecordValue.Empty, closed, RecordValue.Empty);

        var store = Success(EntityStore.FromEntities([a, Make(B, parents: C)]));

        Assert.True(Get(store, A).Ancestors.SetEquals(closed));
        Assert.NotSame(closed, Get(store, A).Ancestors);
    }

    [Fact]
    public void InputIsEnumeratedOnce()
    {
        var enumerations = 0;
        IEnumerable<Entity> Entities()
        {
            enumerations++;
            yield return Make(A);
        }

        Assert.Equal(1, Success(EntityStore.FromEntities(Entities())).Count);
        Assert.Equal(1, enumerations);
    }

    [Fact]
    public void SchemaActionsAreAdded()
    {
        var schema = Schema(
            "entity User; action read; action view in [read] appliesTo { principal: User, resource: User };"
            + " action peek in [view] appliesTo { principal: User, resource: User };");

        var built = Success(EntityStore.FromEntities([], schema));
        var loaded = Success(EntityStore.FromJson("[]", schema));

        Assert.Equal(3, schema.Actions.Count);
        Assert.Equal(loaded.Count, built.Count);
        foreach (var uid in schema.Actions.Keys)
        {
            var expected = Get(loaded, uid);
            var actual = Get(built, uid);
            Assert.Equal(expected.Attributes, actual.Attributes);
            Assert.Equal(expected.Tags, actual.Tags);
            Assert.True(actual.Ancestors.SetEquals(expected.Ancestors));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnresolvedExtensionValueIsRefused(bool withSchema)
    {
        var unresolved = new UnresolvedExtensionValue("decimal", "1.0");
        var user = new EntityUid("User", "a");
        Entity[] cases =
        [
            Make(user, Record("name", unresolved)),
            Make(user, Record("name", new SetValue([Record("x", unresolved)]))),
            Make(user, tags: Record("t", unresolved)),
        ];

        foreach (var entity in cases)
        {
            var result = withSchema
                ? EntityStore.FromEntities([entity], Schema(UserSchema))
                : EntityStore.FromEntities([entity]);

            Failure("entity User::\"a\": unresolved extension value", result);
        }
    }

    [Fact]
    public void InvalidEntityTypesFailWithTheReaderMessages()
    {
        var bad = new EntityUid("No pe", "x");

        Failure("entities[0]: invalid entity type \"No pe\"", EntityStore.FromEntities([Make(bad)]));
        Failure("entity A::\"a\": invalid entity type \"No pe\"", EntityStore.FromEntities([Make(A, parents: bad)]));
        Failure(
            "entity A::\"a\", attribute \"r.s[0]\": invalid entity type \"No pe\"",
            EntityStore.FromEntities([Make(A, Record("r", Record("s", new SetValue([new EntityValue(bad)]))))]));
        Failure(
            "entity A::\"a\", tag \"t\": invalid entity type \"No pe\"",
            EntityStore.FromEntities([Make(A, tags: Record("t", new EntityValue(bad)))]));
    }

    [Fact]
    public void InvalidUnicodeFails()
    {
        var lone = "\ud800";

        Failure("entities[0]: string is not valid Unicode", EntityStore.FromEntities([Make(new("A", lone))]));
        Failure("entity A::\"a\": string is not valid Unicode", EntityStore.FromEntities([Make(A, parents: new EntityUid("B", lone))]));
        Failure(
            "entity A::\"a\", attribute \"s\": string is not valid Unicode",
            EntityStore.FromEntities([Make(A, Record("s", new StringValue(lone)))]));
        Failure("entity A::\"a\": string is not valid Unicode", EntityStore.FromEntities([Make(A, Record(lone, new LongValue(1)))]));
        Success(EntityStore.FromEntities([Make(A, Record("s", new StringValue("😀")))]));
    }

    [Fact]
    public void ReaderChecksComeBeforeTheDuplicateCheck()
    {
        var second = Make(A, Record("s", new StringValue("\udc00")));

        Failure("entity A::\"a\", attribute \"s\": string is not valid Unicode", EntityStore.FromEntities([Make(A), second]));
    }

    [Fact]
    public void EnumeratedEntityIdsAreChecked()
    {
        var schema = Schema(
            "entity User; entity Color enum [\"red\", \"green\"]; action paint appliesTo { principal: User, resource: Color };");
        var red = new EntityUid("Color", "red");

        var store = Success(EntityStore.FromEntities([Make(red)], schema));

        Assert.Equal(red, Get(store, red).Uid);
        Failure("invalid entity uid: Color::\"blue\"", EntityStore.FromEntities([Make(new("Color", "blue"))], schema));
    }

    [Fact]
    public void NullsThrow()
    {
        var schema = Schema(UserSchema);

        Assert.Throws<ArgumentNullException>(() => EntityStore.FromEntities(null!));
        Assert.Throws<ArgumentNullException>(() => EntityStore.FromEntities(null!, schema));
        Assert.Throws<ArgumentNullException>(() => EntityStore.FromEntities([], null!));
        Assert.Throws<ArgumentNullException>(() => EntityStore.FromEntities([Make(A), null!]));
        Assert.Throws<ArgumentNullException>(() => EntityStore.FromEntities([null!], schema));
    }
}
