using System.Buffers;
using System.Buffers.Text;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using CoreXml.Internal;

namespace CoreXml;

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
            !_elementStack.TopEquals(element.Name.EncodedUtf8Bytes, _buffer)) return false;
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

    private static bool TryNormalizeAndTrimEscapedScalar(ReadOnlySpan<byte> raw, Span<byte> scratch, out ReadOnlySpan<byte> trimmed, out int scratchWritten)
    {
        if (raw.Length <= scratch.Length)
        {
            scratchWritten = raw.Length;
            int written = UnescapeToUtf8(raw, XmlTokenType.Text, scratch, xml11: false);
            trimmed = Utf8XmlPrimitives.TrimXmlSpace(scratch[..written]);
            return !trimmed.IsEmpty;
        }
        return TryNormalizeAndTrimOversizedScalar(raw, scratch, out trimmed, out scratchWritten);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool TryNormalizeAndTrimOversizedScalar(ReadOnlySpan<byte> raw, Span<byte> scratch, out ReadOnlySpan<byte> trimmed, out int scratchWritten)
    {
        scratchWritten = 0;
        byte[]? rented = null;
        int length = raw.Length;
        StackBuffer512<byte> stackStorage = default;
        Span<byte> buf = length <= 512 ? stackStorage.AsSpan(length) : (rented = ArrayPool<byte>.Shared.Rent(length)).AsSpan(0, length);
        try
        {
            int copied = UnescapeToUtf8(raw, XmlTokenType.Text, buf, xml11: false);
            ReadOnlySpan<byte> slice = Utf8XmlPrimitives.TrimXmlSpace(buf[..copied]);
            if (slice.IsEmpty || !slice.TryCopyTo(scratch))
            {
                trimmed = default;
                return false;
            }
            scratchWritten = slice.Length;
            trimmed = scratch[..slice.Length];
            return true;
        }
        finally
        {
            if (rented is not null)
                ZeroingArrayPool.Return(rented);
            else
                CryptographicOperations.ZeroMemory(stackStorage.AsSpan(length));
        }
    }

    /// <summary>Attempts to read a complete attribute-free <see cref="int"/> child element matching <paramref name="element"/>, rolling back on mismatch or parse failure.</summary>
    public bool TryReadInt32Element(XmlScalarElement element, out int value)
    {
        int savedConsumed = _consumed;
        if (!TryReadScalarElement(element, out ReadOnlySpan<byte> raw, out bool escaped))
        {
            value = 0;
            return false;
        }
        if (!escaped)
        {
            ReadOnlySpan<byte> trimmed = Utf8XmlPrimitives.TrimXmlSpace(raw);
            if (!trimmed.IsEmpty && Utf8Parser.TryParse(trimmed, out value, out int consumed) && consumed == trimmed.Length)
                return true;
        }
        else if (TryParseEscapedInt32(raw, out value))
        {
            return true;
        }
        _consumed = savedConsumed;
        value = 0;
        return false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool TryParseEscapedInt32(ReadOnlySpan<byte> raw, out int value)
    {
        StackBuffer128<byte> scratchStorage = default;
        Span<byte> scratch = scratchStorage.AsSpan();
        int scratchWritten = 0;
        try
        {
            if (TryNormalizeAndTrimEscapedScalar(raw, scratch, out ReadOnlySpan<byte> trimmed, out scratchWritten) &&
                Utf8Parser.TryParse(trimmed, out value, out int consumed) && consumed == trimmed.Length)
            {
                return true;
            }
            value = 0;
            return false;
        }
        finally
        {
            if (scratchWritten > 0)
                CryptographicOperations.ZeroMemory(scratch[..scratchWritten]);
        }
    }

    /// <summary>Attempts to read a complete attribute-free <see cref="long"/> child element matching <paramref name="element"/>, rolling back on mismatch or parse failure.</summary>
    public bool TryReadInt64Element(XmlScalarElement element, out long value)
    {
        int savedConsumed = _consumed;
        if (!TryReadScalarElement(element, out ReadOnlySpan<byte> raw, out bool escaped))
        {
            value = 0;
            return false;
        }
        if (!escaped)
        {
            ReadOnlySpan<byte> trimmed = Utf8XmlPrimitives.TrimXmlSpace(raw);
            if (!trimmed.IsEmpty && Utf8Parser.TryParse(trimmed, out value, out int consumed) && consumed == trimmed.Length)
                return true;
        }
        else if (TryParseEscapedInt64(raw, out value))
        {
            return true;
        }
        _consumed = savedConsumed;
        value = 0;
        return false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool TryParseEscapedInt64(ReadOnlySpan<byte> raw, out long value)
    {
        StackBuffer128<byte> scratchStorage = default;
        Span<byte> scratch = scratchStorage.AsSpan();
        int scratchWritten = 0;
        try
        {
            if (TryNormalizeAndTrimEscapedScalar(raw, scratch, out ReadOnlySpan<byte> trimmed, out scratchWritten) &&
                Utf8Parser.TryParse(trimmed, out value, out int consumed) && consumed == trimmed.Length)
            {
                return true;
            }
            value = 0;
            return false;
        }
        finally
        {
            if (scratchWritten > 0)
                CryptographicOperations.ZeroMemory(scratch[..scratchWritten]);
        }
    }

    /// <summary>Attempts to read a complete attribute-free XML Schema <see cref="bool"/> child element matching <paramref name="element"/>, rolling back on mismatch or parse failure.</summary>
    public bool TryReadBooleanElement(XmlScalarElement element, out bool value)
    {
        int savedConsumed = _consumed;
        if (!TryReadScalarElement(element, out ReadOnlySpan<byte> raw, out bool escaped))
        {
            value = false;
            return false;
        }
        if (!escaped)
        {
            ReadOnlySpan<byte> trimmed = Utf8XmlPrimitives.TrimXmlSpace(raw);
            if (!trimmed.IsEmpty && XmlScalar.TryParseBoolean(trimmed, out value))
                return true;
        }
        else if (TryParseEscapedBoolean(raw, out value))
        {
            return true;
        }
        _consumed = savedConsumed;
        value = false;
        return false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool TryParseEscapedBoolean(ReadOnlySpan<byte> raw, out bool value)
    {
        StackBuffer64<byte> scratchStorage = default;
        Span<byte> scratch = scratchStorage.AsSpan();
        int scratchWritten = 0;
        try
        {
            if (TryNormalizeAndTrimEscapedScalar(raw, scratch, out ReadOnlySpan<byte> trimmed, out scratchWritten) &&
                XmlScalar.TryParseBoolean(trimmed, out value))
            {
                return true;
            }
            value = false;
            return false;
        }
        finally
        {
            if (scratchWritten > 0)
                CryptographicOperations.ZeroMemory(scratch[..scratchWritten]);
        }
    }

    /// <summary>Attempts to read a complete attribute-free <see cref="decimal"/> child element matching <paramref name="element"/>, rolling back on mismatch or parse failure.</summary>
    public bool TryReadDecimalElement(XmlScalarElement element, out decimal value)
    {
        int savedConsumed = _consumed;
        if (!TryReadScalarElement(element, out ReadOnlySpan<byte> raw, out bool escaped))
        {
            value = 0;
            return false;
        }
        if (!escaped)
        {
            ReadOnlySpan<byte> trimmed = Utf8XmlPrimitives.TrimXmlSpace(raw);
            if (!trimmed.IsEmpty && XmlScalar.TryParseDecimal(trimmed, out value))
                return true;
        }
        else if (TryParseEscapedDecimal(raw, out value))
        {
            return true;
        }
        _consumed = savedConsumed;
        value = 0;
        return false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool TryParseEscapedDecimal(ReadOnlySpan<byte> raw, out decimal value)
    {
        StackBuffer128<byte> scratchStorage = default;
        Span<byte> scratch = scratchStorage.AsSpan();
        int scratchWritten = 0;
        try
        {
            if (TryNormalizeAndTrimEscapedScalar(raw, scratch, out ReadOnlySpan<byte> trimmed, out scratchWritten) &&
                XmlScalar.TryParseDecimal(trimmed, out value))
            {
                return true;
            }
            value = 0;
            return false;
        }
        finally
        {
            if (scratchWritten > 0)
                CryptographicOperations.ZeroMemory(scratch[..scratchWritten]);
        }
    }

    /// <summary>Attempts to read a complete attribute-free XML Schema <see cref="double"/> child element matching <paramref name="element"/>, rolling back on mismatch or parse failure.</summary>
    public bool TryReadDoubleElement(XmlScalarElement element, out double value)
    {
        int savedConsumed = _consumed;
        if (!TryReadScalarElement(element, out ReadOnlySpan<byte> raw, out bool escaped))
        {
            value = 0;
            return false;
        }
        if (!escaped)
        {
            ReadOnlySpan<byte> trimmed = Utf8XmlPrimitives.TrimXmlSpace(raw);
            if (!trimmed.IsEmpty && XmlScalar.TryParseDouble(trimmed, out value))
                return true;
        }
        else if (TryParseEscapedDouble(raw, out value))
        {
            return true;
        }
        _consumed = savedConsumed;
        value = 0;
        return false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool TryParseEscapedDouble(ReadOnlySpan<byte> raw, out double value)
    {
        StackBuffer128<byte> scratchStorage = default;
        Span<byte> scratch = scratchStorage.AsSpan();
        int scratchWritten = 0;
        try
        {
            if (TryNormalizeAndTrimEscapedScalar(raw, scratch, out ReadOnlySpan<byte> trimmed, out scratchWritten) &&
                XmlScalar.TryParseDouble(trimmed, out value))
            {
                return true;
            }
            value = 0;
            return false;
        }
        finally
        {
            if (scratchWritten > 0)
                CryptographicOperations.ZeroMemory(scratch[..scratchWritten]);
        }
    }

    /// <summary>Attempts to read a complete attribute-free <see cref="Guid"/> child element matching <paramref name="element"/>, rolling back on mismatch or parse failure.</summary>
    public bool TryReadGuidElement(XmlScalarElement element, out Guid value)
    {
        int savedConsumed = _consumed;
        if (!TryReadScalarElement(element, out ReadOnlySpan<byte> raw, out bool escaped))
        {
            value = default;
            return false;
        }
        if (!escaped)
        {
            ReadOnlySpan<byte> trimmed = Utf8XmlPrimitives.TrimXmlSpace(raw);
            if (!trimmed.IsEmpty && Utf8Parser.TryParse(trimmed, out value, out int consumed) && consumed == trimmed.Length)
                return true;
        }
        else if (TryParseEscapedGuid(raw, out value))
        {
            return true;
        }
        _consumed = savedConsumed;
        value = default;
        return false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool TryParseEscapedGuid(ReadOnlySpan<byte> raw, out Guid value)
    {
        StackBuffer128<byte> scratchStorage = default;
        Span<byte> scratch = scratchStorage.AsSpan();
        int scratchWritten = 0;
        try
        {
            if (TryNormalizeAndTrimEscapedScalar(raw, scratch, out ReadOnlySpan<byte> trimmed, out scratchWritten) &&
                Utf8Parser.TryParse(trimmed, out value, out int consumed) && consumed == trimmed.Length)
            {
                return true;
            }
            value = default;
            return false;
        }
        finally
        {
            if (scratchWritten > 0)
                CryptographicOperations.ZeroMemory(scratch[..scratchWritten]);
        }
    }

    /// <summary>Attempts to read a complete attribute-free <see cref="DateTime"/> child element matching <paramref name="element"/>, rolling back on mismatch or parse failure.</summary>
    public bool TryReadDateTimeElement(XmlScalarElement element, out DateTime value) =>
        TryReadCalendarElement(element, withOffset: false, out value, out _);

    /// <summary>Attempts to read a complete attribute-free <see cref="DateTimeOffset"/> child element matching <paramref name="element"/>, rolling back on mismatch or parse failure.</summary>
    public bool TryReadDateTimeOffsetElement(XmlScalarElement element, out DateTimeOffset value) =>
        TryReadCalendarElement(element, withOffset: true, out _, out value);

    private bool TryReadCalendarElement(XmlScalarElement element, bool withOffset, out DateTime date, out DateTimeOffset offset)
    {
        date = default;
        offset = default;
        int savedConsumed = _consumed;
        if (!TryReadScalarElement(element, out ReadOnlySpan<byte> raw, out bool escaped))
            return false;

        if (!escaped)
        {
            ReadOnlySpan<byte> span = TrimUnicodeWhitespace(Utf8XmlPrimitives.TrimXmlSpace(raw));
            if (!span.IsEmpty && (withOffset
                ? ScalarCalendar.TryParseDateTimeOffsetUtf8(span, out offset)
                : ScalarCalendar.TryParseDateTimeUtf8(span, out date)))
            {
                return true;
            }
        }
        else if (TryParseEscapedCalendar(raw, withOffset, out date, out offset))
        {
            return true;
        }
        _consumed = savedConsumed;
        return false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool TryParseEscapedCalendar(ReadOnlySpan<byte> raw, bool withOffset, out DateTime date, out DateTimeOffset offset)
    {
        date = default;
        offset = default;
        int rawLen = raw.Length;
        byte[]? rented = null;
        StackBuffer128<byte> scratchStorage = default;
        Span<byte> scratch = rawLen <= 128
            ? scratchStorage.AsSpan(rawLen)
            : (rented = ArrayPool<byte>.Shared.Rent(rawLen)).AsSpan(0, rawLen);
        try
        {
            int written = UnescapeToUtf8(raw, XmlTokenType.Text, scratch, xml11: false);
            ReadOnlySpan<byte> span = TrimUnicodeWhitespace(Utf8XmlPrimitives.TrimXmlSpace(scratch[..written]));
            if (!span.IsEmpty && (withOffset
                ? ScalarCalendar.TryParseDateTimeOffsetUtf8(span, out offset)
                : ScalarCalendar.TryParseDateTimeUtf8(span, out date)))
            {
                return true;
            }
            return false;
        }
        finally
        {
            if (rented is not null)
                ZeroingArrayPool.Return(rented);
            else
                CryptographicOperations.ZeroMemory(scratchStorage.AsSpan(rawLen));
        }
    }
}
