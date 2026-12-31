using System.Buffers;
using System.Globalization;
using System.IO.Compression;
using System.IO.Pipelines;
using System.Text;
using CoreXml.Serialization;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Compression.Tests;

public sealed class ZstandardSecurityAndStreamingTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    [Test]
    public async Task Decompression_bomb_fails_incrementally_without_exceeding_quota()
    {
        const int UncompressedSize = 8 * 1024 * 1024;
        const long Quota = 65_536;

        byte[] bombPayload = new byte[UncompressedSize];
        bombPayload.AsSpan().Fill((byte)'A');
        byte[] compressed = Compress(bombPayload);
        (compressed.Length < 4096).ShouldBeTrue($"Expected high compression ratio, got {compressed.Length} bytes.");

        using var timeout = new CancellationTokenSource(Timeout);
        using var reader = new ZstandardPipeReader(
            PipeReader.Create(new ReadOnlySequence<byte>(compressed)),
            leaveOpen: false,
            maxDecompressedBytes: Quota);

        long observed = 0;
        int reads = 0;
        await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidDataException>(async () =>
        {
            while (true)
            {
                ReadResult result = await reader.ReadAsync(timeout.Token);
                reads++;
                observed += result.Buffer.Length;
                (observed <= Quota).ShouldBeTrue($"Returned {observed} bytes, exceeding quota {Quota}.");
                reader.AdvanceTo(result.Buffer.End);
                if (result.IsCompleted) break;
            }
        });

        (observed <= Quota).ShouldBeTrue();
        (reads <= 8).ShouldBeTrue($"Expected bounded incremental reads, saw {reads}.");
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => reader.TryRead(out _));
    }
    [TestCase(20_000)]
    [TestCase(32_768)]
    [TestCase(40_961)]
    public async Task Single_frame_above_block_size_enforces_exact_quota_boundary(int payloadSize)
    {
        byte[] payload = RandomBytes(payloadSize, seed: payloadSize);
        byte[] compressed = Compress(payload);

        using (var exactReader = new ZstandardPipeReader(
            PipeReader.Create(Split(compressed, 17)),
            leaveOpen: false,
            maxDecompressedBytes: payloadSize))
        {
            byte[] actual = await DrainAsync(exactReader);
            actual.ShouldBe(payload);
        }

        using (var shortReader = new ZstandardPipeReader(
            PipeReader.Create(Split(compressed, 17)),
            leaveOpen: false,
            maxDecompressedBytes: payloadSize - 1))
        {
            long observed = 0;
            using var timeout = new CancellationTokenSource(Timeout);
            await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidDataException>(async () =>
            {
                while (true)
                {
                    ReadResult result = await shortReader.ReadAsync(timeout.Token);
                    observed += result.Buffer.Length;
                    (observed <= payloadSize - 1).ShouldBeTrue();
                    shortReader.AdvanceTo(result.Buffer.End);
                    if (result.IsCompleted) break;
                }
            });
            (observed <= payloadSize - 1).ShouldBeTrue();
        }
    }

    [Test]
    public async Task Zero_and_negative_max_decompressed_bytes_boundaries_are_enforced()
    {
        byte[] emptyFrame = Compress([]);
        byte[] oneByteFrame = Compress([0x41]);

        using (var emptyReader = new ZstandardPipeReader(
            PipeReader.Create(new ReadOnlySequence<byte>(emptyFrame)),
            leaveOpen: false,
            maxDecompressedBytes: 0))
        {
            (await DrainAsync(emptyReader)).ShouldBeEmpty();
        }

        using (var oneByteReader = new ZstandardPipeReader(
            PipeReader.Create(new ReadOnlySequence<byte>(oneByteFrame)),
            leaveOpen: false,
            maxDecompressedBytes: 0))
        {
            await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidDataException>(() => DrainAsync(oneByteReader));
        }

        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() =>
            new ZstandardPipeReader(PipeReader.Create(ReadOnlySequence<byte>.Empty), maxDecompressedBytes: -1));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() =>
            new ZstandardPipeReader(PipeReader.Create(ReadOnlySequence<byte>.Empty), maxDecompressedBytes: long.MinValue));
    }

    [Test]
    public async Task MaxWindowLog2_rejects_frames_requiring_a_larger_window()
    {
        byte[] payload = RandomBytes(256 * 1024, seed: 77);
        byte[] compressed;
        using (var memory = new MemoryStream())
        {
            var compressionOptions = new ZstandardCompressionOptions
            {
                WindowLog2 = 18,
                AppendChecksum = true,
            };
            using (var stream = new ZstandardStream(memory, compressionOptions, leaveOpen: true))
                stream.Write(payload);
            compressed = memory.ToArray();
        }

        using (var strictReader = new ZstandardPipeReader(
            PipeReader.Create(new ReadOnlySequence<byte>(compressed)),
            new ZstandardDecompressionOptions { MaxWindowLog2 = 10 },
            leaveOpen: false))
        {
            await ShouldlyTestExtensions.ShouldThrowExactAsync<IOException>(() => DrainAsync(strictReader));
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => strictReader.TryRead(out _));
        }

        using (var permissiveReader = new ZstandardPipeReader(
            PipeReader.Create(new ReadOnlySequence<byte>(compressed)),
            new ZstandardDecompressionOptions { MaxWindowLog2 = 20 },
            leaveOpen: false))
        {
            (await DrainAsync(permissiveReader)).ShouldBe(payload);
        }

        // Default options = null bounds MaxWindowLog2 to 24 (16 MiB), rejecting frames declaring a 32 MiB (2^25) window.
        byte[] largeWindowCompressed;
        using (var memory25 = new MemoryStream())
        {
            var opts25 = new ZstandardCompressionOptions
            {
                WindowLog2 = 25,
                AppendChecksum = true,
            };
            using (var stream25 = new ZstandardStream(memory25, opts25, leaveOpen: true))
                stream25.Write(payload);
            largeWindowCompressed = memory25.ToArray();
        }

        using (var defaultReader = new ZstandardPipeReader(
            PipeReader.Create(new ReadOnlySequence<byte>(largeWindowCompressed)),
            options: null,
            leaveOpen: false))
        {
            await ShouldlyTestExtensions.ShouldThrowExactAsync<IOException>(() => DrainAsync(defaultReader));
        }

        using (var explicit25Reader = new ZstandardPipeReader(
            PipeReader.Create(new ReadOnlySequence<byte>(largeWindowCompressed)),
            new ZstandardDecompressionOptions { MaxWindowLog2 = 25 },
            leaveOpen: false))
        {
            (await DrainAsync(explicit25Reader)).ShouldBe(payload);
        }
    }

    [Test]
    public async Task Truncated_corrupt_and_faulted_frames_block_reads_until_complete_and_reset()
    {
        byte[] firstPayload = RandomBytes(24_000, seed: 11);
        byte[] firstFrame = Compress(firstPayload);
        byte[] multiBlockPayload = RandomBytes(200_000, seed: 22);
        byte[] multiBlockFrame = Compress(multiBlockPayload);

        byte[] corruptMiddle = multiBlockFrame.ToArray();
        corruptMiddle[corruptMiddle.Length / 2] ^= 0xFF;
        corruptMiddle[(corruptMiddle.Length / 2) + 1] ^= 0x5A;

        byte[] truncatedSkippable = [0x50, 0x2A, 0x4D, 0x18, 10, 0, 0, 0, 1, 2, 3];
        byte[] validFollowedByTruncatedSkippable = [.. firstFrame, .. truncatedSkippable];
        byte[] validFollowedByTruncatedSecond = [.. firstFrame, .. firstFrame[..(firstFrame.Length / 2)]];
        byte[] validFollowedByCorruptSecond = [.. firstFrame, 0x28, 0xB5, 0x2F, 0xFD, 0xFF, 0xFF, 0xFF];

        byte[][] malformedCases =
        [
            [0x28],
            [0x28, 0xB5],
            [0x28, 0xB5, 0x2F],
            [0x28, 0xB5, 0x2F, 0xFD],
            multiBlockFrame[..(multiBlockFrame.Length / 2)],
            truncatedSkippable,
            corruptMiddle,
            validFollowedByTruncatedSkippable,
            validFollowedByTruncatedSecond,
            validFollowedByCorruptSecond,
        ];

        using var reader = new ZstandardPipeReader(
            PipeReader.Create(new ReadOnlySequence<byte>(malformedCases[0])),
            leaveOpen: false);

        for (int i = 0; i < malformedCases.Length; i++)
        {
            if (i > 0)
            {
                reader.Complete();
                reader.Reset(PipeReader.Create(Split(malformedCases[i], 7)));
            }

            await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidDataException>(() => DrainAsync(reader));

            // Faulted state must reject further reads and configuration until Complete + Reset.
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => reader.TryRead(out _));
            await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() => reader.ReadAsync().AsTask());
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => reader.SetPrefix("abc"u8.ToArray()));
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => reader.Reset(PipeReader.Create(new ReadOnlySequence<byte>(firstFrame))));
        }

        // Clean recovery after Complete + Reset.
        reader.Complete();
        reader.Reset(PipeReader.Create(Split(firstFrame, 5)));
        (await DrainAsync(reader)).ShouldBe(firstPayload);
        await reader.CompleteAsync();
    }
    [TestCase(1)]
    [TestCase(7)]
    public async Task Live_async_pipe_chunking_crosses_headers_skippable_frames_and_block_boundaries(int chunkSize)
    {
        byte[] part1 = RandomBytes(40_000, seed: 31);
        byte[] part2 = RandomBytes(40_000, seed: 32);
        byte[] skippableBefore = [0x50, 0x2A, 0x4D, 0x18, 4, 0, 0, 0, 0xDE, 0xAD, 0xBE, 0xEF];
        byte[] skippableBetween = [0x51, 0x2A, 0x4D, 0x18, 3, 0, 0, 0, 1, 2, 3];
        byte[] skippableAfter = [0x5F, 0x2A, 0x4D, 0x18, 0, 0, 0, 0];

        byte[] wireBytes = [.. skippableBefore, .. Compress(part1), .. skippableBetween, .. Compress(part2), .. skippableAfter];
        byte[] expected = [.. part1, .. part2];

        using var timeout = new CancellationTokenSource(Timeout);
        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 128, resumeWriterThreshold: 64, useSynchronizationContext: false));
        using var reader = new ZstandardPipeReader(pipe.Reader, leaveOpen: false);

        Task producer = Task.Run(async () =>
        {
            for (int offset = 0; offset < wireBytes.Length; offset += chunkSize)
            {
                int count = Math.Min(chunkSize, wireBytes.Length - offset);
                await pipe.Writer.WriteAsync(wireBytes.AsMemory(offset, count), timeout.Token);
                await Task.Yield();
            }
            await pipe.Writer.CompleteAsync();
        }, timeout.Token);

        byte[] actual = await DrainAsync(reader);
        await producer.WaitAsync(timeout.Token);
        await reader.CompleteAsync();
        actual.ShouldBe(expected);
    }

    [Test]
    public async Task Reader_guards_disposal_pending_reads_invalid_advance_and_exception_propagation()
    {
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => new ZstandardPipeReader(null!));

        // 1. Dispose / Complete / CompleteAsync while a ReadAsync is pending must throw InvalidOperationException.
        var pendingPipe = new Pipe();
        using var pendingReader = new ZstandardPipeReader(pendingPipe.Reader, leaveOpen: false);
        using var cts = new CancellationTokenSource();
        Task<ReadResult> pendingRead = pendingReader.ReadAsync(cts.Token).AsTask();
        pendingRead.IsCompleted.ShouldBeFalse();

        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => pendingReader.Dispose());
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => pendingReader.Complete());
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => _ = pendingReader.CompleteAsync());
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => pendingReader.TryRead(out _));

        cts.Cancel();
        await Should.ThrowAsync<OperationCanceledException>(() => pendingRead.WaitAsync(Timeout));
        pendingReader.Dispose();
        pendingReader.Dispose(); // Idempotent.

        // 2. Post-Dispose operations throw ObjectDisposedException.
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => pendingReader.TryRead(out _));
        await ShouldlyTestExtensions.ShouldThrowExactAsync<ObjectDisposedException>(() => pendingReader.ReadAsync().AsTask());
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => pendingReader.Reset(PipeReader.Create(ReadOnlySequence<byte>.Empty)));
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => pendingReader.SetPrefix("x"u8.ToArray()));
        await pendingPipe.Writer.CompleteAsync();

        // 3. Invalid / reversed AdvanceTo throws.
        byte[] sample = Compress("0123456789ABCDEF"u8.ToArray());
        using var advanceReader = new ZstandardPipeReader(
            PipeReader.Create(new ReadOnlySequence<byte>(sample)),
            leaveOpen: false);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => advanceReader.AdvanceTo(default));
        advanceReader.TryRead(out ReadResult read).ShouldBeTrue();
        SequencePosition pos2 = read.Buffer.GetPosition(2);
        SequencePosition pos6 = read.Buffer.GetPosition(6);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => advanceReader.AdvanceTo(pos6, pos2));

        var foreign = new ReadOnlySequence<byte>(new byte[16]);
        Should.Throw<Exception>(() => advanceReader.AdvanceTo(foreign.GetPosition(4)));

        advanceReader.AdvanceTo(read.Buffer.End);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => advanceReader.AdvanceTo(read.Buffer.End));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => advanceReader.Reset(null!));
        advanceReader.Complete();

        // 4. leaveOpen: false propagates Complete(exception) and CompleteAsync(exception) to underlying source.
        var spySync = new SpyPipeReader();
        var boomSync = new IOException("sync reader failure");
        using (var r = new ZstandardPipeReader(spySync, leaveOpen: false))
        {
            r.Complete(boomSync);
        }
        spySync.Completed.ShouldBeTrue();
        spySync.CompletedException.ShouldBeSameAs(boomSync);

        var spyAsync = new SpyPipeReader();
        var boomAsync = new IOException("async reader failure");
        using (var r = new ZstandardPipeReader(spyAsync, leaveOpen: false))
        {
            await r.CompleteAsync(boomAsync);
        }
        spyAsync.Completed.ShouldBeTrue();
        spyAsync.CompletedException.ShouldBeSameAs(boomAsync);

        // 5. leaveOpen: true does not complete the underlying source.
        var spyOpen = new SpyPipeReader();
        using (var r = new ZstandardPipeReader(spyOpen, leaveOpen: true))
        {
            await r.CompleteAsync(boomAsync);
        }
        spyOpen.Completed.ShouldBeFalse();
    }

    [Test]
    public async Task Writer_guards_ctor_disposal_source_length_overflow_and_exception_propagation()
    {
        var pipe = new Pipe();
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => new ZstandardPipeWriter(null!));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new ZstandardPipeWriter(pipe.Writer, flushThreshold: 0));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new ZstandardPipeWriter(pipe.Writer, flushThreshold: -16));

        // SetSourceLength overflow throws InvalidDataException.
        using (var lengthWriter = new ZstandardPipeWriter(pipe.Writer, leaveOpen: true))
        {
            lengthWriter.SetSourceLength(4);
            ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => lengthWriter.Write("12345"u8));
            await lengthWriter.CompleteAsync();
        }
        await pipe.Writer.CompleteAsync();
        await pipe.Reader.CompleteAsync();

        // Sync Dispose post-disposal guards.
        var syncPipe = new Pipe();
        var syncWriter = new ZstandardPipeWriter(syncPipe.Writer, leaveOpen: false);
        syncWriter.Dispose();
        syncWriter.Dispose();
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => syncWriter.GetMemory());
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => syncWriter.GetSpan());
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => syncWriter.Advance(0));
        await ShouldlyTestExtensions.ShouldThrowExactAsync<ObjectDisposedException>(() => syncWriter.WriteAsync("a"u8.ToArray()).AsTask());
        await ShouldlyTestExtensions.ShouldThrowExactAsync<ObjectDisposedException>(() => syncWriter.FlushAsync().AsTask());
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => syncWriter.SetSourceLength(1));
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => syncWriter.SetPrefix(default));
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => syncWriter.Reset(syncPipe.Writer));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => syncWriter.SerializeAsync(new DirectoryDocument(), DirectoryContext.Default));
        await syncPipe.Reader.CompleteAsync();

        // Async DisposeAsync post-disposal guards.
        var asyncPipe = new Pipe();
        var asyncWriter = new ZstandardPipeWriter(asyncPipe.Writer, leaveOpen: false);
        await asyncWriter.DisposeAsync();
        await asyncWriter.DisposeAsync();
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => asyncWriter.GetMemory());
        await ShouldlyTestExtensions.ShouldThrowExactAsync<ObjectDisposedException>(() => asyncWriter.FlushAsync().AsTask());
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => asyncWriter.Reset(null!));
        await asyncPipe.Reader.CompleteAsync();

        // leaveOpen: false propagates exception on Complete and CompleteAsync; leaveOpen: true does not.
        var exSync = new InvalidOperationException("writer sync failure");
        var destSync = new Pipe();
        using (var w = new ZstandardPipeWriter(destSync.Writer, leaveOpen: false))
        {
            w.Complete(exSync);
        }
        var observedSync = await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() => destSync.Reader.ReadAsync().AsTask());
        observedSync.ShouldBeSameAs(exSync);
        await destSync.Reader.CompleteAsync();

        var exAsync = new InvalidOperationException("writer async failure");
        var destAsync = new Pipe();
        await using (var w = new ZstandardPipeWriter(destAsync.Writer, leaveOpen: false))
        {
            await w.CompleteAsync(exAsync);
        }
        var observedAsync = await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() => destAsync.Reader.ReadAsync().AsTask());
        observedAsync.ShouldBeSameAs(exAsync);
        await destAsync.Reader.CompleteAsync();

        var spyOpen = new SpyPipeWriter();
        await using (var w = new ZstandardPipeWriter(spyOpen, leaveOpen: true))
        {
            await w.CompleteAsync(exAsync);
        }
        spyOpen.Completed.ShouldBeFalse();
    }

    [Test]
    public async Task Writer_serialize_failure_and_cancellation_abort_frame_cleanly()
    {
        // Null context guard.
        var nullCtxPipe = new Pipe();
        await using (var w = new ZstandardPipeWriter(nullCtxPipe.Writer, leaveOpen: false))
        {
            await ShouldlyTestExtensions.ShouldThrowExactAsync<ArgumentNullException>(() => w.SerializeAsync(new DirectoryDocument(), (XmlSerializerContext)null!));
        }
        await nullCtxPipe.Reader.CompleteAsync();

        // Throwing property getter during reflection SerializeAsync.
        var reflectionPipe = new Pipe();
        await using (var w = new ZstandardPipeWriter(reflectionPipe.Writer, leaveOpen: false))
        {
            var err = await ShouldlyTestExtensions.ShouldThrowExactAsync<System.Reflection.TargetInvocationException>(() => w.SerializeAsync(new ThrowingModel()));
            err.InnerException.ShouldBeOfType<InvalidOperationException>();
            err.InnerException.Message.ShouldContain("boom",Case.Sensitive);
        }
        await ShouldlyTestExtensions.ShouldThrowExactAsync<System.Reflection.TargetInvocationException>(() => DrainAsync(reflectionPipe.Reader));
        await reflectionPipe.Reader.CompleteAsync();

        // Throwing property getter during source-generated context SerializeAsync.
        var contextPipe = new Pipe();
        await using (var w = new ZstandardPipeWriter(contextPipe.Writer, leaveOpen: false))
        {
            var err = await Assert.ThrowsAsync<InvalidOperationException>(() => w.SerializeAsync(new ThrowingModel(), ThrowingModelContext.Default));
            err.Message.ShouldContain("boom", Case.Sensitive);
        }
        await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() => DrainAsync(contextPipe.Reader));
        await contextPipe.Reader.CompleteAsync();

        // Pre-canceled SerializeAsync aborts frame cleanly.
        var canceledPipe = new Pipe();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await using (var w = new ZstandardPipeWriter(canceledPipe.Writer, leaveOpen: false))
        {
            await Should.ThrowAsync<OperationCanceledException>(() =>
                w.SerializeAsync(new DirectoryDocument { Entries = ["a"] }, DirectoryContext.Default, cts.Token));
        }
        await Should.ThrowAsync<OperationCanceledException>(() => DrainAsync(canceledPipe.Reader));
        await canceledPipe.Reader.CompleteAsync();
    }

    [Test]
    public async Task Writer_handles_early_reader_close_mid_write_and_on_complete()
    {
        // 1. Mid-write (multi-chunk WriteAsync where destination signals IsCompleted on first flush).
        var midWriteSpy = new SpyPipeWriter { FlushResultToReturn = new FlushResult(isCanceled: false, isCompleted: true) };
        await using (var w = new ZstandardPipeWriter(midWriteSpy, leaveOpen: false, flushThreshold: 64))
        {
            FlushResult result = await w.WriteAsync(RandomBytes(256, seed: 55));
            result.IsCompleted.ShouldBeTrue();
            midWriteSpy.Completed.ShouldBeTrue();
            midWriteSpy.CompletedException.ShouldBeOfType<IOException>();
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => w.GetMemory());
        }

        // 2. Single-chunk FlushAsync sees IsCompleted, then CompleteAsync throws IOException.
        var completeSpy = new SpyPipeWriter { FlushResultToReturn = new FlushResult(isCanceled: false, isCompleted: true) };
        await using (var w = new ZstandardPipeWriter(completeSpy, leaveOpen: false))
        {
            w.Write("hello"u8);
            FlushResult flushed = await w.FlushAsync();
            flushed.IsCompleted.ShouldBeTrue();
            await ShouldlyTestExtensions.ShouldThrowExactAsync<IOException>(() => w.CompleteAsync().AsTask());
        }
        completeSpy.Completed.ShouldBeTrue();
        completeSpy.CompletedException.ShouldBeOfType<IOException>();

        // 3. Real Pipe where reader closes early before writer completes.
        var realPipe = new Pipe();
        await realPipe.Reader.CompleteAsync();
        await using (var w = new ZstandardPipeWriter(realPipe.Writer, leaveOpen: false, flushThreshold: 64))
        {
            FlushResult result = await w.WriteAsync(RandomBytes(32, seed: 56));
            result.IsCompleted.ShouldBeTrue();
            await ShouldlyTestExtensions.ShouldThrowExactAsync<IOException>(() => w.CompleteAsync().AsTask());
        }
    }

    [Test]
    public void Dictionary_and_builder_boundaries_validate_arguments_and_disposal()
    {
        // ZstdXmlDictionary.ForHttp boundaries: < 8, == 8, == 4 MiB, > 4 MiB, trained magic.
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => ZstdXmlDictionary.ForHttp([]));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => ZstdXmlDictionary.ForHttp(new byte[7]));

        ZstdXmlDictionary exactMin = ZstdXmlDictionary.ForHttp("12345678"u8);
        exactMin.Length.ShouldBe(8);
        exactMin.Id.ShouldBeNull();
        exactMin.AvailableDictionary.ShouldNotBeNull();

        byte[] maxBytes = new byte[4 * 1024 * 1024];
        maxBytes.AsSpan().Fill((byte)'X');
        ZstdXmlDictionary exactMax = ZstdXmlDictionary.ForHttp(maxBytes);
        exactMax.Length.ShouldBe(4 * 1024 * 1024);

        byte[] overMax = new byte[(4 * 1024 * 1024) + 1];
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => ZstdXmlDictionary.ForHttp(overMax));

        byte[] trainedMagic = [0x37, 0xA4, 0x30, 0xEC, 1, 2, 3, 4];
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => ZstdXmlDictionary.ForHttp(trainedMagic));

        // ZstdXmlDictionary.Train invalid arguments.
        byte[] sampleBytes = "<Entry>sample</Entry>"u8.ToArray();
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => ZstdXmlDictionary.Train(null!, sampleBytes, [sampleBytes.Length]));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => ZstdXmlDictionary.Train("", sampleBytes, [sampleBytes.Length]));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => ZstdXmlDictionary.Train("   ", sampleBytes, [sampleBytes.Length]));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => ZstdXmlDictionary.Train("id", sampleBytes, [sampleBytes.Length], capacity: 32_767));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => ZstdXmlDictionary.Train("id", sampleBytes, [sampleBytes.Length], capacity: 65_537));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => ZstdXmlDictionary.Train("id", sampleBytes, [0, sampleBytes.Length]));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => ZstdXmlDictionary.Train("id", sampleBytes, [-1]));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => ZstdXmlDictionary.Train("id", [], []));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => ZstdXmlDictionary.Train("id", sampleBytes, [sampleBytes.Length - 1]));

        // ZstdXmlDirectoryBuilder header/footer/fragment/page/disposal boundaries.
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new ZstdXmlDirectoryBuilder<int>([], "</D>"u8));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new ZstdXmlDirectoryBuilder<int>("<D>"u8, []));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new ZstdXmlDirectoryBuilder<int>(overMax, "</D>"u8));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new ZstdXmlDirectoryBuilder<int>("<D>"u8, overMax));

        using var builder = new ZstdXmlDirectoryBuilder<int>("<D>"u8, "</D>"u8);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => builder.Add(1, []));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => builder.Add(1, overMax));
        // Failed Add must roll back the key so key 1 remains available.
        builder.Add(1, "<E>ok</E>"u8);

        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => builder.AddPage(2, []));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => builder.AddPage(2, [ReadOnlyMemory<byte>.Empty]));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => builder.AddPage(2, [maxBytes, "<E/>"u8.ToArray()]));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => builder.SetEmptyDocument([]));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => builder.SetEmptyDocument(overMax));

        using var store = builder.Build(1);
        store.Count.ShouldBe(1);
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => builder.Build(2));
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => builder.Add(2, "<E/>"u8));
        Assert.Throws<ObjectDisposedException>(() => builder.Add(2, new Entry { Value = "x" }, EntryContext.Default));
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => builder.AddPage(2, ["<E/>"u8.ToArray()]));
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => builder.SetEmptyDocument("<D/>"u8));
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task Directory_store_handles_more_than_four_concurrent_decompressed_writers(bool useDictionary)
    {
        const int ConcurrentCount = 8; // Exceeds MaxIdle = 4 to exercise overflow decoder disposal.
        ZstdXmlDictionary? dictionary = useDictionary
            ? ZstdXmlDictionary.ForHttp(Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("<Entry>pooled decoder test</Entry>", 200))))
            : null;

        using var builder = new ZstdXmlDirectoryBuilder<int>("<Directory>"u8, "</Directory>"u8, dictionary);
        var expectedBuilder = new StringBuilder("<Directory>");
        for (int i = 0; i < 60; i++)
        {
            string entry = string.Format(CultureInfo.InvariantCulture, "<Entry>item-{0}-payload</Entry>", i);
            builder.Add(i, Encoding.UTF8.GetBytes(entry));
            expectedBuilder.Append(entry);
        }
        expectedBuilder.Append("</Directory>");
        byte[] expected = Encoding.UTF8.GetBytes(expectedBuilder.ToString());

        using var store = builder.Build(1);
        using var timeout = new CancellationTokenSource(Timeout);

        // Hold all 8 WriteDecompressedAsync calls simultaneously in flight while each owns a rented Decoder.
        int entered = 0;
        var allEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        Task<byte[]>[] tasks = Enumerable.Range(0, ConcurrentCount).Select(async _ =>
        {
            var writer = new GatedMemoryPipeWriter(() =>
            {
                if (Interlocked.Increment(ref entered) == ConcurrentCount)
                    allEntered.TrySetResult();
                return release.Task;
            });
            await store.WriteDecompressedAsync(writer, timeout.Token);
            return writer.ToArray();
        }).ToArray();

        await allEntered.Task.WaitAsync(timeout.Token);
        release.SetResult();

        byte[][] results = await Task.WhenAll(tasks).WaitAsync(timeout.Token);
        foreach (byte[] actual in results)
            actual.ShouldBe(expected);

        // Subsequent decode reuses the retained idle pool cleanly.
        var verifyWriter = new GatedMemoryPipeWriter(null);
        await store.WriteDecompressedAsync(verifyWriter, timeout.Token);
        verifyWriter.ToArray().ShouldBe(expected);
    }

    [Test]
    public async Task Concatenated_empty_frames_exceeding_cap_fail_deterministically()
    {
        byte[] emptyFrame = CompressWithoutChecksum([]);
        emptyFrame.Length.ShouldBe(9);

        byte[] thousandEmpty = new byte[emptyFrame.Length * 1_000];
        for (int i = 0; i < 1_000; i++)
            emptyFrame.CopyTo(thousandEmpty, i * emptyFrame.Length);

        using var timeout = new CancellationTokenSource(Timeout);
        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 128, resumeWriterThreshold: 64, useSynchronizationContext: false));
        using var reader = new ZstandardPipeReader(pipe.Reader, leaveOpen: false, maxDecompressedBytes: 1024);

        Task producer = Task.Run(async () =>
        {
            try
            {
                for (int off = 0; off < thousandEmpty.Length; off += 256)
                {
                    int len = Math.Min(256, thousandEmpty.Length - off);
                    await pipe.Writer.WriteAsync(thousandEmpty.AsMemory(off, len), timeout.Token);
                }
                await pipe.Writer.CompleteAsync();
            }
            catch (Exception)
            {
                // Consumer completes pipe early on failure.
            }
        }, timeout.Token);

        InvalidDataException ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidDataException>(() => DrainAsync(reader));
        ex.Message.ShouldBe("Too many consecutive empty Zstandard frames.");
        reader.Complete();
        await producer.WaitAsync(timeout.Token);
    }

    [Test]
    public async Task Large_skippable_frame_exceeding_zero_output_cap_fails_with_bounded_reads()
    {
        const int skippablePayloadSize = 1024 * 1024;
        byte[] frame = BuildSkippableFrame(skippablePayloadSize);

        using var timeout = new CancellationTokenSource(Timeout);
        var countingReader = new ChunkedCountingPipeReader(frame, chunkSize: 1024);
        using var reader = new ZstandardPipeReader(countingReader, leaveOpen: false, maxDecompressedBytes: 1024);

        InvalidDataException ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidDataException>(() => DrainAsync(reader));
        ex.Message.ShouldBe("Zero-output Zstandard input exceeded its byte limit.");
        (countingReader.BytesRead <= 8192).ShouldBeTrue($"Expected bounded compressed consumption <= 8192, saw {countingReader.BytesRead}");
    }

    [Test]
    public async Task Alternating_valid_and_zero_output_frames_cannot_bypass_cap()
    {
        byte[] oneByteFrame = CompressWithoutChecksum([0x41]);
        byte[] emptyFrame = CompressWithoutChecksum([]);
        emptyFrame.Length.ShouldBe(9);

        // 1. Alternating 1-byte valid frames + 128 KiB skippable frames on 4-arg ctor (maxDecompressedBytes = 1 MiB)
        byte[] skippable128K = BuildSkippableFrame(128 * 1024);
        using var ms1 = new MemoryStream();
        for (int i = 0; i < 12; i++)
        {
            ms1.Write(oneByteFrame);
            ms1.Write(skippable128K);
        }
        using (var reader1 = new ZstandardPipeReader(
            PipeReader.Create(Split(ms1.ToArray(), 4096)),
            leaveOpen: false,
            maxDecompressedBytes: 1024 * 1024))
        {
            InvalidDataException ex1 = await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidDataException>(() => DrainAsync(reader1));
            ex1.Message.ShouldBe("Zero-output Zstandard input exceeded its byte limit.");
        }

        // 2. Alternating 1-byte valid frames + 16 empty frames (resets consecutive counter, caught by cumulative zero-output cap)
        using var ms2 = new MemoryStream();
        for (int i = 0; i < 40; i++)
        {
            ms2.Write(oneByteFrame);
            for (int e = 0; e < 16; e++)
                ms2.Write(emptyFrame);
        }
        using (var reader2 = new ZstandardPipeReader(
            PipeReader.Create(Split(ms2.ToArray(), 128)),
            leaveOpen: false,
            maxDecompressedBytes: 4096))
        {
            InvalidDataException ex2 = await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidDataException>(() => DrainAsync(reader2));
            ex2.Message.ShouldBe("Zero-output Zstandard input exceeded its byte limit.");
        }
    }

    [Test]
    public async Task Explicit_maxCompressedBytes_overload_enforces_bounds_and_validates_arguments()
    {
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() =>
            new ZstandardPipeReader(PipeReader.Create(ReadOnlySequence<byte>.Empty), options: null, leaveOpen: true, maxDecompressedBytes: 1024, maxCompressedBytes: -1));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() =>
            new ZstandardPipeReader(PipeReader.Create(ReadOnlySequence<byte>.Empty), options: null, leaveOpen: true, maxDecompressedBytes: 1024, maxCompressedBytes: long.MinValue));

        byte[] payload = RandomBytes(8192, seed: 916);
        byte[] compressed = Compress(payload);

        using (var exactReader = new ZstandardPipeReader(
            PipeReader.Create(Split(compressed, 512)),
            options: null,
            leaveOpen: false,
            maxDecompressedBytes: payload.Length,
            maxCompressedBytes: compressed.Length))
        {
            (await DrainAsync(exactReader)).ShouldBe(payload);
        }

        using (var tightReader = new ZstandardPipeReader(
            PipeReader.Create(Split(compressed, 512)),
            options: null,
            leaveOpen: false,
            maxDecompressedBytes: payload.Length,
            maxCompressedBytes: compressed.Length - 1))
        {
            InvalidDataException ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidDataException>(() => DrainAsync(tightReader));
            ex.Message.ShouldBe("The compressed byte limit was exceeded.");
        }
    }

    [Test]
    public async Task Reset_clears_empty_frame_compressed_and_zero_output_counters_cleanly()
    {
        byte[] emptyFrame = CompressWithoutChecksum([]);
        byte[] payload = RandomBytes(64, seed: 42);
        byte[] validFrame = Compress(payload);

        // 16 empty frames (144 bytes) + validFrame (~77 bytes) = ~221 bytes < 300 maxCompressedBytes
        using var ms = new MemoryStream();
        for (int i = 0; i < 16; i++)
            ms.Write(emptyFrame);
        ms.Write(validFrame);
        byte[] wire = ms.ToArray();
        (wire.Length is > 150 and <= 300).ShouldBeTrue();

        using var reader = new ZstandardPipeReader(
            PipeReader.Create(new ReadOnlySequence<byte>(wire)),
            options: null,
            leaveOpen: false,
            maxDecompressedBytes: 4096,
            maxCompressedBytes: 300);

        (await DrainAsync(reader)).ShouldBe(payload);
        reader.Complete();

        // After Reset, another 16 empty frames + validFrame (total across both runs > 300 and > 16 empty frames) MUST succeed.
        reader.Reset(PipeReader.Create(new ReadOnlySequence<byte>(wire)));
        (await DrainAsync(reader)).ShouldBe(payload);
        reader.Complete();
    }

    [Test]
    public async Task Positive_parity_empty_skippable_and_multi_megabyte_incompressible_small_chunks_succeed()
    {
        // 1. Single empty frame with maxDecompressedBytes: 0
        byte[] emptyFrame = CompressWithoutChecksum([]);
        using (var emptyReader = new ZstandardPipeReader(
            PipeReader.Create(new ReadOnlySequence<byte>(emptyFrame)),
            leaveOpen: false,
            maxDecompressedBytes: 0))
        {
            (await DrainAsync(emptyReader)).ShouldBeEmpty();
        }

        // 2. Normal multi-frame stream with <= 16 small metadata skippable frames
        byte[] part1 = RandomBytes(4096, seed: 101);
        byte[] part2 = RandomBytes(4096, seed: 102);
        byte[] smallSkippable = BuildSkippableFrame(64);
        using var multiMs = new MemoryStream();
        for (int i = 0; i < 8; i++)
            multiMs.Write(smallSkippable);
        multiMs.Write(Compress(part1));
        for (int i = 0; i < 8; i++)
            multiMs.Write(smallSkippable);
        multiMs.Write(Compress(part2));

        byte[] expectedMulti = [.. part1, .. part2];
        using (var multiReader = new ZstandardPipeReader(
            PipeReader.Create(Split(multiMs.ToArray(), 31)),
            leaveOpen: false,
            maxDecompressedBytes: 16 * 1024))
        {
            (await DrainAsync(multiReader)).ShouldBe(expectedMulti);
        }

        // 3. > 1 MiB incompressible stream fed in small 4 KiB chunks succeeds cleanly
        byte[] incompressible = RandomBytes((3 * 1024 * 1024) / 2, seed: 2026);
        byte[] compressedIncompressible = Compress(incompressible);
        (compressedIncompressible.Length >= incompressible.Length).ShouldBeTrue();

        using var largeReader = new ZstandardPipeReader(
            PipeReader.Create(Split(compressedIncompressible, 4096)),
            leaveOpen: false,
            maxDecompressedBytes: 4 * 1024 * 1024);
        (await DrainAsync(largeReader)).ShouldBe(incompressible);
    }

    [Test]
    public async Task Tampered_frame_content_size_declared_larger_smaller_or_one_gib_fails_closed_without_quota_bypass()
    {
        byte[] actualPayload = Encoding.ASCII.GetBytes("0123456789ABCDEF"); // 16 bytes

        // Positive control: exact declared Frame_Content_Size decodes cleanly.
        byte[] validFrame = BuildRawZstdFrameWithDeclaredContentSize(actualPayload, (uint)actualPayload.Length);
        using (var okReader = new ZstandardPipeReader(
            PipeReader.Create(new ReadOnlySequence<byte>(validFrame)),
            leaveOpen: false,
            maxDecompressedBytes: 1024))
        {
            (await DrainAsync(okReader)).ShouldBe(actualPayload);
        }

        // Case A: Declared Frame_Content_Size > actual decoded payload (1024 vs 16).
        byte[] declaredLarger = BuildRawZstdFrameWithDeclaredContentSize(actualPayload, 1024);
        using (var largerReader = new ZstandardPipeReader(
            PipeReader.Create(Split(declaredLarger, 5)),
            leaveOpen: false,
            maxDecompressedBytes: 4096))
        {
            await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidDataException>(() => DrainAsync(largerReader));
        }

        // Case B: Declared Frame_Content_Size < actual decoded payload (4 vs 16).
        byte[] declaredSmaller = BuildRawZstdFrameWithDeclaredContentSize(actualPayload, 4);
        using (var smallerReader = new ZstandardPipeReader(
            PipeReader.Create(Split(declaredSmaller, 5)),
            leaveOpen: false,
            maxDecompressedBytes: 4096))
        {
            await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidDataException>(() => DrainAsync(smallerReader));
        }

        // Case C: Declared Frame_Content_Size = 1 GiB against maxDecompressedBytes: 1024 -> fails closed without allocating 1 GiB.
        byte[] declaredOneGiB = BuildRawZstdFrameWithDeclaredContentSize(actualPayload, 1_073_741_824u);
        using (var hugeReader = new ZstandardPipeReader(
            PipeReader.Create(Split(declaredOneGiB, 5)),
            leaveOpen: false,
            maxDecompressedBytes: 1024))
        {
            await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidDataException>(() => DrainAsync(hugeReader));
        }
    }

    [Test]
    public async Task ZstandardPipeWriter_And_ZstandardPipeReader_OverCanaryMemoryPoolBackedPipe_RoundTripAndZeroAllPipeBuffers()
    {
        var canaryMemPool = new CanaryMemoryPool();
        var pipe = new Pipe(new PipeOptions(pool: canaryMemPool, pauseWriterThreshold: 8192, resumeWriterThreshold: 4096, useSynchronizationContext: false));
        byte[] payload = Encoding.UTF8.GetBytes("<Record>" + string.Concat(Enumerable.Repeat("SECRET_ZSTD_PHI_BLOCK|", 200)) + "</Record>");

        Task producer = Task.Run(async () =>
        {
            await using var writer = new ZstandardPipeWriter(pipe.Writer, leaveOpen: false, flushThreshold: 1024);
            writer.SetSourceLength(payload.Length);
            await writer.WriteAsync(payload);
            await writer.CompleteAsync();
        });

        byte[] decompressed;
        using (var reader = new ZstandardPipeReader(pipe.Reader, leaveOpen: false, maxDecompressedBytes: payload.Length + 64))
        {
            decompressed = await DrainAsync(reader);
            await reader.CompleteAsync();
        }

        await producer;
        decompressed.ShouldBe(payload);
        decompressed.AsSpan().IndexOf(canaryMemPool.InnerPool.CanaryPattern[..10]).ShouldBe(-1);
        canaryMemPool.InnerPool.TotalRents.ShouldBeGreaterThan(0);
        canaryMemPool.AssertAllReturnedAndZeroed();
    }

    private static byte[] BuildRawZstdFrameWithDeclaredContentSize(byte[] payload, uint declaredContentSize)
    {
        // RFC 8878 §3.1.1: Magic (4) + FHD (1: 0x80 => 4-byte FCS, Window_Descriptor present) + Window_Descriptor (1: 0x00 => 1 KiB) + FCS (4) + Raw Block Header (3) + payload.
        byte[] frame = new byte[4 + 1 + 1 + 4 + 3 + payload.Length];
        frame[0] = 0x28;
        frame[1] = 0xB5;
        frame[2] = 0x2F;
        frame[3] = 0xFD;
        frame[4] = 0x80; // FCS_Field_Size = 2 (4 bytes), Single_Segment_Flag = 0, no checksum, no dict
        frame[5] = 0x00; // Window_Descriptor = 1 KiB
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(6, 4), declaredContentSize);
        uint blockHeader = ((uint)payload.Length << 3) | 1u; // Last_Block = 1, Block_Type = 0 (Raw_Block)
        frame[10] = (byte)(blockHeader & 0xFF);
        frame[11] = (byte)((blockHeader >> 8) & 0xFF);
        frame[12] = (byte)((blockHeader >> 16) & 0xFF);
        payload.CopyTo(frame.AsSpan(13));
        return frame;
    }

    private static byte[] BuildSkippableFrame(int payloadSize)
    {
        byte[] frame = new byte[8 + payloadSize];
        frame[0] = 0x50;
        frame[1] = 0x2A;
        frame[2] = 0x4D;
        frame[3] = 0x18;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(4, 4), (uint)payloadSize);
        return frame;
    }

    private static byte[] CompressWithoutChecksum(byte[] input)
    {
        using var stream = new MemoryStream();
        using (var encoder = new ZstandardStream(stream, new ZstandardCompressionOptions { AppendChecksum = false }, leaveOpen: true))
            encoder.Write(input);
        return stream.ToArray();
    }

    private sealed class ChunkedCountingPipeReader(byte[] data, int chunkSize) : PipeReader
    {
        private int _pos;
        private int _exposedEnd;
        internal int BytesRead => _exposedEnd;

        public override void AdvanceTo(SequencePosition consumed) => AdvanceTo(consumed, consumed);
        public override void AdvanceTo(SequencePosition consumed, SequencePosition examined)
        {
            _ = examined;
            int count = (int)CurrentSequence().Slice(0, consumed).Length;
            _pos += count;
        }
        public override void CancelPendingRead() { }
        public override void Complete(Exception? exception = null) { }
        public override ValueTask<ReadResult> ReadAsync(CancellationToken cancellationToken = default)
        {
            TryRead(out ReadResult result);
            return ValueTask.FromResult(result);
        }
        public override bool TryRead(out ReadResult result)
        {
            if (_exposedEnd == _pos && _exposedEnd < data.Length)
                _exposedEnd = Math.Min(data.Length, _exposedEnd + chunkSize);
            ReadOnlySequence<byte> seq = CurrentSequence();
            bool completed = _exposedEnd >= data.Length;
            result = new ReadResult(seq, isCanceled: false, isCompleted: completed);
            return true;
        }
        private ReadOnlySequence<byte> CurrentSequence() =>
            _exposedEnd > _pos ? new ReadOnlySequence<byte>(data, _pos, _exposedEnd - _pos) : ReadOnlySequence<byte>.Empty;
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

    private static byte[] RandomBytes(int length, int seed)
    {
        byte[] values = new byte[length];
        new Random(seed).NextBytes(values);
        return values;
    }

    private static byte[] Compress(byte[] input)
    {
        using var stream = new MemoryStream();
        using (var encoder = new ZstandardStream(stream, new ZstandardCompressionOptions { AppendChecksum = true }, leaveOpen: true))
            encoder.Write(input);
        return stream.ToArray();
    }

    private static ReadOnlySequence<byte> Split(byte[] bytes, int length)
    {
        var first = new Segment(default);
        Segment last = first;
        for (int i = 0; i < bytes.Length; i += length)
            last = last.Add(bytes.AsMemory(i, Math.Min(length, bytes.Length - i)));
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

    private sealed class SpyPipeReader : PipeReader
    {
        internal bool Completed { get; private set; }
        internal Exception? CompletedException { get; private set; }

        public override void AdvanceTo(SequencePosition consumed) { }
        public override void AdvanceTo(SequencePosition consumed, SequencePosition examined) { }
        public override void CancelPendingRead() { }
        public override void Complete(Exception? exception = null)
        {
            Completed = true;
            CompletedException = exception;
        }
        public override ValueTask<ReadResult> ReadAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new ReadResult(ReadOnlySequence<byte>.Empty, isCanceled: false, isCompleted: true));
        public override bool TryRead(out ReadResult result)
        {
            result = default;
            return false;
        }
    }

    private sealed class SpyPipeWriter : PipeWriter
    {
        private readonly ArrayBufferWriter<byte> _buffer = new();
        internal bool Completed { get; private set; }
        internal Exception? CompletedException { get; private set; }
        internal FlushResult FlushResultToReturn { get; set; }

        public override void Advance(int bytes) => _buffer.Advance(bytes);
        public override void CancelPendingFlush() { }
        public override void Complete(Exception? exception = null)
        {
            Completed = true;
            CompletedException = exception;
        }
        public override ValueTask<FlushResult> FlushAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(FlushResultToReturn);
        public override Memory<byte> GetMemory(int sizeHint = 0) => _buffer.GetMemory(sizeHint);
        public override Span<byte> GetSpan(int sizeHint = 0) => _buffer.GetSpan(sizeHint);
    }

    private sealed class GatedMemoryPipeWriter(Func<Task>? onFirstFlush) : PipeWriter
    {
        private readonly ArrayBufferWriter<byte> _buffer = new();
        private bool _flushedOnce;

        internal byte[] ToArray() => _buffer.WrittenSpan.ToArray();
        public override void Advance(int bytes) => _buffer.Advance(bytes);
        public override void CancelPendingFlush() => throw new NotSupportedException();
        public override void Complete(Exception? exception = null) { }
        public override async ValueTask<FlushResult> FlushAsync(CancellationToken cancellationToken = default)
        {
            if (!_flushedOnce && onFirstFlush is not null)
            {
                _flushedOnce = true;
                await onFirstFlush().ConfigureAwait(false);
            }
            return new FlushResult(isCanceled: false, isCompleted: false);
        }
        public override Memory<byte> GetMemory(int sizeHint = 0) => _buffer.GetMemory(sizeHint);
        public override Span<byte> GetSpan(int sizeHint = 0) => _buffer.GetSpan(sizeHint);
    }
}

[XmlRoot("ThrowingModel")]
public sealed class ThrowingModel
{
    public string Value => throw new InvalidOperationException("Property getter boom.");
}

[XmlSerializable(typeof(ThrowingModel))]
public sealed partial class ThrowingModelContext : XmlSerializerContext;
