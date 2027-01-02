using System.Buffers;
using System.IO.Pipelines;
using System.Security.Cryptography;
using CoreXml.Internal;

namespace CoreXml.Json;

internal abstract class TranscodeSession(XmlJsonTranscodeOptions options) : IDisposable
{
    protected XmlJsonTranscodeOptions Options { get; } = options;

    // Retrying a partial string or markup token after every byte is quadratic.
    // Always retry at possible terminators, even below the next growth threshold.
    private static readonly SearchValues<byte> Delimiters = SearchValues.Create("\"':,<>/;]} \r\n\t"u8);

    private const int Block = 16 * 1024;
    private const int FastBlock = 64 * 1024;
    private const int FlushThreshold = 16 * 1024;
    private int LookaheadLimit => Options.MaxTokenBytes + Block;

    protected virtual bool CanFinishToken(ReadOnlySpan<byte> pending, int copied) =>
        pending[^copied..].ContainsAny(Delimiters);

    protected abstract int Read(ReadOnlySpan<byte> bytes, bool final);
    protected abstract void Flush();
    public abstract void Dispose();

    internal void Finish(ReadOnlySpan<byte> bytes)
    {
        // Apply the same longest unconsumed prefix to contiguous and pipe
        // input. Separators may be part of that prefix (for example the
        // whitespace before a JSON colon or between XML attributes).
        while (bytes.Length > LookaheadLimit)
        {
            int consumed = Read(bytes[..LookaheadLimit], final: false);
            if (consumed == 0) throw new InvalidDataException("Token lookahead exceeds its byte limit.");
            bytes = bytes[consumed..];
        }
        if (Read(bytes, final: true) != bytes.Length)
            throw new InvalidDataException("Incomplete input.");
        Flush();
    }

    internal async Task PumpAsync(PipeReader source, PipeWriter destination, CancellationToken cancellationToken)
    {
        // A single token can exceed the source pipe's pause threshold. Transfer
        // ownership of incomplete bytes before asking the producer for more.
        int limit = LookaheadLimit;
        using var pending = new ByteStore(limit);
        long total = 0;
        int retryAt = 0;
        bool hasPendingFlush = false;
        bool hasBuffered = false;
        ReadResult bufferedResult = default;
        while (true)
        {
            ReadResult result;
            if (hasBuffered)
            {
                result = bufferedResult;
                bufferedResult = default;
                hasBuffered = false;
            }
            else
            {
                cancellationToken.ThrowIfCancellationRequested();
                result = await source.ReadAsync(cancellationToken).ConfigureAwait(false);
            }

            ReadOnlySequence<byte> input = result.Buffer;
            int advanced = 0;
            bool final = false;
            bool usedFastPath = false;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (result.IsCanceled) throw new OperationCanceledException(cancellationToken);
                if (input.Length > Options.MaxDocumentBytes - total)
                    throw new InvalidDataException("Document too large.");

                if (pending.Length == 0 && !input.FirstSpan.IsEmpty)
                {
                    usedFastPath = true;
                    ReadOnlySpan<byte> first = input.FirstSpan;
                    int take = Math.Min(first.Length, Math.Min(FastBlock, limit));
                    if (result.IsCompleted && input.IsSingleSegment && take == first.Length)
                    {
                        Finish(first);
                        advanced = first.Length;
                        final = true;
                    }
                    else
                    {
                        ReadOnlySpan<byte> slice = first[..take];
                        int consumed = Read(slice, final: false);
                        if (consumed == take || (consumed > 0 && take < first.Length))
                        {
                            advanced = consumed;
                            retryAt = 0;
                        }
                        else
                        {
                            int rem = take - consumed;
                            slice[consumed..].CopyTo(pending.GetSpan(rem));
                            pending.Advance(rem);
                            advanced = take;
                            if (pending.Length == limit)
                                throw new InvalidDataException("Token exceeds its byte limit.");
                            retryAt = consumed == 0 && pending.Length >= Block
                                ? Math.Min(limit, pending.Length * 2) : 0;
                        }
                    }
                }
                else
                {
                    int count = (int)Math.Min(input.Length, Math.Min(Block, limit - pending.Length));
                    if (count > 0)
                    {
                        input.Slice(0, count).CopyTo(pending.GetSpan(count));
                        pending.Advance(count);
                        advanced = count;
                    }
                    final = result.IsCompleted && advanced == input.Length;
                }
                total += advanced;
            }
            finally
            {
                source.AdvanceTo(input.GetPosition(advanced));
            }

            if (final)
            {
                if (!usedFastPath)
                    Finish(pending.Written);
            }
            else if (usedFastPath)
            {
                Flush();
                hasPendingFlush = true;
            }
            else if (pending.Length >= retryAt || CanFinishToken(pending.Written, advanced))
            {
                int consumed = Read(pending.Written, final: false);
                pending.RemovePrefix(consumed);
                if (pending.Length == limit)
                    throw new InvalidDataException("Token exceeds its byte limit.");
                // Avoid re-scanning a long partial token on every one-byte read.
                retryAt = consumed == 0 && pending.Length >= Block
                    ? Math.Min(limit, pending.Length * 2) : 0;
                Flush();
                hasPendingFlush = true;
            }

            if (!final)
            {
                if (!hasPendingFlush)
                    continue;

                if (destination.CanGetUnflushedBytes)
                {
                    long unflushed = destination.UnflushedBytes;
                    if (unflushed == 0)
                    {
                        hasPendingFlush = false;
                        continue;
                    }

                    if (unflushed < FlushThreshold && source.TryRead(out ReadResult next))
                    {
                        bufferedResult = next;
                        hasBuffered = true;
                        continue;
                    }
                }
            }

            FlushResult flushed = await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
            if (flushed.IsCanceled) throw new OperationCanceledException(cancellationToken);
            if (flushed.IsCompleted && !final) throw new IOException("The destination stopped reading.");
            if (final) return;
            hasPendingFlush = false;
        }
    }

    protected void CheckToken(long length)
    {
        if (length > Options.MaxTokenBytes) throw new InvalidDataException("Token exceeds its byte limit.");
    }
}

internal sealed class BoundedWriter(IBufferWriter<byte> output, long limit) : IBufferWriter<byte>
{
    private long _remaining = limit;
    internal Exception? SinkException { get; private set; }

    public void Advance(int count)
    {
        if (count < 0 || count > _remaining) throw new InvalidDataException("Output exceeds its byte limit.");
        try
        {
            output.Advance(count);
        }
        catch (Exception ex)
        {
            SinkException = ex;
            throw;
        }
        _remaining -= count;
    }

    public Memory<byte> GetMemory(int sizeHint = 0)
    {
        try
        {
            return output.GetMemory(sizeHint);
        }
        catch (Exception ex)
        {
            SinkException = ex;
            throw;
        }
    }

    public Span<byte> GetSpan(int sizeHint = 0)
    {
        try
        {
            return output.GetSpan(sizeHint);
        }
        catch (Exception ex)
        {
            SinkException = ex;
            throw;
        }
    }
}

/// <summary>One reusable byte region. The logical limit is independent of array pool bucket size.</summary>
internal sealed class ByteStore(int limit, Action<int>? onLengthChanged = null) : IBufferWriter<byte>, IDisposable
{
    private const int MaxRetainedBytes = 64 * 1024;
    private byte[]? _bytes;
    private int _highWaterMark;
    internal int Length { get; private set; }
    internal ReadOnlySpan<byte> Written => _bytes.AsSpan(0, Length);

    internal void Append(ReadOnlySpan<byte> value)
    {
        if (value.Length > limit - Length) throw new InvalidDataException("Buffered value exceeds its byte limit.");
        if (value.IsEmpty) return;
        value.CopyTo(EnsureCapacity(value.Length).AsSpan(Length));
        SetLength(Length + value.Length);
    }

    internal void SetLengthPrefix(int offset, int length) =>
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(_bytes.AsSpan(0, Length)[offset..], length);

    internal void RemovePrefix(int consumed)
    {
        if (consumed <= 0) return;
        if (consumed >= Length)
        {
            if (_bytes is not null)
            {
                int clearLen = Math.Min(Math.Max(Length, _highWaterMark), _bytes.Length);
                if (clearLen > 0)
                    CryptographicOperations.ZeroMemory(_bytes.AsSpan(0, clearLen));
            }
            _highWaterMark = 0;
            SetLength(0);
            return;
        }

        int newLen = Length - consumed;
        Written[consumed..].CopyTo(_bytes);
        int clearEnd = Math.Min(Math.Max(Length, _highWaterMark), _bytes!.Length);
        if (clearEnd > newLen)
            CryptographicOperations.ZeroMemory(_bytes.AsSpan(newLen, clearEnd - newLen));
        _highWaterMark = newLen;
        SetLength(newLen);
    }

    internal void Reset()
    {
        if (_bytes is not null && _bytes.Length > MaxRetainedBytes)
        {
            _highWaterMark = 0;
            SetLength(0);
            Return();
            return;
        }

        if (_bytes is not null)
        {
            int clearLen = Math.Min(Math.Max(Length, _highWaterMark), _bytes.Length);
            if (clearLen > 0)
                CryptographicOperations.ZeroMemory(_bytes.AsSpan(0, clearLen));
        }
        _highWaterMark = 0;
        SetLength(0);
    }

    internal void Release()
    {
        _highWaterMark = 0;
        SetLength(0);
        Return();
    }

    public void Advance(int count)
    {
        if (count < 0 || count > limit - Length) throw new InvalidDataException("Buffered value exceeds its byte limit.");
        SetLength(Length + count);
    }

    private void SetLength(int newLength)
    {
        int delta = newLength - Length;
        if (delta == 0) return;
        onLengthChanged?.Invoke(delta);
        Length = newLength;
        if (newLength > _highWaterMark)
            _highWaterMark = newLength;
    }

    private byte[] EnsureCapacity(int sizeHint)
    {
        // Utf8JsonWriter can request a minimum block larger than the value
        // it writes. Limit speculative reservations and enforce the exact
        // length in Advance, including for small caller quotas.
        ArgumentOutOfRangeException.ThrowIfNegative(sizeHint);
        int needed = checked(Length + Math.Max(1, sizeHint));
        long maxScratch = 4096L + (long)limit * 6;
        if (needed > maxScratch)
            throw new InvalidDataException("Requested scratch space exceeds the byte limit.");
        if (_bytes is null || _bytes.Length < needed)
        {
            int target = Math.Max(needed, _bytes is null ? 256 : Math.Min(_bytes.Length * 2, (int)Math.Min(maxScratch, int.MaxValue)));
            byte[] next = ArrayPool<byte>.Shared.Rent(target);
            Written.CopyTo(next);
            Return();
            _bytes = next;
            _highWaterMark = Length;
        }
        return _bytes;
    }

    public Memory<byte> GetMemory(int sizeHint = 0)
    {
        byte[] buf = EnsureCapacity(sizeHint);
        int available = buf.Length - Length;
        int exposeLen = sizeHint > 0 ? Math.Min(sizeHint, available) : Math.Min(512, available);
        int exposedEnd = Length + exposeLen;
        if (exposedEnd > _highWaterMark)
            _highWaterMark = exposedEnd;
        return buf.AsMemory(Length, exposeLen);
    }

    public Span<byte> GetSpan(int sizeHint = 0)
    {
        byte[] buf = EnsureCapacity(sizeHint);
        int available = buf.Length - Length;
        int exposeLen = sizeHint > 0 ? Math.Min(sizeHint, available) : Math.Min(512, available);
        int exposedEnd = Length + exposeLen;
        if (exposedEnd > _highWaterMark)
            _highWaterMark = exposedEnd;
        return buf.AsSpan(Length, exposeLen);
    }

    private void Return()
    {
        byte[]? bytes = _bytes;
        _bytes = null;
        if (bytes is not null)
            ZeroingArrayPool.Return(bytes);
    }

    public void Dispose()
    {
        _highWaterMark = 0;
        SetLength(0);
        Return();
    }
}
