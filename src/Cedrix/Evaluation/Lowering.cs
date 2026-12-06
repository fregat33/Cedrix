using Cedrix.Model;
using S = Cedrix.Syntax;

namespace Cedrix.Evaluation;

/// <summary>
/// Lowers a syntax policy to the expression of spec/lean/Cedar/Spec/Policy.lean, Policy.toExpr.
/// Surface forms without a Lean constructor follow a Cedrix choice (lowering table).
/// </summary>
internal static class Lowering
{
    /// <summary>spec/lean/Cedar/Spec/Policy.lean, Policy.toExpr: <c>principal &amp;&amp; (action &amp;&amp; (resource &amp;&amp; conditions))</c>.</summary>
    public static Expr Policy(S.Policy policy) =>
        new AndExpr(
            Scope(policy.Principal, Var.Principal),
            new AndExpr(
                ActionScope(policy.Action),
                new AndExpr(
                    Scope(policy.Resource, Var.Resource),
                    Conditions(policy.Conditions))));

    /// <summary>spec/lean/Cedar/Spec/Policy.lean, Scope.toExpr.</summary>
    private static Expr Scope(S.ScopeConstraint scope, Var v) => scope.Kind switch
    {
        S.ScopeConstraintKind.Any => True,
        S.ScopeConstraintKind.Equal => EqEntityUid(v, Uid(scope.Entity!)),
        S.ScopeConstraintKind.In => InEntityUid(v, Uid(scope.Entity!)),
        S.ScopeConstraintKind.Is => IsEntityType(v, TypeName(scope.EntityType!)),
        S.ScopeConstraintKind.IsIn => new AndExpr(IsEntityType(v, TypeName(scope.EntityType!)), InEntityUid(v, Uid(scope.Entity!))),
        _ => throw new ArgumentOutOfRangeException(nameof(scope)),
    };

    /// <summary>spec/lean/Cedar/Spec/Policy.lean, ActionScope.toExpr.</summary>
    private static Expr ActionScope(S.ActionConstraint action) => action.Kind switch
    {
        S.ActionConstraintKind.Any => True,
        S.ActionConstraintKind.Equal => EqEntityUid(Var.Action, Uid(action.Entities[0])),
        S.ActionConstraintKind.In => InEntityUid(Var.Action, Uid(action.Entities[0])),
        // actionInAny: binaryApp mem (var action) (set [lit uid, ...]).
        S.ActionConstraintKind.InSet => new BinaryAppExpr(
            BinaryOp.Mem,
            new VarExpr(Var.Action),
            // every element is a literal, so the set is built once here.
            new LitExpr(new SetValue(action.Entities.Select(e => (Value)new EntityValue(Uid(e))).ToList()))),
        _ => throw new ArgumentOutOfRangeException(nameof(action)),
    };

    /// <summary>
    /// spec/lean/Cedar/Spec/Policy.lean, Conditions.toExpr and Condition.toExpr: an empty list is <c>true</c>;
    /// conditions nest to the right; <c>unless</c> is <c>not body</c>.
    /// </summary>
    private static Expr Conditions(IReadOnlyList<S.Condition> conditions)
    {
        if (conditions.Count == 0)
        {
            return True;
        }
        var expr = Condition(conditions[^1]);
        for (var i = conditions.Count - 2; i >= 0; i--)
        {
            expr = new AndExpr(Condition(conditions[i]), expr);
        }
        return expr;
    }

    private static Expr Condition(S.Condition c)
    {
        var body = Lower(c.Body);
        return c.Kind == S.ConditionKind.When ? body : new UnaryAppExpr(new UnaryOp(UnaryOpKind.Not), body);
    }

    /// <summary>Lowers an expression (spec/lean/Cedar/Spec/Expr.lean, Expr; Cedrix choice, for the surface forms).</summary>
    public static Expr Lower(S.Expr expr) => expr switch
    {
        S.BoolLiteral b => new LitExpr(new BoolValue(b.Value)),
        S.LongLiteral l => new LitExpr(new LongValue(l.Value)),
        S.StringLiteral s => new LitExpr(new StringValue(s.Value)),
        S.EntityLiteral e => new LitExpr(new EntityValue(Uid(e.Entity))),
        S.VariableExpr v => new VarExpr(v.Variable switch
        {
            S.Variable.Principal => Var.Principal,
            S.Variable.Action => Var.Action,
            S.Variable.Resource => Var.Resource,
            _ => Var.Context,
        }),
        S.UnaryExpr u => new UnaryAppExpr(
            new UnaryOp(u.Operator == S.UnaryOperator.Not ? UnaryOpKind.Not : UnaryOpKind.Neg), Lower(u.Operand)),
        S.BinaryExpr b => Binary(b),
        S.AttributeAccessExpr a => new GetAttrExpr(Lower(a.Target), a.Attribute),
        // Cedrix choice: `x has a` is hasAttr; `x has a.b.c` is extHasAttr with the path.
        S.HasExpr h => h.Attributes.Count == 1
            ? new HasAttrExpr(Lower(h.Target), h.Attributes[0])
            : new ExtHasAttrExpr(Lower(h.Target), h.Attributes[0], h.Attributes.Skip(1).ToList()),
        S.LikeExpr l => new UnaryAppExpr(new UnaryOp(UnaryOpKind.Like, Pattern: l.Pattern), Lower(l.Target)),
        // Cedrix choice: `x is T in y` is and(is T x, mem(x, y)).
        S.IsExpr i => i.In is null
            ? IsType(Lower(i.Target), TypeName(i.EntityType))
            : new AndExpr(IsType(Lower(i.Target), TypeName(i.EntityType)),
                new BinaryAppExpr(BinaryOp.Mem, Lower(i.Target), Lower(i.In))),
        S.IfExpr i => new IteExpr(Lower(i.Condition), Lower(i.Then), Lower(i.Else)),
        S.MethodCallExpr m => Method(m),
        // Cedrix choice: every function path is a call.
        S.FunctionCallExpr f => new CallExpr(string.Join("::", f.Path), f.Arguments.Select(Lower).ToList()),
        S.SetExpr s => SetLiteral(s.Elements.Select(Lower).ToList()),
        S.RecordExpr r => RecordLiteral(
            r.Entries.Select(e => new KeyValuePair<string, Expr>(e.Key, Lower(e.Value))).ToList()),
        _ => throw new ArgumentOutOfRangeException(nameof(expr), expr.GetType().Name),
    };

    /// <summary>A set whose elements are all literals is built once; a literal-only set cannot error.</summary>
    private static Expr SetLiteral(List<Expr> elements)
    {
        var values = new List<Value>(elements.Count);
        foreach (var element in elements)
        {
            if (element is not LitExpr lit)
            {
                return new SetLitExpr(elements);
            }
            values.Add(lit.Value);
        }
        return new LitExpr(new SetValue(values));
    }

    /// <summary>
    /// A record whose values are all literals is built once; a literal-only record cannot error. The first of two
    /// equal keys is kept, as <see cref="Evaluator.Evaluate"/> does.
    /// </summary>
    private static Expr RecordLiteral(List<KeyValuePair<string, Expr>> entries)
    {
        var attributes = new Dictionary<string, Value>(StringComparer.Ordinal);
        foreach (var (key, expr) in entries)
        {
            if (expr is not LitExpr lit)
            {
                return new RecordLitExpr(entries);
            }
            attributes.TryAdd(key, lit.Value);
        }
        return new LitExpr(new RecordValue(attributes));
    }

    private static Expr Binary(S.BinaryExpr b)
    {
        var left = Lower(b.Left);
        var right = Lower(b.Right);
        return b.Operator switch
        {
            S.BinaryOperator.Or => new OrExpr(left, right),
            S.BinaryOperator.And => new AndExpr(left, right),
            S.BinaryOperator.Equal => new BinaryAppExpr(BinaryOp.Eq, left, right),
            // Cedrix choice: `a != b` is not(eq(a, b)).
            S.BinaryOperator.NotEqual => new UnaryAppExpr(new UnaryOp(UnaryOpKind.Not), new BinaryAppExpr(BinaryOp.Eq, left, right)),
            S.BinaryOperator.Less => new BinaryAppExpr(BinaryOp.Less, left, right),
            S.BinaryOperator.LessEqual => new BinaryAppExpr(BinaryOp.LessEq, left, right),
            // Cedrix choice: `a > b` is less(b, a); `a >= b` is lessEq(b, a).
            S.BinaryOperator.Greater => new BinaryAppExpr(BinaryOp.Less, right, left),
            S.BinaryOperator.GreaterEqual => new BinaryAppExpr(BinaryOp.LessEq, right, left),
            S.BinaryOperator.In => new BinaryAppExpr(BinaryOp.Mem, left, right),
            S.BinaryOperator.Add => new BinaryAppExpr(BinaryOp.Add, left, right),
            S.BinaryOperator.Subtract => new BinaryAppExpr(BinaryOp.Sub, left, right),
            S.BinaryOperator.Multiply => new BinaryAppExpr(BinaryOp.Mul, left, right),
            _ => throw new ArgumentOutOfRangeException(nameof(b)),
        };
    }

    /// <summary>
    /// Cedrix choice: <c>contains</c>, <c>containsAll</c>, <c>containsAny</c>, <c>hasTag</c>, <c>getTag</c> are
    /// binaryApp; <c>isEmpty</c> is unaryApp; every other method is a call with the receiver as first argument.
    /// A built-in method with the wrong number of arguments is also lowered to a call (it errors; reported).
    /// </summary>
    private static Expr Method(S.MethodCallExpr m)
    {
        var receiver = Lower(m.Receiver);
        var args = m.Arguments.Select(Lower).ToList();
        if (args.Count == 1)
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
                return new BinaryAppExpr(o, receiver, args[0]);
            }
        }
        if (args.Count == 0 && m.Name == "isEmpty")
        {
            return new UnaryAppExpr(new UnaryOp(UnaryOpKind.IsEmpty), receiver);
        }
        var all = new List<Expr>(args.Count + 1) { receiver };
        all.AddRange(args);
        return new CallExpr(m.Name, all);
    }

    private static readonly Expr True = new LitExpr(new BoolValue(true));

    /// <summary>spec/lean/Cedar/Spec/Policy.lean, Var.eqEntityUID.</summary>
    private static Expr EqEntityUid(Var v, EntityUid uid) =>
        new BinaryAppExpr(BinaryOp.Eq, new VarExpr(v), new LitExpr(new EntityValue(uid)));

    /// <summary>spec/lean/Cedar/Spec/Policy.lean, Var.inEntityUID.</summary>
    private static Expr InEntityUid(Var v, EntityUid uid) =>
        new BinaryAppExpr(BinaryOp.Mem, new VarExpr(v), new LitExpr(new EntityValue(uid)));

    /// <summary>spec/lean/Cedar/Spec/Policy.lean, Var.isEntityType.</summary>
    private static Expr IsEntityType(Var v, string type) => IsType(new VarExpr(v), type);

    private static Expr IsType(Expr target, string type) =>
        new UnaryAppExpr(new UnaryOp(UnaryOpKind.Is, EntityType: type), target);

    private static EntityUid Uid(S.EntityReference e) => new(TypeName(e.TypePath), e.Id);

    /// <summary>An entity type name joins its path with <c>::</c>, as <see cref="EntityUid.Type"/> does.</summary>
    private static string TypeName(IReadOnlyList<string> path) => string.Join("::", path);
}
