using System.Buffers;
using System.Text;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Cryptography.XAdES.Tests;

[TestFixture]
public sealed class Issue1579BufferWriterTests : IDisposable
{
    private readonly SyntheticPki _pki = new();

    private static readonly byte[] SampleXml =
        "<Document xmlns=\"urn:example:doc\" Id=\"doc-1579\"><Body><Amount>12.34</Amount></Body></Document>"u8.ToArray();

    private static readonly byte[] SampleBin = Encoding.UTF8.GetBytes("detached-binary-1579");

    public void Dispose() => _pki.Dispose();

    [TestCase(XadesLevel.BaselineB, XadesPackaging.Enveloped)]
    [TestCase(XadesLevel.BaselineT, XadesPackaging.Enveloped)]
    [TestCase(XadesLevel.BaselineLT, XadesPackaging.Enveloped)]
    [TestCase(XadesLevel.BaselineLTA, XadesPackaging.Enveloped)]
    [TestCase(XadesLevel.BaselineB, XadesPackaging.Enveloping)]
    [TestCase(XadesLevel.BaselineT, XadesPackaging.Enveloping)]
    [TestCase(XadesLevel.BaselineLT, XadesPackaging.Enveloping)]
    [TestCase(XadesLevel.BaselineLTA, XadesPackaging.Enveloping)]
    public async Task SignAsync_BufferWriter_MatchesByteArrayAndVerifies(XadesLevel level, XadesPackaging packaging)
    {
        var creds = XmlSigningCredentials.FromRsa(_pki.SignerRsa, _pki.SignerRsaCert);
        var opts = new XadesSigningOptions
        {
            Level = level,
            Packaging = packaging,
            SignatureAlgorithm = XmlSignatureAlgorithm.RsaSha256,
            DigestAlgorithm = XmlDigestAlgorithm.Sha256,
            CanonicalizationAlgorithm = XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments,
            SigningTimeUtc = _pki.BaseTimeUtc,
            SignatureId = "sig-1579",
            SignatureValueId = "sigval-1579",
            SignedPropertiesId = "sp-1579",
            EnvelopingObjectId = packaging == XadesPackaging.Enveloping ? "obj-1579" : null,
            TimestampClient = level >= XadesLevel.BaselineT ? _pki.CreateOfflineTsaClient() : null,
            RevocationProvider = level >= XadesLevel.BaselineLT ? _pki.CreateOfflineRevocationProvider() : null,
        };

        var buf = new ArrayBufferWriter<byte>();
        await XadesSigner.SignAsync(buf, SampleXml, creds, opts);

        if (level == XadesLevel.BaselineB)
        {
            byte[] expected = await XadesSigner.SignAsync(SampleXml, creds, opts);
            buf.WrittenSpan.SequenceEqual(expected).ShouldBeTrue();
        }

        var signerTrust = new PinnedCertificateTrustPolicy([_pki.SignerRsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        var tsaTrust = new PinnedCertificateTrustPolicy([_pki.TsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        var caTrust = new PinnedCertificateTrustPolicy([_pki.CaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: false);

        XadesVerificationResult result = XadesVerifier.Verify(
            buf.WrittenSpan,
            signerTrust,
            new XadesVerificationOptions
            {
                MinimumLevel = level,
                ExpectedPackaging = packaging,
                TimestampTrustPolicy = tsaTrust,
                RevocationTrustPolicy = caTrust,
                RequireRevocationSignatures = level >= XadesLevel.BaselineLT,
                EvaluationTimeUtc = _pki.BaseTimeUtc,
            });
        result.IsValid.ShouldBeTrue();
        result.VerifiedLevel.ShouldBe(level);
    }

    [TestCase(XadesLevel.BaselineB)]
    [TestCase(XadesLevel.BaselineT)]
    [TestCase(XadesLevel.BaselineLT)]
    [TestCase(XadesLevel.BaselineLTA)]
    public async Task SignDetachedAsync_SingleAndMultiResource_BufferWriter_MatchesAndVerifies(XadesLevel level)
    {
        var creds = XmlSigningCredentials.FromRsa(_pki.SignerRsa, _pki.SignerRsaCert);
        var opts = new XadesSigningOptions
        {
            Level = level,
            Packaging = XadesPackaging.Detached,
            SignatureAlgorithm = XmlSignatureAlgorithm.RsaSha256,
            SigningTimeUtc = _pki.BaseTimeUtc,
            SignatureId = "dsig-1579",
            SignatureValueId = "dsigval-1579",
            SignedPropertiesId = "dsp-1579",
            TimestampClient = level >= XadesLevel.BaselineT ? _pki.CreateOfflineTsaClient() : null,
            RevocationProvider = level >= XadesLevel.BaselineLT ? _pki.CreateOfflineRevocationProvider() : null,
        };

        // Single resource overload
        var singleBuf = new ArrayBufferWriter<byte>();
        await XadesSigner.SignDetachedAsync(singleBuf, "doc.bin", SampleBin, XmlDetachedContentKind.BinaryOctets, creds, opts);
        if (level == XadesLevel.BaselineB)
        {
            byte[] expected = await XadesSigner.SignDetachedAsync("doc.bin", SampleBin, XmlDetachedContentKind.BinaryOctets, creds, opts);
            singleBuf.WrittenSpan.SequenceEqual(expected).ShouldBeTrue();
        }

        // Multi-resource overload
        XmlDetachedResource[] resources =
        [
            XmlDetachedResource.FromBinary("a.bin", SampleBin),
            XmlDetachedResource.FromXml("b.xml", SampleXml),
        ];
        var multiBuf = new ArrayBufferWriter<byte>();
        await XadesSigner.SignDetachedAsync(multiBuf, resources, creds, opts);
        if (level == XadesLevel.BaselineB)
        {
            byte[] expectedMulti = await XadesSigner.SignDetachedAsync(resources, creds, opts);
            multiBuf.WrittenSpan.SequenceEqual(expectedMulti).ShouldBeTrue();
        }

        var signerTrust = new PinnedCertificateTrustPolicy([_pki.SignerRsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        var tsaTrust = new PinnedCertificateTrustPolicy([_pki.TsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        var caTrust = new PinnedCertificateTrustPolicy([_pki.CaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: false);
        var verifyOpts = new XadesVerificationOptions
        {
            MinimumLevel = level,
            ExpectedPackaging = XadesPackaging.Detached,
            TimestampTrustPolicy = tsaTrust,
            RevocationTrustPolicy = caTrust,
            RequireRevocationSignatures = level >= XadesLevel.BaselineLT,
            EvaluationTimeUtc = _pki.BaseTimeUtc,
        };

        XadesVerifier.VerifyDetached(singleBuf.WrittenSpan, "doc.bin", SampleBin, XmlDetachedContentKind.BinaryOctets, signerTrust, verifyOpts).IsValid.ShouldBeTrue();
        XadesVerifier.VerifyDetached(multiBuf.WrittenSpan, resources, signerTrust, verifyOpts).IsValid.ShouldBeTrue();
    }

    [Test]
    public void BufferWriterOverloads_NullDestination_ThrowArgumentNullExceptionEagerly()
    {
        var creds = XmlSigningCredentials.FromRsa(_pki.SignerRsa, _pki.SignerRsaCert);
        XmlDetachedResource[] resources = [XmlDetachedResource.FromBinary("a.bin", SampleBin)];

        Should.Throw<ArgumentNullException>(() => XadesSigner.SignAsync(null!, SampleXml, creds));
        Should.Throw<ArgumentNullException>(() => XadesSigner.SignDetachedAsync(null!, "a.bin", SampleBin, XmlDetachedContentKind.BinaryOctets, creds));
        Should.Throw<ArgumentNullException>(() => XadesSigner.SignDetachedAsync(null!, resources, creds));
    }
}
