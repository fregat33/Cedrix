using Cedrix.Syntax;

namespace Cedrix.Schema;

internal enum SchemaTokenKind { Identifier, String, Punctuation, EndOfInput }

/// <summary>A token with the 1-based line and column of its first character. <c>Text</c> is the decoded value of a string.</summary>
internal sealed record SchemaToken(SchemaTokenKind Kind, string Text, int Line, int Column);

/// <summary>A schema error at a position; returned as a value, never thrown.</summary>
internal sealed record SchemaError(string Message, int Line, int Column);

/// <summary>
/// Splits a human-readable schema into tokens (Cedrix choice: a lexer of its own, so that the policy lexer is unchanged).
/// </summary>
internal static class SchemaLexer
{
    /// <summary>
    /// Tokenizes <paramref name="text"/>. Returns the lexical errors in source order (empty when there is none), at most
    /// <paramref name="maxErrors"/>; the last token is EndOfInput. At each lexical error an EndOfInput token is placed at
    /// its position, and lexing resumes after the bad character, or at the next newline for a bad string. After the
    /// <paramref name="maxErrors"/>-th error, lexing stops there.
    /// </summary>
    public static List<SchemaError> Tokenize(string text, int maxErrors, out List<SchemaToken> tokens)
    {
        tokens = new List<SchemaToken>();
        var errors = new List<SchemaError>();
        var index = 0;
        var line = 1;
        var lineStart = 0;
        while (true)
        {
            // spec/docs/_schema/human-readable-schema-grammar.md, "WHITESPC" and "COMMENT" ('//' up to the end of the line)
            while (index < text.Length)
            {
                var w = text[index];
                if (w == '\n')
                {
                    index++;
                    line++;
                    lineStart = index;
                }
                else if (char.IsWhiteSpace(w))
                {
                    index++;
                }
                else if (w == '/' && index + 1 < text.Length && text[index + 1] == '/')
                {
                    while (index < text.Length && text[index] != '\n')
                    {
                        index++;
                    }
                }
                else
                {
                    break;
                }
            }

            var column = index - lineStart + 1;
            if (index >= text.Length)
            {
                tokens.Add(new SchemaToken(SchemaTokenKind.EndOfInput, "", line, column));
                return errors;
            }

            var c = text[index];
            if (IsIdentifierStart(c))
            {
                // spec/docs/_schema/human-readable-schema-grammar.md, "ANYIDENT"
                var start = index;
                index++;
                while (index < text.Length && (IsIdentifierStart(text[index]) || (text[index] >= '0' && text[index] <= '9')))
                {
                    index++;
                }
                tokens.Add(new SchemaToken(SchemaTokenKind.Identifier, text.Substring(start, index - start), line, column));
            }
            else if (c == '"')
            {
                // spec/docs/_schema/human-readable-schema-grammar.md, "STR": the escapes of the policy grammar
                var start = index + 1;
                var i = start;
                while (i < text.Length && text[i] != '"' && text[i] != '\n')
                {
                    i += text[i] == '\\' && i + 1 < text.Length && text[i + 1] != '\n' ? 2 : 1;
                }
                var value = "";
                var error = i >= text.Length || text[i] != '"'
                    ? "unterminated string literal"
                    : StringDecoder.DecodeString(text, start, i, out value);
                if (error is not null)
                {
                    // A string ends at a newline: lexing resumes at the next newline.
                    var newline = text.IndexOf('\n', index);
                    if (Stop(errors, tokens, new SchemaError(error, line, column), maxErrors))
                    {
                        return errors;
                    }
                    index = newline < 0 ? text.Length : newline;
                    continue;
                }
                tokens.Add(new SchemaToken(SchemaTokenKind.String, value, line, column));
                index = i + 1;
            }
            else if (c == ':' && index + 1 < text.Length && text[index + 1] == ':')
            {
                tokens.Add(new SchemaToken(SchemaTokenKind.Punctuation, "::", line, column));
                index += 2;
            }
            else if ("{}[]()<>,;:=?@".Contains(c))
            {
                tokens.Add(new SchemaToken(SchemaTokenKind.Punctuation, c.ToString(), line, column));
                index++;
            }
            else
            {
                if (Stop(errors, tokens, new SchemaError($"unexpected character '{c}'", line, column), maxErrors))
                {
                    return errors;
                }
                // Lexing resumes after the bad character (both halves of a surrogate pair).
                index += char.IsHighSurrogate(c) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]) ? 2 : 1;
            }
        }
    }

    // Records a lexical error and places an EndOfInput token at its position. Returns true when it is the last error
    // allowed: lexing stops there.
    private static bool Stop(List<SchemaError> errors, List<SchemaToken> tokens, SchemaError error, int maxErrors)
    {
        errors.Add(error);
        tokens.Add(new SchemaToken(SchemaTokenKind.EndOfInput, "", error.Line, error.Column));
        return errors.Count >= maxErrors;
    }

    private static bool IsIdentifierStart(char c) => c == '_' || (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');
}
