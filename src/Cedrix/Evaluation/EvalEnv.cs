using Cedrix.Model;

namespace Cedrix.Evaluation;

/// <summary>
/// The per-request evaluation environment, built once per <c>IsAuthorized</c> call: the request, the entity store and
/// the entity values of principal, action and resource, so a variable read does not allocate.
/// </summary>
internal sealed class EvalEnv
{
    public EvalEnv(Request request, EntityStore entities)
    {
        Request = request;
        Entities = entities;
        Principal = new EntityValue(request.Principal);
        Action = new EntityValue(request.Action);
        Resource = new EntityValue(request.Resource);
    }

    public Request Request { get; }

    public EntityStore Entities { get; }

    public EntityValue Principal { get; }

    public EntityValue Action { get; }

    public EntityValue Resource { get; }
}
