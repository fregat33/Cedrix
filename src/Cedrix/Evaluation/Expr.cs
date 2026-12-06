using Cedrix.Model;
using Cedrix.Syntax;

namespace Cedrix.Evaluation;

// The lowered expression tree. It mirrors spec/lean/Cedar/Spec/Expr.lean, Expr, constructor by constructor
// (Cedrix choice: the evaluator has its own tree; the syntax tree stays close to the surface syntax).

/// <summary>A variable. Source: spec/lean/Cedar/Spec/Expr.lean, Var.</summary>
internal enum Var
{
    Principal,
    Action,
    Resource,
    Context,
}

/// <summary>The kind of a unary operator. Source: spec/lean/Cedar/Spec/Expr.lean, UnaryOp.</summary>
internal enum UnaryOpKind
{
    Not,
    Neg,
    IsEmpty,
    Like,
    Is,
}

/// <summary>
/// A unary operator. Source: spec/lean/Cedar/Spec/Expr.lean, UnaryOp (<c>not neg isEmpty like is</c>).
/// </summary>
/// <param name="Kind">The operator.</param>
/// <param name="Pattern">The pattern of <c>like</c>; null otherwise.</param>
/// <param name="EntityType">The entity type of <c>is</c>; null otherwise.</param>
internal sealed record UnaryOp(UnaryOpKind Kind, IReadOnlyList<PatternElement>? Pattern = null, string? EntityType = null);

/// <summary>
/// A binary operator. Source: spec/lean/Cedar/Spec/Expr.lean, BinaryOp
/// (<c>eq mem hasTag getTag less lessEq add sub mul contains containsAll containsAny</c>).
/// </summary>
internal enum BinaryOp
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

/// <summary>A lowered expression. Source: spec/lean/Cedar/Spec/Expr.lean, Expr.</summary>
internal abstract record Expr;

/// <summary><c>.lit</c>.</summary>
internal sealed record LitExpr(Value Value) : Expr;

/// <summary><c>.var</c>.</summary>
internal sealed record VarExpr(Var Var) : Expr;

/// <summary><c>.ite</c>.</summary>
internal sealed record IteExpr(Expr Condition, Expr Then, Expr Else) : Expr;

/// <summary><c>.and</c>.</summary>
internal sealed record AndExpr(Expr Left, Expr Right) : Expr;

/// <summary><c>.or</c>.</summary>
internal sealed record OrExpr(Expr Left, Expr Right) : Expr;

/// <summary><c>.unaryApp</c>.</summary>
internal sealed record UnaryAppExpr(UnaryOp Op, Expr Operand) : Expr;

/// <summary><c>.binaryApp</c>.</summary>
internal sealed record BinaryAppExpr(BinaryOp Op, Expr Left, Expr Right) : Expr;

/// <summary><c>.getAttr</c>.</summary>
internal sealed record GetAttrExpr(Expr Target, string Attribute) : Expr;

/// <summary><c>.hasAttr</c>.</summary>
internal sealed record HasAttrExpr(Expr Target, string Attribute) : Expr;

/// <summary><c>.extHasAttr</c>: the first attribute and the rest of the path.</summary>
internal sealed record ExtHasAttrExpr(Expr Target, string Attribute, IReadOnlyList<string> Rest) : Expr;

/// <summary><c>.set</c>.</summary>
internal sealed record SetLitExpr(IReadOnlyList<Expr> Elements) : Expr;

/// <summary><c>.record</c>.</summary>
internal sealed record RecordLitExpr(IReadOnlyList<KeyValuePair<string, Expr>> Entries) : Expr;

/// <summary><c>.call</c>: an extension function, named as written (a method name or a function path).</summary>
internal sealed record CallExpr(string Function, IReadOnlyList<Expr> Arguments) : Expr;
