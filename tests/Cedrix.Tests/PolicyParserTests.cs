using Cedrix.Syntax;
using Xunit;

namespace Cedrix.Tests;

public class PolicyParserTests
{
    private const string P = "permit(principal, action, resource)";
    private const string W = P + " when { ";

    [Theory]
    [InlineData("permit(principal, action, resource);", "(permit (principal any) (action any) (resource any))")]
    [InlineData(
        "@id(\"p1\") @advice forbid(principal == User::\"alice\", action in [Action::\"read\", Action::\"write\"], resource is Photo in Album::\"trip\") when { true } unless { false };",
        "(forbid (@ \"id\" \"p1\") (@ \"advice\" \"\") (principal == User::\"alice\") (action in [Action::\"read\" Action::\"write\"]) (resource is Photo in Album::\"trip\") (when true) (unless false))")]
    [InlineData(
        "permit(principal is User, action == Action::\"a\", resource in Folder::\"f\");",
        "(permit (principal is User) (action == Action::\"a\") (resource in Folder::\"f\"))")]
    [InlineData(
        "permit(principal in Group::\"g\", action in [], resource is Doc);",
        "(permit (principal in Group::\"g\") (action in []) (resource is Doc))")]
    public void PrintsPolicies(string input, string expected)
    {
        var result = PolicySet.Parse(input);
        Assert.True(result.IsSuccess);
        Assert.Empty(result.Diagnostics);
        var policy = Assert.Single(result.Value!.Policies);
        Assert.Equal(expected, SyntaxPrinter.Print(policy));
    }

    [Theory]
    [InlineData(
        "1 + 2 * 3 < 4 || principal.a && !context.b",
        "(|| (< (+ 1 (* 2 3)) 4) (&& (. principal \"a\") (! (. context \"b\"))))")]
    [InlineData(
        "if A::B::\"x\" in resource then -9223372036854775808 else -context.n",
        "(if (in A::B::\"x\" resource) -9223372036854775808 (neg (. context \"n\")))")]
    [InlineData(
        "principal has a.b && resource[\"k\"] like \"a\\*b*\" && resource is Ns::T in principal",
        "(&& (&& (has principal \"a\" \"b\") (like (. resource \"k\") \"a\\*b*\")) (is-in resource Ns::T principal))")]
    [InlineData(
        "ip(\"10.0.0.1\").isInRange(ip(\"10.0.0.0/8\")) && [1, \"two\", {k: true, \"q r\": []}].contains(context.x) && decimal(\"1.5\") > decimal(\"1.0\")",
        "(&& (&& (method isInRange (call ip \"10.0.0.1\") (call ip \"10.0.0.0/8\")) (method contains (set 1 \"two\" (record \"k\" true \"q r\" (set))) (. context \"x\"))) (> (call decimal \"1.5\") (call decimal \"1.0\")))")]
    [InlineData(
        "\"\\u{1F600}\\n\\x41\\\"é\" != Foo::bar(1)",
        "(!= \"\\u{1F600}\\u{A}A\\\"\\u{E9}\" (call Foo::bar 1))")]
    [InlineData("true || false || true", "(|| (|| true false) true)")]
    [InlineData("1 - 2 - 3 + 4", "(+ (- (- 1 2) 3) 4)")]
    [InlineData("context has \"a b\" && context[\"a b\"] == context.c", "(&& (has context \"a b\") (== (. context \"a b\") (. context \"c\")))")]
    [InlineData("principal is User", "(is principal User)")]
    [InlineData("- 5 == -5 && !-5", "(&& (== (neg 5) -5) (! -5))")]
    [InlineData("{} == {}", "(== (record) (record))")]
    [InlineData("\"it\\'s\" like \"*\\'*\"", "(like \"it's\" \"*'*\")")]
    public void PrintsExpressions(string expr, string expected)
    {
        Assert.Equal(expected, ParseCondition(expr));
    }

    [Fact]
    public void AttributeByIndexAndByDotGiveTheSameNode()
    {
        Assert.Equal(ParseCondition("context.a"), ParseCondition("context[\"a\"]"));
        Assert.Equal(ParseCondition("context has a"), ParseCondition("context has \"a\""));
    }

    [Theory]
    [InlineData("M1", P, 1, 36)]
    [InlineData("M2", "permit(principal, action);", 1, 25)]
    [InlineData("M3", W + "1 + };", 1, 48)]
    [InlineData("M4", "allow(principal, action, resource);", 1, 1)]
    [InlineData("M5", "permit(principal == User::\"alice, action, resource);", 1, 27)]
    [InlineData("M6", W + "\"a\\qb\" };", 1, 44)]
    [InlineData("M7", W + "9223372036854775808 == 1 };", 1, 44)]
    [InlineData("M8", W + "!!!!!true };", 1, 48)]
    [InlineData("M9", "permit(principal == in::\"a\", action, resource);", 1, 21)]
    [InlineData("M10", "permit(principal is User == User::\"a\", action, resource);", 1, 26)]
    [InlineData("M11", "permit(\n  principal,\n  action,\n  resource\n) when {\n  principal.\n};", 7, 1)]
    [InlineData("M12", "permit(\r\n  principal,\r\n  action,\r\n  resource\r\n) when {\r\n  principal.\r\n};", 7, 1)]
    [InlineData("M13", P + ";\nforbid(principal, action, resource) when { };", 2, 44)]
    [InlineData("M15", "@a(\"x\") @a(\"y\") permit(principal, action, resource);", 1, 9)]
    [InlineData("M16", W + "1 < 2 < 3 };", 1, 50)]
    [InlineData("slot", "permit(principal == ?principal, action, resource);", 1, 21)]
    [InlineData("star escape in STR", W + "\"a\\*\" };", 1, 44)]
    [InlineData("surrogate escape", W + "\"\\u{D800}\" };", 1, 44)]
    [InlineData("escape above 10FFFF", W + "\"\\u{110000}\" };", 1, 44)]
    [InlineData("negative overflow", W + "-9223372036854775809 };", 1, 44)]
    [InlineData("end of input after line break", P + "\n", 2, 1)]
    public void RejectsWithOneDiagnostic(string id, string input, int line, int column)
    {
        var result = PolicySet.Parse(input);
        Assert.False(result.IsSuccess, id);
        Assert.Null(result.Value);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.False(string.IsNullOrEmpty(diagnostic.Message));
        Assert.Equal((line, column), (diagnostic.Line, diagnostic.Column));
    }

    [Fact]
    public void RejectsBracketLevel101()
    {
        var input = W + new string('(', 101) + "true" + new string(')', 101) + " };";
        var result = PolicySet.Parse(input);
        Assert.False(result.IsSuccess);
        Assert.Null(result.Value);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.False(string.IsNullOrEmpty(diagnostic.Message));
        Assert.Equal((1, 144), (diagnostic.Line, diagnostic.Column));
    }

    private static (int Line, int Column)[] Positions(Result<PolicySet> result)
    {
        Assert.False(result.IsSuccess);
        Assert.Null(result.Value);
        Assert.All(result.Diagnostics, d => Assert.False(string.IsNullOrEmpty(d.Message)));
        return result.Diagnostics.Select(d => (d.Line, d.Column)).ToArray();
    }

    [Fact]
    public void ReportsEveryPolicyErrorInSourceOrder()
    {
        var input =
            "permit(prinicpal, action, resource);\n" +
            "permit(principal, action, resource);\n" +
            "permit(principal, action, resource) when { context == };";
        // The error of line 3 is at the '}' after 'context ==' (column 55), where an expression is expected.
        Assert.Equal(new[] { (1, 8), (3, 55) }, Positions(PolicySet.Parse(input)));
    }

    [Fact]
    public void MissingSemicolonResumesAtTheNextPolicy()
    {
        var input = P + "\n" + P + " when { 1 + };";
        Assert.Equal(new[] { (2, 1), (2, 48) }, Positions(PolicySet.Parse(input)));
    }

    [Fact]
    public void UnterminatedStringEndsTheParse()
    {
        var input = W + "\"abc };\n" + P + ";";
        Assert.Equal(new[] { (1, 44) }, Positions(PolicySet.Parse(input)));
    }

    [Fact]
    public void LexicalErrorAfterASemicolonDoesNotSkipTheNextPolicy()
    {
        var input = P + ";\n=\n" + P + " when { 1 + };";
        Assert.Equal(new[] { (2, 1), (3, 48) }, Positions(PolicySet.Parse(input)));
    }

    [Fact]
    public void StrayNonBmpCharacterIsOneError()
    {
        var input = P + ";\n\U0001F600 " + P + ";";
        Assert.Equal(new[] { (2, 1) }, Positions(PolicySet.Parse(input)));
    }

    [Fact]
    public async Task StopsAtOneHundredDiagnostics()
    {
        var input = string.Concat(Enumerable.Repeat("permit(;\n", 150));
        // Bounded, so that a recovery loop that does not move forward fails the test instead of hanging it.
        var result = await Task.Run(() => PolicySet.Parse(input)).WaitAsync(TimeSpan.FromSeconds(10));
        var positions = Positions(result);
        Assert.Equal(Enumerable.Range(1, 100).Select(line => (line, 8)).ToArray(), positions);
    }

    [Fact]
    public void AcceptsBracketLevel100()
    {
        var input = W + new string('(', 100) + "true" + new string(')', 100) + " };";
        Assert.True(PolicySet.Parse(input).IsSuccess);
    }

    [Fact]
    public void AcceptsFourUnaryOperators()
    {
        Assert.Equal("(! (! (! (! true))))", ParseCondition("!!!!true"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("// only a comment\n")]
    public void EmptyTextHasNoPolicies(string input)
    {
        var result = PolicySet.Parse(input);
        Assert.True(result.IsSuccess);
        Assert.Empty(result.Value!.Policies);
    }

    [Fact]
    public void PolicyIdsFollowThePosition()
    {
        var result = PolicySet.Parse(P + ";\n@id(\"x\") " + P + ";\n" + P + ";");
        Assert.True(result.IsSuccess);
        Assert.Equal(["policy0", "policy1", "policy2"], result.Value!.Policies.Select(p => p.Id));
    }

    [Fact]
    public void NullTextThrows()
    {
        Assert.Throws<ArgumentNullException>(() => PolicySet.Parse(null!));
    }

    // Positions are not part of the syntax records: the same text at another place gives equal nodes. Whole Policy
    // records are not compared, because their list properties compare by reference.
    [Fact]
    public void ParsingTheSameTextAtAnotherPlaceGivesEqualNodes()
    {
        const string Text = "permit(principal, action, resource) when { context.ok && !(1 + 2 == 3) };";
        var first = PolicySet.Parse(Text).Value!.Policies[0];
        var second = PolicySet.Parse("\n  " + Text).Value!.Policies[0];
        Assert.Equal(first.Principal, second.Principal);
        Assert.Equal(first.Resource, second.Resource);
        Assert.Equal(first.Conditions[0], second.Conditions[0]);
    }

    // Cedar language 4.4 (RFC 71): one optional trailing comma; the policy is the same as without it.
    [Theory]
    [InlineData(
        "permit(principal, action, resource,);",
        "permit(principal, action, resource);")]
    [InlineData(
        "permit(principal, action in [Action::\"a\", Action::\"b\",], resource);",
        "permit(principal, action in [Action::\"a\", Action::\"b\"], resource);")]
    [InlineData(
        "permit(principal, action, resource) when { [1, 2,].contains(1) };",
        "permit(principal, action, resource) when { [1, 2].contains(1) };")]
    [InlineData(
        "permit(principal, action, resource) when { {a: 1, \"b\": 2,} == context };",
        "permit(principal, action, resource) when { {a: 1, \"b\": 2} == context };")]
    [InlineData(
        "permit(principal, action, resource) when { [1].contains(1,) };",
        "permit(principal, action, resource) when { [1].contains(1) };")]
    [InlineData(
        "permit(principal, action, resource) when { ip(\"10.0.0.1\",).isLoopback() };",
        "permit(principal, action, resource) when { ip(\"10.0.0.1\").isLoopback() };")]
    public void AcceptsOneTrailingComma(string withComma, string without)
    {
        var result = PolicySet.Parse(withComma);
        Assert.True(result.IsSuccess, result.Diagnostics.FirstOrDefault()?.ToString());
        Assert.Equal(PolicySet.Parse(without).Value!.ToJson(), result.Value!.ToJson());
    }

    [Theory]
    [InlineData("doubled comma in a set", W + "[1,,2] };", 1, 47, "expected an expression, found ','")]
    [InlineData("lone comma in a set", W + "[,] };", 1, 45, "expected an expression, found ','")]
    [InlineData("lone comma in a record", W + "{,} };", 1, 45, "expected an identifier, found ','")]
    [InlineData("lone comma in a function call", W + "f(,) };", 1, 46, "expected an expression, found ','")]
    [InlineData("lone comma in a method call", W + "[1].contains(,) };", 1, 57, "expected an expression, found ','")]
    [InlineData("lone comma in an action list", "permit(principal, action in [,], resource);", 1, 30, "expected an identifier, found ','")]
    [InlineData("doubled comma after the scope", "permit(principal, action, resource,,);", 1, 36, "expected ')', found ','")]
    [InlineData("resource is required", "permit(principal, action,);", 1, 26, "expected 'resource', found ')'")]
    public void RejectsMisplacedCommas(string id, string input, int line, int column, string message)
    {
        var result = PolicySet.Parse(input);
        Assert.False(result.IsSuccess, id);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal((line, column, message), (diagnostic.Line, diagnostic.Column, diagnostic.Message));
    }

    private static string ParseCondition(string expr)
    {
        var result = PolicySet.Parse(W + expr + " };");
        Assert.True(result.IsSuccess, result.Diagnostics.FirstOrDefault()?.ToString());
        var policy = Assert.Single(result.Value!.Policies);
        return SyntaxPrinter.Print(Assert.Single(policy.Conditions).Body);
    }
}
