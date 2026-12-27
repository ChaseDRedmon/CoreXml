using System.Buffers;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace CoreXml.Internal;

/// <summary>Fast, zero-copy XML element reader over a UTF-8 byte span.</summary>
/// <remarks>
/// Parses elements in a single linear pass, bypassing the general <see cref="CoreXmlReader"/> state
/// machine and per-char byte-to-char decoding. It is used by generated one-pass deserializers.
/// When the reader encounters malformed structure, invalid XML 1.0 characters/references, or
/// features the generated deserializer does not handle, it latches <see cref="StructuralError"/> or
/// returns <see langword="false"/> so the deserializer declines cleanly to the reflection-based path.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public ref partial struct FastXmlReader
{
    [InlineArray(16)]
    private struct NameBuffer16
    {
        private (int Start, int Length) _element;
    }

    private readonly ReadOnlySpan<byte> _bytes;
    private readonly int _maxDepth;
    internal readonly bool DisallowUnmappedOptions;
    internal readonly bool PropertyNameCaseInsensitive;
    internal readonly bool RespectNullableAnnotations;
    internal readonly bool ApplyDefaultValuesOnRead;
    internal readonly bool RespectRequiredConstructorParameters;
    internal readonly FastDiscriminatorMode DiscriminatorMode;
    internal readonly byte[]? DiscriminatorLocalUtf8;
    internal readonly string? DiscriminatorNamespace;
    internal List<ReflectionFastRead.DeferredLeafConverterRead>? DeferredConverterReads;
    private int _consumedDiscriminatorDepth;
    private FastDiscriminatorMode _consumedDiscriminatorMode;
    private byte[]? _consumedDiscriminatorLocalUtf8;
    private string? _consumedDiscriminatorNamespace;
    private int _i;
    private int _attrStart;
    private int _attrEnd;
    private int _lastNameStart;
    private int _lastNameLength;
    private int _scopeDepth;
    private bool _hasNamespaceState;

    private NameBuffer16 _inlineNames;
    private int _nameCount;
    private List<(int Start, int Length)>? _overflowNames;

    [StructLayout(LayoutKind.Auto)]
    private struct PrefixUriEntry
    {
        public int Depth;
        public byte[] PrefixUtf8;
        public string? Uri;
        public int PrefixHash;
        public int PrevInBucket;
    }

    private List<(int Depth, string? Uri)>? _nsEntries;
    private Dictionary<string, bool>? _xsiPrefixMap;
    private List<(int Depth, string Prefix, bool HadPrev, bool PrevIsXsi)>? _xsiUndo;
    private int _activeXsiCount;
    private PrefixUriEntry[]? _prefixUriEntries;
    private int _prefixUriCount;
    private int[]? _prefixBuckets;
    private int _prefixBucketCapacity;

    private const int LinearPrefixThreshold = 16;
    private const string XsiNamespace = "http://www.w3.org/2001/XMLSchema-instance";

    // Duplicate-name detection stays a zero-allocation pairwise scan up to this many tokens per attribute
    // region, then upgrades once to an ordinal hash set (#376 review P2: bounds hostile-input work).
    private const int PairwiseDuplicateCap = 32;
    private const int MaxNameBytes = 4096;

    private static ReadOnlySpan<byte> ReservedXmlNamespace => "http://www.w3.org/XML/1998/namespace"u8;
    private static ReadOnlySpan<byte> ReservedXmlnsNamespace => "http://www.w3.org/2000/xmlns/"u8;

    /// <summary>True if the most recently read opening tag has attributes.</summary>
    public bool HasAttributes { get; private set; }

    /// <summary>True if the most recently read tag name contains a namespace prefix.</summary>
    public bool HasNamespacePrefix { get; private set; }

    /// <summary>The namespace URI of the most recently read opening tag: its own default-namespace declaration (xmlns="uri"), or the inherited namespace of its parent element when it declares none.</summary>
    public string? NamespaceUri { get; private set; }

    /// <summary>True if the most recently read opening tag is self-closing (<c>&lt;Name/&gt;</c>).</summary>
    public bool IsSelfClosing { get; private set; }

    /// <summary>True once the reader has observed malformed structure or XML 1.0 well-formedness violations.
    /// Generated deserializers check it and decline cleanly so reflection surfaces <see cref="XmlProcessingException"/>.</summary>
    public bool StructuralError { get; private set; }

    public FastXmlReader(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        _bytes = bytes;
        _maxDepth = 1024;
    }

    public FastXmlReader(ReadOnlySpan<byte> bytes)
    {
        _bytes = bytes;
        _maxDepth = 64;
    }

    internal FastXmlReader(
        ReadOnlySpan<byte> bytes,
        int maxDepth,
        bool disallowUnmappedOptions = false,
        bool propertyNameCaseInsensitive = false,
        bool respectNullableAnnotations = false,
        bool applyDefaultValuesOnRead = false,
        bool respectRequiredConstructorParameters = false,
        FastDiscriminatorMode discriminatorMode = FastDiscriminatorMode.None,
        byte[]? discriminatorLocalUtf8 = null,
        string? discriminatorNamespace = null)
    {
        _bytes = bytes;
        _maxDepth = maxDepth;
        DisallowUnmappedOptions = disallowUnmappedOptions;
        PropertyNameCaseInsensitive = propertyNameCaseInsensitive;
        RespectNullableAnnotations = respectNullableAnnotations;
        ApplyDefaultValuesOnRead = applyDefaultValuesOnRead;
        RespectRequiredConstructorParameters = respectRequiredConstructorParameters;
        DiscriminatorMode = discriminatorMode;
        DiscriminatorLocalUtf8 = discriminatorLocalUtf8;
        DiscriminatorNamespace = discriminatorNamespace;
    }

    /// <summary>
    /// Skips an optional single UTF-8 BOM, an optional strictly-validated UTF-8 XML 1.0 declaration
    /// (<c>&lt;?xml version="1.0" ...?&gt;</c>), and leading XML whitespace, then reads the root element's
    /// opening tag. Declines DTDs, XML 1.1, non-UTF-8/malformed declarations, and prolog comments/PIs (#409).
    /// </summary>
    /// <returns>The root element name. <see cref="HasAttributes"/> / <see cref="HasNamespacePrefix"/> / <see cref="IsSelfClosing"/> describe the root tag.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ReadOnlySpan<byte> SkipRootOpenTag()
    {
        if (_i == 0 && _bytes.Length >= 2 && _bytes[0] == (byte)'<' && _bytes[1] > (byte)'?')
            return ReadOpenTag();
        return SkipRootOpenTagSlow();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private ReadOnlySpan<byte> SkipRootOpenTagSlow()
    {
        if (_i == 0)
        {
            if (_bytes.Length >= 3 && _bytes[0] == 0xEF && _bytes[1] == 0xBB && _bytes[2] == 0xBF)
                _i = 3;

            if (_i + 5 <= _bytes.Length && _bytes[_i] == (byte)'<' && _bytes[_i + 1] == (byte)'?' &&
                _bytes[_i + 2] == (byte)'x' && _bytes[_i + 3] == (byte)'m' && _bytes[_i + 4] == (byte)'l' &&
                (_i + 5 == _bytes.Length || IsWhitespace(_bytes[_i + 5]) || _bytes[_i + 5] == (byte)'?'))
            {
                if (!XmlInputRouteClassifier.TrySkipLeadingUtf8Xml10Declaration(
                        _bytes[_i..], fourthEdition: true, requireVersion10Only: true, out int afterDecl))
                    return TruncatedOpenTag();
                _i += afterDecl;
            }

            _i = SkipWhitespace(_i, _bytes.Length);
        }

        if (_i + 1 < _bytes.Length && _bytes[_i] == (byte)'<' && (_bytes[_i + 1] == (byte)'?' || _bytes[_i + 1] == (byte)'!'))
            return TruncatedOpenTag();
        return ReadOpenTag();
    }

    /// <summary>Advances to the next element, skipping whitespace, well-formed comments, and processing instructions.</summary>
    /// <returns>True for an opening tag (name exposed, cursor just past '>'), false for a closing tag (name exposed), end of input, or unexpected/malformed markup. The flags describe the read tag.</returns>
    public bool NextTag(out ReadOnlySpan<byte> name)
    {
        // A self-closing opening tag pushed a namespace scope that has no matching closing tag to pop it;
        // pop it once here before advancing so the element's prefix declarations do not leak into subsequent siblings.
        if (IsSelfClosing)
        {
            PopNamespace();
            IsSelfClosing = false;
        }
        if (StructuralError)
        {
            name = default; HasAttributes = false; HasNamespacePrefix = false;
            return false;
        }
        // Skip whitespace, comments, and processing instructions between elements.
        while (_i < _bytes.Length)
        {
            byte c = _bytes[_i];
            if (IsWhitespace(c)) { _i = SkipWhitespace(_i + 1, _bytes.Length); continue; }
            if (c == (byte)'<' && _i + 1 < _bytes.Length)
            {
                byte next = _bytes[_i + 1];
                if (next == (byte)'!' && IsCommentAt(_i, _bytes.Length))
                {
                    if (!TrySkipComment())
                    {
                        name = default; HasAttributes = false; HasNamespacePrefix = false;
                        return false;
                    }
                    continue;
                }
                if (next == (byte)'?')
                {
                    if (!TrySkipProcessingInstruction())
                    {
                        name = default; HasAttributes = false; HasNamespacePrefix = false;
                        return false;
                    }
                    continue;
                }
            }
            break;
        }
        if (_i >= _bytes.Length)
        {
            name = default; HasAttributes = false; HasNamespacePrefix = false;
            return false;
        }
        if (_bytes[_i] != (byte)'<')
        {
            // Unexpected text outside an element — force the deserializer to fall back.
            name = default; HasAttributes = false; HasNamespacePrefix = false;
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
            HasAttributes = false; HasNamespacePrefix = false;
            PopNamespace();
            if (!NameMatchesTop(name)) StructuralError = true;
            else PopName();
            return false;
        }
        if (c2 == (byte)'?' || c2 == (byte)'!')
        {
            // Declarations or CDATA in an object element sequence are not handled by the generated deserializer — force fallback.
            name = default; HasAttributes = false; HasNamespacePrefix = false;
            return false;
        }
        name = ReadOpenTag();
        return true;
    }

    /// <summary>Reads the text content of the current leaf element (cursor just past its opening tag).</summary>
    public string ReadText()
    {
        int start = _i;
        bool sawSegments = false;
        while (_i < _bytes.Length)
        {
            int lt = IndexOf((byte)'<', _i);
            if (lt < 0) { _i = _bytes.Length; break; }
            _i = lt;
            if (_i + 1 >= _bytes.Length) break;
            byte c2 = _bytes[_i + 1];
            if (c2 == (byte)'!')
            {
                if (IsCdataAt(_i))
                {
                    sawSegments = true;
                    int close = IndexOfCdataEnd(_i + 9);
                    if (close < 0)
                    {
                        StructuralError = true;
                        _i = _bytes.Length;
                        break;
                    }
                    _i = close + 3;
                    continue;
                }
                if (IsCommentAt(_i, _bytes.Length))
                {
                    sawSegments = true;
                    if (!TrySkipComment()) break;
                    continue;
                }
                break; // other <! markup (e.g. <!DOCTYPE) — handled as structural error below
            }
            if (c2 == (byte)'?')
            {
                sawSegments = true;
                if (!TrySkipProcessingInstruction()) break;
                continue;
            }
            break; // the element's closing tag (or unexpected child element)
        }
        int end = _i;
        {
            int gt = _i < _bytes.Length ? IndexOf((byte)'>', _i) : -1;
            if (gt < 0 || _i + 1 >= _bytes.Length || _bytes[_i + 1] != (byte)'/')
            {
                StructuralError = true;
            }
            else
            {
                if (!NameMatchesTop(CloseName(_i + 2, gt))) StructuralError = true;
                else PopName();
                _i = gt + 1;
            }
            PopNamespace();
        }

        if (StructuralError) return "";
        if (!sawSegments) return DecodeLiteral(_bytes[start..end]);

        var text = new StringBuilder(end - start);
        int i = start;
        while (i < end)
        {
            if (_bytes[i] == (byte)'<' && i + 1 < end)
            {
                byte b2 = _bytes[i + 1];
                if (b2 == (byte)'!' && IsCdataAt(i, end))
                {
                    int contentStart = i + 9;
                    int close = IndexOfCdataEnd(contentStart);
                    int contentEnd = (close < 0 || close > end) ? end : close;
                    text.Append(DecodeCdata(_bytes[contentStart..contentEnd]));
                    if (StructuralError) return "";
                    i = (close < 0 || close + 3 > end) ? end : close + 3;
                    continue;
                }
                if (b2 == (byte)'!' && IsCommentAt(i, end))
                {
                    int dd = _bytes[(i + 4)..end].IndexOf("--"u8);
                    i = (dd < 0 || i + 4 + dd + 3 > end) ? end : i + 4 + dd + 3;
                    continue;
                }
                if (b2 == (byte)'?')
                {
                    int piEnd = _bytes[(i + 2)..end].IndexOf("?>"u8);
                    i = (piEnd < 0 || i + 2 + piEnd + 2 > end) ? end : i + 2 + piEnd + 2;
                    continue;
                }
            }
            int nextSpecial = FindNextMarkupInText(i, end);
            int segEnd = nextSpecial < 0 ? end : nextSpecial;
            text.Append(DecodeLiteral(_bytes[i..segEnd]));
            if (StructuralError) return "";
            i = segEnd;
        }
        return text.ToString();
    }

    private readonly int FindNextMarkupInText(int from, int limit)
    {
        int i = from;
        while (i < limit)
        {
            int lt = _bytes[i..limit].IndexOf((byte)'<');
            if (lt < 0) return -1;
            i += lt;
            if (i + 1 < limit)
            {
                byte c2 = _bytes[i + 1];
                if (c2 == (byte)'?' || (c2 == (byte)'!' && (IsCdataAt(i, limit) || IsCommentAt(i, limit))))
                    return i;
            }
            i++;
        }
        return -1;
    }

    /// <summary>True when a '&lt;![CDATA[' section starts exactly at <paramref name="i"/>.</summary>
    private readonly bool IsCdataAt(int i) => IsCdataAt(i, _bytes.Length);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private readonly bool IsCdataAt(int i, int limit) =>
        i + 9 <= limit && _bytes.Slice(i, 9).SequenceEqual("<![CDATA["u8);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private readonly bool IsCommentAt(int i, int limit) =>
        i + 4 <= limit && _bytes.Slice(i, 4).SequenceEqual("<!--"u8);

    private bool TrySkipComment()
    {
        if (!IsCommentAt(_i, _bytes.Length))
        {
            StructuralError = true;
            _i = _bytes.Length;
            return false;
        }
        int bodyStart = _i + 4;
        int dd = _bytes[bodyStart..].IndexOf("--"u8);
        if (dd < 0 || bodyStart + dd + 2 >= _bytes.Length || _bytes[bodyStart + dd + 2] != (byte)'>' ||
            !IsValidXmlUtf8(_bytes.Slice(bodyStart, dd)))
        {
            StructuralError = true;
            _i = _bytes.Length;
            return false;
        }
        _i = bodyStart + dd + 3;
        return true;
    }

    private bool TrySkipProcessingInstruction()
    {
        if (_i + 1 >= _bytes.Length || _bytes[_i] != (byte)'<' || _bytes[_i + 1] != (byte)'?')
        {
            StructuralError = true;
            _i = _bytes.Length;
            return false;
        }
        int pos = _i + 2;
        int targetEnd = pos;
        while (targetEnd < _bytes.Length && !IsWhitespace(_bytes[targetEnd]) && _bytes[targetEnd] != (byte)'?')
            targetEnd++;
        if (targetEnd >= _bytes.Length)
        {
            StructuralError = true;
            _i = _bytes.Length;
            return false;
        }
        ReadOnlySpan<byte> target = _bytes[pos..targetEnd];
        if (target.Length > MaxNameBytes || Ascii.EqualsIgnoreCase(target, "xml"u8) || !IsValidFourthEditionUtf8NCName(target))
        {
            StructuralError = true;
            _i = _bytes.Length;
            return false;
        }
        if (_bytes[targetEnd] == (byte)'?')
        {
            if (targetEnd + 1 >= _bytes.Length || _bytes[targetEnd + 1] != (byte)'>')
            {
                StructuralError = true;
                _i = _bytes.Length;
                return false;
            }
            _i = targetEnd + 2;
            return true;
        }
        int bodyStart = targetEnd + 1;
        int piEnd = _bytes[bodyStart..].IndexOf("?>"u8);
        if (piEnd < 0 || !IsValidXmlUtf8(_bytes.Slice(bodyStart, piEnd)))
        {
            StructuralError = true;
            _i = _bytes.Length;
            return false;
        }
        _i = bodyStart + piEnd + 2;
        return true;
    }

    /// <summary>Finds the ']]&gt;' terminator at or after <paramref name="from"/>, returning its first byte's index or -1.</summary>
    private readonly int IndexOfCdataEnd(int from)
    {
        int offset = _bytes[from..].IndexOf("]]>"u8);
        return offset < 0 ? -1 : from + offset;
    }

    /// <summary>Decodes one run of literal character data: validates literal XML chars, rejects ']]&gt;', normalizes line endings, and expands references.</summary>
    private string DecodeLiteral(scoped ReadOnlySpan<byte> raw)
    {
        if (raw.IsEmpty) return string.Empty;
        int firstSpecial = raw.IndexOfAnyExcept(Utf8XmlPrimitives.SafeElementNoCdataAscii);
        if (firstSpecial < 0)
            return Encoding.Latin1.GetString(raw);
        if (!Utf8XmlPrimitives.TryDecodeAndUnescapeXmlUtf8(raw, firstSpecial, isAttribute: false, rejectCdataClose: true, out string result))
        {
            StructuralError = true;
            return "";
        }
        return result;
    }

    /// <summary>Decodes CDATA section content: literal character data with line endings normalized, never entity-decoded.</summary>
    private string DecodeCdata(scoped ReadOnlySpan<byte> raw)
    {
        if (raw.IndexOf((byte)'\r') < 0)
            return TryDecodeValue(raw, out var decoded) ? decoded : "";

        byte[]? rented = raw.Length > 256 ? ArrayPool<byte>.Shared.Rent(raw.Length) : null;
        StackBuffer256<byte> scratchStorage = default;
        try
        {
            Span<byte> scratch = rented is not null ? rented.AsSpan(0, raw.Length) : scratchStorage.AsSpan(raw.Length);
            int len = Utf8XmlPrimitives.UnescapeToUtf8(raw, expandEntities: false, isAttribute: false, scratch);
            return TryDecodeValue(scratch[..len], out var decoded) ? decoded : "";
        }
        finally
        {
            if (rented is not null) ArrayPool<byte>.Shared.Return(rented, clearArray: true);
        }
    }

    /// <summary>True when only whitespace, well-formed comments, and processing instructions remain until end of input: the document's single root element is complete.</summary>
    public bool AtDocumentEnd()
    {
        if (StructuralError) return false;
        while (_i < _bytes.Length)
        {
            byte c = _bytes[_i];
            if (IsWhitespace(c)) { _i = SkipWhitespace(_i + 1, _bytes.Length); continue; }
            if (c == (byte)'<' && _i + 1 < _bytes.Length)
            {
                byte c2 = _bytes[_i + 1];
                if (c2 == (byte)'!' && IsCommentAt(_i, _bytes.Length))
                {
                    if (!TrySkipComment()) return false;
                    continue;
                }
                if (c2 == (byte)'?')
                {
                    if (!TrySkipProcessingInstruction()) return false;
                    continue;
                }
            }
            return false;
        }
        return true;
    }

    private readonly ReadOnlySpan<byte> CloseName(int nameStart, int nameEnd) =>
        Utf8XmlPrimitives.TrimEndXmlSpace(_bytes[nameStart..nameEnd]);

    private void PushName(int start, int length)
    {
        if (_nameCount < 16)
        {
            _inlineNames[_nameCount++] = (start, length);
        }
        else
        {
            (_overflowNames ??= []).Add((start, length));
            _nameCount++;
        }
    }

    private readonly (int Start, int Length) PeekName() =>
        _nameCount <= 16 ? _inlineNames[_nameCount - 1] : _overflowNames![^1];

    private void PopName()
    {
        if (_nameCount == 0) return;
        if (_nameCount > 16) _overflowNames!.RemoveAt(_overflowNames.Count - 1);
        _nameCount--;
    }

    private readonly bool NameMatchesTop(scoped ReadOnlySpan<byte> name)
    {
        if (name.Length == 0 || _nameCount == 0) return false;
        var (Start, Length) = PeekName();
        return Length > 0 && _bytes.Slice(Start, Length).SequenceEqual(name);
    }

    /// <summary>Consumes the body of a nil element, accepting self-closing tags and empty or whitespace/comment/PI-only element bodies.</summary>
    public bool TryConsumeNilElementBody()
    {
        if (StructuralError) return false;
        if (IsSelfClosing) return true;
        return !NextTag(out var closeTag) && closeTag.Length > 0 && !StructuralError;
    }

    /// <summary>Skips the current element entirely (cursor just past its opening tag) (#412).</summary>
    public void SkipElement()
    {
        if (_lastNameLength <= 0 || _lastNameStart + _lastNameLength > _bytes.Length)
        {
            StructuralError = true;
            _i = _bytes.Length;
            return;
        }
        TrySkipElementCore(_bytes.Slice(_lastNameStart, _lastNameLength), validateTopName: true);
    }

    /// <summary>Validates and skips the current unknown element and its entire subtree (cursor just past its opening tag).</summary>
    /// <returns><see langword="true"/> when the element and its subtree are well-formed and skipped; <see langword="false"/> to decline to reflection.</returns>
    public bool TrySkipElement(ReadOnlySpan<byte> tagName) =>
        TrySkipElementCore(tagName, validateTopName: true);

    /// <summary>
    /// Validates and captures the exact UTF-8 byte range of the current element (from its opening <c>&lt;</c> through
    /// its matching closing tag or <c>/&gt;</c>), snapshots any inherited ancestor namespace declarations, and advances
    /// the cursor past the element.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool TryCaptureCurrentElementSlice(
        out int sliceStart,
        out int sliceLength,
        out KeyValuePair<string, string>[]? ancestorNamespaces,
        out int elementDepth)
    {
        sliceStart = 0;
        sliceLength = 0;
        ancestorNamespaces = null;
        elementDepth = 0;

        if (StructuralError || _lastNameLength <= 0 || _lastNameStart <= 0 || _lastNameStart + _lastNameLength > _bytes.Length)
            return false;
        int elemStart = _lastNameStart - 1;
        if (_bytes[elemStart] != (byte)'<')
            return false;

        int curDepth = _scopeDepth - 1;
        KeyValuePair<string, string>[]? nsSnapshot = null;
        if (_hasNamespaceState)
        {
            List<KeyValuePair<string, string>>? list = null;
            if (_nsEntries is { Count: > 0 })
            {
                for (int k = _nsEntries.Count - 1; k >= 0; k--)
                {
                    if (_nsEntries[k].Depth < _scopeDepth)
                    {
                        string? defUri = _nsEntries[k].Uri;
                        if (!string.IsNullOrEmpty(defUri))
                            (list ??= []).Add(new KeyValuePair<string, string>(string.Empty, defUri));
                        break;
                    }
                }
            }
            if (_prefixUriCount > 0)
            {
                PrefixUriEntry[] entries = _prefixUriEntries!;
                HashSet<string>? seenPrefixes = null;
                for (int k = _prefixUriCount - 1; k >= 0; k--)
                {
                    ref readonly PrefixUriEntry e = ref entries[k];
                    if (e.Depth >= _scopeDepth)
                        continue;
                    string pfx = Encoding.UTF8.GetString(e.PrefixUtf8);
                    if (seenPrefixes is null)
                    {
                        seenPrefixes = [with(StringComparer.Ordinal), pfx];
                    }
                    else if (!seenPrefixes.Add(pfx))
                    {
                        continue;
                    }
                    if (!string.IsNullOrEmpty(e.Uri))
                        (list ??= []).Add(new KeyValuePair<string, string>(pfx, e.Uri));
                }
            }
            if (list is { Count: > 0 })
                nsSnapshot = [.. list];
        }

        if (!TrySkipElementCore(_bytes.Slice(_lastNameStart, _lastNameLength), validateTopName: true))
            return false;

        sliceStart = elemStart;
        sliceLength = _i - elemStart;
        ancestorNamespaces = nsSnapshot;
        elementDepth = curDepth;
        return true;
    }

    /// <summary>Returns a UTF-8 byte slice captured by <see cref="TryCaptureCurrentElementSlice"/>.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly ReadOnlySpan<byte> GetSlice(int sliceStart, int sliceLength) =>
        _bytes.Slice(sliceStart, sliceLength);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TrySkipCollectionUnknownElement(ReadOnlySpan<byte> tagName) =>
        !DisallowUnmappedOptions && TrySkipElementCore(tagName, validateTopName: true);

    private bool TrySkipElementCore(ReadOnlySpan<byte> tagName, bool validateTopName)
    {
        if (StructuralError)
        {
            StructuralError = true;
            _i = _bytes.Length;
            return false;
        }
        if (validateTopName && !IsValidElementTagName(tagName))
        {
            StructuralError = true;
            _i = _bytes.Length;
            return false;
        }
        if (IsSelfClosing)
        {
            PopNamespace();
            HasAttributes = false;
            HasNamespacePrefix = false;
            IsSelfClosing = false;
            return true;
        }
        int depth = 1;
        while (depth > 0)
        {
            int lt = _i < _bytes.Length ? IndexOf((byte)'<', _i) : -1;
            if (lt < 0 || lt + 1 >= _bytes.Length)
            {
                StructuralError = true;
                _i = _bytes.Length;
                return false;
            }
            if (lt > _i)
            {
                ReadOnlySpan<byte> textSpan = _bytes[_i..lt];
                if (textSpan.IndexOf("]]>"u8) >= 0 || !IsValidXmlUtf8(textSpan) ||
                    (textSpan.IndexOf((byte)'&') >= 0 && !AreAttributeReferencesValid(textSpan)))
                {
                    StructuralError = true;
                    _i = _bytes.Length;
                    return false;
                }
            }
            _i = lt;
            byte c2 = _bytes[_i + 1];
            if (c2 == (byte)'/')
            {
                int gt = IndexOf((byte)'>', _i + 2);
                if (gt < 0)
                {
                    StructuralError = true;
                    _i = _bytes.Length;
                    return false;
                }
                var closeName = CloseName(_i + 2, gt);
                if (!NameMatchesTop(closeName))
                {
                    StructuralError = true;
                    _i = _bytes.Length;
                    return false;
                }
                PopName();
                PopNamespace();
                _i = gt + 1;
                depth--;
            }
            else if (c2 == (byte)'!')
            {
                if (IsCommentAt(_i, _bytes.Length))
                {
                    if (!TrySkipComment()) return false;
                }
                else if (IsCdataAt(_i))
                {
                    int contentStart = _i + 9;
                    int close = IndexOfCdataEnd(contentStart);
                    if (close < 0 || !IsValidXmlUtf8(_bytes[contentStart..close]))
                    {
                        StructuralError = true;
                        _i = _bytes.Length;
                        return false;
                    }
                    _i = close + 3;
                }
                else
                {
                    StructuralError = true;
                    _i = _bytes.Length;
                    return false;
                }
            }
            else if (c2 == (byte)'?')
            {
                if (!TrySkipProcessingInstruction()) return false;
            }
            else
            {
                var childName = ReadOpenTag();
                if (StructuralError || !IsValidElementTagName(childName))
                {
                    StructuralError = true;
                    _i = _bytes.Length;
                    return false;
                }
                if (IsSelfClosing)
                {
                    PopNamespace();
                    IsSelfClosing = false;
                }
                else
                {
                    depth++;
                }
            }
        }
        HasAttributes = false;
        HasNamespacePrefix = false;
        IsSelfClosing = false;
        return true;
    }

    private readonly bool IsValidElementTagName(scoped ReadOnlySpan<byte> name)
    {
        if (!XmlNameCharacters.TryValidateUtf8QName(name, fourthEdition: true, out int colon)) return false;
        if (colon < 0) return true;
        ReadOnlySpan<byte> prefix = name[..colon];
        if (prefix.SequenceEqual("xmlns"u8) || prefix.SequenceEqual("xml"u8)) return false;
        return IsPrefixInScope(prefix);
    }

    /// <summary>Decodes value bytes strictly after XML 1.0 character/UTF-8 validation; invalid input latches StructuralError.</summary>
    private bool TryDecodeValue(scoped ReadOnlySpan<byte> bytes, out string text)
    {
        if (Utf8XmlPrimitives.TryDecodeXmlUtf8(bytes, out text))
            return true;
        StructuralError = true;
        return false;
    }

    private static bool IsValidXmlUtf8(ReadOnlySpan<byte> bytes) =>
        Utf8XmlPrimitives.IsValidXmlUtf8(bytes);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private readonly int IndexOf(byte b, int from)
    {
        int offset = _bytes[from..].IndexOf(b);
        return offset < 0 ? -1 : from + offset;
    }

    private readonly int IndexOfOutsideQuotes(byte b, int from)
    {
        int i = from;
        while (i < _bytes.Length)
        {
            int offset = _bytes[i..].IndexOfAny(b, (byte)'\'', (byte)'"');
            if (offset < 0) return -1;
            i += offset;
            byte c = _bytes[i];
            if (c == b) return i;
            int end = IndexOf(c, i + 1);
            if (end < 0) return -1;
            i = end + 1;
        }
        return -1;
    }
}
