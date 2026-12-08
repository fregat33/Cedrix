using Cedrix.Model;

namespace Cedrix;

/// <summary>
/// The link of a template-linked policy: the template and the values of its slots
/// (spec/lean/Cedar/Spec/Template.lean, TemplateLinkedPolicy).
/// </summary>
/// <param name="TemplateId">The id of the template.</param>
/// <param name="NewId">The id of the linked policy.</param>
/// <param name="Principal">The value of <c>?principal</c>; null when the template has no such slot.</param>
/// <param name="Resource">The value of <c>?resource</c>; null when the template has no such slot.</param>
public sealed record TemplateLink(string TemplateId, string NewId, EntityUid? Principal, EntityUid? Resource);
