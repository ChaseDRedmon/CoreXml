using System.Buffers;
using System.Buffers.Text;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Unicode;

namespace System.Text.Xml.Internal;

/// <summary>
/// Table-driven XML character escaping shared by the source-generated fast-path writers and the
/// library writer's escaped-run path (issue #273), plus direct UTF-8 escaping for the one-pass writer (#416).
/// </summary>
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
    public static void WriteText(ref FastUtf8Buffer buffer, string value)
    {
        ReadOnlySpan<char> span = value.AsSpan();
        while (!span.IsEmpty)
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
        }
    }

    /// <summary>Writes a validated XML attribute value directly as UTF-8 bytes into <paramref name="buffer"/>.</summary>
    public static void WriteAttribute(ref FastUtf8Buffer buffer, string value)
    {
        ReadOnlySpan<char> span = value.AsSpan();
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

/// <summary>
/// Stack-first, pool-backed growable UTF-8 buffer for the source-generated one-pass serializer (#416).
/// Supports <see cref="Length"/> truncation so empty elements rewrite <c>&gt;</c> to <c> /&gt;</c> in place.
/// </summary>
public ref struct FastUtf8Buffer
{
    private Span<byte> _span;
    private byte[]? _rented;
    private int _pos;

    public FastUtf8Buffer(Span<byte> initialBuffer)
    {
        _span = initialBuffer;
        _rented = null;
        _pos = 0;
    }

    public int Length
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _pos;
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set => _pos = value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Write(ReadOnlySpan<byte> utf8)
    {
        if (utf8.Length > _span.Length - _pos) Grow(utf8.Length);
        utf8.CopyTo(_span.Slice(_pos));
        _pos += utf8.Length;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteByte(byte value)
    {
        if (_pos >= _span.Length) Grow(1);
        _span[_pos++] = value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Span<byte> GetSpan(int sizeHint)
    {
        if (sizeHint > _span.Length - _pos) Grow(sizeHint);
        return _span.Slice(_pos);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Advance(int count) => _pos += count;

    public void WriteNewLine(string newLine)
    {
        if (newLine.Length == 1 && newLine[0] == '\n') WriteByte((byte)'\n');
        else if (newLine == "\r\n") Write("\r\n"u8);
        else
        {
            int byteCount = Encoding.UTF8.GetByteCount(newLine);
            Span<byte> dst = GetSpan(byteCount);
            _pos += Encoding.UTF8.GetBytes(newLine, dst);
        }
    }

    public void WriteNewLineAndIndent(string newLine, char indentChar, int count)
    {
        int nlBytes = (newLine.Length == 1 && newLine[0] == '\n') ? 1 : (newLine == "\r\n" ? 2 : Encoding.UTF8.GetByteCount(newLine));
        int total = nlBytes + count;
        Span<byte> dst = GetSpan(total);
        if (nlBytes == 1 && newLine[0] == '\n') dst[0] = (byte)'\n';
        else if (nlBytes == 2 && newLine == "\r\n") { dst[0] = (byte)'\r'; dst[1] = (byte)'\n'; }
        else Encoding.UTF8.GetBytes(newLine, dst);
        dst.Slice(nlBytes, count).Fill((byte)indentChar);
        _pos += total;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteFormat(byte value)
    {
        if (!Utf8Formatter.TryFormat(value, _span.Slice(_pos), out int written))
        {
            Grow(8);
            Utf8Formatter.TryFormat(value, _span.Slice(_pos), out written);
        }
        _pos += written;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteFormat(sbyte value)
    {
        if (!Utf8Formatter.TryFormat(value, _span.Slice(_pos), out int written))
        {
            Grow(8);
            Utf8Formatter.TryFormat(value, _span.Slice(_pos), out written);
        }
        _pos += written;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteFormat(short value)
    {
        if (!Utf8Formatter.TryFormat(value, _span.Slice(_pos), out int written))
        {
            Grow(16);
            Utf8Formatter.TryFormat(value, _span.Slice(_pos), out written);
        }
        _pos += written;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteFormat(ushort value)
    {
        if (!Utf8Formatter.TryFormat(value, _span.Slice(_pos), out int written))
        {
            Grow(16);
            Utf8Formatter.TryFormat(value, _span.Slice(_pos), out written);
        }
        _pos += written;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteFormat(int value)
    {
        if (!Utf8Formatter.TryFormat(value, _span.Slice(_pos), out int written))
        {
            Grow(16);
            Utf8Formatter.TryFormat(value, _span.Slice(_pos), out written);
        }
        _pos += written;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteFormat(uint value)
    {
        if (!Utf8Formatter.TryFormat(value, _span.Slice(_pos), out int written))
        {
            Grow(16);
            Utf8Formatter.TryFormat(value, _span.Slice(_pos), out written);
        }
        _pos += written;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteFormat(long value)
    {
        if (!Utf8Formatter.TryFormat(value, _span.Slice(_pos), out int written))
        {
            Grow(24);
            Utf8Formatter.TryFormat(value, _span.Slice(_pos), out written);
        }
        _pos += written;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteFormat(ulong value)
    {
        if (!Utf8Formatter.TryFormat(value, _span.Slice(_pos), out int written))
        {
            Grow(24);
            Utf8Formatter.TryFormat(value, _span.Slice(_pos), out written);
        }
        _pos += written;
    }

    public void WriteFormat(double value)
    {
        if (double.IsNegativeInfinity(value)) { Write("-INF"u8); return; }
        if (double.IsPositiveInfinity(value)) { Write("INF"u8); return; }
        if (value == 0 && double.IsNegative(value)) { Write("-0"u8); return; }
        int written;
        while (!value.TryFormat(_span.Slice(_pos), out written, "R", NumberFormatInfo.InvariantInfo))
            Grow(64);
        _pos += written;
    }

    public readonly byte[] ToArray() => _span.Slice(0, _pos).ToArray();

    public void Dispose()
    {
        if (_rented is not null)
        {
            ArrayPool<byte>.Shared.Return(_rented);
            _rented = null;
        }
        _span = default;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Grow(int additional)
    {
        int required = checked(_pos + additional);
        int next = _span.Length == 0 ? 512 : _span.Length * 2;
        if (next < required) next = required;
        byte[] nextArr = ArrayPool<byte>.Shared.Rent(next);
        _span.Slice(0, _pos).CopyTo(nextArr);
        if (_rented is not null) ArrayPool<byte>.Shared.Return(_rented);
        _rented = nextArr;
        _span = nextArr;
    }
}
