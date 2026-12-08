namespace Cedrix.Syntax;

/// <summary>The kinds of tokens of the policy grammar (spec/docs/_policies/syntax-grammar.md).</summary>
internal enum TokenKind
{
    EndOfInput,
    Identifier,
    Integer,
    String,
    LeftParen,
    RightParen,
    LeftBracket,
    RightBracket,
    LeftBrace,
    RightBrace,
    Comma,
    Semicolon,
    Colon,
    DoubleColon,
    Dot,
    At,
    EqualEqual,
    NotEqual,
    Less,
    LessEqual,
    Greater,
    GreaterEqual,
    AndAnd,
    OrOr,
    Bang,
    Plus,
    Minus,
    Star,

    /// <summary><c>?principal</c> or <c>?resource</c> (spec/docs/_policies/templates.md).</summary>
    Slot,
}

/// <summary>
/// A token: its kind, its offset and length in the source text, and its text for identifiers, integers and slots
/// (empty for the other kinds).
/// </summary>
internal readonly record struct Token(TokenKind Kind, int Offset, int Length, string Text);

/// <summary>
/// A syntax error at a source offset. Internal only: <see cref="PolicyParser.ParsePolicies"/> turns it into a
/// <see cref="Diagnostic"/>, so no syntax error leaves the library as an exception.
/// </summary>
internal sealed class SyntaxError(int offset, string message) : Exception(message)
{
    public int Offset { get; } = offset;
}
