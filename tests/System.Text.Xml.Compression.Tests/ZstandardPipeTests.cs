using System.Buffers;
using System.IO.Compression;
using System.IO.Pipelines;
using System.Text.Xml;
using System.Text.Xml.Compression;
using System.Text.Xml.Serialization;
using SystemTextXml.TestSupport;
using Xunit;

namespace SystemTextXml.Compression.Tests;

public sealed class ZstandardPipeTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    [Fact]
    public void Compression_assembly_uses_ConfigureAwaitOptions_for_Task_awaits()
    {
        var summary = AsyncMetadataInspector.InspectFile(typeof(ZstandardPipeWriter).Assembly.Location);
        Assert.True(summary.OptionsTaskConfigureAwaitCount > 0, "Expected Task.ConfigureAwait(ConfigureAwaitOptions) references in System.Text.Xml.Compression.");
        Assert.Equal(0, summary.BoolTaskConfigureAwaitCount);
        Assert.Empty(summary.BoolTaskConfigureAwaitEntries);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(17)]
    [InlineData(4096)]
    [InlineData(65536)]
    public async Task Concatenated_reference_frames_cross_empty_and_split_segments(int fragment)
    {
        byte[] payload = Bytes(98_311);
        byte[] frames = [.. Compress([]), .. Compress(payload[..17]), .. Compress(payload[17..]), .. Compress([])];
        using var reader = new ZstandardPipeReader(PipeReader.Create(Split(frames, fragment)), leaveOpen: false);
        Assert.Equal(payload, await DrainAsync(reader));
    }

    [Fact]
    public async Task Independent_backpressured_pipes_reuse_awaitables_without_crossing_frames()
    {
        await Task.WhenAll(Enumerable.Range(1, 8).Select(RoundTripAsync)).WaitAsync(Timeout);

        static async Task RoundTripAsync(int id)
        {
            using var deadline = new CancellationTokenSource(Timeout);
            Pipe pipe = new(new PipeOptions(pauseWriterThreshold: 1024, resumeWriterThreshold: 512,
                useSynchronizationContext: false));
            await using var writer = new ZstandardPipeWriter(pipe.Writer, leaveOpen: false, flushThreshold: 2048);
            using var reader = new ZstandardPipeReader(pipe.Reader, leaveOpen: false);
            var random = new Random(id);
            byte[] input = new byte[33_000 + id];
            for (int i = 0; i < 8; i++)
            {
                if (i != 0)
                {
                    pipe.Reset();
                    reader.Reset(pipe.Reader);
                    writer.Reset(pipe.Writer);
                }
                random.NextBytes(input);
                Task<byte[]> output = DrainAsync(reader);
                Assert.False(output.IsCompleted);
                FlushResult result = await writer.WriteAsync(input, deadline.Token);
                Assert.False(result.IsCanceled || result.IsCompleted);
                await writer.CompleteAsync();
                Assert.Equal(input, await output);
                await reader.CompleteAsync();
            }
        }
    }

    [Fact]
    public async Task Partial_consumption_and_examined_end_keep_unconsumed_segments_alive()
    {
        byte[] payload = Bytes(120_000);
        using var reader = Open(Compress(payload));
        Assert.True(reader.TryRead(out ReadResult initial));
        Assert.False(initial.IsCompleted);
        Assert.InRange(initial.Buffer.Length, 1L, 16384L);
        reader.AdvanceTo(initial.Buffer.GetPosition(7), initial.Buffer.End);
        ReadResult next = await reader.ReadAtLeastAsync(40_000);
        Assert.False(next.Buffer.IsSingleSegment);
        Assert.Equal(payload.AsSpan(7, (int)next.Buffer.Length).ToArray(), next.Buffer.ToArray());
        Assert.Throws<InvalidOperationException>(() => reader.TryRead(out _));
        reader.AdvanceTo(next.Buffer.GetPosition(40_000));
        Assert.Equal(payload[40_007..], await DrainAsync(reader));
        await reader.CompleteAsync();
        await reader.CompleteAsync();
        Assert.Throws<InvalidOperationException>(() => reader.TryRead(out _));
    }

    [Fact]
    public async Task A_flush_delivers_bytes_before_the_frame_is_closed()
    {
        var wire = new Pipe();
        await using var writer = new ZstandardPipeWriter(wire.Writer);
        using var reader = new ZstandardPipeReader(wire.Reader);
        Assert.False(reader.TryRead(out _));
        writer.Write("<root>"u8);
        Assert.True(writer.CanGetUnflushedBytes);
        Assert.Equal(6L, writer.UnflushedBytes);
        await writer.FlushAsync();
        Assert.Equal(0L, writer.UnflushedBytes);
        Assert.True(reader.TryRead(out ReadResult first));
        Assert.False(first.IsCompleted);
        Assert.Equal("<root>"u8.ToArray(), first.Buffer.ToArray());
        reader.AdvanceTo(first.Buffer.End);
        writer.Write("</root>"u8);
        await writer.CompleteAsync();
        await wire.Writer.CompleteAsync();
        Assert.Equal("</root>"u8.ToArray(), await DrainAsync(reader));
        reader.Complete();
        await wire.Reader.CompleteAsync();
    }

    [Fact]
    public async Task WriteAsync_applies_backpressure_between_chunks()
    {
        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 512, resumeWriterThreshold: 256));
        byte[] source = Bytes(66_001);
        await using var writer = new ZstandardPipeWriter(pipe.Writer, leaveOpen: false, flushThreshold: 1024);
        Task<FlushResult> pending = writer.WriteAsync(source).AsTask();
        Assert.False(pending.IsCompleted);
        ReadResult first = await pipe.Reader.ReadAsync();
        Assert.InRange(first.Buffer.Length, 512L, 2048L);
        byte[] prefix = first.Buffer.ToArray();
        pipe.Reader.AdvanceTo(first.Buffer.End);
        Task<byte[]> rest = DrainAsync(pipe.Reader);
        Assert.False((await pending.WaitAsync(Timeout)).IsCanceled);
        await writer.CompleteAsync();
        byte[] bytes = [.. prefix, .. await rest.WaitAsync(Timeout)];
        Assert.Equal(source, Decompress(bytes));
        await pipe.Reader.CompleteAsync();
    }

    [Fact]
    public async Task Explicit_lengths_and_synchronous_completion_publish_exactly_one_frame()
    {
        var wire = new Pipe();
        using var writer = new ZstandardPipeWriter(wire.Writer);
        writer.SetSourceLength(3);
        writer.Write("one"u8);
        Assert.Throws<InvalidOperationException>(() => writer.SetSourceLength(4));
        Assert.Throws<InvalidOperationException>(() => writer.SetPrefix(default));
        writer.Complete();
        writer.Complete();
        writer.Reset(wire.Writer);
        writer.SetSourceLength(3);
        writer.Write("two"u8);
        writer.Complete();
        await wire.Writer.FlushAsync();
        await wire.Writer.CompleteAsync();
        byte[] bytes = await DrainAsync(wire.Reader);
        Assert.Equal("onetwo"u8.ToArray(), Decompress(bytes));
        await wire.Reader.CompleteAsync();
    }

    [Fact]
    public async Task Wrong_length_can_be_abandoned_and_the_encoder_reused()
    {
        var first = new Pipe();
        await using var writer = new ZstandardPipeWriter(first.Writer);
        Assert.Throws<ArgumentOutOfRangeException>(() => writer.SetSourceLength(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => writer.GetSpan(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => writer.Advance(1));
        Assert.Throws<InvalidOperationException>(() => writer.Reset(first.Writer));
        writer.SetSourceLength(7);
        writer.Write("short"u8);
        await Assert.ThrowsAsync<InvalidDataException>(() => writer.CompleteAsync().AsTask());
        await first.Writer.CompleteAsync();
        await first.Reader.CompleteAsync();

        var next = new Pipe();
        writer.Reset(next.Writer);
        writer.Write("ok"u8);
        await writer.CompleteAsync();
        await next.Writer.CompleteAsync();
        Assert.Equal("ok"u8.ToArray(), Decompress(await DrainAsync(next.Reader)));
        await next.Reader.CompleteAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Prefix_and_dictionary_interoperate_and_reset(bool usePrefix)
    {
        byte[] pattern = Bytes(12_000);
        byte[] payload = pattern[^3000..];
        using var dictionary = ZstandardDictionary.Create(pattern);
        var compression = new ZstandardCompressionOptions { AppendChecksum = true };
        var decompression = new ZstandardDecompressionOptions();
        if (!usePrefix)
        {
            compression.Dictionary = dictionary;
            decompression.Dictionary = dictionary;
        }

        var first = new Pipe();
        await using var writer = new ZstandardPipeWriter(first.Writer, compression, leaveOpen: false);
        if (usePrefix) writer.SetPrefix(pattern);
        await writer.WriteAsync(payload);
        await writer.CompleteAsync();
        byte[] encoded = await DrainAsync(first.Reader);
        await first.Reader.CompleteAsync();
        Assert.True(encoded.Length < 100);
        Assert.Equal(payload, Decompress(encoded, new ZstandardDecompressionOptions { Dictionary = dictionary }));

        byte[] concatenated = [.. encoded, .. encoded];
        using var reader = new ZstandardPipeReader(PipeReader.Create(Split(concatenated, 3)), decompression, leaveOpen: false);
        if (usePrefix) reader.SetPrefix(pattern);
        Assert.Equal(payload.Concat(payload), await DrainAsync(reader));
        Assert.Throws<InvalidOperationException>(() => reader.SetPrefix(pattern));
        reader.Complete();

        var second = new Pipe();
        writer.Reset(second.Writer);
        await writer.WriteAsync(payload);
        await writer.CompleteAsync();
        byte[] secondBytes = await DrainAsync(second.Reader);
        await second.Reader.CompleteAsync();
        if (usePrefix)
        {
            Assert.True(secondBytes.Length > payload.Length);
            Assert.Equal(payload, Decompress(secondBytes));
        }
        else
        {
            Assert.True(secondBytes.Length < 100);
        }
        reader.Reset(PipeReader.Create(new ReadOnlySequence<byte>(secondBytes)));
        Assert.Equal(payload, await DrainAsync(reader));
    }

    [Fact]
    public async Task Cancellation_while_waiting_and_cancel_pending_are_distinct()
    {
        var pipe = new Pipe();
        using var reader = new ZstandardPipeReader(pipe.Reader);
        using var cts = new CancellationTokenSource();
        Task<ReadResult> pending = reader.ReadAsync(cts.Token).AsTask();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(Timeout));
        Task<ReadResult> read = reader.ReadAsync().AsTask();
        reader.CancelPendingRead();
        ReadResult canceled = await read.WaitAsync(Timeout);
        Assert.True(canceled.IsCanceled);
        reader.AdvanceTo(canceled.Buffer.Start);
        await pipe.Writer.WriteAsync(Compress("later"u8.ToArray()));
        await pipe.Writer.CompleteAsync();
        Assert.Equal("later"u8.ToArray(), await DrainAsync(reader));
        await pipe.Reader.CompleteAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Caller_cancellation_during_backpressure_preserves_token_and_never_writes_a_trailer(bool manual)
    {
        var wire = new Pipe(new PipeOptions(pauseWriterThreshold: 64, resumeWriterThreshold: 32));
        await using var writer = new ZstandardPipeWriter(wire.Writer);
        using var source = new CancellationTokenSource();
        byte[] bytes = Bytes(4096);
        if (manual) writer.Write(bytes);
        Task<FlushResult> pending = (manual ? writer.FlushAsync(source.Token) : writer.WriteAsync(bytes, source.Token)).AsTask();
        Assert.False(pending.IsCompleted);
        source.Cancel();
        var canceled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(Timeout));
        Assert.Equal(source.Token, canceled.CancellationToken);
        Assert.Throws<InvalidOperationException>(() => writer.GetMemory());
        await writer.CompleteAsync();
        await wire.Writer.CompleteAsync();
        byte[] incomplete = await DrainAsync(wire.Reader);
        Assert.NotEmpty(incomplete);
        Assert.Throws<InvalidDataException>(() => Decompress(incomplete));
        await wire.Reader.CompleteAsync();

        var fresh = new Pipe();
        writer.Reset(fresh.Writer);
        await writer.WriteAsync(bytes);
        await writer.CompleteAsync();
        await fresh.Writer.CompleteAsync();
        Assert.Equal(bytes, Decompress(await DrainAsync(fresh.Reader)));
        await fresh.Reader.CompleteAsync();
    }

    [Fact]
    public async Task Writer_cancellation_does_not_complete_the_borrowed_pipe()
    {
        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 64, resumeWriterThreshold: 32));
        await using var writer = new ZstandardPipeWriter(pipe.Writer);
        Task<FlushResult> pending = writer.WriteAsync(Bytes(4096)).AsTask();
        Assert.False(pending.IsCompleted);
        writer.CancelPendingFlush();
        Assert.True((await pending.WaitAsync(Timeout)).IsCanceled);
        writer.Complete(new OperationCanceledException());
        await pipe.Reader.CompleteAsync();
        await pipe.Writer.CompleteAsync();
    }

    [Fact]
    public async Task Invalid_truncated_and_over_quota_documents_fail_and_reset()
    {
        byte[] one = Compress(Bytes(500));
        byte[] badChecksum = one.ToArray();
        badChecksum[^1] ^= 1;
        using var reader = new ZstandardPipeReader(PipeReader.Create(ReadOnlySequence<byte>.Empty),
            leaveOpen: false, maxDecompressedBytes: 999);
        await Assert.ThrowsAsync<InvalidDataException>(() => DrainAsync(reader));
        foreach (byte[] bytes in new byte[][] { [1, 2, 3, 4, 5], one[..^1], badChecksum, [.. one, .. one], [.. one, 0x28] })
        {
            reader.Complete();
            reader.Reset(PipeReader.Create(Split(bytes, 13)));
            await Assert.ThrowsAsync<InvalidDataException>(() => DrainAsync(reader));
        }
        reader.Complete();
        reader.Reset(PipeReader.Create(Split(one, 1)));
        Assert.Equal(Bytes(500), await DrainAsync(reader));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Xml_over_backpressured_pipes_round_trips_more_than_one_MiB(bool generated)
    {
        using var timeout = new CancellationTokenSource(Timeout);
        var wire = new Pipe(new PipeOptions(pauseWriterThreshold: 4096, resumeWriterThreshold: 2048));
        var model = new DirectoryDocument
        {
            Entries = Enumerable.Range(0, 8192).Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                " <β> & 😀 " + new string('x', 132)).ToList(),
        };
        Assert.True(XmlSerializer.SerializeToUtf8Bytes(model, DirectoryContext.Default).Length > 1024 * 1024);

        await using var writer = new ZstandardPipeWriter(wire.Writer, leaveOpen: false);
        using var reader = new ZstandardPipeReader(wire.Reader, leaveOpen: false, maxDecompressedBytes: 2 * 1024 * 1024);
        Task write = generated
            ? writer.SerializeAsync(model, DirectoryContext.Default, timeout.Token)
            : writer.SerializeAsync(model, cancellationToken: timeout.Token);
        DirectoryDocument? clone = generated
            ? await XmlSerializer.DeserializeAsync<DirectoryDocument>(reader, DirectoryContext.Default, timeout.Token)
            : await XmlSerializer.DeserializeAsync<DirectoryDocument>(reader, cancellationToken: timeout.Token);
        await write;
        Assert.NotNull(clone);
        Assert.Equal(model.Entries, clone.Entries);
    }

    [Fact]
    public async Task Cancellation_precedes_retained_data_and_does_not_leak_to_the_owner()
    {
        var wire = new Pipe();
        using var reader = new ZstandardPipeReader(wire.Reader);
        await wire.Writer.WriteAsync(Compress("<"u8.ToArray()));
        ReadResult first = await reader.ReadAsync();
        reader.AdvanceTo(first.Buffer.Start);
        reader.CancelPendingRead();
        Assert.True(reader.TryRead(out ReadResult canceled));
        Assert.True(canceled.IsCanceled);
        reader.AdvanceTo(canceled.Buffer.Start);
        ReadResult retained = await reader.ReadAsync();
        Assert.False(retained.IsCanceled);
        Assert.Equal("<"u8.ToArray(), retained.Buffer.ToArray());
        reader.AdvanceTo(retained.Buffer.Start, retained.Buffer.End);

        Task<ReadResult> pending = reader.ReadAsync().AsTask();
        Assert.False(pending.IsCompleted);
        reader.CancelPendingRead();
        ReadResult paused = await pending.WaitAsync(Timeout);
        Assert.True(paused.IsCanceled);
        reader.AdvanceTo(paused.Buffer.Start);
        Assert.True(reader.TryRead(out ReadResult retry));
        Assert.False(retry.IsCanceled);
        Assert.Equal("<"u8.ToArray(), retry.Buffer.ToArray());
        reader.AdvanceTo(retry.Buffer.End);

        reader.CancelPendingRead();
        reader.Complete();
        await wire.Writer.WriteAsync("next"u8.ToArray());
        ReadResult owned = await wire.Reader.ReadAsync();
        Assert.False(owned.IsCanceled);
        Assert.Equal("next"u8.ToArray(), owned.Buffer.ToArray());
        wire.Reader.AdvanceTo(owned.Buffer.End);
        await wire.Writer.CompleteAsync();
        await wire.Reader.CompleteAsync();
    }

    [Fact]
    public async Task A_canceled_partial_write_cannot_be_completed_as_a_shorter_frame()
    {
        var wire = new Pipe(new PipeOptions(pauseWriterThreshold: 64, resumeWriterThreshold: 32));
        await using var writer = new ZstandardPipeWriter(wire.Writer, flushThreshold: 1024);
        Task<FlushResult> write = writer.WriteAsync(Bytes(4096)).AsTask();
        Assert.False(write.IsCompleted);
        writer.CancelPendingFlush();
        Assert.True((await write.WaitAsync(Timeout)).IsCanceled);
        Assert.Throws<InvalidOperationException>(() => writer.GetMemory());
        await writer.CompleteAsync();
        await wire.Writer.CompleteAsync();
        byte[] prefix = await DrainAsync(wire.Reader);
        Assert.NotEmpty(prefix);
        Assert.Throws<InvalidDataException>(() => Decompress(prefix));
        await wire.Reader.CompleteAsync();
    }

    [Fact]
    public async Task Skippable_frames_and_exact_blocks_do_not_hide_a_following_document()
    {
        byte[] data = Bytes(2 * 16384);
        using var memory = new MemoryStream();
        using (var stream = new ZstandardStream(memory, CompressionLevel.Fastest, leaveOpen: true))
            stream.Write(data);
        byte[] frames = [.. memory.ToArray(), 0x50, 0x2a, 0x4d, 0x18, 2, 0, 0, 0, 42, 11, .. Compress(data)];
        using var reader = new ZstandardPipeReader(PipeReader.Create(Split(frames, 7)), leaveOpen: false);
        Assert.Equal(data.Concat(data), await DrainAsync(reader));
    }

    [Fact]
    public async Task Canceling_an_idle_flush_is_local_and_single_use()
    {
        var first = new Pipe();
        await using var writer = new ZstandardPipeWriter(first.Writer);
        writer.CancelPendingFlush();
        writer.Complete(new OperationCanceledException());
        Assert.False((await first.Writer.WriteAsync("owned"u8.ToArray())).IsCanceled);
        await first.Writer.CompleteAsync();
        Assert.Equal("owned"u8.ToArray(), await DrainAsync(first.Reader));
        await first.Reader.CompleteAsync();

        var next = new Pipe();
        writer.Reset(next.Writer);
        writer.CancelPendingFlush();
        writer.Write("next"u8);
        Assert.True((await writer.FlushAsync()).IsCanceled);
        Assert.False((await writer.FlushAsync()).IsCanceled);
        await writer.CompleteAsync();
        await next.Writer.CompleteAsync();
        Assert.Equal("next"u8.ToArray(), Decompress(await DrainAsync(next.Reader)));
        await next.Reader.CompleteAsync();
    }

    private static async Task<byte[]> DrainAsync(PipeReader reader)
    {
        using var timeout = new CancellationTokenSource(Timeout);
        using var output = new MemoryStream();
        while (true)
        {
            ReadResult next = await reader.ReadAsync(timeout.Token);
            foreach (ReadOnlyMemory<byte> part in next.Buffer) output.Write(part.Span);
            reader.AdvanceTo(next.Buffer.End);
            if (next.IsCompleted) return output.ToArray();
        }
    }

    private static ZstandardPipeReader Open(byte[] bytes) =>
        new(PipeReader.Create(new ReadOnlySequence<byte>(bytes)), leaveOpen: false);

    private static byte[] Bytes(int length)
    {
        byte[] values = new byte[length];
        new Random(1234).NextBytes(values);
        return values;
    }

    private static byte[] Compress(byte[] input)
    {
        using var stream = new MemoryStream();
        using (var encoder = new ZstandardStream(stream, new ZstandardCompressionOptions { AppendChecksum = true }, leaveOpen: true))
            encoder.Write(input);
        return stream.ToArray();
    }

    private static byte[] Decompress(byte[] bytes, ZstandardDecompressionOptions? options = null)
    {
        using var decoder = new ZstandardStream(new MemoryStream(bytes), options ?? new ZstandardDecompressionOptions());
        using var output = new MemoryStream();
        decoder.CopyTo(output);
        return output.ToArray();
    }

    private static ReadOnlySequence<byte> Split(byte[] bytes, int length)
    {
        var first = new Segment(default);
        Segment last = first;
        for (int i = 0; i < bytes.Length; i += length)
        {
            last = last.Add(bytes.AsMemory(i, Math.Min(length, bytes.Length - i)));
            if (i % 13 == 0) last = last.Add(default);
        }
        return new ReadOnlySequence<byte>(first, 0, last, last.Memory.Length);
    }

    private sealed class Segment : ReadOnlySequenceSegment<byte>
    {
        public Segment(ReadOnlyMemory<byte> data) => Memory = data;

        public Segment Add(ReadOnlyMemory<byte> data)
        {
            var next = new Segment(data) { RunningIndex = RunningIndex + Memory.Length };
            Next = next;
            return next;
        }
    }
}

[XmlRoot("Directory")]
public sealed class DirectoryDocument
{
    [XmlElement("Entry", IsUnwrapped = true)]
    public List<string> Entries { get; set; } = [];
}

[XmlSerializable(typeof(DirectoryDocument))]
public sealed partial class DirectoryContext : XmlSerializerContext;
