using System.Buffers;
using System.IO.Pipelines;

namespace System.Text.Xml.Fuzzing;

internal static class ChunkedSequenceHelper
{
    private sealed class ByteSegment : ReadOnlySequenceSegment<byte>
    {
        public ByteSegment(ReadOnlyMemory<byte> memory)
        {
            Memory = memory;
        }

        public ByteSegment Append(ReadOnlyMemory<byte> memory)
        {
            var next = new ByteSegment(memory)
            {
                RunningIndex = RunningIndex + Memory.Length,
            };
            Next = next;
            return next;
        }
    }

    public static ReadOnlySequence<byte> BuildChunkedSequence(ReadOnlyMemory<byte> data, int chunkSize, bool insertEmptySegments = false)
    {
        if (data.IsEmpty)
            return ReadOnlySequence<byte>.Empty;

        int step = Math.Max(1, chunkSize);
        if (step >= data.Length && !insertEmptySegments)
            return new ReadOnlySequence<byte>(data);

        // Cap total segment count so pathological 64 KiB inputs with chunkSize=1 stay fast while
        // still exercising hundreds of multi-segment boundaries.
        const int maxSegments = 512;
        if (data.Length / step > maxSegments)
            step = Math.Max(1, (data.Length + maxSegments - 1) / maxSegments);

        int firstLen = Math.Min(step, data.Length);
        var first = new ByteSegment(data.Slice(0, firstLen));
        ByteSegment last = first;
        int offset = firstLen;
        while (offset < data.Length)
        {
            if (insertEmptySegments)
                last = last.Append(ReadOnlyMemory<byte>.Empty);

            int len = Math.Min(step, data.Length - offset);
            last = last.Append(data.Slice(offset, len));
            offset += len;
        }

        return new ReadOnlySequence<byte>(first, 0, last, last.Memory.Length);
    }

    public static async Task WriteChunkedToPipeAsync(
        PipeWriter writer,
        ReadOnlyMemory<byte> data,
        int chunkSize,
        CancellationToken cancellationToken = default)
    {
        try
        {
            int step = Math.Max(1, chunkSize);
            const int maxFlushes = 256;
            if (data.Length / step > maxFlushes)
                step = Math.Max(1, (data.Length + maxFlushes - 1) / maxFlushes);

            int offset = 0;
            while (offset < data.Length)
            {
                int len = Math.Min(step, data.Length - offset);
                Span<byte> dest = writer.GetSpan(len);
                data.Span.Slice(offset, len).CopyTo(dest);
                writer.Advance(len);
                FlushResult flush = await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
                if (flush.IsCompleted || flush.IsCanceled)
                    break;
                offset += len;
            }
        }
        finally
        {
            await writer.CompleteAsync().ConfigureAwait(false);
        }
    }
}
