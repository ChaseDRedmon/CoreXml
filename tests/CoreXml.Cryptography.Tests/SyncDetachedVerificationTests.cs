using System.Buffers;
using System.IO.Pipelines;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml;
using CoreXml.Cryptography;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Cryptography.Tests;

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

    [Test]
    public async Task ComputeDigest_SyncMatchesAsync_ForMemorySequenceAndStream_AndTeeHashers()
    {
        byte[] binary = Encoding.UTF8.GetBytes("binary-payload-0123456789");
        byte[] base64 = Encoding.UTF8.GetBytes(Convert.ToBase64String(binary));
        byte[] xml = Encoding.UTF8.GetBytes("<doc xmlns=\"urn:test\"><item b=\"2\" a=\"1\">hi</item></doc>");

        // Binary (memory & stream) + tee hasher
        using var teeSync = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        XmlDetachedDigestResult binMemSync = XmlDetachedResource.FromBinary("urn:bin", binary).ComputeDigest(XmlDigestAlgorithm.Sha256, teeHashers: [teeSync]);
        XmlDetachedDigestResult binMemAsync = await XmlDetachedResource.FromBinary("urn:bin", binary).ComputeDigestAsync(XmlDigestAlgorithm.Sha256);
        binMemSync.Digest.ShouldBe(binMemAsync.Digest);
        binMemSync.ConsumedBytes.ShouldBe(binMemAsync.ConsumedBytes);
        teeSync.GetHashAndReset().ShouldBe(binMemSync.Digest);

        using var binStreamSync = new MemoryStream(binary);
        using var binStreamAsync = new MemoryStream(binary);
        XmlDetachedDigestResult binStrSync = XmlDetachedResource.FromBinary("urn:bin", binStreamSync).ComputeDigest(XmlDigestAlgorithm.Sha256);
        XmlDetachedDigestResult binStrAsync = await XmlDetachedResource.FromBinary("urn:bin", binStreamAsync).ComputeDigestAsync(XmlDigestAlgorithm.Sha256);
        binStrSync.Digest.ShouldBe(binStrAsync.Digest);
        binStrSync.ConsumedBytes.ShouldBe(binary.Length);

        // Base64 (memory & stream) + tee hasher
        using var b64Tee = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        XmlDetachedDigestResult b64MemSync = XmlDetachedResource.FromBase64("urn:b64", base64).ComputeDigest(XmlDigestAlgorithm.Sha256, teeHashers: [b64Tee]);
        XmlDetachedDigestResult b64MemAsync = await XmlDetachedResource.FromBase64("urn:b64", base64).ComputeDigestAsync(XmlDigestAlgorithm.Sha256);
        b64MemSync.Digest.ShouldBe(b64MemAsync.Digest);
        b64Tee.GetHashAndReset().ShouldBe(b64MemSync.Digest);

        using var b64StreamSync = new MemoryStream(base64);
        using var b64StreamAsync = new MemoryStream(base64);
        XmlDetachedDigestResult b64StrSync = XmlDetachedResource.FromBase64("urn:b64", b64StreamSync).ComputeDigest(XmlDigestAlgorithm.Sha256);
        XmlDetachedDigestResult b64StrAsync = await XmlDetachedResource.FromBase64("urn:b64", b64StreamAsync).ComputeDigestAsync(XmlDigestAlgorithm.Sha256);
        b64StrSync.Digest.ShouldBe(b64StrAsync.Digest);

        // XML (memory, multi-segment sequence, stream) + tee hasher
        using var xmlTee = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        XmlDetachedDigestResult xmlMemSync = XmlDetachedResource.FromXml("urn:xml", xml).ComputeDigest(XmlDigestAlgorithm.Sha256, teeHashers: [xmlTee]);
        XmlDetachedDigestResult xmlMemAsync = await XmlDetachedResource.FromXml("urn:xml", xml).ComputeDigestAsync(XmlDigestAlgorithm.Sha256);
        xmlMemSync.Digest.ShouldBe(xmlMemAsync.Digest);
        xmlTee.GetHashAndReset().ShouldBe(xmlMemSync.Digest);

        ReadOnlySequence<byte> seq = CreateTwoSegmentSequence(xml, xml.Length / 2);
        XmlDetachedDigestResult xmlSeqSync = XmlDetachedResource.FromXml("urn:xml", seq).ComputeDigest(XmlDigestAlgorithm.Sha256);
        xmlSeqSync.Digest.ShouldBe(xmlMemAsync.Digest);

        using var xmlStreamSync = new MemoryStream(xml);
        using var xmlTeeStream = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        XmlDetachedDigestResult xmlStrSync = XmlDetachedResource.FromXml("urn:xml", xmlStreamSync).ComputeDigest(XmlDigestAlgorithm.Sha256, teeHashers: [xmlTeeStream]);
        xmlStrSync.Digest.ShouldBe(xmlMemAsync.Digest);
        xmlTeeStream.GetHashAndReset().ShouldBe(xmlStrSync.Digest);
    }

    [Test]
    public async Task ComputeDigest_PipeReader_ThrowsNotSupportedWithoutConsuming()
    {
        byte[] payload = Encoding.UTF8.GetBytes("pipe-backed-payload");
        var pipe = new Pipe();
        await pipe.Writer.WriteAsync(payload);
        await pipe.Writer.CompleteAsync();

        XmlDetachedResource resource = XmlDetachedResource.FromBinary("urn:pipe", pipe.Reader);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => resource.ComputeDigest(XmlDigestAlgorithm.Sha256));

        // Resource must remain unconsumed and still usable via ComputeDigestAsync.
        XmlDetachedDigestResult asyncResult = await resource.ComputeDigestAsync(XmlDigestAlgorithm.Sha256);
        asyncResult.ConsumedBytes.ShouldBe(payload.Length);
        asyncResult.Digest.ShouldBe(SHA256.HashData(payload));
    }

    [Test]
    public void ComputeDigest_EnforcesInputAndDecodedBase64Limits()
    {
        byte[] payload = Encoding.UTF8.GetBytes("0123456789ABCDEF");
        var tightLimits = new XmlSecurityLimits { MaxInputBytes = payload.Length - 1 };

        XmlSecurityException binEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(            () => XmlDetachedResource.FromBinary("urn:bin", payload).ComputeDigest(XmlDigestAlgorithm.Sha256, tightLimits));
        binEx.FailureKind.ShouldBe(XmlSecurityFailureKind.LimitExceeded);

        using var binStream = new MemoryStream(payload);
        XmlSecurityException streamEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(            () => XmlDetachedResource.FromBinary("urn:bin", binStream).ComputeDigest(XmlDigestAlgorithm.Sha256, tightLimits));
        streamEx.FailureKind.ShouldBe(XmlSecurityFailureKind.LimitExceeded);

        byte[] base64 = Encoding.UTF8.GetBytes(Convert.ToBase64String(payload));
        var tightB64 = new XmlSecurityLimits { MaxDecodedBase64Bytes = payload.Length - 1 };
        XmlSecurityException b64Ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(            () => XmlDetachedResource.FromBase64("urn:b64", base64).ComputeDigest(XmlDigestAlgorithm.Sha256, tightB64));
        b64Ex.FailureKind.ShouldBe(XmlSecurityFailureKind.LimitExceeded);
    }

    [Test]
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
            bundle.References.Count.ShouldBe(3);
        }

        // Tampered detached resource rejects fail-closed.
        byte[] tampered = (byte[])binary.Clone();
        tampered[0] ^= 0xFF;
        XmlSecurityException mismatch = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlStreamingSignature.VerifyDetached(
            sig,
            [
                XmlDetachedResource.FromBinary("part.bin", tampered),
                XmlDetachedResource.FromBase64("part.b64", base64),
                XmlDetachedResource.FromXml("part.xml", xml),
            ],
            _trustPolicy));
        mismatch.FailureKind.ShouldBe(XmlSecurityFailureKind.AuthenticationFailed);

        // Input size limit enforced on signature XML itself.
        var sigLimits = new XmlVerificationOptions
        {
            Profile = XmlSignatureProfile.DetachedRsaSha256V1,
            Limits = new XmlSecurityLimits { MaxInputBytes = sig.Length - 1 },
        };
        XmlSecurityException limitEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlStreamingSignature.VerifyDetached(
            sig,
            [
                XmlDetachedResource.FromBinary("part.bin", binary),
                XmlDetachedResource.FromBase64("part.b64", base64),
                XmlDetachedResource.FromXml("part.xml", xml),
            ],
            _trustPolicy,
            sigLimits));
        limitEx.FailureKind.ShouldBe(XmlSecurityFailureKind.LimitExceeded);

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
            multiBundle.References.Count.ShouldBe(2);
        }

        // Holdback: second reference (detached) fails -> entire VerifyMultiReference call fails with AuthenticationFailed.
        XmlSecurityException holdbackEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlStreamingSignature.VerifyMultiReference(
            multiSigned,
            [
                XmlExpectedReference.ForIdentifiedElement(bodySel),
                XmlExpectedReference.ForDetachedResource(XmlDetachedResource.FromBinary("att.bin", tampered)),
            ],
            headerSel,
            _trustPolicy,
            multiVerifyOpts));
        holdbackEx.FailureKind.ShouldBe(XmlSecurityFailureKind.AuthenticationFailed);
    }

    [Test]
    public void ComputeDigest_HonorsCancellationToken_ForBinaryBase64AndXmlStreams()
    {
        byte[] binary = Encoding.UTF8.GetBytes("cancellation-payload-0123456789");
        byte[] base64 = Encoding.UTF8.GetBytes(Convert.ToBase64String(binary));
        byte[] xml = Encoding.UTF8.GetBytes("<doc><item>cancel-me</item></doc>");

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        using var binStream = new MemoryStream(binary);
        Should.Throw<OperationCanceledException>(() =>
            XmlDetachedResource.FromBinary("urn:bin", binStream)
                .ComputeDigest(XmlDigestAlgorithm.Sha256, cancellationToken: cts.Token));

        using var b64Stream = new MemoryStream(base64);
        Should.Throw<OperationCanceledException>(() =>
            XmlDetachedResource.FromBase64("urn:b64", b64Stream)
                .ComputeDigest(XmlDigestAlgorithm.Sha256, cancellationToken: cts.Token));

        using var xmlStream = new MemoryStream(xml);
        Should.Throw<OperationCanceledException>(() =>
            XmlDetachedResource.FromXml("urn:xml", xmlStream)
                .ComputeDigest(XmlDigestAlgorithm.Sha256, cancellationToken: cts.Token));

        // Verify mid-stream cancellation inside ReadBoundedStream/HashBinaryStream/DecodeBase64Stream.
        byte[] large = new byte[32 * 1024];
        using var midCts = new CancellationTokenSource();
        using var binMidStream = new CancelAfterFirstReadStream(large, midCts);
        Should.Throw<OperationCanceledException>(() =>
            XmlDetachedResource.FromBinary("urn:bin-mid", binMidStream)
                .ComputeDigest(XmlDigestAlgorithm.Sha256, cancellationToken: midCts.Token));

        using var xmlMidCts = new CancellationTokenSource();
        byte[] largeXml = Encoding.UTF8.GetBytes("<doc>" + new string('a', 16 * 1024) + "</doc>");
        using var xmlMidStream = new CancelAfterFirstReadStream(largeXml, xmlMidCts);
        Should.Throw<OperationCanceledException>(() =>
            XmlDetachedResource.FromXml("urn:xml-mid", xmlMidStream)
                .ComputeDigest(XmlDigestAlgorithm.Sha256, cancellationToken: xmlMidCts.Token));

        // Non-canceled token with MaxInputBytes < 8192 (under limit, exact limit, and limit + 1).
        byte[] smallXml = Encoding.UTF8.GetBytes("<doc>ok</doc>");
        using var activeCts = new CancellationTokenSource();

        var underLimits = new XmlSecurityLimits { MaxInputBytes = smallXml.Length + 5 };
        using var underStream = new MemoryStream(smallXml);
        XmlDetachedDigestResult underRes = XmlDetachedResource.FromXml("urn:xml-under", underStream)
            .ComputeDigest(XmlDigestAlgorithm.Sha256, underLimits, cancellationToken: activeCts.Token);
        underRes.ConsumedBytes.ShouldBe(smallXml.Length);

        var exactLimits = new XmlSecurityLimits { MaxInputBytes = smallXml.Length };
        using var exactStream = new MemoryStream(smallXml);
        XmlDetachedDigestResult exactRes = XmlDetachedResource.FromXml("urn:xml-exact", exactStream)
            .ComputeDigest(XmlDigestAlgorithm.Sha256, exactLimits, cancellationToken: activeCts.Token);
        exactRes.ConsumedBytes.ShouldBe(smallXml.Length);

        var overLimits = new XmlSecurityLimits { MaxInputBytes = smallXml.Length - 1 };
        using var overStream = new MemoryStream(smallXml);
        XmlSecurityException overEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlDetachedResource.FromXml("urn:xml-over", overStream)
                .ComputeDigest(XmlDigestAlgorithm.Sha256, overLimits, cancellationToken: activeCts.Token));
        overEx.FailureKind.ShouldBe(XmlSecurityFailureKind.LimitExceeded);
        overEx.FailureCode.ShouldBe("CXML_SEC_LIMIT_INPUT_BYTES");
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
