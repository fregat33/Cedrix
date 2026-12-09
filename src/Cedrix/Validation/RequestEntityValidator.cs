using System.Runtime.CompilerServices;
using Cedrix.Extensions;
using Cedrix.Model;

namespace Cedrix.Validation;

/// <summary>
/// Validation of a request and of an entity store against a schema.
/// Source: spec/lean/Cedar/Validation/RequestEntityValidator.lean.
/// </summary>
internal static class RequestEntityValidator
{
    /// <summary>
    /// spec/lean/Cedar/Validation/RequestEntityValidator.lean, validateRequest: some environment of the schema
    /// matches the request (instanceOfRequestType). Returns an error message, or null when the request is valid.
    /// </summary>
    public static string? ValidateRequest(Request request, CedarSchema schema)
    {
        var view = ValidationSchema.For(schema);
        // Environments are one per action, principal type and resource type (Validator.lean, Schema.environments);
        // only the environments of the request's action can match (instanceOfRequestType: request.action == env action).
        if (view.Actions.TryGetValue(request.Action, out var action))
        {
            foreach (var principal in action.PrincipalTypes)
            {
                foreach (var resource in action.ResourceTypes)
                {
                    if (InstanceOfEntityType(request.Principal, principal, view)
                        && InstanceOfEntityType(request.Resource, resource, view)
                        && InstanceOfType(request.Context, action.Context, view))
                    {
                        return null;
                    }
                }
            }
        }
        return "request could not be validated in any environment";
    }

    /// <summary>
    /// spec/lean/Cedar/Validation/RequestEntityValidator.lean, validateEntities (instanceOfSchema in every environment;
    /// the check does not depend on the environment, so it runs once, and not at all when the schema has no
    /// environment, as <c>forM</c> over an empty list does). Returns an error message, or null when the store is valid.
    /// A schema with external declarations follows spec/lean/Cedar/Validation/PartialRequestEntityValidator.lean,
    /// PartialSchema.validateEntities instead: every entity is checked, whatever the environments, an entity of an
    /// external type is an error, and no action has to exist.
    /// </summary>
    public static string? ValidateEntities(IReadOnlyDictionary<EntityUid, Entity> entities, CedarSchema schema)
    {
        var view = ValidationSchema.For(schema);
        if (!schema.IsComplete)
        {
            foreach (var (uid, data) in entities)
            {
                if (schema.EntityTypes.TryGetValue(uid.Type, out var type) && type.IsExternal)
                {
                    return $"entity {JsonValueReader.Format(uid)} has an external type and cannot be validated";
                }
                if (InstanceOfSchemaEntry(uid, data, view) is { } failure)
                {
                    return failure;
                }
            }
            return null;
        }
        if (view.Environments.Count == 0)
        {
            return null;
        }
        foreach (var (uid, data) in entities)
        {
            if (InstanceOfSchemaEntry(uid, data, view) is { } error)
            {
                return error;
            }
        }
        // instanceOfSchema, actionExists: the loader adds every schema action that the text does not list
        // (Cedrix choice), so every schema action is in the store here.
        foreach (var action in view.Actions.Keys)
        {
            if (!entities.ContainsKey(action))
            {
                return $"action entity {JsonValueReader.Format(action)} does not exist";
            }
        }
        return null;
    }

    /// <summary>spec/lean/Cedar/Validation/RequestEntityValidator.lean, instanceOfSchema, instanceOfSchemaEntry.</summary>
    private static string? InstanceOfSchemaEntry(EntityUid uid, Entity data, ValidationSchema view)
    {
        var named = JsonValueReader.Format(uid);
        if (view.EntityTypes.TryGetValue(uid.Type, out var entry))
        {
            // instanceOfEntitySchemaEntry
            if (entry.EnumIds is not null && !entry.EnumIds.Contains(uid.Id))
            {
                return $"invalid entity uid: {named}";
            }
            if (!InstanceOfType(data.Attributes, entry.Attributes, view))
            {
                return $"entity {named}: attributes do not match the schema";
            }
            foreach (var ancestor in data.Ancestors)
            {
                if (!entry.Ancestors.Contains(ancestor.Type) || !InstanceOfEntityType(ancestor, ancestor.Type, view))
                {
                    return $"entity {named}: ancestor {JsonValueReader.Format(ancestor)} is inconsistent with the schema";
                }
            }
            // instanceOfEntityTags
            if (entry.Tags is { } tagType)
            {
                foreach (var (_, tag) in data.Tags.Attributes)
                {
                    if (!InstanceOfType(tag, tagType, view))
                    {
                        return $"entity {named}: tags do not match the schema";
                    }
                }
            }
            else if (data.Tags.Count != 0)
            {
                return $"entity {named}: the entity type has no tags";
            }
            return null;
        }

        // instanceOfActionSchemaEntry
        if (data.Attributes.Count != 0)
        {
            return $"action entity {named} cannot have attributes";
        }
        if (data.Tags.Count != 0)
        {
            return $"action entity {named} cannot have tags";
        }
        if (!view.Actions.TryGetValue(uid, out var action))
        {
            return $"entity type of {named} is not defined in the schema";
        }
        return data.Ancestors.SetEquals(action.Ancestors)
            ? null
            : $"action entity {named}: ancestors are inconsistent with the schema";
    }

    /// <summary>
    /// spec/lean/Cedar/Validation/RequestEntityValidator.lean, instanceOfEntityType: the type is the expected one and the
    /// uid is valid in the schema (enum ids included) or is an action of the schema.
    /// </summary>
    private static bool InstanceOfEntityType(EntityUid uid, string type, ValidationSchema view) =>
        type == uid.Type && (view.IsValidEntityUid(uid) || view.ContainsAction(uid));

    /// <summary>
    /// spec/lean/Cedar/Validation/RequestEntityValidator.lean, instanceOfType, instanceOfBoolType, instanceOfExtType
    /// and requiredAttributePresent.
    /// </summary>
    private static bool InstanceOfType(Value value, CedarType type, ValidationSchema view)
    {
        switch (value, type)
        {
            case (BoolValue b, BoolCedarType bt):
                return bt.Kind == BoolKind.AnyBool || (bt.Kind == BoolKind.True) == b.Value;
            case (LongValue, IntCedarType):
            case (StringValue, StringCedarType):
                return true;
            case (EntityValue e, EntityCedarType et):
                return InstanceOfEntityType(e.Uid, et.EntityType, view);
            case (SetValue s, SetCedarType st):
                return s.Elements.All(element => InstanceOfType(element, st.Element, view));
            case (RecordValue r, RecordCedarType rt):
                foreach (var (name, attribute) in r.Attributes)
                {
                    // every key of the record is declared and holds an instance of its type
                    if (!rt.Attributes.TryGetValue(name, out var qualified) || !InstanceOfType(attribute, qualified.Type, view))
                    {
                        return false;
                    }
                }
                foreach (var (name, qualified) in rt.Attributes)
                {
                    if (qualified.Required && !r.TryGetValue(name, out _))
                    {
                        return false;
                    }
                }
                return true;
            case (ExtensionValue x, ExtCedarType xt):
                return (x, xt.Name) switch
                {
                    (DecimalValue, "decimal") => true,
                    (IpAddrValue, "ipaddr") => true,
                    (DatetimeValue, "datetime") => true,
                    (DurationValue, "duration") => true,
                    _ => false,
                };
            default:
                return false;
        }
    }
}
