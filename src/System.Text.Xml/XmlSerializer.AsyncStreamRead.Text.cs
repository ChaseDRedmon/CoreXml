using System.Buffers;
using System.Text.Unicode;
using System.Text.Xml.Internal;

namespace System.Text.Xml;

public static partial class XmlSerializer
{
    private sealed partial class StreamingDeserializer
    {
        // The reader validates UTF-8 and caps entity bodies at 64 bytes. Normalize
        // bounded blocks, keeping a split reference, CRLF or scalar together.
        private void AppendNormalized(ref Utf8XmlReader reader, bool base64)
        {
            const int BlockSize = 2048;
            var cursor = reader.HasValueSequence ? new SequenceReader<byte>(reader.ValueSequence) : default;
            ReadOnlySpan<byte> bytes = reader.ValueSpan;
            long remaining = reader.HasValueSequence ? cursor.Remaining : bytes.Length;
            int capacity = (int)Math.Min(remaining, BlockSize);
            Span<byte> output = stackalloc byte[capacity];
            Span<byte> scratch = reader.HasValueSequence ? stackalloc byte[capacity] : default;
            while (remaining != 0)
            {
                int count = (int)Math.Min(remaining, BlockSize);
                scoped ReadOnlySpan<byte> raw;
                if (reader.HasValueSequence)
                {
                    if (!cursor.TryCopyTo(scratch[..count]))
                        ThrowHelper.ThrowFormatException("Invalid XML text.");
                    raw = scratch[..count];
                }
                else raw = bytes[..count];

                if (count < remaining)
                {
                    if (raw[^1] == (byte)'\r') count--;
                    else if (raw[^1] >= 0x80) count = LastScalarStart(raw);
                    else if (reader.TokenType == XmlTokenType.Text)
                    {
                        int marker = raw.LastIndexOfAny((byte)'&', (byte)';');
                        if (marker >= 0 && raw[marker] == (byte)'&') count = marker;
                    }
                    if (count == 0) ThrowHelper.ThrowFormatException("Invalid XML text.");
                }

                int written = Utf8XmlReader.UnescapeToUtf8(raw[..count], reader.TokenType, output);
                if (base64) _base64.AppendUtf8(output[..written]);
                else _textBuffer.AppendUtf8(output[..written]);
                if (reader.HasValueSequence) cursor.Advance(count);
                else bytes = bytes[count..];
                remaining -= count;
            }
        }

        private static int LastScalarStart(ReadOnlySpan<byte> bytes)
        {
            int start = bytes.Length - 1;
            while (start > 0 && (bytes[start] & 0xC0) == 0x80) start--;
            return start;
        }

        // Text may cross pipe reads, entity and CDATA boundaries, or nested
        // object frames. Store only unfinished values. A frame owns the suffix
        // starting at its TextStart, and releases it when its element closes.
        private struct FrameTextBuffer : IDisposable
        {
            private const int FirstSize = 4096;
            private const int PageSize = 32768;
            private char[]? _first;
            private char[][]? _pages;
            private int _count;
            public int Length { get; private set; }

            public void AppendSequence(in ReadOnlySequence<byte> value)
            {
                var cursor = new SequenceReader<byte>(value);
                Span<byte> scalar = stackalloc byte[4];
                while (!cursor.End)
                {
                    ReadOnlySpan<byte> span = cursor.UnreadSpan;
                    if (span[^1] < 0x80 || Rune.DecodeLastFromUtf8(span, out _, out _) == OperationStatus.Done)
                    {
                        AppendUtf8(span);
                        cursor.Advance(span.Length);
                        continue;
                    }

                    // At most one scalar straddles the end of this segment. Its
                    // trailing bytes may each reside in a different segment.
                    int start = LastScalarStart(span);
                    AppendUtf8(span[..start]);
                    cursor.Advance(start);
                    Span<byte> prefix = scalar[..(int)Math.Min(cursor.Remaining, scalar.Length)];
                    if (!cursor.TryCopyTo(prefix))
                        ThrowHelper.ThrowFormatException("Invalid XML text.");
                    if (Rune.DecodeFromUtf8(prefix, out _, out int used) != OperationStatus.Done)
                        ThrowHelper.ThrowFormatException("Invalid XML text.");
                    AppendUtf8(prefix[..used]);
                    cursor.Advance(used);
                }
            }

            public void AppendUtf8(ReadOnlySpan<byte> bytes)
            {
                while (!bytes.IsEmpty)
                {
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
                Span<char> pair = stackalloc char[2];
                if (rune.EncodeToUtf16(pair) != 2) ThrowHelper.ThrowFormatException("Invalid UTF-8 in XML text.");
                Tail()[0] = pair[0];
                Length = checked(Length + 1);
                Tail()[0] = pair[1];
                Length = checked(Length + 1);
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
                if (page >= _count)
                {
                    if (_pages is null || _count == _pages.Length)
                    {
                        char[][] next = ArrayPool<char[]>.Shared.Rent(Math.Max(4, _count * 2));
                        if (_pages is not null)
                        {
                            _pages.AsSpan(0, _count).CopyTo(next);
                            ArrayPool<char[]>.Shared.Return(_pages, clearArray: true);
                        }
                        _pages = next;
                    }
                    _pages[page] = ArrayPool<char>.Shared.Rent(PageSize);
                    _count++;
                }
                return _pages![page].AsSpan(offset, PageSize - offset);
            }

            internal string Extract(int start)
            {
                if (start == Length) return string.Empty;
                string value = string.Create(Length - start, (Buffer: this, Start: start), static (output, state) =>
                {
                    int pos = state.Start;
                    while (!output.IsEmpty)
                    {
                        ReadOnlySpan<char> page = pos < FirstSize
                            ? state.Buffer._first.AsSpan(pos, FirstSize - pos)
                            : state.Buffer._pages![(pos - FirstSize) / PageSize]
                                .AsSpan((pos - FirstSize) % PageSize, PageSize - (pos - FirstSize) % PageSize);
                        int copy = Math.Min(page.Length, output.Length);
                        page[..copy].CopyTo(output);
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
                    char[] page = _pages![--_count];
                    _pages[_count] = null!;
                    ArrayPool<char>.Shared.Return(page, clearArray: true);
                }
            }

            public void Dispose()
            {
                ReturnPages(0);
                if (_pages is not null) ArrayPool<char[]>.Shared.Return(_pages, clearArray: true);
                if (_first is not null) ArrayPool<char>.Shared.Return(_first, clearArray: true);
                this = default;
            }
        }
    }
}
