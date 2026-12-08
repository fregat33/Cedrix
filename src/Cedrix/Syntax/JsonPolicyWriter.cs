using System.Text;
using System.Text.Json;

namespace Cedrix.Syntax;

/// <summary>
/// Writes policies in the JSON policy format of spec/docs/_policies/json-format.md. Throws
/// <see cref="NotSupportedException"/> for a node that has no JSON form.
/// </summary>
internal static class JsonPolicyWriter
{
    private static readonly HashSet<string> BinaryMethods =
        new(StringComparer.Ordinal) { "contains", "containsAll", "containsAny", "hasTag", "getTag" };

    // The extension methods of the library (ExtensionFunctions.Call, the names that take a receiver).
    private static readonly HashSet<string> ExtensionMethods = new(StringComparer.Ordinal)
    {
        "lessThan", "lessThanOrEqual", "greaterThan", "greaterThanOrEqual",
        "isIpv4", "isIpv6", "isLoopback", "isMulticast", "isInRange",
        "offset", "durationSince", "toDate", "toTime",
        "toMilliseconds", "toSeconds", "toMinutes", "toHours", "toDays",
    };

    // Keys of a JsonExpr object that a function of the same name would collide with.
    private static readonly HashSet<string> ReservedKeys = new(StringComparer.Ordinal)
    {
        "Value", "Var", "Slot", "!", "neg", "isEmpty", "==", "!=", "in", "<", "<=", ">", ">=", "&&", "||", "+", "-", "*",
        ".", "has", "is", "like", "if-then-else", "Set", "Record",
    };

    /// <summary>
    /// Writes a policy set: the static policies and the templates under their ids, and the template links, each in order
    /// (spec/docs/_policies/json-format.md, "Representing a policy set with JSON").
    /// </summary>
    internal static string WriteSet(
        IEnumerable<Policy> policies,
        IReadOnlyList<Policy> templates,
        IEnumerable<(string TemplateId, string NewId, EntityReference? Principal, EntityReference? Resource)> links)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, NewLine = "\n" }))
        {
            writer.WriteStartObject();
            writer.WriteStartObject("staticPolicies");
            foreach (var policy in policies)
            {
                writer.WritePropertyName(policy.Id);
                WritePolicy(writer, policy);
            }
            writer.WriteEndObject();
            writer.WriteStartObject("templates");
            foreach (var template in templates)
            {
                writer.WritePropertyName(template.Id);
                WritePolicy(writer, template);
            }
            writer.WriteEndObject();
            // spec/docs/_policies/json-format.md, "templateLinks": templateId, newId and values.
            writer.WriteStartArray("templateLinks");
            foreach (var link in links)
            {
                writer.WriteStartObject();
                writer.WriteString("templateId", link.TemplateId);
                writer.WriteString("newId", link.NewId);
                writer.WriteStartObject("values");
                if (link.Principal is not null)
                {
                    WriteEntityProperty(writer, "?principal", link.Principal);
                }
                if (link.Resource is not null)
                {
                    WriteEntityProperty(writer, "?resource", link.Resource);
                }
                writer.WriteEndObject();
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void WritePolicy(Utf8JsonWriter w, Policy policy)
    {
        w.WriteStartObject();
        w.WriteString("effect", policy.Effect == Effect.Permit ? "permit" : "forbid");
        w.WritePropertyName("principal");
        WriteScope(w, policy.Principal, "?principal");
        w.WritePropertyName("action");
        WriteAction(w, policy.Action);
        w.WritePropertyName("resource");
        WriteScope(w, policy.Resource, "?resource");
        w.WriteStartArray("conditions");
        foreach (var condition in policy.Conditions)
        {
            w.WriteStartObject();
            w.WriteString("kind", condition.Kind == ConditionKind.When ? "when" : "unless");
            w.WritePropertyName("body");
            WriteExpr(w, condition.Body);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        if (policy.Annotations.Count > 0)
        {
            w.WriteStartObject("annotations");
            foreach (var annotation in policy.Annotations)
            {
                w.WriteString(annotation.Key, annotation.Value);
            }
            w.WriteEndObject();
        }
        w.WriteEndObject();
    }

    // spec/docs/_policies/json-format.md, "Entity and slot values": a slot is written in place of the entity.
    private static void WriteTarget(Utf8JsonWriter w, ScopeConstraint scope, string slotName)
    {
        if (scope.IsSlot)
        {
            w.WriteString("slot", slotName);
        }
        else
        {
            WriteEntityProperty(w, "entity", scope.Entity!);
        }
    }

    private static void WriteScope(Utf8JsonWriter w, ScopeConstraint scope, string slotName)
    {
        w.WriteStartObject();
        switch (scope.Kind)
        {
            case ScopeConstraintKind.Any:
                w.WriteString("op", "All");
                break;
            case ScopeConstraintKind.Equal:
                w.WriteString("op", "==");
                WriteTarget(w, scope, slotName);
                break;
            case ScopeConstraintKind.In:
                w.WriteString("op", "in");
                WriteTarget(w, scope, slotName);
                break;
            case ScopeConstraintKind.Is:
                w.WriteString("op", "is");
                w.WriteString("entity_type", string.Join("::", scope.EntityType!));
                break;
            default:
                w.WriteString("op", "is");
                w.WriteString("entity_type", string.Join("::", scope.EntityType!));
                w.WriteStartObject("in");
                WriteTarget(w, scope, slotName);
                w.WriteEndObject();
                break;
        }
        w.WriteEndObject();
    }

    private static void WriteAction(Utf8JsonWriter w, ActionConstraint action)
    {
        w.WriteStartObject();
        switch (action.Kind)
        {
            case ActionConstraintKind.Any:
                w.WriteString("op", "All");
                break;
            case ActionConstraintKind.Equal:
                w.WriteString("op", "==");
                WriteEntityProperty(w, "entity", action.Entities[0]);
                break;
            case ActionConstraintKind.In:
                w.WriteString("op", "in");
                WriteEntityProperty(w, "entity", action.Entities[0]);
                break;
            default:
                w.WriteString("op", "in");
                w.WriteStartArray("entities");
                foreach (var entity in action.Entities)
                {
                    WriteEntity(w, entity);
                }
                w.WriteEndArray();
                break;
        }
        w.WriteEndObject();
    }

    private static void WriteEntityProperty(Utf8JsonWriter w, string name, EntityReference entity)
    {
        w.WritePropertyName(name);
        WriteEntity(w, entity);
    }

    private static void WriteEntity(Utf8JsonWriter w, EntityReference entity)
    {
        w.WriteStartObject();
        w.WriteString("type", string.Join("::", entity.TypePath));
        w.WriteString("id", entity.Id);
        w.WriteEndObject();
    }

    private static void WriteValue(Utf8JsonWriter w, Action<Utf8JsonWriter> value)
    {
        w.WriteStartObject();
        w.WritePropertyName("Value");
        value(w);
        w.WriteEndObject();
    }

    private static void WriteExpr(Utf8JsonWriter w, Expr expr)
    {
        switch (expr)
        {
            case BoolLiteral b:
                WriteValue(w, x => x.WriteBooleanValue(b.Value));
                break;
            case LongLiteral l:
                WriteValue(w, x => x.WriteNumberValue(l.Value));
                break;
            case StringLiteral s:
                WriteValue(w, x => x.WriteStringValue(s.Value));
                break;
            case EntityLiteral e:
                WriteValue(w, x =>
                {
                    x.WriteStartObject();
                    x.WritePropertyName("__entity");
                    WriteEntity(x, e.Entity);
                    x.WriteEndObject();
                });
                break;
            case VariableExpr v:
                w.WriteStartObject();
                w.WriteString("Var", v.Variable switch
                {
                    Variable.Principal => "principal",
                    Variable.Action => "action",
                    Variable.Resource => "resource",
                    _ => "context",
                });
                w.WriteEndObject();
                break;
            case UnaryExpr u:
                w.WriteStartObject();
                w.WriteStartObject(u.Operator == UnaryOperator.Not ? "!" : "neg");
                w.WritePropertyName("arg");
                WriteExpr(w, u.Operand);
                w.WriteEndObject();
                w.WriteEndObject();
                break;
            case BinaryExpr b:
                WriteLeftRight(w, BinaryKey(b.Operator), b.Left, b.Right);
                break;
            case AttributeAccessExpr a:
                w.WriteStartObject();
                w.WriteStartObject(".");
                w.WritePropertyName("left");
                WriteExpr(w, a.Target);
                w.WriteString("attr", a.Attribute);
                w.WriteEndObject();
                w.WriteEndObject();
                break;
            case HasExpr h:
                w.WriteStartObject();
                w.WriteStartObject("has");
                w.WritePropertyName("left");
                WriteExpr(w, h.Target);
                if (h.Attributes.Count == 1)
                {
                    w.WriteString("attr", h.Attributes[0]);
                }
                else
                {
                    w.WriteStartArray("attr");
                    foreach (var attribute in h.Attributes)
                    {
                        w.WriteStringValue(attribute);
                    }
                    w.WriteEndArray();
                }
                w.WriteEndObject();
                w.WriteEndObject();
                break;
            case LikeExpr l:
                w.WriteStartObject();
                w.WriteStartObject("like");
                w.WritePropertyName("left");
                WriteExpr(w, l.Target);
                w.WriteStartArray("pattern");
                foreach (var element in l.Pattern)
                {
                    if (element is PatternChar c)
                    {
                        w.WriteStartObject();
                        w.WriteString("Literal", c.CodePoint > 0xFFFF ? char.ConvertFromUtf32(c.CodePoint) : ((char)c.CodePoint).ToString());
                        w.WriteEndObject();
                    }
                    else
                    {
                        w.WriteStringValue("Wildcard");
                    }
                }
                w.WriteEndArray();
                w.WriteEndObject();
                w.WriteEndObject();
                break;
            case IsExpr i:
                w.WriteStartObject();
                w.WriteStartObject("is");
                w.WritePropertyName("left");
                WriteExpr(w, i.Target);
                w.WriteString("entity_type", string.Join("::", i.EntityType));
                if (i.In is not null)
                {
                    w.WritePropertyName("in");
                    WriteExpr(w, i.In);
                }
                w.WriteEndObject();
                w.WriteEndObject();
                break;
            case IfExpr f:
                w.WriteStartObject();
                w.WriteStartObject("if-then-else");
                w.WritePropertyName("if");
                WriteExpr(w, f.Condition);
                w.WritePropertyName("then");
                WriteExpr(w, f.Then);
                w.WritePropertyName("else");
                WriteExpr(w, f.Else);
                w.WriteEndObject();
                w.WriteEndObject();
                break;
            case MethodCallExpr m:
                WriteMethod(w, m);
                break;
            case FunctionCallExpr c:
                {
                    var name = string.Join("::", c.Path);
                    if (ReservedKeys.Contains(name) || BinaryMethods.Contains(name) || ExtensionMethods.Contains(name))
                    {
                        throw new NotSupportedException($"the function name '{name}' collides with a JsonExpr key");
                    }
                    WriteArray(w, name, c.Arguments);
                    break;
                }
            case SetExpr s:
                WriteArray(w, "Set", s.Elements);
                break;
            case RecordExpr r:
                w.WriteStartObject();
                w.WriteStartObject("Record");
                foreach (var entry in r.Entries)
                {
                    w.WritePropertyName(entry.Key);
                    WriteExpr(w, entry.Value);
                }
                w.WriteEndObject();
                w.WriteEndObject();
                break;
            default:
                throw new NotSupportedException("unknown expression node " + expr.GetType().Name);
        }
    }

    private static void WriteMethod(Utf8JsonWriter w, MethodCallExpr m)
    {
        if (BinaryMethods.Contains(m.Name) && m.Arguments.Count == 1)
        {
            WriteLeftRight(w, m.Name, m.Receiver, m.Arguments[0]);
        }
        else if (m.Name == "isEmpty" && m.Arguments.Count == 0)
        {
            w.WriteStartObject();
            w.WriteStartObject("isEmpty");
            w.WritePropertyName("arg");
            WriteExpr(w, m.Receiver);
            w.WriteEndObject();
            w.WriteEndObject();
        }
        else if (ExtensionMethods.Contains(m.Name))
        {
            WriteArray(w, m.Name, new[] { m.Receiver }.Concat(m.Arguments).ToList());
        }
        else if (BinaryMethods.Contains(m.Name) || m.Name == "isEmpty")
        {
            throw new NotSupportedException($"the method '{m.Name}' is called with {m.Arguments.Count} argument(s)");
        }
        else
        {
            throw new NotSupportedException($"unknown method '{m.Name}'");
        }
    }

    private static void WriteArray(Utf8JsonWriter w, string key, IReadOnlyList<Expr> items)
    {
        w.WriteStartObject();
        w.WriteStartArray(key);
        foreach (var item in items)
        {
            WriteExpr(w, item);
        }
        w.WriteEndArray();
        w.WriteEndObject();
    }

    private static void WriteLeftRight(Utf8JsonWriter w, string key, Expr left, Expr right)
    {
        w.WriteStartObject();
        w.WriteStartObject(key);
        w.WritePropertyName("left");
        WriteExpr(w, left);
        w.WritePropertyName("right");
        WriteExpr(w, right);
        w.WriteEndObject();
        w.WriteEndObject();
    }

    private static string BinaryKey(BinaryOperator op) => op switch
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
}
