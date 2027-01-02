using System.Buffers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Cryptography.Tests;

public sealed class AsyncTrustPolicyVerificationTests : IDisposable
{
    private readonly RSA _rsa;
    private readonly X509Certificate2 _cert;
    private readonly RSA _untrustedRsa;
    private readonly X509Certificate2 _untrustedCert;
    private readonly XmlTargetSelector _wholeDocSelector =
        XmlTargetSelector.ForWholeDocument(new XmlExpandedName("Order", "urn:example:orders"));

    public AsyncTrustPolicyVerificationTests()
    {
        (_rsa, _cert) = CreateSelfSignedCert("CN=async-trusted.example.invalid");
        (_untrustedRsa, _untrustedCert) = CreateSelfSignedCert("CN=async-untrusted.example.invalid");
    }

    public void Dispose()
    {
        _cert.Dispose();
        _rsa.Dispose();
        _untrustedCert.Dispose();
        _untrustedRsa.Dispose();
    }

    private static (RSA Key, X509Certificate2 Cert) CreateSelfSignedCert(string subject)
    {
        var rsa = RSA.Create(2048);
        var req = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        X509Certificate2 cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        return (rsa, cert);
    }

    private byte[] CreateSignedOrderXml()
    {
        const string xml =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<Order xmlns=\"urn:example:orders\"><Customer>Alice</Customer><Amount>42.50</Amount></Order>";
        return XmlEnvelopedSignature.Sign(
            Encoding.UTF8.GetBytes(xml),
            _wholeDocSelector,
            XmlSigningCredentials.FromCertificate(_cert));
    }

    [Test]
    public async Task VerifyAsync_YieldingTrustPolicy_MatchesSyncParity_AcrossMemoryStreamAndSequence()
    {
        byte[] signed = CreateSignedOrderXml();
        using VerifiedXmlSelection syncSelection = XmlEnvelopedSignature.Verify(
            signed,
            _wholeDocSelector,
            new PinnedCertificateTrustPolicy([_cert], requireDigitalSignatureKeyUsage: true));

        var asyncPolicy = new YieldingTrustPolicy([_cert]);

        using VerifiedXmlSelection memSelection = await XmlEnvelopedSignature.VerifyAsync(
            signed.AsMemory(),
            _wholeDocSelector,
            asyncPolicy);
        AssertSelectionParity(syncSelection, memSelection);
        asyncPolicy.ResolveCalls.ShouldBe(1);
        asyncPolicy.EvaluateCalls.ShouldBe(1);

        using var stream = new MemoryStream(signed, writable: false);
        using VerifiedXmlSelection streamSelection = await XmlEnvelopedSignature.VerifyAsync(
            stream,
            _wholeDocSelector,
            asyncPolicy);
        AssertSelectionParity(syncSelection, streamSelection);
        asyncPolicy.ResolveCalls.ShouldBe(2);
        asyncPolicy.EvaluateCalls.ShouldBe(2);

        ReadOnlySequence<byte> multiSegment = CreateMultiSegmentSequence(signed, chunkSize: 17);
        multiSegment.IsSingleSegment.ShouldBeFalse();
        using VerifiedXmlSelection seqSelection = await XmlEnvelopedSignature.VerifyAsync(
            multiSegment,
            _wholeDocSelector,
            asyncPolicy);
        AssertSelectionParity(syncSelection, seqSelection);
        asyncPolicy.ResolveCalls.ShouldBe(3);
        asyncPolicy.EvaluateCalls.ShouldBe(3);
    }

    [Test]
    public async Task VerifyAsync_PinnedAndChainPolicies_ResolveWithoutAmbiguity()
    {
        byte[] signed = CreateSignedOrderXml();
        var pinned = new PinnedCertificateTrustPolicy([_cert], requireDigitalSignatureKeyUsage: true);
        using VerifiedXmlSelection pinnedSel = await XmlEnvelopedSignature.VerifyAsync(signed, _wholeDocSelector, pinned);
        pinnedSel.Signer.ThumbprintSha256.ShouldBe(_cert.GetCertHashString(HashAlgorithmName.SHA256));

        using var chain = new X509ChainTrustPolicy(new X509ChainTrustPolicyOptions
        {
            TrustedRootCertificates = [_cert],
            RevocationMode = X509RevocationMode.NoCheck,
            RequireDigitalSignatureKeyUsage = true,
        });
        using var stream = new MemoryStream(signed, writable: false);
        using VerifiedXmlSelection chainSel = await XmlEnvelopedSignature.VerifyAsync(stream, _wholeDocSelector, chain);
        chainSel.Signer.ThumbprintSha256.ShouldBe(_cert.GetCertHashString(HashAlgorithmName.SHA256));
    }

    [Test]
    public async Task VerifyAsync_SyncOnlyTrustPolicyAdapter_SucceedsAcrossOverloads()
    {
        byte[] signed = CreateSignedOrderXml();
        var syncOnly = new SyncOnlyTrustPolicy(new PinnedCertificateTrustPolicy([_cert], requireDigitalSignatureKeyUsage: true));

        using VerifiedXmlSelection memSel = await XmlEnvelopedSignature.VerifyAsync(signed.AsMemory(), _wholeDocSelector, syncOnly);
        memSel.TargetName.Name.ShouldBe("Order");

        using var stream = new MemoryStream(signed, writable: false);
        using VerifiedXmlSelection streamSel = await XmlEnvelopedSignature.VerifyAsync(stream, _wholeDocSelector, syncOnly);
        streamSel.TargetName.Name.ShouldBe("Order");

        ReadOnlySequence<byte> seq = new(signed);
        using VerifiedXmlSelection seqSel = await XmlEnvelopedSignature.VerifyAsync(seq, _wholeDocSelector, syncOnly);
        seqSel.TargetName.Name.ShouldBe("Order");
    }

    [Test]
    public async Task VerifyAsync_Cancellation_CancelsResolveAndEvaluateAndReleasesAdmissionGate()
    {
        byte[] signed = CreateSignedOrderXml();
        using var gate = new XmlSecurityAdmissionGate(maxConcurrency: 1);
        var options = new XmlVerificationOptions { AdmissionGate = gate };

        using (var preCanceled = new CancellationTokenSource())
        {
            await preCanceled.CancelAsync();
            var policy = new YieldingTrustPolicy([_cert]);
            await Should.ThrowAsync<OperationCanceledException>(async () =>
                await XmlEnvelopedSignature.VerifyAsync(signed.AsMemory(), _wholeDocSelector, policy, options, preCanceled.Token));
            policy.ResolveCalls.ShouldBe(0);
            gate.AvailableSlots.ShouldBe(1);
        }

        using (var resolveCts = new CancellationTokenSource())
        {
            var cancelOnResolve = new YieldingTrustPolicy([_cert], onResolve: resolveCts.Cancel);
            await Should.ThrowAsync<OperationCanceledException>(async () =>
                await XmlEnvelopedSignature.VerifyAsync(signed.AsMemory(), _wholeDocSelector, cancelOnResolve, options, resolveCts.Token));
            cancelOnResolve.ResolveCalls.ShouldBe(1);
            cancelOnResolve.EvaluateCalls.ShouldBe(0);
            gate.AvailableSlots.ShouldBe(1);
        }

        using (var evalCts = new CancellationTokenSource())
        {
            var cancelOnEval = new YieldingTrustPolicy([_cert], onEvaluate: evalCts.Cancel);
            await Should.ThrowAsync<OperationCanceledException>(async () =>
                await XmlEnvelopedSignature.VerifyAsync(signed.AsMemory(), _wholeDocSelector, cancelOnEval, options, evalCts.Token));
            cancelOnEval.ResolveCalls.ShouldBe(1);
            cancelOnEval.EvaluateCalls.ShouldBe(1);
            gate.AvailableSlots.ShouldBe(1);
        }
    }

    [Test]
    public async Task VerifyAsync_UntrustedAndTamperedAndEmpty_MatchSyncFailureKinds()
    {
        byte[] signed = CreateSignedOrderXml();
        byte[] tampered = Encoding.UTF8.GetBytes(
            Encoding.UTF8.GetString(signed).Replace("Alice", "Mallory", StringComparison.Ordinal));

        // 1. Untrusted signer decision
        var untrustedSync = new PinnedCertificateTrustPolicy([_untrustedCert], requireDigitalSignatureKeyUsage: true);
        XmlSecurityException syncUntrustedEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Verify(signed, _wholeDocSelector, untrustedSync));

        var untrustedAsync = new YieldingTrustPolicy([_untrustedCert]);
        XmlSecurityException asyncUntrustedEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await XmlEnvelopedSignature.VerifyAsync(signed.AsMemory(), _wholeDocSelector, untrustedAsync));
        asyncUntrustedEx.FailureKind.ShouldBe(syncUntrustedEx.FailureKind);
        asyncUntrustedEx.FailureCode.ShouldBe(syncUntrustedEx.FailureCode);

        // 2. Explicit untrusted decision returned from EvaluateSignerAsync
        var rejectPolicy = new YieldingTrustPolicy([_cert], forceUntrustedCode: "CXML_TRUST_CUSTOM_DENIED");
        XmlSecurityException rejectedEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await XmlEnvelopedSignature.VerifyAsync(signed.AsMemory(), _wholeDocSelector, rejectPolicy));
        rejectedEx.FailureKind.ShouldBe(XmlSecurityFailureKind.UntrustedSigner);
        rejectedEx.FailureCode.ShouldBe("CXML_TRUST_CUSTOM_DENIED");

        // 3. Tampered payload
        var trustedSync = new PinnedCertificateTrustPolicy([_cert], requireDigitalSignatureKeyUsage: true);
        XmlSecurityException syncTamperedEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Verify(tampered, _wholeDocSelector, trustedSync));

        var trustedAsync = new YieldingTrustPolicy([_cert]);
        XmlSecurityException asyncTamperedEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await XmlEnvelopedSignature.VerifyAsync(tampered.AsMemory(), _wholeDocSelector, trustedAsync));
        asyncTamperedEx.FailureKind.ShouldBe(syncTamperedEx.FailureKind);
        asyncTamperedEx.FailureCode.ShouldBe(syncTamperedEx.FailureCode);

        // 4. Empty stream & empty memory
        using var emptyStream = new MemoryStream([], writable: false);
        XmlSecurityException emptyStreamEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await XmlEnvelopedSignature.VerifyAsync(emptyStream, _wholeDocSelector, trustedAsync));
        emptyStreamEx.FailureKind.ShouldBe(XmlSecurityFailureKind.InvalidInput);
        emptyStreamEx.FailureCode.ShouldBe("CXML_SEC_EMPTY_INPUT");
    }

    private static void AssertSelectionParity(VerifiedXmlSelection expected, VerifiedXmlSelection actual)
    {
        actual.ProfileName.ShouldBe(expected.ProfileName);
        actual.TargetName.ShouldBe(expected.TargetName);
        actual.TargetId.ShouldBe(expected.TargetId);
        actual.Signer.ThumbprintSha256.ShouldBe(expected.Signer.ThumbprintSha256);
        actual.AlgorithmUri.ShouldBe(expected.AlgorithmUri);
        actual.DigestAlgorithmUri.ShouldBe(expected.DigestAlgorithmUri);
        actual.ToUtf8Bytes().ShouldBe(expected.ToUtf8Bytes());
    }

    private static ReadOnlySequence<byte> CreateMultiSegmentSequence(byte[] data, int chunkSize)
    {
        var first = new MemoryChunk(data.AsMemory(0, Math.Min(chunkSize, data.Length)));
        MemoryChunk current = first;
        for (int offset = chunkSize; offset < data.Length; offset += chunkSize)
        {
            int len = Math.Min(chunkSize, data.Length - offset);
            current = current.Append(data.AsMemory(offset, len));
        }
        return new ReadOnlySequence<byte>(first, 0, current, current.Memory.Length);
    }

    private sealed class MemoryChunk : ReadOnlySequenceSegment<byte>
    {
        public MemoryChunk(ReadOnlyMemory<byte> memory)
        {
            Memory = memory;
        }

        public MemoryChunk Append(ReadOnlyMemory<byte> memory)
        {
            var next = new MemoryChunk(memory)
            {
                RunningIndex = RunningIndex + Memory.Length,
            };
            Next = next;
            return next;
        }
    }

    private sealed class SyncOnlyTrustPolicy(IXmlSignerTrustPolicy inner) : IXmlSignerTrustPolicy
    {
        public IReadOnlyList<X509Certificate2> ResolveCandidateCertificates(XmlSignerHint untrustedHint) =>
            inner.ResolveCandidateCertificates(untrustedHint);

        public XmlTrustDecision EvaluateSigner(X509Certificate2 verifiedCertificate, XmlSignatureAlgorithm algorithm, int minimumRsaKeySizeBits) =>
            inner.EvaluateSigner(verifiedCertificate, algorithm, minimumRsaKeySizeBits);

        public XmlTrustDecision EvaluateSigner(XmlSignerEvaluationContext context) =>
            inner.EvaluateSigner(context);
    }

    private sealed class YieldingTrustPolicy(
        IReadOnlyList<X509Certificate2> certs,
        string? forceUntrustedCode = null,
        Action? onResolve = null,
        Action? onEvaluate = null) : IAsyncXmlSignerTrustPolicy
    {
        private readonly PinnedCertificateTrustPolicy _inner = new(certs, requireDigitalSignatureKeyUsage: true);

        public int ResolveCalls { get; private set; }
        public int EvaluateCalls { get; private set; }

        public async ValueTask<IReadOnlyList<X509Certificate2>> ResolveCandidateCertificatesAsync(
            XmlSignerHint untrustedHint,
            CancellationToken cancellationToken = default)
        {
            ResolveCalls++;
            await Task.Yield();
            onResolve?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();
            return _inner.ResolveCandidateCertificates(untrustedHint);
        }

        public async ValueTask<XmlTrustDecision> EvaluateSignerAsync(
            XmlSignerEvaluationContext context,
            CancellationToken cancellationToken = default)
        {
            EvaluateCalls++;
            await Task.Yield();
            onEvaluate?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();
            return forceUntrustedCode is not null
                ? XmlTrustDecision.Untrusted(forceUntrustedCode)
                : _inner.EvaluateSigner(context);
        }
    }
}
