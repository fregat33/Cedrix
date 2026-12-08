using System.Globalization;
using System.Text;

namespace Cedrix.Syntax;

/// <summary>
/// Splits policy text into tokens on demand. A lexical error moves past the bad characters, so that the parser can report it and read on.
/// </summary>
internal sealed class Lexer(string text)
{
    private int index;

    /// <summary>
    /// Reads the next token. Throws <see cref="SyntaxError"/> on a lexical error, after moving past the bad characters
    /// (past the end of the text for an unterminated string), so that the next call reads on.
    /// </summary>
    public Token Next()
    {
        SkipWhitespaceAndComments();
        if (index >= text.Length)
        {
            return new Token(TokenKind.EndOfInput, text.Length, 0, "");
        }
        var start = index;
        var c = text[index];

        // spec/docs/_policies/syntax-grammar.md, "ANYIDENT": ['_''a'-'z''A'-'Z']['_''a'-'z''A'-'Z''0'-'9']*
        if (IsIdentifierStart(c))
        {
            index++;
            while (index < text.Length && IsIdentifierPart(text[index]))
            {
                index++;
            }
            return new Token(TokenKind.Identifier, start, index - start, text.Substring(start, index - start));
        }

        // spec/docs/_policies/syntax-grammar.md, "INT": the digits; the optional '-' is folded by the parser.
        if (IsDigit(c))
        {
            index++;
            while (index < text.Length && IsDigit(text[index]))
            {
                index++;
            }
            return new Token(TokenKind.Integer, start, index - start, text.Substring(start, index - start));
        }

        // spec/docs/_policies/syntax-grammar.md, "STR" and "PAT"
        if (c == '"')
        {
            return ScanString(start);
        }

        // spec/docs/_policies/templates.md: the only slots are '?principal' and '?resource'.
        if (c == '?')
        {
            return ScanSlot(start);
        }

        index++;
        TokenKind kind;
        switch (c)
        {
            case '(': kind = TokenKind.LeftParen; break;
            case ')': kind = TokenKind.RightParen; break;
            case '[': kind = TokenKind.LeftBracket; break;
            case ']': kind = TokenKind.RightBracket; break;
            case '{': kind = TokenKind.LeftBrace; break;
            case '}': kind = TokenKind.RightBrace; break;
            case ',': kind = TokenKind.Comma; break;
            case ';': kind = TokenKind.Semicolon; break;
            case '.': kind = TokenKind.Dot; break;
            case '@': kind = TokenKind.At; break;
            case '+': kind = TokenKind.Plus; break;
            case '-': kind = TokenKind.Minus; break;
            case '*': kind = TokenKind.Star; break;
            case ':': kind = Match(':') ? TokenKind.DoubleColon : TokenKind.Colon; break;
            case '!': kind = Match('=') ? TokenKind.NotEqual : TokenKind.Bang; break;
            case '<': kind = Match('=') ? TokenKind.LessEqual : TokenKind.Less; break;
            case '>': kind = Match('=') ? TokenKind.GreaterEqual : TokenKind.Greater; break;
            case '=':
                kind = Match('=') ? TokenKind.EqualEqual : throw new SyntaxError(start, "unexpected character '=', expected '=='");
                break;
            case '&':
                kind = Match('&') ? TokenKind.AndAnd : throw new SyntaxError(start, "unexpected character '&', expected '&&'");
                break;
            case '|':
                kind = Match('|') ? TokenKind.OrOr : throw new SyntaxError(start, "unexpected character '|', expected '||'");
                break;
            default:
                // A stray non-BMP character is one error: its low surrogate is skipped with it.
                if (char.IsHighSurrogate(c) && index < text.Length && char.IsLowSurrogate(text[index]))
                {
                    index++;
                }
                throw new SyntaxError(start, "unexpected character " + Describe(c));
        }
        return new Token(kind, start, index - start, "");
    }

    // spec/docs/_policies/syntax-grammar.md, "Principal" and "Resource": '?principal' and '?resource' are one token
    // each. The messages for other text after '?' are a Cedrix choice.
    private Token ScanSlot(int start)
    {
        index++;
        if (index >= text.Length || !IsIdentifierStart(text[index]))
        {
            throw new SyntaxError(start, "unexpected character '?'");
        }
        while (index < text.Length && IsIdentifierPart(text[index]))
        {
            index++;
        }
        var slot = text.Substring(start, index - start);
        return slot is "?principal" or "?resource"
            ? new Token(TokenKind.Slot, start, index - start, slot)
            : throw new SyntaxError(start, "unknown template slot '" + slot + "', expected '?principal' or '?resource'");
    }

    private bool Match(char expected)
    {
        if (index < text.Length && text[index] == expected)
        {
            index++;
            return true;
        }
        return false;
    }

    // spec/docs/_policies/syntax-grammar.md, introduction: "The grammar ignores whitespace and comments."
    // A comment runs from '//' to the end of the line.
    private void SkipWhitespaceAndComments()
    {
        while (index < text.Length)
        {
            var c = text[index];
            if (char.IsWhiteSpace(c))
            {
                index++;
            }
            else if (c == '/' && index + 1 < text.Length && text[index + 1] == '/')
            {
                index += 2;
                while (index < text.Length && text[index] != '\n' && text[index] != '\r')
                {
                    index++;
                }
            }
            else
            {
                return;
            }
        }
    }

    // An unterminated string or a string with an invalid escape is reported at its opening quote: Cedrix choice.
    private Token ScanString(int start)
    {
        var i = start + 1;
        while (true)
        {
            if (i >= text.Length)
            {
                // The rest of the text is inside the string: nothing after it can be read as tokens.
                index = text.Length;
                throw new SyntaxError(start, "unterminated string literal");
            }
            var c = text[i];
            if (c == '"')
            {
                break;
            }
            i += c == '\\' ? 2 : 1;
        }
        index = i + 1;
        // Validated with the escapes of PAT, the larger set; STR is checked again where the grammar needs a STR.
        var error = StringDecoder.Validate(text, start + 1, i);
        if (error is not null)
        {
            throw new SyntaxError(start, error);
        }
        return new Token(TokenKind.String, start, index - start, "");
    }

    private static bool IsIdentifierStart(char c) => c == '_' || c is >= 'a' and <= 'z' || c is >= 'A' and <= 'Z';

    private static bool IsIdentifierPart(char c) => IsIdentifierStart(c) || IsDigit(c);

    private static bool IsDigit(char c) => c is >= '0' and <= '9';

    private static string Describe(char c) =>
        c is >= ' ' and <= '~'
            ? "'" + c + "'"
            : "U+" + ((int)c).ToString("X4", CultureInfo.InvariantCulture);
}

/// <summary>Decodes the body of a string literal (the text between the quotes).</summary>
internal static class StringDecoder
{
    /// <summary>Checks the escapes of a PAT body. Returns an error message, or null when the body is valid.</summary>
    public static string? Validate(string text, int start, int end) => Decode(text, start, end, true, null, null);

    /// <summary>Decodes a STR body. Returns an error message, or null and the value.</summary>
    public static string? DecodeString(string text, int start, int end, out string value)
    {
        var sb = new StringBuilder(end - start);
        var error = Decode(text, start, end, false, sb, null);
        value = sb.ToString();
        return error;
    }

    /// <summary>Decodes a PAT body. Returns an error message, or null and the pattern.</summary>
    public static string? DecodePattern(string text, int start, int end, out IReadOnlyList<PatternElement> pattern)
    {
        var elements = new List<PatternElement>(end - start);
        var error = Decode(text, start, end, true, null, elements);
        pattern = elements.AsReadOnly();
        return error;
    }

    // spec/docs/_policies/syntax-grammar.md, "STR": escapes \" \\ \n \r \t \0 \xHH (2-digit ASCII hex) and \u{...}
    // (1-6 hex digits). "PAT": a STR with \* allowed as an escape; spec/docs/_policies/syntax-operators.md, "like":
    // '*' is a wildcard and '\*' a literal asterisk.
    private static string? Decode(string text, int start, int end, bool pattern, StringBuilder? sb, List<PatternElement>? elements)
    {
        var i = start;
        while (i < end)
        {
            var c = text[i];
            if (c != '\\')
            {
                if (pattern && c == '*')
                {
                    elements?.Add(PatternWildcard.Instance);
                    i++;
                    continue;
                }
                var width = char.IsHighSurrogate(c) && i + 1 < end && char.IsLowSurrogate(text[i + 1]) ? 2 : 1;
                sb?.Append(text, i, width);
                elements?.Add(new PatternChar(width == 2 ? char.ConvertToUtf32(c, text[i + 1]) : c));
                i += width;
                continue;
            }
            if (i + 1 >= end)
            {
                return "unterminated escape sequence";
            }
            var e = text[i + 1];
            i += 2;
            int value;
            switch (e)
            {
                case 'n': value = '\n'; break;
                case 'r': value = '\r'; break;
                case 't': value = '\t'; break;
                case '0': value = 0; break;
                case '\\': value = '\\'; break;
                case '"': value = '"'; break;
                // Not in the list of "STR", but "STR" uses "the same string literal syntax as Rust string literals",
                // which have \'; corpus policies use it.
                case '\'': value = '\''; break;
                case '*':
                    if (!pattern)
                    {
                        return "invalid escape '\\*': it is allowed only in a 'like' pattern";
                    }
                    elements?.Add(new PatternChar('*'));
                    continue;
                case 'x':
                    if (i + 2 > end || HexValue(text[i]) < 0 || HexValue(text[i + 1]) < 0)
                    {
                        return "invalid escape '\\x': expected two hexadecimal digits";
                    }
                    value = HexValue(text[i]) * 16 + HexValue(text[i + 1]);
                    if (value > 0x7F)
                    {
                        // "2-digit ASCII hex escape": the value is ASCII.
                        return "invalid escape '\\x': the value must be at most 7F";
                    }
                    i += 2;
                    break;
                case 'u':
                    {
                        if (i >= end || text[i] != '{')
                        {
                            return "invalid escape '\\u': expected '{'";
                        }
                        var j = i + 1;
                        value = 0;
                        var digits = 0;
                        while (j < end && HexValue(text[j]) >= 0)
                        {
                            if (digits < 6)
                            {
                                value = value * 16 + HexValue(text[j]);
                            }
                            digits++;
                            j++;
                        }
                        if (digits == 0 || digits > 6 || j >= end || text[j] != '}')
                        {
                            return "invalid escape '\\u': expected 1 to 6 hexadecimal digits in braces";
                        }
                        // A surrogate or a value above 10FFFF is not a Unicode scalar value: Cedrix choice.
                        if (value is >= 0xD800 and <= 0xDFFF || value > 0x10FFFF)
                        {
                            return "invalid escape '\\u': the value is not a Unicode scalar value";
                        }
                        i = j + 1;
                        break;
                    }
                default:
                    return "invalid escape '\\" + e + "'";
            }
            if (sb is not null)
            {
                if (value <= 0xFFFF)
                {
                    sb.Append((char)value);
                }
                else
                {
                    sb.Append(char.ConvertFromUtf32(value));
                }
            }
            elements?.Add(new PatternChar(value));
        }
        return null;
    }

    private static int HexValue(char c) => c switch
    {
        >= '0' and <= '9' => c - '0',
        >= 'a' and <= 'f' => c - 'a' + 10,
        >= 'A' and <= 'F' => c - 'A' + 10,
        _ => -1,
    };
}
