using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Unicode;

namespace CoreXml.Internal;

/// <summary>
/// Table-driven XML character escaping shared by the source-generated fast-path writers and the
/// library writer's escaped-run path (issue #273), plus direct UTF-8 escaping for the one-pass writer (#416).
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class FastXmlEscape
{
    // kind: 0 = copy as-is; 1-4 always escape (&amp; &lt; &gt; &#xD;); 5-7 attribute position only (&quot; &#xA; &#x9;).
    private static ReadOnlySpan<byte> Kind =>
    [
        0, 0, 0, 0, 0, 0, 0, 0, 0, 7, 6, 0, 0, 4, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 5, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2, 0, 3, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0
    ];
    private static readonly string?[] Sequences = [null, "&amp;", "&lt;", "&gt;", "&#xD;", "&quot;", "&#xA;", "&#x9;"];

    /// <summary>Appends value to sb escaping XML text content: '&amp;', '&lt;', '&gt;' and CR become entities.</summary>
    public static void AppendText(System.Text.StringBuilder sb, string value)
    {
        if (value.Length >= 32 && sb.MaxCapacity == int.MaxValue)
        {
            AppendRuns(sb, value, attribute: false);
            return;
        }
        int start = 0;
        for (int i = 0; i < value.Length; i++)
        {
            byte kind = KindFor(value[i]);
            if (kind != 0 && kind <= 4)
            {
                if (i > start) sb.Append(value.AsSpan(start, i - start));
                sb.Append(Sequences[kind]);
                start = i + 1;
            }
        }
        if (start == 0) sb.Append(value);
        else if (start < value.Length) sb.Append(value.AsSpan(start));
    }

    /// <summary>Appends value to sb escaping an attribute value: the text set plus '"', LF and TAB.</summary>
    public static void AppendAttribute(System.Text.StringBuilder sb, string value)
    {
        if (value.Length >= 32 && sb.MaxCapacity == int.MaxValue)
        {
            AppendRuns(sb, value, attribute: true);
            return;
        }
        int start = 0;
        for (int i = 0; i < value.Length; i++)
        {
            byte kind = KindFor(value[i]);
            if (kind != 0)
            {
                if (i > start) sb.Append(value.AsSpan(start, i - start));
                sb.Append(Sequences[kind]);
                start = i + 1;
            }
        }
        if (start == 0) sb.Append(value);
        else if (start < value.Length) sb.Append(value.AsSpan(start));
    }

    // Keep the original append boundaries for capacity-limited builders.
    // Consecutive short gaps make repeated searches more expensive than
    // appending characters directly. Resume searching after a plain run.
    private static void AppendRuns(StringBuilder sb, string value, bool attribute)
    {
        int start = 0;
        int closeHits = 0;
        while (start < value.Length)
        {
            int index = XmlEscapeScan.IndexOf(value.AsSpan(start), attribute);
            if (index < 0)
            {
                if (start == 0) sb.Append(value);
                else sb.Append(value.AsSpan(start));
                return;
            }
            if (index > 0) sb.Append(value.AsSpan(start, index));
            start += index;
            sb.Append(Sequences[KindFor(value[start++])]);
            closeHits = index < 8 ? closeHits + 1 : 0;
            if (closeHits == 3)
            {
                start = AppendDense(sb, value, start, attribute);
                closeHits = 0;
            }
        }
    }

    private static int AppendDense(StringBuilder sb, string value, int start, bool attribute)
    {
        int plain = 0;
        for (int i = start; i < value.Length; i++)
        {
            char c = value[i];
            byte kind = KindFor(c);
            if (kind == 0 || (!attribute && kind > 4))
            {
                sb.Append(c);
                if (++plain == 16) return i + 1;
            }
            else
            {
                sb.Append(Sequences[kind]);
                plain = 0;
            }
        }
        return value.Length;
    }

    /// <summary>Writes validated XML text content directly as UTF-8 bytes into <paramref name="buffer"/>.</summary>
    public static void WriteText(ref FastUtf8Buffer buffer, string value) =>
        WriteText(ref buffer, value.AsSpan());

    internal static void WriteText(ref FastUtf8Buffer buffer, ReadOnlySpan<char> span) =>
        WriteEscaped(ref buffer, span, attribute: false, validate: false);

    /// <summary>Validates XML 1.0 character legality and writes escaped UTF-8 text content into <paramref name="buffer"/> in a single pass for plain ASCII.</summary>
    public static void WriteValidatedText(ref FastUtf8Buffer buffer, string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        WriteEscaped(ref buffer, value.AsSpan(), attribute: false, validate: true);
    }

    internal static void WriteValidatedText(ref FastUtf8Buffer buffer, ReadOnlySpan<char> span) =>
        WriteEscaped(ref buffer, span, attribute: false, validate: true);

    /// <summary>Writes a validated XML attribute value directly as UTF-8 bytes into <paramref name="buffer"/>.</summary>
    public static void WriteAttribute(ref FastUtf8Buffer buffer, string value) =>
        WriteEscaped(ref buffer, value.AsSpan(), attribute: true, validate: false);

    /// <summary>Validates XML 1.0 character legality and writes an escaped UTF-8 attribute value into <paramref name="buffer"/> in a single pass for plain ASCII.</summary>
    public static void WriteValidatedAttribute(ref FastUtf8Buffer buffer, string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        WriteEscaped(ref buffer, value.AsSpan(), attribute: true, validate: true);
    }

    private static void WriteEscaped(ref FastUtf8Buffer buffer, ReadOnlySpan<char> span, bool attribute, bool validate)
    {
        int len = span.Length;
        if (len == 0)
            return;

        if (len < 16)
        {
            Span<byte> dst = buffer.GetSpan(len);
            int i = 0;
            if (attribute)
            {
                for (; i < len; i++)
                {
                    ushort c = span[i];
                    if (!XmlAsciiWrite.IsPlainAttributeAscii(c)) break;
                    dst[i] = (byte)c;
                }
            }
            else
            {
                for (; i < len; i++)
                {
                    ushort c = span[i];
                    if (!XmlAsciiWrite.IsPlainTextAscii(c)) break;
                    dst[i] = (byte)c;
                }
            }
            if (i == len)
            {
                buffer.Advance(len);
                return;
            }
            if (validate)
                FastWriteValidation.ValidateSpan(span[i..]);
            if (i > 0)
            {
                buffer.Advance(i);
                span = span[i..];
            }
            WriteEscapedRemainder(ref buffer, span, attribute);
            return;
        }

        if (attribute ? XmlAsciiWrite.IsPlainAttributeAscii(span[0]) : XmlAsciiWrite.IsPlainTextAscii(span[0]))
        {
            Span<byte> dst = buffer.GetSpan(len);
            int narrowed = attribute
                ? XmlAsciiWrite.ValidateAndNarrowPlainAttribute(span, dst)
                : XmlAsciiWrite.ValidateAndNarrowPlainText(span, dst);
            if (narrowed == len)
            {
                buffer.Advance(narrowed);
                return;
            }
            if (validate)
                FastWriteValidation.ValidateSpan(span[narrowed..]);
            if (narrowed > 0)
            {
                buffer.Advance(narrowed);
                span = span[narrowed..];
            }
            WriteEscapedRemainder(ref buffer, span, attribute);
            return;
        }

        if (validate)
            FastWriteValidation.ValidateSpan(span);
        WriteEscapedRemainder(ref buffer, span, attribute);
    }

    private static void WriteEscapedRemainder(ref FastUtf8Buffer buffer, ReadOnlySpan<char> span, bool attribute)
    {
        int closeHits = 0;
        while (!span.IsEmpty)
        {
            int idx = XmlEscapeScan.IndexOf(span, attribute);
            if (idx < 0)
            {
                WriteUnescaped(ref buffer, span);
                return;
            }
            // A final escape needs no further search. Otherwise finish a short
            // tail here if the worst case fits without growing the buffer.
            if (span.Length <= 16 && idx < span.Length - 1)
            {
                Span<byte> destination = buffer.GetSpan(0);
                if (destination.Length >= span.Length * (attribute ? 6 : 5))
                {
                    buffer.Advance(WriteDenseBlock(span, destination, attribute));
                    return;
                }
            }
            if (idx > 0) WriteUnescaped(ref buffer, span[..idx]);
            buffer.Write(Utf8SequenceFor(KindFor(span[idx])));
            span = span[(idx + 1)..];
            closeHits = idx < (attribute ? 9 : 16) ? closeHits + 1 : 0;
            if (closeHits == 3)
            {
                span = span[WriteDense(ref buffer, span, attribute)..];
                closeHits = 0;
            }
        }
    }

    // Keep the output span across nearby entities. Resume vector searches
    // when the input becomes sparse or the remainder is short.
    private static int WriteDense(ref FastUtf8Buffer buffer, ReadOnlySpan<char> span, bool attribute)
    {
        const int MaxChunkChars = 512;
        int maxBytes = attribute ? 6 : 5;
        int pos = 0;
        while (span.Length - pos >= 32 && XmlEscapeScan.IndexOf(span.Slice(pos + 16, 16), attribute) >= 0)
        {
            int remaining = span.Length - pos;
            // Ask only for bytes we know we will need. Size the chunk so that
            // even a run of &quot; or &amp; entities fits the returned buffer.
            Span<byte> dst = buffer.GetSpan(Math.Min(remaining, MaxChunkChars * maxBytes));
            int chunkLen = Math.Min(Math.Min(remaining, MaxChunkChars), dst.Length / maxBytes);
            if (chunkLen < remaining && char.IsHighSurrogate(span[pos + chunkLen - 1]))
                chunkLen--;
            int w = WriteDenseBlock(span.Slice(pos, chunkLen), dst, attribute);
            buffer.Advance(w);
            pos += chunkLen;
        }
        return pos;
    }

    // Keep the writer's 16-byte flush margin and finish at an escape so both
    // ordinary runs and callbacks retain the same boundaries as the scalar path.
    internal static int WriteNearbyEscapes<T>(ReadOnlySpan<T> value, Span<byte> destination, bool attribute, out int consumed)
        where T : unmanaged
    {
        int window = Math.Min(value.Length, (destination.Length - 16) / 6);
        if (window >= 32)
        {
            // Check the near and far ends so sparse pairs (such as CRLF)
            // do not send the intervening plain text through a scalar loop.
            int hit = IndexOfEscape(value.Slice(window - 16, 16), attribute);
            if (hit >= 0 && IndexOfEscape(value.Slice(16, 16), attribute) >= 0)
            {
                consumed = window - 16 + hit + 1;
                return WriteDenseBlock(value[..consumed], destination, attribute);
            }
        }
        consumed = 0;
        return 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int IndexOfEscape<T>(ReadOnlySpan<T> value, bool attribute) where T : unmanaged =>
        typeof(T) == typeof(byte)
            ? XmlEscapeScan.IndexOf(MemoryMarshal.AsBytes(value), attribute)
            : XmlEscapeScan.IndexOf(MemoryMarshal.Cast<T, char>(value), attribute);

    // The caller supplies worst-case capacity and complete Unicode scalars.
    // A UTF-8 byte outside ASCII is already encoded and cannot be an entity.
    private static int WriteDenseBlock<T>(ReadOnlySpan<T> span, Span<byte> destination, bool attribute)
        where T : unmanaged
    {
        var bytes = MemoryMarshal.AsBytes(span);
        var chars = MemoryMarshal.Cast<T, char>(span);
        int pos = 0;
        int w = 0;
        while (pos < span.Length)
        {
            char c = typeof(T) == typeof(byte) ? (char)bytes[pos] : chars[pos];
            if (typeof(T) == typeof(byte) || c < 0x80)
            {
                switch (c)
                {
                    case '&': "&amp;"u8.CopyTo(destination[w..]); w += 5; break;
                    case '<': "&lt;"u8.CopyTo(destination[w..]); w += 4; break;
                    case '>': "&gt;"u8.CopyTo(destination[w..]); w += 4; break;
                    case '\r': "&#xD;"u8.CopyTo(destination[w..]); w += 5; break;
                    case '"' when attribute: "&quot;"u8.CopyTo(destination[w..]); w += 6; break;
                    case '\n' when attribute: "&#xA;"u8.CopyTo(destination[w..]); w += 5; break;
                    case '\t' when attribute: "&#x9;"u8.CopyTo(destination[w..]); w += 5; break;
                    default: destination[w++] = (byte)c; break;
                }
                pos++;
            }
            else
            {
                int runStart = pos++;
                while (pos < span.Length && chars[pos] >= 0x80) pos++;
                Utf8.FromUtf16(chars[runStart..pos], destination[w..], out _, out int written, replaceInvalidSequences: false);
                w += written;
            }
        }
        return w;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteUnescaped(ref FastUtf8Buffer buffer, ReadOnlySpan<char> chars)
    {
        if (chars.Length <= 256)
        {
            Span<byte> dst = buffer.GetSpan(chars.Length * 3);
            Utf8.FromUtf16(chars, dst, out _, out int written, replaceInvalidSequences: false);
            buffer.Advance(written);
        }
        else
        {
            WriteLongUnescaped(ref buffer, chars);
        }
    }

    // Avoid duplicating the long transcoder at both inline sites in WriteEscaped.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void WriteLongUnescaped(ref FastUtf8Buffer buffer, ReadOnlySpan<char> chars)
    {
        if (Ascii.IsValid(chars))
        {
            Span<byte> asciiDst = buffer.GetSpan(chars.Length);
            Ascii.FromUtf16(chars, asciiDst, out _);
            buffer.Advance(chars.Length);
            return;
        }
        int byteCount = Encoding.UTF8.GetByteCount(chars);
        Span<byte> dst = buffer.GetSpan(byteCount);
        int consumed = XmlUtf8Transcoder.EncodeUniformPrefix(chars, dst, out int written);
        if (consumed != chars.Length)
            written += Encoding.UTF8.GetBytes(chars[consumed..], dst[written..]);
        buffer.Advance(written);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ReadOnlySpan<byte> Utf8SequenceFor(byte kind) => kind switch
    {
        1 => "&amp;"u8,
        2 => "&lt;"u8,
        3 => "&gt;"u8,
        4 => "&#xD;"u8,
        5 => "&quot;"u8,
        6 => "&#xA;"u8,
        7 => "&#x9;"u8,
        _ => default
    };

    /// <summary>The escape kind of one UTF-16 code unit: 0 when the unit needs no escaping.</summary>
    internal static byte KindFor(char c) => (uint)c < 128 ? Kind[c] : (byte)0;

    /// <summary>The entity for a nonzero escape kind.</summary>
    internal static string? SequenceFor(byte kind) => Sequences[kind];
}
