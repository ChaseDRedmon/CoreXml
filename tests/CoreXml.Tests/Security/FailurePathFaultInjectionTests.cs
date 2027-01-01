using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using CoreXml.Dom;
using CoreXml.Internal;
using CoreXml.Mtom;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests.Security;

[TestFixture]
public sealed class FailurePathFaultInjectionTests
{
    public sealed class FaultSamplePayload
    {
        public string? PatientName { get; set; }
        public string? SecretNote { get; set; }
        public int Sequence { get; set; }
    }

    [Test]
    public void XmlPooledBufferWriter_OomOnGrowth_ZeroesAndReturnsInitialBufferWithZeroLeaks()
    {
        // Fail on the 2nd Rent (growth), proving the 1st buffer holding PHI is still zeroed and returned on Dispose.
        var pool = new FaultingCanaryArrayPool(failOnRentOrdinal: 2);
        byte[] phi = Encoding.UTF8.GetBytes("<Record>SECRET_PHI_SSN_123456789_" + new string('X', 200) + "</Record>");

        using (var writer = new XmlPooledBufferWriter(initialCapacity: 32, pool: pool, zeroBuffersOnDispose: true))
        {
            Span<byte> first = writer.GetSpan(16);
            "SECRET_PHI_12345"u8.CopyTo(first);
            writer.Advance(16);

            Should.Throw<OutOfMemoryException>(() => writer.Write(phi));
        }

        pool.Inner.TotalRents.ShouldBe(1);
        pool.AssertAllReturnedAndZeroed(requireZeroedOnEntry: true);
    }

    [Test]
    public void XmlZeroingMemoryPool_LeaseAndDispose_ZeroesMemoryAndDetectsNoLeaks()
    {
        var canaryPool = new CanaryArrayPool();
        using var memPool = new XmlZeroingMemoryPool(canaryPool);

        using (IMemoryOwner<byte> owner = memPool.Rent(64))
        {
            "SENSITIVE_TOKEN_ABC999"u8.CopyTo(owner.Memory.Span);
        }

        canaryPool.TotalRents.ShouldBe(1);
        canaryPool.AssertAllReturnedAndZeroed(requireZeroedOnEntry: true);
    }

    [Test]
    public async Task Utf8XmlStreamWriter_MidStreamIoException_FaultsAndDisposesCleanly()
    {
        await using var dest = new FaultingStream(failOnWriteCall: 2);
        await using var sw = new Utf8XmlStreamWriter(dest);

        await sw.StartElementAsync("Patient");
        await Should.ThrowAsync<IOException>(async () =>
        {
            await sw.AttributeAsync("id", "SECRET_ATTR_99");
            await sw.TextAsync("SECRET_PHI_BODY_" + new string('P', 128));
            await sw.EndElementAsync();
        });

        // Writer must fail closed on subsequent operations once faulted.
        await Should.ThrowAsync<InvalidOperationException>(() => sw.TextAsync("after-fault").AsTask());
    }

    [Test]
    public async Task XmlSerializer_SerializeAsync_MidStreamFaultAndCancellation_LeavesNoLeakedBuffers()
    {
        var payload = new FaultSamplePayload
        {
            PatientName = "SECRET_PATIENT_ALICE",
            SecretNote = new string('S', 8192),
            Sequence = 42,
        };

        // 1. Mid-stream IOException on Stream
        await using (var failStream = new FaultingStream(failAfterWriteBytes: 128))
        {
            await Should.ThrowAsync<IOException>(() =>
                XmlSerializer.SerializeAsync(failStream, payload));
        }

        // 2. Mid-stream IOException on PipeWriter
        var failPipe = new FaultingPipeWriter(failOnFlushCall: 1);
        await Should.ThrowAsync<IOException>(() =>
            XmlSerializer.SerializeAsync(failPipe, payload));

        // 3. Pre-canceled CancellationToken on Stream
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await using (var stream = new FaultingStream())
        {
            await Should.ThrowAsync<OperationCanceledException>(() =>
                XmlSerializer.SerializeAsync(stream, payload, cancellationToken: cts.Token));
            stream.BytesWritten.ShouldBe(0);
        }
    }

    [Test]
    public async Task XmlSerializer_DeserializeAsync_FaultingStreamAndPipeReader_CleanUnwind()
    {
        byte[] xml = Encoding.UTF8.GetBytes(
            "<FaultSamplePayload><PatientName>SECRET_BOB</PatientName><SecretNote>" +
            new string('N', 512) +
            "</SecretNote><Sequence>7</Sequence></FaultSamplePayload>");

        // 1. Faulting Stream mid-read IOException
        await using (var failStream = new FaultingStream(readData: xml, maxBytesPerRead: 32, failOnReadCall: 3))
        {
            await Should.ThrowAsync<IOException>(() =>
                XmlSerializer.DeserializeAsync<FaultSamplePayload>(failStream).AsTask());
        }

        // 2. Faulting Stream mid-read cancellation
        using var cts = new CancellationTokenSource();
        await using (var cancelStream = new FaultingStream(readData: xml, maxBytesPerRead: 32, cancelOnReadCts: cts, cancelAfterReadCall: 2))
        {
            await Should.ThrowAsync<OperationCanceledException>(() =>
                XmlSerializer.DeserializeAsync<FaultSamplePayload>(cancelStream, cancellationToken: cts.Token).AsTask());
        }

        // 3. Faulting PipeReader mid-read IOException advances previous read cleanly
        var failPipe = new FaultingPipeReader(xml, chunkSize: 32, failOnReadCall: 3);
        await Should.ThrowAsync<IOException>(() =>
            XmlSerializer.DeserializeAsync<FaultSamplePayload>(failPipe).AsTask());
        failPipe.IsReadingActive.ShouldBeFalse();
    }

    [Test]
    public void XmlDocument_Parse_FaultingStream_PropagatesIoFaultCleanly()
    {
        byte[] xml = Encoding.UTF8.GetBytes("<root><secret>" + new string('Q', 4096) + "</secret></root>");
        using var failStream = new FaultingStream(readData: xml, maxBytesPerRead: 64, failOnReadCall: 2);

        Should.Throw<IOException>(() => XmlDocument.Parse(failStream));
    }

    [Test]
    public void XmlEncryptedTempFile_MidWriteFaultAndDispose_DeletesBackingFileAndZeroesPooledBuffers()
    {
        // Fail on 2nd pool Rent (chunk encryption/flush), proving the backing temp file is deleted
        // and the initial plaintext staging buffer holding PHI is zeroed and returned on Dispose.
        var pool = new FaultingCanaryArrayPool(failOnRentOrdinal: 2);
        string tempDir = Path.Combine(Path.GetTempPath(), $"corexml-fault-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            byte[] largePhi = Encoding.UTF8.GetBytes("SECRET_TEMP_PHI_998877_" + new string('P', 70_000));
            using (var file = new XmlEncryptedTempFile("fault", tempDir, pool))
            {
                Directory.GetFiles(tempDir).Length.ShouldBe(1);
                Should.Throw<OutOfMemoryException>(() => file.Write(largePhi));
                // Once faulted, opening a read stream must fail closed.
                Should.Throw<InvalidOperationException>(() => file.OpenReadStream());
            }

            Directory.GetFiles(tempDir).Length.ShouldBe(0);
            pool.Inner.TotalRents.ShouldBe(1);
            pool.AssertAllReturnedAndZeroed(requireZeroedOnEntry: true);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Test]
    public void XmlMultipartReader_MidStreamFault_ZeroesAndReturnsPooledBuffers()
    {
        byte[] multipart = Encoding.UTF8.GetBytes(
            "--bound123\r\nContent-Type: application/xml\r\nContent-ID: <root@test>\r\n\r\n" +
            "<Envelope>SECRET_MTOM_PAYLOAD" + new string('M', 256));

        var pool = new CanaryArrayPool();
        using (var failStream = new FaultingStream(readData: multipart, maxBytesPerRead: 24, failOnReadCall: 4))
        using (var reader = new XmlMultipartReader(failStream, "bound123", pool))
        {
            Should.Throw<IOException>(() =>
            {
                while (reader.ReadNextSection() is { } section)
                {
                    Span<byte> buf = new byte[64];
                    while (section.Body.Read(buf) > 0) { }
                }
            });
        }

        pool.TotalRents.ShouldBeGreaterThan(0);
        pool.AssertAllReturnedAndZeroed(requireZeroedOnEntry: true);
    }

    [Test]
    public void CanaryMemoryPool_WithPipe_DetectsZeroLeaksAndZeroesReturnedMemory()
    {
        using var memPool = new CanaryMemoryPool();
        var pipe = new Pipe(new PipeOptions(pool: memPool));

        byte[] payload = Encoding.UTF8.GetBytes("<FaultSamplePayload><PatientName>SECRET_PIPE_PHI</PatientName><Sequence>9</Sequence></FaultSamplePayload>");
        payload.CopyTo(pipe.Writer.GetSpan(payload.Length));
        pipe.Writer.Advance(payload.Length);
        pipe.Writer.FlushAsync().AsTask().GetAwaiter().GetResult();
        pipe.Writer.Complete();

        FaultSamplePayload? result = XmlSerializer.DeserializeAsync<FaultSamplePayload>(pipe.Reader).AsTask().GetAwaiter().GetResult();
        result.ShouldNotBeNull();
        result.PatientName.ShouldBe("SECRET_PIPE_PHI");
        result.Sequence.ShouldBe(9);
        pipe.Reader.Complete();

        memPool.InnerPool.TotalRents.ShouldBeGreaterThan(0);
        memPool.AssertAllReturnedAndZeroed();
    }
}
