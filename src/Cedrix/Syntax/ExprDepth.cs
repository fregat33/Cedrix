namespace Cedrix.Syntax;

/// <summary>
/// The depth of an expression tree, measured without recursion. A left-associative chain (<c>a || b || c</c>,
/// <c>x.a.b.c</c>) is built by a loop, so it nests without a bracket and without a stack guard; the consumers of the
/// tree (lowering, printing, writing, evaluation) recurse over it, so its depth is limited where it is built.
/// </summary>
internal static class ExprDepth
{
    /// <summary>The most nested levels an expression may have, counting the root as 1.</summary>
    public const int Max = 200;

    // The walk runs only on a condition with more nodes than <see cref="Max"/>; its stack is kept per thread so that
    // such conditions do not allocate it again.
    [ThreadStatic]
    private static Stack<(Expr Node, int Depth)>? cached;

    public static bool Exceeds(Expr root, int limit)
    {
        var pending = cached ??= new Stack<(Expr, int)>();
        pending.Clear();
        pending.Push((root, 1));
        try
        {
            while (pending.Count > 0)
            {
                var (node, depth) = pending.Pop();
                if (depth > limit)
                {
                    return true;
                }
                PushChildren(pending, node, depth + 1);
            }
            return false;
        }
        finally
        {
            pending.Clear();
        }
    }

    private static void PushChildren(Stack<(Expr Node, int Depth)> pending, Expr node, int depth)
    {
        switch (node)
        {
            case UnaryExpr u:
                pending.Push((u.Operand, depth));
                break;
            case BinaryExpr b:
                pending.Push((b.Left, depth));
                pending.Push((b.Right, depth));
                break;
            case AttributeAccessExpr a:
                pending.Push((a.Target, depth));
                break;
            case HasExpr h:
                pending.Push((h.Target, depth));
                break;
            case LikeExpr l:
                pending.Push((l.Target, depth));
                break;
            case IsExpr i:
                pending.Push((i.Target, depth));
                if (i.In is not null)
                {
                    pending.Push((i.In, depth));
                }
                break;
            case IfExpr f:
                pending.Push((f.Condition, depth));
                pending.Push((f.Then, depth));
                pending.Push((f.Else, depth));
                break;
            case MethodCallExpr m:
                pending.Push((m.Receiver, depth));
                PushAll(pending, m.Arguments, depth);
                break;
            case FunctionCallExpr c:
                PushAll(pending, c.Arguments, depth);
                break;
            case SetExpr s:
                PushAll(pending, s.Elements, depth);
                break;
            case RecordExpr r:
                for (var index = 0; index < r.Entries.Count; index++)
                {
                    pending.Push((r.Entries[index].Value, depth));
                }
                break;
        }
    }

    private static void PushAll(Stack<(Expr Node, int Depth)> pending, IReadOnlyList<Expr> nodes, int depth)
    {
        for (var index = 0; index < nodes.Count; index++)
        {
            pending.Push((nodes[index], depth));
        }
    }
}
