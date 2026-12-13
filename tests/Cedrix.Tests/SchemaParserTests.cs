using Cedrix.Model;
using Cedrix.Schema;
using Xunit;

namespace Cedrix.Tests;

public class SchemaParserTests
{
    private static CedarSchema Ok(string text)
    {
        var result = CedarSchema.Parse(text);
        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics.Select(d => $"{d.Message} ({d.Line}:{d.Column})")));
        return result.Value!;
    }

    private static Diagnostic Fails(string text)
    {
        var result = CedarSchema.Parse(text);
        Assert.False(result.IsSuccess);
        return Assert.Single(result.Diagnostics);
    }

    private static void AssertAttr(RecordType record, string name, SchemaType type, bool required)
    {
        Assert.Equal(new AttributeType(type, required), record.Attributes[name]);
    }

    [Fact]
    public void Case1_EntitiesAndAction()
    {
        var s = Ok("entity User in [Group] = { name: String, age?: Long }; entity Group; "
            + "action view appliesTo { principal: [User], resource: Group, context: { ok: Bool } };");
        Assert.Equal(2, s.EntityTypes.Count);
        var user = s.EntityTypes["User"];
        Assert.Equal("User", user.Name);
        Assert.Equal(new[] { "Group" }, user.MemberOfTypes.ToArray());
        Assert.Equal(2, user.Attributes.Attributes.Count);
        AssertAttr(user.Attributes, "name", new StringType(), true);
        AssertAttr(user.Attributes, "age", new LongType(), false);
        Assert.Null(user.Tags);
        Assert.Null(user.EnumIds);
        Assert.Empty(s.EntityTypes["Group"].MemberOfTypes);

        var action = Assert.Single(s.Actions);
        var uid = new EntityUid("Action", "view");
        Assert.Equal(uid, action.Key);
        Assert.Equal(uid, action.Value.Uid);
        Assert.Equal(new[] { "User" }, action.Value.PrincipalTypes);
        Assert.Equal(new[] { "Group" }, action.Value.ResourceTypes);
        Assert.Single(action.Value.Context.Attributes);
        AssertAttr(action.Value.Context, "ok", new BoolType(), true);
        Assert.Empty(action.Value.MemberOf);
    }

    [Fact]
    public void Case2_Namespace()
    {
        var s = Ok("namespace App { entity User; action \"read\" appliesTo { principal: User, resource: User }; }");
        Assert.Equal(new[] { "App::User" }, s.EntityTypes.Keys.ToArray());
        var action = Assert.Single(s.Actions);
        Assert.Equal(new EntityUid("App::Action", "read"), action.Key);
        Assert.Equal(new[] { "App::User" }, action.Value.PrincipalTypes);
        Assert.Equal(new[] { "App::User" }, action.Value.ResourceTypes);
        Assert.Empty(action.Value.Context.Attributes);
    }

    [Fact]
    public void Case3_CommonTypeIsInlined()
    {
        var s = Ok("type Addr = { city: String }; entity User = { home: Addr };");
        var user = Assert.Single(s.EntityTypes).Value;
        Assert.Equal(new[] { "User" }, s.EntityTypes.Keys.ToArray());
        var home = Assert.IsType<RecordType>(user.Attributes.Attributes["home"].Type);
        Assert.True(user.Attributes.Attributes["home"].Required);
        Assert.Single(home.Attributes);
        AssertAttr(home, "city", new StringType(), true);
        Assert.Empty(s.Actions);
    }

    // Deviation: the task writes `type Long = String;`, but TYPENAME excludes TYPERESERVED, which contains 'Long'
    // (human-readable-schema-grammar.md lines 67 and 72). The common type here is `decimal`, which is not reserved.
    [Fact]
    public void Case4_NameResolutionPriority()
    {
        var s = Ok("namespace N { type decimal = String; entity E = { a: decimal, b: __cedar::Long, c: Set<ipaddr>, d: __cedar::decimal }; }");
        var e = s.EntityTypes["N::E"].Attributes;
        AssertAttr(e, "a", new StringType(), true);
        AssertAttr(e, "b", new LongType(), true);
        AssertAttr(e, "c", new SetType(new ExtensionType("ipaddr")), true);
        AssertAttr(e, "d", new ExtensionType("decimal"), true);
        Assert.Single(s.EntityTypes);
    }

    [Fact]
    public void ReservedTypeNameIsRejected()
    {
        var d = Fails("namespace N { type Long = String; }");
        Assert.Equal((1, 20), (d.Line, d.Column));
    }

    [Fact]
    public void Case5_TagsAndEnum()
    {
        var s = Ok("entity T tags Set<String>; entity Color enum [\"red\", \"green\"];");
        Assert.Equal(new SetType(new StringType()), s.EntityTypes["T"].Tags);
        var color = s.EntityTypes["Color"];
        Assert.Equal(new[] { "red", "green" }, color.EnumIds);
        Assert.Empty(color.Attributes.Attributes);
        Assert.Empty(color.MemberOfTypes);
        Assert.Null(color.Tags);
    }

    [Fact]
    public void Case6_ActionGroups()
    {
        var s = Ok("action read; action view in [read] appliesTo { principal: U, resource: U }; entity U;");
        var view = s.Actions[new EntityUid("Action", "view")];
        Assert.Equal(new[] { new EntityUid("Action", "read") }, view.MemberOf.ToArray());
        var read = s.Actions[new EntityUid("Action", "read")];
        Assert.Empty(read.PrincipalTypes);
        Assert.Empty(read.ResourceTypes);
        Assert.Empty(read.Context.Attributes);
        Assert.Empty(read.MemberOf);
    }

    [Fact]
    public void Case7_MultipleNames()
    {
        var s = Ok("entity A, B in [C]; entity C; action \"a b\", c appliesTo { principal: A, resource: B };");
        Assert.Equal(new[] { "C" }, s.EntityTypes["A"].MemberOfTypes.ToArray());
        Assert.Equal(new[] { "C" }, s.EntityTypes["B"].MemberOfTypes.ToArray());
        Assert.Equal(2, s.Actions.Count);
        foreach (var name in new[] { "a b", "c" })
        {
            var a = s.Actions[new EntityUid("Action", name)];
            Assert.Equal(new[] { "A" }, a.PrincipalTypes);
            Assert.Equal(new[] { "B" }, a.ResourceTypes);
        }
    }

    [Fact]
    public void Case8_AnnotationsAndComments()
    {
        var s = Ok("@doc(\"x\") entity E; // comment\n@a action \"z\";");
        Assert.Equal(new[] { "E" }, s.EntityTypes.Keys.ToArray());
        Assert.Equal(new[] { new EntityUid("Action", "z") }, s.Actions.Keys.ToArray());
    }

    [Fact]
    public void TypeUsedBeforeItIsDeclared()
    {
        var s = Ok("entity E = { x: A }; type A = Set<F>; entity F;");
        AssertAttr(s.EntityTypes["E"].Attributes, "x", new SetType(new EntityRefType("F")), true);
    }

    [Fact]
    public void QualifiedActionParent()
    {
        var s = Ok("namespace X { action r; } namespace Y { action v in [X::Action::\"r\"]; }");
        Assert.Equal(new[] { new EntityUid("X::Action", "r") }, s.Actions[new EntityUid("Y::Action", "v")].MemberOf.ToArray());
    }

    [Theory]
    [InlineData("entity E = { a: Nope };", 1, 17)]
    [InlineData("entity E in [Nope];", 1, 14)]
    [InlineData("entity E; action a appliesTo { principal: [Nope], resource: [E] };", 1, 44)]
    [InlineData("type A = B; type B = A; entity E = { x: A };", 1, 22)]
    [InlineData("entity E; entity E;", 1, 18)]
    [InlineData("action a; action a;", 1, 18)]
    [InlineData("entity E = { a: Long, a: String };", 1, 23)]
    [InlineData("entity E; action b in [nope];", 1, 24)]
    [InlineData("entity E tags;", 1, 14)]
    [InlineData("entity E; action a appliesTo { principal: [E] };", 1, 20)]
    [InlineData("entity E;\nentity F", 2, 9)]
    [InlineData("entity E; action a appliesTo { principal: [], resource: E };", 1, 32)]
    [InlineData("external type T = Long;", 1, 10)]
    [InlineData("external entity E = { a: Long };", 1, 19)]
    [InlineData("external entity E enum [\"a\"];", 1, 19)]
    [InlineData("external entity E tags String;", 1, 19)]
    [InlineData("entity U; external action a appliesTo { principal: U, resource: U };", 1, 29)]
    [InlineData("external entity E; entity E;", 1, 27)]
    [InlineData("external entity E; external entity E;", 1, 36)]
    [InlineData("external entity E in [Nope];", 1, 23)]
    [InlineData("external action c; external action b in [c]; external action a in [b];", 1, 62)]
    [InlineData("action c; action b in [c]; external action a in [b];", 1, 44)]
    [InlineData("action a in [a];", 1, 8)]
    [InlineData("action a in [b]; action b in [a];", 1, 8)]
    [InlineData("action c; action b in [a]; action a in [b];", 1, 18)]
    [InlineData("action x in [a]; action a in [b]; action b in [a];", 1, 25)]
    [InlineData("external action a in [b]; action b in [a];", 1, 17)]
    public void ErrorsHaveOneDiagnosticAtTheToken(string text, int line, int column)
    {
        var d = Fails(text);
        Assert.Equal((line, column), (d.Line, d.Column));
    }

    [Fact]
    public void ActionHierarchyCyclesAreRejected()
    {
        Assert.Equal("action hierarchy is cyclic at Action::\"a\"", Fails("action a in [b]; action b in [a];").Message);
        Assert.Equal("action hierarchy is cyclic at Action::\"a\"", Fails("external action a in [b]; action b in [a];").Message);
        Assert.Equal(
            "action hierarchy is cyclic at Action::\"a\"",
            Fails("action x in [a]; action a in [b]; action b in [a];").Message);
        Assert.Equal("action hierarchy is cyclic at N::Action::\"a\"", Fails("namespace N { action a in [a]; }").Message);
        Ok("action a; action b in [a]; action c in [a, b];");
    }

    [Fact]
    public void ExternalEntityTypes()
    {
        var s = Ok("external entity Team in [Organization]; external entity Organization; entity User { team: Team };");
        var team = s.EntityTypes["Team"];
        Assert.True(team.IsExternal);
        Assert.Equal(new[] { "Organization" }, team.MemberOfTypes.ToArray());
        var organization = s.EntityTypes["Organization"];
        Assert.True(organization.IsExternal);
        Assert.Empty(organization.MemberOfTypes);
        foreach (var external in new[] { team, organization })
        {
            Assert.Empty(external.Attributes.Attributes);
            Assert.Null(external.Tags);
            Assert.Null(external.EnumIds);
        }
        Assert.False(s.EntityTypes["User"].IsExternal);
        Assert.False(s.IsComplete);
    }

    [Fact]
    public void ExternalActions()
    {
        var s = Ok("entity User; external action ReadActions; external action \"view doc\", edit in [ReadActions];");
        var group = new EntityUid("Action", "ReadActions");
        Assert.Equal(3, s.Actions.Count);
        Assert.True(s.Actions[group].IsExternal);
        Assert.Empty(s.Actions[group].MemberOf);
        foreach (var id in new[] { "view doc", "edit" })
        {
            var action = s.Actions[new EntityUid("Action", id)];
            Assert.True(action.IsExternal);
            Assert.Equal(new[] { group }, action.MemberOf.ToArray());
            Assert.Empty(action.PrincipalTypes);
            Assert.Empty(action.ResourceTypes);
            Assert.Empty(action.Context.Attributes);
        }
        Assert.False(s.IsComplete);
    }

    [Fact]
    public void ExternalActionsListAllOfTheirAncestors()
    {
        Assert.Equal(
            "external action Action::\"a\" must list all of its ancestors: Action::\"c\" is missing",
            Fails("external action c; external action b in [c]; external action a in [b];").Message);
        Assert.Equal(
            "external action N::Action::\"a\" must list all of its ancestors: N::Action::\"c\" is missing",
            Fails("namespace N { external action c; external action b in [c]; external action a in [b]; }").Message);
        var s = Ok("external action c; external action b in [c]; external action a in [b, c];");
        Assert.Equal(
            new[] { new EntityUid("Action", "b"), new EntityUid("Action", "c") },
            s.Actions[new EntityUid("Action", "a")].MemberOf.OrderBy(u => u.Id, StringComparer.Ordinal).ToArray());
        Ok("action c; action b in [c]; action a in [b];");
    }

    [Fact]
    public void ExternalDeclarationsInANamespace()
    {
        var s = Ok("namespace N { external entity A, B; @doc(\"x\") external action a; }");
        Assert.Equal(new[] { "N::A", "N::B" }, s.EntityTypes.Keys.Order(StringComparer.Ordinal).ToArray());
        Assert.All(s.EntityTypes.Values, e => Assert.True(e.IsExternal));
        var action = Assert.Single(s.Actions);
        Assert.Equal(new EntityUid("N::Action", "a"), action.Key);
        Assert.True(action.Value.IsExternal);
        Assert.False(s.IsComplete);
    }

    [Fact]
    public void SchemaWithoutExternalIsComplete()
    {
        var s = Ok("entity A, B in [C]; entity C; action \"a b\", c appliesTo { principal: A, resource: B };");
        Assert.True(s.IsComplete);
        Assert.All(s.EntityTypes.Values, e => Assert.False(e.IsExternal));
        Assert.All(s.Actions.Values, a => Assert.False(a.IsExternal));
    }

    [Fact]
    public void ExternalFollowedByAnotherWordSaysWhatIsExpected()
    {
        var d = Fails("external type T = Long;");
        Assert.Equal("expected 'entity' or 'action' after 'external' but found 'type'", d.Message);
    }

    private static (int Line, int Column)[] Positions(string text)
    {
        var result = CedarSchema.Parse(text);
        Assert.False(result.IsSuccess);
        Assert.Null(result.Value);
        Assert.All(result.Diagnostics, d => Assert.False(string.IsNullOrEmpty(d.Message)));
        return result.Diagnostics.Select(d => (d.Line, d.Column)).ToArray();
    }

    [Fact]
    public void ReportsEveryBadDeclarationInSourceOrder()
    {
        var text = "entity A = { x: };\nentity B;\naction a appliesTo { principal: [B], resource: [B] }\nentity C;";
        Assert.Equal(new[] { (1, 17), (4, 1) }, Positions(text));
    }

    [Fact]
    public void ReportsAParseErrorAndALaterLexicalError()
    {
        var result = CedarSchema.Parse("entity E entity F;\n\"unterminated");
        Assert.False(result.IsSuccess);
        Assert.Equal(new[] { (1, 10), (2, 1) }, result.Diagnostics.Select(d => (d.Line, d.Column)).ToArray());
        Assert.Equal("unterminated string literal", result.Diagnostics[1].Message);
    }

    [Fact]
    public void SyntaxErrorsHideNameErrors()
    {
        var result = CedarSchema.Parse("entity A = { x: Nope };\nentity B = { y: };");
        Assert.False(result.IsSuccess);
        var d = Assert.Single(result.Diagnostics);
        Assert.Equal((2, 17), (d.Line, d.Column));
        Assert.DoesNotContain("Nope", d.Message);
    }

    [Fact]
    public void LexingResumesAfterABadCharacterAndAtTheNextNewlineAfterABadString()
    {
        var text = "entity A;\n% entity B;\n@doc(\"a\\q\") entity C;\nentity D = { x: };";
        Assert.Equal(new[] { (2, 1), (3, 6), (4, 17) }, Positions(text));
    }

    [Fact]
    public void RecoversInsideANamespace()
    {
        var text = "namespace N {\n  entity A = { x: };\n  entity B;\n  namespace M { entity C; }\n  entity D in;\n}\nentity E;";
        Assert.Equal(new[] { (2, 19), (4, 3), (5, 14) }, Positions(text));
    }

    [Fact]
    public async Task StopsAtOneHundredDiagnostics()
    {
        var text = string.Concat(Enumerable.Repeat("entity = ;\n%\n", 150));
        var result = await Task.Run(() => CedarSchema.Parse(text)).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(result.IsSuccess);
        Assert.Equal(100, result.Diagnostics.Count);
        Assert.Equal((1, 8), (result.Diagnostics[0].Line, result.Diagnostics[0].Column));
        Assert.Equal((2, 1), (result.Diagnostics[1].Line, result.Diagnostics[1].Column));
    }
}
