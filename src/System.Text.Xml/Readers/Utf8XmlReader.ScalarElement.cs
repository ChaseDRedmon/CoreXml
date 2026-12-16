namespace System.Text.Xml;

/// <summary>Exact unprefixed tag bytes for a prevalidated XML 1.0 name.</summary>
internal sealed class ScalarElement
{
    internal ScalarElement(string localName)
    {
        Name = XmlEncodedText.EncodeName(localName);
        _start = [(byte)'<', .. Name.EncodedUtf8Bytes, (byte)'>'];
        _end = [(byte)'<', (byte)'/', .. Name.EncodedUtf8Bytes, (byte)'>'];
    }

    internal XmlEncodedText Name { get; }
    private readonly byte[] _start;
    private readonly byte[] _end;
    internal ReadOnlySpan<byte> Start => _start;
    internal ReadOnlySpan<byte> End => _end;
}

public ref partial struct Utf8XmlReader
{
    internal readonly bool InElementContent => _phase == Utf8XmlReaderState.ReaderPhase.Content && _depth != 0;

    // Adjacent non-root siblings with identical, attribute-free opening tags have
    // the same stack and phase at both positions. Leave a split boundary untouched.
    internal bool TryMoveToSibling(ScalarElement element)
    {
        if (_fourthEdition || !_isSingleSegment || !InElementContent || _depth < 2 ||
            !_elementStack.TopEquals(element.Name.EncodedUtf8Bytes)) return false;
        ReadOnlySpan<byte> source = _buffer[_consumed..];
        if (!source.StartsWith(element.End) || !source[element.End.Length..].StartsWith(element.Start))
            return false;
        _consumed += element.End.Length + element.Start.Length;
        return true;
    }

    // Consume a complete text-only child. At a fragment, different spelling or more complex
    // content the normal token loop resumes at the opening '<', with all state untouched.
    internal bool TryReadScalarElement(ScalarElement element, out ReadOnlySpan<byte> raw, out bool escaped)
    {
        raw = default;
        escaped = false;
        if (_fourthEdition || !_isSingleSegment || !InElementContent || _depth >= _options.MaxDepth ||
            element.Name.EncodedUtf8Bytes.Length > _options.MaxNameLength) return false;
        ReadOnlySpan<byte> source = _buffer[_consumed..];
        if (!source.StartsWith(element.Start)) return false;
        ReadOnlySpan<byte> text = source[element.Start.Length..];
        int scan = 0;
        while (true)
        {
            int next = Internal.XmlTokenScan.Text.IndexOfNonPlainAscii(text[scan..]);
            if (next < 0) return false;
            scan += next;
            if (text[scan] != (byte)'&') break;
            if (!ValidateReferenceInSpan(text, ref scan, false, out _)) return false;
            escaped = true;
        }
        if (!text[scan..].StartsWith(element.End)) return false;
        // No namespace declarations or attributes, no net stack or phase change.
        raw = text[..scan];
        _consumed += element.Start.Length + scan + element.End.Length;
        return true;
    }
}
