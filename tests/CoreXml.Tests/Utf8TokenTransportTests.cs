using System;
using System.Buffers;
using System.IO;
using CoreXml;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class Utf8TokenTransportTests
{
    [Test]
    public async Task Precancel_touches_neither_transport_and_is_terminal()
    {
        using var stream = new AsyncOnlyStream();
        using var canceled = new CancellationTokenSource(); canceled.Cancel();
        var writer = Writer(stream);
        await Should.ThrowAsync<OperationCanceledException>(() => writer.StartElementAsync("r", canceled.Token).AsTask());
        await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() => writer.StartElementAsync("r").AsTask());
        stream.ReadCalls.ShouldBe(0); stream.WriteCalls.ShouldBe(0);
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task Write_retains_stage_until_settlement_and_rejects_overlap(bool fault)
    {
        using var stream = new AsyncOnlyStream { GateWrite = true };
        var writer = Writer(stream);
        using var cancel = new CancellationTokenSource();
        Task pending = writer.StartElementAsync("r",cancel.Token).AsTask();
        try
        {
            await stream.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            cancel.Cancel();
            pending.IsCompleted.ShouldBeFalse();
            stream.Pending.ToArray().ShouldBe("<r"u8.ToArray());
            await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() => writer.TextAsync("overwrite").AsTask().WaitAsync(TimeSpan.FromSeconds(10)));
            await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() => writer.FlushAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10)));
            stream.Pending.ToArray().ShouldBe("<r"u8.ToArray());
            var error = new IOException("late write");
            if (fault) stream.Release.SetException(error); else stream.Release.SetResult(true);
            if (fault) (await ShouldlyTestExtensions.ShouldThrowExactAsync<IOException>(() => pending.WaitAsync(TimeSpan.FromSeconds(10)))).ShouldBeSameAs(error);
            else await Should.ThrowAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(10)));
            stream.Active.ShouldBe(0);
            await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() => writer.EndElementAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10)));
            stream.Disposed.ShouldBeFalse();
        }
        finally
        {
            stream.Release.TrySetResult(true);
            // Observe settlement even when an earlier assertion fails; preserve that failure.
            try { await pending.WaitAsync(TimeSpan.FromSeconds(10)); }
            catch { }
        }
    }

    [Test]
    public async Task Writer_literal_bytes_explicit_flush_and_failed_operation_budget()
    {
        using var stream = new AsyncOnlyStream();
        var writer = Writer(stream,8);
        await writer.StartElementAsync("r"); await writer.TextAsync("&"); await writer.EndElementAsync(); await writer.CompleteAsync();
        stream.Output.ToArray().ShouldBe("<r>&amp;</r>"u8.ToArray());
        stream.FlushCalls.ShouldBe(0);
        await writer.FlushAsync(); stream.FlushCalls.ShouldBe(1); stream.Disposed.ShouldBeFalse();
        using var small = new AsyncOnlyStream();
        writer = Writer(small,4);
        await writer.StartElementAsync("r");
        await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() => writer.TextAsync("&").AsTask());
        small.Output.ToArray().ShouldBe("<r"u8.ToArray());
        small.WriteCalls.ShouldBe(1);
        await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() => writer.EndElementAsync().AsTask());
    }

    [Test]
    public async Task Namespace_pending_tag_is_bounded_before_any_transport_write()
    {
        using var stream = new AsyncOnlyStream();
        var writer = new Utf8XmlStreamWriter(stream,8,64,8,4096,8,namespaceMode:true);
        await writer.StartElementAsync("r");
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => writer.AttributeAsync("a","&").AsTask());
        stream.WriteCalls.ShouldBe(0); stream.Output.ToArray().ShouldBeEmpty();
    }
    [TestCase(false,false)]
    [TestCase(false,true)]
    [TestCase(true,false)]
    [TestCase(true,true)]
    public async Task Flush_waits_for_settlement_and_preserves_fault_precedence(bool cancel, bool fault)
    {
        using var stream = new AsyncOnlyStream { GateFlush = true };
        var writer = Writer(stream);
        using var cancellation = new CancellationTokenSource();
        Task pending = writer.FlushAsync(cancellation.Token).AsTask();
        try
        {
            await stream.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            if (cancel) cancellation.Cancel();
            pending.IsCompleted.ShouldBeFalse();
            await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() => writer.StartElementAsync("r").AsTask().WaitAsync(TimeSpan.FromSeconds(10)));
            await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() => writer.FlushAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10)));
            stream.Active.ShouldBe(1);
            stream.FlushCalls.ShouldBe(1);
            stream.WriteCalls.ShouldBe(0);
            stream.Disposed.ShouldBeFalse();
            var error = new IOException("late flush");
            if (fault) stream.Release.SetException(error); else stream.Release.SetResult(true);
            if (fault) (await ShouldlyTestExtensions.ShouldThrowExactAsync<IOException>(() => pending.WaitAsync(TimeSpan.FromSeconds(10)))).ShouldBeSameAs(error);
            else if (cancel) await Should.ThrowAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(10)));
            else await pending.WaitAsync(TimeSpan.FromSeconds(10));
            stream.Active.ShouldBe(0);
            if (fault || cancel)
            {
                await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() => writer.FlushAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10)));
                await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() => writer.StartElementAsync("r").AsTask().WaitAsync(TimeSpan.FromSeconds(10)));
            }
            else
            {
                await writer.StartElementAsync("r").AsTask().WaitAsync(TimeSpan.FromSeconds(10));
                stream.Output.ToArray().ShouldBe("<r"u8.ToArray());
            }
            stream.FlushCalls.ShouldBe(1);
            stream.Disposed.ShouldBeFalse();
        }
        finally
        {
            stream.Release.TrySetResult(true);
            try { await pending.WaitAsync(TimeSpan.FromSeconds(10)); }
            catch { }
        }
    }

    [Test]
    public async Task Precancelled_flush_never_calls_transport_and_is_terminal()
    {
        using var stream = new AsyncOnlyStream();
        var writer = Writer(stream);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Should.ThrowAsync<OperationCanceledException>(() => writer.FlushAsync(cancellation.Token).AsTask());
        await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() => writer.FlushAsync().AsTask());
        stream.FlushCalls.ShouldBe(0);
        stream.WriteCalls.ShouldBe(0);
        stream.Disposed.ShouldBeFalse();
    }

    [Test]
    public async Task Synchronous_transport_callbacks_reject_reentry_without_poisoning_owner()
    {
        using var stream = new AsyncOnlyStream();
        var writer = Writer(stream);
        int writes = 0, flushes = 0;
        stream.OnWrite = () =>
        {
            writes++;
            var rejected = writer.TextAsync("overwrite").AsTask();
            rejected.IsCompleted.ShouldBeTrue();
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => rejected.GetAwaiter().GetResult());
        };
        stream.OnFlush = () =>
        {
            flushes++;
            var rejected = writer.FlushAsync().AsTask();
            rejected.IsCompleted.ShouldBeTrue();
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => rejected.GetAwaiter().GetResult());
        };
        await writer.StartElementAsync("r").AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        await writer.EndElementAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        await writer.CompleteAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        flushes.ShouldBe(0);
        await writer.FlushAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        writes.ShouldBe(2);
        flushes.ShouldBe(1);
        stream.Output.ToArray().ShouldBe("<r/>"u8.ToArray());
        stream.Active.ShouldBe(0);
        stream.Disposed.ShouldBeFalse();
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task Stream_writer_matches_direct_writer_for_same_operations(bool namespaceMode)
    {
        using var stream = new AsyncOnlyStream();
        var bytes = new ArrayBufferWriter<byte>();
        var direct = new Utf8XmlWriter(bytes, 8, 64, 8, 4096, namespaceMode, lexicalMode: true);
        var writer = new Utf8XmlStreamWriter(stream, 8, 64, 8, 4096, 256, namespaceMode, lexicalMode: true);
        direct.XmlDeclaration(true, false); await writer.XmlDeclarationAsync(true, false);
        direct.StartElement("r"); await writer.StartElementAsync("r");
        if (namespaceMode)
        {
            direct.Attribute("xmlns", "urn:test"); await writer.AttributeAsync("xmlns", "urn:test");
        }
        direct.Attribute("a", "&\"é"); await writer.AttributeAsync("a", "&\"é");
        direct.Text("<&é😀"); await writer.TextAsync("<&é😀");
        direct.Comment("note"); await writer.CommentAsync("note");
        direct.ProcessingInstruction("p", "value"); await writer.ProcessingInstructionAsync("p", "value");
        direct.CData("<raw>"); await writer.CDataAsync("<raw>");
        direct.StartElement("child"); await writer.StartElementAsync("child");
        direct.EndElement(); await writer.EndElementAsync();
        direct.EndElement(); await writer.EndElementAsync();
        direct.Complete(); await writer.CompleteAsync();
        stream.Output.ToArray().ShouldBe(bytes.WrittenMemory.ToArray());
        writer.BytesWritten.ShouldBe(direct.BytesWritten);
        stream.FlushCalls.ShouldBe(0);
        stream.Disposed.ShouldBeFalse();
    }

    private static Utf8XmlStreamWriter Writer(Stream stream,int budget = 32) => new(stream,8,64,8,4096,budget);

    // Gates ignore cancellation deliberately. No synchronous I/O or capability/position
    // workaround can accidentally satisfy these tests.
    private sealed class AsyncOnlyStream : Stream
    {
        public readonly TaskCompletionSource<bool> Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<bool> Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly MemoryStream Output = new();
        public bool GateWrite, GateFlush, Disposed;
        public Action? OnWrite, OnFlush;
        public int ReadCalls, WriteCalls, FlushCalls, Active;
        public ReadOnlyMemory<byte> Pending { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer,int offset,int count) => throw new InvalidOperationException("Synchronous read");
        public override void Write(byte[] buffer,int offset,int count) => throw new InvalidOperationException("Synchronous write");
        public override void Flush() => throw new InvalidOperationException("Synchronous flush");
        public override long Seek(long offset,SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken cancellationToken = default)
        {
            ReadCalls++;
            return ValueTask.FromResult(0);
        }
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer,CancellationToken cancellationToken = default)
        {
            WriteCalls++; Active++; Pending = buffer;
            try { OnWrite?.Invoke(); Entered.TrySetResult(true); if (GateWrite) await Release.Task; Output.Write(buffer.Span); }
            finally { Active--; }
        }
        public override async Task FlushAsync(CancellationToken cancellationToken)
        {
            FlushCalls++; Active++;
            try { OnFlush?.Invoke(); Entered.TrySetResult(true); if (GateFlush) await Release.Task; }
            finally { Active--; }
        }
        protected override void Dispose(bool disposing) { Disposed = true; base.Dispose(disposing); }
    }
}
