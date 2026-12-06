namespace Cedrix;

/// <summary>
/// A position in a source text, by the same convention as <see cref="Diagnostic"/>.
/// </summary>
/// <param name="Line">The 1-based line; <c>\n</c>, <c>\r\n</c> and <c>\r</c> each end one line.</param>
/// <param name="Column">The 1-based column, counted in UTF-16 code units.</param>
public readonly record struct SourcePosition(int Line, int Column);
