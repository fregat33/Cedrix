using System.Globalization;
using System.Text;

namespace Cedrix.Syntax;

/// <summary>
/// Prints a syntax tree as an S-expression, the printed form of a Cedrix choice. Tests compare printed strings.
/// </summary>
public static class SyntaxPrinter
{
    /// <summary>Prints a policy: <c>(&lt;effect&gt; &lt;annotations&gt; &lt;principal&gt; &lt;action&gt; &lt;resource&gt; &lt;conditions&gt;)</c>.</summary>
    /// <param name="policy">The policy. Must not be null.</param>
    /// <returns>The printed form.</returns>
    public static string Print(Policy policy)
    {
        Guard.ThrowIfNull(policy);
        var sb = new StringBuilder();
        sb.Append('(').Append(policy.Effect == Effect.Permit ? "permit" : "forbid");
        foreach (var annotation in policy.Annotations)
        {
            sb.Append(" (@ ");
            AppendString(sb, annotation.Key);
            sb.Append(' ');
            AppendString(sb, annotation.Value);
            sb.Append(')');
        }
        sb.Append(' ');
        AppendScope(sb, "principal", policy.Principal);
        sb.Append(' ');
        AppendAction(sb, policy.Action);
        sb.Append(' ');
        AppendScope(sb, "resource", policy.Resource);
        foreach (var condition in policy.Conditions)
        {
            sb.Append(condition.Kind == ConditionKind.When ? " (when " : " (unless ");
            AppendExpr(sb, condition.Body);
            sb.Append(')');
        }
        sb.Append(')');
        return sb.ToString();
    }

    /// <summary>Prints an expression.</summary>
    /// <param name="expr">The expression. Must not be null.</param>
    /// <returns>The printed form.</returns>
    public static string Print(Expr expr)
    {
        Guard.ThrowIfNull(expr);
        var sb = new StringBuilder();
        AppendExpr(sb, expr);
        return sb.ToString();
    }

    private static void AppendScope(StringBuilder sb, string variable, ScopeConstraint scope)
    {
        sb.Append('(').Append(variable);
        switch (scope.Kind)
        {
            case ScopeConstraintKind.Any:
                sb.Append(" any");
                break;
            case ScopeConstraintKind.Equal:
                sb.Append(" == ");
                AppendTarget(sb, variable, scope);
                break;
            case ScopeConstraintKind.In:
                sb.Append(" in ");
                AppendTarget(sb, variable, scope);
                break;
            case ScopeConstraintKind.Is:
                sb.Append(" is ");
                AppendPath(sb, scope.EntityType!);
                break;
            case ScopeConstraintKind.IsIn:
                sb.Append(" is ");
                AppendPath(sb, scope.EntityType!);
                sb.Append(" in ");
                AppendTarget(sb, variable, scope);
                break;
        }
        sb.Append(')');
    }

    // The entity of a constraint, or its slot (spec/docs/_policies/templates.md); the printed form is a Cedrix choice.
    private static void AppendTarget(StringBuilder sb, string variable, ScopeConstraint scope)
    {
        if (scope.IsSlot)
        {
            sb.Append('?').Append(variable);
        }
        else
        {
            AppendEntity(sb, scope.Entity!);
        }
    }

    private static void AppendAction(StringBuilder sb, ActionConstraint action)
    {
        sb.Append("(action");
        switch (action.Kind)
        {
            case ActionConstraintKind.Any:
                sb.Append(" any");
                break;
            case ActionConstraintKind.Equal:
                sb.Append(" == ");
                AppendEntity(sb, action.Entities[0]);
                break;
            case ActionConstraintKind.In:
                sb.Append(" in ");
                AppendEntity(sb, action.Entities[0]);
                break;
            case ActionConstraintKind.InSet:
                sb.Append(" in [");
                for (var i = 0; i < action.Entities.Count; i++)
                {
                    if (i > 0)
                    {
                        sb.Append(' ');
                    }
                    AppendEntity(sb, action.Entities[i]);
                }
                sb.Append(']');
                break;
        }
        sb.Append(')');
    }

    private static void AppendExpr(StringBuilder sb, Expr expr)
    {
        switch (expr)
        {
            case BoolLiteral b:
                sb.Append(b.Value ? "true" : "false");
                break;
            case LongLiteral l:
                sb.Append(l.Value.ToString(CultureInfo.InvariantCulture));
                break;
            case StringLiteral s:
                AppendString(sb, s.Value);
                break;
            case EntityLiteral e:
                AppendEntity(sb, e.Entity);
                break;
            case VariableExpr v:
                sb.Append(v.Variable switch
                {
                    Variable.Principal => "principal",
                    Variable.Action => "action",
                    Variable.Resource => "resource",
                    _ => "context",
                });
                break;
            case UnaryExpr u:
                sb.Append(u.Operator == UnaryOperator.Not ? "(! " : "(neg ");
                AppendExpr(sb, u.Operand);
                sb.Append(')');
                break;
            case BinaryExpr b:
                sb.Append('(').Append(OperatorText(b.Operator)).Append(' ');
                AppendExpr(sb, b.Left);
                sb.Append(' ');
                AppendExpr(sb, b.Right);
                sb.Append(')');
                break;
            case AttributeAccessExpr a:
                sb.Append("(. ");
                AppendExpr(sb, a.Target);
                sb.Append(' ');
                AppendString(sb, a.Attribute);
                sb.Append(')');
                break;
            case HasExpr h:
                sb.Append("(has ");
                AppendExpr(sb, h.Target);
                foreach (var attribute in h.Attributes)
                {
                    sb.Append(' ');
                    AppendString(sb, attribute);
                }
                sb.Append(')');
                break;
            case LikeExpr l:
                sb.Append("(like ");
                AppendExpr(sb, l.Target);
                sb.Append(" \"");
                foreach (var element in l.Pattern)
                {
                    if (element is PatternChar c)
                    {
                        if (c.CodePoint == '*')
                        {
                            sb.Append("\\*");
                        }
                        else
                        {
                            AppendCodePoint(sb, c.CodePoint);
                        }
                    }
                    else
                    {
                        sb.Append('*');
                    }
                }
                sb.Append("\")");
                break;
            case IsExpr i:
                sb.Append(i.In is null ? "(is " : "(is-in ");
                AppendExpr(sb, i.Target);
                sb.Append(' ');
                AppendPath(sb, i.EntityType);
                if (i.In is not null)
                {
                    sb.Append(' ');
                    AppendExpr(sb, i.In);
                }
                sb.Append(')');
                break;
            case IfExpr f:
                sb.Append("(if ");
                AppendExpr(sb, f.Condition);
                sb.Append(' ');
                AppendExpr(sb, f.Then);
                sb.Append(' ');
                AppendExpr(sb, f.Else);
                sb.Append(')');
                break;
            case MethodCallExpr m:
                sb.Append("(method ").Append(m.Name).Append(' ');
                AppendExpr(sb, m.Receiver);
                AppendList(sb, m.Arguments);
                sb.Append(')');
                break;
            case FunctionCallExpr c:
                sb.Append("(call ");
                AppendPath(sb, c.Path);
                AppendList(sb, c.Arguments);
                sb.Append(')');
                break;
            case SetExpr s:
                sb.Append("(set");
                AppendList(sb, s.Elements);
                sb.Append(')');
                break;
            case RecordExpr r:
                sb.Append("(record");
                foreach (var entry in r.Entries)
                {
                    sb.Append(' ');
                    AppendString(sb, entry.Key);
                    sb.Append(' ');
                    AppendExpr(sb, entry.Value);
                }
                sb.Append(')');
                break;
            default:
                throw new ArgumentException("unknown expression node " + expr.GetType().Name, nameof(expr));
        }
    }

    private static void AppendList(StringBuilder sb, IReadOnlyList<Expr> list)
    {
        foreach (var item in list)
        {
            sb.Append(' ');
            AppendExpr(sb, item);
        }
    }

    private static string OperatorText(BinaryOperator op) => op switch
    {
        BinaryOperator.Or => "||",
        BinaryOperator.And => "&&",
        BinaryOperator.Equal => "==",
        BinaryOperator.NotEqual => "!=",
        BinaryOperator.Less => "<",
        BinaryOperator.LessEqual => "<=",
        BinaryOperator.Greater => ">",
        BinaryOperator.GreaterEqual => ">=",
        BinaryOperator.In => "in",
        BinaryOperator.Add => "+",
        BinaryOperator.Subtract => "-",
        _ => "*",
    };

    private static void AppendPath(StringBuilder sb, IReadOnlyList<string> path) => sb.AppendJoin("::", path);

    private static void AppendEntity(StringBuilder sb, EntityReference entity)
    {
        AppendPath(sb, entity.TypePath);
        sb.Append("::");
        AppendString(sb, entity.Id);
    }

    private static void AppendString(StringBuilder sb, string value)
    {
        sb.Append('"');
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                AppendCodePoint(sb, char.ConvertToUtf32(c, value[i + 1]));
                i++;
            }
            else
            {
                AppendCodePoint(sb, c);
            }
        }
        sb.Append('"');
    }

    // '"' and '\' get a backslash; every code point outside U+0020..U+007E prints as \u{X}: Cedrix choice.
    private static void AppendCodePoint(StringBuilder sb, int codePoint)
    {
        if (codePoint is '"' or '\\')
        {
            sb.Append('\\').Append((char)codePoint);
        }
        else if (codePoint is >= 0x20 and <= 0x7E)
        {
            sb.Append((char)codePoint);
        }
        else
        {
            sb.Append("\\u{").Append(codePoint.ToString("X", CultureInfo.InvariantCulture)).Append('}');
        }
    }
}
