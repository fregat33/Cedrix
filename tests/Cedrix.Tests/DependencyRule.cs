namespace Cedrix.Tests;

/// <summary>
/// The module dependency rule of AGENTS.md, checked on source text.
/// </summary>
public static class DependencyRule
{
    public static readonly IReadOnlyList<string> Modules =
        ["Syntax", "Model", "Extensions", "Evaluation", "Schema", "Validation"];

    private static readonly Dictionary<string, string[]> Allowed = new()
    {
        ["Syntax"] = [],
        ["Model"] = [],
        ["Extensions"] = ["Model"],
        ["Evaluation"] = ["Syntax", "Model", "Extensions"],
        ["Schema"] = ["Syntax", "Model"],
        ["Validation"] = ["Syntax", "Model", "Schema", "Extensions"],
    };

    /// <summary>
    /// Returns the forbidden modules that the source text of a file of <paramref name="module"/> refers to.
    /// A reference is the text <c>Cedrix.&lt;Module&gt;</c> followed by no identifier character.
    /// </summary>
    public static List<string> FindForbiddenImports(string module, string sourceText)
    {
        var allowed = Allowed[module];
        var found = new List<string>();
        foreach (var other in Modules)
        {
            if (other == module || allowed.Contains(other))
            {
                continue;
            }
            if (Refers(sourceText, "Cedrix." + other))
            {
                found.Add(other);
            }
        }
        return found;
    }

    private static bool Refers(string text, string name)
    {
        var index = 0;
        while ((index = text.IndexOf(name, index, StringComparison.Ordinal)) >= 0)
        {
            var end = index + name.Length;
            if (end >= text.Length || !(char.IsLetterOrDigit(text[end]) || text[end] == '_'))
            {
                return true;
            }
            index = end;
        }
        return false;
    }
}
