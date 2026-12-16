using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace System.Text.Xml.Internal;

/// <summary>Scans complete XML value runs and records whether they need normalization.</summary>
internal readonly struct XmlTokenScan
{
    internal static readonly XmlTokenScan Text = new((byte)']', references: true);
    internal static readonly XmlTokenScan DoubleQuoted = new((byte)'"', references: true, attribute: true);
    internal static readonly XmlTokenScan SingleQuoted = new((byte)'\'', references: true, attribute: true);
    internal static readonly XmlTokenScan Comment = new((byte)'-');
    internal static readonly XmlTokenScan CData = new((byte)']');
    internal static readonly XmlTokenScan ProcessingInstruction = new((byte)'?');

    private readonly SearchValues<byte> _plain;
    private readonly byte _delimiter;
    private readonly bool _references;
    private readonly bool _attribute;

    private XmlTokenScan(byte delimiter, bool references = false, bool attribute = false)
    {
        _delimiter = delimiter;
        _references = references;
        _attribute = attribute;
        Span<byte> plain = stackalloc byte[0x80];
        int n = 0;
        if (!attribute)
        {
            plain[n++] = (byte)'\t';
            plain[n++] = (byte)'\n';
        }
        for (byte b = 0x20; b < 0x80; b++)
            if (b != delimiter && (!references || b is not ((byte)'<' or (byte)'&')))
                plain[n++] = b;
        _plain = SearchValues.Create(plain[..n]);
    }

    // Tiny segments and the first unproven byte use the reader's existing scalar path.
    // The token-specific caller still owns every delimiter and split-sequence decision.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryReadNext(ref SequenceReader<byte> reader, ref long length, ref bool escaped, out byte next)
    {
        while (reader.UnreadSpan.Length >= 16)
        {
            ReadOnlySpan<byte> span = reader.UnreadSpan;
            int index = IndexOfSpecial(span, ref escaped);
            int count = index < 0 ? span.Length : index;
            if (count != 0)
            {
                reader.Advance(count);
                length += count;
            }
            if (index >= 0) break;
        }
        return reader.TryRead(out next);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal int IndexOfSpecial(ReadOnlySpan<byte> value, ref bool escaped)
    {
        int index = IndexOfNonPlainAscii(value);
        if (index < 0 || value.Length - index < 16) return index;
        byte b = value[index];
        if (b < 0x80 && b is not ((byte)'\r' or (byte)'\t' or (byte)'\n') && (_references || b != _delimiter))
            return index;
        return SkipUtf8(value, index, ref escaped);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal int IndexOfNonPlainAscii(ReadOnlySpan<byte> value)
    {
        if (Vector512.IsHardwareAccelerated && value.Length >= Vector512<byte>.Count)
            return IndexOfNonPlainAscii512(value);
        return value.IndexOfAnyExcept(_plain);
    }

    private int IndexOfNonPlainAscii512(ReadOnlySpan<byte> value)
    {
        ref byte first = ref MemoryMarshal.GetReference(value);
        int i = 0;
        for (; i <= value.Length - Vector512<byte>.Count; i += Vector512<byte>.Count)
        {
            var block = Vector512.LoadUnsafe(ref first, (nuint)i);
            var valid = Vector512.LessThanOrEqual(block - Vector512.Create((byte)0x20), Vector512.Create((byte)0x5F));
            if (!_attribute)
                valid |= Vector512.LessThanOrEqual(block - Vector512.Create((byte)'\t'), Vector512<byte>.One);
            var delimiter = Vector512.Equals(block, Vector512.Create(_delimiter));
            if (_references)
                delimiter |= Vector512.Equals(block, Vector512.Create((byte)'<')) | Vector512.Equals(block, Vector512.Create((byte)'&'));
            ulong special = (delimiter | ~valid).ExtractMostSignificantBits();
            if (special != 0) return i + BitOperations.TrailingZeroCount(special);
        }
        int tail = value[i..].IndexOfAnyExcept(_plain);
        return tail < 0 ? -1 : i + tail;
    }

    private int SkipUtf8(ReadOnlySpan<byte> value, int index, ref bool escaped)
    {
        while (true)
        {
            // Check one bounded slice. A single dash, '?' or ']' in lexical data
            // is ordinary content unless it begins a terminator or a forbidden "--".
            ReadOnlySpan<byte> run = value.Slice(index, Math.Min(512, value.Length - index));
            int marker = _references
                ? run.IndexOfAny(_delimiter, (byte)'<', (byte)'&')
                : run.IndexOf(_delimiter == (byte)'-' ? "--"u8 : _delimiter == (byte)'?' ? "?>"u8 : "]]>"u8);
            if (marker >= 0)
            {
                run = run[..marker];
            }
            else if (!_references)
            {
                // Leave a possible split delimiter to the scalar lookahead.
                if (_delimiter == (byte)']' && run[^2] == _delimiter) run = run[..^2];
                else if (run[^1] == _delimiter) run = run[..^1];
            }
            else if (!_attribute && run[^1] == (byte)'\r')
            {
                // A non-final text token cannot commit half of a CRLF.
                run = run[..^1];
            }

            // Leave the last scalar to the next scan if it could be split at this boundary.
            // Never advance the caller on failed validation, even through a valid prefix.
            if (run.Length > 0 && run[^1] >= 0x80)
            {
                int end = run.Length - 1;
                while (end > 0 && end >= run.Length - 3 && (run[end] & 0xC0) == 0x80) end--;
                run = run[..end];
            }
            if (run.Length < 8 || !Utf8XmlPrimitives.IsValidXmlUtf8(run)) return index;
            if (!escaped)
                escaped = _attribute
                    ? run.ContainsAny((byte)'\r', (byte)'\n', (byte)'\t')
                    : run.Contains((byte)'\r');

            index += run.Length;
            if (run.Length == marker) return index;
            int next = IndexOfNonPlainAscii(value[index..]);
            if (next < 0) return -1;
            index += next;
            if (value.Length - index < 16) return index;
        }
    }
}
