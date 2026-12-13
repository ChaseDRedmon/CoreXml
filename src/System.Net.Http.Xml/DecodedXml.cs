using System.Buffers;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Unicode;
using System.Text.Xml;

namespace System.Net.Http.Xml;

/// <summary>
/// One decoded document. The HTTP charset takes precedence over the XML declaration.
/// Keep transport validation separate from model construction and the first scalar yield.
/// </summary>
internal sealed class DecodedXml : IDisposable
{
    private const int ReadSize = 16 * 1024;
    private char[] _characters = [];
    private int _length;

    private DecodedXml() { }

    internal ReadOnlySpan<char> Span => _characters.AsSpan(0, _length);

    internal static async ValueTask<DecodedXml> ReadAsync(
        Stream source, Encoding encoding, CharsetKind kind, CancellationToken cancellationToken)
    {
        var result = new DecodedXml();
        byte[] bytes = ArrayPool<byte>.Shared.Rent(ReadSize);
        try
        {
            // Never reserve a document-sized buffer based on a peer's Content-Length.
            Memory<byte> block = bytes.AsMemory(0, ReadSize);
            int count = await source.ReadAtLeastAsync(block, 2, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
            bool eof = count < 2;
            Decoder? decoder = null;
            long decodedBytes = 0;
            ExceptionDispatchInfo? failure = null;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (failure is null)
                {
                    try
                    {
                        int start = 0;
                        if (decoder is null)
                        {
                            start = ResolveBom(bytes.AsSpan(0, count), kind, ref encoding);
                            decoder = encoding.GetDecoder();
                        }
                        result.Append(bytes.AsSpan(start, count - start), encoding, decoder, eof);
                        decodedBytes += count - start;
                    }
                    catch (Exception ex) when (ex is DecoderFallbackException or XmlProcessingException)
                    {
                        // A later transport error or cancellation used to precede the
                        // decode error. Finish reading without retaining any more input.
                        failure = ExceptionDispatchInfo.Capture(WithDocumentOffset(ex, decodedBytes));
                    }
                }

                if (eof) break;
                count = await source.ReadAsync(block, cancellationToken).ConfigureAwait(false);
                eof = count == 0;
            }
            failure?.Throw();
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(bytes, clearArray: true);
        }
    }

    private static Exception WithDocumentOffset(Exception failure, long decodedBytes)
    {
        // Decoder errors refer to the current block. A partial scalar carried
        // from a previous read can even have a negative index. GetString used
        // the entire payload after removing the optional UTF-16 preamble.
        if (decodedBytes == 0 || failure is not DecoderFallbackException { BytesUnknown: { } bytes } error)
            return failure;
        long index = decodedBytes + error.Index;
        if (index is < 0 or > int.MaxValue) return failure;
        return new DecoderFallbackException(
            string.Create(CultureInfo.InvariantCulture, $"Invalid byte sequence in XML content at index {index}."), bytes, (int)index);
    }

    private static int ResolveBom(ReadOnlySpan<byte> bytes, CharsetKind kind, ref Encoding encoding)
    {
        if (kind is not (CharsetKind.Utf16Ambiguous or CharsetKind.Utf16Le or CharsetKind.Utf16Be)
            || bytes.Length < 2)
            return 0;

        if (bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            if (kind == CharsetKind.Utf16Le)
                throw new XmlProcessingException("UTF-16BE BOM conflicts with Content-Type charset 'utf-16le'.");
            encoding = XmlHttpHelpers.StrictUtf16Be;
            return 2;
        }
        if (bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            if (kind == CharsetKind.Utf16Be)
                throw new XmlProcessingException("UTF-16LE BOM conflicts with Content-Type charset 'utf-16be'.");
            return 2;
        }
        return 0;
    }

    private void Append(ReadOnlySpan<byte> input, Encoding encoding, Decoder decoder, bool flush)
    {
        // Count exactly only near the end of a rental. A maximum-count estimate
        // can otherwise double the buffer for one extra fallback character at EOF.
        if (_characters.Length - _length < encoding.GetMaxCharCount(input.Length))
            EnsureCapacity(checked(_length + decoder.GetCharCount(input, flush)));
        _length += decoder.GetChars(input, _characters.AsSpan(_length), flush);
    }

    private void EnsureCapacity(int required)
    {
        if (required <= _characters.Length) return;
        char[] next = ArrayPool<char>.Shared.Rent(Math.Max(4096, required));
        Span.CopyTo(next);
        ReturnCharacters();
        _characters = next;
    }

    private void ReturnCharacters()
    {
        if (_characters.Length > 0)
            ArrayPool<char>.Shared.Return(_characters, clearArray: true);
    }

    public void Dispose()
    {
        ReturnCharacters();
        _characters = [];
        _length = 0;
    }

    internal Stream OpenUtf8Replay()
    {
        NormalizeDeclaration();
        return new ReplayStream(_characters.AsMemory(0, _length));
    }

    // Only replayed bytes need an updated declaration. The object paths use
    // the original decoded character span and the configured XML reader.
    private void NormalizeDeclaration()
    {
        ReadOnlySpan<char> xml = Span;
        if (!xml.StartsWith("<?xml", StringComparison.Ordinal)) return;
        int end = xml.IndexOf("?>", StringComparison.Ordinal);
        if (end < 0) return;
        ReadOnlySpan<char> declaration = xml[..end];
        int name = declaration.IndexOf("encoding", StringComparison.Ordinal);
        if (name < 0) return;
        int offset = declaration[name..].IndexOf('=');
        if (offset < 0) return;
        int start = name + offset + 1;
        while (start < end && char.IsWhiteSpace(xml[start])) start++;
        if (start == end || xml[start] is not ('\'' or '"')) return;
        char quote = xml[start++];
        int length = declaration[start..].IndexOf(quote);
        if (length < 0) return;

        const string Replacement = "UTF-8";
        int newLength = checked(_length - length + Replacement.Length);
        EnsureCapacity(newLength);
        _characters.AsSpan(start + length, _length - start - length)
            .CopyTo(_characters.AsSpan(start + Replacement.Length));
        Replacement.AsSpan().CopyTo(_characters.AsSpan(start));
        _length = newLength;
    }

    // The scalar pull API takes a byte stream. Encode only the requested
    // window and keep the character rental alive until the consumer stops.
    private sealed class ReplayStream(ReadOnlyMemory<char> text) : Stream
    {
        private int _offset;
        private ReadOnlyMemory<byte> _remainder;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (buffer.IsEmpty) return 0;
            if (!_remainder.IsEmpty) return CopyRemainder(buffer);
            ReadOnlySpan<char> source = text.Span[_offset..];
            if (source.IsEmpty) return 0;
            Utf8.FromUtf16(source, buffer, out int consumed, out int written);
            if (written > 0)
            {
                _offset += consumed;
                return written;
            }

            // A tiny read can split the first UTF-8 scalar.
            byte[] scratch = new byte[4];
            Utf8.FromUtf16(source, scratch, out consumed, out written);
            _offset += consumed;
            _remainder = scratch.AsMemory(0, written);
            return CopyRemainder(buffer);
        }

        private int CopyRemainder(Span<byte> destination)
        {
            int size = Math.Min(_remainder.Length, destination.Length);
            _remainder.Span[..size].CopyTo(destination);
            _remainder = _remainder[size..];
            return size;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            cancellationToken.IsCancellationRequested
                ? ValueTask.FromCanceled<int>(cancellationToken)
                : new ValueTask<int>(Read(buffer.Span));
    }
}
