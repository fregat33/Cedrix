using System.Runtime.CompilerServices;

namespace Cedrix.Syntax;

/// <summary>
/// Where the nodes of parsed policies are in their text: a side table keyed by reference, so that the syntax records
/// and their equality know nothing of positions.
/// </summary>
internal sealed class SourceMap(List<(object Node, int Offset)> entries, string text)
{
    // The lookup, built on the first PositionOf and published once: the dictionary and the line starts together.
    private Index? index;

    /// <summary>The map of policies without a source text.</summary>
    public static SourceMap Empty { get; } = new([], "");

    /// <summary>
    /// The position of a <see cref="Policy"/> (its effect keyword), an <see cref="Expr"/> or an
    /// <see cref="EntityReference"/> (its first token), or null when none is recorded. An entity literal built around
    /// a parsed reference, as for a scope, has the position of the reference.
    /// </summary>
    public SourcePosition? PositionOf(object node)
    {
        var built = index ?? BuildIndex();
        var offsets = built.Offsets;
        if (!offsets.TryGetValue(node, out var offset)
            && !(node is EntityLiteral literal && offsets.TryGetValue(literal.Entity, out offset)))
        {
            return null;
        }
        var lineStarts = built.LineStarts;
        var found = Array.BinarySearch(lineStarts, offset);
        var line = found >= 0 ? found : ~found - 1;
        return new SourcePosition(line + 1, offset - lineStarts[line] + 1);
    }

    // Two threads may both build it; the results are equal and one wins.
    private Index BuildIndex()
    {
        var offsets = new Dictionary<object, int>(entries.Count, ByReferenceComparer.Instance);
        foreach (var (node, offset) in entries)
        {
            offsets[node] = offset;
        }
        var built = new Index(offsets, PolicyParser.LineStarts(text));
        return Interlocked.CompareExchange(ref index, built, null) ?? built;
    }

    private sealed class Index(Dictionary<object, int> offsets, int[] lineStarts)
    {
        public Dictionary<object, int> Offsets { get; } = offsets;

        public int[] LineStarts { get; } = lineStarts;
    }
}

/// <summary>
/// Recursive-descent parser for Cedar policy text (ADR-002). Each grammar method is named after its production of
/// spec/docs/_policies/syntax-grammar.md. After a syntax error the parser resumes at the next policy, so that one parse
/// reports every syntax error of the text, in source order, at most <see cref="MaxDiagnostics"/>.
/// </summary>
internal sealed class PolicyParser
{
    // At most 100 nested brackets inside a condition: Cedrix choice.
    private const int MaxNesting = 100;

    // At most 100 diagnostics per text; parsing stops at the 100th.
    private const int MaxDiagnostics = 100;

    // spec/docs/_policies/syntax-grammar.md, "Unary": ['!' | '-']x4 Member.
    private const int MaxUnaryOperators = 4;

    // spec/docs/_policies/syntax-grammar.md, "RESERVED".
    private static readonly HashSet<string> Reserved =
        new(StringComparer.Ordinal) { "true", "false", "if", "then", "else", "in", "like", "has", "is", "__cedar" };

    // The nodes created since the current condition began; an upper bound of the depth of its tree.
    private int nodeCount;

    private readonly string text;
    private readonly Lexer lexer;

    // The start offset of every node created, by reference: records with equal content are distinct nodes.
    private readonly List<(object Node, int Offset)> offsets;
    private Token current;
    private Token? peeked;
    private int nesting;

    // Brackets '(', '[', '{' opened minus closed by the tokens consumed since the start of the current policy.
    private int depth;

    // True while 'current' is a token already consumed: the lexer failed while reading the token after it.
    private bool stale = true;

    // True when the last SyntaxError came from the lexer.
    private bool lexical;

    private PolicyParser(string text)
    {
        this.text = text;
        lexer = new Lexer(text);
        offsets = new(text.Length / 10);
    }

    /// <summary>
    /// Parses every policy of <paramref name="text"/>, or returns every syntax error found, in source order, at most
    /// <see cref="MaxDiagnostics"/>. The first is the error a parse stopping at the first error would report.
    /// <paramref name="source"/> says where the nodes of the policies are; it is empty on failure.
    /// </summary>
    public static Result<IReadOnlyList<Policy>> ParsePolicies(string text, out SourceMap source)
    {
        var parser = new PolicyParser(text);
        var policies = new List<Policy>();
        var errors = new List<SyntaxError>();
        var recovering = false;
        var floor = 0;
        var start = 0;
        while (true)
        {
            try
            {
                if (recovering)
                {
                    parser.Recover(floor);
                    recovering = false;
                }
                else if (parser.stale)
                {
                    parser.current = parser.Lex();
                    parser.stale = false;
                }
                if (parser.current.Kind == TokenKind.EndOfInput)
                {
                    break;
                }
                start = parser.current.Offset;
                parser.depth = 0;
                parser.nesting = 0;
                // Policy ids by position among all statements of the text, static policies and templates: Cedrix choice.
                policies.Add(parser.ParsePolicy("policy" + policies.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            }
            catch (SyntaxError error)
            {
                // Errors come in source order; one at the offset of an earlier one adds nothing.
                if (errors.Count == 0 || error.Offset > errors[^1].Offset)
                {
                    errors.Add(error);
                    if (errors.Count == MaxDiagnostics)
                    {
                        break;
                    }
                }
                // After a lexical error the bad characters belong to the next policy: any policy start after them
                // resumes. After a parse error a policy start resumes only past the start of the failed policy,
                // so that every round moves forward.
                floor = parser.lexical ? error.Offset + 1 : Math.Max(start + 1, error.Offset);
                parser.lexical = false;
                parser.nesting = 0;
                recovering = true;
            }
        }
        source = errors.Count == 0 ? new SourceMap(parser.offsets, text) : SourceMap.Empty;
        return errors.Count == 0
            ? Result<IReadOnlyList<Policy>>.Success(policies.AsReadOnly())
            : Result<IReadOnlyList<Policy>>.Failure(ToDiagnostics(text, errors));
    }

    // Skips tokens up to the next ';' and moves past it, or up to a token that starts a policy ('@', 'permit',
    // 'forbid') at bracket depth 0, whichever comes first. Tokens before 'floor' are skipped unconditionally.
    // Throws when the lexer fails; the caller records the error and recovers again.
    private void Recover(int floor)
    {
        if (stale)
        {
            current = Lex();
            stale = false;
        }
        while (current.Kind != TokenKind.EndOfInput)
        {
            if (current.Offset >= floor)
            {
                if (current.Kind == TokenKind.Semicolon)
                {
                    Advance();
                    return;
                }
                if (depth <= 0 && (current.Kind == TokenKind.At || IsKeyword("permit") || IsKeyword("forbid")))
                {
                    return;
                }
            }
            Advance();
        }
    }

    // spec/docs/_policies/syntax-grammar.md, "Policy": {Annotation} Effect '(' Scope ')' {Conditions} ';'
    private Policy ParsePolicy(string id)
    {
        var annotations = new List<Annotation>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        while (current.Kind == TokenKind.At)
        {
            annotations.Add(ParseAnnotation(keys));
        }
        var effectOffset = current.Offset;
        var effect = ParseEffect();
        Expect(TokenKind.LeftParen, "'('");
        var (principal, action, resource) = ParseScope();
        Expect(TokenKind.RightParen, "')'");
        var conditions = new List<Condition>();
        var largestCondition = 0;
        while (IsKeyword("when") || IsKeyword("unless"))
        {
            conditions.Add(ParseCondition());
            largestCondition = Math.Max(largestCondition, nodeCount);
        }
        if (conditions.Count + largestCondition > ExprDepth.Max + 1 && ClausesTooDeep(conditions))
        {
            throw new SyntaxError(effectOffset, "nesting too deep");
        }
        if (current.Kind != TokenKind.Semicolon)
        {
            throw Error(current, "expected 'when', 'unless' or ';', found " + Describe(current));
        }
        Advance();
        return Located(
            new Policy(id, effect, annotations.AsReadOnly(), principal, action, resource, conditions.AsReadOnly()),
            effectOffset);
    }

    // spec/docs/_policies/syntax-grammar.md, "Annotation": '@' ANYIDENT ( '('STR')' )?
    // Without a value the value is "" (spec/docs/_policies/syntax-policy.md, "Annotations").
    private Annotation ParseAnnotation(HashSet<string> keys)
    {
        var at = Advance();
        if (current.Kind != TokenKind.Identifier)
        {
            throw Error(current, "expected an annotation name, found " + Describe(current));
        }
        var key = Advance().Text;
        if (!keys.Add(key))
        {
            // A duplicate annotation key is an error at the second '@': Cedrix choice.
            throw Error(at, "duplicate annotation '@" + key + "'");
        }
        var value = "";
        if (current.Kind == TokenKind.LeftParen)
        {
            Advance();
            value = ParseStr();
            Expect(TokenKind.RightParen, "')'");
        }
        return new Annotation(key, value);
    }

    // spec/docs/_policies/syntax-grammar.md, "Effect": 'permit' | 'forbid'
    private Effect ParseEffect()
    {
        if (IsKeyword("permit"))
        {
            Advance();
            return Effect.Permit;
        }
        if (IsKeyword("forbid"))
        {
            Advance();
            return Effect.Forbid;
        }
        throw Error(current, "expected 'permit' or 'forbid', found " + Describe(current));
    }

    // spec/docs/_policies/syntax-grammar.md, "Scope": Principal ',' Action ',' Resource
    // Trailing comma: spec/rfcs/0071-trailing-commas.md, "Cedar Policy Grammar" (scopes), and
    // spec/docs/_other/doc-history.md (language 4.4): one optional ',' after the resource, before ')'.
    private (ScopeConstraint Principal, ActionConstraint Action, ScopeConstraint Resource) ParseScope()
    {
        var principal = ParsePrincipal();
        Expect(TokenKind.Comma, "','");
        var action = ParseAction();
        Expect(TokenKind.Comma, "','");
        var resource = ParseResource();
        if (current.Kind == TokenKind.Comma)
        {
            Advance();
        }
        return (principal, action, resource);
    }

    // spec/docs/_policies/syntax-grammar.md, "Principal":
    // 'principal' [(['is' PATH] ['in' (Entity | '?principal')]) | ('==' (Entity | '?principal'))]
    private ScopeConstraint ParsePrincipal() => ParsePrincipalOrResource("principal");

    // spec/docs/_policies/syntax-grammar.md, "Resource":
    // 'resource' [(['is' PATH] ['in' (Entity | '?resource')]) | ('==' (Entity | '?resource'))]
    private ScopeConstraint ParseResource() => ParsePrincipalOrResource("resource");

    private ScopeConstraint ParsePrincipalOrResource(string keyword)
    {
        ExpectKeyword(keyword);
        if (current.Kind == TokenKind.EqualEqual)
        {
            Advance();
            return ParseEntityOrSlot(keyword, ScopeConstraintKind.Equal, null);
        }
        IReadOnlyList<string>? type = null;
        if (IsKeyword("is"))
        {
            Advance();
            type = ParsePath();
        }
        if (IsKeyword("in"))
        {
            Advance();
            return ParseEntityOrSlot(keyword, type is null ? ScopeConstraintKind.In : ScopeConstraintKind.IsIn, type);
        }
        return new ScopeConstraint(type is null ? ScopeConstraintKind.Any : ScopeConstraintKind.Is, type, null);
    }

    // spec/docs/_policies/syntax-grammar.md, "Principal" and "Resource": (Entity | '?principal') in the principal
    // scope, (Entity | '?resource') in the resource scope.
    private ScopeConstraint ParseEntityOrSlot(string keyword, ScopeConstraintKind kind, IReadOnlyList<string>? type)
    {
        if (current.Kind != TokenKind.Slot)
        {
            return new ScopeConstraint(kind, type, ParseEntity());
        }
        if (current.Text != "?" + keyword)
        {
            throw new SyntaxError(current.Offset, "the slot '" + current.Text + "' is not allowed in the " + keyword + " scope");
        }
        Advance();
        return new ScopeConstraint(kind, type, null) { IsSlot = true };
    }

    // spec/docs/_policies/syntax-grammar.md, "Action": 'action' [( '==' Entity | 'in' ('[' EntList ']' | Entity) )]
    private ActionConstraint ParseAction()
    {
        ExpectKeyword("action");
        if (current.Kind == TokenKind.EqualEqual)
        {
            Advance();
            return new ActionConstraint(ActionConstraintKind.Equal, new[] { ParseEntity() }.AsReadOnly());
        }
        if (IsKeyword("in"))
        {
            Advance();
            if (current.Kind == TokenKind.LeftBracket)
            {
                Advance();
                var entities = ParseEntList();
                Expect(TokenKind.RightBracket, "']'");
                return new ActionConstraint(ActionConstraintKind.InSet, entities);
            }
            return new ActionConstraint(ActionConstraintKind.In, new[] { ParseEntity() }.AsReadOnly());
        }
        return new ActionConstraint(ActionConstraintKind.Any, Array.Empty<EntityReference>());
    }

    // spec/docs/_policies/syntax-grammar.md, "EntList": Entity {',' Entity}.
    // Deviation: an empty list is accepted, because corpus policies contain `action in []` (no source).
    // Trailing comma: spec/rfcs/0071-trailing-commas.md, "Cedar Policy Grammar" (EntList), and
    // spec/docs/_other/doc-history.md (language 4.4): one optional ',' before ']'.
    private IReadOnlyList<EntityReference> ParseEntList()
    {
        if (current.Kind == TokenKind.RightBracket)
        {
            return Array.Empty<EntityReference>();
        }
        var entities = new List<EntityReference> { ParseEntity() };
        while (current.Kind == TokenKind.Comma)
        {
            Advance();
            if (current.Kind == TokenKind.RightBracket)
            {
                break;
            }
            entities.Add(ParseEntity());
        }
        return entities.AsReadOnly();
    }

    // spec/docs/_policies/syntax-grammar.md, "Entity": Path '::' STR
    private EntityReference ParseEntity()
    {
        var start = current.Offset;
        var path = new List<string> { ParseIdent() };
        while (true)
        {
            Expect(TokenKind.DoubleColon, "'::'");
            if (current.Kind == TokenKind.String)
            {
                return Located(new EntityReference(path.AsReadOnly(), ParseStr()), start);
            }
            path.Add(ParseIdent());
        }
    }

    // spec/docs/_policies/syntax-grammar.md, "Path": IDENT {'::' IDENT}
    private IReadOnlyList<string> ParsePath()
    {
        var path = new List<string> { ParseIdent() };
        while (current.Kind == TokenKind.DoubleColon)
        {
            Advance();
            path.Add(ParseIdent());
        }
        return path.AsReadOnly();
    }

    // The clauses are joined into one conjunction: its depth is the deepest condition plus one level per join.
    private static bool ClausesTooDeep(List<Condition> conditions)
    {
        var limit = ExprDepth.Max - (conditions.Count - 1);
        foreach (var condition in conditions)
        {
            if (ExprDepth.Exceeds(condition.Body, limit))
            {
                return true;
            }
        }
        return false;
    }

    // spec/docs/_policies/syntax-grammar.md, "Condition": ('when' | 'unless') '{' Expr '}'
    // The braces of the clause do not count towards the nesting limit: Cedrix choice.
    private Condition ParseCondition()
    {
        var kind = IsKeyword("when") ? ConditionKind.When : ConditionKind.Unless;
        Advance();
        var brace = current;
        Expect(TokenKind.LeftBrace, "'{'");
        nodeCount = 0;
        var body = ParseExpr();
        // A chain such as 'a || b || c' or 'x.a.b.c' nests without a bracket and without recursion here.
        // The depth of a tree is at most its node count, so only a condition with more nodes than the limit is walked.
        if (nodeCount > ExprDepth.Max && ExprDepth.Exceeds(body, ExprDepth.Max))
        {
            throw Error(brace, "nesting too deep");
        }
        Expect(TokenKind.RightBrace, "'}'");
        return new Condition(kind, body);
    }

    // spec/docs/_policies/syntax-grammar.md, "Expr": Or | 'if' Expr 'then' Expr 'else' Expr
    private Expr ParseExpr()
    {
        // 'if' nests without brackets; guard the stack so that deep input yields a diagnostic, not a crash.
        if (!StackGuard.TryEnsureSufficientExecutionStack())
        {
            throw Error(current, "nesting too deep");
        }
        if (IsKeyword("if"))
        {
            var start = Advance().Offset;
            var condition = ParseExpr();
            ExpectKeyword("then");
            var then = ParseExpr();
            ExpectKeyword("else");
            var otherwise = ParseExpr();
            return Located<Expr>(new IfExpr(condition, then, otherwise), start);
        }
        return ParseOr();
    }

    // spec/docs/_policies/syntax-grammar.md, "Or": And {'||' And}, left-associative.
    private Expr ParseOr()
    {
        var start = current.Offset;
        var left = ParseAnd();
        while (current.Kind == TokenKind.OrOr)
        {
            Advance();
            left = Located(new BinaryExpr(BinaryOperator.Or, left, ParseAnd()), start);
        }
        return left;
    }

    // spec/docs/_policies/syntax-grammar.md, "And": Relation {'&&' Relation}, left-associative.
    private Expr ParseAnd()
    {
        var start = current.Offset;
        var left = ParseRelation();
        while (current.Kind == TokenKind.AndAnd)
        {
            Advance();
            left = Located(new BinaryExpr(BinaryOperator.And, left, ParseRelation()), start);
        }
        return left;
    }

    // spec/docs/_policies/syntax-grammar.md, "Relation":
    // Add [RELOP Add] | Add 'has' (IDENT | STR) | Add 'like' PAT | Add 'is' Path ('in' Add)?
    // 'has' takes a dotted IDENT path too (spec/docs/_policies/syntax-operators.md, "has").
    private Expr ParseRelation()
    {
        var start = current.Offset;
        var left = ParseAdd();
        if (ParseRelop() is { } op)
        {
            return Located(new BinaryExpr(op, left, ParseAdd()), start);
        }
        if (IsKeyword("has"))
        {
            Advance();
            var attributes = new List<string>();
            if (current.Kind == TokenKind.String)
            {
                attributes.Add(ParseStr());
            }
            else
            {
                attributes.Add(ParseIdent());
                while (current.Kind == TokenKind.Dot)
                {
                    Advance();
                    attributes.Add(ParseIdent());
                }
            }
            return Located(new HasExpr(left, attributes.AsReadOnly()), start);
        }
        if (IsKeyword("like"))
        {
            Advance();
            return Located(new LikeExpr(left, ParsePat()), start);
        }
        if (IsKeyword("is"))
        {
            Advance();
            var type = ParsePath();
            Expr? inExpr = null;
            if (IsKeyword("in"))
            {
                Advance();
                inExpr = ParseAdd();
            }
            return Located(new IsExpr(left, type, inExpr), start);
        }
        return left;
    }

    // spec/docs/_policies/syntax-grammar.md, "RELOP": '<' | '<=' | '>=' | '>' | '!=' | '==' | 'in'
    // Consumes the operator when there is one.
    private BinaryOperator? ParseRelop()
    {
        BinaryOperator? op = current.Kind switch
        {
            TokenKind.Less => BinaryOperator.Less,
            TokenKind.LessEqual => BinaryOperator.LessEqual,
            TokenKind.Greater => BinaryOperator.Greater,
            TokenKind.GreaterEqual => BinaryOperator.GreaterEqual,
            TokenKind.NotEqual => BinaryOperator.NotEqual,
            TokenKind.EqualEqual => BinaryOperator.Equal,
            TokenKind.Identifier when current.Text == "in" => BinaryOperator.In,
            _ => null,
        };
        if (op is not null)
        {
            Advance();
        }
        return op;
    }

    // spec/docs/_policies/syntax-grammar.md, "Add": Mult {('+' | '-') Mult}, left-associative.
    private Expr ParseAdd()
    {
        var start = current.Offset;
        var left = ParseMult();
        while (current.Kind is TokenKind.Plus or TokenKind.Minus)
        {
            var op = Advance().Kind == TokenKind.Plus ? BinaryOperator.Add : BinaryOperator.Subtract;
            left = Located(new BinaryExpr(op, left, ParseMult()), start);
        }
        return left;
    }

    // spec/docs/_policies/syntax-grammar.md, "Mult": Unary { '*' Unary}, left-associative.
    private Expr ParseMult()
    {
        var start = current.Offset;
        var left = ParseUnary();
        while (current.Kind == TokenKind.Star)
        {
            Advance();
            left = Located(new BinaryExpr(BinaryOperator.Multiply, left, ParseUnary()), start);
        }
        return left;
    }

    // spec/docs/_policies/syntax-grammar.md, "Unary": ['!' | '-']x4 Member. A fifth operator is an error.
    // A '-' directly followed by an INT belongs to the literal ("INT": '-'? ['0'-'9']+): Cedrix choice.
    private Expr ParseUnary()
    {
        List<Token>? operators = null;
        while (current.Kind == TokenKind.Bang || (current.Kind == TokenKind.Minus && !IsNegativeLiteral()))
        {
            operators ??= new List<Token>(MaxUnaryOperators);
            if (operators.Count == MaxUnaryOperators)
            {
                throw Error(current, "more than four unary operators in a row");
            }
            operators.Add(Advance());
        }
        var operand = ParseMember();
        if (operators is not null)
        {
            for (var i = operators.Count - 1; i >= 0; i--)
            {
                var op = operators[i].Kind == TokenKind.Bang ? UnaryOperator.Not : UnaryOperator.Negate;
                operand = Located(new UnaryExpr(op, operand), operators[i].Offset);
            }
        }
        return operand;
    }

    // spec/docs/_policies/syntax-grammar.md, "Member": Primary {Access}
    private Expr ParseMember()
    {
        var start = current.Offset;
        var expr = ParsePrimary();
        while (current.Kind is TokenKind.Dot or TokenKind.LeftBracket)
        {
            expr = Located(ParseAccess(expr), start);
        }
        return expr;
    }

    // spec/docs/_policies/syntax-grammar.md, "Access": '.' IDENT ['(' [ExprList] ')'] | '[' STR ']'
    // x["a"] and x.a are the same (spec/docs/_policies/syntax-entity.md).
    private Expr ParseAccess(Expr target)
    {
        if (current.Kind == TokenKind.Dot)
        {
            Advance();
            var name = ParseIdent();
            if (current.Kind != TokenKind.LeftParen)
            {
                return new AttributeAccessExpr(target, name);
            }
            var arguments = ParseArguments();
            return new MethodCallExpr(target, name, arguments);
        }
        OpenBracket();
        var key = ParseStr();
        Expect(TokenKind.RightBracket, "']'");
        CloseBracket();
        return new AttributeAccessExpr(target, key);
    }

    // spec/docs/_policies/syntax-grammar.md, "Primary":
    // LITERAL | VAR | Entity | ExtFun '(' [ExprList] ')' | '(' Expr ')' | '[' [ExprList] ']' | '{' [RecInits] '}'
    private Expr ParsePrimary()
    {
        var start = current.Offset;
        switch (current.Kind)
        {
            case TokenKind.Integer:
            case TokenKind.Minus when IsNegativeLiteral():
                return Located(ParseInt(), start);
            case TokenKind.String:
                return Located<Expr>(new StringLiteral(ParseStr()), start);
            case TokenKind.LeftParen:
                {
                    OpenBracket();
                    var inner = ParseExpr();
                    Expect(TokenKind.RightParen, "')'");
                    CloseBracket();
                    return inner;
                }
            case TokenKind.LeftBracket:
                {
                    OpenBracket();
                    var elements = current.Kind == TokenKind.RightBracket ? Array.Empty<Expr>() : ParseExprList(TokenKind.RightBracket);
                    Expect(TokenKind.RightBracket, "']'");
                    CloseBracket();
                    return Located<Expr>(new SetExpr(elements), start);
                }
            case TokenKind.LeftBrace:
                {
                    OpenBracket();
                    var entries = current.Kind == TokenKind.RightBrace ? Array.Empty<RecordEntry>() : ParseRecInits();
                    Expect(TokenKind.RightBrace, "'}'");
                    CloseBracket();
                    return Located<Expr>(new RecordExpr(entries), start);
                }
            case TokenKind.Identifier:
                // spec/docs/_policies/syntax-grammar.md, "BOOL" and "VAR".
                switch (current.Text)
                {
                    case "true":
                        Advance();
                        return Located<Expr>(new BoolLiteral(true), start);
                    case "false":
                        Advance();
                        return Located<Expr>(new BoolLiteral(false), start);
                }
                if (ParseVar() is { } variable)
                {
                    return Located<Expr>(new VariableExpr(variable), start);
                }
                return Located(ParseEntityOrExtFun(), start);
            default:
                throw Error(current, "expected an expression, found " + Describe(current));
        }
    }

    // spec/docs/_policies/syntax-grammar.md, "VAR": 'principal' | 'action' | 'resource' | 'context'.
    // A VAR name followed by '::' starts a Path instead. Consumes the variable when there is one.
    private Variable? ParseVar()
    {
        Variable? variable = current.Text switch
        {
            "principal" => Variable.Principal,
            "action" => Variable.Action,
            "resource" => Variable.Resource,
            "context" => Variable.Context,
            _ => null,
        };
        if (variable is null || Peek().Kind == TokenKind.DoubleColon)
        {
            return null;
        }
        Advance();
        return variable;
    }

    // spec/docs/_policies/syntax-grammar.md, "Entity": Path '::' STR, and "ExtFun": [Path '::'] IDENT,
    // followed by '(' [ExprList] ')' in "Primary". The parser does not know function names: Cedrix choice.
    private Expr ParseEntityOrExtFun()
    {
        var start = current.Offset;
        var path = new List<string> { ParseIdent() };
        while (current.Kind == TokenKind.DoubleColon)
        {
            Advance();
            if (current.Kind == TokenKind.String)
            {
                nodeCount++; // the wrapper is a node of its own: the node count must bound the depth
                return new EntityLiteral(Located(new EntityReference(path.AsReadOnly(), ParseStr()), start));
            }
            path.Add(ParseIdent());
        }
        if (current.Kind != TokenKind.LeftParen)
        {
            throw Error(current, "expected '::' or '(' after '" + string.Join("::", path) + "', found " + Describe(current));
        }
        nodeCount++; // counted here as well as by the caller: the node count must bound the depth
        return new FunctionCallExpr(path.AsReadOnly(), ParseArguments());
    }

    // '(' [ExprList] ')' of "Access" and "Primary"; the parenthesis counts towards the nesting limit.
    private IReadOnlyList<Expr> ParseArguments()
    {
        OpenBracket();
        var arguments = current.Kind == TokenKind.RightParen ? Array.Empty<Expr>() : ParseExprList(TokenKind.RightParen);
        Expect(TokenKind.RightParen, "')'");
        CloseBracket();
        return arguments;
    }

    // spec/docs/_policies/syntax-grammar.md, "ExprList": Expr {',' Expr}
    // Trailing comma: spec/rfcs/0071-trailing-commas.md, "Cedar Policy Grammar" (ExprList: sets and
    // function/method calls), and spec/docs/_other/doc-history.md (language 4.4): one optional ',' before
    // the closing token (']' of a set, ')' of a call), given as `closer`.
    private IReadOnlyList<Expr> ParseExprList(TokenKind closer)
    {
        var list = new List<Expr> { ParseExpr() };
        while (current.Kind == TokenKind.Comma)
        {
            Advance();
            if (current.Kind == closer)
            {
                break;
            }
            list.Add(ParseExpr());
        }
        return list.AsReadOnly();
    }

    // spec/docs/_policies/syntax-grammar.md, "RecInits": (IDENT | STR) ':' Expr {',' (IDENT | STR) ':' Expr}
    // Trailing comma: spec/rfcs/0071-trailing-commas.md, "Cedar Policy Grammar" (records), and
    // spec/docs/_other/doc-history.md (language 4.4): one optional ',' before '}'. The RFC's RecInits rule
    // omits the final ','?, but its text and example (`{ foo : 1, bar : 3, }`) intend it, so it is accepted.
    private IReadOnlyList<RecordEntry> ParseRecInits()
    {
        var entries = new List<RecordEntry>();
        while (true)
        {
            var key = current.Kind == TokenKind.String ? ParseStr() : ParseIdent();
            Expect(TokenKind.Colon, "':'");
            entries.Add(new RecordEntry(key, ParseExpr()));
            if (current.Kind != TokenKind.Comma)
            {
                return entries.AsReadOnly();
            }
            Advance();
            if (current.Kind == TokenKind.RightBrace)
            {
                return entries.AsReadOnly();
            }
        }
    }

    // spec/docs/_policies/syntax-grammar.md, "IDENT": ANYIDENT - RESERVED
    private string ParseIdent()
    {
        if (current.Kind != TokenKind.Identifier)
        {
            throw Error(current, "expected an identifier, found " + Describe(current));
        }
        if (Reserved.Contains(current.Text))
        {
            throw Error(current, "'" + current.Text + "' is a reserved word and cannot be used as an identifier");
        }
        return Advance().Text;
    }

    // spec/docs/_policies/syntax-grammar.md, "STR". '\*' is not an escape of STR, only of PAT.
    private string ParseStr()
    {
        if (current.Kind != TokenKind.String)
        {
            throw Error(current, "expected a string literal, found " + Describe(current));
        }
        var token = Advance();
        var error = StringDecoder.DecodeString(text, token.Offset + 1, token.Offset + token.Length - 1, out var value);
        if (error is not null)
        {
            throw Error(token, error);
        }
        return value;
    }

    // spec/docs/_policies/syntax-grammar.md, "PAT": STR with '\*' allowed as an escape.
    private IReadOnlyList<PatternElement> ParsePat()
    {
        if (current.Kind != TokenKind.String)
        {
            throw Error(current, "expected a pattern string, found " + Describe(current));
        }
        var token = Advance();
        var error = StringDecoder.DecodePattern(text, token.Offset + 1, token.Offset + token.Length - 1, out var pattern);
        if (error is not null)
        {
            throw Error(token, error);
        }
        return pattern;
    }

    // spec/docs/_policies/syntax-grammar.md, "INT": '-'? ['0'-'9']+. The value lies in -2^63 .. 2^63-1
    // (spec/docs/_policies/syntax-datatypes.md, "Long"); a literal outside is a syntax error: Cedrix choice.
    private Expr ParseInt()
    {
        var start = current;
        var negative = current.Kind == TokenKind.Minus;
        if (negative)
        {
            Advance();
        }
        var digits = Advance().Text;
        var limit = negative ? 9223372036854775808UL : long.MaxValue;
        ulong value = 0;
        foreach (var c in digits)
        {
            var digit = (ulong)(c - '0');
            if (value > (limit - digit) / 10)
            {
                throw Error(start, "integer literal out of range");
            }
            value = value * 10 + digit;
        }
        return new LongLiteral(negative ? (value == 9223372036854775808UL ? long.MinValue : -(long)value) : (long)value);
    }

    // A '-' token directly followed (no character between) by an INT token: Cedrix choice.
    private bool IsNegativeLiteral()
    {
        var next = Peek();
        return next.Kind == TokenKind.Integer && next.Offset == current.Offset + 1;
    }

    // Opens one of '(', '[' or '{' of an expression: Cedrix choice.
    private void OpenBracket()
    {
        if (nesting == MaxNesting)
        {
            throw Error(current, "nesting too deep: more than 100 nested brackets");
        }
        nesting++;
        Advance();
    }

    private void CloseBracket() => nesting--;

    private bool IsKeyword(string keyword) => current.Kind == TokenKind.Identifier && current.Text == keyword;

    private void ExpectKeyword(string keyword)
    {
        if (!IsKeyword(keyword))
        {
            throw Error(current, "expected '" + keyword + "', found " + Describe(current));
        }
        Advance();
    }

    private void Expect(TokenKind kind, string description)
    {
        if (current.Kind != kind)
        {
            throw Error(current, "expected " + description + ", found " + Describe(current));
        }
        Advance();
    }

    private Token Advance()
    {
        var token = current;
        depth += token.Kind switch
        {
            TokenKind.LeftParen or TokenKind.LeftBracket or TokenKind.LeftBrace => 1,
            TokenKind.RightParen or TokenKind.RightBracket or TokenKind.RightBrace => -1,
            _ => 0,
        };
        if (peeked is { } next)
        {
            current = next;
            peeked = null;
        }
        else
        {
            stale = true;
            current = Lex();
            stale = false;
        }
        return token;
    }

    private Token Peek()
    {
        peeked ??= Lex();
        return peeked.Value;
    }

    private Token Lex()
    {
        try
        {
            return lexer.Next();
        }
        catch (SyntaxError)
        {
            lexical = true;
            throw;
        }
    }

    private string Describe(Token token) => token.Kind switch
    {
        TokenKind.EndOfInput => "end of input",
        TokenKind.Identifier => "'" + token.Text + "'",
        TokenKind.Integer => "integer literal",
        TokenKind.String => "string literal",
        _ => "'" + text.Substring(token.Offset, token.Length) + "'",
    };

    // A slot token that the grammar does not allow here (spec/docs/_policies/templates.md: only after '==' or 'in'
    // in the scope) gets one message, whatever was expected in its place.
    private static SyntaxError Error(Token token, string message) => new(
        token.Offset,
        token.Kind == TokenKind.Slot ? "a template slot is allowed only after '==' or 'in' in the principal or resource scope" : message);

    // Records where a new node starts: the offset of its first token.
    private T Located<T>(T node, int offset)
        where T : class
    {
        offsets.Add((node, offset));
        nodeCount++;
        return node;
    }

    // The offset of the first character of every line, by the line ends of ToDiagnostics.
    internal static int[] LineStarts(string text)
    {
        var starts = new List<int> { 0 };
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n' || (text[i] == '\r' && (i + 1 == text.Length || text[i + 1] != '\n')))
            {
                starts.Add(i + 1);
            }
        }
        return starts.ToArray();
    }

    // Positions are 1-based; '\n', '\r\n' and '\r' each end one line; a column counts UTF-16 code units:
    // Cedrix choice. The errors are in increasing offset order, so one forward pass serves them all.
    private static List<Diagnostic> ToDiagnostics(string text, List<SyntaxError> errors)
    {
        var diagnostics = new List<Diagnostic>(errors.Count);
        var line = 1;
        var lineStart = 0;
        var i = 0;
        foreach (var error in errors)
        {
            for (; i < error.Offset && i < text.Length; i++)
            {
                var c = text[i];
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                {
                    continue;
                }
                if (c is '\n' or '\r')
                {
                    line++;
                    lineStart = i + 1;
                }
            }
            diagnostics.Add(new Diagnostic(error.Message, line, error.Offset - lineStart + 1));
        }
        return diagnostics;
    }
}
