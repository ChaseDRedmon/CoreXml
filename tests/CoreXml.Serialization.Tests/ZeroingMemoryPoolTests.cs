using System.Buffers;
using System.IO.Pipelines;
using System.Runtime.InteropServices;
using System.Text;
using CoreXml.Serialization;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Serialization.Tests;

[TestFixture]
public sealed class ZeroingMemoryPoolTests
{
    [Test]
    public void Rent_And_Dispose_Zeros_Rented_Bytes_And_Handles_Edge_Sizes()
    {
        XmlZeroingMemoryPool pool = XmlZeroingMemoryPool.Shared;
        pool.MaxBufferSize.ShouldBe(Array.MaxLength);

        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => pool.Rent(-2));

        using (IMemoryOwner<byte> empty = pool.Rent(0))
        {
            empty.Memory.Length.ShouldBe(0);
        }

        using (IMemoryOwner<byte> def = pool.Rent(-1))
        {
            def.Memory.Length.ShouldBeGreaterThanOrEqualTo(4096);
        }

        foreach (int size in new[] { 128, 4096, 8192 })
        {
            IMemoryOwner<byte> owner = pool.Rent(size);
            Memory<byte> mem = owner.Memory;
            mem.Length.ShouldBeGreaterThanOrEqualTo(size);
            MemoryMarshal.TryGetArray((ReadOnlyMemory<byte>)mem, out ArraySegment<byte> seg).ShouldBeTrue();
            seg.Array.ShouldNotBeNull();

            byte[] backing = seg.Array;
            backing.AsSpan().Fill(0xA5);

            owner.Dispose();
            owner.Dispose(); // double-dispose must be safe

            ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => _ = owner.Memory);

            for (int i = 0; i < backing.Length; i++)
                backing[i].ShouldBe((byte)0, $"Expected rented array byte {i} to be zeroed on Dispose for size {size}.");
        }
    }

    [XmlRoot("SamplePayload")]
    public sealed class SamplePayload
    {
        public string? Secret { get; set; }
    }

    [Test]
    public async Task DeserializeAsync_Utf16Le_Valid_And_Malformed_Work_With_ZeroingMemoryPool()
    {
        byte[] validUtf16 = Encoding.Unicode.GetBytes("<?xml version=\"1.0\" encoding=\"utf-16\"?><SamplePayload><Secret>PHI-TEST-VALUE-9988</Secret></SamplePayload>");
        using (var ms = new MemoryStream())
        {
            ms.Write(Encoding.Unicode.GetPreamble());
            ms.Write(validUtf16);
            ms.Position = 0;

            SamplePayload? result = await XmlSerializer.DeserializeAsync<SamplePayload>(ms);
            result.ShouldNotBeNull();
            result.Secret.ShouldBe("PHI-TEST-VALUE-9988");
        }

        byte[] invalidUtf16 = Encoding.Unicode.GetBytes("<?xml version=\"1.0\" encoding=\"utf-16\"?><SamplePayload><Secret>UNCLOSED");
        using (var badMs = new MemoryStream())
        {
            badMs.Write(Encoding.Unicode.GetPreamble());
            badMs.Write(invalidUtf16);
            badMs.Position = 0;

            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
                await XmlSerializer.DeserializeAsync<SamplePayload>(badMs));
        }
    }

    [Test]
    public async Task Pipe_WithXmlZeroingMemoryPoolOverCanaryPool_DeserializeAndSerialize_ValidMalformedAndCanceled_ZeroesAllBuffers()
    {
        // 1. Valid Pipe round-trip: SerializeAsync(PipeWriter) -> DeserializeAsync(PipeReader)
        {
            var canary = new CanaryArrayPool();
            var pipe = new Pipe(new PipeOptions(pool: new XmlZeroingMemoryPool(canary), useSynchronizationContext: false));
            var input = new SamplePayload { Secret = "SECRET_PIPE_ROUNDTRIP_PHI" };

            await XmlSerializer.SerializeAsync(pipe.Writer, input);
            await pipe.Writer.CompleteAsync();

            SamplePayload? roundTripped = await XmlSerializer.DeserializeAsync<SamplePayload>(pipe.Reader);
            await pipe.Reader.CompleteAsync();

            roundTripped.ShouldNotBeNull();
            roundTripped!.Secret.ShouldBe("SECRET_PIPE_ROUNDTRIP_PHI");
            canary.TotalRents.ShouldBeGreaterThan(0);
            canary.AssertAllReturnedAndZeroed(requireZeroedOnEntry: true);
        }

        // 2. Malformed XML over PipeReader still zeroes and returns all pipe buffers
        {
            var canary = new CanaryArrayPool();
            var pipe = new Pipe(new PipeOptions(pool: new XmlZeroingMemoryPool(canary), useSynchronizationContext: false));
            await pipe.Writer.WriteAsync(Encoding.UTF8.GetBytes("<SamplePayload><Secret>SECRET_BROKEN_PHI"));
            await pipe.Writer.CompleteAsync();

            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
                await XmlSerializer.DeserializeAsync<SamplePayload>(pipe.Reader));
            await pipe.Reader.CompleteAsync();

            canary.TotalRents.ShouldBeGreaterThan(0);
            canary.AssertAllReturnedAndZeroed(requireZeroedOnEntry: true);
        }

        // 3. Canceled DeserializeAsync over PipeReader still zeroes and returns all pipe buffers
        {
            var canary = new CanaryArrayPool();
            var pipe = new Pipe(new PipeOptions(pool: new XmlZeroingMemoryPool(canary), useSynchronizationContext: false));
            await pipe.Writer.WriteAsync(Encoding.UTF8.GetBytes("<SamplePayload><Secret>SECRET_CANCELED_PHI</Secret>"));
            using var cts = new CancellationTokenSource();
            await cts.CancelAsync();

            await Should.ThrowAsync<OperationCanceledException>(async () =>
                await XmlSerializer.DeserializeAsync<SamplePayload>(pipe.Reader, cancellationToken: cts.Token));
            await pipe.Reader.CompleteAsync();
            await pipe.Writer.CompleteAsync();

            canary.TotalRents.ShouldBeGreaterThan(0);
            canary.AssertAllReturnedAndZeroed(requireZeroedOnEntry: true);
        }
    }

    [XmlRoot("FlatAttrRecord")]
    public sealed class FlatAttrRecord
    {
        [XmlAttribute("id")]
        public int Id { get; set; }

        [XmlAttribute("active")]
        public bool Active { get; set; }

        public string? Name { get; set; }
    }

    [XmlRoot("FlatAttrThrowingRecord")]
    public sealed class FlatAttrThrowingRecord
    {
        [XmlAttribute("id")]
        public int Id => 7;

        [XmlAttribute("active")]
        public bool Active => true;

        public string Bomb => throw new InvalidOperationException("flat attribute getter boom");
    }

    [Test]
    public async Task SerializeAsync_Stream_FlatCandidateWithIntAndBoolAttributes_HappyPathGetterThrowAndCancellation()
    {
        // 1. Happy path exercising WriteFlatRootAsync candidate with int & bool attributes (and _pendingAttrArena)
        using (var ms = new MemoryStream())
        {
            var record = new FlatAttrRecord { Id = 42, Active = true, Name = "Alice" };
            await XmlSerializer.SerializeAsync(ms, record);
            string xml = Encoding.UTF8.GetString(ms.ToArray());
            xml.ShouldContain("id=\"42\"", Case.Sensitive);
            xml.ShouldContain("active=\"true\"", Case.Sensitive);
            xml.ShouldContain("<Name>Alice</Name>", Case.Sensitive);
        }

        // 2. Mid-write property getter throw (candidate must be disposed in finally without closing caller Stream)
        using (var ms = new MemoryStream())
        {
            var ex = await Should.ThrowAsync<Exception>(async () =>
                await XmlSerializer.SerializeAsync(ms, new FlatAttrThrowingRecord()));
            (ex is InvalidOperationException || ex.InnerException is InvalidOperationException).ShouldBeTrue();
            ms.CanWrite.ShouldBeTrue("Borrowed destination stream must remain open after serialization failure.");
        }

        // 3. Pre-canceled token aborts cleanly and leaves caller Stream open
        using (var ms = new MemoryStream())
        using (var cts = new CancellationTokenSource())
        {
            await cts.CancelAsync();
            await Should.ThrowAsync<OperationCanceledException>(async () =>
                await XmlSerializer.SerializeAsync(ms, new FlatAttrRecord { Id = 9, Active = false, Name = "Bob" }, cancellationToken: cts.Token));
            ms.CanWrite.ShouldBeTrue();
        }
    }

    [Test]
    public async Task SerializeAsync_FramedDocuments_MidItemAbort_DoesNotEmitForgedClosingTagsAndZeroesAllBuffers()
    {
        var canary = new CanaryArrayPool();
        var pipe = new Pipe(new PipeOptions(pool: new XmlZeroingMemoryPool(canary), useSynchronizationContext: false));

        static async IAsyncEnumerable<FlatAttrThrowingRecord> ThrowingItems()
        {
            await Task.Yield();
            yield return new FlatAttrThrowingRecord();
        }

        var ex = await Should.ThrowAsync<Exception>(async () =>
            await XmlSerializer.SerializeAsyncEnumerable(pipe.Writer, ThrowingItems(), XmlAsyncSequenceMode.FramedDocuments));
        (ex is InvalidOperationException || ex.InnerException is InvalidOperationException).ShouldBeTrue();

        await pipe.Writer.CompleteAsync();
        using var observed = new MemoryStream();
        while (true)
        {
            ReadResult r = await pipe.Reader.ReadAsync();
            foreach (ReadOnlyMemory<byte> seg in r.Buffer)
                observed.Write(seg.Span);
            pipe.Reader.AdvanceTo(r.Buffer.End);
            if (r.IsCompleted) break;
        }
        await pipe.Reader.CompleteAsync();

        // AbortAndDispose must NOT synthesize a closing </FlatAttrThrowingRecord> tag on mid-element failure.
        string partial = Encoding.UTF8.GetString(observed.ToArray());
        partial.ShouldNotContain("</FlatAttrThrowingRecord>", Case.Sensitive);

        canary.TotalRents.ShouldBeGreaterThan(0);
        canary.AssertAllReturnedAndZeroed(requireZeroedOnEntry: true);
    }
}
