using System.Buffers;
using System.Buffers.Text;
using System.ComponentModel;
using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using System.Text;

namespace CoreXml.Internal;

/// <summary>
/// Shared zero-dependency chunked <see cref="PipeWriter"/> streaming helpers used by source-generated
/// <c>TrySerializeAsync</c> fast paths to stream large XML documents directly into <see cref="PipeWriter"/>
/// segments with threshold flushing and zero per-item allocations.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class PipeStreamingHelper
{
    private const int StreamingBase64ChunkBytes = 3072; // Exact multiple of 3 -> 4096 UTF-8 Base64 bytes per chunk.

    /// <summary>
    /// Commits a <see cref="FastUtf8Buffer"/> that was initialized over <c>writer.GetSpan(flushThreshold)</c>.
    /// When the buffer did not grow, advances <paramref name="writer"/> in place with zero copy;
    /// otherwise copies the pooled buffer into <paramref name="writer"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int CommitBuffer(PipeWriter writer, ref FastUtf8Buffer sb)
    {
        int written = sb.Length;
        if (written == 0) return 0;
        if (!sb.HasGrown) writer.Advance(written);
        else sb.CopyTo(writer);
        return written;
    }

    /// <summary>Writes a UTF-8 byte span directly into <paramref name="writer"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void WriteSpan(PipeWriter writer, ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty) return;
        Span<byte> dst = writer.GetSpan(bytes.Length);
        bytes.CopyTo(dst);
        writer.Advance(bytes.Length);
    }

    /// <summary>Writes indentation newline and spaces/tabs directly into <paramref name="writer"/>.</summary>
    public static void WriteLayout(PipeWriter writer, XmlSerializerOptions options, int depth)
    {
        string newLine = options.NewLine;
        int indentCount = options.IndentSize == 0 || depth == 0 ? 0 : depth * options.IndentSize;
        int maxBytes = Encoding.UTF8.GetMaxByteCount(newLine.Length) + indentCount;
        Span<byte> dst = writer.GetSpan(maxBytes);
        var sb = new FastUtf8Buffer(dst);
        bool committed = false;
        try
        {
            if (indentCount == 0) sb.WriteNewLine(newLine);
            else sb.WriteNewLineAndIndent(newLine, options.IndentCharacter, indentCount);
            CommitBuffer(writer, ref sb);
            committed = true;
        }
        finally
        {
            if (committed) sb.Dispose();
            else sb.AbortAndDispose();
        }
    }

    /// <summary>
    /// Flushes a buffered chunk to <paramref name="writer"/>. Returns <see langword="true"/> if the pipe reader
    /// has already completed (signaling early stop); throws on cancellation.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ValueTask<bool> FlushChunkAsync(PipeWriter writer, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValueTask<FlushResult> vt = writer.FlushAsync(cancellationToken);
        if (vt.IsCompletedSuccessfully)
        {
            FlushResult result = vt.Result;
            if (result.IsCanceled)
                ThrowHelper.ThrowOperationCanceledException(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return new ValueTask<bool>(result.IsCompleted);
        }
        return AwaitFlushChunkAsync(vt, cancellationToken);
    }

    private static async ValueTask<bool> AwaitFlushChunkAsync(ValueTask<FlushResult> vt, CancellationToken cancellationToken)
    {
        FlushResult result = await vt.ConfigureAwait(false);
        if (result.IsCanceled)
            ThrowHelper.ThrowOperationCanceledException(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return result.IsCompleted;
    }

    /// <summary>Final flush for a synchronous single-chunk serialization into <paramref name="writer"/>.</summary>
    public static Task FlushFinalTask(PipeWriter writer, CancellationToken cancellationToken)
    {
        ValueTask<FlushResult> vt = writer.FlushAsync(cancellationToken);
        if (vt.IsCompletedSuccessfully)
        {
            FlushResult result = vt.Result;
            if (result.IsCanceled || cancellationToken.IsCancellationRequested)
                return Task.FromCanceled(cancellationToken.IsCancellationRequested ? cancellationToken : new CancellationToken(true));
            return Task.CompletedTask;
        }
        return AwaitFlushFinalTaskAsync(vt, cancellationToken);
    }

    private static async Task AwaitFlushFinalTaskAsync(ValueTask<FlushResult> vt, CancellationToken cancellationToken)
    {
        FlushResult result = await vt.ConfigureAwait(false);
        if (result.IsCanceled)
            ThrowHelper.ThrowOperationCanceledException(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>Final flush at the end of an async streaming serialization.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ValueTask FlushFinalAsync(PipeWriter writer, CancellationToken cancellationToken)
    {
        ValueTask<FlushResult> vt = writer.FlushAsync(cancellationToken);
        if (vt.IsCompletedSuccessfully)
        {
            FlushResult result = vt.Result;
            if (result.IsCanceled)
                ThrowHelper.ThrowOperationCanceledException(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return default;
        }
        return AwaitFlushFinalValueTaskAsync(vt, cancellationToken);
    }

    private static async ValueTask AwaitFlushFinalValueTaskAsync(ValueTask<FlushResult> vt, CancellationToken cancellationToken)
    {
        FlushResult result = await vt.ConfigureAwait(false);
        if (result.IsCanceled)
            ThrowHelper.ThrowOperationCanceledException(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>
    /// Streams a large <see cref="byte"/> array as UTF-8 Base64 directly into <paramref name="writer"/>
    /// in 3,072-byte raw slices (4,096 UTF-8 Base64 bytes) with threshold flushing and zero heap allocations.
    /// Returns <see langword="true"/> if the pipe completed early.
    /// </summary>
    public static async ValueTask<bool> WriteLargeBase64StreamingAsync(
        PipeWriter writer, byte[] bytes, int flushThreshold, CancellationToken cancellationToken)
    {
        int offset = 0;
        int pending = 0;
        while (offset < bytes.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int remaining = bytes.Length - offset;
            int chunkLen = remaining > StreamingBase64ChunkBytes ? StreamingBase64ChunkBytes : remaining;
            int maxEncoded = Base64.GetMaxEncodedToUtf8Length(chunkLen);
            Span<byte> dst = writer.GetSpan(maxEncoded);
            OperationStatus status = Base64.EncodeToUtf8(bytes.AsSpan(offset, chunkLen), dst, out _, out int written);
            if (status != OperationStatus.Done)
                ThrowHelper.ThrowInvalidOperationException("Failed to Base64-encode bytes.");
            writer.Advance(written);
            offset += chunkLen;
            pending += written;

            if (pending >= flushThreshold)
            {
                pending = 0;
                if (await FlushChunkAsync(writer, cancellationToken).ConfigureAwait(false))
                    return true;
            }
        }
        return false;
    }
}
