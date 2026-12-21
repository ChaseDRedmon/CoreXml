using System.Buffers;
using System.IO.Pipelines;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Cryptography;
using Xunit;

namespace SystemTextXml.Cryptography.Tests;

public sealed class SyncDetachedVerificationTests : IDisposable
{
    private readonly RSA _rsa;
    private readonly X509Certificate2 _cert;
    private readonly PinnedCertificateTrustPolicy _trustPolicy;
    private readonly XmlSigningCredentials _credentials;

    public SyncDetachedVerificationTests()
    {
        _rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=sync-detached.stx.invalid", _rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        _cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        _trustPolicy = new PinnedCertificateTrustPolicy([_cert], requireDigitalSignatureKeyUsage: true);
        _credentials = XmlSigningCredentials.FromCertificate(_cert);
    }

    public void Dispose()
    {
        _cert.Dispose();
        _rsa.Dispose();
    }

    [Fact]
    public async Task ComputeDigest_SyncMatchesAsync_ForMemorySequenceAndStream_AndTeeHashers()
    {
        byte[] binary = Encoding.UTF8.GetBytes("binary-payload-0123456789");
        byte[] base64 = Encoding.UTF8.GetBytes(Convert.ToBase64String(binary));
        byte[] xml = Encoding.UTF8.GetBytes("<doc xmlns=\"urn:test\"><item b=\"2\" a=\"1\">hi</item></doc>");

        // Binary (memory & stream) + tee hasher
        using var teeSync = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        XmlDetachedDigestResult binMemSync = XmlDetachedResource.FromBinary("urn:bin", binary).ComputeDigest(XmlDigestAlgorithm.Sha256, teeHashers: [teeSync]);
        XmlDetachedDigestResult binMemAsync = await XmlDetachedResource.FromBinary("urn:bin", binary).ComputeDigestAsync(XmlDigestAlgorithm.Sha256);
        Assert.Equal(binMemAsync.Digest, binMemSync.Digest);
        Assert.Equal(binMemAsync.ConsumedBytes, binMemSync.ConsumedBytes);
        Assert.Equal(binMemSync.Digest, teeSync.GetHashAndReset());

        using var binStreamSync = new MemoryStream(binary);
        using var binStreamAsync = new MemoryStream(binary);
        XmlDetachedDigestResult binStrSync = XmlDetachedResource.FromBinary("urn:bin", binStreamSync).ComputeDigest(XmlDigestAlgorithm.Sha256);
        XmlDetachedDigestResult binStrAsync = await XmlDetachedResource.FromBinary("urn:bin", binStreamAsync).ComputeDigestAsync(XmlDigestAlgorithm.Sha256);
        Assert.Equal(binStrAsync.Digest, binStrSync.Digest);
        Assert.Equal(binary.Length, binStrSync.ConsumedBytes);

        // Base64 (memory & stream) + tee hasher
        using var b64Tee = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        XmlDetachedDigestResult b64MemSync = XmlDetachedResource.FromBase64("urn:b64", base64).ComputeDigest(XmlDigestAlgorithm.Sha256, teeHashers: [b64Tee]);
        XmlDetachedDigestResult b64MemAsync = await XmlDetachedResource.FromBase64("urn:b64", base64).ComputeDigestAsync(XmlDigestAlgorithm.Sha256);
        Assert.Equal(b64MemAsync.Digest, b64MemSync.Digest);
        Assert.Equal(b64MemSync.Digest, b64Tee.GetHashAndReset());

        using var b64StreamSync = new MemoryStream(base64);
        using var b64StreamAsync = new MemoryStream(base64);
        XmlDetachedDigestResult b64StrSync = XmlDetachedResource.FromBase64("urn:b64", b64StreamSync).ComputeDigest(XmlDigestAlgorithm.Sha256);
        XmlDetachedDigestResult b64StrAsync = await XmlDetachedResource.FromBase64("urn:b64", b64StreamAsync).ComputeDigestAsync(XmlDigestAlgorithm.Sha256);
        Assert.Equal(b64StrAsync.Digest, b64StrSync.Digest);

        // XML (memory, multi-segment sequence, stream) + tee hasher
        using var xmlTee = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        XmlDetachedDigestResult xmlMemSync = XmlDetachedResource.FromXml("urn:xml", xml).ComputeDigest(XmlDigestAlgorithm.Sha256, teeHashers: [xmlTee]);
        XmlDetachedDigestResult xmlMemAsync = await XmlDetachedResource.FromXml("urn:xml", xml).ComputeDigestAsync(XmlDigestAlgorithm.Sha256);
        Assert.Equal(xmlMemAsync.Digest, xmlMemSync.Digest);
        Assert.Equal(xmlMemSync.Digest, xmlTee.GetHashAndReset());

        ReadOnlySequence<byte> seq = CreateTwoSegmentSequence(xml, xml.Length / 2);
        XmlDetachedDigestResult xmlSeqSync = XmlDetachedResource.FromXml("urn:xml", seq).ComputeDigest(XmlDigestAlgorithm.Sha256);
        Assert.Equal(xmlMemAsync.Digest, xmlSeqSync.Digest);

        using var xmlStreamSync = new MemoryStream(xml);
        using var xmlTeeStream = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        XmlDetachedDigestResult xmlStrSync = XmlDetachedResource.FromXml("urn:xml", xmlStreamSync).ComputeDigest(XmlDigestAlgorithm.Sha256, teeHashers: [xmlTeeStream]);
        Assert.Equal(xmlMemAsync.Digest, xmlStrSync.Digest);
        Assert.Equal(xmlStrSync.Digest, xmlTeeStream.GetHashAndReset());
    }

    [Fact]
    public async Task ComputeDigest_PipeReader_ThrowsNotSupportedWithoutConsuming()
    {
        byte[] payload = Encoding.UTF8.GetBytes("pipe-backed-payload");
        var pipe = new Pipe();
        await pipe.Writer.WriteAsync(payload);
        await pipe.Writer.CompleteAsync();

        XmlDetachedResource resource = XmlDetachedResource.FromBinary("urn:pipe", pipe.Reader);
        Assert.Throws<NotSupportedException>(() => resource.ComputeDigest(XmlDigestAlgorithm.Sha256));

        // Resource must remain unconsumed and still usable via ComputeDigestAsync.
        XmlDetachedDigestResult asyncResult = await resource.ComputeDigestAsync(XmlDigestAlgorithm.Sha256);
        Assert.Equal(payload.Length, asyncResult.ConsumedBytes);
        Assert.Equal(SHA256.HashData(payload), asyncResult.Digest);
    }

    [Fact]
    public void ComputeDigest_EnforcesInputAndDecodedBase64Limits()
    {
        byte[] payload = Encoding.UTF8.GetBytes("0123456789ABCDEF");
        var tightLimits = new XmlSecurityLimits { MaxInputBytes = payload.Length - 1 };

        XmlSecurityException binEx = Assert.Throws<XmlSecurityException>(
            () => XmlDetachedResource.FromBinary("urn:bin", payload).ComputeDigest(XmlDigestAlgorithm.Sha256, tightLimits));
        Assert.Equal(XmlSecurityFailureKind.LimitExceeded, binEx.FailureKind);

        using var binStream = new MemoryStream(payload);
        XmlSecurityException streamEx = Assert.Throws<XmlSecurityException>(
            () => XmlDetachedResource.FromBinary("urn:bin", binStream).ComputeDigest(XmlDigestAlgorithm.Sha256, tightLimits));
        Assert.Equal(XmlSecurityFailureKind.LimitExceeded, streamEx.FailureKind);

        byte[] base64 = Encoding.UTF8.GetBytes(Convert.ToBase64String(payload));
        var tightB64 = new XmlSecurityLimits { MaxDecodedBase64Bytes = payload.Length - 1 };
        XmlSecurityException b64Ex = Assert.Throws<XmlSecurityException>(
            () => XmlDetachedResource.FromBase64("urn:b64", base64).ComputeDigest(XmlDigestAlgorithm.Sha256, tightB64));
        Assert.Equal(XmlSecurityFailureKind.LimitExceeded, b64Ex.FailureKind);
    }

    [Fact]
    public async Task VerifyDetached_AndVerifyMultiReference_SyncRoundTripAndHoldback()
    {
        byte[] binary = Encoding.UTF8.GetBytes("detached-binary-data");
        byte[] base64 = Encoding.UTF8.GetBytes(Convert.ToBase64String(Encoding.UTF8.GetBytes("detached-b64-data")));
        byte[] xml = Encoding.UTF8.GetBytes("<part xmlns=\"urn:det\">ok</part>");

        byte[] sig = await XmlStreamingSignature.SignDetachedAsync(
            [
                XmlDetachedResource.FromBinary("part.bin", binary),
                XmlDetachedResource.FromBase64("part.b64", base64),
                XmlDetachedResource.FromXml("part.xml", xml),
            ],
            _credentials);

        using (VerifiedXmlSignatureBundle bundle = XmlStreamingSignature.VerifyDetached(
            sig,
            [
                XmlDetachedResource.FromBinary("part.bin", binary),
                XmlDetachedResource.FromBase64("part.b64", base64),
                XmlDetachedResource.FromXml("part.xml", xml),
            ],
            _trustPolicy))
        {
            Assert.Equal(3, bundle.References.Count);
        }

        // Tampered detached resource rejects fail-closed.
        byte[] tampered = (byte[])binary.Clone();
        tampered[0] ^= 0xFF;
        XmlSecurityException mismatch = Assert.Throws<XmlSecurityException>(() => XmlStreamingSignature.VerifyDetached(
            sig,
            [
                XmlDetachedResource.FromBinary("part.bin", tampered),
                XmlDetachedResource.FromBase64("part.b64", base64),
                XmlDetachedResource.FromXml("part.xml", xml),
            ],
            _trustPolicy));
        Assert.Equal(XmlSecurityFailureKind.AuthenticationFailed, mismatch.FailureKind);

        // Input size limit enforced on signature XML itself.
        var sigLimits = new XmlVerificationOptions
        {
            Profile = XmlSignatureProfile.DetachedRsaSha256V1,
            Limits = new XmlSecurityLimits { MaxInputBytes = sig.Length - 1 },
        };
        XmlSecurityException limitEx = Assert.Throws<XmlSecurityException>(() => XmlStreamingSignature.VerifyDetached(
            sig,
            [
                XmlDetachedResource.FromBinary("part.bin", binary),
                XmlDetachedResource.FromBase64("part.b64", base64),
                XmlDetachedResource.FromXml("part.xml", xml),
            ],
            _trustPolicy,
            sigLimits));
        Assert.Equal(XmlSecurityFailureKind.LimitExceeded, limitEx.FailureKind);

        // VerifyMultiReference sync path with mixed same-document XML + detached binary.
        byte[] hostDoc = Encoding.UTF8.GetBytes("<Envelope xmlns=\"urn:env\"><Body Id=\"b1\"><Item>val</Item></Body><Header Id=\"h1\"/></Envelope>");
        var envName = new XmlExpandedName("Envelope", "urn:env");
        XmlTargetSelector bodySel = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Body", "urn:env"), XmlIdAttributeRule.Id, [envName]);
        XmlTargetSelector headerSel = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Header", "urn:env"), XmlIdAttributeRule.Id, [envName]);
        var multiProfile = new XmlSignatureProfile(
            "stx-sync-multiref-detached/v1",
            [XmlSignatureAlgorithm.RsaSha256],
            [XmlDigestAlgorithm.Sha256],
            [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
            [],
            XmlIdAttributeRule.Id,
            allowWholeDocumentReference: false,
            allowSameDocumentIdReference: true,
            allowMultipleReferences: true,
            allowDetachedReferences: true);
        var multiSignOpts = new XmlSigningOptions { Profile = multiProfile };
        var multiVerifyOpts = new XmlVerificationOptions { Profile = multiProfile };

        byte[] multiSigned = await XmlStreamingSignature.SignMultiReferenceAsync(
            hostDoc,
            [bodySel],
            headerSel,
            _credentials,
            [XmlDetachedResource.FromBinary("att.bin", binary)],
            multiSignOpts);

        using (VerifiedXmlSignatureBundle multiBundle = XmlStreamingSignature.VerifyMultiReference(
            multiSigned,
            [
                XmlExpectedReference.ForIdentifiedElement(bodySel),
                XmlExpectedReference.ForDetachedResource(XmlDetachedResource.FromBinary("att.bin", binary)),
            ],
            headerSel,
            _trustPolicy,
            multiVerifyOpts))
        {
            Assert.Equal(2, multiBundle.References.Count);
        }

        // Holdback: second reference (detached) fails -> entire VerifyMultiReference call fails with AuthenticationFailed.
        XmlSecurityException holdbackEx = Assert.Throws<XmlSecurityException>(() => XmlStreamingSignature.VerifyMultiReference(
            multiSigned,
            [
                XmlExpectedReference.ForIdentifiedElement(bodySel),
                XmlExpectedReference.ForDetachedResource(XmlDetachedResource.FromBinary("att.bin", tampered)),
            ],
            headerSel,
            _trustPolicy,
            multiVerifyOpts));
        Assert.Equal(XmlSecurityFailureKind.AuthenticationFailed, holdbackEx.FailureKind);
    }

    [Fact]
    public void ComputeDigest_HonorsCancellationToken_ForBinaryBase64AndXmlStreams()
    {
        byte[] binary = Encoding.UTF8.GetBytes("cancellation-payload-0123456789");
        byte[] base64 = Encoding.UTF8.GetBytes(Convert.ToBase64String(binary));
        byte[] xml = Encoding.UTF8.GetBytes("<doc><item>cancel-me</item></doc>");

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        using var binStream = new MemoryStream(binary);
        Assert.ThrowsAny<OperationCanceledException>(() =>
            XmlDetachedResource.FromBinary("urn:bin", binStream)
                .ComputeDigest(XmlDigestAlgorithm.Sha256, cancellationToken: cts.Token));

        using var b64Stream = new MemoryStream(base64);
        Assert.ThrowsAny<OperationCanceledException>(() =>
            XmlDetachedResource.FromBase64("urn:b64", b64Stream)
                .ComputeDigest(XmlDigestAlgorithm.Sha256, cancellationToken: cts.Token));

        using var xmlStream = new MemoryStream(xml);
        Assert.ThrowsAny<OperationCanceledException>(() =>
            XmlDetachedResource.FromXml("urn:xml", xmlStream)
                .ComputeDigest(XmlDigestAlgorithm.Sha256, cancellationToken: cts.Token));

        // Verify mid-stream cancellation inside ReadBoundedStream/HashBinaryStream/DecodeBase64Stream.
        byte[] large = new byte[32 * 1024];
        using var midCts = new CancellationTokenSource();
        using var binMidStream = new CancelAfterFirstReadStream(large, midCts);
        Assert.ThrowsAny<OperationCanceledException>(() =>
            XmlDetachedResource.FromBinary("urn:bin-mid", binMidStream)
                .ComputeDigest(XmlDigestAlgorithm.Sha256, cancellationToken: midCts.Token));

        using var xmlMidCts = new CancellationTokenSource();
        byte[] largeXml = Encoding.UTF8.GetBytes("<doc>" + new string('a', 16 * 1024) + "</doc>");
        using var xmlMidStream = new CancelAfterFirstReadStream(largeXml, xmlMidCts);
        Assert.ThrowsAny<OperationCanceledException>(() =>
            XmlDetachedResource.FromXml("urn:xml-mid", xmlMidStream)
                .ComputeDigest(XmlDigestAlgorithm.Sha256, cancellationToken: xmlMidCts.Token));

        // Non-canceled token with MaxInputBytes < 8192 (under limit, exact limit, and limit + 1).
        byte[] smallXml = Encoding.UTF8.GetBytes("<doc>ok</doc>");
        using var activeCts = new CancellationTokenSource();

        var underLimits = new XmlSecurityLimits { MaxInputBytes = smallXml.Length + 5 };
        using var underStream = new MemoryStream(smallXml);
        XmlDetachedDigestResult underRes = XmlDetachedResource.FromXml("urn:xml-under", underStream)
            .ComputeDigest(XmlDigestAlgorithm.Sha256, underLimits, cancellationToken: activeCts.Token);
        Assert.Equal(smallXml.Length, underRes.ConsumedBytes);

        var exactLimits = new XmlSecurityLimits { MaxInputBytes = smallXml.Length };
        using var exactStream = new MemoryStream(smallXml);
        XmlDetachedDigestResult exactRes = XmlDetachedResource.FromXml("urn:xml-exact", exactStream)
            .ComputeDigest(XmlDigestAlgorithm.Sha256, exactLimits, cancellationToken: activeCts.Token);
        Assert.Equal(smallXml.Length, exactRes.ConsumedBytes);

        var overLimits = new XmlSecurityLimits { MaxInputBytes = smallXml.Length - 1 };
        using var overStream = new MemoryStream(smallXml);
        XmlSecurityException overEx = Assert.Throws<XmlSecurityException>(() =>
            XmlDetachedResource.FromXml("urn:xml-over", overStream)
                .ComputeDigest(XmlDigestAlgorithm.Sha256, overLimits, cancellationToken: activeCts.Token));
        Assert.Equal(XmlSecurityFailureKind.LimitExceeded, overEx.FailureKind);
        Assert.Equal("STX_SEC_LIMIT_INPUT_BYTES", overEx.FailureCode);
    }

    private sealed class CancelAfterFirstReadStream(byte[] data, CancellationTokenSource cts) : Stream
    {
        private int _pos;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            int rem = data.Length - _pos;
            if (rem <= 0) return 0;
            int take = Math.Min(Math.Min(buffer.Length, 4096), rem);
            data.AsSpan(_pos, take).CopyTo(buffer);
            _pos += take;
            cts.Cancel();
            return take;
        }
    }

    private static ReadOnlySequence<byte> CreateTwoSegmentSequence(byte[] data, int split)
    {
        var first = new BufferSegment(data.AsMemory(0, split));
        BufferSegment last = first.Append(data.AsMemory(split));
        return new ReadOnlySequence<byte>(first, 0, last, last.Memory.Length);
    }

    private sealed class BufferSegment : ReadOnlySequenceSegment<byte>
    {
        public BufferSegment(ReadOnlyMemory<byte> memory) => Memory = memory;

        public BufferSegment Append(ReadOnlyMemory<byte> memory)
        {
            var next = new BufferSegment(memory) { RunningIndex = RunningIndex + Memory.Length };
            Next = next;
            return next;
        }
    }
}
