using System.Collections.Frozen;
using System.Globalization;
using CoreXml.Dom;

namespace CoreXml.Linking;

/// <summary>
/// Resolves shorthand <c>#id</c> fragments and W3C XPointer <c>element()</c> child-sequence expressions
/// over a <see cref="XmlDocument"/> using an O(N) identifier index.
/// </summary>
public sealed class XmlFragmentResolver
{
    private static ReadOnlySpan<byte> XmlNamespaceUtf8 => "http://www.w3.org/XML/1998/namespace"u8;

    private readonly XmlDocument _document;
    private readonly FrozenDictionary<string, int> _idIndex;
    private readonly FrozenDictionary<string, int>.AlternateLookup<ReadOnlySpan<char>> _idSpanLookup;
    private readonly int _maxXPointerDepth;

    /// <summary>Gets the number of unique identifiers indexed in the document.</summary>
    public int IndexedIdCount => _idIndex.Count;

    private XmlFragmentResolver(XmlDocument document, FrozenDictionary<string, int> idIndex, int maxXPointerDepth)
    {
        _document = document;
        _idIndex = idIndex;
        _idSpanLookup = idIndex.GetAlternateLookup<ReadOnlySpan<char>>();
        _maxXPointerDepth = maxXPointerDepth;
    }

    /// <summary>
    /// Builds an O(N) identifier index over <paramref name="document"/> supporting <c>xml:id</c>
    /// and any configured <see cref="XmlLinkOptions.CustomIdAttributes"/> (for example, <c>gml:id</c> or local <c>id</c>).
    /// </summary>
    /// <param name="document">The source document to index.</param>
    /// <param name="options">Optional bounded linking options.</param>
    /// <returns>A reusable <see cref="XmlFragmentResolver"/> bound to <paramref name="document"/>.</returns>
    public static XmlFragmentResolver BuildIdIndex(XmlDocument document, XmlLinkOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        XmlLinkOptions effective = options ?? XmlLinkOptions.Default;

        FrozenDictionary<string, int> index = BuildIndexCore(document, effective).ToFrozenDictionary(StringComparer.Ordinal);
        return new XmlFragmentResolver(document, index, effective.MaxXPointerDepth);
    }

    /// <summary>Attempts to resolve an element by raw identifier value (exact O(1) lookup).</summary>
    public bool TryGetById(string id, out XmlElementView element)
    {
        ArgumentNullException.ThrowIfNull(id);
        if (_idIndex.TryGetValue(id, out int order))
            return _document.TryGetElementAt(order, out element);

        element = default;
        return false;
    }

    /// <summary>
    /// Resolves a shorthand fragment (<c>#id</c> or <c>id</c>) or W3C XPointer <c>element()</c> expression
    /// (<c>element(id/1/2)</c> or <c>element(/1/2)</c>).
    /// Throws <see cref="XmlLinkingException"/> on malformed syntax, unsupported schemes, or missing targets.
    /// </summary>
    public XmlElementView Resolve(string fragmentOrPointer)
    {
        if (TryResolve(fragmentOrPointer, out XmlElementView element))
            return element;

        throw XmlLinkingException.Create(
            XmlLinkingFailureKind.TargetNotFound,
            "CXML_LINK_TARGET_NOT_FOUND",
            $"Fragment or XPointer target '{fragmentOrPointer}' was not found.",
            fragmentOrPointer);
    }

    /// <summary>
    /// Attempts to resolve a shorthand fragment (<c>#id</c> or <c>id</c>) or W3C XPointer <c>element()</c> expression.
    /// Returns <see langword="false"/> if the target ID does not exist or a child index is out of bounds.
    /// Throws <see cref="XmlLinkingException"/> on malformed syntax, unsupported schemes, or depth limit violations.
    /// </summary>
    public bool TryResolve(string fragmentOrPointer, out XmlElementView element)
    {
        ArgumentNullException.ThrowIfNull(fragmentOrPointer);

        ReadOnlySpan<char> pointer = fragmentOrPointer.AsSpan();
        if (pointer.Length > 0 && pointer[0] == '#')
            pointer = pointer[1..];

        if (pointer.IsEmpty)
        {
            throw XmlLinkingException.Create(
                XmlLinkingFailureKind.InvalidXPointer,
                "CXML_LINK_INVALID_XPOINTER",
                "Fragment or XPointer expression must not be empty.",
                fragmentOrPointer);
        }

        if (pointer.IndexOf('%') >= 0)
        {
            string decoded = Uri.UnescapeDataString(pointer.ToString());
            pointer = decoded.AsSpan();
        }

        int openParen = pointer.IndexOf('(');
        if (openParen >= 0)
            return TryResolveSchemePointer(fragmentOrPointer, pointer, openParen, out element);

        if (pointer.IndexOf(')') >= 0)
        {
            throw XmlLinkingException.Create(
                XmlLinkingFailureKind.InvalidXPointer,
                "CXML_LINK_INVALID_XPOINTER",
                $"Unmatched ')' in fragment '{fragmentOrPointer}'.",
                fragmentOrPointer);
        }

        if (!XmlName.IsValidNCName(pointer))
        {
            throw XmlLinkingException.Create(
                XmlLinkingFailureKind.InvalidXPointer,
                "CXML_LINK_INVALID_XPOINTER",
                $"Shorthand pointer '{fragmentOrPointer}' is not a valid XML NCName.",
                fragmentOrPointer);
        }

        if (_idSpanLookup.TryGetValue(pointer, out int order))
            return _document.TryGetElementAt(order, out element);

        element = default;
        return false;
    }

    private bool TryResolveSchemePointer(
        string original,
        ReadOnlySpan<char> pointer,
        int openParen,
        out XmlElementView element)
    {
        ReadOnlySpan<char> scheme = pointer[..openParen];
        if (!XmlName.IsValidNCName(scheme))
        {
            throw XmlLinkingException.Create(
                XmlLinkingFailureKind.InvalidXPointer,
                "CXML_LINK_INVALID_XPOINTER",
                $"Invalid XPointer scheme name in '{original}'.",
                original);
        }

        if (pointer[^1] != ')')
        {
            throw XmlLinkingException.Create(
                XmlLinkingFailureKind.InvalidXPointer,
                "CXML_LINK_INVALID_XPOINTER",
                $"XPointer expression '{original}' is missing a closing ')' or has trailing content.",
                original);
        }

        if (!scheme.SequenceEqual("element".AsSpan()))
        {
            throw XmlLinkingException.Create(
                XmlLinkingFailureKind.UnsupportedXPointerScheme,
                "CXML_LINK_UNSUPPORTED_SCHEME",
                $"XPointer scheme '{scheme}' is not supported. Only shorthand IDs and element() are supported.",
                original);
        }

        ReadOnlySpan<char> body = pointer[(openParen + 1)..^1];
        if (body.IsEmpty)
        {
            throw XmlLinkingException.Create(
                XmlLinkingFailureKind.InvalidXPointer,
                "CXML_LINK_INVALID_XPOINTER",
                "XPointer element() expression must not be empty.",
                original);
        }

        // Reject nested/unbalanced parentheses inside element() data.
        if (body.IndexOfAny('(', ')') >= 0)
        {
            throw XmlLinkingException.Create(
                XmlLinkingFailureKind.InvalidXPointer,
                "CXML_LINK_INVALID_XPOINTER",
                $"Invalid syntax inside element() XPointer '{original}'.",
                original);
        }

        return TryResolveElementScheme(original, body, out element);
    }

    private bool TryResolveElementScheme(
        string original,
        ReadOnlySpan<char> body,
        out XmlElementView element)
    {
        element = default;
        XmlElementView current;
        ReadOnlySpan<char> remaining;
        int segmentCount = 0;

        if (body[0] == '/')
        {
            // Document-root child sequence: /1[/child]*
            remaining = body[1..];
            if (remaining.IsEmpty)
            {
                throw XmlLinkingException.Create(
                    XmlLinkingFailureKind.InvalidXPointer,
                    "CXML_LINK_INVALID_XPOINTER",
                    $"Invalid root child sequence in '{original}'.",
                    original);
            }

            int rootIndex = ParseChildSequenceSegment(original, ref remaining);
            segmentCount++;
            EnsureDepth(segmentCount, original);

            if (rootIndex != 1)
                return false;

            current = _document.RootElement;
        }
        else
        {
            int slash = body.IndexOf('/');
            ReadOnlySpan<char> idSpan = slash >= 0 ? body[..slash] : body;
            if (!XmlName.IsValidNCName(idSpan))
            {
                throw XmlLinkingException.Create(
                    XmlLinkingFailureKind.InvalidXPointer,
                    "CXML_LINK_INVALID_XPOINTER",
                    $"Identifier '{idSpan}' in element() XPointer '{original}' is not a valid XML NCName.",
                    original);
            }

            if (!_idSpanLookup.TryGetValue(idSpan, out int order) ||
                !_document.TryGetElementAt(order, out current))
            {
                return false;
            }

            remaining = slash >= 0 ? body[(slash + 1)..] : [];
            if (slash >= 0 && remaining.IsEmpty)
            {
                throw XmlLinkingException.Create(
                    XmlLinkingFailureKind.InvalidXPointer,
                    "CXML_LINK_INVALID_XPOINTER",
                    $"Trailing '/' in element() XPointer '{original}'.",
                    original);
            }
        }

        while (!remaining.IsEmpty)
        {
            int childIndex = ParseChildSequenceSegment(original, ref remaining);
            segmentCount++;
            EnsureDepth(segmentCount, original);

            if (!TryGetNthChildElement(current, childIndex, out current))
                return false;
        }

        element = current;
        return true;
    }

    private void EnsureDepth(int segmentCount, string original)
    {
        if (segmentCount > _maxXPointerDepth)
        {
            throw XmlLinkingException.Create(
                XmlLinkingFailureKind.LimitExceeded,
                "CXML_LINK_MAX_XPOINTER_DEPTH",
                string.Create(CultureInfo.InvariantCulture, $"XPointer element() sequence exceeded maximum depth of {_maxXPointerDepth}."),
                original);
        }
    }

    private static int ParseChildSequenceSegment(string original, ref ReadOnlySpan<char> remaining)
    {
        int slash = remaining.IndexOf('/');
        ReadOnlySpan<char> seg = slash >= 0 ? remaining[..slash] : remaining;
        if (seg.IsEmpty || seg[0] == '0')
        {
            throw XmlLinkingException.Create(
                XmlLinkingFailureKind.InvalidXPointer,
                "CXML_LINK_INVALID_XPOINTER",
                $"Invalid child sequence index '{seg}' in XPointer '{original}'. Indices must be positive base-10 integers.",
                original);
        }

        int value = 0;
        for (int i = 0; i < seg.Length; i++)
        {
            char c = seg[i];
            if ((uint)(c - '0') > 9)
            {
                throw XmlLinkingException.Create(
                    XmlLinkingFailureKind.InvalidXPointer,
                    "CXML_LINK_INVALID_XPOINTER",
                    $"Invalid character '{c}' in element() child sequence '{original}'.",
                    original);
            }

            if (value > (int.MaxValue - (c - '0')) / 10)
            {
                throw XmlLinkingException.Create(
                    XmlLinkingFailureKind.InvalidXPointer,
                    "CXML_LINK_INVALID_XPOINTER",
                    $"Child sequence index '{seg}' overflows Int32 in '{original}'.",
                    original);
            }

            value = (value * 10) + (c - '0');
        }

        if (slash >= 0)
        {
            remaining = remaining[(slash + 1)..];
            if (remaining.IsEmpty)
            {
                throw XmlLinkingException.Create(
                    XmlLinkingFailureKind.InvalidXPointer,
                    "CXML_LINK_INVALID_XPOINTER",
                    $"Trailing '/' in element() XPointer '{original}'.",
                    original);
            }
        }
        else
        {
            remaining = [];
        }

        return value;
    }

    private static bool TryGetNthChildElement(XmlElementView parent, int oneBasedIndex, out XmlElementView child)
    {
        int current = 0;
        foreach (XmlElementView candidate in parent.EnumerateElements())
        {
            current++;
            if (current == oneBasedIndex)
            {
                child = candidate;
                return true;
            }
        }

        child = default;
        return false;
    }

    private static Dictionary<string, int> BuildIndexCore(XmlDocument document, XmlLinkOptions options)
    {
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        IReadOnlyList<XmlExpandedName> customIds = options.CustomIdAttributes;
        int customCount = customIds.Count;
        bool rejectDuplicates = options.RejectDuplicateIds;
        int maxNodes = options.MaxGraphNodes;
        int rowCount = document.RowCount;
        int scannedNodes = 0;

        for (int i = 0; i < rowCount; i++)
        {
            if (!document.TryGetElementAt(i, out XmlElementView element))
                continue;

            scannedNodes++;
            if (scannedNodes > maxNodes)
            {
                throw XmlLinkingException.Create(
                    XmlLinkingFailureKind.LimitExceeded,
                    "CXML_LINK_MAX_NODES",
                    string.Create(CultureInfo.InvariantCulture, $"Document exceeded the maximum graph node limit of {maxNodes}."));
            }

            if (!element.HasAttributes)
                continue;

            foreach (XmlAttributeView attr in element.EnumerateAttributes())
            {
                bool isXmlId = attr.NamespaceUriEquals(XmlNamespaceUtf8) && attr.LocalNameEquals("id"u8);
                bool isCustomId = !isXmlId && customCount > 0 && MatchesCustomId(attr, customIds);
                if (!isXmlId && !isCustomId)
                    continue;

                string raw = attr.Value;
                if (!XmlId.TryNormalizeAndValidate(raw.AsSpan(), out string? normalized) || normalized is null)
                {
                    if (isXmlId)
                    {
                        throw XmlLinkingException.Create(
                            XmlLinkingFailureKind.InvalidLink,
                            "CXML_LINK_INVALID_XML_ID",
                            $"Attribute xml:id value '{raw}' is not a valid XML NCName.",
                            raw);
                    }

                    string trimmed = XmlId.Normalize(raw);
                    if (trimmed.Length == 0)
                        continue;
                    normalized = trimmed;
                }

                if (!index.TryAdd(normalized, element.DocumentOrder) && rejectDuplicates)
                {
                    throw XmlLinkingException.Create(
                        XmlLinkingFailureKind.DuplicateId,
                        "CXML_LINK_DUPLICATE_ID",
                        string.Create(CultureInfo.InvariantCulture, $"Duplicate identifier '{normalized}' found at element order {element.DocumentOrder}."),
                        normalized);
                }
            }
        }

        return index;
    }

    private static bool MatchesCustomId(XmlAttributeView attr, IReadOnlyList<XmlExpandedName> customIds)
    {
        for (int i = 0; i < customIds.Count; i++)
        {
            XmlExpandedName candidate = customIds[i];
            if (attr.LocalNameEquals(candidate.Name.AsSpan()) &&
                attr.NamespaceUriEquals(candidate.Namespace.AsSpan()))
            {
                return true;
            }
        }
        return false;
    }
}
