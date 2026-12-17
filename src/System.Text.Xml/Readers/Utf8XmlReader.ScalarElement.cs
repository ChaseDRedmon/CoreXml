namespace System.Text.Xml;

/// <summary>
/// Pre-encoded unprefixed start and end tag bytes (<c>&lt;name&gt;</c> and <c>&lt;/name&gt;</c>)
/// for a validated XML 1.0 NCName, used with <see cref="Utf8XmlReader"/> and <see cref="Utf8XmlWriter"/>
/// fused scalar-element fast paths.
/// </summary>
public sealed class XmlScalarElement
{
    /// <summary>
    /// Initializes a new <see cref="XmlScalarElement"/> for the specified unprefixed XML local name.
    /// </summary>
    /// <param name="localName">A valid XML 1.0 Fifth Edition NCName (without a namespace prefix).</param>
    public XmlScalarElement(string localName)
    {
        Name = XmlEncodedText.EncodeName(localName);
        _start = [(byte)'<', .. Name.EncodedUtf8Bytes, (byte)'>'];
        _end = [(byte)'<', (byte)'/', .. Name.EncodedUtf8Bytes, (byte)'>'];
    }

    /// <summary>Gets the pre-encoded local name.</summary>
    public XmlEncodedText Name { get; }

    private readonly byte[] _start;
    private readonly byte[] _end;

    /// <summary>Gets the UTF-8 encoded start tag bytes (<c>&lt;name&gt;</c>).</summary>
    public ReadOnlySpan<byte> StartTagUtf8 => _start;

    /// <summary>Gets the UTF-8 encoded end tag bytes (<c>&lt;/name&gt;</c>).</summary>
    public ReadOnlySpan<byte> EndTagUtf8 => _end;
}

public ref partial struct Utf8XmlReader
{
    /// <summary>
    /// Gets a value indicating whether the reader is currently positioned inside element content
    /// (after a start tag's attributes and before its matching end tag).
    /// </summary>
    public readonly bool InElementContent => _phase == Utf8XmlReaderState.ReaderPhase.Content && _depth != 0;

    /// <summary>
    /// Attempts to advance directly from the end of the current element to the content of an adjacent
    /// sibling element with the exact same unprefixed, attribute-free tag represented by <paramref name="element"/>.
    /// </summary>
    /// <param name="element">The pre-encoded unprefixed element tag to match.</param>
    /// <returns>
    /// <see langword="true"/> if the adjacent sibling matched and was consumed; otherwise <see langword="false"/>
    /// with the reader state left unchanged so normal token iteration can proceed.
    /// </returns>
    public bool TryMoveToSibling(XmlScalarElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        if (_fourthEdition || _xml11 || !_isSingleSegment || !InElementContent || _depth < 2 ||
            !_elementStack.TopEquals(element.Name.EncodedUtf8Bytes)) return false;
        ReadOnlySpan<byte> source = _buffer[_consumed..];
        ReadOnlySpan<byte> end = element.EndTagUtf8;
        ReadOnlySpan<byte> start = element.StartTagUtf8;
        if (!source.StartsWith(end) || !source[end.Length..].StartsWith(start))
            return false;
        _consumed += end.Length + start.Length;
        return true;
    }

    /// <summary>
    /// Attempts to read a complete attribute-free, text-only child element matching <paramref name="element"/>
    /// in a single step without pushing onto the element stack.
    /// </summary>
    /// <param name="element">The pre-encoded unprefixed child element tag to match.</param>
    /// <param name="raw">When this method returns <see langword="true"/>, the raw UTF-8 text bytes inside the element.</param>
    /// <param name="escaped">When this method returns <see langword="true"/>, indicates whether <paramref name="raw"/> contains entity or character references that require unescaping.</param>
    /// <returns>
    /// <see langword="true"/> if a complete text-only child element matched and was consumed; otherwise <see langword="false"/>
    /// with the reader state left unchanged so normal token iteration can proceed.
    /// </returns>
    public bool TryReadScalarElement(XmlScalarElement element, out ReadOnlySpan<byte> raw, out bool escaped)
    {
        ArgumentNullException.ThrowIfNull(element);
        raw = default;
        escaped = false;
        if (_fourthEdition || _xml11 || !_isSingleSegment || !InElementContent || _depth >= _options.MaxDepth ||
            element.Name.EncodedUtf8Bytes.Length > _options.MaxNameLength) return false;
        ReadOnlySpan<byte> source = _buffer[_consumed..];
        ReadOnlySpan<byte> start = element.StartTagUtf8;
        if (!source.StartsWith(start)) return false;
        ReadOnlySpan<byte> text = source[start.Length..];
        int scan = 0;
        while (true)
        {
            int next = Internal.XmlTokenScan.Text.IndexOfSpecial(text[scan..], ref escaped);
            if (next < 0) return false;
            scan += next;
            byte ch = text[scan];
            if (ch == (byte)'<') break;
            if (ch == (byte)'&')
            {
                if (!ValidateReferenceInSpan(text, ref scan, false, xml11: false, out _)) return false;
                escaped = true;
                continue;
            }
            if (ch == (byte)'\r')
            {
                escaped = true;
                scan++;
                continue;
            }
            if (ch == (byte)']')
            {
                if (scan + 2 < text.Length && text[scan + 1] == (byte)']' && text[scan + 2] == (byte)'>')
                    return false;
                scan++;
                continue;
            }
            if (ch < 0x80) return false;
            if (!ValidateUtf8ScalarInSpan(text, ref scan, _isFinalBlock, xml11: false, out _, out _)) return false;
        }
        ReadOnlySpan<byte> end = element.EndTagUtf8;
        if (!text[scan..].StartsWith(end)) return false;
        // No namespace declarations or attributes, no net stack or phase change.
        raw = text[..scan];
        _consumed += start.Length + scan + end.Length;
        return true;
    }
}
