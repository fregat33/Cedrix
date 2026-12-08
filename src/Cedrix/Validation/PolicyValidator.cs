using Cedrix.Syntax;

namespace Cedrix.Validation;

/// <summary>spec/lean/Cedar/Validation/Validator.lean, validate, checkEntities and typecheckPolicyWithEnvironments.</summary>
internal static class PolicyValidator
{
    /// <summary>
    /// spec/lean/Cedar/Validation/Validator.lean, validate: every policy is checked; the first error of each failing
    /// policy is reported (Cedrix choice). Impossible policies go to <paramref name="warnings"/>
    /// (Cedrix choice). The last <c>linkedTemplates.Count</c> policies are template-linked, each from the template at
    /// the same place of <paramref name="linkedTemplates"/>.
    /// </summary>
    public static List<ValidationError> Validate(
        IReadOnlyList<Policy> policies, IReadOnlyList<Policy> linkedTemplates, SourceMap source, CedarSchema schema,
        List<ValidationError> warnings)
    {
        var view = ValidationSchema.For(schema);
        var environments = view.Environments;
        var errors = new List<ValidationError>();
        var staticCount = policies.Count - linkedTemplates.Count;
        for (var i = 0; i < policies.Count; i++)
        {
            var template = i < staticCount ? null : linkedTemplates[i - staticCount];
            if (TypecheckPolicyWithEnvironments(policies[i], template, source, view, environments, warnings) is { } error)
            {
                errors.Add(error);
            }
        }
        return errors;
    }

    /// <summary>
    /// spec/lean/Cedar/Validation/Validator.lean, typecheckPolicyWithEnvironments: checkEntities first, then the
    /// policy in every environment; when every type is ff the policy is impossible. Lean makes impossiblePolicy an
    /// error; it is a warning here (spec/docs/_policies/validation.md lines 127 to 129, Cedrix choice).
    /// </summary>
    private static ValidationError? TypecheckPolicyWithEnvironments(
        Policy policy, Policy? template, SourceMap source, ValidationSchema schema,
        IReadOnlyList<TypeEnvironment> environments, List<ValidationError> warnings)
    {
        // A template-linked policy is not in the text: its statement is that of its template (Cedrix choice).
        var statement = template ?? policy;
        var expr = ToExpr(template is null ? policy : WithUnlocatedScope(policy));
        if (CheckEntities(schema, source, expr) is { } entityError)
        {
            return new ValidationError(policy.Id, entityError.Kind, entityError.Message)
            {
                Position = entityError.Position ?? source.PositionOf(statement),
            };
        }
        var allFalse = true;
        foreach (var env in environments)
        {
            // spec/lean/Cedar/Validation/Validator.lean, typecheckPolicy: the type must be a boolean.
            var result = new Typechecker(env, source).TypeOf(expr, []);
            if (result.Error is { } e)
            {
                return new ValidationError(policy.Id, e.Kind, e.Message + " (action " + env.Action.Id + ")")
                {
                    Position = e.Position ?? source.PositionOf(statement),
                };
            }
            if (!Subtyping.IsSubtype(result.Type!, CedarType.AnyBool))
            {
                return new ValidationError(policy.Id, "unexpectedType", "the policy has type " + result.Type!.Show())
                {
                    Position = source.PositionOf(statement),
                };
            }
            // spec/lean/Cedar/Validation/Validator.lean, allFalse.
            allFalse &= result.Type!.Equals(CedarType.False);
        }
        if (allFalse)
        {
            warnings.Add(new ValidationError(
                policy.Id, "impossiblePolicy", "the policy is false in every environment of the schema")
            {
                Position = source.PositionOf(statement),
            });
        }
        return null;
    }

    // The entity references of the scope that a linked policy shares with its template (the action, and a constraint
    // without a slot) have positions in the text. Copies have none, so that an error in the scope of a linked policy
    // takes the position of the template statement (Cedrix choice). The conditions keep their nodes.
    private static Policy WithUnlocatedScope(Policy linked) => linked with
    {
        Principal = Unlocated(linked.Principal),
        Action = new ActionConstraint(linked.Action.Kind, linked.Action.Entities.Select(Unlocated).ToList()),
        Resource = Unlocated(linked.Resource),
    };

    private static ScopeConstraint Unlocated(ScopeConstraint scope) =>
        scope.Entity is { } entity ? new ScopeConstraint(scope.Kind, scope.EntityType, Unlocated(entity)) : scope;

    private static EntityReference Unlocated(EntityReference entity) => new(entity.TypePath, entity.Id);

    /// <summary>
    /// spec/lean/Cedar/Validation/Validator.lean, checkEntities: every entity literal is a valid entity uid of the
    /// schema or an action of it; every <c>is</c> type is an entity type or an action type of the schema.
    /// </summary>
    private static TypeError? CheckEntities(ValidationSchema schema, SourceMap source, Expr x)
    {
        switch (x)
        {
            case EntityLiteral e:
            {
                var uid = Typechecker.Uid(e.Entity);
                return schema.IsValidEntityUid(uid) || schema.ContainsAction(uid)
                    ? null
                    : new TypeError("unknownEntity", "unknown entity " + uid.Type + "::\"" + uid.Id + "\"")
                    {
                        Position = source.PositionOf(e),
                    };
            }
            case IsExpr i:
            {
                var type = Typechecker.Join(i.EntityType);
                if (!schema.ContainsEntityType(type) && !schema.IsActionType(type))
                {
                    return new TypeError("unknownEntity", "unknown entity type " + type) { Position = source.PositionOf(i) };
                }
                return CheckEntities(schema, source, i.Target)
                    ?? (i.In is null ? null : CheckEntities(schema, source, i.In));
            }
            case BoolLiteral or LongLiteral or StringLiteral or VariableExpr:
                return null;
            case IfExpr i:
                return CheckEntities(schema, source, i.Condition)
                    ?? CheckEntities(schema, source, i.Then)
                    ?? CheckEntities(schema, source, i.Else);
            case BinaryExpr b:
                return CheckEntities(schema, source, b.Left) ?? CheckEntities(schema, source, b.Right);
            case UnaryExpr u:
                return CheckEntities(schema, source, u.Operand);
            case AttributeAccessExpr a:
                return CheckEntities(schema, source, a.Target);
            case HasExpr h:
                return CheckEntities(schema, source, h.Target);
            case LikeExpr l:
                return CheckEntities(schema, source, l.Target);
            case MethodCallExpr m:
                return CheckEntities(schema, source, m.Receiver) ?? CheckAll(schema, source, m.Arguments);
            case FunctionCallExpr f:
                return CheckAll(schema, source, f.Arguments);
            case SetExpr s:
                return CheckAll(schema, source, s.Elements);
            case RecordExpr r:
            {
                foreach (var entry in r.Entries)
                {
                    if (CheckEntities(schema, source, entry.Value) is { } err)
                    {
                        return err;
                    }
                }
                return null;
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(x), x.GetType().Name);
        }
    }

    private static TypeError? CheckAll(ValidationSchema schema, SourceMap source, IEnumerable<Expr> xs)
    {
        foreach (var x in xs)
        {
            if (CheckEntities(schema, source, x) is { } e)
            {
                return e;
            }
        }
        return null;
    }

    /// <summary>
    /// spec/lean/Cedar/Spec/Policy.lean, Policy.toExpr, built as a syntax tree (Cedrix choice):
    /// <c>principalScope &amp;&amp; (actionScope &amp;&amp; (resourceScope &amp;&amp; conditions))</c>.
    /// </summary>
    private static Expr ToExpr(Policy policy) =>
        And(Scope(policy.Principal, Variable.Principal),
            And(ActionScope(policy.Action),
                And(Scope(policy.Resource, Variable.Resource),
                    Conditions(policy.Conditions))));

    private static Expr And(Expr a, Expr b) => new BinaryExpr(BinaryOperator.And, a, b);

    private static readonly Expr True = new BoolLiteral(true);

    /// <summary>
    /// spec/lean/Cedar/Spec/Policy.lean, Scope.toExpr. <c>is T in E</c> is the syntax <c>v is T in E</c>, which the
    /// typechecker reads as <c>v is T &amp;&amp; v in E</c> (Scope.toExpr, <c>.isMem</c>).
    /// </summary>
    private static Expr Scope(ScopeConstraint scope, Variable v) => scope.Kind switch
    {
        ScopeConstraintKind.Any => True,
        ScopeConstraintKind.Equal => new BinaryExpr(BinaryOperator.Equal, new VariableExpr(v), new EntityLiteral(scope.Entity!)),
        ScopeConstraintKind.In => new BinaryExpr(BinaryOperator.In, new VariableExpr(v), new EntityLiteral(scope.Entity!)),
        ScopeConstraintKind.Is => new IsExpr(new VariableExpr(v), scope.EntityType!, null),
        ScopeConstraintKind.IsIn => new IsExpr(new VariableExpr(v), scope.EntityType!, new EntityLiteral(scope.Entity!)),
        _ => throw new ArgumentOutOfRangeException(nameof(scope)),
    };

    /// <summary>spec/lean/Cedar/Spec/Policy.lean, ActionScope.toExpr: <c>action in [..]</c> is <c>in</c> with a set.</summary>
    private static Expr ActionScope(ActionConstraint action) => action.Kind switch
    {
        ActionConstraintKind.Any => True,
        ActionConstraintKind.Equal => new BinaryExpr(BinaryOperator.Equal, new VariableExpr(Variable.Action), new EntityLiteral(action.Entities[0])),
        ActionConstraintKind.In => new BinaryExpr(BinaryOperator.In, new VariableExpr(Variable.Action), new EntityLiteral(action.Entities[0])),
        ActionConstraintKind.InSet => new BinaryExpr(
            BinaryOperator.In,
            new VariableExpr(Variable.Action),
            new SetExpr(EntityLiterals(action.Entities))),
        _ => throw new ArgumentOutOfRangeException(nameof(action)),
    };

    private static List<Expr> EntityLiterals(IReadOnlyList<EntityReference> entities)
    {
        var list = new List<Expr>(entities.Count);
        foreach (var e in entities)
        {
            list.Add(new EntityLiteral(e));
        }
        return list;
    }

    /// <summary>
    /// spec/lean/Cedar/Spec/Policy.lean, Conditions.toExpr and Condition.toExpr: an empty list is <c>true</c>, the
    /// conditions nest to the right, <c>unless</c> is <c>!</c>.
    /// </summary>
    private static Expr Conditions(IReadOnlyList<Condition> conditions)
    {
        if (conditions.Count == 0)
        {
            return True;
        }
        var expr = Condition(conditions[^1]);
        for (var i = conditions.Count - 2; i >= 0; i--)
        {
            expr = And(Condition(conditions[i]), expr);
        }
        return expr;
    }

    private static Expr Condition(Condition c) =>
        c.Kind == ConditionKind.When ? c.Body : new UnaryExpr(UnaryOperator.Not, c.Body);
}
