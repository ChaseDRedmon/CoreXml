using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Unicode;
using CoreXml.Internal;

namespace CoreXml;

public static partial class XmlSerializer
{
    private partial struct StreamingDeserializer
    {
        private static bool EndsTextValue(ref Utf8XmlReader reader, in ReadOnlySequence<byte> buffer)
        {
            // Most values finish in the same segment as the start of their close tag.
            ReadOnlySpan<byte> next = reader.UnreadSpan;
            if (next.StartsWith("</"u8)) return true;
            if (next.Length < 2 && !buffer.IsSingleSegment &&
                new SequenceReader<byte>(buffer.Slice(reader.Position)).IsNext("</"u8)) return true;

            long length = reader.HasValueSequence ? reader.ValueSequence.Length : reader.ValueSpan.Length;
            return length >= 4096 && EndsAfterMarkup(buffer.Slice(reader.Position));
        }

        // A long final value can avoid paging even when a comment or PI
        // precedes its close tag. Inspect only already available bytes.
        // This cursor never advances the reader. It still validates every
        // token and accounts for all markup against the document quota.
        private static bool EndsAfterMarkup(ReadOnlySequence<byte> tail)
        {
            var cursor = new SequenceReader<byte>(tail.Slice(0, Math.Min(512, tail.Length)));
            while (true)
            {
                if (cursor.IsNext("<!--"u8, advancePast: true))
                {
                    if (!cursor.TryReadTo(out ReadOnlySequence<byte> _, "-->"u8)) return false;
                }
                else if (cursor.IsNext("<?"u8, advancePast: true))
                {
                    if (!cursor.TryReadTo(out ReadOnlySequence<byte> _, "?>"u8)) return false;
                }
                else return cursor.IsNext("</"u8);
            }
        }

        // Size a complete value over validated text, then decode into the
        // final string. Interrupted text still uses pages until the frame ends.
        private string? ReadTextBlocks(ref Utf8XmlReader reader, bool complete, bool base64)
        {
            var sequence = reader.ValueSequence;
            ReadOnlySpan<byte> valueSpan = reader.HasValueSequence ? default : reader.ValueSpan;
            if (reader.ValueIsEscaped)
            {
                long size = reader.HasValueSequence ? sequence.Length : valueSpan.Length;
                return ReadEscapedTextBlocks(sequence, valueSpan, reader.TokenType, (int)Math.Min(size, 2048), complete, base64);
            }
            StackBuffer4<byte> scratchStorage = default;
            return ReadTextBlocksCore(sequence, valueSpan, reader.TokenType, isEscaped: false, scratchStorage.AsSpan(), complete, base64);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private string? ReadEscapedTextBlocks(
            ReadOnlySequence<byte> sequence,
            ReadOnlySpan<byte> valueSpan,
            XmlTokenType tokenType,
            int capacity,
            bool complete,
            bool base64)
        {
            StackBuffer2048<byte> scratchStorage = default;
            return ReadTextBlocksCore(sequence, valueSpan, tokenType, isEscaped: true, scratchStorage.AsSpan(capacity), complete, base64);
        }

        private string? ReadTextBlocksCore(
            ReadOnlySequence<byte> sequence,
            ReadOnlySpan<byte> valueSpan,
            XmlTokenType tokenType,
            bool isEscaped,
            scoped Span<byte> scratch,
            bool complete,
            bool base64)
        {
            var blocks = new TextBlocks(sequence, valueSpan, tokenType, scratch, isEscaped, _options.IsXml11);
            if (complete)
            {
                int length = isEscaped
                    ? blocks.CountChars()
                    : checked((int)CountUtf16CharsInUtf8(sequence));
                return string.Create(length, blocks, static (destination, input) =>
                {
                    while (input.TryRead(out var bytes))
                    {
                        OperationStatus status = Utf8.ToUtf16(bytes, destination, out _, out int written,
                            replaceInvalidSequences: false);
                        if (status != OperationStatus.Done) ThrowHelper.ThrowFormatException("Invalid XML text.");
                        destination = destination[written..];
                    }
                    if (!destination.IsEmpty) ThrowHelper.ThrowFormatException("Incorrect XML text length.");
                });
            }

            while (blocks.TryRead(out var block))
            {
                if (base64) _base64.AppendUtf8(block);
                else _textBuffer.AppendUtf8(block);
            }
            return null;
        }

        private ref struct TextBlocks
        {
            private SequenceReader<byte> _cursor;
            private ReadOnlySpan<byte> _span;
            private readonly XmlTokenType _type;
            private readonly Span<byte> _scratch;
            private readonly bool _normalize;
            private readonly bool _xml11;

            public TextBlocks(ReadOnlySequence<byte> sequence, ReadOnlySpan<byte> span, XmlTokenType type,
                Span<byte> scratch, bool normalize, bool xml11)
            {
                _cursor = new SequenceReader<byte>(sequence);
                _span = span;
                _type = type;
                _scratch = scratch;
                _normalize = normalize;
                _xml11 = xml11;
            }

            public readonly int CountChars()
            {
                var copy = this;
                int count = 0;
                while (copy.TryRead(out var bytes))
                    count = checked(count + (int)CountUtf16CharsInUtf8(bytes));
                return count;
            }

            public bool TryRead(out ReadOnlySpan<byte> bytes)
            {
                if (_cursor.End && _span.IsEmpty)
                {
                    bytes = default;
                    return false;
                }
                bytes = _normalize ? ReadNormalized() : ReadPlain();
                return true;
            }

            // At most one scalar straddles the end of a segment. Its trailing
            // bytes may each reside in a different segment.
            private ReadOnlySpan<byte> ReadPlain()
            {
                ReadOnlySpan<byte> span = _cursor.UnreadSpan;
                int used = span.Length;
                if (span[^1] >= 0x80 && Rune.DecodeLastFromUtf8(span, out _, out _) != OperationStatus.Done)
                {
                    used = LastScalarStart(span);
                    if (used == 0)
                    {
                        Span<byte> prefix = _scratch[..(int)Math.Min(_cursor.Remaining, 4)];
                        if (!_cursor.TryCopyTo(prefix))
                            ThrowHelper.ThrowFormatException("Invalid XML text.");
                        if (Rune.DecodeFromUtf8(prefix, out _, out used) != OperationStatus.Done)
                            ThrowHelper.ThrowFormatException("Invalid XML text.");
                        span = prefix;
                    }
                }
                _cursor.Advance(used);
                return span[..used];
            }

            // The reader caps named entity bodies at 64 bytes while allowing arbitrarily zero-padded
            // numeric character references (decoded in O(1) space below if one spans past _scratch.Length).
            // CDATA does not expand references.
            private ReadOnlySpan<byte> ReadNormalized()
            {
                bool segmented = !_cursor.End;
                long remaining = segmented ? _cursor.Remaining : _span.Length;
                int count = (int)Math.Min(remaining, _scratch.Length);
                ReadOnlySpan<byte> raw;
                if (segmented && _cursor.UnreadSpan.Length < count)
                {
                    if (!_cursor.TryCopyTo(_scratch[..count]))
                        ThrowHelper.ThrowFormatException("Invalid XML text.");
                    raw = _scratch[..count];
                }
                else raw = (segmented ? _cursor.UnreadSpan : _span)[..count];

                if (count < remaining)
                {
                    if (raw[^1] == (byte)'\r') count--;
                    else if (raw[^1] >= 0x80)
                    {
                        count = LastScalarStart(raw);
                        if (_xml11 && count > 0 && raw[count - 1] == (byte)'\r')
                            count--;
                    }
                    else if (_type == XmlTokenType.Text)
                    {
                        int marker = raw.LastIndexOfAny((byte)'&', (byte)';');
                        if (marker >= 0 && raw[marker] == (byte)'&') count = marker;
                    }
                    if (count == 0)
                    {
                        // Handle a single long leading-zero numeric character reference spanning past _scratch.Length in O(1) space.
                        if (_type == XmlTokenType.Text
                            && raw[0] == (byte)'&'
                            && Utf8XmlPrimitives.TryDecodeLeadingCharacterReference(
                                _span, ref _cursor, segmented, _xml11, out int scalar, out int spanConsumed))
                        {
                            if (!segmented)
                                _span = _span[spanConsumed..];
                            int runeBytes = new Rune(scalar).EncodeToUtf8(_scratch);
                            return _scratch[..runeBytes];
                        }

                        ThrowHelper.ThrowFormatException("Invalid XML text.");
                    }
                    raw = raw[..count];
                }

                if (segmented) _cursor.Advance(count);
                else _span = _span[count..];
                if (!raw.ContainsAny((byte)'\r', (byte)'&') && (!_xml11 || !raw.ContainsAny((byte)0xC2, (byte)0xE2))) return raw;
                // A split block already occupies scratch. Normalization only shortens
                // or preserves each consumed prefix, so the same storage is sufficient.
                int written = Utf8XmlReader.UnescapeToUtf8(raw, _type, _scratch, _xml11);
                return _scratch[..written];
            }

            private static int LastScalarStart(ReadOnlySpan<byte> span)
            {
                int start = span.Length - 1;
                while (start > 0 && (span[start] & 0xC0) == 0x80) start--;
                return start;
            }
        }

        // Text may cross pipe reads, entity and CDATA boundaries, or nested
        // object frames. Store only unfinished values. A frame owns the suffix
        // starting at its TextStart, and releases it when its element closes.
        private struct FrameTextBuffer : IDisposable
        {
            private const int FirstSize = 4096;
            private const int PageSize = 32768;
            private char[]? _first;
            private Array[]? _pages;
            private int _count;
            public int Length { get; private set; }

            public void AppendUtf8(ReadOnlySpan<byte> bytes)
            {
                while (!bytes.IsEmpty)
                {
                    if (Length >= FirstSize)
                    {
                        int copied = AppendAscii(bytes);
                        if (copied != 0)
                        {
                            bytes = bytes[copied..];
                            continue;
                        }
                    }
                    Span<char> target = Tail();
                    OperationStatus status = Utf8.ToUtf16(bytes, target, out int used, out int written, replaceInvalidSequences: false);
                    if (status is not (OperationStatus.Done or OperationStatus.DestinationTooSmall))
                        ThrowHelper.ThrowFormatException("Invalid UTF-8 in XML text.");
                    if (used == 0)
                    {
                        // A supplementary character won't fit in one UTF-16 slot.
                        if (Rune.DecodeFromUtf8(bytes, out var rune, out used) != OperationStatus.Done || target.Length != 1)
                            ThrowHelper.ThrowFormatException("Invalid UTF-8 in XML text.");
                        AppendPair(rune);
                    }
                    else Length = checked(Length + written);
                    bytes = bytes[used..];
                }
            }

            private void AppendPair(Rune rune)
            {
                StackBuffer4<char> pairStorage = default;
                Span<char> pair = pairStorage.AsSpan(2);
                if (rune.EncodeToUtf16(pair) != 2) ThrowHelper.ThrowFormatException("Invalid UTF-8 in XML text.");
                Tail()[0] = pair[0];
                Length = checked(Length + 1);
                Tail()[0] = pair[1];
                Length = checked(Length + 1);
            }

            // Keep an interrupted ASCII page in bytes. Promote only when a
            // later chunk introduces a non-ASCII scalar into the same page.
            private int AppendAscii(ReadOnlySpan<byte> bytes)
            {
                int page = (Length - FirstSize) / PageSize;
                if (page < _count && _pages![page] is char[]) return 0;
                int offset = (Length - FirstSize) % PageSize;
                int count = Math.Min(bytes.Length, PageSize - offset);
                if (!Ascii.IsValid(bytes[..count])) return 0;
                if (page == _count)
                {
                    EnsureDirectory();
                    _pages![page] = ArrayPool<byte>.Shared.Rent(PageSize);
                    _count++;
                }
                bytes[..count].CopyTo(((byte[])_pages![page]).AsSpan(offset));
                Length = checked(Length + count);
                return count;
            }

            private void EnsureDirectory()
            {
                if (_pages is not null && _count < _pages.Length) return;
                Array[] next = ArrayPool<Array>.Shared.Rent(Math.Max(4, _count * 2));
                Array[]? old = _pages;
                if (old is not null)
                {
                    old.AsSpan(0, _count).CopyTo(next);
                    _pages = next;
                    ArrayPool<Array>.Shared.Return(old, clearArray: true);
                }
                else
                {
                    _pages = next;
                }
            }

            private Span<char> Tail()
            {
                if (Length < FirstSize)
                {
                    _first ??= ArrayPool<char>.Shared.Rent(FirstSize);
                    return _first.AsSpan(Length, FirstSize - Length);
                }

                int page = (Length - FirstSize) / PageSize;
                int offset = (Length - FirstSize) % PageSize;
                if (page == _count)
                {
                    EnsureDirectory();
                    _pages![page] = ArrayPool<char>.Shared.Rent(PageSize);
                    _count++;
                }
                else if (_pages![page] is byte[] ascii)
                {
                    char[] chars = ArrayPool<char>.Shared.Rent(PageSize);
                    _pages[page] = chars;
                    try { Widen(ascii.AsSpan(0, offset), chars); }
                    finally { ZeroingArrayPool.Return(ascii); }
                }
                return ((char[])_pages![page]).AsSpan(offset, PageSize - offset);
            }

            private static void Widen(ReadOnlySpan<byte> ascii, Span<char> target)
            {
                if (Ascii.ToUtf16(ascii, target, out _) != OperationStatus.Done)
                    ThrowHelper.ThrowFormatException("Invalid ASCII in XML text.");
            }

            internal string Extract(int start)
            {
                if (start == Length) return string.Empty;
                string value = string.Create(Length - start, (Buffer: this, Start: start), static (output, state) =>
                {
                    int pos = state.Start;
                    while (!output.IsEmpty)
                    {
                        Array page = pos < FirstSize
                            ? state.Buffer._first!
                            : state.Buffer._pages![(pos - FirstSize) / PageSize];
                        int offset = pos < FirstSize ? pos : (pos - FirstSize) % PageSize;
                        int copy = Math.Min((pos < FirstSize ? FirstSize : PageSize) - offset, output.Length);
                        if (page is byte[] ascii) Widen(ascii.AsSpan(offset, copy), output);
                        else ((char[])page).AsSpan(offset, copy).CopyTo(output);
                        output = output[copy..];
                        pos += copy;
                    }
                });
                Length = start;
                // Keep only the small scratch page for the next value.
                int keep = start <= FirstSize ? 0 : 1 + (start - FirstSize - 1) / PageSize;
                ReturnPages(keep);
                return value;
            }

            private void ReturnPages(int keep)
            {
                while (_count > keep)
                {
                    Array page = _pages![--_count];
                    _pages[_count] = null!;
                    if (page is byte[] ascii) ZeroingArrayPool.Return(ascii);
                    else ZeroingArrayPool.Return((char[])page);
                }
            }

            public void Clear()
            {
                Length = 0;
                ReturnPages(0);
            }

            public void Dispose()
            {
                Array[]? pages = _pages;
                char[]? first = _first;
                try
                {
                    ReturnPages(0);
                }
                finally
                {
                    this = default;
                    try
                    {
                        if (pages is not null) ArrayPool<Array>.Shared.Return(pages, clearArray: true);
                    }
                    finally
                    {
                        if (first is not null) ZeroingArrayPool.Return(first);
                    }
                }
            }
        }
    }
}
