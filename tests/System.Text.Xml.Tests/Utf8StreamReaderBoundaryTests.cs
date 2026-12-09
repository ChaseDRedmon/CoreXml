using System;
using System.IO;
using System.Text.Xml;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class Utf8StreamReaderBoundaryTests
{
    private static readonly TimeSpan Watchdog = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task One_pull_awaits_multiple_short_reads_and_returns_owned_batches()
    {
        using var stream = new GatedStream(new byte[][]
        {
            "<"u8.ToArray(), "ro"u8.ToArray(), "ot"u8.ToArray(), ">"u8.ToArray(),
            "x"u8.ToArray(), "</"u8.ToArray(), "ro"u8.ToArray(), "ot"u8.ToArray(),
            ">"u8.ToArray(), Array.Empty<byte>()
        });
        using var caller = new CancellationTokenSource();
        var reader = new Utf8XmlStreamReader(stream, 16);
        try
        {
            var first = await Pull(reader, stream, 0, 4, caller.Token);
            var expected = new[] { new Utf8XmlReader.Token(Utf8XmlReader.TokenKind.StartElement, "root", "") };
            Assert.Equal(expected, first);
            Assert.Equal(4, stream.ReadCalls); // Stop at the first nonempty batch, not the document end.
            Assert.Equal(new[] { new Utf8XmlReader.Token(Utf8XmlReader.TokenKind.Text, "", "x") },
                await Pull(reader, stream, 4, 2, caller.Token));
            Assert.Equal(6, stream.ReadCalls); // Text is published while the end tag is incomplete.
            Assert.Equal(new[] { new Utf8XmlReader.Token(Utf8XmlReader.TokenKind.EndElement, "root", "") },
                await Pull(reader, stream, 6, 3, caller.Token));
            Assert.Null(await Pull(reader, stream, 9, 1, caller.Token));
            Assert.Null(await reader.ReadAsync(caller.Token).AsTask().WaitAsync(Watchdog));
            Assert.Equal(10, stream.ReadCalls);
            reader.Dispose();
            reader.Dispose();
            Assert.False(stream.Disposed);
            await Assert.ThrowsAsync<ObjectDisposedException>(() => reader.ReadAsync(caller.Token).AsTask().WaitAsync(Watchdog));
            Assert.Equal(10, stream.ReadCalls);
            Assert.Equal(expected, first); // Survives buffer reuse, EOF and adapter disposal.
        }
        finally { reader.Dispose(); }
    }

    [Theory]
    [InlineData("grammar")]
    [InlineData("lead")]
    [InlineData("continuation")]
    [InlineData("scalar")]
    [InlineData("truncated")]
    public async Task Parser_failures_are_exact_format_errors_and_terminal(string scenario)
    {
        byte[][] tail = scenario switch
        {
            "grammar" => new[] { "</"u8.ToArray(), "x"u8.ToArray(), ">"u8.ToArray() },
            "lead" => new[] { new byte[] { 0xFF } },
            "continuation" => new[] { new byte[] { 0xC3 }, new byte[] { 0x28 } },
            "scalar" => new[] { new byte[] { 0xED }, new byte[] { 0xA0 }, new byte[] { 0x80 } },
            _ => new[] { new byte[] { 0xE2 }, new byte[] { 0x82 }, Array.Empty<byte>() }
        };
        var chunks = new byte[tail.Length + 1][];
        chunks[0] = "<r>"u8.ToArray();
        Array.Copy(tail, 0, chunks, 1, tail.Length);
        using var stream = new GatedStream(chunks);
        using var caller = new CancellationTokenSource();
        var reader = new Utf8XmlStreamReader(stream, 16);
        try
        {
            var batch = await Pull(reader, stream, 0, 1, caller.Token);
            var expected = new[] { new Utf8XmlReader.Token(Utf8XmlReader.TokenKind.StartElement, "r", "") };
            Assert.Equal(expected, batch);
            // Exact type excludes policy/limit failures, decoder exceptions and transport failures.
            int detectionReads = string.Equals(scenario, "scalar", StringComparison.Ordinal) ? 2 : tail.Length;
            await Assert.ThrowsAsync<FormatException>(() => Pull(reader, stream, 1, detectionReads, caller.Token));
            int calls = stream.ReadCalls;
            Assert.Equal(1 + detectionReads, calls);
            if (string.Equals(scenario, "scalar", StringComparison.Ordinal))
            {
                Assert.Equal(new byte[] { 0x80 }, tail[2]); // Original final continuation remains unread.
                Assert.False(stream.Entered[3].Task.IsCompleted);
                Assert.Equal(5L, reader.BytesProcessed);
                Assert.Equal(5UL, reader.CompletedReadBytes);
            }
            await Assert.ThrowsAsync<InvalidOperationException>(() => reader.ReadAsync(caller.Token).AsTask().WaitAsync(Watchdog));
            using var canceled = new CancellationTokenSource();
            canceled.Cancel();
            await Assert.ThrowsAsync<InvalidOperationException>(() => reader.ReadAsync(canceled.Token).AsTask().WaitAsync(Watchdog));
            Assert.Equal(calls, stream.ReadCalls);
            reader.Dispose();
            Assert.False(stream.Disposed);
            Assert.Equal(expected, batch);
        }
        finally { reader.Dispose(); }
    }

    private static async Task<Utf8XmlReader.Token[]?> Pull(Utf8XmlStreamReader reader,
        GatedStream stream, int start, int count, CancellationToken token)
    {
        Task<Utf8XmlReader.Token[]?> pending = reader.ReadAsync(token).AsTask();
        try
        {
            for (int i = start; i < start + count; i++)
            {
                await stream.Entered[i].Task.WaitAsync(Watchdog, CancellationToken.None);
                Assert.Equal(token, stream.Tokens[i]); // Includes the zero-byte EOF read.
                Assert.False(pending.IsCompleted);
                Assert.False(stream.Release[i].Task.IsCompleted);
                stream.Release[i].SetResult(true);
            }
            return await pending.WaitAsync(Watchdog, CancellationToken.None);
        }
        finally
        {
            // Release all finite scripted reads before observing settlement, even on assertion failure.
            if (!pending.IsCompleted)
                foreach (var gate in stream.Release) gate.TrySetResult(true);
            try { await pending.WaitAsync(Watchdog, CancellationToken.None); }
            catch { } // Preserve the original assertion/parser failure.
        }
    }

    private sealed class GatedStream : Stream
    {
        private readonly byte[][] chunks;
        public readonly TaskCompletionSource<bool>[] Entered;
        public readonly TaskCompletionSource<bool>[] Release;
        public readonly CancellationToken[] Tokens;
        public int ReadCalls { get; private set; }
        public bool Disposed { get; private set; }

        public GatedStream(byte[][] chunks)
        {
            this.chunks = chunks;
            Entered = new TaskCompletionSource<bool>[chunks.Length];
            Release = new TaskCompletionSource<bool>[chunks.Length];
            Tokens = new CancellationToken[chunks.Length];
            for (int i = 0; i < chunks.Length; i++)
            {
                Entered[i] = new(TaskCreationOptions.RunContinuationsAsynchronously);
                Release[i] = new(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int index = ReadCalls++;
            if (index >= chunks.Length) throw new IOException("Unexpected read after scripted terminal boundary.");
            Tokens[index] = cancellationToken;
            Entered[index].SetResult(true);
            await Release[index].Task.ConfigureAwait(false);
            chunks[index].AsMemory().CopyTo(buffer);
            return chunks[index].Length;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { Disposed = true; base.Dispose(disposing); }
    }
}
