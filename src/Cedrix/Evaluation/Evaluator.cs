using Cedrix.Extensions;
using Cedrix.Model;

namespace Cedrix.Evaluation;

/// <summary>An evaluation error. Source: spec/lean/Cedar/Spec/Value.lean, Error.</summary>
internal enum EvaluationError
{
    None,
    EntityDoesNotExist,
    AttrDoesNotExist,
    TagDoesNotExist,
    TypeError,
    ArithBoundsError,
    ExtensionError,
}

/// <summary>
/// The result of an evaluation: a value or an error, never an exception.
/// Source: spec/lean/Cedar/Spec/Value.lean, Result (<c>Except Error α</c>).
/// </summary>
internal readonly struct EvalResult
{
    private EvalResult(Value? value, EvaluationError error)
    {
        Value = value;
        Error = error;
    }

    /// <summary>The value; null when <see cref="IsOk"/> is false.</summary>
    public Value? Value { get; }

    /// <summary>The error; <see cref="EvaluationError.None"/> when <see cref="IsOk"/> is true.</summary>
    public EvaluationError Error { get; }

    public bool IsOk => Value is not null;

    public static EvalResult Ok(Value value) => new(value, EvaluationError.None);

    public static EvalResult Ok(bool value) => new(value ? TrueValue : FalseValue, EvaluationError.None);

    public static EvalResult Fail(EvaluationError error) => new(null, error);

    private static readonly BoolValue TrueValue = new(true);
    private static readonly BoolValue FalseValue = new(false);
}

/// <summary>The evaluator. Source: spec/lean/Cedar/Spec/Evaluator.lean.</summary>
internal static class Evaluator
{
    /// <summary>spec/lean/Cedar/Spec/Evaluator.lean, evaluate.</summary>
    public static EvalResult Evaluate(Expr x, EvalEnv env)
    {
        var es = env.Entities;
        switch (x)
        {
            case LitExpr l:
                return EvalResult.Ok(l.Value);
            case VarExpr v:
                return EvalResult.Ok(v.Var switch
                {
                    Var.Principal => env.Principal,
                    Var.Action => env.Action,
                    Var.Resource => env.Resource,
                    _ => env.Request.Context,
                });
            case IteExpr ite:
            {
                // ite: the condition must be a Bool (Result.as Bool), else typeError.
                var c = AsBool(Evaluate(ite.Condition, env));
                if (!c.IsOk)
                {
                    return c;
                }
                return IsTrue(c) ? Evaluate(ite.Then, env) : Evaluate(ite.Else, env);
            }
            case AndExpr and:
            {
                // and: short-circuits on false; the right operand must also be a Bool.
                var l = AsBool(Evaluate(and.Left, env));
                if (!l.IsOk || !IsTrue(l))
                {
                    return l;
                }
                return AsBool(Evaluate(and.Right, env));
            }
            case OrExpr or:
            {
                // or: short-circuits on true; the right operand must also be a Bool.
                var l = AsBool(Evaluate(or.Left, env));
                if (!l.IsOk || IsTrue(l))
                {
                    return l;
                }
                return AsBool(Evaluate(or.Right, env));
            }
            case UnaryAppExpr u:
            {
                var v = Evaluate(u.Operand, env);
                return v.IsOk ? Apply1(u.Op, v.Value!) : v;
            }
            case BinaryAppExpr b:
            {
                var v1 = Evaluate(b.Left, env);
                if (!v1.IsOk)
                {
                    return v1;
                }
                var v2 = Evaluate(b.Right, env);
                return v2.IsOk ? Apply2(b.Op, v1.Value!, v2.Value!, es) : v2;
            }
            case HasAttrExpr h:
            {
                var v = Evaluate(h.Target, env);
                return v.IsOk ? HasAttr(v.Value!, h.Attribute, es) : v;
            }
            case ExtHasAttrExpr h:
            {
                var v = Evaluate(h.Target, env);
                return v.IsOk ? HasAttrs(v.Value!, h.Attribute, h.Rest, es) : v;
            }
            case GetAttrExpr g:
            {
                var v = Evaluate(g.Target, env);
                return v.IsOk ? GetAttr(v.Value!, g.Attribute, es) : v;
            }
            case SetLitExpr s:
            {
                // set: elements left to right, the first error wins; Set.make drops duplicates.
                var values = new List<Value>(s.Elements.Count);
                foreach (var e in s.Elements)
                {
                    var v = Evaluate(e, env);
                    if (!v.IsOk)
                    {
                        return v;
                    }
                    values.Add(v.Value!);
                }
                return EvalResult.Ok(new SetValue(values));
            }
            case RecordLitExpr r:
            {
                // record: entries left to right, the first error wins. Map.make (spec/lean/Cedar/Data/Map.lean,
                // make; List.lean, insertCanonical) keeps the first of two equal keys.
                var attributes = new Dictionary<string, Value>(StringComparer.Ordinal);
                foreach (var (key, expr) in r.Entries)
                {
                    var v = Evaluate(expr, env);
                    if (!v.IsOk)
                    {
                        return v;
                    }
                    attributes.TryAdd(key, v.Value!);
                }
                return EvalResult.Ok(new RecordValue(attributes));
            }
            case CallExpr call:
            {
                // call: the arguments are evaluated left to right, the first error wins, then ExtFun.call.
                var arguments = call.Arguments;
                var values = new Value[arguments.Count];
                for (var i = 0; i < values.Length; i++)
                {
                    var v = Evaluate(arguments[i], env);
                    if (!v.IsOk)
                    {
                        return v;
                    }
                    values[i] = v.Value!;
                }
                // spec/lean/Cedar/Spec/ExtFun.lean, call; its errors map to the same Error constructors.
                var result = ExtensionFunctions.Call(call.Function, values);
                return result.Error switch
                {
                    ExtensionErrorKind.None => EvalResult.Ok(result.Value!),
                    ExtensionErrorKind.TypeError => EvalResult.Fail(EvaluationError.TypeError),
                    _ => EvalResult.Fail(EvaluationError.ExtensionError),
                };
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(x), x.GetType().Name);
        }
    }

    /// <summary>spec/lean/Cedar/Spec/Value.lean, Result.as Bool (Value.asBool): a non-Bool is typeError.</summary>
    private static EvalResult AsBool(EvalResult r) =>
        !r.IsOk || r.Value is BoolValue ? r : EvalResult.Fail(EvaluationError.TypeError);

    private static bool IsTrue(EvalResult r) => r.Value is BoolValue { Value: true };

    /// <summary>spec/lean/Cedar/Spec/Evaluator.lean, apply₁.</summary>
    private static EvalResult Apply1(UnaryOp op, Value v) => (op.Kind, v) switch
    {
        (UnaryOpKind.Not, BoolValue b) => EvalResult.Ok(!b.Value),
        // neg: intOrErr i.neg? (spec/lean/Cedar/Data/Int64.lean: the negation of the minimum overflows).
        (UnaryOpKind.Neg, LongValue i) => i.Value == long.MinValue
            ? EvalResult.Fail(EvaluationError.ArithBoundsError)
            : EvalResult.Ok(new LongValue(-i.Value)),
        (UnaryOpKind.IsEmpty, SetValue s) => EvalResult.Ok(s.Count == 0),
        (UnaryOpKind.Like, StringValue s) => EvalResult.Ok(Wildcard.Match(s.Value, op.Pattern!)),
        (UnaryOpKind.Is, EntityValue e) => EvalResult.Ok(string.Equals(op.EntityType, e.Uid.Type, StringComparison.Ordinal)),
        _ => EvalResult.Fail(EvaluationError.TypeError),
    };

    /// <summary>spec/lean/Cedar/Spec/Evaluator.lean, apply₂.</summary>
    private static EvalResult Apply2(BinaryOp op, Value v1, Value v2, EntityStore es)
    {
        switch (op, v1, v2)
        {
            case (BinaryOp.Eq, _, _):
                // eq: structural equality of values (Cedrix choice: two UnresolvedExtensionValue compare both strings).
                return EvalResult.Ok(v1.Equals(v2));
            // less, lessEq: two longs, two datetimes or two durations; a mixed pair is typeError
            // (spec/lean/Cedar/Spec/Evaluator.lean, apply₂; spec/lean/Cedar/Spec/Ext/Datetime.lean, Datetime.lt, Datetime.le,
            // Duration.lt, Duration.le).
            case (BinaryOp.Less, LongValue i, LongValue j):
                return EvalResult.Ok(i.Value < j.Value);
            case (BinaryOp.Less, DatetimeValue i, DatetimeValue j):
                return EvalResult.Ok(i.Milliseconds < j.Milliseconds);
            case (BinaryOp.Less, DurationValue i, DurationValue j):
                return EvalResult.Ok(i.Milliseconds < j.Milliseconds);
            case (BinaryOp.LessEq, LongValue i, LongValue j):
                return EvalResult.Ok(i.Value <= j.Value);
            case (BinaryOp.LessEq, DatetimeValue i, DatetimeValue j):
                return EvalResult.Ok(i.Milliseconds <= j.Milliseconds);
            case (BinaryOp.LessEq, DurationValue i, DurationValue j):
                return EvalResult.Ok(i.Milliseconds <= j.Milliseconds);
            // add, sub, mul: intOrErr on the checked Int64 operation (spec/lean/Cedar/Data/Int64.lean, add? sub? mul?).
            case (BinaryOp.Add, LongValue i, LongValue j):
                return Checked(CheckedMath.TryAdd(i.Value, j.Value, out var sum), sum);
            case (BinaryOp.Sub, LongValue i, LongValue j):
                return Checked(CheckedMath.TrySubtract(i.Value, j.Value, out var difference), difference);
            case (BinaryOp.Mul, LongValue i, LongValue j):
                return Checked(CheckedMath.TryMultiply(i.Value, j.Value, out var product), product);
            case (BinaryOp.Contains, SetValue s, _):
                return EvalResult.Ok(s.Contains(v2));
            case (BinaryOp.ContainsAll, SetValue s1, SetValue s2):
                // containsAll: vs₂.subset vs₁.
                foreach (var e in s2.Elements)
                {
                    if (!s1.Contains(e))
                    {
                        return EvalResult.Ok(false);
                    }
                }
                return EvalResult.Ok(true);
            case (BinaryOp.ContainsAny, SetValue s1, SetValue s2):
                // containsAny: vs₁.intersects vs₂.
                foreach (var e in s2.Elements)
                {
                    if (s1.Contains(e))
                    {
                        return EvalResult.Ok(true);
                    }
                }
                return EvalResult.Ok(false);
            case (BinaryOp.Mem, EntityValue e1, EntityValue e2):
                return EvalResult.Ok(InE(e1.Uid, e2.Uid, es));
            case (BinaryOp.Mem, EntityValue e1, SetValue s):
                return InS(e1.Uid, s, es);
            case (BinaryOp.HasTag, EntityValue e, StringValue tag):
                return HasTag(e.Uid, tag.Value, es);
            case (BinaryOp.GetTag, EntityValue e, StringValue tag):
                return GetTag(e.Uid, tag.Value, es);
            default:
                return EvalResult.Fail(EvaluationError.TypeError);
        }
    }

    /// <summary>spec/lean/Cedar/Spec/Evaluator.lean, intOrErr: an overflow is arithBoundsError.</summary>
    /// <remarks>
    /// Overflow is detected without exceptions by <see cref="CheckedMath"/>: the exact result must fit Int64
    /// (spec/lean/Cedar/Data/Int64.lean).
    /// </remarks>
    private static EvalResult Checked(bool fits, long result)
    {
        return fits
            ? EvalResult.Ok(new LongValue(result))
            : EvalResult.Fail(EvaluationError.ArithBoundsError);
    }

    /// <summary>spec/lean/Cedar/Spec/Evaluator.lean, inₑ: equal, or an ancestor (ancestorsOrEmpty).</summary>
    private static bool InE(EntityUid uid1, EntityUid uid2, EntityStore es) =>
        uid1.Equals(uid2) || (es.TryGet(uid1, out var entity) && entity.Ancestors.Contains(uid2));

    /// <summary>spec/lean/Cedar/Spec/Evaluator.lean, inₛ: every element must be an entity (typeError), then any.</summary>
    private static EvalResult InS(EntityUid uid, SetValue vs, EntityStore es)
    {
        foreach (var v in vs.Elements)
        {
            if (v is not EntityValue)
            {
                return EvalResult.Fail(EvaluationError.TypeError);
            }
        }
        foreach (var v in vs.Elements)
        {
            if (InE(uid, ((EntityValue)v).Uid, es))
            {
                return EvalResult.Ok(true);
            }
        }
        return EvalResult.Ok(false);
    }

    /// <summary>spec/lean/Cedar/Spec/Evaluator.lean, hasTag (tagsOrEmpty).</summary>
    private static EvalResult HasTag(EntityUid uid, string tag, EntityStore es) =>
        EvalResult.Ok(es.TryGet(uid, out var entity) && entity.Tags.TryGetValue(tag, out _));

    /// <summary>spec/lean/Cedar/Spec/Evaluator.lean, getTag: entityDoesNotExist, then tagDoesNotExist.</summary>
    private static EvalResult GetTag(EntityUid uid, string tag, EntityStore es)
    {
        if (!es.TryGet(uid, out var entity))
        {
            return EvalResult.Fail(EvaluationError.EntityDoesNotExist);
        }
        return entity.Tags.TryGetValue(tag, out var v) ? EvalResult.Ok(v!) : EvalResult.Fail(EvaluationError.TagDoesNotExist);
    }

    /// <summary>spec/lean/Cedar/Spec/Evaluator.lean, hasAttr (attrsOf with attrsOrEmpty).</summary>
    private static EvalResult HasAttr(Value v, string a, EntityStore es) => v switch
    {
        RecordValue r => EvalResult.Ok(r.TryGetValue(a, out _)),
        EntityValue e => EvalResult.Ok(es.TryGet(e.Uid, out var entity) && entity.Attributes.TryGetValue(a, out _)),
        _ => EvalResult.Fail(EvaluationError.TypeError),
    };

    /// <summary>spec/lean/Cedar/Spec/Evaluator.lean, getAttr (attrsOf with Entities.attrs).</summary>
    private static EvalResult GetAttr(Value v, string a, EntityStore es)
    {
        RecordValue attrs;
        switch (v)
        {
            case RecordValue r:
                attrs = r;
                break;
            case EntityValue e:
                if (!es.TryGet(e.Uid, out var entity))
                {
                    return EvalResult.Fail(EvaluationError.EntityDoesNotExist);
                }
                attrs = entity.Attributes;
                break;
            default:
                return EvalResult.Fail(EvaluationError.TypeError);
        }
        return attrs.TryGetValue(a, out var found) ? EvalResult.Ok(found!) : EvalResult.Fail(EvaluationError.AttrDoesNotExist);
    }

    /// <summary>
    /// spec/lean/Cedar/Spec/Evaluator.lean, hasAttrs.loop: walks the path; a missing attribute is false, a value that
    /// is neither a record nor an entity is typeError.
    /// </summary>
    private static EvalResult HasAttrs(Value v, string first, IReadOnlyList<string> rest, EntityStore es)
    {
        var current = v;
        for (var i = -1; i < rest.Count; i++)
        {
            var a = i < 0 ? first : rest[i];
            RecordValue? attrs = current switch
            {
                RecordValue r => r,
                EntityValue e => es.TryGet(e.Uid, out var entity) ? entity.Attributes : RecordValue.Empty,
                _ => null,
            };
            if (attrs is null)
            {
                return EvalResult.Fail(EvaluationError.TypeError);
            }
            if (!attrs.TryGetValue(a, out var next))
            {
                return EvalResult.Ok(false);
            }
            current = next!;
        }
        return EvalResult.Ok(true);
    }
}
