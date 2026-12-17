using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Text.Xml.Internal;

namespace System.Text.Xml;

/// <summary>Controls how <see cref="Dom.XmlDocument"/> validates and indexes W3C <c>xml:id</c> attributes during parsing.</summary>
public enum XmlIdProcessingMode : byte
{
    /// <summary>
    /// Does not validate or eagerly index <c>xml:id</c> during parsing.
    /// <see cref="Dom.XmlDocument.TryGetElementById(string, out Dom.XmlElementView)"/> builds the index lazily on first use,
    /// and <see cref="Dom.XmlDocument.ValidateXmlIds"/> validates on demand.
    /// </summary>
    None = 0,

    /// <summary>
    /// Normalizes and indexes all <c>xml:id</c> attributes during parsing per W3C <c>xml:id</c> 1.0 §4.
    /// Invalid or duplicate IDs are recorded as non-fatal errors accessible via <see cref="Dom.XmlDocument.ValidateXmlIds"/>.
    /// </summary>
    Index = 1,

    /// <summary>
    /// Normalizes, validates, and indexes all <c>xml:id</c> attributes during parsing, throwing
    /// <see cref="FormatException"/> immediately on any non-NCName or duplicate <c>xml:id</c>.
    /// </summary>
    Strict = 2,
}

/// <summary>Identifies the category of a W3C <c>xml:id</c> 1.0 validation error.</summary>
public enum XmlIdErrorKind : byte
{
    /// <summary>The normalized <c>xml:id</c> value is not a valid XML NCName.</summary>
    InvalidNCName = 1,

    /// <summary>The normalized <c>xml:id</c> value duplicates an earlier <c>xml:id</c> in the same document.</summary>
    DuplicateId = 2,
}

/// <summary>Describes a single W3C <c>xml:id</c> 1.0 validation error reported on an element.</summary>
public sealed class XmlIdValidationError
{
    /// <summary>Initializes a new <see cref="XmlIdValidationError"/>.</summary>
    public XmlIdValidationError(XmlIdErrorKind kind, string value, int elementDocumentOrder, string message)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(message);
        Kind = kind;
        Value = value;
        ElementDocumentOrder = elementDocumentOrder;
        Message = message;
    }

    /// <summary>Gets the category of the <c>xml:id</c> error.</summary>
    public XmlIdErrorKind Kind { get; }

    /// <summary>Gets the normalized <c>xml:id</c> value that failed validation.</summary>
    public string Value { get; }

    /// <summary>Gets the preorder <see cref="Dom.XmlElementView.DocumentOrder"/> of the element carrying the offending attribute.</summary>
    public int ElementDocumentOrder { get; }

    /// <summary>Gets a human-readable description of the validation error.</summary>
    public string Message { get; }
}

/// <summary>Holds the outcome of W3C <c>xml:id</c> 1.0 validation across a document.</summary>
public sealed class XmlIdValidationResult
{
    internal static readonly XmlIdValidationResult Valid = new([]);

    /// <summary>Initializes a new <see cref="XmlIdValidationResult"/>.</summary>
    public XmlIdValidationResult(IReadOnlyList<XmlIdValidationError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        Errors = errors;
    }

    /// <summary>Gets a value indicating whether every <c>xml:id</c> attribute in the document is a unique valid NCName.</summary>
    public bool IsValid => Errors.Count == 0;

    /// <summary>Gets the list of <c>xml:id</c> errors in document order.</summary>
    public IReadOnlyList<XmlIdValidationError> Errors { get; }
}

/// <summary>W3C <c>xml:id</c> 1.0 (REC-xml-id-20050909) attribute normalization and NCName validation helpers.</summary>
public static class XmlId
{
    /// <summary>
    /// Normalizes an <c>xml:id</c> attribute value per W3C <c>xml:id</c> 1.0 §4 and XML 1.0 §3.3.3:
    /// converts XML whitespace (<c>#x9</c>, <c>#xA</c>, <c>#xD</c>) to <c>#x20</c>, strips leading and trailing
    /// <c>#x20</c>, and collapses internal sequences of <c>#x20</c> to a single <c>#x20</c>.
    /// </summary>
    public static string Normalize(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length == 0)
            return string.Empty;

        ReadOnlySpan<char> span = value.AsSpan();
        int start = 0;
        while (start < span.Length && IsXmlSpace(span[start]))
            start++;

        int end = span.Length;
        while (end > start && IsXmlSpace(span[end - 1]))
            end--;

        if (start == end)
            return string.Empty;

        ReadOnlySpan<char> trimmed = span[start..end];
        // Fast path: no leading/trailing whitespace and no tabs/newlines/double spaces.
        bool needsRewrite = start > 0 || end < span.Length;
        if (!needsRewrite)
        {
            for (int i = 0; i < trimmed.Length; i++)
            {
                char c = trimmed[i];
                if (c is '\t' or '\n' or '\r' || (c == ' ' && i + 1 < trimmed.Length && trimmed[i + 1] == ' '))
                {
                    needsRewrite = true;
                    break;
                }
            }
            if (!needsRewrite)
                return value;
        }

        return NormalizeTrimmed(trimmed);
    }

    /// <summary>
    /// Returns <see langword="true"/> if <paramref name="normalizedId"/> is a valid XML NCName under the selected XML 1.0 edition.
    /// </summary>
    public static bool IsValid(ReadOnlySpan<char> normalizedId, Xml10Edition edition = Xml10Edition.Fifth)
    {
        if (edition is not (Xml10Edition.Fourth or Xml10Edition.Fifth))
            ThrowHelper.ThrowArgumentOutOfRangeException(nameof(edition));
        return !normalizedId.IsEmpty && XmlNameCharacters.IsNCName(normalizedId, fourthEdition: edition == Xml10Edition.Fourth);
    }

    /// <summary>
    /// Normalizes <paramref name="rawValue"/> per W3C <c>xml:id</c> 1.0 §4 and checks whether the result is a valid XML NCName.
    /// </summary>
    public static bool TryNormalizeAndValidate(
        ReadOnlySpan<char> rawValue,
        [NotNullWhen(true)] out string? normalizedId,
        Xml10Edition edition = Xml10Edition.Fifth)
    {
        if (edition is not (Xml10Edition.Fourth or Xml10Edition.Fifth))
            ThrowHelper.ThrowArgumentOutOfRangeException(nameof(edition));

        int start = 0;
        while (start < rawValue.Length && IsXmlSpace(rawValue[start]))
            start++;

        int end = rawValue.Length;
        while (end > start && IsXmlSpace(rawValue[end - 1]))
            end--;

        if (start == end)
        {
            normalizedId = null;
            return false;
        }

        ReadOnlySpan<char> trimmed = rawValue[start..end];
        // Valid NCName cannot contain any XML whitespace at all, so any internal XML whitespace fails immediately.
        for (int i = 0; i < trimmed.Length; i++)
        {
            if (IsXmlSpace(trimmed[i]))
            {
                normalizedId = null;
                return false;
            }
        }

        if (!XmlNameCharacters.IsNCName(trimmed, fourthEdition: edition == Xml10Edition.Fourth))
        {
            normalizedId = null;
            return false;
        }

        normalizedId = new string(trimmed);
        return true;
    }

    /// <summary>
    /// Post-CDATA normalization per W3C <c>xml:id</c> 1.0 §4 and XML 1.0 §3.3.3:
    /// after CDATA attribute normalization (which already converted literal #x9/#xA/#xD to #x20
    /// while preserving character references like &amp;#x9;), strips leading/trailing #x20 and
    /// collapses internal #x20 runs without stripping #x9/#xA/#xD.
    /// </summary>
    internal static string NormalizePostCdata(string value)
    {
        if (value.Length == 0)
            return string.Empty;

        ReadOnlySpan<char> span = value.AsSpan();
        int start = 0;
        while (start < span.Length && span[start] == ' ')
            start++;

        int end = span.Length;
        while (end > start && span[end - 1] == ' ')
            end--;

        if (start == end)
            return string.Empty;

        ReadOnlySpan<char> trimmed = span[start..end];
        bool needsRewrite = start > 0 || end < span.Length;
        if (!needsRewrite)
        {
            for (int i = 0; i < trimmed.Length - 1; i++)
            {
                if (trimmed[i] == ' ' && trimmed[i + 1] == ' ')
                {
                    needsRewrite = true;
                    break;
                }
            }
            if (!needsRewrite)
                return value;
        }

        char[]? rented = null;
        try
        {
            Span<char> buf = trimmed.Length <= 256
                ? stackalloc char[256]
                : (rented = ArrayPool<char>.Shared.Rent(trimmed.Length));

            int written = 0;
            bool lastWasSpace = false;
            for (int i = 0; i < trimmed.Length; i++)
            {
                char c = trimmed[i];
                if (c == ' ')
                {
                    if (!lastWasSpace)
                    {
                        buf[written++] = ' ';
                        lastWasSpace = true;
                    }
                }
                else
                {
                    buf[written++] = c;
                    lastWasSpace = false;
                }
            }

            return new string(buf[..written]);
        }
        finally
        {
            if (rented is not null)
                ArrayPool<char>.Shared.Return(rented, clearArray: true);
        }
    }

    private static string NormalizeTrimmed(ReadOnlySpan<char> trimmed)
    {
        char[]? rented = null;
        try
        {
            Span<char> buf = trimmed.Length <= 256
                ? stackalloc char[256]
                : (rented = ArrayPool<char>.Shared.Rent(trimmed.Length));

            int written = 0;
            bool lastWasSpace = false;
            for (int i = 0; i < trimmed.Length; i++)
            {
                char c = trimmed[i];
                if (IsXmlSpace(c))
                {
                    if (!lastWasSpace)
                    {
                        buf[written++] = ' ';
                        lastWasSpace = true;
                    }
                }
                else
                {
                    buf[written++] = c;
                    lastWasSpace = false;
                }
            }

            return new string(buf[..written]);
        }
        finally
        {
            if (rented is not null)
                ArrayPool<char>.Shared.Return(rented, clearArray: true);
        }
    }

    private static bool IsXmlSpace(char c) => c is ' ' or '\t' or '\n' or '\r';
}
