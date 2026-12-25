using System.Buffers;
using System.IO.Compression;
using System.IO.Pipelines;
using System.Security.Cryptography;
using System.Text;
using CoreXml;
using CoreXml.Compression;
using CoreXml.Serialization;
using Xunit;

namespace CoreXml.Compression.Tests;

[Collection(SequentialAllocationCollection.Name)]
public sealed class DirectoryTests
{
    private static readonly Lazy<ZstdXmlDictionary> s_trained = new(Train);
    private static readonly ZstdXmlDictionary s_raw = ZstdXmlDictionary.ForHttp(
        Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("<Entry>directory synthetic organization</Entry>", 1000))));

    [Theory]
    [InlineData("zstd")]
    [InlineData("trained")]
    [InlineData("dcz")]
    public async Task Full_filtered_and_empty_responses_are_independent_decodable_documents(string profile)
    {
        ZstdXmlDictionary? dictionary = profile switch
        {
            "trained" => s_trained.Value,
            "dcz" => s_raw,
            _ => null,
        };
        var entries = new[] { "one", "β & 😀", "three" };
        using var builder = Builder(dictionary);
        builder.SetEmptyDocument(XmlSerializer.SerializeToUtf8Bytes(new DirectoryDocument(), DirectoryContext.Default));
        for (int i = 0; i < entries.Length; i++)
            builder.Add(i, new Entry { Value = entries[i] }, EntryContext.Default);
        using var store = builder.Build(7);
        Assert.Equal(7, store.Version);
        Assert.Equal(3, store.Count);
        Assert.True(store.SlabBytes >= store.CompressedBytes - 40);
        Assert.Throws<ObjectDisposedException>(() => builder.Add(3, "<Entry/>"u8));

        foreach (int[]? selection in new int[]?[] { null, [2, 1], [0, 2, 0], [] })
        {
            string[] chosen = selection is null ? entries : selection.Select(i => entries[i]).ToArray();
            byte[] expected = XmlSerializer.SerializeToUtf8Bytes(new DirectoryDocument { Entries = chosen.ToList() }, DirectoryContext.Default);
            byte[] compressed = await Capture(store, selection, decompress: false);
            byte[] fallback = await Capture(store, selection, decompress: true);
            if (selection is null)
            {
                Assert.Equal(store.CompressedBytes, compressed.Length);
                Assert.Equal(store.XmlBytes, expected.Length);
            }

            if (string.Equals(profile, "dcz", StringComparison.Ordinal))
            {
                Assert.Equal(new byte[] { 0x5e, 0x2a, 0x4d, 0x18, 0x20, 0, 0, 0 }, compressed[..8]);
                Assert.Equal(SHA256.HashData(s_raw.Export()), compressed[8..40]);
                Assert.Equal(":" + Convert.ToBase64String(compressed[8..40]) + ":", dictionary!.AvailableDictionary);
            }
            Assert.Equal(expected, fallback);
            using ZstandardDictionary? native = dictionary is null ? null : ZstandardDictionary.Create(dictionary.Export());
            var options = new ZstandardDecompressionOptions { MaxWindowLog2 = 23 };
            if (native is not null) options.Dictionary = native;
            Assert.Equal(expected, Decode(compressed, options));

            using var reader = new ZstandardPipeReader(PipeReader.Create(new ReadOnlySequence<byte>(compressed)),
                options, leaveOpen: false, maxDecompressedBytes: expected.Length);
            DirectoryDocument? model = await XmlSerializer.DeserializeAsync<DirectoryDocument>(reader, DirectoryContext.Default);
            Assert.NotNull(model);
            Assert.Equal(chosen, model.Entries, StringComparer.Ordinal);
        }
    }

    [Fact]
    public async Task Empty_store_reports_exact_lengths_and_preserves_the_direct_representation()
    {
        byte[] empty = XmlSerializer.SerializeToUtf8Bytes(new DirectoryDocument(), DirectoryContext.Default);
        using var builder = Builder(s_raw);
        builder.SetEmptyDocument(empty);
        Assert.Throws<InvalidOperationException>(() => builder.SetEmptyDocument(empty));
        using var store = builder.Build(4);
        using var dictionary = ZstandardDictionary.Create(s_raw.Export());
        byte[] compressed = await Capture(store, null, false);
        Assert.Equal(store.CompressedBytes, compressed.Length);
        Assert.Equal(store.XmlBytes, empty.Length);
        Assert.Equal(empty, Decode(compressed, new ZstandardDecompressionOptions { Dictionary = dictionary }));
        Assert.Equal(empty, await Capture(store, null, true));
        using var simple = Builder();
        using var fallback = simple.Build(5);
        Assert.Equal("<Directory></Directory>"u8.ToArray(), await Capture(fallback, null, true));
    }

    [Fact]
    public async Task Pages_and_fragments_are_owned_and_selection_is_atomic()
    {
        byte[] first = "<Entry>a</Entry>"u8.ToArray();
        byte[] second = "<Entry>b</Entry>"u8.ToArray();
        using var builder = Builder();
        builder.AddPage(1, [first, second]);
        builder.Add(2, second);
        Assert.Throws<ArgumentException>(() => builder.Add(2, first));
        Assert.Throws<ArgumentOutOfRangeException>(() => builder.Add(3, []));
        builder.Add(3, first);
        Array.Clear(first);
        Array.Clear(second);
        using var store = builder.Build(1);
        Assert.Equal("<Directory><Entry>b</Entry><Entry>a</Entry><Entry>b</Entry></Directory>",
            Encoding.UTF8.GetString(await Capture(store, [2, 1], true)));
        Assert.Equal("<Directory><Entry>a</Entry></Directory>",
            Encoding.UTF8.GetString(Decode(await Capture(store, [3], false), new())));
        var sink = new Counter();
        await Assert.ThrowsAsync<KeyNotFoundException>(async () =>
            await store.WriteConcatenatedFramesAsync(sink, new int[] { 1, 7 }));
        Assert.Equal(0, sink.Total);
    }

    [Fact]
    public async Task Builder_single_lookup_rolls_back_on_invalid_input_and_filtered_store_write_is_low_alloc()
    {
        using var builder = Builder();
        builder.Add(1, new Entry { Value = "alpha" }, EntryContext.Default);
        Assert.Throws<ArgumentException>(() => builder.Add(1, new Entry { Value = "dup" }, EntryContext.Default));
        Assert.Throws<ArgumentException>(() => builder.AddPage(2, []));
        Assert.Throws<ArgumentOutOfRangeException>(() => builder.AddPage(2, [ReadOnlyMemory<byte>.Empty]));
        builder.AddPage(2, ["<Entry>beta</Entry>"u8.ToArray()]);
        Assert.Throws<ArgumentException>(() => builder.AddPage(2, ["<Entry>dup</Entry>"u8.ToArray()]));

        using var store = builder.Build(2);
        var sink = new Counter();
        int[] selection = [2, 1];

        // Warm once
        await store.WriteConcatenatedFramesAsync(sink, selection, CancellationToken.None);
        long before = GC.GetAllocatedBytesForCurrentThread();
        await store.WriteConcatenatedFramesAsync(sink, selection, CancellationToken.None);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(allocated < 512, $"Expected warm filtered write allocation < 512 B, got {allocated} B.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Small_entries_do_not_reserve_a_full_flush_batch(bool dictionary)
    {
        byte[] sample = "<Entry>an individual item</Entry>"u8.ToArray();
        using var builder = new ZstdXmlDirectoryBuilder<int>("<Directory>"u8, "</Directory>"u8,
            dictionary ? ZstdXmlDictionary.ForHttp(sample) : null);
        for (int i = 0; i < 9000; ++i) builder.Add(i, sample);
        using var store = builder.Build(1);

        var decoded = new Counter();
        await store.WriteDecompressedAsync(decoded);
        Assert.Equal(store.XmlBytes, decoded.Total);
        Assert.InRange(decoded.MaxHint, 1, sample.Length);

        var compressed = new Counter();
        await store.WriteConcatenatedFramesAsync(compressed);
        Assert.Equal(store.CompressedBytes, compressed.Total);
        Assert.InRange(compressed.MaxHint, 0, 1024);

        var filtered = new Counter();
        await store.WriteDecompressedAsync(filtered, new int[] { 1, 2 });
        Assert.InRange(filtered.MaxHint, 1, sample.Length);
    }

    [Fact]
    public async Task Large_frames_flush_in_bounded_chunks_and_decode_exactly()
    {
        using var builder = Builder();
        byte[] input = new byte[1_000_003];
        new Random(33).NextBytes(input);
        byte[] entry = Encoding.ASCII.GetBytes("<Entry>" + Convert.ToBase64String(input) + "</Entry>");
        builder.Add(1, entry);
        using var store = builder.Build(1);
        byte[] expected = [.. "<Directory>"u8, .. entry, .. "</Directory>"u8];
        Assert.Equal(expected, await Capture(store, null, true));
        Assert.Equal(expected, Decode(await Capture(store, null, false), new()));
        var sink = new Counter();
        await store.WriteConcatenatedFramesAsync(sink);
        Assert.InRange(sink.MaxBatch, 1, 64 * 1024);
        Assert.Equal(store.CompressedBytes, sink.Total);
        await store.WriteDecompressedAsync(sink);
        Assert.InRange(sink.MaxBatch, 1, 64 * 1024);
        Assert.Equal(store.CompressedBytes + store.XmlBytes, sink.Total);
    }

    [Fact]
    public async Task Cancellation_and_early_completion_release_the_decoder()
    {
        using var builder = Builder(s_raw);
        builder.Add(1, "<Entry>one</Entry>"u8);
        using var store = builder.Build(1);
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        var sink = new Counter();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await store.WriteConcatenatedFramesAsync(sink, canceled.Token));
        Assert.Equal(0, sink.Total);

        sink.Result = new FlushResult(isCanceled: true, isCompleted: false);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await store.WriteDecompressedAsync(sink));
        sink.Result = new FlushResult(isCanceled: false, isCompleted: true);
        await Assert.ThrowsAsync<IOException>(async () => await store.WriteDecompressedAsync(sink));
        Assert.Equal("<Directory><Entry>one</Entry></Directory>", Encoding.UTF8.GetString(await Capture(store, null, true)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Incomplete_flush_must_be_awaited_and_checked(bool decode)
    {
        using var builder = Builder(s_raw);
        builder.Add(1, "<Entry>one</Entry>"u8);
        using var store = builder.Build(1);
        var gate = new TaskCompletionSource<FlushResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sink = new Counter { Gate = gate };
        ValueTask writing = decode ? store.WriteDecompressedAsync(sink) : store.WriteConcatenatedFramesAsync(sink);
        Assert.False(writing.IsCompleted);
        gate.SetResult(new FlushResult(isCanceled: false, isCompleted: true));
        await Assert.ThrowsAsync<IOException>(async () => await writing.AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal("<Directory><Entry>one</Entry></Directory>", Encoding.UTF8.GetString(await Capture(store, null, true)));
    }

    [Fact]
    public async Task Swapping_snapshots_during_reads_never_mixes_versions()
    {
        using var first = Versioned(1);
        using var second = Versioned(2);
        var published = first;
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task[] reads = Enumerable.Range(0, 8).Select(async _ =>
        {
            await start.Task;
            for (int i = 0; i < 60; i++)
            {
                ZstdXmlDirectoryStore<int> chosen = Volatile.Read(ref published);
                bool decode = i % 2 == 0;
                byte[] bytes = await Capture(chosen, [0, 2], decode);
                if (!decode) bytes = Decode(bytes, new());
                long v = chosen.Version;
                Assert.Equal($"<D v='{v}'><E>{v}</E><E>{v}</E><v>{v}</v></D>", Encoding.UTF8.GetString(bytes));
                await Task.Yield();
            }
        }).ToArray();
        Task publish = Task.Run(async () =>
        {
            start.SetResult();
            for (int i = 0; i < 800; i++)
            {
                Interlocked.Exchange(ref published, i % 2 == 0 ? first : second);
                await Task.Yield();
            }
        });
        await Task.WhenAll(reads.Append(publish));

        static ZstdXmlDirectoryStore<int> Versioned(int v)
        {
            using var builder = new ZstdXmlDirectoryBuilder<int>(Encoding.UTF8.GetBytes($"<D v='{v}'>"),
                Encoding.UTF8.GetBytes($"<v>{v}</v></D>"));
            for (int i = 0; i < 3; i++) builder.Add(i, Encoding.UTF8.GetBytes($"<E>{v}</E>"));
            return builder.Build(v);
        }
    }

    [Fact]
    public async Task Disposing_a_retired_version_does_not_abort_an_in_flight_decode()
    {
        using var builder = Builder(s_raw);
        builder.Add(1, "<Entry>value</Entry>"u8);
        using var store = builder.Build(1);
        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 1, resumeWriterThreshold: 1));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        ValueTask decode = store.WriteDecompressedAsync(pipe.Writer, timeout.Token);
        Assert.False(decode.IsCompleted);
        store.Dispose();
        ReadResult read = await pipe.Reader.ReadAsync(timeout.Token);
        Assert.Equal("<Directory><Entry>value</Entry></Directory>", Encoding.UTF8.GetString(read.Buffer.ToArray()));
        pipe.Reader.AdvanceTo(read.Buffer.End);
        await decode;
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await store.WriteDecompressedAsync(pipe.Writer));
        await pipe.Reader.CompleteAsync();
        await pipe.Writer.CompleteAsync();
    }

    [Theory]
    [InlineData(null, true, null)]
    [InlineData("", true, null)]
    [InlineData("gzip, ZSTD", true, "zstd")]
    [InlineData("*", true, "zstd")]
    [InlineData("*;q=0", false, null)]
    [InlineData("zstd;q=0, *;q=1", true, null)]
    [InlineData("gzip, identity;q=0", false, null)]
    [InlineData("identity; q=0.4, zstd; q=0.501", true, "zstd")]
    [InlineData("identity; q=0.4, zstd; q=0.3", true, null)]
    [InlineData("identity, *;q=0", true, null)]
    [InlineData("zstd;q=1, zstd;q=0", true, null)]
    [InlineData("zstd; q=1.001", false, null)]
    [InlineData("zstd; q=0.0001", false, null)]
    public void Accept_encoding_respects_weights_wildcards_and_exclusions(string? accept, bool ok, string? expected)
    {
        using var builder = Builder();
        using var store = builder.Build(1);
        Assert.Equal(ok, store.TrySelectHttpEncoding(accept, null, false, out string? coding));
        Assert.Equal(expected, coding);
        Assert.Equal("Accept-Encoding", store.Vary);
    }

    [Fact]
    public async Task Only_an_authorized_raw_dictionary_with_the_exact_hash_can_negotiate_dcz()
    {
        using var builder = Builder(s_raw);
        using var store = builder.Build(2);
        var sink = new Counter();
        string? encoding = null;
        string? vary = null;
        Assert.True(await store.TryWriteHttpAsync(sink, "zstd,dcz", s_raw.AvailableDictionary, true,
            (coding, fields) =>
            {
                Assert.Equal(0, sink.Total);
                encoding = coding;
                vary = fields;
            }));
        Assert.Equal("dcz", encoding);
        Assert.Equal("Accept-Encoding, Available-Dictionary", vary);
        Assert.Equal(store.CompressedBytes, sink.Total);
        Assert.False(store.TrySelectHttpEncoding("dcz, identity;q=0", ":wrong:", true, out _));
        Assert.True(store.TrySelectHttpEncoding("dcz", s_raw.AvailableDictionary, false, out string? denied));
        Assert.Null(denied);
        Assert.True(store.TrySelectHttpEncoding("*", s_raw.AvailableDictionary, true, out string? wildcard));
        Assert.Null(wildcard);
        Assert.False(await store.TryWriteHttpAsync(sink, "zstd, identity;q=0", s_raw.AvailableDictionary,
            true, (_, _) => throw new InvalidOperationException()));
        Assert.Equal(store.CompressedBytes, sink.Total);
        using var service = Builder(s_trained.Value);
        using var local = service.Build(2);
        Assert.False(local.TrySelectHttpEncoding("zstd,dcz,identity;q=0", s_raw.AvailableDictionary, true, out _));
        Assert.Equal("private-v1", s_trained.Value.Id);
        Assert.Throws<ArgumentException>(() => ZstdXmlDictionary.ForHttp(s_trained.Value.Export()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Filtered_frame_copy_has_no_per_entry_allocation_on_a_synchronous_sink(bool dictionary)
    {
        using var builder = Builder(dictionary ? s_trained.Value : null);
        for (int i = 0; i < 2048; i++) builder.Add(i, "<Entry>directory</Entry>"u8);
        using var store = builder.Build(1);
        var sink = new Counter();
        ReadOnlyMemory<int> keys = Enumerable.Range(0, 1024).Select(i => i * 2).ToArray();
        for (int i = 0; i < 64; i++)
        {
            await store.WriteConcatenatedFramesAsync(sink, keys[..1]);
            await store.WriteConcatenatedFramesAsync(sink, keys);
        }
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 64; i++) await store.WriteConcatenatedFramesAsync(sink, keys[..1]);
        long single = GC.GetAllocatedBytesForCurrentThread() - before;
        before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 64; i++) await store.WriteConcatenatedFramesAsync(sink, keys);
        long many = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(many <= single, $"64 requests allocated {single} bytes with one key and {many} with 1,024 keys.");
    }

    [Fact]
    public void Directory_builder_reports_accurate_parameter_names_and_validates_keys_upfront()
    {
        var headerEx = Assert.Throws<ArgumentOutOfRangeException>(() =>
            new ZstdXmlDirectoryBuilder<string>(ReadOnlySpan<byte>.Empty, "</Directory>"u8));
        Assert.Equal("header", headerEx.ParamName);

        var footerEx = Assert.Throws<ArgumentOutOfRangeException>(() =>
            new ZstdXmlDirectoryBuilder<string>("<Directory>"u8, ReadOnlySpan<byte>.Empty));
        Assert.Equal("footer", footerEx.ParamName);

        using var builder = new ZstdXmlDirectoryBuilder<string>("<D>"u8, "</D>"u8);
        var entryEx = Assert.Throws<ArgumentOutOfRangeException>(() => builder.Add("k1", ReadOnlySpan<byte>.Empty));
        Assert.Equal("utf8Xml", entryEx.ParamName);

        ReadOnlyMemory<byte>[] pageEntries = ["<E/>"u8.ToArray()];
        Assert.Throws<ArgumentNullException>(() => builder.Add<Entry>(null!, new Entry { Value = "x" }, EntryContext.Default));
        Assert.Throws<ArgumentNullException>(() => builder.AddPage(null!, pageEntries));

        builder.Add("dup", "<E/>"u8);
        Assert.Throws<ArgumentException>(() => builder.Add("dup", new Entry { Value = "x" }, EntryContext.Default));
        Assert.Throws<ArgumentException>(() => builder.AddPage("dup", pageEntries));
    }

    private static ZstdXmlDirectoryBuilder<int> Builder(ZstdXmlDictionary? dictionary = null) =>
        new("<Directory>"u8, "</Directory>"u8, dictionary);

    private static async Task<byte[]> Capture(ZstdXmlDirectoryStore<int> store, int[]? keys, bool decompress)
    {
        await using var output = new MemoryStream();
        PipeWriter pipe = PipeWriter.Create(output, new StreamPipeWriterOptions(leaveOpen: true));
        if (keys is null)
        {
            if (decompress) await store.WriteDecompressedAsync(pipe);
            else await store.WriteConcatenatedFramesAsync(pipe);
        }
        else if (decompress) await store.WriteDecompressedAsync(pipe, keys);
        else await store.WriteConcatenatedFramesAsync(pipe, keys);
        await pipe.CompleteAsync();
        return output.ToArray();
    }

    private static ZstdXmlDictionary Train()
    {
        var entries = Enumerable.Range(0, 1500)
            .Select(i => Encoding.UTF8.GetBytes($"<Entry>synthetic directory organization {i} at https://test.invalid/{i % 333}</Entry>"))
            .ToArray();
        return ZstdXmlDictionary.Train("private-v1", entries.SelectMany(e => e).ToArray(), entries.Select(e => e.Length).ToArray());
    }

    private static byte[] Decode(byte[] bytes, ZstandardDecompressionOptions options)
    {
        using var decoder = new ZstandardStream(new MemoryStream(bytes), options);
        using var result = new MemoryStream();
        decoder.CopyTo(result);
        return result.ToArray();
    }

    private sealed class Counter : PipeWriter
    {
        private readonly byte[] _buffer = new byte[64 * 1024];
        private int _pending;
        internal int MaxBatch { get; private set; }
        internal TaskCompletionSource<FlushResult>? Gate { get; init; }
        internal int MaxHint { get; private set; }
        internal long Total { get; private set; }
        internal FlushResult Result { get; set; }
        public override void Advance(int bytes)
        {
            if ((uint)bytes > _buffer.Length) throw new InvalidOperationException();
            Total += bytes;
            _pending += bytes;
        }
        public override void CancelPendingFlush() => throw new NotSupportedException();
        public override void Complete(Exception? exception = null) => throw new NotSupportedException();
        public override ValueTask<FlushResult> FlushAsync(CancellationToken cancellationToken = default)
        {
            MaxBatch = Math.Max(MaxBatch, _pending);
            _pending = 0;
            return Gate is null ? ValueTask.FromResult(Result) : new ValueTask<FlushResult>(Gate.Task);
        }
        public override Memory<byte> GetMemory(int sizeHint = 0)
        {
            MaxHint = Math.Max(MaxHint, sizeHint);
            return _buffer;
        }
        public override Span<byte> GetSpan(int sizeHint = 0) => GetMemory(sizeHint).Span;
    }
}

[XmlRoot("Entry")]
public sealed class Entry
{
    [XmlText]
    public string Value { get; set; } = "";
}

[XmlSerializable(typeof(Entry))]
public sealed partial class EntryContext : XmlSerializerContext;
