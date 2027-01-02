using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.Cryptography;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Media.Imf.Tests;

[TestFixture]
public sealed class ImfFailurePathTests
{
    [Test]
    public void ImfPackageReader_MissingRoot_DoesNotEchoHostPath()
    {
        string missingRoot = Path.Combine(Path.GetTempPath(), "stx-secret-imf-root-" + Guid.NewGuid().ToString("N"));
        ImfException ex = ShouldlyTestExtensions.ShouldThrowExact<ImfException>(() =>
            ImfPackageReader.ReadPackage(missingRoot));

        ex.ErrorCode.ShouldBe("IMF_ROOT_NOT_FOUND");
        ex.Message.ShouldNotContain(missingRoot, Shouldly.Case.Sensitive);
    }

    [Test]
    public void ImfPackageReader_MalformedManifests_WrapWithoutInnerLeak()
    {
        byte[] bad = "<VolumeIndex><unclosed>"u8.ToArray();
        ImfException ex = ShouldlyTestExtensions.ShouldThrowExact<ImfException>(() =>
            ImfPackageReader.ReadVolumeIndex(bad));
        ex.ErrorCode.ShouldBe("IMF_MALFORMED_XML");
        ex.InnerException.ShouldBeNull();
    }

    [Test]
    public void ImfIntegrityVerifier_PreCanceledToken_ThrowsBeforeIo()
    {
        using var ms = new MemoryStream("abc"u8.ToArray());
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Should.Throw<OperationCanceledException>(() =>
            ImfIntegrityVerifier.ComputeAssetDigest(ms, cancellationToken: cts.Token));
    }

    [Test]
    public void ImfIntegrityVerifier_InvalidLegacySha1Base64_WrapsFormatExceptionInImfException()
    {
        using var ms = new MemoryStream("abc"u8.ToArray());
        ImfException ex = ShouldlyTestExtensions.ShouldThrowExact<ImfException>(() =>
            ImfIntegrityVerifier.VerifyLegacySha1BitRotNonCryptographic(
                ms,
                "!!!not-base64!!!",
                acknowledgeNonCryptographicUse: true,
                new ImfOptions { AllowLegacySha1BitRotCheck = true }));

        ex.ErrorCode.ShouldBe("IMF_INVALID_HASH_BASE64");
        ex.InnerException.ShouldBeNull();
    }

    [Test]
    public void SmpteSt4302TrustPolicy_OversizedOrMalformedPreVerify_WrapsInXmlSecurityException()
    {
        var policy = new SmpteSt4302TrustPolicy(new AllowNoneTrustPolicy());
        byte[] oversized = new byte[256];
        Array.Fill(oversized, (byte)' ');

        XmlSecurityException sizeEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            SmpteSt4302TrustPolicy.VerifySignedPackingList(oversized, policy, imfOptions: new ImfOptions { MaxXmlBytes = 64 }));
        sizeEx.FailureKind.ShouldBe(XmlSecurityFailureKind.LimitExceeded);

        XmlSecurityException malEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            SmpteSt4302TrustPolicy.VerifySignedPackingList("<PackingList><broken"u8, policy));
        malEx.FailureKind.ShouldBe(XmlSecurityFailureKind.InvalidInput);
        malEx.InnerException.ShouldBeNull();
    }

    [Test]
    public void ImfPackageReader_OversizedManifestAndWireValueErrors_EnforceLimitsAndScrubPaths()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "stx-imf-lim-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            File.WriteAllText(Path.Combine(tempRoot, "VOLINDEX.xml"), "<VolumeIndex>" + new string('X', 300) + "</VolumeIndex>");
            File.WriteAllText(Path.Combine(tempRoot, "ASSETMAP.xml"), "<AssetMap/>");

            ImfException sizeEx = ShouldlyTestExtensions.ShouldThrowExact<ImfException>(() =>
                ImfPackageReader.ReadPackage(tempRoot, new ImfOptions { MaxXmlBytes = 64 }));
            sizeEx.ErrorCode.ShouldBe("IMF_DOC_TOO_LARGE");
            sizeEx.Message.ShouldNotContain(tempRoot, Shouldly.Case.Sensitive);

            const string secretPath = "../SECRET_TRAVERSAL_888.mxf";
            ImfException pathEx = ShouldlyTestExtensions.ShouldThrowExact<ImfException>(() =>
                ImfPackageReader.ResolveAssetPath(tempRoot, secretPath));
            pathEx.Message.ShouldNotContain(secretPath, Shouldly.Case.Sensitive);
            pathEx.Message.ShouldNotContain(tempRoot, Shouldly.Case.Sensitive);

            const string secretIdx = "SECRET_BAD_INDEX_777";
            ImfException idxEx = ShouldlyTestExtensions.ShouldThrowExact<ImfException>(() =>
                ImfPackageReader.ReadVolumeIndex(Encoding.UTF8.GetBytes($"<VolumeIndex><Index>{secretIdx}</Index></VolumeIndex>")));
            idxEx.ErrorCode.ShouldBe("IMF_INVALID_VOLINDEX");
            idxEx.Message.ShouldNotContain(secretIdx, Shouldly.Case.Sensitive);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Test]
    public void ImfIntegrityVerifier_VerifyPackingListAsset_MissingFile_ReturnsSanitizedErrorWithoutHostPath()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "stx-imf-missing-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            var assetMap = new ImfAssetMap(
                Id: "urn:uuid:1",
                AnnotationText: null,
                Creator: "test",
                VolumeCount: 1,
                IssueDate: null,
                Issuer: "test",
                Assets:
                [
                    new ImfAssetEntry(
                        Id: "urn:uuid:asset-1",
                        IsPackingList: false,
                        Chunks: [new ImfChunk("missing-asset.mxf")]),
                ]);
            var pklAsset = new ImfPackingListAsset(
                Id: "urn:uuid:asset-1",
                AnnotationText: null,
                HashBase64: Convert.ToBase64String(new byte[32]),
                HashAlgorithmUri: "http://www.w3.org/2001/04/xmlenc#sha256",
                Size: 10,
                MimeType: "application/mxf",
                OriginalFileName: "missing-asset.mxf");

            ImfAssetVerificationResult res = ImfIntegrityVerifier.VerifyPackingListAsset(tempRoot, assetMap, pklAsset);
            res.IsValid.ShouldBeFalse();
            res.FailureReason.ShouldBe("IMF_ASSET_FILE_NOT_FOUND");
            res.FailureReason!.ShouldNotContain(tempRoot, Shouldly.Case.Sensitive);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    private sealed class AllowNoneTrustPolicy : IXmlSignerTrustPolicy
    {
        public IReadOnlyList<X509Certificate2> ResolveCandidateCertificates(XmlSignerHint untrustedHint) => [];

        public XmlTrustDecision EvaluateSigner(X509Certificate2 verifiedCertificate, XmlSignatureAlgorithm algorithm, int minimumRsaKeySizeBits) =>
            XmlTrustDecision.Untrusted("Denied");
    }
}
