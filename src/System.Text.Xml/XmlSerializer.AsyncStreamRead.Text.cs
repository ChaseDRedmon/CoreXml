using System.Buffers;
using System.Text.Unicode;
using System.Text.Xml.Internal;

namespace System.Text.Xml;

public static partial class XmlSerializer
{
    private sealed partial class StreamingDeserializer
    {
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

            public void Append(ref Utf8XmlReader reader)
            {
                if (!reader.HasValueSequence && !reader.ValueIsEscaped)
                {
                    AppendUtf8(reader.ValueSpan);
                    return;
                }

                int length = checked((int)(reader.HasValueSequence ? reader.ValueSequence.Length : reader.ValueSpan.Length));
                byte[]? rented = null;
                Span<byte> bytes = length <= 512 ? stackalloc byte[length] :
                    (rented = ArrayPool<byte>.Shared.Rent(length)).AsSpan(0, length);
                try
                {
                    if (!reader.TryCopyValueTo(bytes, out int written))
                        ThrowHelper.ThrowFormatException("Invalid XML text.");
                    AppendUtf8(bytes[..written]);
                }
                finally
                {
                    if (rented is not null) ArrayPool<byte>.Shared.Return(rented, clearArray: true);
                }
            }

            private void AppendUtf8(ReadOnlySpan<byte> bytes)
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
