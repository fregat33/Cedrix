using Cedrix.Extensions;
using Cedrix.Model;
using Cedrix.Syntax;

namespace Cedrix.Validation;

/// <summary>spec/lean/Cedar/Validation/Typechecker.lean, TypeError: the constructor name and a message.</summary>
internal sealed record TypeError(string Kind, string Message)
{
    /// <summary>Where in the policy text the error is, or null.</summary>
    public SourcePosition? Position { get; init; }
}

/// <summary>spec/lean/Cedar/Validation/Typechecker.lean, Key and Capabilities: <c>(x, .attr a)</c> or <c>(x, .tag t)</c>.</summary>
internal sealed record Capability(Expr Target, string? Attribute, Expr? Tag);

/// <summary>A result of spec/lean/Cedar/Validation/Typechecker.lean, ResultType: a type with capabilities, or an error.</summary>
internal readonly record struct TypeResult(CedarType? Type, IReadOnlyList<Capability> Capabilities, TypeError? Error)
{
    public bool IsError => Error is not null;
}

/// <summary>
/// spec/lean/Cedar/Validation/Typechecker.lean, typeOf, over the syntax tree (Cedrix choice). The surface
/// forms are read as the Lean expressions of the lowering table (Cedrix choice): <c>a != b</c> is
/// <c>!(a == b)</c>, <c>a &gt; b</c> is <c>b &lt; a</c>, <c>a &gt;= b</c> is <c>b &lt;= a</c>, <c>x is T in y</c> is
/// <c>x is T &amp;&amp; x in y</c>, <c>has a.b</c> is <c>extHasAttr</c>, the methods <c>contains</c>,
/// <c>containsAll</c>, <c>containsAny</c>, <c>hasTag</c>, <c>getTag</c> are binary operators, <c>isEmpty</c> is unary,
/// every other method is a call with the receiver as the first argument.
/// The variable <c>action</c> stands for the action entity of the environment
/// (spec/lean/Cedar/Validation/Validator.lean, substituteAction).
/// </summary>
internal sealed class Typechecker
{
    private static readonly IReadOnlyList<Capability> None = [];

    private readonly TypeEnvironment _env;
    private readonly ValidationSchema _schema;
    private readonly SourceMap _source;

    public Typechecker(TypeEnvironment env, SourceMap source)
    {
        _env = env;
        _schema = env.Schema;
        _source = source;
    }

    private static TypeResult Ok(CedarType type, IReadOnlyList<Capability>? c = null) => new(type, c ?? None, null);

    private static TypeResult Err(string kind, string message) => new(null, None, new TypeError(kind, message));

    private static TypeResult UnexpectedType(CedarType t) => Err("unexpectedType", "unexpected type " + t.Show());

    private static TypeResult LubErr(CedarType t1, CedarType t2) =>
        Err("lubErr", "no least upper bound of " + t1.Show() + " and " + t2.Show());

    private static TypeResult UnknownEntity(string type) => Err("unknownEntity", "unknown entity type " + type);

    private static TypeResult ExtensionErr(string name) => Err("extensionErr", "invalid call of extension function " + name);

    private static readonly object BoxedTrue = true;
    private static readonly object BoxedFalse = false;

    private EntityCedarType? _principalType;
    private EntityCedarType? _resourceType;
    private EntityCedarType? _actionType;

    /// <summary>The segments joined by <c>::</c>; a path of one segment is returned as it is.</summary>
    public static string Join(IReadOnlyList<string> path) => path.Count == 1 ? path[0] : string.Join("::", path);

    public static EntityUid Uid(EntityReference e) => new(Join(e.TypePath), e.Id);

    // ----- capabilities -----

    private bool Contains(IReadOnlyList<Capability> c, Capability k)
    {
        for (var i = 0; i < c.Count; i++)
        {
            if (Same(c[i], k))
            {
                return true;
            }
        }
        return false;
    }

    private bool Same(Capability a, Capability b) =>
        a.Attribute == b.Attribute
        && Same(a.Target, b.Target)
        && (a.Tag is null ? b.Tag is null : b.Tag is not null && Same(a.Tag, b.Tag));

    private IReadOnlyList<Capability> Union(IReadOnlyList<Capability> c1, IReadOnlyList<Capability> c2)
    {
        if (c2.Count == 0)
        {
            return c1;
        }
        if (c1.Count == 0)
        {
            return c2;
        }
        List<Capability>? result = null;
        for (var i = 0; i < c2.Count; i++)
        {
            var k = c2[i];
            if (!Contains(c1, k))
            {
                result ??= new List<Capability>(c1);
                result.Add(k);
            }
        }
        return result ?? c1;
    }

    private IReadOnlyList<Capability> Intersect(IReadOnlyList<Capability> c1, IReadOnlyList<Capability> c2)
    {
        if (c1.Count == 0 || c2.Count == 0)
        {
            return None;
        }
        List<Capability>? result = null;
        for (var i = 0; i < c1.Count; i++)
        {
            var k = c1[i];
            if (Contains(c2, k))
            {
                (result ??= []).Add(k);
            }
        }
        return result ?? None;
    }

    // ----- literals and expression equality -----

    /// <summary>
    /// The primitive of a literal expression (spec/lean/Cedar/Spec/Expr.lean, Expr.lit): a bool, a long, a string or
    /// an entity uid; <c>action</c> is the literal action uid (Validator.lean, substituteAction).
    /// </summary>
    private object? Literal(Expr x) => x switch
    {
        BoolLiteral b => b.Value ? BoxedTrue : BoxedFalse,
        LongLiteral l => l.Value,
        StringLiteral s => s.Value,
        EntityLiteral e => Uid(e.Entity),
        VariableExpr { Variable: Variable.Action } => _env.Action,
        _ => null,
    };

    /// <summary>Structural equality of expressions, as the Lean <c>DecidableEq Expr</c> used by capability membership.</summary>
    private bool Same(Expr a, Expr b)
    {
        if (ReferenceEquals(a, b))
        {
            return true;
        }
        if (Literal(a) is { } la)
        {
            return Literal(b) is { } lb && la.Equals(lb);
        }
        return (a, b) switch
        {
            (VariableExpr x, VariableExpr y) => x.Variable == y.Variable,
            (UnaryExpr x, UnaryExpr y) => x.Operator == y.Operator && Same(x.Operand, y.Operand),
            (BinaryExpr x, BinaryExpr y) => x.Operator == y.Operator && Same(x.Left, y.Left) && Same(x.Right, y.Right),
            (AttributeAccessExpr x, AttributeAccessExpr y) => x.Attribute == y.Attribute && Same(x.Target, y.Target),
            (HasExpr x, HasExpr y) => x.Attributes.SequenceEqual(y.Attributes) && Same(x.Target, y.Target),
            (LikeExpr x, LikeExpr y) => x.Pattern.SequenceEqual(y.Pattern) && Same(x.Target, y.Target),
            (IsExpr x, IsExpr y) => x.EntityType.SequenceEqual(y.EntityType) && Same(x.Target, y.Target)
                && (x.In is null ? y.In is null : y.In is not null && Same(x.In, y.In)),
            (IfExpr x, IfExpr y) => Same(x.Condition, y.Condition) && Same(x.Then, y.Then) && Same(x.Else, y.Else),
            (MethodCallExpr x, MethodCallExpr y) => x.Name == y.Name && Same(x.Receiver, y.Receiver) && SameList(x.Arguments, y.Arguments),
            (FunctionCallExpr x, FunctionCallExpr y) => x.Path.SequenceEqual(y.Path) && SameList(x.Arguments, y.Arguments),
            (SetExpr x, SetExpr y) => SameList(x.Elements, y.Elements),
            (RecordExpr x, RecordExpr y) => x.Entries.Count == y.Entries.Count
                && x.Entries.Zip(y.Entries).All(p => p.First.Key == p.Second.Key && Same(p.First.Value, p.Second.Value)),
            _ => false,
        };
    }

    private bool SameList(IReadOnlyList<Expr> a, IReadOnlyList<Expr> b) =>
        a.Count == b.Count && a.Zip(b).All(p => Same(p.First, p.Second));

    // ----- typeOf -----

    /// <summary>
    /// spec/lean/Cedar/Validation/Typechecker.lean, typeOf. An error gets the position of the innermost expression
    /// being typed that has one.
    /// </summary>
    public TypeResult TypeOf(Expr x, IReadOnlyList<Capability> c)
    {
        var result = TypeOfNode(x, c);
        return result.Error is { Position: null } error && _source.PositionOf(x) is { } position
            ? result with { Error = error with { Position = position } }
            : result;
    }

    private TypeResult TypeOfNode(Expr x, IReadOnlyList<Capability> c)
    {
        switch (x)
        {
            case BoolLiteral b:
                return Ok(b.Value ? CedarType.True : CedarType.False);
            case LongLiteral:
                return Ok(CedarType.Int);
            case StringLiteral:
                return Ok(CedarType.String);
            case EntityLiteral e:
                return TypeOfEntityLit(Uid(e.Entity));
            case VariableExpr v:
                return TypeOfVar(v.Variable);
            case IfExpr i:
                return TypeOfIf(i, c);
            case BinaryExpr { Operator: BinaryOperator.And } b:
            {
                var r1 = TypeOf(b.Left, c);
                if (AndLeftDecided(r1, out var decided, out var b1))
                {
                    return decided;
                }
                var r2 = TypeOf(b.Right, Union(c, r1.Capabilities));
                return AndCombine(b1!, r1, r2);
            }
            case BinaryExpr { Operator: BinaryOperator.Or } b:
                return TypeOfOr(b, c);
            case BinaryExpr { Operator: BinaryOperator.NotEqual } b:
            {
                var r = BinaryApp(BinaryOp.Eq, b.Left, b.Right, c);
                return r.IsError ? r : TypeOfNot(r.Type!);
            }
            case BinaryExpr b:
                return TypeOfBinary(b, c);
            case UnaryExpr u:
            {
                var r = TypeOf(u.Operand, c);
                if (r.IsError)
                {
                    return r;
                }
                return u.Operator == UnaryOperator.Not ? TypeOfNot(r.Type!) : TypeOfNeg(r.Type!);
            }
            case AttributeAccessExpr a:
            {
                var r = TypeOf(a.Target, c);
                return r.IsError ? r : TypeOfGetAttr(r.Type!, a.Target, a.Attribute, c);
            }
            case HasExpr h when h.Attributes.Count == 1:
            {
                var r = TypeOf(h.Target, c);
                return r.IsError ? r : TypeOfHasAttr(r.Type!, h.Target, h.Attributes[0], c);
            }
            case HasExpr h:
            {
                var r = TypeOf(h.Target, c);
                return r.IsError ? r : TypeOfExtHasAttr(r.Type!, h.Target, h.Attributes, 0, c);
            }
            case LikeExpr l:
            {
                // Typechecker.lean, typeOfUnaryApp: `.like _, .string`.
                var r = TypeOf(l.Target, c);
                if (r.IsError)
                {
                    return r;
                }
                return r.Type is StringCedarType ? Ok(CedarType.AnyBool) : UnexpectedType(r.Type!);
            }
            case IsExpr { In: null } i:
                return TypeOfIs(i.Target, Join(i.EntityType), c);
            case IsExpr i:
            {
                var r1 = TypeOfIs(i.Target, Join(i.EntityType), c);
                if (AndLeftDecided(r1, out var decided, out var b1))
                {
                    return decided;
                }
                var r2 = BinaryApp(BinaryOp.Mem, i.Target, i.In, Union(c, r1.Capabilities));
                return AndCombine(b1!, r1, r2);
            }
            case MethodCallExpr m:
                return TypeOfMethod(m, c);
            case FunctionCallExpr f:
                return TypeOfCall(Join(f.Path), null, f.Arguments, c);
            case SetExpr s:
                return TypeOfSet(s, c);
            case RecordExpr r:
                return TypeOfRecord(r, c);
            default:
                throw new ArgumentOutOfRangeException(nameof(x), x.GetType().Name);
        }
    }

    /// <summary>
    /// The left operand of <c>&amp;&amp;</c> (typeOfAnd): true when the result is already decided (an error, a
    /// non-boolean or <c>ff</c>); otherwise <paramref name="b1"/> is the left boolean type.
    /// </summary>
    private static bool AndLeftDecided(TypeResult r1, out TypeResult decided, out BoolCedarType? b1)
    {
        b1 = null;
        if (r1.IsError)
        {
            decided = r1;
            return true;
        }
        if (r1.Type is not BoolCedarType b)
        {
            decided = UnexpectedType(r1.Type!);
            return true;
        }
        if (b.Kind == BoolKind.False)
        {
            decided = Ok(CedarType.False);
            return true;
        }
        b1 = b;
        decided = default;
        return false;
    }

    /// <summary>The right operand of <c>&amp;&amp;</c> (typeOfAnd), typed with the capabilities of the left one.</summary>
    private TypeResult AndCombine(BoolCedarType b1, TypeResult r1, TypeResult r2)
    {
        if (r2.IsError)
        {
            return r2;
        }
        if (r2.Type is not BoolCedarType b2)
        {
            return UnexpectedType(r2.Type!);
        }
        return b2.Kind switch
        {
            BoolKind.False => Ok(CedarType.False),
            BoolKind.True => Ok(b1, Union(r1.Capabilities, r2.Capabilities)),
            _ => Ok(CedarType.AnyBool, Union(r1.Capabilities, r2.Capabilities)),
        };
    }

    /// <summary>spec/lean/Cedar/Validation/Typechecker.lean, typeOfLit, for an entity uid.</summary>
    private TypeResult TypeOfEntityLit(EntityUid uid) =>
        _schema.IsValidEntityUid(uid) || _schema.ContainsAction(uid)
            ? Ok(new EntityCedarType(uid.Type))
            : UnknownEntity(uid.Type);

    /// <summary>
    /// spec/lean/Cedar/Validation/Typechecker.lean, typeOfVar; <c>action</c> is typed as the literal action uid
    /// (Validator.lean, substituteAction).
    /// </summary>
    private TypeResult TypeOfVar(Variable v) => v switch
    {
        Variable.Principal => Ok(_principalType ??= new EntityCedarType(_env.Principal)),
        Variable.Action => _schema.IsValidEntityUid(_env.Action) || _schema.ContainsAction(_env.Action)
            ? Ok(_actionType ??= new EntityCedarType(_env.Action.Type))
            : UnknownEntity(_env.Action.Type),
        Variable.Resource => Ok(_resourceType ??= new EntityCedarType(_env.Resource)),
        _ => Ok(_env.Context),
    };

    /// <summary>spec/lean/Cedar/Validation/Typechecker.lean, typeOfIf: a condition typed tt or ff types only the branch taken.</summary>
    private TypeResult TypeOfIf(IfExpr i, IReadOnlyList<Capability> c)
    {
        var r1 = TypeOf(i.Condition, c);
        if (r1.IsError)
        {
            return r1;
        }
        var c1 = r1.Capabilities;
        if (r1.Type is not BoolCedarType b)
        {
            return UnexpectedType(r1.Type!);
        }
        switch (b.Kind)
        {
            case BoolKind.True:
            {
                var r2 = TypeOf(i.Then, Union(c, c1));
                return r2.IsError ? r2 : Ok(r2.Type!, Union(c1, r2.Capabilities));
            }
            case BoolKind.False:
            {
                var r3 = TypeOf(i.Else, c);
                return r3.IsError ? r3 : Ok(r3.Type!, r3.Capabilities);
            }
            default:
            {
                var r2 = TypeOf(i.Then, Union(c, c1));
                if (r2.IsError)
                {
                    return r2;
                }
                var r3 = TypeOf(i.Else, c);
                if (r3.IsError)
                {
                    return r3;
                }
                return Subtyping.Lub(r2.Type!, r3.Type!) is { } t
                    ? Ok(t, Intersect(Union(c1, r2.Capabilities), r3.Capabilities))
                    : LubErr(r2.Type!, r3.Type!);
            }
        }
    }

    /// <summary>
    /// spec/lean/Cedar/Validation/Typechecker.lean, typeOfAnd (with typeOf, <c>.and</c>: the right operand is typed
    /// with the capabilities of the left one).
    /// </summary>
    /// <summary>
    /// spec/lean/Cedar/Validation/Typechecker.lean, typeOfOr (with typeOf, <c>.or</c>: the right operand is typed
    /// with the incoming capabilities only).
    /// </summary>
    private TypeResult TypeOfOr(BinaryExpr b, IReadOnlyList<Capability> c)
    {
        var r1 = TypeOf(b.Left, c);
        if (r1.IsError)
        {
            return r1;
        }
        if (r1.Type is not BoolCedarType b1)
        {
            return UnexpectedType(r1.Type!);
        }
        if (b1.Kind == BoolKind.True)
        {
            return Ok(CedarType.True);
        }
        var r2 = TypeOf(b.Right, c);
        if (r2.IsError)
        {
            return r2;
        }
        if (r2.Type is not BoolCedarType b2)
        {
            return UnexpectedType(r2.Type!);
        }
        if (b1.Kind == BoolKind.False)
        {
            return Ok(b2, r2.Capabilities);
        }
        return b2.Kind switch
        {
            BoolKind.True => Ok(CedarType.True),
            BoolKind.False => Ok(CedarType.AnyBool, r1.Capabilities),
            _ => Ok(CedarType.AnyBool, Intersect(r1.Capabilities, r2.Capabilities)),
        };
    }

    /// <summary>spec/lean/Cedar/Validation/Typechecker.lean, typeOfUnaryApp, <c>.not</c>.</summary>
    private static TypeResult TypeOfNot(CedarType t) => t is BoolCedarType b
        ? Ok(CedarType.Bool(b.Kind switch { BoolKind.True => BoolKind.False, BoolKind.False => BoolKind.True, _ => BoolKind.AnyBool }))
        : UnexpectedType(t);

    /// <summary>spec/lean/Cedar/Validation/Typechecker.lean, typeOfUnaryApp, <c>.neg</c>.</summary>
    private static TypeResult TypeOfNeg(CedarType t) => t is IntCedarType ? Ok(CedarType.Int) : UnexpectedType(t);

    /// <summary>spec/lean/Cedar/Validation/Typechecker.lean, typeOfUnaryApp, <c>.isEmpty</c>.</summary>
    private static TypeResult TypeOfIsEmpty(CedarType t) => t is SetCedarType ? Ok(CedarType.AnyBool) : UnexpectedType(t);

    /// <summary>spec/lean/Cedar/Validation/Typechecker.lean, typeOfUnaryApp, <c>.is ety</c>.</summary>
    private TypeResult TypeOfIs(Expr target, string type, IReadOnlyList<Capability> c)
    {
        var r = TypeOf(target, c);
        if (r.IsError)
        {
            return r;
        }
        return r.Type is EntityCedarType e
            ? Ok(e.EntityType == type ? CedarType.True : CedarType.False)
            : UnexpectedType(r.Type!);
    }

    private enum BinaryOp
    {
        Eq,
        Mem,
        HasTag,
        GetTag,
        Less,
        LessEq,
        Add,
        Sub,
        Mul,
        Contains,
        ContainsAll,
        ContainsAny,
    }

    private TypeResult TypeOfBinary(BinaryExpr b, IReadOnlyList<Capability> c) => b.Operator switch
    {
        BinaryOperator.Equal => BinaryApp(BinaryOp.Eq, b.Left, b.Right, c),
        BinaryOperator.Less => BinaryApp(BinaryOp.Less, b.Left, b.Right, c),
        BinaryOperator.LessEqual => BinaryApp(BinaryOp.LessEq, b.Left, b.Right, c),
        BinaryOperator.Greater => BinaryApp(BinaryOp.Less, b.Right, b.Left, c),
        BinaryOperator.GreaterEqual => BinaryApp(BinaryOp.LessEq, b.Right, b.Left, c),
        BinaryOperator.In => BinaryApp(BinaryOp.Mem, b.Left, b.Right, c),
        BinaryOperator.Add => BinaryApp(BinaryOp.Add, b.Left, b.Right, c),
        BinaryOperator.Subtract => BinaryApp(BinaryOp.Sub, b.Left, b.Right, c),
        BinaryOperator.Multiply => BinaryApp(BinaryOp.Mul, b.Left, b.Right, c),
        _ => throw new ArgumentOutOfRangeException(nameof(b)),
    };

    private TypeResult TypeOfMethod(MethodCallExpr m, IReadOnlyList<Capability> c)
    {
        if (m.Arguments.Count == 1)
        {
            BinaryOp? op = m.Name switch
            {
                "contains" => BinaryOp.Contains,
                "containsAll" => BinaryOp.ContainsAll,
                "containsAny" => BinaryOp.ContainsAny,
                "hasTag" => BinaryOp.HasTag,
                "getTag" => BinaryOp.GetTag,
                _ => null,
            };
            if (op is { } o)
            {
                return BinaryApp(o, m.Receiver, m.Arguments[0], c);
            }
        }
        if (m.Arguments.Count == 0 && m.Name == "isEmpty")
        {
            var r = TypeOf(m.Receiver, c);
            return r.IsError ? r : TypeOfIsEmpty(r.Type!);
        }
        return TypeOfCall(m.Name, m.Receiver, m.Arguments, c);
    }

    /// <summary>spec/lean/Cedar/Validation/Typechecker.lean, typeOf, <c>.binaryApp</c>, and typeOfBinaryApp.</summary>
    private TypeResult BinaryApp(BinaryOp op, Expr x1, Expr x2, IReadOnlyList<Capability> c)
    {
        var r1 = TypeOf(x1, c);
        if (r1.IsError)
        {
            return r1;
        }
        var r2 = TypeOf(x2, c);
        if (r2.IsError)
        {
            return r2;
        }
        var t1 = r1.Type!;
        var t2 = r2.Type!;
        switch (op, t1, t2)
        {
            case (BinaryOp.Eq, _, _):
                return TypeOfEq(t1, t2, x1, x2);
            case (BinaryOp.Mem, EntityCedarType e1, EntityCedarType e2):
                return Ok(CedarType.Bool(TypeOfInEntity(e1.EntityType, e2.EntityType, x1, x2)));
            case (BinaryOp.Mem, EntityCedarType e1, SetCedarType { Element: EntityCedarType e2 }):
                return Ok(CedarType.Bool(TypeOfInSet(e1.EntityType, e2.EntityType, x1, x2)));
            case (BinaryOp.HasTag, EntityCedarType e, StringCedarType):
                return TypeOfHasTag(e.EntityType, x1, x2, c);
            case (BinaryOp.GetTag, EntityCedarType e, StringCedarType):
                return TypeOfGetTag(e.EntityType, x1, x2, c);
            case (BinaryOp.Less or BinaryOp.LessEq, IntCedarType, IntCedarType):
            case (BinaryOp.Less or BinaryOp.LessEq, ExtCedarType { Name: "datetime" }, ExtCedarType { Name: "datetime" }):
            case (BinaryOp.Less or BinaryOp.LessEq, ExtCedarType { Name: "duration" }, ExtCedarType { Name: "duration" }):
                return Ok(CedarType.AnyBool);
            case (BinaryOp.Add or BinaryOp.Sub or BinaryOp.Mul, IntCedarType, IntCedarType):
                return Ok(CedarType.Int);
            case (BinaryOp.Contains, SetCedarType s, _):
                return IfLubThenBool(t2, s.Element);
            case (BinaryOp.ContainsAll or BinaryOp.ContainsAny, SetCedarType s3, SetCedarType s4):
                return IfLubThenBool(s3.Element, s4.Element);
            default:
                return UnexpectedType(t1);
        }
    }

    /// <summary>
    /// spec/lean/Cedar/Validation/Typechecker.lean, typeOfEq: two literals give tt or ff; otherwise a least upper
    /// bound gives anyBool, two entity types without one give ff, anything else is a lubErr.
    /// </summary>
    private TypeResult TypeOfEq(CedarType t1, CedarType t2, Expr x1, Expr x2)
    {
        if (Literal(x1) is { } p1 && Literal(x2) is { } p2)
        {
            return Ok(p1.Equals(p2) ? CedarType.True : CedarType.False);
        }
        if (Subtyping.Lub(t1, t2) is not null)
        {
            return Ok(CedarType.AnyBool);
        }
        return t1 is EntityCedarType && t2 is EntityCedarType ? Ok(CedarType.False) : LubErr(t1, t2);
    }

    /// <summary>spec/lean/Cedar/Validation/Typechecker.lean, entityUID?.</summary>
    private EntityUid? EntityUidOf(Expr x) => Literal(x) as EntityUid;

    /// <summary>spec/lean/Cedar/Validation/Typechecker.lean, actionUID?.</summary>
    private EntityUid? ActionUidOf(Expr x) => EntityUidOf(x) is { } uid && _schema.ContainsAction(uid) ? uid : null;

    /// <summary>spec/lean/Cedar/Validation/Typechecker.lean, typeOfInₑ.</summary>
    private BoolKind TypeOfInEntity(string ety1, string ety2, Expr x1, Expr x2)
    {
        if (ActionUidOf(x1) is { } uid1 && EntityUidOf(x2) is { } uid2)
        {
            return _schema.ActionDescendentOf(uid1, uid2) ? BoolKind.True : BoolKind.False;
        }
        return _schema.DescendentOf(ety1, ety2) ? BoolKind.AnyBool : BoolKind.False;
    }

    /// <summary>spec/lean/Cedar/Validation/Typechecker.lean, typeOfInₛ (with entityUIDs?).</summary>
    private BoolKind TypeOfInSet(string ety1, string ety2, Expr x1, Expr x2)
    {
        if (ActionUidOf(x1) is { } uid1 && x2 is SetExpr set)
        {
            var allUids = true;
            var found = false;
            foreach (var element in set.Elements)
            {
                if (EntityUidOf(element) is not { } u)
                {
                    allUids = false;
                    break;
                }
                found = found || _schema.ActionDescendentOf(uid1, u);
            }
            if (allUids)
            {
                return found ? BoolKind.True : BoolKind.False;
            }
        }
        return _schema.DescendentOf(ety1, ety2) ? BoolKind.AnyBool : BoolKind.False;
    }

    /// <summary>spec/lean/Cedar/Validation/Typechecker.lean, typeOfHasTag.</summary>
    private TypeResult TypeOfHasTag(string ety, Expr x, Expr t, IReadOnlyList<Capability> c)
    {
        if (_schema.EntityTypes.TryGetValue(ety, out var e))
        {
            if (e.Tags is null)
            {
                return Ok(CedarType.False);
            }
            var key = new Capability(x, null, t);
            return Contains(c, key) ? Ok(CedarType.True) : Ok(CedarType.AnyBool, [key]);
        }
        // Action tags are not allowed.
        return _schema.IsActionType(ety) ? Ok(CedarType.False) : UnknownEntity(ety);
    }

    /// <summary>spec/lean/Cedar/Validation/Typechecker.lean, typeOfGetTag.</summary>
    private TypeResult TypeOfGetTag(string ety, Expr x, Expr t, IReadOnlyList<Capability> c)
    {
        if (!_schema.EntityTypes.TryGetValue(ety, out var e))
        {
            return UnknownEntity(ety);
        }
        return e.Tags is { } tags && Contains(c, new Capability(x, null, t))
            ? Ok(tags)
            : Err("tagNotFound", "tag not known to exist on " + ety);
    }

    /// <summary>spec/lean/Cedar/Validation/Typechecker.lean, ifLubThenBool.</summary>
    private static TypeResult IfLubThenBool(CedarType t1, CedarType t2) =>
        Subtyping.Lub(t1, t2) is not null ? Ok(CedarType.AnyBool) : LubErr(t1, t2);

    /// <summary>spec/lean/Cedar/Validation/Typechecker.lean, hasAttrInRecord.</summary>
    private TypeResult HasAttrInRecord(RecordCedarType rty, Expr x, string a, IReadOnlyList<Capability> c, bool knownToExist)
    {
        if (!rty.Attributes.TryGetValue(a, out var q))
        {
            return Ok(CedarType.False);
        }
        var key = new Capability(x, a, null);
        return Contains(c, key) || (q.Required && knownToExist) ? Ok(CedarType.True) : Ok(CedarType.AnyBool, [key]);
    }

    /// <summary>spec/lean/Cedar/Validation/Typechecker.lean, typeOfHasAttr.</summary>
    private TypeResult TypeOfHasAttr(CedarType t, Expr x, string a, IReadOnlyList<Capability> c)
    {
        switch (t)
        {
            case RecordCedarType r:
                return HasAttrInRecord(r, x, a, c, knownToExist: true);
            case EntityCedarType e:
                if (_schema.EntityTypes.TryGetValue(e.EntityType, out var entry))
                {
                    return HasAttrInRecord(entry.Attributes, x, a, c, knownToExist: false);
                }
                // Action attributes are not allowed.
                return _schema.IsActionType(e.EntityType) ? Ok(CedarType.False) : UnknownEntity(e.EntityType);
            default:
                return UnexpectedType(t);
        }
    }

    /// <summary>spec/lean/Cedar/Validation/Typechecker.lean, getAttrInRecord.</summary>
    private TypeResult GetAttrInRecord(CedarType t, RecordCedarType rty, Expr x, string a, IReadOnlyList<Capability> c)
    {
        if (rty.Attributes.TryGetValue(a, out var q) && (q.Required || Contains(c, new Capability(x, a, null))))
        {
            return Ok(q.Type);
        }
        return Err("attrNotFound", "attribute " + a + " not known to exist on " + t.Show());
    }

    /// <summary>spec/lean/Cedar/Validation/Typechecker.lean, typeOfGetAttr.</summary>
    private TypeResult TypeOfGetAttr(CedarType t, Expr x, string a, IReadOnlyList<Capability> c) => t switch
    {
        RecordCedarType r => GetAttrInRecord(t, r, x, a, c),
        EntityCedarType e => _schema.EntityTypes.TryGetValue(e.EntityType, out var entry)
            ? GetAttrInRecord(t, entry.Attributes, x, a, c)
            : UnknownEntity(e.EntityType),
        _ => UnexpectedType(t),
    };

    /// <summary>
    /// spec/lean/Cedar/Validation/Typechecker.lean, typeOfExtHasAttr: the attribute path from index
    /// <paramref name="i"/> on, on <paramref name="x"/> of type <paramref name="t"/>. The result type is a bool.
    /// </summary>
    private TypeResult TypeOfExtHasAttr(CedarType t, Expr x, IReadOnlyList<string> attrs, int i, IReadOnlyList<Capability> c)
    {
        var a = attrs[i];
        var has = TypeOfHasAttr(t, x, a, c);
        if (has.IsError)
        {
            return has;
        }
        var hasKind = has.Type is BoolCedarType hb ? hb.Kind : BoolKind.AnyBool;
        if (i == attrs.Count - 1)
        {
            // Last attribute: its precise boolean type.
            return Ok(CedarType.Bool(hasKind), has.Capabilities);
        }
        if (hasKind == BoolKind.False)
        {
            return Ok(CedarType.False, has.Capabilities);
        }
        var cc = Union(c, has.Capabilities);
        var next = TypeOfGetAttr(t, x, a, cc);
        if (next.IsError)
        {
            return next;
        }
        var rest = TypeOfExtHasAttr(next.Type!, new AttributeAccessExpr(x, a), attrs, i + 1, cc);
        if (rest.IsError)
        {
            return rest;
        }
        var restKind = ((BoolCedarType)rest.Type!).Kind;
        return restKind switch
        {
            BoolKind.False => Ok(CedarType.False),
            BoolKind.True => Ok(CedarType.Bool(hasKind), Union(has.Capabilities, rest.Capabilities)),
            _ => Ok(CedarType.AnyBool, Union(has.Capabilities, rest.Capabilities)),
        };
    }

    /// <summary>spec/lean/Cedar/Validation/Typechecker.lean, typeOf, <c>.set</c>, and typeOfSet.</summary>
    private TypeResult TypeOfSet(SetExpr s, IReadOnlyList<Capability> c)
    {
        var types = new List<CedarType>(s.Elements.Count);
        foreach (var e in s.Elements)
        {
            var r = TypeOf(e, c);
            if (r.IsError)
            {
                return r;
            }
            types.Add(r.Type!);
        }
        if (types.Count == 0)
        {
            return Err("emptySetErr", "empty set literal");
        }
        CedarType? lub = types[0];
        for (var i = 1; i < types.Count && lub is not null; i++)
        {
            lub = Subtyping.Lub(lub, types[i]);
        }
        return lub is not null
            ? Ok(new SetCedarType(lub))
            : Err("incompatibleSetTypes", "incompatible set element types " + string.Join(", ", types.Select(t => t.Show())));
    }

    /// <summary>
    /// spec/lean/Cedar/Validation/Typechecker.lean, typeOf, <c>.record</c>: every attribute is required. A repeated key
    /// keeps its first value (spec/lean/Cedar/Data/Map.lean, make, and List.lean, canonicalize).
    /// </summary>
    private TypeResult TypeOfRecord(RecordExpr r, IReadOnlyList<Capability> c)
    {
        var attrs = new Dictionary<string, QualifiedType>(StringComparer.Ordinal);
        foreach (var entry in r.Entries)
        {
            var t = TypeOf(entry.Value, c);
            if (t.IsError)
            {
                return t;
            }
            attrs.TryAdd(entry.Key, new QualifiedType(t.Type!, true));
        }
        return Ok(new RecordCedarType(attrs));
    }

    /// <summary>spec/lean/Cedar/Validation/Typechecker.lean, typeOf, <c>.call</c>, and typeOfCall.</summary>
    private TypeResult TypeOfCall(string name, Expr? first, IReadOnlyList<Expr> rest, IReadOnlyList<Capability> c)
    {
        // The arguments are the optional first one (the receiver of a method call) followed by the rest; only the
        // count, the first two types and whether every type is an ipaddr are needed below.
        var count = 0;
        CedarType? ty0 = null;
        CedarType? ty1 = null;
        var allIp = true;
        if (first is not null)
        {
            var r = TypeOf(first, c);
            if (r.IsError)
            {
                return r;
            }
            Note(r.Type!, ref count, ref ty0, ref ty1, ref allIp);
        }
        for (var i = 0; i < rest.Count; i++)
        {
            var r = TypeOf(rest[i], c);
            if (r.IsError)
            {
                return r;
            }
            Note(r.Type!, ref count, ref ty0, ref ty1, ref allIp);
        }
        switch (name)
        {
            case "decimal":
                return TypeOfConstructor(name, first, rest, "decimal");
            case "ip":
                return TypeOfConstructor(name, first, rest, "ipaddr");
            case "datetime":
                return TypeOfConstructor(name, first, rest, "datetime");
            case "duration":
                return TypeOfConstructor(name, first, rest, "duration");
            case "lessThan" or "lessThanOrEqual" or "greaterThan" or "greaterThanOrEqual"
                when count == 2 && IsExt(ty0, "decimal") && IsExt(ty1, "decimal"):
            case "isIpv4" or "isIpv6" or "isLoopback" or "isMulticast" when count == 1 && IsExt(ty0, "ipaddr"):
                return Ok(CedarType.AnyBool);
            case "isInRange":
                // Typechecker.lean, typeOfIsInRange: an ipaddr followed by one or more ipaddr.
                return count >= 2 && allIp ? Ok(CedarType.AnyBool) : ExtensionErr(name);
            case "offset" when count == 2 && IsExt(ty0, "datetime") && IsExt(ty1, "duration"):
                return Ok(new ExtCedarType("datetime"));
            case "durationSince" when count == 2 && IsExt(ty0, "datetime") && IsExt(ty1, "datetime"):
                return Ok(new ExtCedarType("duration"));
            case "toDate" when count == 1 && IsExt(ty0, "datetime"):
                return Ok(new ExtCedarType("datetime"));
            case "toTime" when count == 1 && IsExt(ty0, "datetime"):
                return Ok(new ExtCedarType("duration"));
            case "toMilliseconds" or "toSeconds" or "toMinutes" or "toHours" or "toDays"
                when count == 1 && IsExt(ty0, "duration"):
                return Ok(CedarType.Int);
            default:
                // Also a function that the Lean ExtFun does not name (the parser accepts any path): reported.
                return ExtensionErr(name);
        }
    }

    private static void Note(CedarType t, ref int count, ref CedarType? ty0, ref CedarType? ty1, ref bool allIp)
    {
        if (count == 0)
        {
            ty0 = t;
        }
        else if (count == 1)
        {
            ty1 = t;
        }
        count++;
        allIp &= IsExt(t, "ipaddr");
    }

    private static bool IsExt(CedarType? t, string name) => t is ExtCedarType x && x.Name == name;

    /// <summary>spec/lean/Cedar/Validation/Typechecker.lean, typeOfConstructor: one string literal that parses.</summary>
    private static TypeResult TypeOfConstructor(string name, Expr? first, IReadOnlyList<Expr> rest, string type)
    {
        var only = first is null ? (rest.Count == 1 ? rest[0] : null) : (rest.Count == 0 ? first : null);
        return only is StringLiteral s && Parses(type, s.Value) ? Ok(new ExtCedarType(type)) : ExtensionErr(name);
    }

    private static bool Parses(string type, string s) => type switch
    {
        "decimal" => DecimalValue.Parse(s) is not null,
        "ipaddr" => IpAddrValue.Parse(s) is not null,
        "datetime" => DatetimeValue.Parse(s) is not null,
        _ => DurationValue.Parse(s) is not null,
    };
}
