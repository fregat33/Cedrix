namespace Cedrix;

/// <summary>
/// One error found in an input text, with the position of its first character.
/// A JSON syntax error has a 1-based line and column; any other JSON loading error has line 0 and column 0.
/// The message of an entity or context loading error names the entity and the attribute path; the message of a JSON policy or schema error starts with the JSON path.
/// </summary>
/// <param name="Message">A description of the error for a person.</param>
/// <param name="Line">The 1-based line of the error.</param>
/// <param name="Column">The 1-based column of the error, counted in UTF-16 code units.</param>
public sealed record Diagnostic(string Message, int Line, int Column);
