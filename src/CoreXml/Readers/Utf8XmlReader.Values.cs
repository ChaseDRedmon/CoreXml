using System.Buffers;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Buffers.Text;
using CoreXml.Internal;
using System.Text;

namespace CoreXml;

public ref partial struct Utf8XmlReader
{
    /// <summary>Gets the UTF-8 byte length of the current token's full QName across single- and multi-segment inputs.</summary>
    public readonly int NameByteLength => _hasNameSequence ? checked((int)_nameSequence.Length) : NameSpan.Length;

    /// <summary>Gets the UTF-8 byte length of the current token's prefix (0 if unprefixed).</summary>
    public readonly int PrefixByteLength => _nameColonIndex < 0 ? 0 : _nameColonIndex;

    /// <summary>Gets the UTF-8 byte length of the current token's local name.</summary>
    public readonly int LocalNameByteLength => _nameColonIndex < 0 ? NameByteLength : NameByteLength - _nameColonIndex - 1;

    /// <summary>Copies the current token's raw UTF-8 QName into <paramref name="destination"/>.</summary>
    public readonly bool TryCopyNameTo(Span<byte> destination, out int bytesWritten)
    {
        if (!_hasNameSequence)
        {
            ReadOnlySpan<byte> name = NameSpan;
            if (!name.TryCopyTo(destination))
            {
                bytesWritten = 0;
                return false;
            }
            bytesWritten = name.Length;
            return true;
        }

        int total = checked((int)_nameSequence.Length);
        if (destination.Length < total)
        {
            bytesWritten = 0;
            return false;
        }
        _nameSequence.CopyTo(destination);
        bytesWritten = total;
        return true;
    }

    /// <summary>Copies the current token's UTF-8 prefix into <paramref name="destination"/>.</summary>
    public readonly bool TryCopyPrefixTo(Span<byte> destination, out int bytesWritten)
    {
        int len = PrefixByteLength;
        if (len == 0)
        {
            bytesWritten = 0;
            return true;
        }
        if (destination.Length < len)
        {
            bytesWritten = 0;
            return false;
        }
        if (!_hasNameSequence)
        {
            NameSpan[..len].CopyTo(destination);
        }
        else
        {
            _nameSequence.Slice(0, len).CopyTo(destination);
        }
        bytesWritten = len;
        return true;
    }

    /// <summary>Copies the current token's UTF-8 local name into <paramref name="destination"/>.</summary>
    public readonly bool TryCopyLocalNameTo(Span<byte> destination, out int bytesWritten)
    {
        if (!_hasNameSequence)
        {
            ReadOnlySpan<byte> local = LocalNameSpan;
            if (!local.TryCopyTo(destination))
            {
                bytesWritten = 0;
                return false;
            }
            bytesWritten = local.Length;
            return true;
        }

        int len = LocalNameByteLength;
        if (destination.Length < len)
        {
            bytesWritten = 0;
            return false;
        }
        ReadOnlySequence<byte> localSeq = _nameColonIndex < 0
            ? _nameSequence
            : _nameSequence.Slice(_nameColonIndex + 1);
        localSeq.CopyTo(destination);
        bytesWritten = len;
        return true;
    }

    /// <summary>Returns true if the current token's full name equals <paramref name="utf8Name"/> (works across single- and multi-segment tokens with zero allocations).</summary>
    public readonly bool NameEquals(ReadOnlySpan<byte> utf8Name)
    {
        if (!_hasNameSequence) return NameSpan.SequenceEqual(utf8Name);
        if (_nameSequence.Length != utf8Name.Length) return false;
        int offset = 0;
        foreach (ReadOnlyMemory<byte> seg in _nameSequence)
        {
            if (!seg.Span.SequenceEqual(utf8Name.Slice(offset, seg.Length))) return false;
            offset += seg.Length;
        }
        return true;
    }

    /// <summary>Returns true if the current token's local name (after optional prefix:) equals <paramref name="utf8LocalName"/>.</summary>
    public readonly bool LocalNameEquals(ReadOnlySpan<byte> utf8LocalName)
    {
        if (!_hasNameSequence) return LocalNameSpan.SequenceEqual(utf8LocalName);
        ReadOnlySequence<byte> local = _nameColonIndex < 0
            ? _nameSequence
            : _nameSequence.Slice(_nameColonIndex + 1);
        if (local.Length != utf8LocalName.Length) return false;
        int offset = 0;
        foreach (ReadOnlyMemory<byte> seg in local)
        {
            if (!seg.Span.SequenceEqual(utf8LocalName.Slice(offset, seg.Length))) return false;
            offset += seg.Length;
        }
        return true;
    }

    /// <summary>Returns true if the current token's prefix (before :) equals <paramref name="utf8Prefix"/>.</summary>
    public readonly bool PrefixEquals(ReadOnlySpan<byte> utf8Prefix)
    {
        if (_nameColonIndex < 0) return utf8Prefix.IsEmpty;
        if (!_hasNameSequence) return PrefixSpan.SequenceEqual(utf8Prefix);
        ReadOnlySequence<byte> prefix = _nameSequence.Slice(0, _nameColonIndex);
        if (prefix.Length != utf8Prefix.Length) return false;
        int offset = 0;
        foreach (ReadOnlyMemory<byte> seg in prefix)
        {
            if (!seg.Span.SequenceEqual(utf8Prefix.Slice(offset, seg.Length))) return false;
            offset += seg.Length;
        }
        return true;
    }

    /// <summary>Compares the decoded/normalized value of the current token to <paramref name="utf8Text"/> with zero allocations.</summary>
    public readonly bool ValueTextEquals(ReadOnlySpan<byte> utf8Text)
    {
        if (!_valueIsEscaped)
        {
            if (!_hasValueSequence) return _valueSpan.SequenceEqual(utf8Text);
            if (_valueSequence.Length != utf8Text.Length) return false;
            int offset = 0;
            foreach (ReadOnlyMemory<byte> seg in _valueSequence)
            {
                if (!seg.Span.SequenceEqual(utf8Text.Slice(offset, seg.Length))) return false;
                offset += seg.Length;
            }
            return true;
        }
        return ValueTextEqualsEscaped(utf8Text);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private readonly bool ValueTextEqualsEscaped(ReadOnlySpan<byte> utf8Text)
    {
        int length = checked((int)RawValueLength);
        byte[]? rented = null;
        StackBuffer512<byte> scratchStorage = default;
        Span<byte> scratch = length <= 512 ? scratchStorage.AsSpan(length)
            : (rented = ArrayPool<byte>.Shared.Rent(length)).AsSpan(0, length);
        try
        {
            int written = CopyNormalizedToScratch(scratch);
            return scratch[..written].SequenceEqual(utf8Text);
        }
        finally
        {
            if (rented is not null)
                ZeroingArrayPool.Return(rented);
            else
                CryptographicOperations.ZeroMemory(scratchStorage.AsSpan(length));
        }
    }

    /// <summary>Decodes the current token's full name as a UTF-16 <see cref="string"/>.</summary>
    public readonly string GetName()
    {
        if (!_hasNameSequence) return NameSpan.IsEmpty ? string.Empty : s_utf8.GetString(NameSpan);
        return DecodeSequence(_nameSequence);
    }

    /// <summary>Decodes the current token's local name as a UTF-16 <see cref="string"/>.</summary>
    public readonly string GetLocalName()
    {
        if (!_hasNameSequence) return LocalNameSpan.IsEmpty ? string.Empty : s_utf8.GetString(LocalNameSpan);
        ReadOnlySequence<byte> local = _nameColonIndex < 0 ? _nameSequence : _nameSequence.Slice(_nameColonIndex + 1);
        return DecodeSequence(local);
    }

    /// <summary>Decodes the current token's prefix as a UTF-16 <see cref="string"/>.</summary>
    public readonly string GetPrefix()
    {
        if (_nameColonIndex < 0) return string.Empty;
        if (!_hasNameSequence) return s_utf8.GetString(PrefixSpan);
        return DecodeSequence(_nameSequence.Slice(0, _nameColonIndex));
    }

    /// <summary>Decodes and normalizes the current token's value as a UTF-16 <see cref="string"/>.</summary>
    public readonly string GetString()
    {
        if (!_valueIsEscaped)
        {
            if (!_hasValueSequence) return _valueSpan.IsEmpty ? string.Empty : s_utf8.GetString(_valueSpan);
            return _valueSequence.IsEmpty ? string.Empty : DecodeSequence(_valueSequence);
        }
        return GetStringEscaped();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private readonly string GetStringEscaped()
    {
        int length = checked((int)RawValueLength);
        byte[]? rented = null;
        StackBuffer512<byte> scratchStorage = default;
        Span<byte> scratch = length <= 512 ? scratchStorage.AsSpan(length)
            : (rented = ArrayPool<byte>.Shared.Rent(length)).AsSpan(0, length);
        try
        {
            int written = CopyNormalizedToScratch(scratch);
            return s_utf8.GetString(scratch[..written]);
        }
        finally
        {
            if (rented is not null)
                ZeroingArrayPool.Return(rented);
            else
                CryptographicOperations.ZeroMemory(scratchStorage.AsSpan(length));
        }
    }

    /// <summary>Copies the normalized UTF-8 value of the current token into <paramref name="destination"/>.</summary>
    public readonly bool TryCopyValueTo(Span<byte> destination, out int bytesWritten)
    {
        if (!_valueIsEscaped)
        {
            long rawLen = RawValueLength;
            if (rawLen > destination.Length) { bytesWritten = 0; return false; }
            if (!_hasValueSequence)
            {
                _valueSpan.CopyTo(destination);
                bytesWritten = _valueSpan.Length;
                return true;
            }
            _valueSequence.CopyTo(destination);
            bytesWritten = (int)rawLen;
            return true;
        }
        if (!_hasValueSequence)
            return TryUnescapeUtf8Core(_valueSpan, _tokenType, destination, _xml11, out bytesWritten);

        return TryCopyEscapedSequenceValueTo(destination, out bytesWritten);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private readonly bool TryCopyEscapedSequenceValueTo(Span<byte> destination, out int bytesWritten)
    {
        int length = checked((int)RawValueLength);
        byte[]? rented = null;
        StackBuffer512<byte> scratchStorage = default;
        Span<byte> scratch = length <= 512 ? scratchStorage.AsSpan(length)
            : (rented = ArrayPool<byte>.Shared.Rent(length)).AsSpan(0, length);
        try
        {
            int written = CopyNormalizedToScratch(scratch);
            if (!scratch[..written].TryCopyTo(destination)) { bytesWritten = 0; return false; }
            bytesWritten = written;
            return true;
        }
        finally
        {
            if (rented is not null)
                ZeroingArrayPool.Return(rented);
            else
                CryptographicOperations.ZeroMemory(scratchStorage.AsSpan(length));
        }
    }

    internal readonly bool TryCopyValueBoundedTo(Span<byte> destination, out int bytesWritten)
    {
        if (!_valueIsEscaped)
        {
            long rawLen = RawValueLength;
            if (rawLen > destination.Length) { bytesWritten = 0; return false; }
            if (!_hasValueSequence)
            {
                _valueSpan.CopyTo(destination);
                bytesWritten = _valueSpan.Length;
                return true;
            }
            _valueSequence.CopyTo(destination);
            bytesWritten = (int)rawLen;
            return true;
        }

        return TryCopyEscapedValueBoundedTo(destination, out bytesWritten);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private readonly bool TryCopyEscapedValueBoundedTo(Span<byte> destination, out int bytesWritten)
    {
        const int ChunkSize = 512;
        StackBuffer512<byte> rawChunkStorage = default;
        StackBuffer512<byte> outChunkStorage = default;
        Span<byte> rawChunk = rawChunkStorage.AsSpan(ChunkSize);
        Span<byte> outChunk = outChunkStorage.AsSpan(ChunkSize);
        ReadOnlySpan<byte> remainingSpan = _hasValueSequence ? default : _valueSpan;
        SequenceReader<byte> cursor = _hasValueSequence ? new SequenceReader<byte>(_valueSequence) : default;
        int totalWritten = 0;

        try
        {
            while (true)
            {
                long remaining = _hasValueSequence ? cursor.Remaining : remainingSpan.Length;
                if (remaining == 0)
                {
                    bytesWritten = totalWritten;
                    return true;
                }

                int count = (int)Math.Min(remaining, ChunkSize);
                scoped ReadOnlySpan<byte> raw;
                if (_hasValueSequence && cursor.UnreadSpan.Length < count)
                {
                    if (!cursor.TryCopyTo(rawChunk[..count]))
                        ThrowHelper.ThrowFormatException("Invalid XML value.");
                    raw = rawChunk[..count];
                }
                else
                {
                    raw = (_hasValueSequence ? cursor.UnreadSpan : remainingSpan)[..count];
                }

                if (count < remaining)
                {
                    if (raw[^1] == (byte)'\r')
                    {
                        count--;
                    }
                    else if (raw[^1] >= 0x80)
                    {
                        int start = count - 1;
                        while (start > 0 && (raw[start] & 0xC0) == 0x80) start--;
                        count = start;
                        if (_xml11 && count > 0 && raw[count - 1] == (byte)'\r')
                            count--;
                    }
                    else if (_tokenType is XmlTokenType.Text or XmlTokenType.Attribute)
                    {
                        int marker = raw.LastIndexOfAny((byte)'&', (byte)';');
                        if (marker >= 0 && raw[marker] == (byte)'&')
                            count = marker;
                    }

                    if (count == 0)
                    {
                        // Handle a single long leading-zero numeric character reference spanning past ChunkSize in O(1) space.
                        if ((_tokenType is XmlTokenType.Text or XmlTokenType.Attribute)
                            && raw[0] == (byte)'&'
                            && Utf8XmlPrimitives.TryDecodeLeadingCharacterReference(
                                remainingSpan, ref cursor, _hasValueSequence, _xml11, out int scalar, out int spanConsumed))
                        {
                            if (!_hasValueSequence)
                                remainingSpan = remainingSpan[spanConsumed..];
                            int runeBytes = new Rune(scalar).EncodeToUtf8(outChunk);
                            if (runeBytes > destination.Length - totalWritten)
                            {
                                bytesWritten = 0;
                                return false;
                            }
                            outChunk[..runeBytes].CopyTo(destination[totalWritten..]);
                            totalWritten += runeBytes;
                            continue;
                        }

                        ThrowHelper.ThrowFormatException("Invalid XML value.");
                    }
                    raw = raw[..count];
                }

                if (_hasValueSequence) cursor.Advance(count);
                else remainingSpan = remainingSpan[count..];

                int chunkWritten = UnescapeToUtf8(raw, _tokenType, outChunk, _xml11);
                if (chunkWritten > destination.Length - totalWritten)
                {
                    bytesWritten = 0;
                    return false;
                }
                outChunk[..chunkWritten].CopyTo(destination[totalWritten..]);
                totalWritten += chunkWritten;
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(rawChunk);
            CryptographicOperations.ZeroMemory(outChunk);
        }
    }

    /// <summary>
    /// Unescapes and normalizes a raw UTF-8 XML value span for <paramref name="tokenType"/> into
    /// <paramref name="destination"/> without allocating when <paramref name="destination"/> is at least
    /// as large as <paramref name="rawUtf8"/> and does not forward-overlap <paramref name="rawUtf8"/>.
    /// </summary>
    /// <remarks>
    /// Expands predefined XML entities (<c>&amp;lt;</c>, <c>&amp;gt;</c>, <c>&amp;amp;</c>, <c>&amp;quot;</c>,
    /// <c>&amp;apos;</c>) and numeric character references for <see cref="XmlTokenType.Text"/> and
    /// <see cref="XmlTokenType.Attribute"/>, normalizes CR/CRLF line endings, and normalizes attribute whitespace
    /// per XML 1.0 §3.3.3. Returns <see langword="false"/> without modifying <paramref name="destination"/> if
    /// <paramref name="destination"/> is too small.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="tokenType"/> is not a value-bearing XML token type.</exception>
    /// <exception cref="FormatException"><paramref name="rawUtf8"/> contains an unterminated, unrecognized, or illegal XML 1.0 entity or character reference.</exception>
    public static bool TryUnescapeUtf8(
        ReadOnlySpan<byte> rawUtf8,
        XmlTokenType tokenType,
        Span<byte> destination,
        out int bytesWritten) =>
        TryUnescapeUtf8Core(rawUtf8, tokenType, destination, xml11: false, out bytesWritten);

    /// <summary>
    /// Unescapes and normalizes a raw UTF-8 XML value span for <paramref name="tokenType"/> under
    /// <paramref name="xmlVersion"/> into <paramref name="destination"/> without allocating when
    /// <paramref name="destination"/> is at least as large as <paramref name="rawUtf8"/> and does
    /// not forward-overlap <paramref name="rawUtf8"/>.
    /// </summary>
    /// <remarks>
    /// Expands predefined XML entities (<c>&amp;lt;</c>, <c>&amp;gt;</c>, <c>&amp;amp;</c>, <c>&amp;quot;</c>,
    /// <c>&amp;apos;</c>) and numeric character references for <see cref="XmlTokenType.Text"/> and
    /// <see cref="XmlTokenType.Attribute"/> (permitting XML 1.1 <c>RestrictedChar</c> character references
    /// such as <c>&amp;#x1;</c>–<c>&amp;#x1F;</c> when <paramref name="xmlVersion"/> is <see cref="XmlVersion.Xml11"/>,
    /// while still rejecting <c>&amp;#x0;</c>, surrogates, and <c>U+FFFE</c>/<c>U+FFFF</c>), normalizes
    /// line endings (CR/CRLF for XML 1.0; additionally CR+NEL, NEL, and LS for XML 1.1), and normalizes
    /// attribute whitespace. Returns <see langword="false"/> without modifying <paramref name="destination"/>
    /// if <paramref name="destination"/> is too small.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="tokenType"/> is not a value-bearing XML token type or <paramref name="xmlVersion"/> is not a defined <see cref="XmlVersion"/> value.</exception>
    /// <exception cref="FormatException"><paramref name="rawUtf8"/> contains an unterminated, unrecognized, or illegal entity or character reference for <paramref name="xmlVersion"/>.</exception>
    public static bool TryUnescapeUtf8(
        ReadOnlySpan<byte> rawUtf8,
        XmlTokenType tokenType,
        XmlVersion xmlVersion,
        Span<byte> destination,
        out int bytesWritten)
    {
        bool xml11 = xmlVersion switch
        {
            XmlVersion.Xml10 => false,
            XmlVersion.Xml11 => true,
            _ => throw new ArgumentOutOfRangeException(nameof(xmlVersion)),
        };
        return TryUnescapeUtf8Core(rawUtf8, tokenType, destination, xml11, out bytesWritten);
    }

    private static readonly SearchValues<byte> s_attrUnescapeTriggers10 = SearchValues.Create([(byte)'&', (byte)'\t', (byte)'\r', (byte)'\n']);
    private static readonly SearchValues<byte> s_attrUnescapeTriggers11 = SearchValues.Create([(byte)'&', (byte)'\t', (byte)'\r', (byte)'\n', 0xC2, 0xE2]);
    private static readonly SearchValues<byte> s_textUnescapeTriggers11 = SearchValues.Create([(byte)'&', (byte)'\r', 0xC2, 0xE2]);

    /// <summary>
    /// Unescapes and normalizes a raw UTF-8 XML value span for <paramref name="tokenType"/> under
    /// <paramref name="xmlVersion"/> and decodes the result as a UTF-16 <see cref="string"/>.
    /// </summary>
    /// <remarks>
    /// Uses a vectorized fast path when no escape or line-normalization bytes are present,
    /// a stack-allocated scratch buffer for small values (&lt;= 512 bytes), and a pooled buffer
    /// scrubbed with <see cref="CryptographicOperations.ZeroMemory"/> on exit for larger values.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="tokenType"/> is not a value-bearing XML token type or <paramref name="xmlVersion"/> is not a defined <see cref="XmlVersion"/> value.</exception>
    /// <exception cref="FormatException"><paramref name="rawUtf8"/> contains an unterminated, unrecognized, or illegal entity or character reference for <paramref name="xmlVersion"/>.</exception>
    /// <exception cref="DecoderFallbackException"><paramref name="rawUtf8"/> contains invalid UTF-8 byte sequences.</exception>
    public static string UnescapeToString(
        ReadOnlySpan<byte> rawUtf8,
        XmlTokenType tokenType,
        XmlVersion xmlVersion = XmlVersion.Xml10)
    {
        bool xml11 = xmlVersion switch
        {
            XmlVersion.Xml10 => false,
            XmlVersion.Xml11 => true,
            _ => throw new ArgumentOutOfRangeException(nameof(xmlVersion)),
        };
        if (tokenType is not (XmlTokenType.Text or XmlTokenType.Attribute or XmlTokenType.Whitespace
            or XmlTokenType.Comment or XmlTokenType.CData or XmlTokenType.ProcessingInstruction or XmlTokenType.XmlDeclaration))
        {
            ThrowHelper.ThrowArgumentOutOfRangeException(nameof(tokenType));
        }

        if (rawUtf8.IsEmpty)
            return string.Empty;

        if (tokenType == XmlTokenType.Attribute)
        {
            SearchValues<byte> triggers = xml11 ? s_attrUnescapeTriggers11 : s_attrUnescapeTriggers10;
            if (rawUtf8.IndexOfAny(triggers) < 0)
                return s_utf8.GetString(rawUtf8);
        }
        else if (tokenType == XmlTokenType.Text)
        {
            bool needsUnescape = xml11
                ? rawUtf8.IndexOfAny(s_textUnescapeTriggers11) >= 0
                : rawUtf8.IndexOfAny((byte)'&', (byte)'\r') >= 0;
            if (!needsUnescape)
                return s_utf8.GetString(rawUtf8);
        }

        int length = rawUtf8.Length;
        byte[]? rented = null;
        StackBuffer512<byte> scratchStorage = default;
        Span<byte> scratch = length <= 512
            ? scratchStorage.AsSpan(length)
            : (rented = ArrayPool<byte>.Shared.Rent(length)).AsSpan(0, length);
        try
        {
            int written = UnescapeToUtf8(rawUtf8, tokenType, scratch, xml11);
            return written == 0 ? string.Empty : s_utf8.GetString(scratch[..written]);
        }
        finally
        {
            if (rented is not null)
                XmlZeroingArrayPool.Return(rented);
            else
                CryptographicOperations.ZeroMemory(scratchStorage.AsSpan(length));
        }
    }

    private static bool TryUnescapeUtf8Core(
        ReadOnlySpan<byte> rawUtf8,
        XmlTokenType tokenType,
        Span<byte> destination,
        bool xml11,
        out int bytesWritten)
    {
        if (tokenType is not (XmlTokenType.Text or XmlTokenType.Attribute or XmlTokenType.Whitespace
            or XmlTokenType.Comment or XmlTokenType.CData or XmlTokenType.ProcessingInstruction or XmlTokenType.XmlDeclaration))
        {
            ThrowHelper.ThrowArgumentOutOfRangeException(nameof(tokenType));
        }

        if (rawUtf8.IsEmpty)
        {
            bytesWritten = 0;
            return true;
        }

        // XML entity expansion and CR/whitespace normalization never increase UTF-8 byte length.
        // Direct in-place (offset == 0) and backward-overlapping (offset < 0) writes are safe because
        // dst <= i at every step; forward-overlapping spans (offset > 0) use the buffered path below.
        if (destination.Length >= rawUtf8.Length &&
            (!rawUtf8.Overlaps(destination, out int overlapOffset) || overlapOffset <= 0))
        {
            bytesWritten = UnescapeToUtf8(rawUtf8, tokenType, destination, xml11);
            return true;
        }

        if (rawUtf8.Length <= 512)
            return TryUnescapeUtf8BufferedSmall(rawUtf8, tokenType, destination, xml11, out bytesWritten);

        byte[] rentedOut = ArrayPool<byte>.Shared.Rent(rawUtf8.Length);
        try
        {
            int written = UnescapeToUtf8(rawUtf8, tokenType, rentedOut, xml11);
            if (written > destination.Length)
            {
                bytesWritten = 0;
                return false;
            }
            rentedOut.AsSpan(0, written).CopyTo(destination);
            bytesWritten = written;
            return true;
        }
        finally
        {
            ZeroingArrayPool.Return(rentedOut);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool TryUnescapeUtf8BufferedSmall(
        ReadOnlySpan<byte> rawUtf8,
        XmlTokenType tokenType,
        Span<byte> destination,
        bool xml11,
        out int bytesWritten)
    {
        StackBuffer512<byte> tmpStorage = default;
        Span<byte> tmp = tmpStorage.AsSpan(rawUtf8.Length);
        int written = UnescapeToUtf8(rawUtf8, tokenType, tmp, xml11);
        if (written > destination.Length)
        {
            bytesWritten = 0;
            return false;
        }
        tmp[..written].CopyTo(destination);
        bytesWritten = written;
        return true;
    }

    public readonly bool TryGetInt32(out int value)
    {
        if (!_valueIsEscaped && !_hasValueSequence)
        {
            ReadOnlySpan<byte> span = Utf8XmlPrimitives.TrimXmlSpace(_valueSpan);
            if (!span.IsEmpty)
                return Utf8Parser.TryParse(span, out value, out int consumed) && consumed == span.Length;
            value = 0;
            return false;
        }
        return TryGetInt32Slow(out value);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private readonly bool TryGetInt32Slow(out int value)
    {
        StackBuffer128<byte> scratchStorage = default;
        Span<byte> scratch = scratchStorage.AsSpan();
        int scratchWritten = 0;
        try
        {
            if (!TryGetTrimmedEscapedOrSegmentedScalarUtf8(scratch, out ReadOnlySpan<byte> span, out scratchWritten)) { value = 0; return false; }
            return Utf8Parser.TryParse(span, out value, out int consumed) && consumed == span.Length;
        }
        finally
        {
            if (scratchWritten > 0)
                CryptographicOperations.ZeroMemory(scratch[..scratchWritten]);
        }
    }

    public readonly int GetInt32()
    {
        if (!TryGetInt32(out int value)) ThrowHelper.ThrowFormatException("The XML token value is not a valid Int32.");
        return value;
    }

    public readonly bool TryGetInt64(out long value)
    {
        if (!_valueIsEscaped && !_hasValueSequence)
        {
            ReadOnlySpan<byte> span = Utf8XmlPrimitives.TrimXmlSpace(_valueSpan);
            if (!span.IsEmpty)
                return Utf8Parser.TryParse(span, out value, out int consumed) && consumed == span.Length;
            value = 0;
            return false;
        }
        return TryGetInt64Slow(out value);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private readonly bool TryGetInt64Slow(out long value)
    {
        StackBuffer128<byte> scratchStorage = default;
        Span<byte> scratch = scratchStorage.AsSpan();
        int scratchWritten = 0;
        try
        {
            if (!TryGetTrimmedEscapedOrSegmentedScalarUtf8(scratch, out ReadOnlySpan<byte> span, out scratchWritten)) { value = 0; return false; }
            return Utf8Parser.TryParse(span, out value, out int consumed) && consumed == span.Length;
        }
        finally
        {
            if (scratchWritten > 0)
                CryptographicOperations.ZeroMemory(scratch[..scratchWritten]);
        }
    }

    public readonly long GetInt64()
    {
        if (!TryGetInt64(out long value)) ThrowHelper.ThrowFormatException("The XML token value is not a valid Int64.");
        return value;
    }

    public readonly bool TryGetBoolean(out bool value)
    {
        if (!_valueIsEscaped && !_hasValueSequence)
        {
            ReadOnlySpan<byte> span = Utf8XmlPrimitives.TrimXmlSpace(_valueSpan);
            if (!span.IsEmpty)
                return XmlScalar.TryParseBoolean(span, out value);
            value = false;
            return false;
        }
        return TryGetBooleanSlow(out value);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private readonly bool TryGetBooleanSlow(out bool value)
    {
        StackBuffer64<byte> scratchStorage = default;
        Span<byte> scratch = scratchStorage.AsSpan();
        int scratchWritten = 0;
        try
        {
            if (!TryGetTrimmedEscapedOrSegmentedScalarUtf8(scratch, out ReadOnlySpan<byte> span, out scratchWritten)) { value = false; return false; }
            return XmlScalar.TryParseBoolean(span, out value);
        }
        finally
        {
            if (scratchWritten > 0)
                CryptographicOperations.ZeroMemory(scratch[..scratchWritten]);
        }
    }

    public readonly bool GetBoolean()
    {
        if (!TryGetBoolean(out bool value)) ThrowHelper.ThrowFormatException("The XML token value is not a valid XML Schema Boolean.");
        return value;
    }

    public readonly bool TryGetDouble(out double value)
    {
        if (!_valueIsEscaped && !_hasValueSequence)
        {
            ReadOnlySpan<byte> span = Utf8XmlPrimitives.TrimXmlSpace(_valueSpan);
            if (!span.IsEmpty)
                return XmlScalar.TryParseDouble(span, out value);
            value = 0;
            return false;
        }
        return TryGetDoubleSlow(out value);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private readonly bool TryGetDoubleSlow(out double value)
    {
        StackBuffer128<byte> scratchStorage = default;
        Span<byte> scratch = scratchStorage.AsSpan();
        int scratchWritten = 0;
        try
        {
            if (!TryGetTrimmedEscapedOrSegmentedScalarUtf8(scratch, out ReadOnlySpan<byte> span, out scratchWritten)) { value = 0; return false; }
            return XmlScalar.TryParseDouble(span, out value);
        }
        finally
        {
            if (scratchWritten > 0)
                CryptographicOperations.ZeroMemory(scratch[..scratchWritten]);
        }
    }

    public readonly double GetDouble()
    {
        if (!TryGetDouble(out double value)) ThrowHelper.ThrowFormatException("The XML token value is not a valid XML Schema Double.");
        return value;
    }

    public readonly bool TryGetDecimal(out decimal value)
    {
        if (!_valueIsEscaped && !_hasValueSequence)
        {
            ReadOnlySpan<byte> span = Utf8XmlPrimitives.TrimXmlSpace(_valueSpan);
            if (!span.IsEmpty)
                return XmlScalar.TryParseDecimal(span, out value);
            value = 0;
            return false;
        }
        return TryGetDecimalSlow(out value);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private readonly bool TryGetDecimalSlow(out decimal value)
    {
        StackBuffer128<byte> scratchStorage = default;
        Span<byte> scratch = scratchStorage.AsSpan();
        int scratchWritten = 0;
        try
        {
            if (!TryGetTrimmedEscapedOrSegmentedScalarUtf8(scratch, out ReadOnlySpan<byte> span, out scratchWritten)) { value = 0; return false; }
            return XmlScalar.TryParseDecimal(span, out value);
        }
        finally
        {
            if (scratchWritten > 0)
                CryptographicOperations.ZeroMemory(scratch[..scratchWritten]);
        }
    }

    public readonly decimal GetDecimal()
    {
        if (!TryGetDecimal(out decimal value)) ThrowHelper.ThrowFormatException("The XML token value is not a valid Decimal.");
        return value;
    }

    public readonly bool TryGetGuid(out Guid value)
    {
        if (!_valueIsEscaped && !_hasValueSequence)
        {
            ReadOnlySpan<byte> span = Utf8XmlPrimitives.TrimXmlSpace(_valueSpan);
            if (!span.IsEmpty)
                return Utf8Parser.TryParse(span, out value, out int consumed) && consumed == span.Length;
            value = default;
            return false;
        }
        return TryGetGuidSlow(out value);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private readonly bool TryGetGuidSlow(out Guid value)
    {
        StackBuffer128<byte> scratchStorage = default;
        Span<byte> scratch = scratchStorage.AsSpan();
        int scratchWritten = 0;
        try
        {
            if (!TryGetTrimmedEscapedOrSegmentedScalarUtf8(scratch, out ReadOnlySpan<byte> span, out scratchWritten)) { value = default; return false; }
            return Utf8Parser.TryParse(span, out value, out int consumed) && consumed == span.Length;
        }
        finally
        {
            if (scratchWritten > 0)
                CryptographicOperations.ZeroMemory(scratch[..scratchWritten]);
        }
    }

    public readonly Guid GetGuid()
    {
        if (!TryGetGuid(out Guid value)) ThrowHelper.ThrowFormatException("The XML token value is not a valid Guid.");
        return value;
    }

    public readonly bool TryGetDateTime(out DateTime value) => TryGetCalendar(false, out value, out _);

    public readonly DateTime GetDateTime()
    {
        if (!TryGetDateTime(out DateTime value)) ThrowHelper.ThrowFormatException("The XML token value is not a valid DateTime.");
        return value;
    }

    public readonly bool TryGetDateTimeOffset(out DateTimeOffset value) => TryGetCalendar(true, out _, out value);

    public readonly DateTimeOffset GetDateTimeOffset()
    {
        if (!TryGetDateTimeOffset(out DateTimeOffset value)) ThrowHelper.ThrowFormatException("The XML token value is not a valid DateTimeOffset.");
        return value;
    }

    public readonly bool TryGetTimeSpan(out TimeSpan value)
    {
        if (!_valueIsEscaped && !_hasValueSequence)
        {
            ReadOnlySpan<byte> raw = TrimUnicodeWhitespace(Utf8XmlPrimitives.TrimXmlSpace(_valueSpan));
            return ScalarDuration.TryParseUtf8(raw, out value);
        }
        return TryGetTimeSpanSlow(out value);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private readonly bool TryGetTimeSpanSlow(out TimeSpan value)
    {
        long length = RawValueLength;
        if (length > int.MaxValue) { value = default; return false; }
        int rawLen = (int)length;
        byte[]? rented = null;
        StackBuffer128<byte> scratchStorage = default;
        Span<byte> scratch = rawLen <= 128 ? scratchStorage.AsSpan(rawLen) :
            (rented = ArrayPool<byte>.Shared.Rent(rawLen)).AsSpan(0, rawLen);
        try
        {
            int written = CopyNormalizedToScratch(scratch);
            ReadOnlySpan<byte> raw = TrimUnicodeWhitespace(Utf8XmlPrimitives.TrimXmlSpace(scratch[..written]));
            return ScalarDuration.TryParseUtf8(raw, out value);
        }
        finally
        {
            if (rented is not null)
                ZeroingArrayPool.Return(rented);
            else
                CryptographicOperations.ZeroMemory(scratchStorage.AsSpan(rawLen));
        }
    }

    public readonly TimeSpan GetTimeSpan()
    {
        if (!TryGetTimeSpan(out TimeSpan value)) ThrowHelper.ThrowFormatException("The XML token value is not a valid XML Schema Duration.");
        return value;
    }

    /// <summary>
    /// Skips the children of the current <see cref="XmlTokenType.StartElement"/> (or current attribute's enclosing element)
    /// until positioned on its matching <see cref="XmlTokenType.EndElement"/>.
    /// Returns <see langword="false"/> and rolls back reader state if more streaming bytes are required.
    /// </summary>
    public bool TrySkip()
    {
        if (_tokenType is not (XmlTokenType.StartElement or XmlTokenType.Attribute))
            return true;
        Utf8XmlReader snapshot = this;
        Utf8XmlReaderState.InlineNameStack savedElements = _elementStack.CloneIfOverflow();
        Utf8XmlReaderState.AttributeNames savedAttrs = _attributeNames.CloneIfOverflow();
        int targetDepth = _depth - 1;
        while (true)
        {
            if (!Read())
            {
                this = snapshot;
                _elementStack = savedElements;
                _attributeNames = savedAttrs;
                return false;
            }
            if (_tokenType == XmlTokenType.EndElement && _depth == targetDepth)
                return true;
        }
    }

    private readonly bool TryGetCalendar(bool withOffset, out DateTime date, out DateTimeOffset offset)
    {
        if (!_valueIsEscaped && !_hasValueSequence)
        {
            date = default;
            offset = default;
            // The existing DateTime profile mirrors string.Trim(), including
            // non-ASCII whitespace. Keep the ordinary numeric path byte-only.
            ReadOnlySpan<byte> raw = TrimUnicodeWhitespace(Utf8XmlPrimitives.TrimXmlSpace(_valueSpan));
            return withOffset ? ScalarCalendar.TryParseDateTimeOffsetUtf8(raw, out offset)
                              : ScalarCalendar.TryParseDateTimeUtf8(raw, out date);
        }
        return TryGetCalendarSlow(withOffset, out date, out offset);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private readonly bool TryGetCalendarSlow(bool withOffset, out DateTime date, out DateTimeOffset offset)
    {
        date = default;
        offset = default;
        long length = RawValueLength;
        if (length > int.MaxValue) return false;
        int rawLen = (int)length;
        byte[]? rented = null;
        StackBuffer128<byte> scratchStorage = default;
        Span<byte> scratch = rawLen <= 128 ? scratchStorage.AsSpan(rawLen) :
            (rented = ArrayPool<byte>.Shared.Rent(rawLen)).AsSpan(0, rawLen);
        try
        {
            int written = CopyNormalizedToScratch(scratch);
            ReadOnlySpan<byte> raw = TrimUnicodeWhitespace(Utf8XmlPrimitives.TrimXmlSpace(scratch[..written]));
            return withOffset ? ScalarCalendar.TryParseDateTimeOffsetUtf8(raw, out offset)
                              : ScalarCalendar.TryParseDateTimeUtf8(raw, out date);
        }
        finally
        {
            if (rented is not null)
                ZeroingArrayPool.Return(rented);
            else
                CryptographicOperations.ZeroMemory(scratchStorage.AsSpan(rawLen));
        }
    }

    private static ReadOnlySpan<byte> TrimUnicodeWhitespace(ReadOnlySpan<byte> raw)
    {
        if (!raw.IsEmpty && (raw[0] >= 128 || raw[^1] >= 128 || raw[0] is 0x0B or 0x0C || raw[^1] is 0x0B or 0x0C))
        {
            while (Rune.DecodeFromUtf8(raw, out Rune first, out int size) == OperationStatus.Done && Rune.IsWhiteSpace(first))
                raw = raw[size..];
            while (Rune.DecodeLastFromUtf8(raw, out Rune last, out int width) == OperationStatus.Done && Rune.IsWhiteSpace(last))
                raw = raw[..^width];
        }
        return raw;
    }

    private readonly bool TryGetTrimmedEscapedOrSegmentedScalarUtf8(Span<byte> scratch, out ReadOnlySpan<byte> trimmed, out int scratchWritten)
    {
        long rawLen = RawValueLength;
        if (rawLen <= scratch.Length)
        {
            int rawCount = (int)rawLen;
            scratchWritten = rawCount;
            int written = CopyNormalizedToScratch(scratch);
            trimmed = Utf8XmlPrimitives.TrimXmlSpace(scratch[..written]);
            return !trimmed.IsEmpty;
        }
        return TryGetTrimmedOversizedScalarUtf8(scratch, out trimmed, out scratchWritten);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private readonly bool TryGetTrimmedOversizedScalarUtf8(Span<byte> scratch, out ReadOnlySpan<byte> trimmed, out int scratchWritten)
    {
        // Trim oversized scalars before copying back to the caller's stack buffer.
        scratchWritten = 0;
        long totalLen = RawValueLength;
        if (totalLen > int.MaxValue) { trimmed = default; return false; }
        int length = (int)totalLen;
        byte[]? rented = null;
        StackBuffer512<byte> bufferStorage = default;
        Span<byte> buffer = length <= 512 ? bufferStorage.AsSpan(length)
            : (rented = ArrayPool<byte>.Shared.Rent(length)).AsSpan(0, length);
        try
        {
            int copied = CopyNormalizedToScratch(buffer);
            ReadOnlySpan<byte> slice = Utf8XmlPrimitives.TrimXmlSpace(buffer[..copied]);
            if (slice.IsEmpty || !slice.TryCopyTo(scratch)) { trimmed = default; return false; }
            scratchWritten = slice.Length;
            trimmed = scratch[..slice.Length];
            return true;
        }
        finally
        {
            if (rented is not null)
                ZeroingArrayPool.Return(rented);
            else
                CryptographicOperations.ZeroMemory(bufferStorage.AsSpan(length));
        }
    }

    private readonly long RawValueLength => _hasValueSequence ? _valueSequence.Length : _valueSpan.Length;

    // Called only for escaped or segmented values with private, raw-sized scratch.
    // Entity expansion and line normalization consume the source before writing
    // and never grow it. A copied sequence can therefore be normalized in place.
    private readonly int CopyNormalizedToScratch(scoped Span<byte> scratch)
    {
        if (!_hasValueSequence)
            return UnescapeToUtf8(_valueSpan, _tokenType, scratch, _xml11);

        _valueSequence.CopyTo(scratch);
        int length = (int)_valueSequence.Length;
        return _valueIsEscaped ? UnescapeToUtf8(scratch[..length], _tokenType, scratch, _xml11) : length;
    }

    private static string DecodeSequence(ReadOnlySequence<byte> seq) =>
        seq.IsSingleSegment ? s_utf8.GetString(seq.FirstSpan) : s_utf8.GetString(in seq);

    internal static int UnescapeToUtf8(ReadOnlySpan<byte> raw, XmlTokenType tokenType, Span<byte> destination, bool xml11 = false) =>
        Utf8XmlPrimitives.UnescapeToUtf8(
            raw,
            expandEntities: tokenType is XmlTokenType.Text or XmlTokenType.Attribute,
            isAttribute: tokenType == XmlTokenType.Attribute,
            destination,
            xml11);
}
