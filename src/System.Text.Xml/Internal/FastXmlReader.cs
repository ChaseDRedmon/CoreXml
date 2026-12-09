namespace System.Text.Xml.Internal;

using System.Collections.Generic;
using System.Text;

/// <summary>Fast, non-owning XML element reader over a UTF-8 byte array.</summary>
/// <remarks>
/// Parses elements in a single linear pass, bypassing the general <see cref="XmlReader"/> state
/// machine and per-char byte-to-char decoding. It is used by generated one-pass deserializers
/// (see issue #279). The input must be well-formed and start with (or after an optional
/// declaration of) the root element.
///
/// When the reader meets a feature the generated deserializer does not handle (attributes,
/// namespace prefixes, self-closing content elements, comments, or processing instructions) it
/// reports that through <see cref="HasAttributes"/> / <see cref="HasNamespacePrefix"/> /
/// <see cref="IsSelfClosing"/> or returns <c>false</c> from <see cref="NextTag"/>, so the
/// deserializer falls back to the reflection-based path.
///
/// The generated deserializer builds the model and assigns members while reading, so it assumes
/// side-effect-free constructors and property setters (as System.Text.Json does). When a document
/// falls back to reflection after a partial fast-path read, such side effects run once in the
/// discarded fast-path read and again during reflection.
/// </remarks>
public sealed class FastXmlReader
{
    private readonly byte[] _bytes;
    private int _i;
    private int _attrStart;
    private int _attrEnd;
    private readonly Stack<string?> _nsStack = new();
    private readonly Stack<HashSet<string>?> _xsiPrefixes = new();
    // Open element names as spans into _bytes for structural close-tag validation (issue #353): every consumed
    // opening tag pushes, every validated closing tag pops; a mismatch or an incomplete close sets StructuralError.
    private readonly Stack<(int Start, int Length)> _names = new();
    // Namespace prefixes declared in scope per element (attribute prefix validation, issue #358): every consumed
    // opening tag pushes one scope; null means "shares the parent's set" (the tag declares no prefixed namespaces).
    private readonly Stack<HashSet<string>?> _prefixScopes = new();

    private const string XsiNamespace = "http://www.w3.org/2001/XMLSchema-instance";

    // Duplicate-name detection stays a zero-allocation pairwise scan up to this many tokens per attribute
    // region, then upgrades once to an ordinal hash set (#376 review P2: bounds hostile-input work).
    private const int PairwiseDuplicateCap = 32;

    /// <summary>True if the most recently read opening tag has attributes.</summary>
    public bool HasAttributes { get; private set; }

    /// <summary>True if the most recently read tag name contains a namespace prefix.</summary>
    public bool HasNamespacePrefix { get; private set; }

    /// <summary>The namespace URI of the most recently read opening tag: its own default-namespace declaration (xmlns="uri"), or the inherited namespace of its parent element when it declares none.</summary>
    public string? NamespaceUri { get; private set; }

    /// <summary>True if the most recently read opening tag is self-closing (<c><Name/></c>).</summary>
    public bool IsSelfClosing { get; private set; }

    /// <summary>True once the reader has observed malformed structure: a closing tag that does not match its open
    /// element, content without a complete closing tag, markup inside character data, or a malformed attribute region —
    /// a bare name without '=', an unquoted or truncated value, or a namespace prefix no in-scope declaration binds.
    /// Generated deserializers check
    /// it where a read loop or text read completes and decline (falling back to reflection) instead of materializing.</summary>
    public bool StructuralError { get; private set; }

    public FastXmlReader(byte[] bytes)
    {
        _bytes = bytes ?? throw new ArgumentNullException(nameof(bytes));
    }

    public FastXmlReader(ReadOnlySpan<byte> bytes)
        : this(bytes.ToArray())
    {
    }

    /// <summary>Skips an optional leading XML declaration and the root element's opening tag.</summary>
    /// <returns>The root element name. <see cref="HasAttributes"/> / <see cref="HasNamespacePrefix"/> / <see cref="IsSelfClosing"/> describe the root tag.</returns>
    public ReadOnlySpan<byte> SkipRootOpenTag()
    {
        // Skip an optional leading XML declaration (<?xml ... ?>).
        if (_i + 2 < _bytes.Length && _bytes[_i] == (byte)'<' && _bytes[_i + 1] == (byte)'?')
        {
            int gt = IndexOf((byte)'>', _i);
            // A truncated declaration rejects the read instead of throwing, so the public entry point
            // falls back to reflection and reports the document with its own exception (issue #376).
            if (gt < 0) { StructuralError = true; _i = _bytes.Length; return default; }
            _i = gt + 1;
        }
        return ReadOpenTag();
    }

    /// <summary>Advances to the next element.</summary>
    /// <returns>True for an opening tag (name exposed, cursor just past '>'), false for a closing tag (name exposed), end of input, or an unexpected declaration/comment. The flags describe the read tag.</returns>
    public bool NextTag(out ReadOnlySpan<byte> name)
    {
        // Skip whitespace between elements.
        while (_i < _bytes.Length)
        {
            byte c = _bytes[_i];
            if (c == (byte)' ' || c == (byte)'\t' || c == (byte)'\n' || c == (byte)'\r') { _i++; continue; }
            break;
        }
        // A self-closing opening tag pushed a namespace scope that has no matching closing tag to pop it;
        // pop it here so the element's prefix declarations do not leak into subsequent siblings.
        if (IsSelfClosing) PopNamespace();
        if (_i >= _bytes.Length)
        {
            name = default; HasAttributes = false; HasNamespacePrefix = false; IsSelfClosing = false;
            return false;
        }
        if (_bytes[_i] != (byte)'<')
        {
            // Unexpected text outside an element — force the deserializer to fall back.
            name = default; HasAttributes = false; HasNamespacePrefix = false; IsSelfClosing = false;
            return false;
        }
        if (_i + 1 >= _bytes.Length)
        {
            name = default; return false;
        }
        byte c2 = _bytes[_i + 1];
        if (c2 == (byte)'/')
        {
            int gt = IndexOf((byte)'>', _i + 2);
            if (gt < 0)
            {
                name = default; return false;
            }
            name = CloseName(_i + 2, gt);
            _i = gt + 1;
            HasAttributes = false; HasNamespacePrefix = false; IsSelfClosing = false;
            PopNamespace();
            if (!NameMatchesTop(name)) StructuralError = true; // the closer does not match its opener: malformed
            else PopName();
            return false;
        }
        if (c2 == (byte)'?' || c2 == (byte)'!')
        {
            // A declaration, comment, or processing instruction in the element sequence is not
            // handled by the generated deserializer — force fallback.
            name = default; HasAttributes = false; HasNamespacePrefix = false; IsSelfClosing = false;
            return false;
        }
        name = ReadOpenTag();
        return true;
    }

    /// <summary>Reads the text content of the current leaf element (cursor just past its opening tag).</summary>
    /// <remarks>Advances past the matching closing tag and returns the decoded text. Literal character data has its line
    /// endings normalized before entity and character references are decoded, so a reference that decodes to CR or LF keeps
    /// those characters; CDATA sections contribute their content without entity decoding, with line endings inside them
    /// normalized like any other literal character data.</remarks>
    public string ReadText()
    {
        int start = _i;
        bool sawCdata = false;
        while (_i < _bytes.Length)
        {
            if (_bytes[_i] != (byte)'<') { RejectIllegalLiteralChar(_bytes[_i]); _i++; continue; }
            if (IsCdataAt(_i))
            {
                sawCdata = true;
                int close = IndexOfCdataEnd(_i + 9);
                _i = close < 0 ? _bytes.Length : close + 3; // an unterminated CDATA section consumes the remainder
                continue;
            }
            break; // the element's closing tag (or markup this path does not handle)
        }
        int end = _i;
        {
            int gt = IndexOf((byte)'>', _i);
            if (gt < 0 || _i + 1 >= _bytes.Length || _bytes[_i + 1] != (byte)'/')
            {
                // Content ran to EOF without a complete closing tag, or markup appeared inside the content.
                StructuralError = true;
            }
            else
            {
                if (!NameMatchesTop(CloseName(_i + 2, gt))) StructuralError = true;
                else PopName();
                _i = gt + 1; // past '>' of the closing tag (a mismatched closer is consumed too; the flag rejects the read)
            }
            PopNamespace(); // this leaf element's closing tag was consumed
        }

        if (!sawCdata) return DecodeLiteral(start, end - start);

        var text = new StringBuilder(end - start);
        int i = start;
        while (i < end)
        {
            if (_bytes[i] == (byte)'<' && IsCdataAt(i))
            {
                int contentStart = i + 9;
                int close = IndexOfCdataEnd(contentStart);
                int contentEnd = close < 0 ? end : close;
                text.Append(DecodeCdata(contentStart, contentEnd - contentStart));
                i = close < 0 ? end : close + 3;
                continue;
            }
            int segStart = i;
            while (i < end)
            {
                if (_bytes[i] == (byte)'<' && IsCdataAt(i)) break;
                RejectIllegalLiteralChar(_bytes[i]);
                i++;
            }
            text.Append(DecodeLiteral(segStart, i - segStart));
        }
        return text.ToString();
    }

    /// <summary>True when a '<![CDATA[' section starts exactly at <paramref name="i"/>.</summary>
    private bool IsCdataAt(int i) =>
        i + 9 <= _bytes.Length && _bytes.AsSpan(i, 9).SequenceEqual("<![CDATA["u8);

    /// <summary>Finds the ']]>' terminator at or after <paramref name="from"/>, returning its first byte's index or -1.</summary>
    private int IndexOfCdataEnd(int from)
    {
        while (true)
        {
            int g = IndexOf((byte)'>', from);
            if (g < 0) return -1;
            if (g >= from + 2 && _bytes[g - 1] == (byte)']' && _bytes[g - 2] == (byte)']') return g - 2;
            from = g + 1;
        }
    }

    /// <summary>Decodes one run of literal character data: line endings are normalized first (the XML line-end processing
    /// model applies to literal data, before references are decoded), then entity and character references are expanded.</summary>
    private string DecodeLiteral(int start, int length)
    {
        ReadOnlySpan<byte> literal = NormalizeLineEndings(_bytes, start, length) ?? _bytes.AsSpan(start, length);
        if (literal.Contains((byte)'&')) return Unescape(literal.ToArray());
        if (TryDecodeValue(literal, out var decoded)) return decoded;
        return ""; // malformed UTF-8 already latched; completion checks reject the read (#404)
    }

    /// <summary>Decodes CDATA section content: literal character data with line endings normalized, never entity-decoded.</summary>
    private string DecodeCdata(int start, int length)
    {
        // The ReadText scan jumps over CDATA spans, so their content is validated here (probe C4).
        for (int i = start; i < start + length; i++) RejectIllegalLiteralChar(_bytes[i]);
        ReadOnlySpan<byte> literal = NormalizeLineEndings(_bytes, start, length) ?? _bytes.AsSpan(start, length);
        if (TryDecodeValue(literal, out var decoded)) return decoded;
        return ""; // malformed UTF-8 already latched (#404)
    }

    /// <summary>Normalizes literal line endings (CRLF and lone CR become LF). Returns null when the range has no CR,
    /// so callers avoid a copy in the common case.</summary>
    private static byte[]? NormalizeLineEndings(byte[] bytes, int start, int length)
    {
        int end = start + length;
        bool hasCr = false;
        for (int i = start; i < end; i++)
            if (bytes[i] == (byte)'\r') { hasCr = true; break; }
        if (!hasCr) return null;
        // Count CRLF pairs for the exact shrunk size, then fill.
        int pairs = 0;
        for (int i = start; i < end; i++)
            if (bytes[i] == (byte)'\r' && i + 1 < end && bytes[i + 1] == (byte)'\n') { pairs++; i++; }
        var copy = new byte[length - pairs];
        int j = 0;
        for (int i = start; i < end;)
        {
            if (bytes[i] == (byte)'\r')
            {
                copy[j++] = (byte)'\n';
                i += (i + 1 < end && bytes[i + 1] == (byte)'\n') ? 2 : 1;
            }
            else copy[j++] = bytes[i++];
        }
        return copy;
    }

    /// <summary>True when only whitespace remains until end of input: the document's single root element is complete.
    /// Any trailing content makes this false so the deserializer declines and reflection reports the document.</summary>
    public bool AtDocumentEnd()
    {
        while (_i < _bytes.Length && IsWhitespace(_bytes[_i])) _i++;
        return _i >= _bytes.Length;
    }

    /// <summary>The comparison span for a closing tag's name: XML end tags allow legal whitespace ('S?') between the
    /// name and '&gt;', so trailing whitespace is trimmed before comparison.</summary>
    private ReadOnlySpan<byte> CloseName(int nameStart, int nameEnd)
    {
        while (nameEnd > nameStart && IsWhitespace(_bytes[nameEnd - 1])) nameEnd--;
        return _bytes.AsSpan(nameStart, nameEnd - nameStart);
    }

    /// <summary>True when <paramref name="name"/> equals the innermost open element's name (the validation target).
    /// Empty names never match: a closing tag without a name is malformed, as an opening tag without one cannot be
    /// meaningfully matched either.</summary>
    private bool NameMatchesTop(ReadOnlySpan<byte> name) =>
        name.Length > 0 && _names.Count > 0 && _names.Peek().Length > 0 &&
        _bytes.AsSpan(_names.Peek().Start, _names.Peek().Length).SequenceEqual(name);

    private void PopName()
    {
        if (_names.Count > 0) _names.Pop();
    }

    /// <summary>Skips the current element entirely (cursor just past its opening tag).</summary>
    /// <remarks>Advances past its matching closing tag.</remarks>
    public void SkipElement()
    {
        int depth = 1;
        while (_i < _bytes.Length)
        {
            if (_bytes[_i] == (byte)'<')
            {
                int gt = IndexOf((byte)'>', _i);
                if (gt < 0) break;
                bool isClose = gt > 0 && _bytes[_i + 1] == (byte)'/';
                if (isClose) depth--; else depth++;
                _i = gt + 1;
                if (depth == 0) break;
            }
            else _i++;
        }
    }

    /// <summary>Returns the value of the named attribute on the most recently read opening tag, unescaped and with
    /// literal whitespace normalized to space (XML attribute-value normalization), or <see langword="null"/> if absent.</summary>
    /// <remarks>Attributes are read from the tag's attribute region captured by the last opening-tag read; the value may be
    /// quoted with either single or double quotes, and legal 'S*' whitespace may surround the '=' (issue #358). Malformed
    /// regions are flagged through <see cref="StructuralError"/> by the opening-tag validation walk.</remarks>
    public string? ReadAttribute(string name)
    {
        int i = _attrStart;
        while (i < _attrEnd)
        {
            while (i < _attrEnd && IsWhitespace(_bytes[i])) i++;
            if (i >= _attrEnd) break;
            int nameStart = i;
            while (i < _attrEnd && _bytes[i] != (byte)'=' && !IsWhitespace(_bytes[i])) i++;
            int afterName = i;
            // XML allows 'S*' on both sides of '=': tolerate whitespace before it when deciding the match (#358).
            int eq = afterName;
            while (eq < _attrEnd && IsWhitespace(_bytes[eq])) eq++;
            bool hasEquals = eq < _attrEnd && _bytes[eq] == (byte)'=';
            if (hasEquals && IsName(_bytes.AsSpan(nameStart, afterName - nameStart), name))
            {
                int valStart = eq + 1;
                while (valStart < _attrEnd && IsWhitespace(_bytes[valStart])) valStart++;
                if (valStart < _attrEnd && (_bytes[valStart] == (byte)'\'' || _bytes[valStart] == (byte)'"'))
                {
                    byte quote = _bytes[valStart];
                    int valEnd = IndexOf(quote, valStart + 1);
                    if (valEnd < 0) return null;
                    // Literal whitespace in the value normalizes to space before references decode (#358):
                    // &amp;#9; stays a tab, a literal tab becomes a space, exactly as the reflection reader does.
                    return Unescape(NormalizeAttributeValue(_bytes.AsSpan(valStart + 1, valEnd - valStart - 1)));
                }
                // An unquoted or truncated value is malformed: the region validator flags it; there is nothing to bind.
                return null;
            }
            if (hasEquals)
            {
                // Skip past this attribute's value so the target name is never matched inside a quoted value
                // (e.g. note='inst:nil="true"').
                i = eq + 1;
                while (i < _attrEnd && IsWhitespace(_bytes[i])) i++;
                if (i < _attrEnd && (_bytes[i] == (byte)'\'' || _bytes[i] == (byte)'"'))
                {
                    byte quote = _bytes[i];
                    int valEnd = IndexOf(quote, i + 1);
                    i = valEnd < 0 ? _attrEnd : valEnd + 1;
                }
                else
                {
                    while (i < _attrEnd && !IsWhitespace(_bytes[i])) i++;
                }
            }
            else
            {
                // A bare name without '=' is malformed (the region validator flags it); resume after the token.
                i = afterName > nameStart ? afterName : nameStart + 1;
            }
        }
        return null;
    }

    /// <summary>Returns true if the most recently read opening tag carries a nil attribute in the xsi namespace
    /// (http://www.w3.org/2001/XMLSchema-instance) with the value "true" — the self-closing form the generated
    /// writer emits for null members. The attribute is resolved by its bound prefix, so any prefix bound to the
    /// xsi namespace is recognized (matching the reflection reader's GetAttribute("nil", Xsi)), rather than only
    /// a literal "xsi" prefix. When no prefix in scope is bound to the xsi namespace, it returns false so the
    /// deserializer falls back to reflection.</summary>
    public bool IsNilElement()
    {
        if (_xsiPrefixes.Count == 0) return false;
        var prefixes = _xsiPrefixes.Peek();
        if (prefixes is null || prefixes.Count == 0) return false;
        foreach (var prefix in prefixes)
        {
            if (ReadAttribute(prefix + ":nil") is string nil && System.Xml.XmlConvert.ToBoolean(nil)) return true;
        }
        return false;
    }

    /// <summary>Pushes the set of prefixes bound to the xsi namespace in the current scope onto the stack. The parent's
    /// set is shared (no allocation) when this element declares no prefixed namespace; otherwise a new set is built
    /// from the parent's, adding prefixes bound to the xsi namespace and removing any that are rebound to other
    /// namespaces.</summary>
    private void PushXsiPrefixes()
    {
        var parent = _xsiPrefixes.Count > 0 ? _xsiPrefixes.Peek() : null;
        if (_attrEnd <= _attrStart)
        {
            _xsiPrefixes.Push(parent);
            return;
        }
        // First pass: does this tag declare any prefixed namespace? Attribute values are skipped whole so quoted
        // text is never parsed as a declaration (issue #358).
        bool any = false;
        int i = _attrStart;
        while (i < _attrEnd)
        {
            while (i < _attrEnd && IsWhitespace(_bytes[i])) i++;
            if (i >= _attrEnd) break;
            int next = NextAttributeToken(i, out var name, out _);
            if (IsPrefixedNamespaceDeclaration(name)) { any = true; break; }
            i = next;
        }
        if (!any)
        {
            _xsiPrefixes.Push(parent);
            return;
        }
        var merged = parent is null ? new HashSet<string>(StringComparer.Ordinal) : new HashSet<string>(parent, StringComparer.Ordinal);
        i = _attrStart;
        while (i < _attrEnd)
        {
            while (i < _attrEnd && IsWhitespace(_bytes[i])) i++;
            if (i >= _attrEnd) break;
            int next = NextAttributeToken(i, out var name, out int equals);
            if (IsPrefixedNamespaceDeclaration(name))
            {
                // Issue #404: malformed UTF-8 in a declaration's prefix or URI latches instead of decoding to
                // replacement characters and accepting the document where reflection throws.
                if (!TryDecodeValue(name.Slice(6), out var prefix)) { i = next; continue; }
                // 'S*' may precede '=' (#358): read the URI from the declared value.
                int v = equals + 1;
                while (v < _attrEnd && IsWhitespace(_bytes[v])) v++;
                if (v < _attrEnd && (_bytes[v] == (byte)39 || _bytes[v] == (byte)34))
                {
                    byte quote = _bytes[v];
                    int valEnd = IndexOf(quote, v + 1);
                    if (valEnd >= 0)
                    {
                        if (!TryDecodeValue(_bytes.AsSpan(v + 1, valEnd - v - 1), out var uri)) { i = next; continue; } // latched (#404)
                        if (uri == XsiNamespace) merged.Add(prefix);
                        else merged.Remove(prefix);
                    }
                }
            }
            i = next;
        }
        _xsiPrefixes.Push(merged);
    }

    private static bool IsPrefixedNamespaceDeclaration(ReadOnlySpan<byte> name)
    {
        return name.Length > 6 && IsName(name.Slice(0, 6), "xmlns:");
    }

    private static bool IsWhitespace(byte c) =>
        c == 32 || c == 9 || c == 10 || c == 13;

    /// <summary>Returns true if <paramref name="name"/> equals <paramref name="expected"/> without allocating.</summary>
    public static bool IsName(ReadOnlySpan<byte> name, string expected)
    {
        if (name.Length != expected.Length) return false;
        for (int j = 0; j < name.Length; j++)
            if (name[j] != (byte)expected[j]) return false;
        return true;
    }

    // Parses an opening tag whose '<' is at _i. Returns the tag name; positions the cursor just past '>'.
    private ReadOnlySpan<byte> ReadOpenTag()
    {
        int nameStart = _i + 1;
        int nameEnd = nameStart;
        bool hasNs = false;
        while (nameEnd < _bytes.Length)
        {
            byte b = _bytes[nameEnd];
            // '/' terminates the name too: '<Name/>' is the no-space self-closing form of '<Name />'
            // and must take the same route through ReadOpenTag's slash branch (read-fidelity probe A1/A2).
            if (b == (byte)' ' || b == (byte)'\t' || b == (byte)'\n' || b == (byte)'\r' || b == (byte)'>' || b == (byte)'/') break;
            if (b == (byte)':') hasNs = true;
            nameEnd++;
        }
        ReadOnlySpan<byte> name = _bytes.AsSpan(nameStart, nameEnd - nameStart);
        int pos = nameEnd;
        while (pos < _bytes.Length && (_bytes[pos] == (byte)' ' || _bytes[pos] == (byte)'\t' || _bytes[pos] == (byte)'\n' || _bytes[pos] == (byte)'\r')) pos++;
        bool hasAttrs = false;
        bool selfClosing = false;
        int gt;
        if (pos >= _bytes.Length)
        {
            return TruncatedOpenTag();
        }
        else if (_bytes[pos] == (byte)'>')
        {
            gt = pos;
        }
        else if (_bytes[pos] == (byte)'/')
        {
            // A '<Name /' truncated at EOF has no byte after the slash: reject instead of indexing past
            // the end (issue #376's IndexOutOfRangeException shape).
            if (pos + 1 >= _bytes.Length) return TruncatedOpenTag();
            // Self-closing tag with no attributes (<Name/>).
            selfClosing = _bytes[pos + 1] == (byte)'>';
            gt = IndexOf((byte)'>', pos);
            if (gt < 0) return TruncatedOpenTag();
            if (!selfClosing)
            {
                // A '/' ends an open tag only when it is immediately followed by '>': '<Name/A="v">' and
                // '<Name /A="v">' are malformed (reflection throws "Expected '>'"; probe E1/E2). Without
                // this decline the slash-led token slips past the #358 grammar as an unknown attribute and
                // the fast path accepts a document reflection rejects (review P2 on 6763dfd).
                StructuralError = true;
                _i = _bytes.Length; // consume the remainder; the read declines either way
                return default;
            }
        }
        else
        {
            // Attributes present; the element may still be self-closing (<Name attr="..." />).
            hasAttrs = true;
            gt = IndexOfOutsideQuotes((byte)'>', pos);
            if (gt < 0) return TruncatedOpenTag();
            selfClosing = _bytes[gt - 1] == (byte)'/';
        }
        _attrStart = pos;
        _attrEnd = selfClosing ? gt - 1 : gt;
        _i = gt + 1;
        hasAttrs = ValidateAttributeRegion();
        HasAttributes = hasAttrs;
        HasNamespacePrefix = hasNs;
        IsSelfClosing = selfClosing;
        if (!selfClosing) _names.Push((nameStart, nameEnd - nameStart)); // structural scope (issue #353)
        // Resolve the element's namespace: its own default-namespace declaration (xmlns="uri"),
        // or the inherited namespace of its parent element when it declares none. An explicit empty
        // declaration (xmlns="") means no namespace and overrides any inherited one.
        string? own = ReadOwnNamespace();
        string? resolved = own is null
            ? (_nsStack.Count > 0 ? _nsStack.Peek() : null)
            : (own.Length == 0 ? null : own);
        _nsStack.Push(resolved);
        NamespaceUri = resolved;
        PushXsiPrefixes();
        return name;
    }

    /// <summary>A truncated opening tag rejects the read instead of throwing: the structural error flag declines the fast
    /// path so the public entry point falls back to reflection, which reports the document with its own exception (issue
    /// #376). No scope is pushed and no element flags are set, so callers decline on the empty name or the error flag.</summary>
    private ReadOnlySpan<byte> TruncatedOpenTag()
    {
        StructuralError = true;
        _i = _bytes.Length; // consume the remainder; the read declines either way
        return default;
    }

    /// <summary>Removes the namespace scope for a completed (closing) tag and exposes the parent's namespace.</summary>
    private void PopNamespace()
    {
        if (_nsStack.Count > 0)
        {
            _nsStack.Pop();
            NamespaceUri = _nsStack.Count > 0 ? _nsStack.Peek() : null;
            _xsiPrefixes.Pop();
            _prefixScopes.Pop();
        }
    }

    /// <summary>Reads the element's own default-namespace declaration (xmlns="uri") from the attribute region, or <see langword="null"/> if absent.</summary>
    /// <remarks>The walk consumes whole attribute tokens, so xmlns-like text inside another attribute's quoted value
    /// is never mistaken for a declaration (issue #358, review finding).</remarks>
    private string? ReadOwnNamespace()
    {
        int i = _attrStart;
        while (i < _attrEnd)
        {
            while (i < _attrEnd && IsWhitespace(_bytes[i])) i++;
            if (i >= _attrEnd) break;
            int next = NextAttributeToken(i, out var name, out int equals);
            // 'S*' may surround '=' (#358); the tokenizer already resolved it tolerantly.
            if (equals >= 0 && IsName(name, "xmlns"))
            {
                int valStart = equals + 1;
                while (valStart < _attrEnd && IsWhitespace(_bytes[valStart])) valStart++;
                if (valStart < _attrEnd && (_bytes[valStart] == (byte)39 || _bytes[valStart] == (byte)34))
                {
                    byte quote = _bytes[valStart];
                    int valEnd = IndexOf(quote, valStart + 1);
                    if (valEnd < 0) return null;
                    // Issue #404: strict decode; a latched failure declines the read like reflection does.
                    if (!TryDecodeValue(_bytes.AsSpan(valStart + 1, valEnd - valStart - 1), out var uri)) return null;
                    return uri;
                }
            }
            i = next;
        }
        return null;
    }

    /// <summary>Tokenizes one attribute whose first non-whitespace byte is at <paramref name="i"/> and returns the resume
    /// position past the whole token: the closing quote plus one for a quoted value, the run end for an unquoted one, or
    /// the whitespace that ended a bare name. <paramref name="name"/> receives the attribute name span; <paramref name="equals"/>
    /// receives the index of the '=' found after legal 'S*' whitespace, or -1 when the token has none.</summary>
    private int NextAttributeToken(int i, out ReadOnlySpan<byte> name, out int equals)
    {
        int start = i;
        while (i < _attrEnd && _bytes[i] != (byte)'=' && !IsWhitespace(_bytes[i])) i++;
        name = _bytes.AsSpan(start, i - start);
        int k = i;
        while (k < _attrEnd && IsWhitespace(_bytes[k])) k++;
        if (k >= _attrEnd || _bytes[k] != (byte)'=')
        {
            equals = -1;
            return i > start ? i : start + 1; // a bare name: resume at the whitespace that ended it (always progress)
        }
        equals = k;
        int v = k + 1;
        while (v < _attrEnd && IsWhitespace(_bytes[v])) v++;
        if (v < _attrEnd && (_bytes[v] == (byte)'\'' || _bytes[v] == (byte)'"'))
        {
            byte quote = _bytes[v];
            int valEnd = IndexOf(quote, v + 1);
            return valEnd < 0 ? _attrEnd : valEnd + 1;
        }
        while (v < _attrEnd && !IsWhitespace(_bytes[v])) v++;
        return v;
    }

    /// <summary>Applies XML attribute-value normalization to a literal value's bytes before character references decode:
    /// a literal CRLF becomes one space and each remaining literal CR, LF or tab becomes a space (issue #358). References
    /// such as &amp;#9; decode afterwards and are not normalized — the reflection reader keeps those, and so does this.</summary>
    private static byte[] NormalizeAttributeValue(ReadOnlySpan<byte> raw)
    {
        // Literal attribute values hold the same legal-character production as text content (probe D1);
        // normalization folds CR/LF/tab to spaces, so it cannot stand in for validation.
        for (int i = 0; i < raw.Length; i++) RejectIllegalLiteralChar(raw[i]);
        if (raw.IndexOfAny((byte)'\r', (byte)'\n', (byte)'\t') < 0) return raw.ToArray();
        var copy = new byte[raw.Length];
        int j = 0;
        for (int i = 0; i < raw.Length;)
        {
            byte b = raw[i];
            if (b == (byte)'\r')
            {
                copy[j++] = (byte)' '; // line-end processing folds CRLF to one character, which normalizes to one space
                i += (i + 1 < raw.Length && raw[i + 1] == (byte)'\n') ? 2 : 1;
            }
            else if (b == (byte)'\n' || b == (byte)'\t') { copy[j++] = (byte)' '; i++; }
            else copy[j++] = raw[i++];
        }
        // A folded CRLF writes one byte fewer than it consumed: return exactly the normalized run.
        if (j == copy.Length) return copy;
        var trimmed = new byte[j];
        Array.Copy(copy, trimmed, j);
        return trimmed;
    }

    /// <summary>Validates the most recent opening tag's attribute region and reports whether it holds any attribute that is
    /// not a namespace declaration (xmlns / xmlns:prefix), so namespaced elements are not mistaken for having attributes,
    /// which would otherwise force a fallback to reflection. The walk applies XML's attribute grammar (issue #358): 'S*'
    /// may surround '='; values must be quoted; and every prefixed name's prefix must be bound by a declaration in scope —
    /// this tag's own declarations first (they apply to the whole start tag regardless of attribute order) then its
    /// ancestors'. Malformation sets <see cref="StructuralError"/> so generated deserializers decline and reflection reports
    /// the document. Pushes one prefix scope onto the stack, paired with <see cref="PopNamespace"/'s pop.</summary>
    private bool ValidateAttributeRegion()
    {
        var parentScope = _prefixScopes.Count > 0 ? _prefixScopes.Peek() : null;
        // Pass one: collect this tag's own declared prefixes (a use before its declaration on the same tag is legal).
        HashSet<string>? own = null;
        int i = _attrStart;
        while (i < _attrEnd)
        {
            while (i < _attrEnd && IsWhitespace(_bytes[i])) i++;
            if (i >= _attrEnd) break;
            int next = NextAttributeToken(i, out var name, out _);
            if (IsNamespaceDeclaration(name))
            {
                own ??= parentScope is null ? new HashSet<string>(StringComparer.Ordinal) : new HashSet<string>(parentScope, StringComparer.Ordinal);
                if (name.Length > 6 && IsName(name.Slice(0, 6), "xmlns:")) own.Add(Encoding.UTF8.GetString(name.Slice(6)));
            }
            i = next;
        }
        // Pass two: check every token — quoted values and prefixed names against the parent scope plus this tag's
        // declarations, plus the attribute-grammar rules issue #376's oracle matrix pinned (reflection reports each of
        // these with XmlProcessingException, so the fast path must decline and let reflection surface the document).
        bool hasNonNamespace = false;
        var scope = own ?? parentScope;
        // Duplicate detection uses a fixed stack buffer up to PairwiseDuplicateCap tokens (#388): regions with
        // at most 32 attributes allocate nothing (the heap List this replaced cost ~90 B and ~5% on
        // attribute-heavy reads). Beyond the cap it still upgrades once to an ordinal hash set seeded from the
        // buffer, so hostile documents stay O(k), not O(k^2) (#376 review P2).
        Span<(int Start, int Length)> seenBuf = stackalloc (int Start, int Length)[PairwiseDuplicateCap];
        int seenCount = 0;
        HashSet<string>? dupSet = null;             // upgraded hash set once a region passes the pairwise cap
        bool anyToken = false;
        // Issue #402 review P2-2: prefixed non-declaration tokens are counted (excluding the predefined 'xml'
        // prefix, which cannot collide); two or more decline to the fallback reader below.
        int prefixedCount = 0;
        i = _attrStart;
        while (i < _attrEnd)
        {
            int ws = 0;
            while (i < _attrEnd && IsWhitespace(_bytes[i])) { i++; ws++; }
            if (i >= _attrEnd) break;
            // The grammar requires whitespace between two attributes ('<A x="1"y="2">' is malformed).
            if (anyToken && ws == 0) StructuralError = true;
            int tokenStart = i;
            int next = NextAttributeToken(tokenStart, out var name, out int equals);
            anyToken = true;
            // Duplicate attribute names are fatal, declarations included. Normal regions stay on a
            // zero-allocation pairwise scan over the stack buffer capped at PairwiseDuplicateCap tokens;
            // beyond the cap the comparison upgrades once to an ordinal hash set, so a 16 MiB document of
            // ~100k attributes costs O(k), not O(k^2).
            if (dupSet is not null)
            {
                if (!dupSet.Add(Encoding.UTF8.GetString(name))) StructuralError = true;
            }
            else if (seenCount == PairwiseDuplicateCap)
            {
                dupSet = new HashSet<string>(PairwiseDuplicateCap + 1, StringComparer.Ordinal);
                for (int s = 0; s < seenCount; s++)
                    dupSet.Add(Encoding.UTF8.GetString(_bytes.AsSpan(seenBuf[s].Start, seenBuf[s].Length))); // the pairwise pass proved these distinct
                if (!dupSet.Add(Encoding.UTF8.GetString(name))) StructuralError = true;
            }
            else
            {
                for (int s = 0; s < seenCount; s++)
                    if (_bytes.AsSpan(seenBuf[s].Start, seenBuf[s].Length).SequenceEqual(name)) { StructuralError = true; break; }
                seenBuf[seenCount++] = (tokenStart, name.Length); // every token joins the buffer until the upgrade
            }
            if (!IsNamespaceDeclaration(name))
            {
                hasNonNamespace = true;
                // Issue #404 review P2: malformed UTF-8 in an attribute name latches here, before the dedup and
                // prefix-binding logic can decode it to replacement characters and silently ignore the token.
                if (!IsValidUtf8(name)) StructuralError = true;
                if (name.Length == 0) StructuralError = true;                  // an empty attribute name is not a QName
                else if (name[0] == (byte)':') StructuralError = true;        // ':="x"' has an empty prefix
                else
                {
                    int colon = name.IndexOf((byte)':');
                    if (colon >= 0 && colon == name.Length - 1) StructuralError = true; // 'p:="x"' has an empty local part
                    else if (colon > 0)
                    {
                        string prefix = Encoding.UTF8.GetString(name.Slice(0, colon));
                        // The xml prefix is predefined by the XML Namespaces specification.
                        if (prefix != "xml" && !(scope?.Contains(prefix) ?? false)) StructuralError = true;
                        // Issue #402 review P2-2: expanded-name uniqueness cannot be verified here (scopes hold
                        // prefixes, not URIs), and reflection rejects duplicate expanded names bound through
                        // different prefixes ("Duplicate expanded attribute name.", e.g. p:z / q:z on one URI).
                        // Two or more non-declaration prefixed attributes therefore decline to the fallback
                        // reader; a single prefixed attribute keeps today's acceptance and 'xml:'-prefixed
                        // attributes cannot collide with anything.
                        if (prefix != "xml") prefixedCount++;
                    }
                }
            }
            else if (name.Length == 6) StructuralError = true;                // 'xmlns:="u"' declares an empty prefix
            else if (name.Length > 6 && (IsName(name.Slice(6), "xml") || IsName(name.Slice(6), "xmlns")))
                StructuralError = true;                                       // the xml and xmlns prefixes are reserved
            if (equals < 0)
            {
                StructuralError = true; // a bare name without '=': malformed, as reflection reports with "Expected '='"
            }
            else
            {
                int v = equals + 1;
                while (v < _attrEnd && IsWhitespace(_bytes[v])) v++;
                if (v >= _attrEnd || (_bytes[v] != (byte)'\'' && _bytes[v] != (byte)'"')) StructuralError = true; // unquoted or truncated value
                else if (IsNamespaceDeclaration(name) && name.Length > 6 && IndexOf(_bytes[v], v + 1) == v + 1)
                    StructuralError = true; // a prefixed declaration must bind a non-empty URI ('xmlns:p=""'); the default
                                            // empty declaration (xmlns="") stays legal, as reflection accepts it
                else
                {
                    // Issue #402 review P2-1: a literal '<' inside any attribute value is malformed XML and
                    // reflection rejects it ("'<' is not permitted in an attribute value"), but unknown values are
                    // never decoded here, so latch it while the token walk already spans the region. An unterminated
                    // quote cannot reach this branch: IndexOfOutsideQuotes consumes to EOF and TruncatedOpenTag declines.
                    byte quote = _bytes[v];
                    int close = v + 1;
                    bool sawLiteralLt = false;
                    while (close < _attrEnd && _bytes[close] != quote)
                    {
                        if (_bytes[close] == (byte)'<') { sawLiteralLt = true; break; }
                        close++;
                    }
                    if (sawLiteralLt) StructuralError = true;
                    // Issue #406: a declaration binding the reserved XML namespace URI is invalid ("Invalid namespace
                    // declaration.", oracle X6/X8). The xml/xmlns prefixes were rejected above, so every surviving
                    // declaration carrying this exact ASCII URI declines - ordinal byte compare, no decode. An
                    // unterminated value cannot reach here (TruncatedOpenTag declines first), and close guards the span.
                    else if (IsNamespaceDeclaration(name) && close < _attrEnd
                             && s_reservedXmlNamespace.AsSpan().SequenceEqual(_bytes.AsSpan(v + 1, close - v - 1)))
                        StructuralError = true;
                }
            }
            i = next;
        }
        if (prefixedCount >= 2) StructuralError = true;
        _prefixScopes.Push(own ?? parentScope);
        return hasNonNamespace;
    }

    private static bool IsNamespaceDeclaration(ReadOnlySpan<byte> name)
    {
        if (IsName(name, "xmlns")) return true;
        if (name.Length >= 6 && IsName(name.Slice(0, 6), "xmlns:")) return true;
        return false;
    }

    // Issue #404: malformed UTF-8 in value regions must fail closed - the reflection reader throws
    // "Invalid or truncated XML byte sequence.", while Encoding.UTF8.GetString's replacement fallback silently
    // corrupted values. One shared strict encoder; valid sequences pay nothing (same conversion loop, no throw).
    private static readonly System.Text.UTF8Encoding s_strictUtf8 = new(false, throwOnInvalidBytes: true);

    // Issue #406: the reserved XML namespace URI, compared ordinally against declaration values (ASCII bytes, no decode).
    private static readonly byte[] s_reservedXmlNamespace = "http://www.w3.org/XML/1998/namespace"u8.ToArray();

    /// <summary>Decodes value bytes strictly; a malformed sequence latches StructuralError and returns false.</summary>
    private bool TryDecodeValue(ReadOnlySpan<byte> bytes, out string text)
    {
        try { text = s_strictUtf8.GetString(bytes); return true; }
        catch (System.Text.DecoderFallbackException) { text = ""; StructuralError = true; return false; }
    }

    /// <summary>True when bytes form valid UTF-8 per RFC 3629 - the same sequences throwOnInvalidBytes rejects. An
    /// ASCII-only span short-circuits; multi-byte sequences are validated by inspection: no decoding, no allocation, no
    /// exceptions (issue #404 review P3). Malformed name bytes used to replace-decode and the token was then ignored -
    /// acceptance where reflection throws.</summary>
    private static bool IsValidUtf8(ReadOnlySpan<byte> bytes)
    {
        int i = 0;
        while (i < bytes.Length)
        {
            byte b = bytes[i];
            if (b < 0x80) { i++; continue; } // ASCII fast path: the dominant shape, byte-compare only; interleaved runs stay valid.
            int extra; // continuation bytes required after the lead
            if (b is >= 0xC2 and <= 0xDF) extra = 1;
            else if (b is >= 0xE0 and <= 0xEF) extra = 2;
            else if (b is >= 0xF0 and <= 0xF4) extra = 3;
            else return false; // C0/C1 overlong leads, stray continuation bytes (80-BF), F5-FF: invalid.
            if (i + extra >= bytes.Length) return false; // truncated sequence or span end inside it.
            byte lo = b switch { 0xE0 => 0xA0, 0xED => 0x80, 0xF0 => 0x90, 0xF4 => 0x80, _ => (byte)0x80 };
            byte hi = b switch { 0xED => 0x9F, 0xF4 => 0x8F, _ => (byte)0xBF };
            if (bytes[i + 1] < lo || bytes[i + 1] > hi) return false; // first continuation: overlong, surrogate or > U+10FFFF bound.
            for (int k = 2; k <= extra; k++)
                if (bytes[i + k] is < 0x80 or > 0xBF) return false;
            i += extra + 1;
        }
        return true;
    }

    private int IndexOf(byte b, int from)
    {
        for (int i = from; i < _bytes.Length; i++)
            if (_bytes[i] == b) return i;
        return -1;
    }

    /// <summary>Finds <paramref name="b"/> at or after <paramref name="from"/>, skipping over quoted string values so a byte
    /// inside an attribute value is not mistaken for the tag terminator (e.g. the "&gt;" in note="a&gt;b").</summary>
    private int IndexOfOutsideQuotes(byte b, int from)
    {
        for (int i = from; i < _bytes.Length; i++)
        {
            byte c = _bytes[i];
            if (c == (byte)'\'' || c == (byte)'"')
            {
                int end = IndexOf(c, i + 1);
                if (end < 0) return -1;
                i = end;
                continue;
            }
            if (c == b) return i;
        }
        return -1;
    }

    // Issue #404: instance method so every decoded segment can latch StructuralError on malformed UTF-8.
    private string Unescape(byte[] text)
    {
        if (!text.AsSpan().Contains((byte)'&')) return TryDecodeValue(text, out var plain) ? plain : "";
        var sb = new StringBuilder(text.Length);
        int i = 0, n = text.Length;
        while (i < n)
        {
            if (text[i] != (byte)'&')
            {
                // Decode the run of non-entity bytes as UTF-8 so multi-byte characters are preserved.
                int start = i;
                while (i < n && text[i] != (byte)'&') i++;
                sb.Append(TryDecodeValue(text.AsSpan(start, i - start), out var run) ? run : ""); // latched on malformed UTF-8 (#404)
                continue;
            }
            int j = i + 1;
            while (j < n && text[j] != (byte)';') j++;
            if (j >= n) throw new System.Xml.XmlException("Malformed XML: unterminated character reference.");
            // A reference body with malformed UTF-8 latches instead of decoding to replacement characters (#404).
            if (!TryDecodeValue(text.AsSpan(i + 1, j - i - 1), out var body)) { i = j + 1; continue; }
            sb.Append(DecodeCharReference(body));
            i = j + 1;
        }
        return sb.ToString();
    }

    /// <summary>Decodes a character reference body (the text between '&amp;' and ';') per the XML specification.</summary>
    private static string DecodeCharReference(string entity)
    {
        switch (entity)
        {
            case "amp": return "&";
            case "lt": return "<";
            case "gt": return ">";
            case "quot": return "\"";
            case "apos": return "'";
        }
        if (entity.Length > 1 && entity[0] == '#')
        {
            // The hex marker is lowercase 'x' per the CharRef production; '&#X41;' is malformed and both
            // reflection and BCL reject it (probe B1). Digits stay case-insensitive.
            bool hex = entity[1] == 'x';
            if (!TryParseCodePoint(entity.Substring(hex ? 2 : 1), hex, out long value))
                // The entity body already carries its '#', so the spelling is '&{entity};' (the former
                // '&#{entity};' printed '&#X41;' as '&##X41;').
                throw new System.Xml.XmlException($"Malformed XML: invalid numeric character reference '&{entity};'.");
            // One legal-value gate for the whole Char production: it subsumes the former zero, surrogate and
            // above-maximum checks and also rejects C0 controls and non-characters FFFE/FFFF (probes D2-D5).
            if (!IsLegalCodePoint(value))
                throw new System.Xml.XmlException("Malformed XML: invalid character reference code point " + value + ".");
            if (value < 0x10000) return ((char)value).ToString();
            // value passed the Char-production gate, so both surrogate halves fit an int/char.
            int high = 0xD800 + (int)((value - 0x10000) >> 10);
            int low = 0xDC00 + (int)((value - 0x10000) & 0x3FF);
            // The pair must be built from a char[]: new string(char, int) would read the low half as a
            // repeat count and silently corrupt every astral reference into filler characters.
            return new string(new[] { (char)high, (char)low });
        }
        throw new System.Xml.XmlException($"Malformed XML: undefined entity '&{entity};'.");
    }

    private static bool TryParseCodePoint(string s, bool hex, out long value)
    {
        if (s.Length == 0) { value = 0; return false; }
        int radix = hex ? 16 : 10;
        long acc = 0;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            int d;
            if (hex)
            {
                if (c >= '0' && c <= '9') d = c - '0';
                else if (c >= 'a' && c <= 'f') d = c - 'a' + 10;
                else if (c >= 'A' && c <= 'F') d = c - 'A' + 10;
                else { value = 0; return false; }
            }
            else
            {
                if (c >= '0' && c <= '9') d = c - '0';
                else { value = 0; return false; }
            }
            // Reject overflow instead of wrapping: a reference whose accumulation exceeds the maximum long
            // declines as malformed, and every in-range result keeps full precision for the caller's checks
            // (probes B3/B4/B5/B8 — an unchecked int cast could turn '&#4294967361;' into 'A').
            if (acc > (long.MaxValue - d) / radix) { value = 0; return false; }
            acc = acc * radix + d;
        }
        value = acc;
        return true;
    }

    /// <summary>True when a literal byte satisfies the XML legal-character production at byte level:
    /// C0 controls other than tab, LF and CR are illegal; every byte of a multi-byte UTF-8 sequence (>= 0x80)
    /// passes here — sequence well-formedness is decoded behavior, not this gate (probes C1-C4).</summary>
    private static bool IsLegalXmlChar(byte b) => b >= 0x20 || b == 0x9 || b == 0xA || b == 0xD;

    /// <summary>True when a decoded character-reference value satisfies the XML Char production:
    /// #x9 | #xA | #xD | [#x20-#xD7FF] | [#xE000-#xFFFD] | [#x10000-#x10FFFF].</summary>
    private static bool IsLegalCodePoint(long v) =>
        v == 0x9 || v == 0xA || v == 0xD || (v >= 0x20 && v <= 0xD7FF) || (v >= 0xE000 && v <= 0xFFFD) || (v >= 0x10000 && v <= 0x10FFFF);

    private static void RejectIllegalLiteralChar(byte b)
    {
        if (!IsLegalXmlChar(b)) throw new System.Xml.XmlException("Malformed XML: invalid literal character in content.");
    }
}
