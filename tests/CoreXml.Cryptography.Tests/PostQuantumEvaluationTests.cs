#pragma warning disable SYSLIB5006 // Isolated research-only PQ evaluation tests; never suppressed library-wide.

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using CoreXml;
using CoreXml.Cryptography;
using StxDomDocument = CoreXml.Dom.XmlDocument;
using StxElementView = CoreXml.Dom.XmlElementView;
using NUnit.Framework;
using NUnit.Framework.Interfaces;
using NUnit.Framework.Internal;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Cryptography.Tests;

/// <summary>
/// Research & interop evaluation suite for P16.12–P16.14 (#692, #693, #694).
/// Draft PQ XML URIs (draft-eastlake-rfc9231bis-xmlsec-uris-11) are exercised strictly in
/// test-only evaluation helpers and remain disabled / excluded from shipping defaults.
/// </summary>
public sealed class PostQuantumEvaluationTests
{
    private const string DsNs = "http://www.w3.org/2000/09/xmldsig#";
    private const string EncNs = "http://www.w3.org/2001/04/xmlenc#";
    private const string DraftMlDsa44Uri = "http://www.w3.org/2026/08/xmldsig-more#ml-dsa-44";
    private const string DraftMlDsa65Uri = "http://www.w3.org/2026/08/xmldsig-more#ml-dsa-65";
    private const string DraftMlDsa87Uri = "http://www.w3.org/2026/08/xmldsig-more#ml-dsa-87";
    private const string DraftMlKem512Uri = "http://www.w3.org/2026/08/xmldsig-more#ml-kem-512";
    private const string DraftMlKem768Uri = "http://www.w3.org/2026/08/xmldsig-more#ml-kem-768";
    private const string DraftMlKem1024Uri = "http://www.w3.org/2026/08/xmldsig-more#ml-kem-1024";

    [Test]
    public void PqProviderMatrix_AllSixParameterSets_CertChainsAndStableDefaultRejection_Verified()
    {
        // 1. Verify draft PQ URIs remain rejected by shipping classical default profiles (zero accidental enablement).
        XmlSignatureProfile.EnvelopedRsaSha256ExcC14nV1.IsSignatureAlgorithmAllowed(DraftMlDsa65Uri, out _).ShouldBeFalse();
        XmlEncryptionProfile.Aes256GcmRsaOaepSha256V1.IsKeyManagementAlgorithmAllowed(
            DraftMlKem768Uri,
            XmlSecurityAlgorithmUris.Sha256,
            XmlSecurityAlgorithmUris.Mgf1Sha256,
            out _).ShouldBeFalse();

        // 2. Verify unsupported-provider simulation fails closed without silently downgrading to classical RSA.
        var unavailableEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            EnsurePqProviderAvailable(isSupported: false, algorithmName: "ML-DSA-65"));
        unavailableEx.FailureKind.ShouldBe(XmlSecurityFailureKind.UnsupportedProvider);

        if (!MLDsa.IsSupported || !MLKem.IsSupported)
            return;

        // 3. Reproduce exact raw public key, SPKI, signature/ciphertext, and Base64 sizes for all 6 parameter sets (#692).
        (MLDsaAlgorithm Alg, int Pub, int Spki, int Sig, int B64)[] dsaExpected =
        [
            (MLDsaAlgorithm.MLDsa44, 1312, 1334, 2420, 3228),
            (MLDsaAlgorithm.MLDsa65, 1952, 1974, 3309, 4412),
            (MLDsaAlgorithm.MLDsa87, 2592, 2614, 4627, 6172),
        ];

        byte[] probeMsg = "pq-probe-message"u8.ToArray();
        foreach (var item in dsaExpected)
        {
            using MLDsa key = MLDsa.GenerateKey(item.Alg);
            byte[] rawPub = key.ExportMLDsaPublicKey();
            byte[] spki = key.ExportSubjectPublicKeyInfo();
            byte[] sig = new byte[item.Alg.SignatureSizeInBytes];
            key.SignData(probeMsg.AsSpan(), sig.AsSpan());

            rawPub.Length.ShouldBe(item.Pub);
            spki.Length.ShouldBe(item.Spki);
            sig.Length.ShouldBe(item.Sig);
            Convert.ToBase64String(sig).Length.ShouldBe(item.B64);

            using MLDsa reimported = MLDsa.ImportSubjectPublicKeyInfo(spki);
            reimported.VerifyData(probeMsg.AsSpan(), sig.AsSpan()).ShouldBeTrue();
            byte[] tampered = (byte[])probeMsg.Clone();
            tampered[0] ^= 0x01;
            reimported.VerifyData(tampered.AsSpan(), sig.AsSpan()).ShouldBeFalse();
        }

        (MLKemAlgorithm Alg, int Pub, int Spki, int Ct, int B64)[] kemExpected =
        [
            (MLKemAlgorithm.MLKem512, 800, 822, 768, 1024),
            (MLKemAlgorithm.MLKem768, 1184, 1206, 1088, 1452),
            (MLKemAlgorithm.MLKem1024, 1568, 1590, 1568, 2092),
        ];

        foreach (var item in kemExpected)
        {
            using MLKem key = MLKem.GenerateKey(item.Alg);
            byte[] rawPub = key.ExportEncapsulationKey();
            byte[] spki = key.ExportSubjectPublicKeyInfo();
            byte[] ct = new byte[item.Alg.CiphertextSizeInBytes];
            byte[] ssEnc = new byte[item.Alg.SharedSecretSizeInBytes];
            byte[] ssDec = new byte[item.Alg.SharedSecretSizeInBytes];
            try
            {
                using MLKem reimported = MLKem.ImportSubjectPublicKeyInfo(spki);
                reimported.Encapsulate(ct, ssEnc);
                key.Decapsulate(ct, ssDec);

                rawPub.Length.ShouldBe(item.Pub);
                spki.Length.ShouldBe(item.Spki);
                ct.Length.ShouldBe(item.Ct);
                Convert.ToBase64String(ct).Length.ShouldBe(item.B64);
                ssEnc.Length.ShouldBe(32);
                CryptographicOperations.FixedTimeEquals(ssEnc, ssDec).ShouldBeTrue();
            }
            finally
            {
                CryptographicOperations.ZeroMemory(ssEnc);
                CryptographicOperations.ZeroMemory(ssDec);
            }
        }

        // 4. Verify RFC 9881 / RFC 9935 X.509 certificate issuance & chain validation on .NET 10 and .NET 11.
        using MLDsa caKey = MLDsa.GenerateKey(MLDsaAlgorithm.MLDsa65);
        var caReq = new CertificateRequest(new X500DistinguishedName("CN=PQ-Root-CA.stx.invalid"), caKey);
        caReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        caReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.DigitalSignature, true));
        using X509Certificate2 caCert = caReq.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));

        using MLDsa leafKey = MLDsa.GenerateKey(MLDsaAlgorithm.MLDsa65);
        var leafReq = new CertificateRequest(new X500DistinguishedName("CN=PQ-Leaf-Signer.stx.invalid"), leafKey);
        leafReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));

        // Direct CertificateRequest.Create(X509Certificate2) currently throws ArgumentException for ML-DSA issuers on .NET 10/11.
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() =>
            leafReq.Create(caCert, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(15), [1, 2, 3, 4]));

        // Explicit X509SignatureGenerator.CreateForMLDsa succeeds and validates cleanly via X509Chain.
        X509SignatureGenerator sigGen = X509SignatureGenerator.CreateForMLDsa(caKey);
        using X509Certificate2 leafCert = leafReq.Create(caCert.SubjectName, sigGen, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(15), [1, 2, 3, 4]);
        using (var chain = new X509Chain())
        {
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            chain.ChainPolicy.CustomTrustStore.Add(caCert);
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            chain.Build(leafCert).ShouldBeTrue();
        }
        using MLDsa? extractedLeafPub = leafCert.GetMLDsaPublicKey();
        extractedLeafPub.ShouldNotBeNull();

        // ML-KEM-768 recipient certificate signed by ML-DSA-65 CA also builds and validates cleanly.
        using MLKem kemKey = MLKem.GenerateKey(MLKemAlgorithm.MLKem768);
        PublicKey kemPub = PublicKey.CreateFromSubjectPublicKeyInfo(kemKey.ExportSubjectPublicKeyInfo(), out _);
        var kemReq = new CertificateRequest(new X500DistinguishedName("CN=PQ-KEM-Recipient.stx.invalid"), kemPub, HashAlgorithmName.SHA256);
        kemReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyEncipherment, true));
        using X509Certificate2 kemCert = kemReq.Create(caCert.SubjectName, sigGen, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(15), [5, 6, 7, 8]);
        using (var chain = new X509Chain())
        {
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            chain.ChainPolicy.CustomTrustStore.Add(caCert);
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            chain.Build(kemCert).ShouldBeTrue();
        }
        using MLKem? extractedKemPub = kemCert.GetMLKemPublicKey();
        extractedKemPub.ShouldNotBeNull();
    }

    [PqOracleFact]
    public void PureMlDsa_OverCanonicalSignedInfo_BidirectionalInteropAndNegativeControls()
    {
        MLDsa.IsSupported.ShouldBeTrue();
        string pythonExe = ResolvePythonPqOracle();

        // 1. Reproduce the exact #693 600-byte canonical SignedInfo fixture over <Probe Id="T">synthetic</Probe>.
        byte[] probeDoc = "<Probe Id=\"T\">synthetic</Probe>"u8.ToArray();
        byte[] probeDigest = Utf8Canonicalizer.ComputeDigest(
            probeDoc,
            XmlDigestAlgorithm.Sha256,
            new XmlCanonicalizationOptions
            {
                Algorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
                TargetSelector = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Probe"), XmlIdAttributeRule.Id),
            });

        Convert.ToBase64String(probeDigest).ShouldBe("2PMVioELsd68nbQ4z/4kB87Rz4VerEbz6Zq/DSS24DU=");

        string expectedSignedInfoXml =
            "<ds:SignedInfo xmlns:ds=\"http://www.w3.org/2000/09/xmldsig#\">" +
            "<ds:CanonicalizationMethod Algorithm=\"http://www.w3.org/2001/10/xml-exc-c14n#\"></ds:CanonicalizationMethod>" +
            $"<ds:SignatureMethod Algorithm=\"{DraftMlDsa65Uri}\"></ds:SignatureMethod>" +
            "<ds:Reference URI=\"#T\"><ds:Transforms>" +
            "<ds:Transform Algorithm=\"http://www.w3.org/2001/10/xml-exc-c14n#\"></ds:Transform>" +
            "</ds:Transforms><ds:DigestMethod Algorithm=\"http://www.w3.org/2001/04/xmlenc#sha256\"></ds:DigestMethod>" +
            $"<ds:DigestValue>{Convert.ToBase64String(probeDigest)}</ds:DigestValue></ds:Reference></ds:SignedInfo>";

        byte[] canonicalSignedInfo600 = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(
            Encoding.UTF8.GetBytes(expectedSignedInfoXml),
            new XmlCanonicalizationOptions { Algorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments });

        canonicalSignedInfo600.Length.ShouldBe(600);
        Convert.ToHexString(SHA256.HashData(canonicalSignedInfo600)).ToLowerInvariant().ShouldBe(            "51132f580aebd3706a871a8f8aaab456b2f9a6a5f9895a93b1da88c556eb0a0f");

        // 2. Full XMLDSig pure ML-DSA bidirectional interop for all three parameter sets (44, 65, 87).
        (MLDsaAlgorithm Alg, string Uri, string PyName)[] cases =
        [
            (MLDsaAlgorithm.MLDsa44, DraftMlDsa44Uri, "MLDSA44"),
            (MLDsaAlgorithm.MLDsa65, DraftMlDsa65Uri, "MLDSA65"),
            (MLDsaAlgorithm.MLDsa87, DraftMlDsa87Uri, "MLDSA87"),
        ];

        var preparedMlDsa = new (MLDsaAlgorithm Alg, string Uri, string PyName, MLDsa DotnetKey, byte[] DotnetRawPub, byte[] DotnetSignedXml, byte[] TamperedContent)[cases.Length];
        try
        {
            var batchOps = new List<object>(cases.Length * 3);
            for (int i = 0; i < cases.Length; i++)
            {
                var c = cases[i];
                MLDsa dotnetKey = MLDsa.GenerateKey(c.Alg);
                byte[] dotnetRawPub = dotnetKey.ExportMLDsaPublicKey();
                byte[] dotnetSignedXml = BuildPureMlDsaEnvelopedXml(probeDoc, "T", c.Uri, dotnetKey, context: ReadOnlySpan<byte>.Empty);
                byte[] tamperedContent = Encoding.UTF8.GetBytes(
                    Encoding.UTF8.GetString(dotnetSignedXml).Replace(">synthetic<", ">changed<", StringComparison.Ordinal));
                preparedMlDsa[i] = (c.Alg, c.Uri, c.PyName, dotnetKey, dotnetRawPub, dotnetSignedXml, tamperedContent);

                string pubB64 = Convert.ToBase64String(dotnetRawPub);
                batchOps.Add(new { op = "verify", xml = Convert.ToBase64String(dotnetSignedXml), cls = c.PyName, algUri = c.Uri, pub = pubB64, expectedText = "synthetic" });
                batchOps.Add(new { op = "sign", payload = Convert.ToBase64String(probeDoc), targetId = "T", cls = c.PyName, algUri = c.Uri });
                batchOps.Add(new { op = "verify", xml = Convert.ToBase64String(tamperedContent), cls = c.PyName, algUri = c.Uri, pub = pubB64, expectedText = "changed" });
            }

            using JsonDocument batchResults = RunMlDsaBatchInPython(pythonExe, batchOps);
            JsonElement resultArray = batchResults.RootElement;
            resultArray.GetArrayLength().ShouldBe(cases.Length * 3);

            for (int i = 0; i < preparedMlDsa.Length; i++)
            {
                var c = preparedMlDsa[i];
                JsonElement posVerify = resultArray[i * 3];
                JsonElement pySign = resultArray[i * 3 + 1];
                JsonElement negVerify = resultArray[i * 3 + 2];

                // Direction A: .NET signs full enveloped XML -> Python verifies canonical SignedInfo + reference digest.
                posVerify.GetProperty("ok").GetBoolean().ShouldBeTrue();

                // Direction B: Python signs full enveloped XML -> .NET verifies with Utf8Canonicalizer + MLDsa.VerifyData.
                byte[] pySignedXml = Convert.FromBase64String(pySign.GetProperty("signed").GetString()!);
                byte[] pyRawPub = Convert.FromBase64String(pySign.GetProperty("pub").GetString()!);
                using MLDsa pyPubKey = MLDsa.ImportMLDsaPublicKey(c.Alg, pyRawPub);
                VerifyPureMlDsaEnvelopedXml(pySignedXml, "T", c.Uri, pyPubKey, context: ReadOnlySpan<byte>.Empty).ShouldBeTrue();

                // Negative 1 (Pre-hash control): Verifying the pure ML-DSA signature over SHA-256(SignedInfo) MUST fail.
                byte[] sigBytes = ExtractSignatureValueBytes(c.DotnetSignedXml);
                byte[] signedInfoBytes = ExtractCanonicalSignedInfo(c.DotnetSignedXml);
                byte[] preHashed = SHA256.HashData(signedInfoBytes);
                c.DotnetKey.VerifyData(preHashed.AsSpan(), sigBytes.AsSpan()).ShouldBeFalse();

                // Negative 2 (Tampered payload content): "synthetic" -> "changed" rejected in BOTH .NET and Python.
                VerifyPureMlDsaEnvelopedXml(c.TamperedContent, "T", c.Uri, c.DotnetKey, ReadOnlySpan<byte>.Empty).ShouldBeFalse();
                negVerify.GetProperty("ok").GetBoolean().ShouldBeFalse();

                // Negative 3 (Tampered namespace on target): rejected by canonical digest check.
                byte[] tamperedNs = Encoding.UTF8.GetBytes(
                    Encoding.UTF8.GetString(c.DotnetSignedXml).Replace("<Probe Id=\"T\">", "<Probe xmlns=\"urn:evil\" Id=\"T\">", StringComparison.Ordinal));
                VerifyPureMlDsaEnvelopedXml(tamperedNs, "T", c.Uri, c.DotnetKey, ReadOnlySpan<byte>.Empty).ShouldBeFalse();

                // Negative 4 (Explicit context binding): non-empty context fails when verified with empty or wrong context.
                byte[] ctx = "stx-xml-pq-ctx"u8.ToArray();
                byte[] ctxSignedXml = BuildPureMlDsaEnvelopedXml(probeDoc, "T", c.Uri, c.DotnetKey, ctx);
                VerifyPureMlDsaEnvelopedXml(ctxSignedXml, "T", c.Uri, c.DotnetKey, ctx).ShouldBeTrue();
                VerifyPureMlDsaEnvelopedXml(ctxSignedXml, "T", c.Uri, c.DotnetKey, ReadOnlySpan<byte>.Empty).ShouldBeFalse();
                VerifyPureMlDsaEnvelopedXml(ctxSignedXml, "T", c.Uri, c.DotnetKey, "wrong-ctx"u8).ShouldBeFalse();

                // Negative 5 (Downgrade / URI-key mismatch / missing signature): rejected fail-closed.
                byte[] downgradedUri = Encoding.UTF8.GetBytes(
                    Encoding.UTF8.GetString(c.DotnetSignedXml).Replace(c.Uri, XmlSecurityAlgorithmUris.RsaSha256, StringComparison.Ordinal));
                VerifyPureMlDsaEnvelopedXml(downgradedUri, "T", c.Uri, c.DotnetKey, ReadOnlySpan<byte>.Empty).ShouldBeFalse();
                VerifyPureMlDsaEnvelopedXml(probeDoc, "T", c.Uri, c.DotnetKey, ReadOnlySpan<byte>.Empty).ShouldBeFalse();
            }
        }
        finally
        {
            foreach (var entry in preparedMlDsa)
                entry.DotnetKey?.Dispose();
        }

        // Negative 6: Key parameter set / URI mismatch (ML-DSA-44 key presented against ML-DSA-65 URI) rejected.
        using MLDsa key44 = MLDsa.GenerateKey(MLDsaAlgorithm.MLDsa44);
        using MLDsa key65 = MLDsa.GenerateKey(MLDsaAlgorithm.MLDsa65);
        byte[] signedWith65 = BuildPureMlDsaEnvelopedXml(probeDoc, "T", DraftMlDsa65Uri, key65, ReadOnlySpan<byte>.Empty);
        VerifyPureMlDsaEnvelopedXml(signedWith65, "T", DraftMlDsa65Uri, key44, ReadOnlySpan<byte>.Empty).ShouldBeFalse();
    }

    [PqOracleFact]
    public void MlKem_RecipientKeyEstablishment_Aes256Gcm_BidirectionalInteropAndNegativeControls()
    {
        MLKem.IsSupported.ShouldBeTrue();
        string pythonExe = ResolvePythonPqOracle();

        const string secretSentinel = "PQ-CLINICAL-CONFIDENTIAL-774411";
        byte[] plaintextXml = Encoding.UTF8.GetBytes(
            $"<ClinicalRecord xmlns=\"urn:example:pq\" Id=\"rec-pq-1\"><Note>{secretSentinel}</Note></ClinicalRecord>");

        // Python cryptography 51.0.1 exposes MLKEM768 and MLKEM1024 (not MLKEM512); test 768 & 1024 bidirectionally
        // with Python and test 512 locally in .NET.
        (MLKemAlgorithm Alg, string Uri, string? PyName)[] cases =
        [
            (MLKemAlgorithm.MLKem512, DraftMlKem512Uri, null),
            (MLKemAlgorithm.MLKem768, DraftMlKem768Uri, "MLKEM768"),
            (MLKemAlgorithm.MLKem1024, DraftMlKem1024Uri, "MLKEM1024"),
        ];

        const string keyId = "pq-recipient-v1";
        var pyCases = new List<(MLKemAlgorithm Alg, string Uri, string PyName, MLKem RecipientKey, byte[] RecipientPub)>();
        try
        {
            foreach (var c in cases)
            {
                MLKem recipientKey = MLKem.GenerateKey(c.Alg);
                using MLKem otherRecipientKey = MLKem.GenerateKey(c.Alg);
                byte[] recipientPub = recipientKey.ExportEncapsulationKey();
                if (c.PyName is not null)
                    pyCases.Add((c.Alg, c.Uri, c.PyName, recipientKey, recipientPub));

                try
                {
                    // .NET encrypts -> .NET decrypts cleanly
                    byte[] dotnetEncXml = EncryptXmlWithMlKem(plaintextXml, c.Alg, c.Uri, recipientPub, keyId);
                    Encoding.UTF8.GetString(dotnetEncXml).ShouldNotContain(secretSentinel,Shouldly.Case.Sensitive);
                    byte[] dotnetDec = DecryptXmlWithMlKem(dotnetEncXml, c.Uri, recipientKey, keyId);
                    dotnetDec.ShouldBe(plaintextXml);

                    // Negative 1: 1-bit flip in KEM ciphertext -> FIPS 203 implicit rejection yields random 32B secret
                    // without throwing in Decapsulate, then AES-256-GCM MUST fail uniformly with zero plaintext leak.
                    byte[] flippedKemCt = FlipOneBitInFirstCipherValue(dotnetEncXml);
                    var n1 = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => DecryptXmlWithMlKem(flippedKemCt, c.Uri, recipientKey, keyId));
                    n1.FailureKind.ShouldBe(XmlSecurityFailureKind.AuthenticationFailed);
                    n1.ToString().ShouldNotContain(secretSentinel,Shouldly.Case.Sensitive);

                    // Negative 2: Malformed KEM ciphertext length rejected uniformly.
                    byte[] badLenKem = ReplaceFirstCipherValue(dotnetEncXml, Convert.ToBase64String(new byte[32]));
                    var n2 = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => DecryptXmlWithMlKem(badLenKem, c.Uri, recipientKey, keyId));
                    n2.FailureKind.ShouldBe(XmlSecurityFailureKind.AuthenticationFailed);

                    // Negative 3: Substituted recipient key rejected uniformly.
                    var n3 = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => DecryptXmlWithMlKem(dotnetEncXml, c.Uri, otherRecipientKey, keyId));
                    n3.FailureKind.ShouldBe(XmlSecurityFailureKind.AuthenticationFailed);

                    // Negative 4: Wrong derivation context (wrong recipient keyId in HKDF info) rejected uniformly.
                    var n4 = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => DecryptXmlWithMlKem(dotnetEncXml, c.Uri, recipientKey, "wrong-key-id"));
                    n4.FailureKind.ShouldBe(XmlSecurityFailureKind.AuthenticationFailed);

                    // Negative 5: Flipped AES-256-GCM authentication tag (last CipherValue) rejected uniformly.
                    byte[] flippedGcmTag = FlipOneBitInLastCipherValue(dotnetEncXml);
                    var n5 = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => DecryptXmlWithMlKem(flippedGcmTag, c.Uri, recipientKey, keyId));
                    n5.FailureKind.ShouldBe(XmlSecurityFailureKind.AuthenticationFailed);

                    // Negative 6: Algorithm downgrade (classical RSA-OAEP URI under PQ-only policy) or plaintext downgrade rejected.
                    byte[] downgraded = Encoding.UTF8.GetBytes(
                        Encoding.UTF8.GetString(dotnetEncXml).Replace(c.Uri, XmlSecurityAlgorithmUris.RsaOaep11, StringComparison.Ordinal));
                    var n6 = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => DecryptXmlWithMlKem(downgraded, c.Uri, recipientKey, keyId));
                    n6.FailureKind.ShouldBe(XmlSecurityFailureKind.UnsupportedAlgorithm);

                    var n7 = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => DecryptXmlWithMlKem(plaintextXml, c.Uri, recipientKey, keyId));
                    n7.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);
                }
                finally
                {
                    if (c.PyName is null)
                        recipientKey.Dispose();
                }
            }

            // Direction A + B for MLKEM768 and MLKEM1024 in a single two-step handshake Python process
            // so Python private keys NEVER leave Python memory.
            byte[][] pyEncXmls = RunMlKemBatchInPython(pythonExe, plaintextXml, pyCases, keyId);
            for (int i = 0; i < pyCases.Count; i++)
            {
                var c = pyCases[i];
                byte[] pyEncXml = pyEncXmls[i];
                Encoding.UTF8.GetString(pyEncXml).ShouldNotContain(secretSentinel,Shouldly.Case.Sensitive);
                byte[] dotnetDecFromPy = DecryptXmlWithMlKem(pyEncXml, c.Uri, c.RecipientKey, keyId);
                dotnetDecFromPy.ShouldBe(plaintextXml);
            }
        }
        finally
        {
            foreach (var entry in pyCases)
                entry.RecipientKey.Dispose();
        }
    }

    private static void EnsurePqProviderAvailable(bool isSupported, string algorithmName)
    {
        if (!isSupported)
        {
            throw new XmlSecurityException(
                XmlSecurityFailureKind.UnsupportedProvider,
                "CXML_SEC_PQ_PROVIDER_UNAVAILABLE",
                $"Post-quantum algorithm '{algorithmName}' is not supported by the host cryptographic provider.");
        }
    }

    private static byte[] BuildPureMlDsaEnvelopedXml(
        byte[] payloadXml,
        string targetId,
        string signatureAlgUri,
        MLDsa signingKey,
        ReadOnlySpan<byte> context)
    {
        byte[] targetDigest = Utf8Canonicalizer.ComputeDigest(
            payloadXml,
            XmlDigestAlgorithm.Sha256,
            new XmlCanonicalizationOptions { Algorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments });

        string signedInfoXml =
            "<ds:SignedInfo xmlns:ds=\"http://www.w3.org/2000/09/xmldsig#\">" +
            "<ds:CanonicalizationMethod Algorithm=\"http://www.w3.org/2001/10/xml-exc-c14n#\"></ds:CanonicalizationMethod>" +
            $"<ds:SignatureMethod Algorithm=\"{signatureAlgUri}\"></ds:SignatureMethod>" +
            $"<ds:Reference URI=\"#{targetId}\"><ds:Transforms>" +
            "<ds:Transform Algorithm=\"http://www.w3.org/2000/09/xmldsig#enveloped-signature\"></ds:Transform>" +
            "<ds:Transform Algorithm=\"http://www.w3.org/2001/10/xml-exc-c14n#\"></ds:Transform>" +
            "</ds:Transforms><ds:DigestMethod Algorithm=\"http://www.w3.org/2001/04/xmlenc#sha256\"></ds:DigestMethod>" +
            $"<ds:DigestValue>{Convert.ToBase64String(targetDigest)}</ds:DigestValue></ds:Reference></ds:SignedInfo>";

        byte[] canonicalSignedInfo = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(
            Encoding.UTF8.GetBytes(signedInfoXml),
            new XmlCanonicalizationOptions { Algorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments });

        byte[] sig = new byte[signingKey.Algorithm.SignatureSizeInBytes];
        signingKey.SignData(canonicalSignedInfo.AsSpan(), sig.AsSpan(), context);

        string payloadText = Encoding.UTF8.GetString(payloadXml);
        int closeIdx = payloadText.LastIndexOf("</", StringComparison.Ordinal);
        string sigBlock =
            $"<ds:Signature xmlns:ds=\"http://www.w3.org/2000/09/xmldsig#\">{signedInfoXml}" +
            $"<ds:SignatureValue>{Convert.ToBase64String(sig)}</ds:SignatureValue></ds:Signature>";
        return Encoding.UTF8.GetBytes(string.Concat(payloadText.AsSpan(0, closeIdx), sigBlock, payloadText.AsSpan(closeIdx)));
    }

    private static bool VerifyPureMlDsaEnvelopedXml(
        byte[] signedXml,
        string expectedTargetId,
        string expectedSignatureAlgUri,
        MLDsa verificationKey,
        ReadOnlySpan<byte> context)
    {
        using StxDomDocument doc = StxDomDocument.Parse(signedXml);
        StxElementView? sig = FindFirstDescendant(doc.RootElement, "Signature", DsNs);
        if (sig is null) return false;

        StxElementView? signedInfo = FindFirstDescendant(sig.Value, "SignedInfo", DsNs);
        StxElementView? sigValue = FindFirstDescendant(sig.Value, "SignatureValue", DsNs);
        StxElementView? sigMethod = signedInfo is null ? null : FindFirstDescendant(signedInfo.Value, "SignatureMethod", DsNs);
        StxElementView? reference = signedInfo is null ? null : FindFirstDescendant(signedInfo.Value, "Reference", DsNs);
        StxElementView? digestVal = reference is null ? null : FindFirstDescendant(reference.Value, "DigestValue", DsNs);
        if (signedInfo is null || sigValue is null || sigMethod is null || reference is null || digestVal is null)
            return false;

        if (!string.Equals(sigMethod.Value.GetAttribute("Algorithm"), expectedSignatureAlgUri, StringComparison.Ordinal))
            return false;
        if (!string.Equals(reference.Value.GetAttribute("URI"), "#" + expectedTargetId, StringComparison.Ordinal))
            return false;

        byte[] sigBytes = Convert.FromBase64String(sigValue.Value.GetInnerText().Trim());
        if (sigBytes.Length != verificationKey.Algorithm.SignatureSizeInBytes)
            return false;

        byte[] canonicalSignedInfo = ExtractCanonicalSignedInfo(signedXml);
        if (!verificationKey.VerifyData(canonicalSignedInfo.AsSpan(), sigBytes.AsSpan(), context))
            return false;

        byte[] expectedDigest = Convert.FromBase64String(digestVal.Value.GetInnerText().Trim());
        byte[] actualDigest = Utf8Canonicalizer.ComputeDigest(
            signedXml,
            XmlDigestAlgorithm.Sha256,
            new XmlCanonicalizationOptions
            {
                Algorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
                ExcludeEnvelopedSignature = true,
                TargetSelector = XmlTargetSelector.ForIdentifiedElement(
                    new XmlExpandedName(doc.RootElement.LocalName, doc.RootElement.NamespaceUri),
                    XmlIdAttributeRule.Id),
            });

        return CryptographicOperations.FixedTimeEquals(expectedDigest, actualDigest);
    }

    private static byte[] ExtractCanonicalSignedInfo(byte[] signedXml)
    {
        using StxDomDocument doc = StxDomDocument.Parse(signedXml);
        return Utf8Canonicalizer.CanonicalizeToUtf8Bytes(
            signedXml,
            new XmlCanonicalizationOptions
            {
                Algorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
                TargetSelector = XmlTargetSelector.ForElement(
                    new XmlExpandedName("SignedInfo", DsNs),
                    expectedAncestorPath:
                    [
                        new XmlExpandedName(doc.RootElement.LocalName, doc.RootElement.NamespaceUri),
                        new XmlExpandedName("Signature", DsNs),
                    ]),
            });
    }

    private static byte[] ExtractSignatureValueBytes(byte[] signedXml)
    {
        using StxDomDocument doc = StxDomDocument.Parse(signedXml);
        StxElementView sigVal = FindFirstDescendant(doc.RootElement, "SignatureValue", DsNs)!.Value;
        return Convert.FromBase64String(sigVal.GetInnerText().Trim());
    }

    private static byte[] BuildHkdfInfo(string kemUri, string contentAlgUri, string recipientKeyId) =>
        Encoding.UTF8.GetBytes($"stx-pq-xmlenc-research-v0|{kemUri}|{contentAlgUri}|{recipientKeyId}");

    private static byte[] EncryptXmlWithMlKem(
        byte[] plaintextXml,
        MLKemAlgorithm alg,
        string kemUri,
        byte[] recipientEncapsulationKey,
        string recipientKeyId)
    {
        byte[] kemCt = new byte[alg.CiphertextSizeInBytes];
        byte[] sharedSecret = new byte[alg.SharedSecretSizeInBytes];
        byte[] salt = RandomNumberGenerator.GetBytes(32);
        byte[] cek = new byte[32];
        byte[] nonce = RandomNumberGenerator.GetBytes(12);
        byte[] ciphertext = new byte[plaintextXml.Length];
        byte[] tag = new byte[16];
        try
        {
            using MLKem pub = MLKem.ImportEncapsulationKey(alg, recipientEncapsulationKey);
            pub.Encapsulate(kemCt, sharedSecret);

            byte[] info = BuildHkdfInfo(kemUri, XmlSecurityAlgorithmUris.Aes256Gcm, recipientKeyId);
            HKDF.DeriveKey(HashAlgorithmName.SHA256, sharedSecret, cek, salt, info);

            using var gcm = new AesGcm(cek, 16);
            gcm.Encrypt(nonce, plaintextXml, ciphertext, tag, associatedData: info);

            byte[] wireBlob = new byte[12 + ciphertext.Length + 16];
            Buffer.BlockCopy(nonce, 0, wireBlob, 0, 12);
            Buffer.BlockCopy(ciphertext, 0, wireBlob, 12, ciphertext.Length);
            Buffer.BlockCopy(tag, 0, wireBlob, 12 + ciphertext.Length, 16);

            string xml =
                $"<xenc:EncryptedData xmlns:xenc=\"{EncNs}\" xmlns:ds=\"{DsNs}\" Type=\"http://www.w3.org/2001/04/xmlenc#Element\">" +
                $"<xenc:EncryptionMethod Algorithm=\"{XmlSecurityAlgorithmUris.Aes256Gcm}\"/>" +
                "<ds:KeyInfo><xenc:EncryptedKey>" +
                $"<xenc:EncryptionMethod Algorithm=\"{kemUri}\"/>" +
                $"<ds:KeyInfo><ds:KeyName>{recipientKeyId}</ds:KeyName></ds:KeyInfo>" +
                $"<xenc:EncryptionProperties><xenc:EncryptionProperty Id=\"hkdf-salt\">{Convert.ToBase64String(salt)}</xenc:EncryptionProperty></xenc:EncryptionProperties>" +
                $"<xenc:CipherData><xenc:CipherValue>{Convert.ToBase64String(kemCt)}</xenc:CipherValue></xenc:CipherData>" +
                "</xenc:EncryptedKey></ds:KeyInfo>" +
                $"<xenc:CipherData><xenc:CipherValue>{Convert.ToBase64String(wireBlob)}</xenc:CipherValue></xenc:CipherData>" +
                "</xenc:EncryptedData>";
            return Encoding.UTF8.GetBytes(xml);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(sharedSecret);
            CryptographicOperations.ZeroMemory(cek);
        }
    }

    private static byte[] DecryptXmlWithMlKem(
        byte[] encryptedXml,
        string expectedKemUri,
        MLKem recipientKey,
        string expectedRecipientKeyId)
    {
        using StxDomDocument doc = StxDomDocument.Parse(encryptedXml);
        if (!doc.RootElement.LocalNameEquals("EncryptedData") || !doc.RootElement.NamespaceUriEquals(EncNs))
            throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_PQ_NOT_ENCRYPTED", "Expected EncryptedData root.");

        StxElementView? encKey = FindFirstDescendant(doc.RootElement, "EncryptedKey", EncNs);
        StxElementView? kemMethod = encKey is null ? null : FindFirstDescendant(encKey.Value, "EncryptionMethod", EncNs);
        if (encKey is null || kemMethod is null)
            throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_PQ_MISSING_KEM", "Missing EncryptedKey.");

        string? kemUri = kemMethod.Value.GetAttribute("Algorithm");
        if (!string.Equals(kemUri, expectedKemUri, StringComparison.Ordinal))
            throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_PQ_UNSUPPORTED_KEM", "KEM algorithm mismatch or downgrade.");

        StxElementView? saltElem = FindFirstDescendant(encKey.Value, "EncryptionProperty", EncNs);
        StxElementView? kemCv = FindFirstDescendant(encKey.Value, "CipherValue", EncNs);
        StxElementView? dataCd = null;
        foreach (StxElementView child in doc.RootElement.EnumerateElements())
        {
            if (child.LocalNameEquals("CipherData") && child.NamespaceUriEquals(EncNs))
            {
                dataCd = child;
                break;
            }
        }
        StxElementView? dataCv = dataCd is null ? null : FindFirstDescendant(dataCd.Value, "CipherValue", EncNs);
        if (saltElem is null || kemCv is null || dataCv is null)
            throw new XmlSecurityException(XmlSecurityFailureKind.AuthenticationFailed, "CXML_PQ_AUTH_FAILED", "Decryption failed.");

        byte[] salt = Convert.FromBase64String(saltElem.Value.GetInnerText().Trim());
        byte[] kemCt = Convert.FromBase64String(kemCv.Value.GetInnerText().Trim());
        byte[] wireBlob = Convert.FromBase64String(dataCv.Value.GetInnerText().Trim());

        if (kemCt.Length != recipientKey.Algorithm.CiphertextSizeInBytes || wireBlob.Length < 28)
            throw new XmlSecurityException(XmlSecurityFailureKind.AuthenticationFailed, "CXML_PQ_AUTH_FAILED", "Decryption failed.");

        byte[] sharedSecret = new byte[recipientKey.Algorithm.SharedSecretSizeInBytes];
        byte[] cek = new byte[32];
        byte[] plaintext = new byte[wireBlob.Length - 28];
        bool ok = false;
        try
        {
            // FIPS 203 implicit rejection: modified same-length ciphertext decapsulates to a pseudorandom
            // 32-byte secret without throwing; AES-256-GCM then fails uniformly without disclosing plaintext.
            recipientKey.Decapsulate(kemCt, sharedSecret);
            byte[] info = BuildHkdfInfo(expectedKemUri, XmlSecurityAlgorithmUris.Aes256Gcm, expectedRecipientKeyId);
            HKDF.DeriveKey(HashAlgorithmName.SHA256, sharedSecret, cek, salt, info);

            using var gcm = new AesGcm(cek, 16);
            gcm.Decrypt(
                wireBlob.AsSpan(0, 12),
                wireBlob.AsSpan(12, plaintext.Length),
                wireBlob.AsSpan(12 + plaintext.Length, 16),
                plaintext,
                associatedData: info);
            ok = true;
            return plaintext;
        }
        catch (CryptographicException)
        {
            throw new XmlSecurityException(XmlSecurityFailureKind.AuthenticationFailed, "CXML_PQ_AUTH_FAILED", "Decryption failed.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(sharedSecret);
            CryptographicOperations.ZeroMemory(cek);
            if (!ok) CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    private static byte[] FlipOneBitInFirstCipherValue(byte[] xmlBytes)
    {
        string text = Encoding.UTF8.GetString(xmlBytes);
        int start = text.IndexOf("<xenc:CipherValue>", StringComparison.Ordinal) + "<xenc:CipherValue>".Length;
        int end = text.IndexOf("</xenc:CipherValue>", start, StringComparison.Ordinal);
        byte[] raw = Convert.FromBase64String(text[start..end]);
        raw[raw.Length / 2] ^= 0x01;
        return Encoding.UTF8.GetBytes(string.Concat(text.AsSpan(0, start), Convert.ToBase64String(raw), text.AsSpan(end)));
    }

    private static byte[] FlipOneBitInLastCipherValue(byte[] xmlBytes)
    {
        string text = Encoding.UTF8.GetString(xmlBytes);
        int start = text.LastIndexOf("<xenc:CipherValue>", StringComparison.Ordinal) + "<xenc:CipherValue>".Length;
        int end = text.LastIndexOf("</xenc:CipherValue>", StringComparison.Ordinal);
        byte[] raw = Convert.FromBase64String(text[start..end]);
        raw[^1] ^= 0x01;
        return Encoding.UTF8.GetBytes(string.Concat(text.AsSpan(0, start), Convert.ToBase64String(raw), text.AsSpan(end)));
    }

    private static byte[] ReplaceFirstCipherValue(byte[] xmlBytes, string newBase64)
    {
        string text = Encoding.UTF8.GetString(xmlBytes);
        int start = text.IndexOf("<xenc:CipherValue>", StringComparison.Ordinal) + "<xenc:CipherValue>".Length;
        int end = text.IndexOf("</xenc:CipherValue>", start, StringComparison.Ordinal);
        return Encoding.UTF8.GetBytes(string.Concat(text.AsSpan(0, start), newBase64, text.AsSpan(end)));
    }

    private static StxElementView? FindFirstDescendant(StxElementView root, string localName, string ns)
    {
        foreach (StxElementView child in root.EnumerateElements())
        {
            if (child.LocalNameEquals(localName) && child.NamespaceUriEquals(ns))
                return child;

            StxElementView? nested = FindFirstDescendant(child, localName, ns);
            if (nested is not null)
                return nested;
        }

        return null;
    }

    private static JsonDocument RunMlDsaBatchInPython(string pythonExe, List<object> operations)
    {
        const string script = """
            import base64, hashlib, json, sys
            from lxml import etree
            from cryptography.hazmat.primitives import serialization
            from cryptography.hazmat.primitives.asymmetric import mldsa

            DS = "{http://www.w3.org/2000/09/xmldsig#}"
            ops = json.load(sys.stdin)
            results = []
            for item in ops:
                if item["op"] == "verify":
                    xml_bytes = base64.b64decode(item["xml"])
                    cls_name, alg_uri = item["cls"], item["algUri"]
                    raw_pub = base64.b64decode(item["pub"])
                    expected_text = item["expectedText"]
                    root = etree.fromstring(xml_bytes)
                    sig = root.find(f".//{DS}Signature")
                    signed_info = sig.find(f"{DS}SignedInfo")
                    ok = True
                    if signed_info.find(f"{DS}SignatureMethod").attrib["Algorithm"] != alg_uri:
                        ok = False
                    else:
                        canon_si = etree.tostring(signed_info, method="c14n", exclusive=True)
                        sig_bytes = base64.b64decode(sig.find(f"{DS}SignatureValue").text.strip())
                        pub = getattr(mldsa, cls_name + "PublicKey").from_public_bytes(raw_pub)
                        try:
                            pub.verify(sig_bytes, canon_si)
                        except Exception:
                            ok = False
                    if ok:
                        ref_digest = base64.b64decode(signed_info.find(f"{DS}Reference/{DS}DigestValue").text.strip())
                        sig.getparent().remove(sig)
                        canon_target = etree.tostring(root, method="c14n", exclusive=True)
                        if hashlib.sha256(canon_target).digest() != ref_digest or (root.text or "") != expected_text:
                            ok = False
                    results.append({"ok": ok})
                elif item["op"] == "sign":
                    payload = base64.b64decode(item["payload"])
                    target_id, cls_name, alg_uri = item["targetId"], item["cls"], item["algUri"]
                    root = etree.fromstring(payload)
                    canon_target = etree.tostring(root, method="c14n", exclusive=True)
                    digest_b64 = base64.b64encode(hashlib.sha256(canon_target).digest()).decode("ascii")
                    si_xml = (
                        '<ds:SignedInfo xmlns:ds="http://www.w3.org/2000/09/xmldsig#">'
                        '<ds:CanonicalizationMethod Algorithm="http://www.w3.org/2001/10/xml-exc-c14n#"></ds:CanonicalizationMethod>'
                        f'<ds:SignatureMethod Algorithm="{alg_uri}"></ds:SignatureMethod>'
                        f'<ds:Reference URI="#{target_id}"><ds:Transforms>'
                        '<ds:Transform Algorithm="http://www.w3.org/2000/09/xmldsig#enveloped-signature"></ds:Transform>'
                        '<ds:Transform Algorithm="http://www.w3.org/2001/10/xml-exc-c14n#"></ds:Transform>'
                        '</ds:Transforms><ds:DigestMethod Algorithm="http://www.w3.org/2001/04/xmlenc#sha256"></ds:DigestMethod>'
                        f'<ds:DigestValue>{digest_b64}</ds:DigestValue></ds:Reference></ds:SignedInfo>'
                    )
                    canon_si = etree.tostring(etree.fromstring(si_xml.encode("utf-8")), method="c14n", exclusive=True)
                    priv = getattr(mldsa, cls_name + "PrivateKey").generate()
                    sig_bytes = priv.sign(canon_si)
                    raw_pub = priv.public_key().public_bytes(serialization.Encoding.Raw, serialization.PublicFormat.Raw)
                    sig_elem = etree.fromstring(
                        (f'<ds:Signature xmlns:ds="http://www.w3.org/2000/09/xmldsig#">{si_xml}'
                         f'<ds:SignatureValue>{base64.b64encode(sig_bytes).decode("ascii")}</ds:SignatureValue></ds:Signature>').encode("utf-8")
                    )
                    root.append(sig_elem)
                    results.append({
                        "signed": base64.b64encode(etree.tostring(root)).decode("ascii"),
                        "pub": base64.b64encode(raw_pub).decode("ascii"),
                    })
                else:
                    raise ValueError(f"Unknown op: {item['op']}")
            json.dump(results, sys.stdout)
            """;

        (int code, string stdout, string stderr) = RunPython(pythonExe, script, JsonSerializer.Serialize(operations));
        (code == 0).ShouldBeTrue($"Python ML-DSA batch failed (exit {code}): {stderr}");
        return JsonDocument.Parse(stdout);
    }

    private static byte[][] RunMlKemBatchInPython(
        string pythonExe,
        byte[] plaintextXml,
        List<(MLKemAlgorithm Alg, string Uri, string PyName, MLKem RecipientKey, byte[] RecipientPub)> pyCases,
        string keyId)
    {
        // Two-step handshake over a single child Python process so private keys NEVER leave Python memory:
        // 1. Python generates ephemeral ML-KEM keypairs for all cases and prints ONLY raw public encapsulation keys.
        // 2. .NET encapsulates & encrypts plaintextXml for each Python pubkey and sends Direction A + B payloads.
        // 3. Python decapsulates/decrypts Direction A locally AND encapsulates/encrypts Direction B locally.
        const string script = """
            import base64, json, os, sys
            from lxml import etree
            from cryptography.hazmat.primitives import hashes, serialization
            from cryptography.hazmat.primitives.asymmetric import mlkem
            from cryptography.hazmat.primitives.ciphers.aead import AESGCM
            from cryptography.hazmat.primitives.kdf.hkdf import HKDF

            cls_names = json.loads(sys.argv[1])
            privs = []
            pubs = []
            for cls_name in cls_names:
                priv = getattr(mlkem, cls_name + "PrivateKey").generate()
                privs.append(priv)
                pubs.append(base64.b64encode(priv.public_key().public_bytes(serialization.Encoding.Raw, serialization.PublicFormat.Raw)).decode("ascii"))
            print(json.dumps(pubs), flush=True)

            req = json.loads(sys.stdin.readline())
            ENC = "{http://www.w3.org/2001/04/xmlenc#}"
            decrypted = []
            for priv, item in zip(privs, req["decrypt"]):
                kem_uri, key_id = item["kemUri"], item["keyId"]
                root = etree.fromstring(base64.b64decode(item["xml"]))
                enc_key = root.find(f".//{ENC}EncryptedKey")
                salt = base64.b64decode(enc_key.find(f".//{ENC}EncryptionProperty").text.strip())
                kem_ct = base64.b64decode(enc_key.find(f".//{ENC}CipherValue").text.strip())
                data_blob = base64.b64decode(root.find(f"{ENC}CipherData/{ENC}CipherValue").text.strip())
                ss = priv.decapsulate(kem_ct)
                info = f"stx-pq-xmlenc-research-v0|{kem_uri}|http://www.w3.org/2009/xmlenc11#aes256-gcm|{key_id}".encode("utf-8")
                cek = HKDF(algorithm=hashes.SHA256(), length=32, salt=salt, info=info).derive(ss)
                pt = AESGCM(cek).decrypt(data_blob[:12], data_blob[12:], info)
                decrypted.append(base64.b64encode(pt).decode("ascii"))

            encrypted = []
            for item in req["encrypt"]:
                pt = base64.b64decode(item["pt"])
                cls_name, kem_uri, key_id = item["cls"], item["kemUri"], item["keyId"]
                pub = getattr(mlkem, cls_name + "PublicKey").from_public_bytes(base64.b64decode(item["pub"]))
                ss, kem_ct = pub.encapsulate()
                salt = os.urandom(32)
                nonce = os.urandom(12)
                info = f"stx-pq-xmlenc-research-v0|{kem_uri}|http://www.w3.org/2009/xmlenc11#aes256-gcm|{key_id}".encode("utf-8")
                cek = HKDF(algorithm=hashes.SHA256(), length=32, salt=salt, info=info).derive(ss)
                wire_blob = nonce + AESGCM(cek).encrypt(nonce, pt, info)
                xml = (
                    '<xenc:EncryptedData xmlns:xenc="http://www.w3.org/2001/04/xmlenc#" xmlns:ds="http://www.w3.org/2000/09/xmldsig#" Type="http://www.w3.org/2001/04/xmlenc#Element">'
                    '<xenc:EncryptionMethod Algorithm="http://www.w3.org/2009/xmlenc11#aes256-gcm"/>'
                    '<ds:KeyInfo><xenc:EncryptedKey>'
                    f'<xenc:EncryptionMethod Algorithm="{kem_uri}"/>'
                    f'<ds:KeyInfo><ds:KeyName>{key_id}</ds:KeyName></ds:KeyInfo>'
                    f'<xenc:EncryptionProperties><xenc:EncryptionProperty Id="hkdf-salt">{base64.b64encode(salt).decode("ascii")}</xenc:EncryptionProperty></xenc:EncryptionProperties>'
                    f'<xenc:CipherData><xenc:CipherValue>{base64.b64encode(kem_ct).decode("ascii")}</xenc:CipherValue></xenc:CipherData>'
                    '</xenc:EncryptedKey></ds:KeyInfo>'
                    f'<xenc:CipherData><xenc:CipherValue>{base64.b64encode(wire_blob).decode("ascii")}</xenc:CipherValue></xenc:CipherData>'
                    '</xenc:EncryptedData>'
                )
                encrypted.append(base64.b64encode(xml.encode("utf-8")).decode("ascii"))

            print(json.dumps({"decrypted": decrypted, "encrypted": encrypted}), flush=True)
            """;

        var psi = new ProcessStartInfo(pythonExe)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add(script);
        psi.ArgumentList.Add(JsonSerializer.Serialize(pyCases.Select(static c => c.PyName).ToArray()));

        using Process proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start python ML-KEM oracle.");
        Task<string> stderrTask = proc.StandardError.ReadToEndAsync();
        string? pubLine = proc.StandardOutput.ReadLine();
        if (string.IsNullOrWhiteSpace(pubLine))
        {
            proc.StandardInput.Close();
            proc.WaitForExit(5_000);
            NUnit.Framework.Assert.Fail($"Python failed to emit ML-KEM public keys: {stderrTask.GetAwaiter().GetResult()}");
            return [];
        }

        string[] pyPubs = JsonSerializer.Deserialize<string[]>(pubLine)
            ?? throw new InvalidOperationException("Python ML-KEM oracle returned null public key list.");
        pyPubs.Length.ShouldBe(pyCases.Count);

        var decryptItems = new object[pyCases.Count];
        var encryptItems = new object[pyCases.Count];
        string ptB64 = Convert.ToBase64String(plaintextXml);
        for (int i = 0; i < pyCases.Count; i++)
        {
            var c = pyCases[i];
            byte[] encXml = EncryptXmlWithMlKem(plaintextXml, c.Alg, c.Uri, Convert.FromBase64String(pyPubs[i]), keyId);
            decryptItems[i] = new { xml = Convert.ToBase64String(encXml), kemUri = c.Uri, keyId };
            encryptItems[i] = new { pt = ptB64, cls = c.PyName, kemUri = c.Uri, pub = Convert.ToBase64String(c.RecipientPub), keyId };
        }

        proc.StandardInput.WriteLine(JsonSerializer.Serialize(new { decrypt = decryptItems, encrypt = encryptItems }));
        proc.StandardInput.Flush();
        proc.StandardInput.Close();

        string? resultLine = proc.StandardOutput.ReadLine();
        if (!proc.WaitForExit(30_000))
        {
            try { proc.Kill(entireProcessTree: true); } catch { /* best effort */ }
            throw new TimeoutException("Python ML-KEM batch timed out after 30 seconds.");
        }

        string stderr = stderrTask.GetAwaiter().GetResult();
        (proc.ExitCode == 0 && !string.IsNullOrWhiteSpace(resultLine)).ShouldBeTrue($"Python ML-KEM batch failed (exit {proc.ExitCode}): {stderr}");
        using JsonDocument doc = JsonDocument.Parse(resultLine);
        JsonElement decrypted = doc.RootElement.GetProperty("decrypted");
        JsonElement encrypted = doc.RootElement.GetProperty("encrypted");
        decrypted.GetArrayLength().ShouldBe(pyCases.Count);
        encrypted.GetArrayLength().ShouldBe(pyCases.Count);

        var outputs = new byte[pyCases.Count][];
        for (int i = 0; i < pyCases.Count; i++)
        {
            Convert.FromBase64String(decrypted[i].GetString()!).ShouldBe(plaintextXml);
            outputs[i] = Convert.FromBase64String(encrypted[i].GetString()!);
        }
        return outputs;
    }

    private static readonly ConcurrentDictionary<string, bool> s_pqModuleCache = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, (string? Python, bool ExplicitlyConfigured)> s_pqProbeCache = new(StringComparer.Ordinal);

    internal static string? TryProbePythonPqOracle(out bool explicitlyConfigured)
    {
        string configured = Environment.GetEnvironmentVariable("STX_SIGNXML_PYTHON") ?? string.Empty;
        (string? python, bool isExplicit) = s_pqProbeCache.GetOrAdd(configured, static env =>
        {
            if (!string.IsNullOrWhiteSpace(env))
                return (HasPqModules(env) ? env : null, true);

            const string defaultVenv = "/tmp/stx-p16-venv/bin/python";
            if (File.Exists(defaultVenv) && HasPqModules(defaultVenv))
                return (defaultVenv, false);

            if (HasPqModules("python3"))
                return ("python3", false);

            return (null, false);
        });
        explicitlyConfigured = isExplicit;
        return python;
    }

    private static bool HasPqModules(string pythonExecutable) =>
        s_pqModuleCache.GetOrAdd(pythonExecutable, static executable =>
        {
            try
            {
                (int code, _, _) = RunPython(executable, "from cryptography.hazmat.primitives.asymmetric import mldsa, mlkem; import lxml", string.Empty);
                return code == 0;
            }
            catch
            {
                return false;
            }
        });

    private static string ResolvePythonPqOracle()
    {
        string? python = TryProbePythonPqOracle(out bool explicitlyConfigured);
        if (python is not null)
            return python;

        throw new InvalidOperationException(explicitlyConfigured
            ? "STX_SIGNXML_PYTHON was set but could not import cryptography mldsa/mlkem and lxml."
            : "Offline Python cryptography PQ oracle not found.");
    }

    private static (int ExitCode, string StdOut, string StdErr) RunPython(string pythonExe, string script, string stdin)
    {
        var psi = new ProcessStartInfo(pythonExe)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add(script);

        using Process proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start python PQ oracle.");
        Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = proc.StandardError.ReadToEndAsync();
        proc.StandardInput.Write(stdin);
        proc.StandardInput.Close();

        if (!proc.WaitForExit(30_000))
        {
            try { proc.Kill(entireProcessTree: true); } catch { /* best effort */ }
            throw new TimeoutException("Offline Python PQ oracle timed out after 30 seconds.");
        }

        return (proc.ExitCode, stdoutTask.GetAwaiter().GetResult(), stderrTask.GetAwaiter().GetResult());
    }

    private sealed class PqOracleFactAttribute : TestAttribute, IApplyToTest
    {
        private static readonly Lazy<(string? Python, bool ExplicitlyConfigured)> CachedProbe =
            new(() =>
            {
                string? py = TryProbePythonPqOracle(out bool explicitCfg);
                return (py, explicitCfg);
            });

        public new void ApplyToTest(Test test)
        {
            base.ApplyToTest(test);
            (string? python, bool explicitlyConfigured) = CachedProbe.Value;
            if (python is null && !explicitlyConfigured)
            {
                test.RunState = RunState.Ignored;
                test.Properties.Set(PropertyNames.SkipReason, "Offline Python cryptography PQ oracle not available (set STX_SIGNXML_PYTHON to require).");
            }
        }
    }
}
