using System.Text.Json;
using Cedrix.Model;

namespace Cedrix;

/// <summary>
/// The strict JSON layer shared by the entity, context and policy readers. A file of the root folder, not a module.
/// </summary>
internal static class StrictJson
{
    private const string ReservedSegment = "__cedar";

    /// <summary>Parses JSON text. Syntax errors become a diagnostic with a 1-based position.</summary>
    public static JsonDocument? ParseDocument(string json, out Diagnostic? diagnostic)
    {
        try
        {
            // Cedrix choice: a generous depth limit; the default of 64 is not a Cedar rule.
            diagnostic = null;
            return JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 512 });
        }
        catch (JsonException e)
        {
            // Cedrix choice: positions of JSON syntax errors only.
            diagnostic = new Diagnostic(
                "Invalid JSON: " + e.Message,
                (int)(e.LineNumber ?? 0) + 1,
                (int)(e.BytePositionInLine ?? 0) + 1);
            return null;
        }
        catch (ArgumentException) when (FindUnpairedSurrogate(json) is var at && at >= 0)
        {
            // The text is not valid UTF-16, so it cannot be transcoded to the UTF-8 the parser reads: report where.
            var line = 1;
            var lineStart = 0;
            for (var i = 0; i < at; i++)
            {
                if (json[i] == '\n')
                {
                    line++;
                    lineStart = i + 1;
                }
            }
            diagnostic = new Diagnostic("Invalid JSON: string is not valid Unicode", line, at - lineStart + 1);
            return null;
        }
    }

    private static int FindUnpairedSurrogate(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                i++;
            }
            else if (char.IsSurrogate(text[i]))
            {
                return i;
            }
        }
        return -1;
    }

    /// <summary>
    /// spec/docs/_auth/entities-syntax.md, "Entities": a type has no whitespace and does not use the reserved
    /// <c>__cedar</c>; shape IDENT {'::' IDENT} with IDENT [_a-zA-Z][_a-zA-Z0-9]* (Cedrix choice).
    /// </summary>
    public static bool IsValidEntityType(string type)
    {
        foreach (var segment in type.Split("::"))
        {
            if (segment.Length == 0 || segment == ReservedSegment || !(segment[0] == '_' || IsAsciiLetter(segment[0])))
            {
                return false;
            }
            foreach (var c in segment)
            {
                if (!(c == '_' || IsAsciiLetter(c) || (c >= '0' && c <= '9')))
                {
                    return false;
                }
            }
        }
        return true;
    }

    private static bool IsAsciiLetter(char c) => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');

    /// <summary>
    /// Reads the name of a property. False when the name is not valid Unicode (an unpaired surrogate escape), where
    /// <see cref="JsonProperty.Name"/> throws <see cref="InvalidOperationException"/>.
    /// </summary>
    public static bool TryGetName(JsonProperty property, out string name)
    {
        try
        {
            name = property.Name;
            return true;
        }
        catch (InvalidOperationException)
        {
            name = string.Empty;
            return false;
        }
    }

    /// <summary>
    /// Whether the name of a property is <paramref name="text"/>. False for a name that is not valid Unicode, where
    /// <see cref="JsonProperty.NameEquals(string)"/> throws <see cref="InvalidOperationException"/>: the caller then
    /// treats the name as unknown and reads it with <see cref="TryGetName"/>, which reports it.
    /// </summary>
    public static bool NameEquals(JsonProperty property, string text)
    {
        try
        {
            return property.NameEquals(text);
        }
        catch (InvalidOperationException)        {
            return false;
        }
    }

    /// <summary>Cedrix choice: a duplicate key in any JSON object the reader inspects is rejected.</summary>
    public static void RequireUniqueKeys(JsonElement element, string path)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return;
        }
        var count = element.GetPropertyCount();
        if (count < 2)
        {
            return;
        }
        var keys = new KeyTracker(count);
        try
        {
            foreach (var property in element.EnumerateObject())
            {
                if (!TryGetName(property, out var name))
                {
                    throw new ModelLoadException("string is not valid Unicode", path);
                }
                if (!keys.Add(name))
                {
                    throw new ModelLoadException($"duplicate key \"{name}\"", path);
                }
            }
        }
        finally
        {
            keys.Release();
        }
    }
}

/// <summary>
/// The names read so far in one JSON object. Up to <see cref="LinearLimit"/> names are compared linearly in an array
/// rented from the shared pool; larger objects also use one set. The owner calls <see cref="Release"/> in a finally block.
/// </summary>
internal struct KeyTracker
{
    private const int LinearLimit = 8;

    private string[]? _names;
    private int _count;
    private HashSet<string>? _set;

    /// <summary>Starts a tracker for an object with <paramref name="capacity"/> properties.</summary>
    public KeyTracker(int capacity)
    {
        _count = 0;
        _set = capacity > LinearLimit ? new HashSet<string>(StringComparer.Ordinal) : null;
        _set?.EnsureCapacity(capacity);
        _names = capacity > 0 ? System.Buffers.ArrayPool<string>.Shared.Rent(capacity) : null;
    }

    /// <summary>The names added so far, in order; only the entries added so far are valid.</summary>
    public readonly string[]? Names => _names;

    /// <summary>Adds a name; false when the object already had it.</summary>
    public bool Add(string name)
    {
        if (_set is not null)
        {
            if (!_set.Add(name))
            {
                return false;
            }
        }
        else
        {
            for (var i = 0; i < _count; i++)
            {
                if (string.Equals(_names![i], name, StringComparison.Ordinal))
                {
                    return false;
                }
            }
        }
        _names![_count++] = name;
        return true;
    }

    /// <summary>Returns the rented array. Safe to call twice.</summary>
    public void Release()
    {
        if (_names is not null)
        {
            System.Buffers.ArrayPool<string>.Shared.Return(_names, clearArray: true);
            _names = null;
        }
    }
}
