using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using CoreXml.Cryptography;
using CoreXml.Cryptography.XAdES;
using CoreXml.Cryptography.XAdES.Tests;
using CoreXml.Packaging.Zip;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Packaging.Asic.Tests;

[TestFixture]
public sealed class AsicFailurePathTests
{
    private static readonly byte[] SampleXml = "<doc id=\"1\">ok</doc>"u8.ToArray();

    [TestCase(AsicContainerKind.AsicS, 2)] // 1 payload + 2 metadata (mimetype + signatures.xml) = 3 > MaxEntries(2)
    [TestCase(AsicContainerKind.AsicE, 3)] // 1 payload + 3 metadata (mimetype + manifest + signatures.xml) = 4 > MaxEntries(3)
    public async Task AsicContainerWriter_EntryCountIncludingMetadataExceedsMaxEntries_FailsBeforeWritingBytes(
        AsicContainerKind kind,
        int maxEntries)
    {
        using var pki = new SyntheticPki();
        XmlSigningCredentials creds = XmlSigningCredentials.FromRsa(pki.SignerRsa, pki.SignerRsaCert);
        var opts = new AsicSigningOptions
        {
            Kind = kind,
            Limits = new AsicLimits { MaxEntries = maxEntries },
        };

        using var ms = new MemoryStream();
        AsicException ex = await Should.ThrowAsync<AsicException>(async () =>
            await AsicContainerWriter.CreateAndSignAsync(
                ms,
                [new AsicEntryInput("payload.xml", SampleXml, "application/xml")],
                creds,
                opts,
                leaveOpen: true));

        ex.FailureKind.ShouldBe(AsicFailureKind.LimitExceeded);
        ex.FailureCode.ShouldBe("CXML_ASIC_LIMIT_ENTRIES");
        ms.Length.ShouldBe(0);
    }

    [TestCase("nested.zip")]
    [TestCase("attachments/nested.docx")]
    public async Task AsicContainerWriter_NestedArchivePayload_FailsBeforeWritingBytes(string nestedPath)
    {
        using var pki = new SyntheticPki();
        XmlSigningCredentials creds = XmlSigningCredentials.FromRsa(pki.SignerRsa, pki.SignerRsaCert);
        var opts = new AsicSigningOptions
        {
            Kind = AsicContainerKind.AsicE,
            Limits = new AsicLimits { AllowNestedArchives = false },
        };

        using var ms = new MemoryStream();
        AsicException ex = await Should.ThrowAsync<AsicException>(async () =>
            await AsicContainerWriter.CreateAndSignAsync(
                ms,
                [new AsicEntryInput(nestedPath, "PK\x03\x04fake"u8.ToArray(), "application/octet-stream")],
                creds,
                opts,
                leaveOpen: true));

        ex.FailureKind.ShouldBe(AsicFailureKind.ZipPackageError);
        ms.Length.ShouldBe(0);
    }

    [Test]
    public async Task AsicContainerReader_Verify_CorruptDeflateManifestSignaturesAndPayload_NormalizedToAsicException()
    {
        using var pki = new SyntheticPki();
        XmlSigningCredentials creds = XmlSigningCredentials.FromRsa(pki.SignerRsa, pki.SignerRsaCert);
        var signerTrust = new PinnedCertificateTrustPolicy([pki.SignerRsaCert], enforceValidityWindow: false);

        using var validMs = new MemoryStream();
        await AsicContainerWriter.CreateAndSignAsync(
            validMs,
            [new AsicEntryInput("invoice.xml", SampleXml, "application/xml")],
            creds,
            new AsicSigningOptions { Kind = AsicContainerKind.AsicE, SigningTimeUtc = pki.BaseTimeUtc },
            leaveOpen: true);
        byte[] validZip = validMs.ToArray();

        foreach (string entryToCorrupt in new[] { "META-INF/manifest.xml", "META-INF/signatures.xml", "invoice.xml" })
        {
            byte[] corrupted = CorruptDeflateEntryPayload(validZip, entryToCorrupt);
            using var ms = new MemoryStream(corrupted);
            using AsicContainerReader reader = AsicContainerReader.Open(ms, leaveOpen: true);
            AsicException ex = Should.Throw<AsicException>(() => reader.Verify(signerTrust));
            ex.FailureKind.ShouldBe(AsicFailureKind.ZipPackageError);
        }
    }

    [Test]
    public void AsicContainerReader_Verify_MalformedManifestOrSignatureEncoding_NormalizedToAsicException()
    {
        using var pki = new SyntheticPki();
        var signerTrust = new PinnedCertificateTrustPolicy([pki.SignerRsaCert], enforceValidityWindow: false);

        // 1. Invalid UTF-8 bytes in META-INF/manifest.xml
        using (var ms = new MemoryStream())
        {
            using (var w = XmlZipPackageWriter.Create(ms, leaveOpen: true))
            {
                w.WriteStoredFirstEntry(AsicConstants.AsicEMediaType);
                w.AddEntry("doc.xml", SampleXml);
                w.AddEntry("META-INF/manifest.xml", [0xFF, 0xFE, 0xFF, 0xFF]);
                w.AddEntry("META-INF/signatures.xml", "<asic:XAdESSignatures xmlns:asic=\"http://uri.etsi.org/02918/v1.2.1#\"/>"u8);
                w.Finish();
            }

            ms.Position = 0;
            using AsicContainerReader reader = AsicContainerReader.Open(ms, leaveOpen: true);
            AsicException ex = Should.Throw<AsicException>(() => reader.Verify(signerTrust));
            ex.FailureKind.ShouldBe(AsicFailureKind.InvalidManifest);
        }

        // 2. Invalid UTF-8 bytes in META-INF/signatures.xml
        using (var ms = new MemoryStream())
        {
            using (var w = XmlZipPackageWriter.Create(ms, leaveOpen: true))
            {
                w.WriteStoredFirstEntry(AsicConstants.AsicSMediaType);
                w.AddEntry("doc.xml", SampleXml);
                w.AddEntry("META-INF/signatures.xml", [0xFF, 0xFE, 0xFF, 0xFF]);
                w.Finish();
            }

            ms.Position = 0;
            using AsicContainerReader reader = AsicContainerReader.Open(ms, leaveOpen: true);
            AsicException ex = Should.Throw<AsicException>(() => reader.Verify(signerTrust));
            ex.FailureKind.ShouldBe(AsicFailureKind.InvalidSignatureWrapper);
        }
    }

    [Test]
    public async Task AsicContainerReader_Verify_HonorsCancellationInsideEntryHashLoop()
    {
        using var pki = new SyntheticPki();
        XmlSigningCredentials creds = XmlSigningCredentials.FromRsa(pki.SignerRsa, pki.SignerRsaCert);
        var signerTrust = new PinnedCertificateTrustPolicy([pki.SignerRsaCert], enforceValidityWindow: false);

        // Payload > 256 KiB incompressible so HashSingleEntryStream performs multiple 64 KiB read iterations.
        byte[] largePayload = new byte[512 * 1024];
        new Random(1527).NextBytes(largePayload);

        using var ms = new MemoryStream();
        await AsicContainerWriter.CreateAndSignAsync(
            ms,
            [new AsicEntryInput("large.bin", largePayload, "application/octet-stream")],
            creds,
            new AsicSigningOptions
            {
                Kind = AsicContainerKind.AsicS,
                SigningTimeUtc = pki.BaseTimeUtc,
                CompressionLevel = CompressionLevel.NoCompression,
            },
            leaveOpen: true);

        byte[] zipBytes = ms.ToArray();
        long payloadStart;
        long payloadEnd;
        using (var probeMs = new MemoryStream(zipBytes))
        using (var probeZip = XmlZipPackageReader.Open(probeMs, leaveOpen: true))
        {
            XmlZipEntryInfo entry = probeZip.Entries.Single(e => string.Equals(e.NormalizedPath, "large.bin", StringComparison.Ordinal));
            int lfhOffset = checked((int)entry.LocalHeaderOffset);
            ushort nameLen = BinaryPrimitives.ReadUInt16LittleEndian(zipBytes.AsSpan(lfhOffset + 26, 2));
            ushort extraLen = BinaryPrimitives.ReadUInt16LittleEndian(zipBytes.AsSpan(lfhOffset + 28, 2));
            payloadStart = lfhOffset + 30 + nameLen + extraLen;
            payloadEnd = payloadStart + entry.CompressedLength;
        }

        using var cts = new CancellationTokenSource();
        using var verifyMs = new MemoryStream(zipBytes);
        using var cancelDuringHash = new CancelOnPayloadRangeReadStream(verifyMs, cts, payloadStart, payloadEnd, triggerAfterPayloadReads: 2);
        using AsicContainerReader reader = AsicContainerReader.Open(cancelDuringHash, leaveOpen: true);

        // Arm cancellation ONLY after Open() completes so Open() cannot trigger it prematurely.
        cancelDuringHash.Arm();
        cts.IsCancellationRequested.ShouldBeFalse();

        Should.Throw<OperationCanceledException>(() => reader.Verify(signerTrust, cts.Token));
        cts.IsCancellationRequested.ShouldBeTrue();
        cancelDuringHash.PayloadReads.ShouldBeGreaterThanOrEqualTo(2);
        cancelDuringHash.PayloadBytesRead.ShouldBeGreaterThan(0);
        cancelDuringHash.PayloadBytesRead.ShouldBeLessThan(largePayload.Length);
    }

    private static byte[] CorruptDeflateEntryPayload(byte[] zipBytes, string targetEntryName)
    {
        byte[] copy = zipBytes.ToArray();
        using var ms = new MemoryStream(copy);
        using var reader = XmlZipPackageReader.Open(ms, leaveOpen: true);
        XmlZipEntryInfo entry = reader.Entries.Single(e => string.Equals(e.NormalizedPath, targetEntryName, StringComparison.Ordinal));
        // Overwrite first few bytes of the deflate payload with invalid block header bits (0xFF).
        int lfhOffset = checked((int)entry.LocalHeaderOffset);
        ushort nameLen = BinaryPrimitives.ReadUInt16LittleEndian(copy.AsSpan(lfhOffset + 26, 2));
        ushort extraLen = BinaryPrimitives.ReadUInt16LittleEndian(copy.AsSpan(lfhOffset + 28, 2));
        int offset = lfhOffset + 30 + nameLen + extraLen;
        int len = (int)Math.Min(entry.CompressedLength, 8);
        for (int i = 0; i < len; i++)
            copy[offset + i] = 0xFF;
        return copy;
    }

    private sealed class CancelOnPayloadRangeReadStream(
        Stream inner,
        CancellationTokenSource cts,
        long payloadStart,
        long payloadEnd,
        int triggerAfterPayloadReads) : Stream
    {
        private bool _armed;
        public int PayloadReads { get; private set; }
        public long PayloadBytesRead { get; private set; }
        public void Arm() => _armed = true;
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            long posBefore = inner.Position;
            int r = inner.Read(buffer);
            if (_armed && r > 0 && posBefore >= payloadStart && posBefore < payloadEnd)
            {
                PayloadReads++;
                PayloadBytesRead += r;
                if (PayloadReads >= triggerAfterPayloadReads)
                    cts.Cancel();
            }
            return r;
        }
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
