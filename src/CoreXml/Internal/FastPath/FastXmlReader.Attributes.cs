using System.Buffers;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Unicode;
using System.Xml;

namespace CoreXml.Internal;

public ref partial struct FastXmlReader
{
    /// <summary>Returns the value of the named attribute on the most recently read opening tag, unescaped and with
    /// literal whitespace normalized to space (XML attribute-value normalization), or <see langword="null"/> if absent.</summary>
    public string? ReadAttribute(string name) => ReadAttributeCore(name, suffix: default, ignoreCase: false);

    /// <summary>Returns the value of the named unqualified attribute matching <paramref name="name"/> ordinally ignoring case,
    /// unescaped and with literal whitespace normalized to space, or <see langword="null"/> if absent.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public string? ReadAttributeIgnoreCase(string name) => ReadAttributeCore(name, suffix: default, ignoreCase: true);

    private string? ReadAttributeCore(string name, ReadOnlySpan<byte> suffix, bool ignoreCase)
    {
        int i = _attrStart;
        string? foundValue = null;
        bool hasFound = false;
        while (i < _attrEnd)
        {
            i = SkipWhitespace(i, _attrEnd);
            if (i >= _attrEnd) break;
            int nameStart = i;
            i = SkipAttributeName(i);
            int afterName = i;
            int eq = afterName;
            eq = SkipWhitespace(eq, _attrEnd);
            bool hasEquals = eq < _attrEnd && _bytes[eq] == (byte)'=';
            ReadOnlySpan<byte> attrName = _bytes[nameStart..afterName];
            bool matched;
            if (!hasEquals)
            {
                matched = false;
            }
            else if (ignoreCase)
            {
                matched = suffix.IsEmpty &&
                          !attrName.Contains((byte)':') &&
                          !attrName.SequenceEqual("xmlns"u8) &&
                          IsNameIgnoreCase(attrName, name);
            }
            else
            {
                matched = suffix.IsEmpty
                    ? IsName(attrName, name)
                    : attrName.Length > suffix.Length && attrName[^suffix.Length..].SequenceEqual(suffix) && IsName(attrName[..^suffix.Length], name);
            }
            if (matched)
            {
                if (hasFound)
                {
                    StructuralError = true;
                    return null;
                }
                int valStart = eq + 1;
                valStart = SkipWhitespace(valStart, _attrEnd);
                if (valStart < _attrEnd && (_bytes[valStart] == (byte)'\'' || _bytes[valStart] == (byte)'"'))
                {
                    byte quote = _bytes[valStart];
                    int valEnd = IndexOf(quote, valStart + 1);
                    if (valEnd < 0 || valEnd > _attrEnd) return null;
                    string? decoded = DecodeAttributeValue(_bytes.Slice(valStart + 1, valEnd - valStart - 1));
                    if (!ignoreCase)
                        return decoded;
                    if (decoded is null)
                        return null;
                    foundValue = decoded;
                    hasFound = true;
                    i = valEnd + 1;
                    continue;
                }
                return null;
            }
            if (hasEquals)
            {
                i = eq + 1;
                i = SkipWhitespace(i, _attrEnd);
                if (i < _attrEnd && (_bytes[i] == (byte)'\'' || _bytes[i] == (byte)'"'))
                {
                    byte quote = _bytes[i];
                    int valEnd = IndexOf(quote, i + 1);
                    i = valEnd < 0 ? _attrEnd : valEnd + 1;
                }
                else
                {
                    i = SkipUnquotedValue(i);
                }
            }
            else
            {
                i = afterName > nameStart ? afterName : nameStart + 1;
            }
        }
        return foundValue;
    }

    internal readonly int AttributeStart => _attrStart;

    internal readonly bool TryReadNextUnqualifiedAttribute(ref int cursor, out ReadOnlySpan<byte> nameUtf8, out ReadOnlySpan<byte> rawValueUtf8)
    {
        if (StructuralError)
        {
            cursor = _attrEnd;
            nameUtf8 = default;
            rawValueUtf8 = default;
            return false;
        }
        int i = cursor;
        while (i < _attrEnd)
        {
            i = SkipWhitespace(i, _attrEnd);
            if (i >= _attrEnd) break;
            int next = NextAttributeToken(i, out ReadOnlySpan<byte> name, out int equals);
            i = next;
            if (equals < 0) continue;
            if (name.Contains((byte)':') || name.SequenceEqual("xmlns"u8))
                continue;
            if (_consumedDiscriminatorDepth == _scopeDepth &&
                _consumedDiscriminatorMode == FastDiscriminatorMode.Custom &&
                string.IsNullOrEmpty(_consumedDiscriminatorNamespace) &&
                _consumedDiscriminatorLocalUtf8 is { } discLocal &&
                name.SequenceEqual(discLocal))
            {
                continue;
            }
            int v = SkipWhitespace(equals + 1, _attrEnd);
            if (v < _attrEnd && (_bytes[v] == (byte)'\'' || _bytes[v] == (byte)'"'))
            {
                byte quote = _bytes[v];
                int valEnd = IndexOf(quote, v + 1);
                if (valEnd >= 0 && valEnd <= _attrEnd)
                {
                    cursor = i;
                    nameUtf8 = name;
                    rawValueUtf8 = _bytes.Slice(v + 1, valEnd - v - 1);
                    return true;
                }
            }
        }
        cursor = _attrEnd;
        nameUtf8 = default;
        rawValueUtf8 = default;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal readonly bool HasDisallowedRoutineElementAttributes() =>
        DisallowUnmappedOptions && HasAttributes && HasDisallowedScalarAttribute();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal readonly bool HasDisallowedObjectPrefixedAttributes() =>
        DisallowUnmappedOptions && HasDisallowedPrefixedAttribute(allowXsiType: false);

    internal readonly bool HasDisallowedPrefixedAttribute(bool allowXsiType)
    {
        if (StructuralError) return true;
        int i = _attrStart;
        var prefixLookup = _xsiPrefixMap?.GetAlternateLookup<ReadOnlySpan<char>>();
        while (i < _attrEnd)
        {
            i = SkipWhitespace(i, _attrEnd);
            if (i >= _attrEnd) break;
            int next = NextAttributeToken(i, out ReadOnlySpan<byte> name, out int equals);
            i = next;
            if (equals < 0) continue;
            int colon = name.IndexOf((byte)':');
            if (colon < 0) continue;
            if (Utf8XmlLexical.IsPrefixedNamespaceDeclarationName(name)) continue;
            ReadOnlySpan<byte> prefix = name[..colon];
            ReadOnlySpan<byte> local = name[(colon + 1)..];
            if (_activeXsiCount > 0 && prefixLookup is { } lookup && IsXsiPrefix(lookup, prefix))
            {
                if (local.SequenceEqual("nil"u8)) continue;
                if (allowXsiType && local.SequenceEqual("type"u8)) continue;
            }
            if (_consumedDiscriminatorDepth == _scopeDepth && IsConsumedPrefixedDiscriminator(prefix, local, prefixLookup))
                continue;
            return true;
        }
        return false;
    }

    internal readonly bool HasDisallowedScalarAttribute()
    {
        if (StructuralError) return true;
        int i = _attrStart;
        var prefixLookup = _xsiPrefixMap?.GetAlternateLookup<ReadOnlySpan<char>>();
        while (i < _attrEnd)
        {
            i = SkipWhitespace(i, _attrEnd);
            if (i >= _attrEnd) break;
            int next = NextAttributeToken(i, out ReadOnlySpan<byte> name, out int equals);
            i = next;
            if (equals < 0) continue;
            if (name.SequenceEqual("xmlns"u8) || Utf8XmlLexical.IsPrefixedNamespaceDeclarationName(name))
                continue;
            int colon = name.IndexOf((byte)':');
            if (colon < 0)
            {
                if (_consumedDiscriminatorDepth == _scopeDepth &&
                    _consumedDiscriminatorMode == FastDiscriminatorMode.Custom &&
                    string.IsNullOrEmpty(_consumedDiscriminatorNamespace) &&
                    _consumedDiscriminatorLocalUtf8 is { } discLocal &&
                    name.SequenceEqual(discLocal))
                {
                    continue;
                }
                return true;
            }
            if (colon > 0)
            {
                ReadOnlySpan<byte> pfx = name[..colon];
                ReadOnlySpan<byte> loc = name[(colon + 1)..];
                if (_activeXsiCount > 0 && prefixLookup is { } lookup &&
                    loc.SequenceEqual("nil"u8) &&
                    IsXsiPrefix(lookup, pfx))
                {
                    continue;
                }
                if (_consumedDiscriminatorDepth == _scopeDepth && IsConsumedPrefixedDiscriminator(pfx, loc, prefixLookup))
                    continue;
            }
            return true;
        }
        return false;
    }

    internal string DecodeAttributeValue(scoped ReadOnlySpan<byte> raw)
    {
        if (raw.IsEmpty) return string.Empty;
        int firstSpecial = raw.IndexOfAnyExcept(Utf8XmlPrimitives.SafeAttributeAscii);
        if (firstSpecial < 0)
            return Encoding.Latin1.GetString(raw);
        if (!Utf8XmlPrimitives.TryDecodeAndUnescapeXmlUtf8(raw, firstSpecial, isAttribute: true, rejectCdataClose: false, out string result))
        {
            StructuralError = true;
            return "";
        }
        return result;
    }

    /// <summary>Returns true if the most recently read opening tag carries a nil attribute in the xsi namespace
    /// (http://www.w3.org/2001/XMLSchema-instance) with a true boolean value.</summary>
    public bool IsNilElement()
    {
        if (StructuralError || _activeXsiCount == 0 || _xsiPrefixMap is null) return false;
        int i = _attrStart;
        var prefixLookup = _xsiPrefixMap.GetAlternateLookup<ReadOnlySpan<char>>();
        while (i < _attrEnd)
        {
            i = SkipWhitespace(i, _attrEnd);
            if (i >= _attrEnd) break;
            int next = NextAttributeToken(i, out ReadOnlySpan<byte> attrName, out int equals);
            if (equals >= 0 && attrName.Length > 4 && attrName[^4..].SequenceEqual(":nil"u8))
            {
                ReadOnlySpan<byte> prefixBytes = attrName[..^4];
                if (IsXsiPrefix(prefixLookup, prefixBytes))
                {
                    int valStart = SkipWhitespace(equals + 1, _attrEnd);
                    if (valStart < _attrEnd && (_bytes[valStart] == (byte)'\'' || _bytes[valStart] == (byte)'"'))
                    {
                        byte quote = _bytes[valStart];
                        int valEnd = IndexOf(quote, valStart + 1);
                        if (valEnd >= 0 && valEnd <= _attrEnd)
                        {
                            string nil = DecodeAttributeValue(_bytes.Slice(valStart + 1, valEnd - valStart - 1));
                            if (StructuralError) return false;
                            if (!FastScalar.TryParseBoolean(nil, out bool isNil))
                            {
                                StructuralError = true;
                                return false;
                            }
                            if (isNil)
                            {
                                if (DiscriminatorMode != FastDiscriminatorMode.None && HasForbiddenNilDiscriminator(isPolymorphicRoot: false))
                                {
                                    StructuralError = true;
                                    return false;
                                }
                                return true;
                            }
                        }
                    }
                }
            }
            i = next;
        }
        return false;
    }

    private static bool IsXsiPrefix(Dictionary<string, bool>.AlternateLookup<ReadOnlySpan<char>> prefixLookup, ReadOnlySpan<byte> prefixBytes)
    {
        if (prefixBytes.IsEmpty) return false;
        char[]? rented = prefixBytes.Length > 256 ? ArrayPool<char>.Shared.Rent(prefixBytes.Length) : null;
        StackBuffer256<char> charsStorage = default;
        Span<char> chars = rented is not null ? rented : charsStorage.AsSpan();
        try
        {
            if (System.Text.Unicode.Utf8.ToUtf16(prefixBytes, chars, out _, out int written, replaceInvalidSequences: false) != OperationStatus.Done)
                return false;
            return prefixLookup.TryGetValue(chars[..written], out bool isXsi) && isXsi;
        }
        finally
        {
            if (rented is not null)
                ArrayPool<char>.Shared.Return(rented, clearArray: true);
        }
    }

    private void PushXsiPrefixes(int prefixEntryStart)
    {
        int entryIdx = prefixEntryStart;
        int i = _attrStart;
        while (i < _attrEnd)
        {
            i = SkipWhitespace(i, _attrEnd);
            if (i >= _attrEnd) break;
            int next = NextAttributeToken(i, out var name, out int equals);
            if (Utf8XmlLexical.IsPrefixedNamespaceDeclarationName(name) && equals >= 0)
            {
                var pfxBytes = name[6..];
                if (pfxBytes.SequenceEqual("xml"u8)) { i = next; continue; }
                if (!TryDecodeValue(pfxBytes, out var prefix)) { i = next; continue; }
                int v = equals + 1;
                v = SkipWhitespace(v, _attrEnd);
                if (v < _attrEnd && (_bytes[v] == (byte)'\'' || _bytes[v] == (byte)'"'))
                {
                    byte quote = _bytes[v];
                    int valEnd = IndexOf(quote, v + 1);
                    if (valEnd >= 0 && valEnd <= _attrEnd)
                    {
                        var valSpan = _bytes.Slice(v + 1, valEnd - v - 1);
                        if (!TryDecodeValue(valSpan, out var uri)) { i = next; continue; }
                        _hasNamespaceState = true;
                        if (entryIdx < _prefixUriCount &&
                            _prefixUriEntries![entryIdx].Depth == _scopeDepth &&
                            pfxBytes.SequenceEqual(_prefixUriEntries[entryIdx].PrefixUtf8))
                        {
                            _prefixUriEntries[entryIdx].Uri = uri;
                            entryIdx++;
                        }
                        else
                        {
                            PushPrefixEntry(_scopeDepth, pfxBytes, uri);
                            if (StructuralError) return;
                        }
                        bool isXsi = string.Equals(uri, XsiNamespace, StringComparison.Ordinal);
                        bool prevIsXsi = false;
                        bool hadPrev = _xsiPrefixMap is not null && _xsiPrefixMap.TryGetValue(prefix, out prevIsXsi);
                        if (isXsi || hadPrev)
                        {
                            _hasNamespaceState = true;
                            _xsiPrefixMap ??= [with(StringComparer.Ordinal)];
                            _xsiPrefixMap[prefix] = isXsi;
                            (_xsiUndo ??= []).Add((_scopeDepth, prefix, hadPrev, prevIsXsi));
                            if (isXsi && !prevIsXsi)
                                _activeXsiCount++;
                            else if (!isXsi && prevIsXsi)
                                _activeXsiCount--;
                        }
                    }
                }
            }
            i = next;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int HashPrefix(ReadOnlySpan<byte> prefixUtf8)
    {
        var hash = new HashCode();
        hash.AddBytes(prefixUtf8);
        return hash.ToHashCode();
    }

    private const int MaxActiveNamespaceBindings = 65_536;

    private void PushPrefixEntry(int depth, ReadOnlySpan<byte> prefixUtf8, string? uri)
    {
        if ((_nsEntries?.Count ?? 0) + _prefixUriCount >= MaxActiveNamespaceBindings)
        {
            StructuralError = true;
            _i = _bytes.Length;
            return;
        }
        int idx = _prefixUriCount;
        int nextCount = idx + 1;
        if (_prefixUriEntries is null || nextCount > _prefixUriEntries.Length)
        {
            int nextLen = _prefixUriEntries is null ? 4 : Math.Max(_prefixUriEntries.Length * 2, nextCount);
            var grown = new PrefixUriEntry[nextLen];
            if (_prefixUriEntries is not null && idx > 0)
                _prefixUriEntries.AsSpan(0, idx).CopyTo(grown);
            _prefixUriEntries = grown;
        }

        if (_prefixBucketCapacity == 0)
        {
            if (nextCount > LinearPrefixThreshold)
                RebuildPrefixBuckets(nextCount);
        }
        else if (nextCount > _prefixBucketCapacity && _prefixBucketCapacity < (1 << 30))
        {
            RebuildPrefixBuckets(nextCount);
        }

        int hash = 0;
        int prevInBucket = -1;
        if (_prefixBucketCapacity > 0)
        {
            hash = HashPrefix(prefixUtf8);
            int slot = hash & (_prefixBucketCapacity - 1);
            prevInBucket = _prefixBuckets![slot];
            _prefixBuckets[slot] = idx;
        }

        _prefixUriEntries[idx] = new PrefixUriEntry
        {
            Depth = depth,
            PrefixUtf8 = prefixUtf8.ToArray(),
            Uri = uri,
            PrefixHash = hash,
            PrevInBucket = prevInBucket,
        };
        _prefixUriCount = nextCount;
    }

    private void RebuildPrefixBuckets(int minEntries)
    {
        bool wasUnbucketed = _prefixBucketCapacity == 0;
        long minCapacity = Math.Max(32L, minEntries * 2L);
        int targetSize = 32;
        while (targetSize < minCapacity && targetSize < (1 << 30))
            targetSize <<= 1;

        if (_prefixBuckets is null || _prefixBuckets.Length < targetSize)
            _prefixBuckets = new int[targetSize];

        _prefixBucketCapacity = targetSize;
        int[] buckets = _prefixBuckets;
        buckets.AsSpan(0, targetSize).Fill(-1);

        int mask = targetSize - 1;
        PrefixUriEntry[] entries = _prefixUriEntries!;
        int count = _prefixUriCount;
        for (int i = 0; i < count; i++)
        {
            ref PrefixUriEntry e = ref entries[i];
            if (wasUnbucketed)
                e.PrefixHash = HashPrefix(e.PrefixUtf8);
            int slot = e.PrefixHash & mask;
            e.PrevInBucket = buckets[slot];
            buckets[slot] = i;
        }
    }

    // Avoid starting a vector search for zero or one separator. Include both
    // checked bytes in the first block when the suffix fits exactly one vector.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private readonly int SkipWhitespace(int i, int end) =>
        i >= end ? i : i + Utf8XmlLexical.SkipXmlSpace(_bytes[i..end]);

    private readonly int SkipAttributeName(int i)
    {
        // A short suffix cannot fill even a 128-bit byte vector.
        if (_attrEnd - i < 16)
        {
            while (i < _attrEnd && _bytes[i] != (byte)'=' && !IsWhitespace(_bytes[i])) i++;
            return i;
        }
        int offset = XmlByteScan.IndexOfAttributeNameEnd(_bytes[i.._attrEnd]);
        return offset < 0 ? _attrEnd : i + offset;
    }

    // Preserve the scanner's recovery position on malformed, unquoted values.
    private readonly int SkipUnquotedValue(int i)
    {
        if (i >= _attrEnd) return i;
        int offset = XmlByteScan.IndexOfSpace(_bytes[i.._attrEnd]);
        return offset < 0 ? _attrEnd : i + offset;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsWhitespace(byte c) => Utf8XmlPrimitives.IsXmlSpace(c);

    /// <summary>Returns true if <paramref name="name"/> equals <paramref name="expected"/> without allocating.</summary>
    public static bool IsName(ReadOnlySpan<byte> name, string expected) =>
        Utf8XmlPrimitives.Utf8EqualsUtf16(name, expected);

    /// <summary>Returns true if <paramref name="name"/> equals <paramref name="expected"/> ordinally ignoring case (ASCII fast path with Unicode fallback).</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static bool IsNameIgnoreCase(ReadOnlySpan<byte> name, string expected) =>
        Utf8XmlPrimitives.Utf8EqualsUtf16IgnoreCase(name, expected);

    /// <summary>Returns true if <paramref name="name"/> equals <paramref name="expectedUtf8"/> ordinally ignoring case (ASCII fast path with Unicode fallback).</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static bool IsNameIgnoreCase(ReadOnlySpan<byte> name, ReadOnlySpan<byte> expectedUtf8) =>
        Utf8XmlPrimitives.EqualsIgnoreCaseAsciiOrUtf8(name, expectedUtf8);

    // Parses an opening tag whose '<' is at _i. Returns the tag name; positions the cursor just past '>'.
    private ReadOnlySpan<byte> ReadOpenTag()
    {
        if (_i >= _bytes.Length || _bytes[_i] != (byte)'<')
            return TruncatedOpenTag();

        int nameStart = _i + 1;
        int nameLength = XmlByteScan.IndexOfOpenNameEnd(_bytes[nameStart..]);
        if (nameLength <= 0 || nameLength > MaxNameBytes) return TruncatedOpenTag();
        ReadOnlySpan<byte> name = _bytes.Slice(nameStart, nameLength);
        bool hasNs = name.Contains((byte)':');
        int pos = nameStart + nameLength;
        pos = SkipWhitespace(pos, _bytes.Length);
        bool selfClosing = false;
        int gt;
        if (pos >= _bytes.Length)
        {
            return TruncatedOpenTag();
        }

        if (_bytes[pos] == (byte)'>')
        {
            gt = pos;
        }
        else if (_bytes[pos] == (byte)'/')
        {
            if (pos + 1 >= _bytes.Length) return TruncatedOpenTag();
            selfClosing = _bytes[pos + 1] == (byte)'>';
            gt = IndexOf((byte)'>', pos);
            if (gt < 0) return TruncatedOpenTag();
            if (!selfClosing)
            {
                StructuralError = true;
                _i = _bytes.Length;
                return default;
            }
        }
        else
        {
            gt = IndexOfOutsideQuotes((byte)'>', pos);
            if (gt < 0) return TruncatedOpenTag();
            selfClosing = _bytes[gt - 1] == (byte)'/';
        }
        _attrStart = pos;
        _attrEnd = selfClosing ? gt - 1 : gt;
        _i = gt + 1;
        int maxDepth = _maxDepth > 0 ? _maxDepth : 64;
        if (++_scopeDepth > maxDepth)
            return TruncatedOpenTag();
        _consumedDiscriminatorDepth = 0;
        bool hasDefaultNs = false;
        bool hasPrefixedNs = false;
        int prefixedAttrCount = 0;
        int prefixEntryStart = _prefixUriCount;
        bool hasAttrs = _attrEnd > _attrStart && ValidateAttributeRegion(out hasDefaultNs, out hasPrefixedNs, out prefixedAttrCount);
        HasAttributes = hasAttrs;
        HasNamespacePrefix = hasNs;
        IsSelfClosing = selfClosing;
        _lastNameStart = nameStart;
        _lastNameLength = nameLength;
        if (!selfClosing) PushName(nameStart, nameLength);
        if (hasDefaultNs && !StructuralError)
        {
            if ((_nsEntries?.Count ?? 0) + _prefixUriCount >= MaxActiveNamespaceBindings)
            {
                StructuralError = true;
                _i = _bytes.Length;
            }
            else
            {
                string? own = ReadOwnNamespace();
                if (own is not null)
                {
                    _hasNamespaceState = true;
                    string? resolved = own.Length == 0 ? null : own;
                    (_nsEntries ??= []).Add((_scopeDepth, resolved));
                    NamespaceUri = resolved;
                }
            }
        }
        if (hasPrefixedNs && !StructuralError)
            PushXsiPrefixes(prefixEntryStart);
        if (prefixedAttrCount >= 2 && !StructuralError)
            ValidatePrefixedAttributeExpandedDuplicates(prefixedAttrCount);
        return name;
    }

    private ReadOnlySpan<byte> TruncatedOpenTag()
    {
        StructuralError = true;
        _i = _bytes.Length;
        return default;
    }

    private void PopNamespace()
    {
        if (_scopeDepth <= 0) return;
        if (_hasNamespaceState)
        {
            if (_nsEntries is { Count: > 0 } && _nsEntries[^1].Depth == _scopeDepth)
            {
                _nsEntries.RemoveAt(_nsEntries.Count - 1);
                NamespaceUri = _nsEntries.Count > 0 ? _nsEntries[^1].Uri : null;
            }
            if (_xsiUndo is { Count: > 0 })
            {
                while (_xsiUndo.Count > 0 && _xsiUndo[^1].Depth == _scopeDepth)
                {
                    var (_, prefix, hadPrev, prevIsXsi) = _xsiUndo[^1];
                    _xsiUndo.RemoveAt(_xsiUndo.Count - 1);
                    bool curIsXsi = _xsiPrefixMap![prefix];
                    if (hadPrev)
                    {
                        _xsiPrefixMap[prefix] = prevIsXsi;
                        if (prevIsXsi && !curIsXsi) _activeXsiCount++;
                        else if (!prevIsXsi && curIsXsi) _activeXsiCount--;
                    }
                    else
                    {
                        _xsiPrefixMap.Remove(prefix);
                        if (curIsXsi) _activeXsiCount--;
                    }
                }
            }
            int count = _prefixUriCount;
            if (count > 0)
            {
                PrefixUriEntry[] entries = _prefixUriEntries!;
                int[]? buckets = _prefixBucketCapacity > 0 ? _prefixBuckets : null;
                int mask = _prefixBucketCapacity - 1;
                while (count > 0 && entries[count - 1].Depth == _scopeDepth)
                {
                    count--;
                    if (buckets is not null)
                    {
                        ref readonly PrefixUriEntry e = ref entries[count];
                        buckets[e.PrefixHash & mask] = e.PrevInBucket;
                    }
                    entries[count] = default;
                }
                _prefixUriCount = count;
            }
        }
        _scopeDepth--;
        if (_scopeDepth == 0 && _prefixBuckets is not null)
        {
            _prefixBuckets = null;
            _prefixBucketCapacity = 0;
        }
    }

    private string? ReadOwnNamespace()
    {
        int i = _attrStart;
        while (i < _attrEnd)
        {
            i = SkipWhitespace(i, _attrEnd);
            if (i >= _attrEnd) break;
            int next = NextAttributeToken(i, out var name, out int equals);
            if (equals >= 0 && name.SequenceEqual("xmlns"u8))
            {
                int valStart = equals + 1;
                valStart = SkipWhitespace(valStart, _attrEnd);
                if (valStart < _attrEnd && (_bytes[valStart] == (byte)'\'' || _bytes[valStart] == (byte)'"'))
                {
                    byte quote = _bytes[valStart];
                    int valEnd = IndexOf(quote, valStart + 1);
                    if (valEnd < 0 || valEnd > _attrEnd) return null;
                    if (!TryDecodeValue(_bytes.Slice(valStart + 1, valEnd - valStart - 1), out var uri)) return null;
                    return uri;
                }
            }
            i = next;
        }
        return null;
    }

    private readonly int NextAttributeToken(int i, out ReadOnlySpan<byte> name, out int equals)
    {
        int start = i;
        i = SkipAttributeName(i);
        name = _bytes[start..i];
        int k = i;
        k = SkipWhitespace(k, _attrEnd);
        if (k >= _attrEnd || _bytes[k] != (byte)'=')
        {
            equals = -1;
            return i > start ? i : start + 1;
        }
        equals = k;
        int v = k + 1;
        v = SkipWhitespace(v, _attrEnd);
        if (v < _attrEnd && (_bytes[v] == (byte)'\'' || _bytes[v] == (byte)'"'))
        {
            byte quote = _bytes[v];
            int valEnd = IndexOf(quote, v + 1);
            return valEnd < 0 ? _attrEnd : valEnd + 1;
        }
        v = SkipUnquotedValue(v);
        return v;
    }

    private readonly bool TryLookupPrefix(scoped ReadOnlySpan<byte> prefixBytes, out string? uri)
    {
        int count = _prefixUriCount;
        if (count == 0)
        {
            uri = null;
            return false;
        }

        PrefixUriEntry[] entries = _prefixUriEntries!;
        if (_prefixBucketCapacity > 0)
        {
            int hash = HashPrefix(prefixBytes);
            int idx = _prefixBuckets![hash & (_prefixBucketCapacity - 1)];
            while (idx >= 0)
            {
                ref readonly PrefixUriEntry e = ref entries[idx];
                if (e.PrefixHash == hash && prefixBytes.SequenceEqual(e.PrefixUtf8))
                {
                    uri = e.Uri;
                    return true;
                }
                idx = e.PrevInBucket;
            }
            uri = null;
            return false;
        }

        for (int i = count - 1; i >= 0; i--)
        {
            if (prefixBytes.SequenceEqual(entries[i].PrefixUtf8))
            {
                uri = entries[i].Uri;
                return true;
            }
        }
        uri = null;
        return false;
    }

    private readonly bool IsPrefixInScope(scoped ReadOnlySpan<byte> prefixBytes) =>
        TryLookupPrefix(prefixBytes, out _);

    /// <summary>Looks up the active namespace URI bound to <paramref name="prefixUtf8"/> (including the default namespace for empty prefix and built-in <c>xml</c>).</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public readonly bool TryLookupNamespacePrefix(ReadOnlySpan<byte> prefixUtf8, [NotNullWhen(true)] out string? namespaceUri)
    {
        if (StructuralError)
        {
            namespaceUri = null;
            return false;
        }
        if (prefixUtf8.IsEmpty)
        {
            namespaceUri = NamespaceUri ?? string.Empty;
            return true;
        }
        if (prefixUtf8.SequenceEqual("xml"u8))
        {
            namespaceUri = ReflectionFastCommon.XmlNamespace;
            return true;
        }
        if (prefixUtf8.SequenceEqual("xmlns"u8))
        {
            namespaceUri = null;
            return false;
        }
        if (TryLookupPrefix(prefixUtf8, out string? uri) && !string.IsNullOrEmpty(uri))
        {
            namespaceUri = uri;
            return true;
        }
        namespaceUri = null;
        return false;
    }

    /// <summary>Looks up the active namespace URI bound to <paramref name="prefix"/> (including the default namespace for empty prefix and built-in <c>xml</c>).</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public readonly bool TryLookupNamespacePrefix(string prefix, [NotNullWhen(true)] out string? namespaceUri)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        return TryLookupNamespacePrefixChars(prefix.AsSpan(), out namespaceUri);
    }

    private readonly bool TryLookupNamespacePrefixChars(ReadOnlySpan<char> prefix, [NotNullWhen(true)] out string? namespaceUri)
    {
        if (StructuralError)
        {
            namespaceUri = null;
            return false;
        }
        if (prefix.IsEmpty)
        {
            namespaceUri = NamespaceUri ?? string.Empty;
            return true;
        }
        if (prefix is "xml")
        {
            namespaceUri = ReflectionFastCommon.XmlNamespace;
            return true;
        }
        if (prefix is "xmlns")
        {
            namespaceUri = null;
            return false;
        }
        int maxBytes = Encoding.UTF8.GetMaxByteCount(prefix.Length);
        byte[]? rented = maxBytes > 256 ? ArrayPool<byte>.Shared.Rent(maxBytes) : null;
        StackBuffer256<byte> stackBytes = default;
        Span<byte> dst = rented is not null ? rented.AsSpan(0, maxBytes) : stackBytes.AsSpan(maxBytes);
        try
        {
            if (Utf8.FromUtf16(prefix, dst, out _, out int written, replaceInvalidSequences: false) != OperationStatus.Done)
            {
                namespaceUri = null;
                return false;
            }
            if (TryLookupPrefix(dst[..written], out string? uri) && !string.IsNullOrEmpty(uri))
            {
                namespaceUri = uri;
                return true;
            }
            namespaceUri = null;
            return false;
        }
        finally
        {
            if (rented is not null)
                ArrayPool<byte>.Shared.Return(rented, clearArray: true);
        }
    }

    /// <summary>Parses a decoded UTF-8 lexical QName value using the reader's active namespace bindings.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public readonly bool TryParseQualifiedNameInScope(ReadOnlySpan<byte> utf8Value, [NotNullWhen(true)] out XmlQualifiedName? value)
    {
        if (!TryParseQualifiedNamePartsUtf8InScope(utf8Value, out string localName, out string namespaceUri, out bool isEmpty))
        {
            value = null;
            return false;
        }
        value = isEmpty ? XmlQualifiedName.Empty : new XmlQualifiedName(localName, namespaceUri);
        return true;
    }

    /// <summary>Parses a decoded lexical QName string using the reader's active namespace bindings.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public readonly bool TryParseQualifiedNameInScope(string lexicalValue, [NotNullWhen(true)] out XmlQualifiedName? value)
    {
        ArgumentNullException.ThrowIfNull(lexicalValue);
        if (!TryParseQualifiedNamePartsStringInScope(lexicalValue, out string localName, out string namespaceUri, out bool isEmpty))
        {
            value = null;
            return false;
        }
        value = isEmpty ? XmlQualifiedName.Empty : new XmlQualifiedName(localName, namespaceUri);
        return true;
    }

    /// <summary>Parses a decoded UTF-8 lexical QName value into an <see cref="XmlExpandedName"/> using the reader's active namespace bindings.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public readonly bool TryParseExpandedNameInScope(ReadOnlySpan<byte> utf8Value, [NotNullWhen(true)] out XmlExpandedName? value)
    {
        if (!TryParseQualifiedNamePartsUtf8InScope(utf8Value, out string localName, out string namespaceUri, out bool isEmpty))
        {
            value = null;
            return false;
        }
        value = isEmpty ? Scalar.EmptyExpandedName : new XmlExpandedName(localName, namespaceUri);
        return true;
    }

    /// <summary>Parses a decoded lexical QName string into an <see cref="XmlExpandedName"/> using the reader's active namespace bindings.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public readonly bool TryParseExpandedNameInScope(string lexicalValue, [NotNullWhen(true)] out XmlExpandedName? value)
    {
        ArgumentNullException.ThrowIfNull(lexicalValue);
        if (!TryParseQualifiedNamePartsStringInScope(lexicalValue, out string localName, out string namespaceUri, out bool isEmpty))
        {
            value = null;
            return false;
        }
        value = isEmpty ? Scalar.EmptyExpandedName : new XmlExpandedName(localName, namespaceUri);
        return true;
    }

    internal readonly bool TryParseQualifiedNamePartsUtf8InScope(
        ReadOnlySpan<byte> utf8Value,
        out string localName,
        out string namespaceUri,
        out bool isEmpty)
    {
        if (StructuralError)
        {
            localName = string.Empty;
            namespaceUri = string.Empty;
            isEmpty = false;
            return false;
        }
        ReadOnlySpan<byte> trimmed = Utf8XmlPrimitives.TrimXmlSpace(utf8Value);
        if (trimmed.IsEmpty)
        {
            localName = string.Empty;
            namespaceUri = string.Empty;
            isEmpty = true;
            return true;
        }
        if (trimmed.Length > MaxNameBytes)
        {
            localName = string.Empty;
            namespaceUri = string.Empty;
            isEmpty = false;
            return false;
        }

        int colon = trimmed.IndexOf((byte)':');
        if (colon >= 0)
        {
            ReadOnlySpan<byte> prefixBytes = trimmed[..colon];
            ReadOnlySpan<byte> localBytes = trimmed[(colon + 1)..];
            if (!IsValidFourthEditionUtf8NCName(prefixBytes) ||
                !IsValidFourthEditionUtf8NCName(localBytes) ||
                prefixBytes.SequenceEqual("xmlns"u8) ||
                !TryLookupNamespacePrefix(prefixBytes, out string? resolvedNs) ||
                string.IsNullOrEmpty(resolvedNs) ||
                string.Equals(resolvedNs, ReflectionFastCommon.XmlnsNamespace, StringComparison.Ordinal))
            {
                localName = string.Empty;
                namespaceUri = string.Empty;
                isEmpty = false;
                return false;
            }
            localName = Ascii.IsValid(localBytes)
                ? Encoding.Latin1.GetString(localBytes)
                : Encoding.UTF8.GetString(localBytes);
            namespaceUri = resolvedNs;
            isEmpty = false;
            return true;
        }

        if (!IsValidFourthEditionUtf8NCName(trimmed))
        {
            localName = string.Empty;
            namespaceUri = string.Empty;
            isEmpty = false;
            return false;
        }
        string activeDefault = NamespaceUri ?? string.Empty;
        if (string.Equals(activeDefault, ReflectionFastCommon.XmlnsNamespace, StringComparison.Ordinal))
        {
            localName = string.Empty;
            namespaceUri = string.Empty;
            isEmpty = false;
            return false;
        }
        localName = Ascii.IsValid(trimmed)
            ? Encoding.Latin1.GetString(trimmed)
            : Encoding.UTF8.GetString(trimmed);
        namespaceUri = activeDefault;
        isEmpty = false;
        return true;
    }

    internal readonly bool TryParseQualifiedNamePartsStringInScope(
        string lexicalValue,
        out string localName,
        out string namespaceUri,
        out bool isEmpty)
    {
        if (StructuralError)
        {
            localName = string.Empty;
            namespaceUri = string.Empty;
            isEmpty = false;
            return false;
        }
        ReadOnlySpan<char> trimmed = lexicalValue.AsSpan().Trim(" \t\r\n");
        if (trimmed.IsEmpty)
        {
            localName = string.Empty;
            namespaceUri = string.Empty;
            isEmpty = true;
            return true;
        }
        if (trimmed.Length > MaxNameBytes)
        {
            localName = string.Empty;
            namespaceUri = string.Empty;
            isEmpty = false;
            return false;
        }

        int colon = trimmed.IndexOf(':');
        if (colon >= 0)
        {
            ReadOnlySpan<char> prefixSpan = trimmed[..colon];
            ReadOnlySpan<char> localSpan = trimmed[(colon + 1)..];
            if (!XmlName.IsValidNCName(prefixSpan, Xml10Edition.Fourth) ||
                !XmlName.IsValidNCName(localSpan, Xml10Edition.Fourth) ||
                prefixSpan is "xmlns" ||
                !TryLookupNamespacePrefixChars(prefixSpan, out string? resolvedNs) ||
                string.IsNullOrEmpty(resolvedNs) ||
                string.Equals(resolvedNs, ReflectionFastCommon.XmlnsNamespace, StringComparison.Ordinal))
            {
                localName = string.Empty;
                namespaceUri = string.Empty;
                isEmpty = false;
                return false;
            }
            localName = localSpan.ToString();
            namespaceUri = resolvedNs;
            isEmpty = false;
            return true;
        }

        if (!XmlName.IsValidNCName(trimmed, Xml10Edition.Fourth))
        {
            localName = string.Empty;
            namespaceUri = string.Empty;
            isEmpty = false;
            return false;
        }
        string activeDefault = NamespaceUri ?? string.Empty;
        if (string.Equals(activeDefault, ReflectionFastCommon.XmlnsNamespace, StringComparison.Ordinal))
        {
            localName = string.Empty;
            namespaceUri = string.Empty;
            isEmpty = false;
            return false;
        }
        localName = trimmed.Length == lexicalValue.Length ? lexicalValue : trimmed.ToString();
        namespaceUri = activeDefault;
        isEmpty = false;
        return true;
    }

    /// <summary>Resolves an element's raw UTF-8 tag name (possibly prefixed) into its local name bytes and bound namespace URI (or <see langword="null"/> for the empty namespace).</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly bool TryResolveElementTag(ReadOnlySpan<byte> rawTagName, out ReadOnlySpan<byte> localName, out string? namespaceUri)
    {
        if (StructuralError)
        {
            localName = default;
            namespaceUri = null;
            return false;
        }
        if (!HasNamespacePrefix)
        {
            localName = rawTagName;
            namespaceUri = NamespaceUri;
            return true;
        }
        return TryResolvePrefixedTagCore(rawTagName, out localName, out namespaceUri);
    }

    private readonly bool TryResolvePrefixedTagCore(ReadOnlySpan<byte> rawTagName, out ReadOnlySpan<byte> localName, out string? namespaceUri)
    {
        localName = default;
        namespaceUri = null;
        if (_prefixUriCount == 0) return false;
        int colon = rawTagName.IndexOf((byte)':');
        if (colon <= 0 || colon + 1 >= rawTagName.Length) return false;
        ReadOnlySpan<byte> rest = rawTagName[(colon + 1)..];
        if (rest.IndexOf((byte)':') >= 0) return false;
        ReadOnlySpan<byte> prefix = rawTagName[..colon];
        if (prefix.SequenceEqual("xml"u8) || prefix.SequenceEqual("xmlns"u8)) return false;
        if (TryLookupPrefix(prefix, out string? uri) && uri is not null)
        {
            localName = rest;
            namespaceUri = uri;
            return true;
        }
        return false;
    }

    private bool ValidateAttributeRegion(out bool hasDefaultNs, out bool hasPrefixedNs, out int prefixedAttrCount)
    {
        hasDefaultNs = false;
        hasPrefixedNs = false;
        prefixedAttrCount = 0;

        // Fast path for a single unqualified non-namespace attribute (avoids 256-byte StackBuffer32 zeroing,
        // bloom duplicate tracking, and an upfront "xmlns:" scan on the most common attribute shape).
        int i = SkipWhitespace(_attrStart, _attrEnd);
        if (i >= _attrEnd)
            return false;

        int nameEnd = SkipAttributeName(i);
        ReadOnlySpan<byte> firstName = _bytes[i..nameEnd];
        int eq = SkipWhitespace(nameEnd, _attrEnd);
        if (eq < _attrEnd && _bytes[eq] == (byte)'=' &&
            firstName.Length is > 0 and <= MaxNameBytes &&
            !Utf8XmlLexical.IsNamespaceDeclarationName(firstName))
        {
            int valQuote = SkipWhitespace(eq + 1, _attrEnd);
            if (valQuote < _attrEnd && (_bytes[valQuote] == (byte)'"' || _bytes[valQuote] == (byte)'\''))
            {
                byte quote = _bytes[valQuote];
                int closeRel = _bytes[(valQuote + 1).._attrEnd].IndexOf(quote);
                if (closeRel >= 0)
                {
                    int close = valQuote + 1 + closeRel;
                    if (SkipWhitespace(close + 1, _attrEnd) >= _attrEnd)
                    {
                        if (!XmlNameCharacters.TryValidateUtf8QName(firstName, fourthEdition: true, out int colon))
                        {
                            StructuralError = true;
                            return true;
                        }
                        if (colon >= 0)
                        {
                            ReadOnlySpan<byte> prefixBytes = firstName[..colon];
                            if (!prefixBytes.SequenceEqual("xml"u8))
                            {
                                if (!IsPrefixInScope(prefixBytes)) StructuralError = true;
                                prefixedAttrCount = 1;
                            }
                        }

                        ReadOnlySpan<byte> valSpan = _bytes.Slice(valQuote + 1, closeRel);
                        int firstSpecial = valSpan.IndexOfAnyExcept(Utf8XmlPrimitives.SafeAttributeAscii);
                        if (firstSpecial < 0)
                        {
                            if (valSpan.IndexOf((byte)'<') >= 0)
                                StructuralError = true;
                        }
                        else if (valSpan.IndexOf((byte)'<') >= 0 || !IsValidXmlUtf8(valSpan) ||
                                 (valSpan.IndexOf((byte)'&') >= 0 && !AreAttributeReferencesValid(valSpan)))
                        {
                            StructuralError = true;
                        }
                        else if (colon == 3 && firstName.SequenceEqual("xml:space"u8) &&
                                 !valSpan.SequenceEqual("default"u8) && !valSpan.SequenceEqual("preserve"u8))
                        {
                            StructuralError = true;
                        }
                        if (colon == 3 && firstSpecial < 0 && !StructuralError && firstName.SequenceEqual("xml:space"u8) &&
                            !valSpan.SequenceEqual("default"u8) && !valSpan.SequenceEqual("preserve"u8))
                        {
                            StructuralError = true;
                        }
                        return true;
                    }
                }
            }
        }

        return ValidateMultiOrNamespaceAttributeRegion(out hasDefaultNs, out hasPrefixedNs, out prefixedAttrCount);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool ValidateMultiOrNamespaceAttributeRegion(out bool hasDefaultNs, out bool hasPrefixedNs, out int prefixedAttrCount)
    {
        const int MaxAttributesPerTag = 256;
        hasDefaultNs = false;
        hasPrefixedNs = false;
        prefixedAttrCount = 0;
        // Pass one (only if 'xmlns:' appears in the attribute region): collect this tag's own declared prefixes.
        int i = _attrStart;
        if (_bytes[_attrStart.._attrEnd].IndexOf("xmlns:"u8) >= 0)
        {
            int pass1Count = 0;
            while (i < _attrEnd)
            {
                i = SkipWhitespace(i, _attrEnd);
                if (i >= _attrEnd) break;
                if (++pass1Count > MaxAttributesPerTag)
                {
                    StructuralError = true;
                    return false;
                }
                int next = NextAttributeToken(i, out var name, out _);
                if (name.Length > MaxNameBytes)
                {
                    StructuralError = true;
                    return false;
                }
                if (Utf8XmlLexical.IsPrefixedNamespaceDeclarationName(name))
                {
                    var pfxBytes = name[6..];
                    if (IsValidFourthEditionUtf8NCName(pfxBytes) &&
                        !pfxBytes.SequenceEqual("xml"u8) && !pfxBytes.SequenceEqual("xmlns"u8))
                    {
                        _hasNamespaceState = true;
                        PushPrefixEntry(_scopeDepth, pfxBytes, uri: null);
                        if (StructuralError) return false;
                    }
                }
                i = next;
            }
        }

        bool hasNonNamespace = false;
        StackBuffer32<(int Start, int Length)> seenStorage = default;
        Span<(int Start, int Length)> seenBuf = seenStorage.AsSpan(PairwiseDuplicateCap);
        int seenCount = 0;
        ulong seenBloom = 0;
        HashSet<string>? dupSet = null;
        bool anyToken = false;
        int attrCount = 0;
        i = _attrStart;
        while (i < _attrEnd)
        {
            int beforeWhitespace = i;
            i = SkipWhitespace(i, _attrEnd);
            if (i >= _attrEnd) break;
            if (++attrCount > MaxAttributesPerTag)
            {
                StructuralError = true;
                return false;
            }
            if (anyToken && i == beforeWhitespace) StructuralError = true;
            int tokenStart = i;
            int next = NextAttributeToken(tokenStart, out var name, out int equals);
            if (name.Length > MaxNameBytes)
            {
                StructuralError = true;
                return false;
            }
            anyToken = true;

            if (dupSet is not null)
            {
                if (!dupSet.Add(Encoding.UTF8.GetString(name))) StructuralError = true;
            }
            else if (seenCount == PairwiseDuplicateCap)
            {
                dupSet = new HashSet<string>(PairwiseDuplicateCap + 1, StringComparer.Ordinal);
                for (int s = 0; s < seenCount; s++)
                    dupSet.Add(Encoding.UTF8.GetString(_bytes.Slice(seenBuf[s].Start, seenBuf[s].Length)));
                if (!dupSet.Add(Encoding.UTF8.GetString(name))) StructuralError = true;
            }
            else
            {
                ulong nameMask = Utf8XmlLexical.ComputeAttributeBloomMask(name);
                if ((seenBloom & nameMask) == nameMask)
                {
                    for (int s = 0; s < seenCount; s++)
                        if (_bytes.Slice(seenBuf[s].Start, seenBuf[s].Length).SequenceEqual(name)) { StructuralError = true; break; }
                }
                seenBuf[seenCount++] = (tokenStart, name.Length);
                seenBloom |= nameMask;
            }

            bool isNsDecl = Utf8XmlLexical.IsNamespaceDeclarationName(name);
            bool isXmlPrefixDecl = false;
            if (!isNsDecl)
            {
                hasNonNamespace = true;
                if (!XmlNameCharacters.TryValidateUtf8QName(name, fourthEdition: true, out int colon))
                {
                    StructuralError = true;
                }
                else if (colon >= 0)
                {
                    ReadOnlySpan<byte> prefixBytes = name[..colon];
                    if (!prefixBytes.SequenceEqual("xml"u8))
                    {
                        if (!StructuralError && !IsPrefixInScope(prefixBytes)) StructuralError = true;
                        prefixedAttrCount++;
                    }
                }
            }
            else if (name.Length == 5)
            {
                hasDefaultNs = true;
            }
            else if (name.Length == 6)
            {
                StructuralError = true;
            }
            else
            {
                hasPrefixedNs = true;
                var pfx = name[6..];
                isXmlPrefixDecl = pfx.SequenceEqual("xml"u8);
                if (!isXmlPrefixDecl && (pfx.SequenceEqual("xmlns"u8) || !IsValidFourthEditionUtf8NCName(pfx)))
                    StructuralError = true;
            }

            if (equals < 0)
            {
                StructuralError = true;
            }
            else
            {
                int v = equals + 1;
                v = SkipWhitespace(v, _attrEnd);
                if (v >= _attrEnd || (_bytes[v] != (byte)'\'' && _bytes[v] != (byte)'"'))
                {
                    StructuralError = true;
                }
                else
                {
                    byte quote = _bytes[v];
                    int close = IndexOf(quote, v + 1);
                    if (close < 0 || close >= _attrEnd)
                    {
                        StructuralError = true;
                    }
                    else
                    {
                        ReadOnlySpan<byte> valSpan = _bytes.Slice(v + 1, close - v - 1);
                        if (isNsDecl)
                        {
                            if (isXmlPrefixDecl)
                            {
                                if (!valSpan.SequenceEqual(ReservedXmlNamespace))
                                    StructuralError = true;
                            }
                            else if (name.Length > 6 && valSpan.Length == 0)
                                StructuralError = true;
                            else if (valSpan.IndexOfAny((byte)'<', (byte)'&') >= 0 ||
                                     valSpan.IndexOfAny((byte)'\t', (byte)'\r', (byte)'\n') >= 0 ||
                                     !IsValidXmlUtf8(valSpan))
                                StructuralError = true;
                            else if (valSpan.SequenceEqual(ReservedXmlNamespace) || valSpan.SequenceEqual(ReservedXmlnsNamespace))
                                StructuralError = true;
                        }
                        else
                        {
                            if (valSpan.IndexOf((byte)'<') >= 0 || !IsValidXmlUtf8(valSpan))
                                StructuralError = true;
                            else if (valSpan.IndexOf((byte)'&') >= 0 && !AreAttributeReferencesValid(valSpan))
                                StructuralError = true;
                            else if (name.SequenceEqual("xml:space"u8) &&
                                     !valSpan.SequenceEqual("default"u8) &&
                                     !valSpan.SequenceEqual("preserve"u8))
                                StructuralError = true;
                        }
                    }
                }
            }
            i = next;
        }
        return hasNonNamespace;
    }

    private void ValidatePrefixedAttributeExpandedDuplicates(int prefixedAttrCount)
    {
        int i = _attrStart;
        if (prefixedAttrCount == 2)
        {
            string? firstUri = null;
            int firstLocalStart = 0;
            int firstLocalLen = 0;
            while (i < _attrEnd)
            {
                i = SkipWhitespace(i, _attrEnd);
                if (i >= _attrEnd) break;
                int tokenStart = i;
                int next = NextAttributeToken(i, out ReadOnlySpan<byte> name, out int equals);
                i = next;
                if (equals < 0 || Utf8XmlLexical.IsNamespaceDeclarationName(name))
                    continue;
                int colon = name.IndexOf((byte)':');
                if (colon <= 0)
                    continue;
                ReadOnlySpan<byte> prefixBytes = name[..colon];
                if (prefixBytes.SequenceEqual("xml"u8))
                    continue;
                if (!TryLookupPrefix(prefixBytes, out string? uri) || string.IsNullOrEmpty(uri))
                {
                    StructuralError = true;
                    return;
                }
                int localStart = tokenStart + colon + 1;
                int localLen = name.Length - colon - 1;
                if (firstUri is null)
                {
                    firstUri = uri;
                    firstLocalStart = localStart;
                    firstLocalLen = localLen;
                }
                else
                {
                    if (localLen == firstLocalLen &&
                        string.Equals(uri, firstUri, StringComparison.Ordinal) &&
                        _bytes.Slice(firstLocalStart, firstLocalLen).SequenceEqual(_bytes.Slice(localStart, localLen)))
                    {
                        StructuralError = true;
                    }
                    return;
                }
            }
            return;
        }

        var seenExpanded = new HashSet<(string Uri, string Local)>(prefixedAttrCount);
        while (i < _attrEnd)
        {
            i = SkipWhitespace(i, _attrEnd);
            if (i >= _attrEnd) break;
            int next = NextAttributeToken(i, out ReadOnlySpan<byte> name, out int equals);
            i = next;
            if (equals < 0 || Utf8XmlLexical.IsNamespaceDeclarationName(name))
                continue;
            int colon = name.IndexOf((byte)':');
            if (colon <= 0)
                continue;
            ReadOnlySpan<byte> prefixBytes = name[..colon];
            if (prefixBytes.SequenceEqual("xml"u8))
                continue;
            if (!TryLookupPrefix(prefixBytes, out string? uri) || string.IsNullOrEmpty(uri))
            {
                StructuralError = true;
                return;
            }
            ReadOnlySpan<byte> localBytes = name[(colon + 1)..];
            string local = Ascii.IsValid(localBytes)
                ? Encoding.Latin1.GetString(localBytes)
                : Encoding.UTF8.GetString(localBytes);
            if (!seenExpanded.Add((uri, local)))
            {
                StructuralError = true;
                return;
            }
        }
    }

    private static bool IsValidFourthEditionUtf8NCName(ReadOnlySpan<byte> utf8) =>
        XmlNameCharacters.IsUtf8NCName(utf8, fourthEdition: true);

    private static bool AreAttributeReferencesValid(ReadOnlySpan<byte> val)
    {
        int i = 0;
        while (i < val.Length)
        {
            int amp = val[i..].IndexOf((byte)'&');
            if (amp < 0) return true;
            int refStart = i + amp + 1;
            int semi = val[refStart..].IndexOf((byte)';');
            if (semi < 0) return false;
            if (!Utf8XmlPrimitives.IsValidEntityBody(val.Slice(refStart, semi))) return false;
            i = refStart + semi + 1;
        }
        return true;
    }
}
