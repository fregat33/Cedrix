namespace Cedrix.Syntax;

// The syntax tree stays close to the surface syntax (Cedrix choice). Productions are those of
// spec/docs/_policies/syntax-grammar.md; lowering to spec/lean/Cedar/Spec/Expr.lean is a later step.

/// <summary>The effect of a policy (spec/docs/_policies/syntax-grammar.md, "Effect").</summary>
public enum Effect
{
    /// <summary><c>permit</c>.</summary>
    Permit,

    /// <summary><c>forbid</c>.</summary>
    Forbid,
}

/// <summary>A policy (spec/docs/_policies/syntax-grammar.md, "Policy").</summary>
/// <param name="Id">
/// The policy id: <c>policy0</c>, <c>policy1</c>, ... by position in the text for a parsed statement (Cedrix choice),
/// the link id for a template-linked policy (spec/lean/Cedar/Spec/Template.lean, Template.link?).
/// </param>
/// <param name="Effect">The effect.</param>
/// <param name="Annotations">The annotations in source order.</param>
/// <param name="Principal">The principal constraint of the scope.</param>
/// <param name="Action">The action constraint of the scope.</param>
/// <param name="Resource">The resource constraint of the scope.</param>
/// <param name="Conditions">The <c>when</c> and <c>unless</c> clauses in source order.</param>
public sealed record Policy(
    string Id,
    Effect Effect,
    IReadOnlyList<Annotation> Annotations,
    ScopeConstraint Principal,
    ActionConstraint Action,
    ScopeConstraint Resource,
    IReadOnlyList<Condition> Conditions);

/// <summary>An annotation (spec/docs/_policies/syntax-grammar.md, "Annotation").</summary>
/// <param name="Key">The annotation name.</param>
/// <param name="Value">The value; <c>""</c> when omitted (spec/docs/_policies/syntax-policy.md, "Annotations").</param>
public sealed record Annotation(string Key, string Value);

/// <summary>A reference to an entity in policy text (spec/docs/_policies/syntax-grammar.md, "Entity").</summary>
/// <param name="TypePath">The segments of the entity type path, for example <c>["Ns", "User"]</c>.</param>
/// <param name="Id">The decoded entity id.</param>
public sealed record EntityReference(IReadOnlyList<string> TypePath, string Id);

/// <summary>The form of a principal or resource constraint.</summary>
public enum ScopeConstraintKind
{
    /// <summary>No constraint: <c>principal</c>.</summary>
    Any,

    /// <summary><c>principal == E</c>.</summary>
    Equal,

    /// <summary><c>principal in E</c>.</summary>
    In,

    /// <summary><c>principal is T</c>.</summary>
    Is,

    /// <summary><c>principal is T in E</c>.</summary>
    IsIn,
}

/// <summary>
/// A principal or resource constraint (spec/docs/_policies/syntax-grammar.md, "Principal" and "Resource").
/// </summary>
/// <param name="Kind">The form of the constraint.</param>
/// <param name="EntityType">The type path after <c>is</c>; null unless the kind is Is or IsIn.</param>
/// <param name="Entity">The entity after <c>==</c> or <c>in</c>; null when the kind is Any or Is, and for a slot.</param>
public sealed record ScopeConstraint(ScopeConstraintKind Kind, IReadOnlyList<string>? EntityType, EntityReference? Entity)
{
    /// <summary>
    /// True when a template slot stands after <c>==</c> or <c>in</c>: <c>?principal</c> in a principal constraint,
    /// <c>?resource</c> in a resource constraint (spec/docs/_policies/templates.md). The kind is then Equal, In or IsIn
    /// and <see cref="Entity"/> is null.
    /// </summary>
    public bool IsSlot { get; init; }
}

/// <summary>The form of an action constraint.</summary>
public enum ActionConstraintKind
{
    /// <summary>No constraint: <c>action</c>.</summary>
    Any,

    /// <summary><c>action == E</c>.</summary>
    Equal,

    /// <summary><c>action in E</c>.</summary>
    In,

    /// <summary><c>action in [E1, E2]</c>.</summary>
    InSet,
}

/// <summary>An action constraint (spec/docs/_policies/syntax-grammar.md, "Action").</summary>
/// <param name="Kind">The form of the constraint.</param>
/// <param name="Entities">The entities: none for Any, one for Equal and In, zero or more for InSet.</param>
public sealed record ActionConstraint(ActionConstraintKind Kind, IReadOnlyList<EntityReference> Entities);

/// <summary>The keyword of a condition.</summary>
public enum ConditionKind
{
    /// <summary><c>when</c>.</summary>
    When,

    /// <summary><c>unless</c>.</summary>
    Unless,
}

/// <summary>A condition clause (spec/docs/_policies/syntax-grammar.md, "Condition").</summary>
/// <param name="Kind">The keyword.</param>
/// <param name="Body">The expression in braces.</param>
public sealed record Condition(ConditionKind Kind, Expr Body);

/// <summary>An expression (spec/docs/_policies/syntax-grammar.md, "Expr").</summary>
public abstract record Expr;

/// <summary><c>true</c> or <c>false</c> (spec/docs/_policies/syntax-grammar.md, "BOOL").</summary>
/// <param name="Value">The value.</param>
public sealed record BoolLiteral(bool Value) : Expr;

/// <summary>An integer literal (spec/docs/_policies/syntax-grammar.md, "INT").</summary>
/// <param name="Value">The value, including a directly preceding '-'.</param>
public sealed record LongLiteral(long Value) : Expr;

/// <summary>A string literal (spec/docs/_policies/syntax-grammar.md, "STR").</summary>
/// <param name="Value">The decoded value.</param>
public sealed record StringLiteral(string Value) : Expr;

/// <summary>An entity literal (spec/docs/_policies/syntax-grammar.md, "Entity").</summary>
/// <param name="Entity">The entity.</param>
public sealed record EntityLiteral(EntityReference Entity) : Expr;

/// <summary>A variable (spec/docs/_policies/syntax-grammar.md, "VAR").</summary>
public enum Variable
{
    /// <summary><c>principal</c>.</summary>
    Principal,

    /// <summary><c>action</c>.</summary>
    Action,

    /// <summary><c>resource</c>.</summary>
    Resource,

    /// <summary><c>context</c>.</summary>
    Context,
}

/// <summary>A variable reference.</summary>
/// <param name="Variable">The variable.</param>
public sealed record VariableExpr(Variable Variable) : Expr;

/// <summary>A unary operator (spec/docs/_policies/syntax-grammar.md, "Unary").</summary>
public enum UnaryOperator
{
    /// <summary><c>!</c>.</summary>
    Not,

    /// <summary><c>-</c> before anything but an integer literal.</summary>
    Negate,
}

/// <summary>A unary operation.</summary>
/// <param name="Operator">The operator.</param>
/// <param name="Operand">The operand.</param>
public sealed record UnaryExpr(UnaryOperator Operator, Expr Operand) : Expr;

/// <summary>A binary operator, as written in the source.</summary>
public enum BinaryOperator
{
    /// <summary><c>||</c>.</summary>
    Or,

    /// <summary><c>&amp;&amp;</c>.</summary>
    And,

    /// <summary><c>==</c>.</summary>
    Equal,

    /// <summary><c>!=</c>.</summary>
    NotEqual,

    /// <summary><c>&lt;</c>.</summary>
    Less,

    /// <summary><c>&lt;=</c>.</summary>
    LessEqual,

    /// <summary><c>&gt;</c>.</summary>
    Greater,

    /// <summary><c>&gt;=</c>.</summary>
    GreaterEqual,

    /// <summary><c>in</c>.</summary>
    In,

    /// <summary><c>+</c>.</summary>
    Add,

    /// <summary><c>-</c>.</summary>
    Subtract,

    /// <summary><c>*</c>.</summary>
    Multiply,
}

/// <summary>A binary operation.</summary>
/// <param name="Operator">The operator.</param>
/// <param name="Left">The left operand.</param>
/// <param name="Right">The right operand.</param>
public sealed record BinaryExpr(BinaryOperator Operator, Expr Left, Expr Right) : Expr;

/// <summary>
/// An attribute access, <c>x.a</c> or <c>x["a"]</c> (spec/docs/_policies/syntax-entity.md: both are the same).
/// </summary>
/// <param name="Target">The record or entity.</param>
/// <param name="Attribute">The attribute name.</param>
public sealed record AttributeAccessExpr(Expr Target, string Attribute) : Expr;

/// <summary><c>x has a.b</c> (spec/docs/_policies/syntax-operators.md, "has").</summary>
/// <param name="Target">The record or entity.</param>
/// <param name="Attributes">The attribute path, one or more segments.</param>
public sealed record HasExpr(Expr Target, IReadOnlyList<string> Attributes) : Expr;

/// <summary><c>x like "pattern"</c> (spec/docs/_policies/syntax-operators.md, "like").</summary>
/// <param name="Target">The string.</param>
/// <param name="Pattern">The pattern elements.</param>
public sealed record LikeExpr(Expr Target, IReadOnlyList<PatternElement> Pattern) : Expr;

/// <summary>One element of a <c>like</c> pattern (spec/lean/Cedar/Spec/Wildcard.lean, PatElem).</summary>
public abstract record PatternElement;

/// <summary>The wildcard <c>*</c>.</summary>
public sealed record PatternWildcard : PatternElement
{
    /// <summary>The only instance.</summary>
    public static PatternWildcard Instance { get; } = new();

    private PatternWildcard()
    {
    }
}

/// <summary>A literal character of a pattern.</summary>
/// <param name="CodePoint">The code point (a lone surrogate of the source text is kept as its value).</param>
public sealed record PatternChar(int CodePoint) : PatternElement;

/// <summary><c>x is T</c> or <c>x is T in y</c> (spec/docs/_policies/syntax-operators.md, "is").</summary>
/// <param name="Target">The tested expression.</param>
/// <param name="EntityType">The entity type path.</param>
/// <param name="In">The expression after <c>in</c>, or null.</param>
public sealed record IsExpr(Expr Target, IReadOnlyList<string> EntityType, Expr? In) : Expr;

/// <summary><c>if c then t else e</c>.</summary>
/// <param name="Condition">The condition.</param>
/// <param name="Then">The result when the condition is true.</param>
/// <param name="Else">The result when the condition is false.</param>
public sealed record IfExpr(Expr Condition, Expr Then, Expr Else) : Expr;

/// <summary>A method call <c>x.name(args)</c>; the parser does not know method names.</summary>
/// <param name="Receiver">The receiver.</param>
/// <param name="Name">The method name.</param>
/// <param name="Arguments">The arguments.</param>
public sealed record MethodCallExpr(Expr Receiver, string Name, IReadOnlyList<Expr> Arguments) : Expr;

/// <summary>A function call <c>path(args)</c> (spec/docs/_policies/syntax-grammar.md, "ExtFun").</summary>
/// <param name="Path">The function path, for example <c>["ip"]</c>.</param>
/// <param name="Arguments">The arguments.</param>
public sealed record FunctionCallExpr(IReadOnlyList<string> Path, IReadOnlyList<Expr> Arguments) : Expr;

/// <summary>A set literal <c>[a, b]</c>.</summary>
/// <param name="Elements">The elements in source order.</param>
public sealed record SetExpr(IReadOnlyList<Expr> Elements) : Expr;

/// <summary>One entry of a record literal.</summary>
/// <param name="Key">The key.</param>
/// <param name="Value">The value.</param>
public sealed record RecordEntry(string Key, Expr Value);

/// <summary>A record literal <c>{k: v}</c> (spec/docs/_policies/syntax-grammar.md, "RecInits").</summary>
/// <param name="Entries">The entries in source order.</param>
public sealed record RecordExpr(IReadOnlyList<RecordEntry> Entries) : Expr;
