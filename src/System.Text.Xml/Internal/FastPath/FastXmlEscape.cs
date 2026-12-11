using System.Buffers;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Unicode;

namespace System.Text.Xml.Internal;

/// <summary>
/// Table-driven XML character escaping shared by the source-generated fast-path writers and the
/// library writer's escaped-run path (issue #273), plus direct UTF-8 escaping for the one-pass writer (#416).
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class FastXmlEscape
{
    // kind: 0 = copy as-is; 1-4 always escape (&amp; &lt; &gt; &#xD;); 5-7 attribute position only (&quot; &#xA; &#x9;).
    private static readonly byte[] Kind = CreateKind();
    private static readonly string?[] Sequences = { null, "&amp;", "&lt;", "&gt;", "&#xD;", "&quot;", "&#xA;", "&#x9;" };
    private static readonly SearchValues<char> s_textEscapables = SearchValues.Create("&<>\r");
    private static readonly SearchValues<char> s_attrEscapables = SearchValues.Create("&<>\r\"\n\t");

    /// <summary>Appends value to sb escaping XML text content: '&amp;', '&lt;', '&gt;' and CR become entities.</summary>
    public static void AppendText(System.Text.StringBuilder sb, string value)
    {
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

    /// <summary>Writes validated XML text content directly as UTF-8 bytes into <paramref name="buffer"/>.</summary>
    public static void WriteText(ref FastUtf8Buffer buffer, string value) =>
        WriteText(ref buffer, value.AsSpan());

    internal static void WriteText(ref FastUtf8Buffer buffer, ReadOnlySpan<char> span)
    {
        int idx = span.IndexOfAny(s_textEscapables);
        if (idx < 0)
        {
            WriteUnescaped(ref buffer, span);
            return;
        }
        if (idx > 0) WriteUnescaped(ref buffer, span.Slice(0, idx));
        buffer.Write(Utf8SequenceFor(KindFor(span[idx])));
        span = span.Slice(idx + 1);
        if (span.IsEmpty) return;

        // Probe next escapable: if dense (within 16 chars), use a tight single-buffer chunked ASCII loop
        // to avoid thousands of GetSpan/FromUtf16/Advance calls on heavily-escaped text.
        idx = span.IndexOfAny(s_textEscapables);
        if (idx < 0)
        {
            WriteUnescaped(ref buffer, span);
            return;
        }
        if (idx < 16)
        {
            WriteTextDense(ref buffer, span);
            return;
        }
        if (idx > 0) WriteUnescaped(ref buffer, span.Slice(0, idx));
        buffer.Write(Utf8SequenceFor(KindFor(span[idx])));
        span = span.Slice(idx + 1);
        while (!span.IsEmpty)
        {
            idx = span.IndexOfAny(s_textEscapables);
            if (idx < 0)
            {
                WriteUnescaped(ref buffer, span);
                return;
            }
            if (idx > 0) WriteUnescaped(ref buffer, span.Slice(0, idx));
            buffer.Write(Utf8SequenceFor(KindFor(span[idx])));
            span = span.Slice(idx + 1);
        }
    }

    private static void WriteTextDense(ref FastUtf8Buffer buffer, ReadOnlySpan<char> span)
    {
        // Worst-case expansion per UTF-16 char in XML text is 5 bytes ('&amp;' or '&#xD;').
        const int MaxChunkChars = 512;
        int pos = 0;
        while (pos < span.Length)
        {
            int remaining = span.Length - pos;
            int chunkLen = remaining > MaxChunkChars ? MaxChunkChars : remaining;
            // Don't split a surrogate pair across a chunk boundary.
            if (chunkLen < remaining && char.IsHighSurrogate(span[pos + chunkLen - 1]))
                chunkLen--;
            Span<byte> dst = buffer.GetSpan(chunkLen * 5);
            int w = 0;
            int end = pos + chunkLen;
            while (pos < end)
            {
                char c = span[pos];
                if (c < 0x80)
                {
                    if (c == '&')
                    {
                        dst[w] = (byte)'&'; dst[w + 1] = (byte)'a'; dst[w + 2] = (byte)'m'; dst[w + 3] = (byte)'p'; dst[w + 4] = (byte)';';
                        w += 5;
                    }
                    else if (c == '<')
                    {
                        dst[w] = (byte)'&'; dst[w + 1] = (byte)'l'; dst[w + 2] = (byte)'t'; dst[w + 3] = (byte)';';
                        w += 4;
                    }
                    else if (c == '>')
                    {
                        dst[w] = (byte)'&'; dst[w + 1] = (byte)'g'; dst[w + 2] = (byte)'t'; dst[w + 3] = (byte)';';
                        w += 4;
                    }
                    else if (c == '\r')
                    {
                        dst[w] = (byte)'&'; dst[w + 1] = (byte)'#'; dst[w + 2] = (byte)'x'; dst[w + 3] = (byte)'D'; dst[w + 4] = (byte)';';
                        w += 5;
                    }
                    else
                    {
                        dst[w++] = (byte)c;
                    }
                    pos++;
                }
                else
                {
                    int runStart = pos;
                    pos++;
                    while (pos < end && span[pos] >= 0x80) pos++;
                    Utf8.FromUtf16(span.Slice(runStart, pos - runStart), dst.Slice(w), out _, out int written, replaceInvalidSequences: false);
                    w += written;
                }
            }
            buffer.Advance(w);
        }
    }

    /// <summary>Writes a validated XML attribute value directly as UTF-8 bytes into <paramref name="buffer"/>.</summary>
    public static void WriteAttribute(ref FastUtf8Buffer buffer, string value) => WriteAttribute(ref buffer, value.AsSpan());

    internal static void WriteAttribute(ref FastUtf8Buffer buffer, ReadOnlySpan<char> span)
    {
        while (!span.IsEmpty)
        {
            int idx = span.IndexOfAny(s_attrEscapables);
            if (idx < 0)
            {
                WriteUnescaped(ref buffer, span);
                return;
            }
            if (idx > 0) WriteUnescaped(ref buffer, span.Slice(0, idx));
            buffer.Write(Utf8SequenceFor(KindFor(span[idx])));
            span = span.Slice(idx + 1);
        }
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
            int byteCount = Encoding.UTF8.GetByteCount(chars);
            Span<byte> dst = buffer.GetSpan(byteCount);
            int written = Encoding.UTF8.GetBytes(chars, dst);
            buffer.Advance(written);
        }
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

    private static byte[] CreateKind()
    {
        var kind = new byte[128];
        kind['&'] = 1; kind['<'] = 2; kind['>'] = 3; kind['\r'] = 4;
        kind['"'] = 5; kind['\n'] = 6; kind['\t'] = 7;
        return kind;
    }
}
