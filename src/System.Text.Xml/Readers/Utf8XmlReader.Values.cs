using System.Buffers;
using System.Buffers.Text;
using System.Globalization;

namespace System.Text.Xml;

public ref partial struct Utf8XmlReader
{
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
        // Unescape into stack buffer when small, pooled buffer otherwise.
        long rawLen = _hasValueSequence ? _valueSequence.Length : _valueSpan.Length;
        if (rawLen <= 512)
        {
            ReadOnlySpan<byte> raw = _hasValueSequence
                ? CopySequenceToSpan(_valueSequence, stackalloc byte[(int)rawLen])
                : _valueSpan;
            Span<byte> unescaped = stackalloc byte[(int)rawLen];
            int written = UnescapeToUtf8(raw, _tokenType, unescaped);
            return unescaped[..written].SequenceEqual(utf8Text);
        }
        int len = checked((int)rawLen);
        byte[]? rentedRaw = _hasValueSequence ? ArrayPool<byte>.Shared.Rent(len) : null;
        byte[] rentedOut = ArrayPool<byte>.Shared.Rent(len);
        try
        {
            ReadOnlySpan<byte> raw = rentedRaw is not null
                ? CopySequenceToSpan(_valueSequence, rentedRaw.AsSpan(0, len))
                : _valueSpan;
            int written = UnescapeToUtf8(raw, _tokenType, rentedOut);
            return rentedOut.AsSpan(0, written).SequenceEqual(utf8Text);
        }
        finally
        {
            if (rentedRaw is not null) ArrayPool<byte>.Shared.Return(rentedRaw);
            ArrayPool<byte>.Shared.Return(rentedOut);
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
        long rawLen = _hasValueSequence ? _valueSequence.Length : _valueSpan.Length;
        if (rawLen == 0) return string.Empty;
        if (rawLen <= 512)
        {
            ReadOnlySpan<byte> raw = _hasValueSequence
                ? CopySequenceToSpan(_valueSequence, stackalloc byte[(int)rawLen])
                : _valueSpan;
            Span<byte> unescaped = stackalloc byte[(int)rawLen];
            int written = UnescapeToUtf8(raw, _tokenType, unescaped);
            return written == 0 ? string.Empty : s_utf8.GetString(unescaped[..written]);
        }
        int len = checked((int)rawLen);
        byte[]? rentedRaw = _hasValueSequence ? ArrayPool<byte>.Shared.Rent(len) : null;
        byte[] rentedOut = ArrayPool<byte>.Shared.Rent(len);
        try
        {
            ReadOnlySpan<byte> raw = rentedRaw is not null
                ? CopySequenceToSpan(_valueSequence, rentedRaw.AsSpan(0, len))
                : _valueSpan;
            int written = UnescapeToUtf8(raw, _tokenType, rentedOut);
            return written == 0 ? string.Empty : s_utf8.GetString(unescapedSpan(rentedOut, written));
        }
        finally
        {
            if (rentedRaw is not null) ArrayPool<byte>.Shared.Return(rentedRaw);
            ArrayPool<byte>.Shared.Return(rentedOut);
        }

        static ReadOnlySpan<byte> unescapedSpan(byte[] buffer, int count) => buffer.AsSpan(0, count);
    }

    /// <summary>Copies the normalized UTF-8 value of the current token into <paramref name="destination"/>.</summary>
    public readonly bool TryCopyValueTo(Span<byte> destination, out int bytesWritten)
    {
        if (!_valueIsEscaped)
        {
            long rawLen = _hasValueSequence ? _valueSequence.Length : _valueSpan.Length;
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
        long len = _hasValueSequence ? _valueSequence.Length : _valueSpan.Length;
        if (len <= 512)
        {
            ReadOnlySpan<byte> raw = _hasValueSequence
                ? CopySequenceToSpan(_valueSequence, stackalloc byte[(int)len])
                : _valueSpan;
            Span<byte> tmp = stackalloc byte[(int)len];
            int written = UnescapeToUtf8(raw, _tokenType, tmp);
            if (written > destination.Length) { bytesWritten = 0; return false; }
            tmp[..written].CopyTo(destination);
            bytesWritten = written;
            return true;
        }
        int ilen = checked((int)len);
        byte[]? rentedRaw = _hasValueSequence ? ArrayPool<byte>.Shared.Rent(ilen) : null;
        byte[] rentedOut = ArrayPool<byte>.Shared.Rent(ilen);
        try
        {
            ReadOnlySpan<byte> raw = rentedRaw is not null
                ? CopySequenceToSpan(_valueSequence, rentedRaw.AsSpan(0, ilen))
                : _valueSpan;
            int written = UnescapeToUtf8(raw, _tokenType, rentedOut);
            if (written > destination.Length) { bytesWritten = 0; return false; }
            rentedOut.AsSpan(0, written).CopyTo(destination);
            bytesWritten = written;
            return true;
        }
        finally
        {
            if (rentedRaw is not null) ArrayPool<byte>.Shared.Return(rentedRaw);
            ArrayPool<byte>.Shared.Return(rentedOut);
        }
    }

    public readonly bool TryGetInt32(out int value)
    {
        Span<byte> scratch = stackalloc byte[128];
        if (!TryGetTrimmedScalarUtf8(scratch, out ReadOnlySpan<byte> span)) { value = 0; return false; }
        return Utf8Parser.TryParse(span, out value, out int consumed) && consumed == span.Length;
    }

    public readonly int GetInt32()
    {
        if (!TryGetInt32(out int value)) ThrowHelper.ThrowFormatException("The XML token value is not a valid Int32.");
        return value;
    }

    public readonly bool TryGetInt64(out long value)
    {
        Span<byte> scratch = stackalloc byte[128];
        if (!TryGetTrimmedScalarUtf8(scratch, out ReadOnlySpan<byte> span)) { value = 0; return false; }
        return Utf8Parser.TryParse(span, out value, out int consumed) && consumed == span.Length;
    }

    public readonly long GetInt64()
    {
        if (!TryGetInt64(out long value)) ThrowHelper.ThrowFormatException("The XML token value is not a valid Int64.");
        return value;
    }

    public readonly bool TryGetBoolean(out bool value)
    {
        Span<byte> scratch = stackalloc byte[64];
        if (!TryGetTrimmedScalarUtf8(scratch, out ReadOnlySpan<byte> span)) { value = false; return false; }
        if (span.SequenceEqual("true"u8) || span.SequenceEqual("1"u8)) { value = true; return true; }
        if (span.SequenceEqual("false"u8) || span.SequenceEqual("0"u8)) { value = false; return true; }
        value = false;
        return false;
    }

    public readonly bool GetBoolean()
    {
        if (!TryGetBoolean(out bool value)) ThrowHelper.ThrowFormatException("The XML token value is not a valid XML Schema Boolean.");
        return value;
    }

    public readonly bool TryGetDouble(out double value)
    {
        Span<byte> scratch = stackalloc byte[128];
        if (!TryGetTrimmedScalarUtf8(scratch, out ReadOnlySpan<byte> span)) { value = 0; return false; }
        if (span.SequenceEqual("INF"u8) || span.SequenceEqual("+INF"u8)) { value = double.PositiveInfinity; return true; }
        if (span.SequenceEqual("-INF"u8)) { value = double.NegativeInfinity; return true; }
        if (span.SequenceEqual("NaN"u8)) { value = double.NaN; return true; }
        // Reject non-XSD case-insensitive "infinity"/"inf"/"nan" accepted by Utf8Parser.
        if (span[0] is (byte)'I' or (byte)'i' or (byte)'N' or (byte)'n' ||
            (span.Length > 1 && span[0] is (byte)'+' or (byte)'-' && span[1] is (byte)'I' or (byte)'i' or (byte)'N' or (byte)'n'))
        {
            value = 0;
            return false;
        }
        return Utf8Parser.TryParse(span, out value, out int consumed) && consumed == span.Length;
    }

    public readonly double GetDouble()
    {
        if (!TryGetDouble(out double value)) ThrowHelper.ThrowFormatException("The XML token value is not a valid XML Schema Double.");
        return value;
    }

    public readonly bool TryGetDecimal(out decimal value)
    {
        Span<byte> scratch = stackalloc byte[128];
        if (!TryGetTrimmedScalarUtf8(scratch, out ReadOnlySpan<byte> span)) { value = 0; return false; }
        // XSD xs:decimal forbids scientific notation ('e'/'E').
        if (span.IndexOfAny((byte)'e', (byte)'E') >= 0) { value = 0; return false; }
        return Utf8Parser.TryParse(span, out value, out int consumed) && consumed == span.Length;
    }

    public readonly decimal GetDecimal()
    {
        if (!TryGetDecimal(out decimal value)) ThrowHelper.ThrowFormatException("The XML token value is not a valid Decimal.");
        return value;
    }

    public readonly bool TryGetGuid(out Guid value)
    {
        Span<byte> scratch = stackalloc byte[128];
        if (!TryGetTrimmedScalarUtf8(scratch, out ReadOnlySpan<byte> span)) { value = default; return false; }
        return Utf8Parser.TryParse(span, out value, out int consumed) && consumed == span.Length;
    }

    public readonly Guid GetGuid()
    {
        if (!TryGetGuid(out Guid value)) ThrowHelper.ThrowFormatException("The XML token value is not a valid Guid.");
        return value;
    }

    public readonly bool TryGetDateTime(out DateTime value)
    {
        Span<byte> scratch = stackalloc byte[128];
        if (!TryGetTrimmedScalarUtf8(scratch, out ReadOnlySpan<byte> span)) { value = default; return false; }
        return ScalarCalendar.TryParseDateTimeUtf8(span, out value);
    }

    public readonly DateTime GetDateTime()
    {
        if (!TryGetDateTime(out DateTime value)) ThrowHelper.ThrowFormatException("The XML token value is not a valid DateTime.");
        return value;
    }

    public readonly bool TryGetDateTimeOffset(out DateTimeOffset value)
    {
        Span<byte> scratch = stackalloc byte[128];
        if (!TryGetTrimmedScalarUtf8(scratch, out ReadOnlySpan<byte> span)) { value = default; return false; }
        return ScalarCalendar.TryParseDateTimeOffsetUtf8(span, out value);
    }

    public readonly DateTimeOffset GetDateTimeOffset()
    {
        if (!TryGetDateTimeOffset(out DateTimeOffset value)) ThrowHelper.ThrowFormatException("The XML token value is not a valid DateTimeOffset.");
        return value;
    }

    public readonly bool TryGetTimeSpan(out TimeSpan value)
    {
        Span<byte> scratch = stackalloc byte[128];
        if (!TryGetTrimmedScalarUtf8(scratch, out ReadOnlySpan<byte> span)) { value = default; return false; }
        return ScalarDuration.TryParseUtf8(span, out value);
    }

    public readonly TimeSpan GetTimeSpan()
    {
        if (!TryGetTimeSpan(out TimeSpan value)) ThrowHelper.ThrowFormatException("The XML token value is not a valid XML Schema Duration.");
        return value;
    }

    /// <summary>
    /// Skips the children of the current <see cref="XmlTokenType.StartElement"/> (or current attribute's enclosing element)
    /// until positioned on its matching <see cref="XmlTokenType.EndElement"/>.
    /// Returns <c>false</c> and rolls back reader state if more streaming bytes are required.
    /// </summary>
    public bool TrySkip()
    {
        if (_tokenType is not (XmlTokenType.StartElement or XmlTokenType.Attribute))
            return true;
        Utf8XmlReader snapshot = this;
        Utf8XmlReaderState.InlineNameStack savedElements = _elementStack.CloneIfOverflow();
        Utf8XmlReaderState.InlineNameStack savedAttrs = _attributeNames.CloneIfOverflow();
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

    private readonly bool TryGetTrimmedScalarUtf8(Span<byte> scratch, out ReadOnlySpan<byte> trimmed)
    {
        ReadOnlySpan<byte> raw;
        if (!_valueIsEscaped && !_hasValueSequence)
        {
            raw = _valueSpan;
        }
        else if (TryCopyValueTo(scratch, out int written))
        {
            raw = scratch[..written];
        }
        else
        {
            // Value exceeded stack scratch (e.g. heavily whitespace-padded multi-segment or escaped scalar).
            long totalLen = _hasValueSequence ? _valueSequence.Length : _valueSpan.Length;
            if (totalLen > int.MaxValue) { trimmed = default; return false; }
            int ilen = (int)totalLen;
            byte[] rented = ArrayPool<byte>.Shared.Rent(ilen);
            try
            {
                if (!TryCopyValueTo(rented.AsSpan(0, ilen), out int copied)) { trimmed = default; return false; }
                ReadOnlySpan<byte> full = rented.AsSpan(0, copied);
                int s = 0;
                while (s < full.Length && IsXmlSpace(full[s])) s++;
                int e = full.Length;
                while (e > s && IsXmlSpace(full[e - 1])) e--;
                ReadOnlySpan<byte> slice = full[s..e];
                if (slice.IsEmpty || slice.Length > scratch.Length) { trimmed = default; return false; }
                slice.CopyTo(scratch);
                trimmed = scratch[..slice.Length];
                return true;
            }
            finally { ArrayPool<byte>.Shared.Return(rented); }
        }
        int start = 0;
        while (start < raw.Length && IsXmlSpace(raw[start])) start++;
        int end = raw.Length;
        while (end > start && IsXmlSpace(raw[end - 1])) end--;
        trimmed = raw[start..end];
        return !trimmed.IsEmpty;
    }

    private static ReadOnlySpan<byte> CopySequenceToSpan(ReadOnlySequence<byte> seq, Span<byte> destination)
    {
        seq.CopyTo(destination);
        return destination[..(int)seq.Length];
    }

    private static string DecodeSequence(ReadOnlySequence<byte> seq)
    {
        if (seq.IsSingleSegment) return s_utf8.GetString(seq.FirstSpan);
        int len = checked((int)seq.Length);
        if (len <= 512)
        {
            Span<byte> buf = stackalloc byte[len];
            seq.CopyTo(buf);
            return s_utf8.GetString(buf);
        }
        byte[] rented = ArrayPool<byte>.Shared.Rent(len);
        try
        {
            seq.CopyTo(rented);
            return s_utf8.GetString(rented, 0, len);
        }
        finally { ArrayPool<byte>.Shared.Return(rented); }
    }

    internal static int UnescapeToUtf8(ReadOnlySpan<byte> raw, XmlTokenType tokenType, Span<byte> destination)
    {
        bool expandEntities = tokenType is XmlTokenType.Text or XmlTokenType.Attribute;
        bool attribute = tokenType == XmlTokenType.Attribute;
        int dst = 0;
        for (int i = 0; i < raw.Length;)
        {
            byte b = raw[i];
            if (expandEntities && b == (byte)'&')
            {
                int semi = raw[(i + 1)..].IndexOf((byte)';');
                ReadOnlySpan<byte> body = raw.Slice(i + 1, semi);
                if (body[0] == (byte)'#')
                {
                    TryDecodeCharacterReference(body[1..], out int scalar);
                    var rune = new Rune(scalar);
                    dst += rune.EncodeToUtf8(destination[dst..]);
                }
                else
                {
                    destination[dst++] = body[0] switch
                    {
                        (byte)'a' => body[1] == (byte)'m' ? (byte)'&' : (byte)'\'',
                        (byte)'l' => (byte)'<',
                        (byte)'g' => (byte)'>',
                        _ => (byte)'"'
                    };
                }
                i += semi + 2;
                continue;
            }
            if (b == (byte)'\r')
            {
                if (i + 1 < raw.Length && raw[i + 1] == (byte)'\n') i++;
                destination[dst++] = attribute ? (byte)' ' : (byte)'\n';
                i++;
                continue;
            }
            if (attribute && b is (byte)'\t' or (byte)'\n')
            {
                destination[dst++] = (byte)' ';
                i++;
                continue;
            }
            destination[dst++] = b;
            i++;
        }
        return dst;
    }
}
