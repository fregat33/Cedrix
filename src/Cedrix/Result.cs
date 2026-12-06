namespace Cedrix;

/// <summary>
/// The outcome of an operation that either produces a value or reports diagnostics.
/// </summary>
/// <typeparam name="T">The type of the value on success.</typeparam>
public sealed class Result<T>
{
    private static readonly IReadOnlyList<Diagnostic> NoDiagnostics = Array.Empty<Diagnostic>();

    private Result(bool isSuccess, T? value, IReadOnlyList<Diagnostic> diagnostics)
    {
        IsSuccess = isSuccess;
        Value = value;
        Diagnostics = diagnostics;
    }

    /// <summary>True when the operation produced a value and no diagnostic.</summary>
    public bool IsSuccess { get; }

    /// <summary>The value on success; the default value (null for a reference type) on failure.</summary>
    public T? Value { get; }

    /// <summary>The diagnostics on failure; empty on success.</summary>
    public IReadOnlyList<Diagnostic> Diagnostics { get; }

    /// <summary>Creates a successful result.</summary>
    /// <param name="value">The value. Must not be null.</param>
    /// <returns>A result with <see cref="IsSuccess"/> true and no diagnostic.</returns>
    public static Result<T> Success(T value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new Result<T>(true, value, NoDiagnostics);
    }

    /// <summary>Creates a failed result with one diagnostic.</summary>
    /// <param name="diagnostic">The diagnostic. Must not be null.</param>
    /// <returns>A result with <see cref="IsSuccess"/> false and no value.</returns>
    public static Result<T> Failure(Diagnostic diagnostic)
    {
        ArgumentNullException.ThrowIfNull(diagnostic);
        return new Result<T>(false, default, new[] { diagnostic }.AsReadOnly());
    }

    /// <summary>Creates a failed result with the given diagnostics, in their order.</summary>
    /// <param name="diagnostics">The diagnostics. Must not be null or empty, nor contain null.</param>
    /// <returns>A result with <see cref="IsSuccess"/> false and no value.</returns>
    internal static Result<T> Failure(IReadOnlyList<Diagnostic> diagnostics)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        if (diagnostics.Count == 0)
        {
            throw new ArgumentException("A failure needs at least one diagnostic.", nameof(diagnostics));
        }
        var copy = new Diagnostic[diagnostics.Count];
        for (var i = 0; i < copy.Length; i++)
        {
            copy[i] = diagnostics[i] ?? throw new ArgumentException("A diagnostic is null.", nameof(diagnostics));
        }
        return new Result<T>(false, default, copy.AsReadOnly());
    }
}
