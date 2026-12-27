using System.Buffers.Binary;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using CoreXml.Cryptography;
using CoreXml.Cryptography.XAdES;
using CoreXml.Packaging.Asic;
using CoreXml.Packaging.Zip;
using CoreXml.Cryptography.XAdES.Tests;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Packaging.Asic.Tests;

public sealed class AsicContainerTests
{
    private static readonly byte[] SampleXml = "<invoice id=\"INV-1\"><total>42.50</total></invoice>"u8.ToArray();
    private static readonly byte[] SamplePdf = "%PDF-1.7\n%synthetic-payload\n"u8.ToArray();
    private static readonly byte[] SampleBin = [0x01, 0x02, 0x03, 0x04, 0xDE, 0xAD, 0xBE, 0xEF];
    [TestCase(AsicContainerKind.AsicS,XadesLevel.BaselineB)]
    [TestCase(AsicContainerKind.AsicS,XadesLevel.BaselineT)]
    [TestCase(AsicContainerKind.AsicS,XadesLevel.BaselineLT)]
    [TestCase(AsicContainerKind.AsicS,XadesLevel.BaselineLTA)]
    [TestCase(AsicContainerKind.AsicE,XadesLevel.BaselineB)]
    [TestCase(AsicContainerKind.AsicE,XadesLevel.BaselineT)]
    [TestCase(AsicContainerKind.AsicE,XadesLevel.BaselineLT)]
    [TestCase(AsicContainerKind.AsicE,XadesLevel.BaselineLTA)]
    public async Task RoundTrip_AsicS_And_AsicE_AllBaselineLevels_Rsa(AsicContainerKind kind, XadesLevel level)
    {
        using var pki = new SyntheticPki();
        XmlSigningCredentials creds = XmlSigningCredentials.FromRsa(pki.SignerRsa, pki.SignerRsaCert);
        var signerTrust = new PinnedCertificateTrustPolicy([pki.SignerRsaCert], enforceValidityWindow: false);
        var tsaTrust = new PinnedCertificateTrustPolicy([pki.TsaCert], enforceValidityWindow: false);
        var caTrust = new PinnedCertificateTrustPolicy([pki.CaCert], enforceValidityWindow: false);

        AsicEntryInput[] entries = kind == AsicContainerKind.AsicS
            ? [new AsicEntryInput("invoice.xml", SampleXml, "application/xml")]
            :
            [
                new AsicEntryInput("invoice.xml", SampleXml, "application/xml"),
                new AsicEntryInput("attachments/receipt.pdf", SamplePdf, "application/pdf"),
                new AsicEntryInput("data/raw.bin", SampleBin, "application/octet-stream"),
            ];

        var signOpts = new AsicSigningOptions
        {
            Kind = kind,
            XadesLevel = level,
            SignatureAlgorithm = XmlSignatureAlgorithm.RsaSha256,
            SigningTimeUtc = pki.BaseTimeUtc,
            TimestampClient = level >= XadesLevel.BaselineT ? pki.CreateOfflineTsaClient() : null,
            RevocationProvider = level >= XadesLevel.BaselineLT ? pki.CreateOfflineRevocationProvider() : null,
        };

        using var ms = new MemoryStream();
        await AsicContainerWriter.CreateAndSignAsync(ms, entries, creds, signOpts, leaveOpen: true);
        ms.Position = 0;

        var verifyOpts = new AsicVerificationOptions
        {
            ExpectedKind = kind,
            MinimumLevel = level,
            TimestampTrustPolicy = tsaTrust,
            RevocationTrustPolicy = caTrust,
            EvaluationTimeUtc = pki.BaseTimeUtc,
        };

        using AsicContainerReader reader = AsicContainerReader.Open(ms, verifyOpts, leaveOpen: true);
        AsicVerificationResult result = reader.Verify(signerTrust);

        result.Kind.ShouldBe(kind);
        result.MediaType.ShouldBe(kind == AsicContainerKind.AsicS ? AsicConstants.AsicSMediaType : AsicConstants.AsicEMediaType);
        result.ManifestPresent.ShouldBe(kind == AsicContainerKind.AsicE);
        result.Entries.Count.ShouldBe(entries.Length);
        result.SignatureFiles.ShouldHaveSingleItem();
        result.SignatureResults.ShouldHaveSingleItem();
        result.SignatureResults[0].VerifiedLevel.ShouldBe(level);

        foreach (AsicEntryInput expected in entries)
        {
            byte[] actual = reader.ReadVerifiedEntryBytes(expected.Path);
            actual.AsSpan().SequenceEqual(expected.Content.Span).ShouldBeTrue();
        }

        if (kind == AsicContainerKind.AsicE)
        {
            result.Entries.Single(e => string.Equals(e.Path, "attachments/receipt.pdf", StringComparison.Ordinal)).MediaType.ShouldBe("application/pdf");
            result.SignatureResults[0].VerifiedReferenceUris.Contains(AsicConstants.ManifestEntryPath, StringComparer.Ordinal).ShouldBeTrue();
        }
    }
    [TestCase(XmlSignatureAlgorithm.RsaPssSha256,false)]
    [TestCase(XmlSignatureAlgorithm.EcdsaSha256,true)]
    public async Task RoundTrip_AsicE_B_LTA_RsaPss_And_Ecdsa(XmlSignatureAlgorithm sigAlg, bool useEcdsa)
    {
        using var pki = new SyntheticPki();
        XmlSigningCredentials creds = useEcdsa
            ? XmlSigningCredentials.FromEcdsa(pki.SignerEcdsaP256, pki.SignerEcdsaP256Cert)
            : XmlSigningCredentials.FromRsa(pki.SignerRsa, pki.SignerRsaCert);
        var signerTrust = new PinnedCertificateTrustPolicy(
            [useEcdsa ? pki.SignerEcdsaP256Cert : pki.SignerRsaCert],
            enforceValidityWindow: false);
        var tsaTrust = new PinnedCertificateTrustPolicy([pki.TsaCert], enforceValidityWindow: false);
        var caTrust = new PinnedCertificateTrustPolicy([pki.CaCert], enforceValidityWindow: false);

        AsicEntryInput[] entries =
        [
            new AsicEntryInput("doc.xml", SampleXml, "text/xml"),
            new AsicEntryInput("folder/my report.pdf", SamplePdf, "application/pdf"),
            new AsicEntryInput("unicode/café.bin", SampleBin, "application/octet-stream"),
        ];

        using var ms = new MemoryStream();
        await AsicContainerWriter.CreateAndSignAsync(
            ms,
            entries,
            creds,
            new AsicSigningOptions
            {
                Kind = AsicContainerKind.AsicE,
                XadesLevel = XadesLevel.BaselineLTA,
                SignatureAlgorithm = sigAlg,
                SigningTimeUtc = pki.BaseTimeUtc,
                TimestampClient = pki.CreateOfflineTsaClient(),
                RevocationProvider = pki.CreateOfflineRevocationProvider(),
            },
            leaveOpen: true);
        ms.Position = 0;

        AsicVerificationResult result = AsicContainerReader.Verify(
            ms,
            signerTrust,
            new AsicVerificationOptions
            {
                ExpectedKind = AsicContainerKind.AsicE,
                MinimumLevel = XadesLevel.BaselineLTA,
                TimestampTrustPolicy = tsaTrust,
                RevocationTrustPolicy = caTrust,
                EvaluationTimeUtc = pki.BaseTimeUtc,
            });

        result.SignatureResults[0].VerifiedLevel.ShouldBe(XadesLevel.BaselineLTA);
        result.SignatureResults[0].SignatureAlgorithm.ShouldBe(sigAlg);
        result.SignatureResults[0].VerifiedReferenceUris.Contains("folder/my%20report.pdf", StringComparer.Ordinal).ShouldBeTrue();
        result.SignatureResults[0].VerifiedReferenceUris.Contains("unicode/caf%C3%A9.bin", StringComparer.Ordinal).ShouldBeTrue();
    }

    [Test]
    public async Task MultiResource_Xades_Detached_MixedKinds_And_Streaming_B_LTA()
    {
        using var pki = new SyntheticPki();
        XmlSigningCredentials creds = XmlSigningCredentials.FromRsa(pki.SignerRsa, pki.SignerRsaCert);
        var signerTrust = new PinnedCertificateTrustPolicy([pki.SignerRsaCert], enforceValidityWindow: false);
        var tsaTrust = new PinnedCertificateTrustPolicy([pki.TsaCert], enforceValidityWindow: false);
        var caTrust = new PinnedCertificateTrustPolicy([pki.CaCert], enforceValidityWindow: false);

        byte[] base64Bytes = Encoding.UTF8.GetBytes(Convert.ToBase64String(SampleBin));
        using var binStream = new MemoryStream(SamplePdf);
        XmlDetachedResource[] signResources =
        [
            XmlDetachedResource.FromBinary("part-a.pdf", binStream),
            XmlDetachedResource.FromBase64("part-b.b64", base64Bytes),
            XmlDetachedResource.FromXml("part-c.xml", SampleXml),
        ];

        byte[] sigXml = await XadesSigner.SignDetachedAsync(
            signResources,
            creds,
            new XadesSigningOptions
            {
                Level = XadesLevel.BaselineLTA,
                Packaging = XadesPackaging.Detached,
                SigningTimeUtc = pki.BaseTimeUtc,
                TimestampClient = pki.CreateOfflineTsaClient(),
                RevocationProvider = pki.CreateOfflineRevocationProvider(),
            });

        // Verify with fresh non-seekable streams to prove single-pass ATS hashing.
        using var verifyStream = new NonSeekableMemoryStream(SamplePdf);
        XmlDetachedResource[] verifyResources =
        [
            XmlDetachedResource.FromBinary("part-a.pdf", verifyStream),
            XmlDetachedResource.FromBase64("part-b.b64", base64Bytes),
            XmlDetachedResource.FromXml("part-c.xml", SampleXml),
        ];

        var verifyOpts = new XadesVerificationOptions
        {
            MinimumLevel = XadesLevel.BaselineLTA,
            TimestampTrustPolicy = tsaTrust,
            RevocationTrustPolicy = caTrust,
            EvaluationTimeUtc = pki.BaseTimeUtc,
        };

        XadesVerificationResult vr = XadesVerifier.VerifyDetached(sigXml, verifyResources, signerTrust, verifyOpts);
        vr.VerifiedLevel.ShouldBe(XadesLevel.BaselineLTA);
        vr.VerifiedReferenceUris.Count.ShouldBe(4); // 3 detached + SignedProperties
        vr.VerifiedReferenceUris.Contains("part-a.pdf", StringComparer.Ordinal).ShouldBeTrue();
        vr.VerifiedReferenceUris.Contains("part-b.b64", StringComparer.Ordinal).ShouldBeTrue();
        vr.VerifiedReferenceUris.Contains("part-c.xml", StringComparer.Ordinal).ShouldBeTrue();

        // Tamper byte in second resource -> rejected
        byte[] badBase64 = Encoding.UTF8.GetBytes(Convert.ToBase64String([0x01, 0x02, 0x03, 0x04, 0xDE, 0xAD, 0xBE, 0xEE]));
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XadesVerifier.VerifyDetached(
            sigXml,
            [
                XmlDetachedResource.FromBinary("part-a.pdf", SamplePdf),
                XmlDetachedResource.FromBase64("part-b.b64", badBase64),
                XmlDetachedResource.FromXml("part-c.xml", SampleXml),
            ],
            signerTrust,
            verifyOpts));

        // Omit resource -> rejected
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XadesVerifier.VerifyDetached(
            sigXml,
            [
                XmlDetachedResource.FromBinary("part-a.pdf", SamplePdf),
                XmlDetachedResource.FromBase64("part-b.b64", base64Bytes),
            ],
            signerTrust,
            verifyOpts));

        // Add extra resource -> rejected
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XadesVerifier.VerifyDetached(
            sigXml,
            [
                XmlDetachedResource.FromBinary("part-a.pdf", SamplePdf),
                XmlDetachedResource.FromBase64("part-b.b64", base64Bytes),
                XmlDetachedResource.FromXml("part-c.xml", SampleXml),
                XmlDetachedResource.FromBinary("extra.bin", SampleBin),
            ],
            signerTrust,
            verifyOpts));

        // Duplicate URI -> rejected
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XadesVerifier.VerifyDetached(
            sigXml,
            [
                XmlDetachedResource.FromBinary("part-a.pdf", SamplePdf),
                XmlDetachedResource.FromBinary("part-a.pdf", SamplePdf),
            ],
            signerTrust,
            verifyOpts));

        // Extra unsigned <ds:Reference> injected into SignedInfo -> rejected
        string sigText = Encoding.UTF8.GetString(sigXml);
        string injectedRef = "<Reference URI=\"rogue.bin\"><DigestMethod Algorithm=\"http://www.w3.org/2001/04/xmlenc#sha256\"/><DigestValue>AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=</DigestValue></Reference>";
        string tamperedSigText = sigText.Replace("</SignedInfo>", injectedRef + "</SignedInfo>", StringComparison.Ordinal);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XadesVerifier.VerifyDetached(
            Encoding.UTF8.GetBytes(tamperedSigText),
            [
                XmlDetachedResource.FromBinary("part-a.pdf", SamplePdf),
                XmlDetachedResource.FromBase64("part-b.b64", base64Bytes),
                XmlDetachedResource.FromXml("part-c.xml", SampleXml),
            ],
            signerTrust,
            verifyOpts));
    }

    [Test]
    public async Task MultiResource_Xades_Enforces_MaxReferences_And_UriValidation()
    {
        using var pki = new SyntheticPki();
        XmlSigningCredentials creds = XmlSigningCredentials.FromRsa(pki.SignerRsa, pki.SignerRsaCert);

        // MaxReferences = 2 allows only 1 detached resource + 1 SignedProperties.
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await XadesSigner.SignDetachedAsync(
                [
                    XmlDetachedResource.FromBinary("a.bin", SampleBin),
                    XmlDetachedResource.FromBinary("b.bin", SampleBin),
                ],
                creds,
                new XadesSigningOptions
                {
                    Packaging = XadesPackaging.Detached,
                    Limits = new XadesLimits { MaxReferences = 2 },
                }));

        // Empty list
        await ShouldlyTestExtensions.ShouldThrowExactAsync<ArgumentException>(async () =>
            await XadesSigner.SignDetachedAsync([], creds, new XadesSigningOptions { Packaging = XadesPackaging.Detached }));

        // Duplicate URI
        await ShouldlyTestExtensions.ShouldThrowExactAsync<ArgumentException>(async () =>
            await XadesSigner.SignDetachedAsync(
                [
                    XmlDetachedResource.FromBinary("dup.bin", SampleBin),
                    XmlDetachedResource.FromBinary("dup.bin", SamplePdf),
                ],
                creds,
                new XadesSigningOptions { Packaging = XadesPackaging.Detached }));

        // #fragment URI (rejected by XmlDetachedResource factory)
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlDetachedResource.FromBinary("#frag", SampleBin));
    }

    [Test]
    public async Task Asic_Negative_Mimetype_Violations()
    {
        using var pki = new SyntheticPki();
        XmlSigningCredentials creds = XmlSigningCredentials.FromRsa(pki.SignerRsa, pki.SignerRsaCert);
        var signerTrust = new PinnedCertificateTrustPolicy([pki.SignerRsaCert], enforceValidityWindow: false);
        byte[] validAsicS = await CreateValidAsicBytesAsync(AsicContainerKind.AsicS, creds);

        // 1. Wrong mimetype content
        byte[] wrongMime = RewriteRawZip(validAsicS, entries =>
        {
            entries["mimetype"] = Encoding.ASCII.GetBytes("application/epub+zip");
        }, storeMimetypeFirst: true);
        AssertThrowsAsic(wrongMime, signerTrust, AsicFailureKind.InvalidMimetype);

        // 2. Deflated mimetype
        byte[] deflatedMime = RewriteRawZip(validAsicS, _ => { }, storeMimetypeFirst: false, compressMimetype: true);
        AssertThrowsAsic(deflatedMime, signerTrust, AsicFailureKind.InvalidMimetype);

        // 3. Mimetype not first
        byte[] notFirst = RewriteRawZip(validAsicS, _ => { }, storeMimetypeFirst: false);
        AssertThrowsAsic(notFirst, signerTrust, AsicFailureKind.InvalidMimetype);

        // 4. Non-zero extra field in mimetype local file header
        byte[] extraFieldMime = InjectLocalHeaderExtraFieldOnFirstEntry(validAsicS, [0xAA, 0xBB, 0x00, 0x00]);
        AssertThrowsAsic(extraFieldMime, signerTrust, AsicFailureKind.InvalidMimetype);
    }

    [Test]
    public async Task Asic_Negative_Manifest_And_Coverage_Attacks()
    {
        using var pki = new SyntheticPki();
        XmlSigningCredentials creds = XmlSigningCredentials.FromRsa(pki.SignerRsa, pki.SignerRsaCert);
        var signerTrust = new PinnedCertificateTrustPolicy([pki.SignerRsaCert], enforceValidityWindow: false);
        byte[] validAsicE = await CreateValidAsicBytesAsync(AsicContainerKind.AsicE, creds);

        // 1. Payload byte substitution
        byte[] tamperedPayload = RewriteRawZip(validAsicE, entries =>
        {
            byte[] copy = entries["invoice.xml"].ToArray();
            copy[^1] ^= 0x01;
            entries["invoice.xml"] = copy;
        }, storeMimetypeFirst: true);
        AssertThrowsAsic(tamperedPayload, signerTrust, AsicFailureKind.SignatureVerificationFailed);

        // 2. Extra unsigned entry in ZIP (not in manifest)
        byte[] extraEntry = RewriteRawZip(validAsicE, entries =>
        {
            entries["evil.txt"] = "unsigned"u8.ToArray();
        }, storeMimetypeFirst: true);
        AssertThrowsAsic(extraEntry, signerTrust, AsicFailureKind.ExtraEntry);

        // 3. Manifest entry omitted
        byte[] omittedManifestEntry = RewriteRawZip(validAsicE, entries =>
        {
            string m = Encoding.UTF8.GetString(entries[AsicConstants.ManifestEntryPath]);
            int start = m.IndexOf("<manifest:file-entry manifest:full-path=\"attachments/receipt.pdf\"", StringComparison.Ordinal);
            int end = m.IndexOf("/>", start, StringComparison.Ordinal) + 2;
            entries[AsicConstants.ManifestEntryPath] = Encoding.UTF8.GetBytes(m.Remove(start, end - start));
        }, storeMimetypeFirst: true);
        AssertThrowsAsic(omittedManifestEntry, signerTrust, AsicFailureKind.ExtraEntry);

        // 4. Manifest media type altered (breaks manifest digest)
        byte[] wrongMediaType = RewriteRawZip(validAsicE, entries =>
        {
            string m = Encoding.UTF8.GetString(entries[AsicConstants.ManifestEntryPath]);
            entries[AsicConstants.ManifestEntryPath] = Encoding.UTF8.GetBytes(m.Replace("application/pdf", "text/plain", StringComparison.Ordinal));
        }, storeMimetypeFirst: true);
        AssertThrowsAsic(wrongMediaType, signerTrust, AsicFailureKind.SignatureVerificationFailed);

        // 5. Unexpected file in META-INF/
        byte[] unexpectedMetaInf = RewriteRawZip(validAsicE, entries =>
        {
            entries["META-INF/evil.xml"] = "<evil/>"u8.ToArray();
        }, storeMimetypeFirst: true);
        AssertThrowsAsic(unexpectedMetaInf, signerTrust, AsicFailureKind.UnexpectedMetaInfEntry);

        // 6. Partial signature coverage: signature omits META-INF/manifest.xml
        byte[] partialNoManifest = await BuildAsicEWithPartialSignatureAsync(creds, includeManifestInSig: false, includeSecondPayloadInSig: true);
        AssertThrowsAsic(partialNoManifest, signerTrust, AsicFailureKind.PartialCoverage);

        // 7. Partial signature coverage: signature omits one payload entry
        byte[] partialMissingPayload = await BuildAsicEWithPartialSignatureAsync(creds, includeManifestInSig: true, includeSecondPayloadInSig: false);
        AssertThrowsAsic(partialMissingPayload, signerTrust, AsicFailureKind.PartialCoverage);

        // 8. Duplicate META-INF/manifest.xml (raw duplicate entry)
        byte[] dupManifest = BuildZipWithDuplicateEntry(validAsicE, AsicConstants.ManifestEntryPath, "META-INF/manifest.xml");
        AssertThrowsAsic(dupManifest, signerTrust, AsicFailureKind.ZipPackageError);

        // 9. Case-colliding META-INF/MANIFEST.XML
        byte[] caseManifest = BuildZipWithDuplicateEntry(validAsicE, AsicConstants.ManifestEntryPath, "META-INF/MANIFEST.XML");
        AssertThrowsAsic(caseManifest, signerTrust, AsicFailureKind.ZipPackageError);
    }

    [Test]
    public async Task Asic_Negative_XmlInjection_Xsw_And_ZeroSignatures()
    {
        using var pki = new SyntheticPki();
        XmlSigningCredentials creds = XmlSigningCredentials.FromRsa(pki.SignerRsa, pki.SignerRsaCert);
        var signerTrust = new PinnedCertificateTrustPolicy([pki.SignerRsaCert], enforceValidityWindow: false);
        byte[] validAsicE = await CreateValidAsicBytesAsync(AsicContainerKind.AsicE, creds);

        // 1. Zero signatures inside wrapper
        byte[] zeroSigs = RewriteRawZip(validAsicE, entries =>
        {
            entries[AsicConstants.DefaultSignaturesEntryPath] =
                "<?xml version=\"1.0\" encoding=\"utf-8\"?><asic:XAdESSignatures xmlns:asic=\"http://uri.etsi.org/02918/v1.2.1#\"/>"u8.ToArray();
        }, storeMimetypeFirst: true);
        AssertThrowsAsic(zeroSigs, signerTrust, AsicFailureKind.MissingSignature);

        // 2. DTD injection in manifest
        byte[] dtdManifest = RewriteRawZip(validAsicE, entries =>
        {
            string m = Encoding.UTF8.GetString(entries[AsicConstants.ManifestEntryPath]);
            entries[AsicConstants.ManifestEntryPath] = Encoding.UTF8.GetBytes(
                "<!DOCTYPE manifest SYSTEM \"http://evil.invalid/x.dtd\">" + m);
        }, storeMimetypeFirst: true);
        AssertThrowsAsic(dtdManifest, signerTrust, AsicFailureKind.InvalidManifest);

        // 3. Comment injection in manifest
        byte[] commentManifest = RewriteRawZip(validAsicE, entries =>
        {
            string m = Encoding.UTF8.GetString(entries[AsicConstants.ManifestEntryPath]);
            entries[AsicConstants.ManifestEntryPath] = Encoding.UTF8.GetBytes(m.Replace("</manifest:manifest>", "<!--hi--></manifest:manifest>", StringComparison.Ordinal));
        }, storeMimetypeFirst: true);
        AssertThrowsAsic(commentManifest, signerTrust, AsicFailureKind.InvalidManifest);

        // 4. PI injection in signatures wrapper
        byte[] piSig = RewriteRawZip(validAsicE, entries =>
        {
            string s = Encoding.UTF8.GetString(entries[AsicConstants.DefaultSignaturesEntryPath]);
            entries[AsicConstants.DefaultSignaturesEntryPath] = Encoding.UTF8.GetBytes(s.Replace("</asic:XAdESSignatures>", "<?evil x?></asic:XAdESSignatures>", StringComparison.Ordinal));
        }, storeMimetypeFirst: true);
        AssertThrowsAsic(piSig, signerTrust, AsicFailureKind.InvalidSignatureWrapper);

        // 5. XSW: extra sibling element inside asic:XAdESSignatures
        byte[] xswSibling = RewriteRawZip(validAsicE, entries =>
        {
            string s = Encoding.UTF8.GetString(entries[AsicConstants.DefaultSignaturesEntryPath]);
            entries[AsicConstants.DefaultSignaturesEntryPath] = Encoding.UTF8.GetBytes(s.Replace("</asic:XAdESSignatures>", "<Fake/></asic:XAdESSignatures>", StringComparison.Ordinal));
        }, storeMimetypeFirst: true);
        AssertThrowsAsic(xswSibling, signerTrust, AsicFailureKind.InvalidSignatureWrapper);

        // 6. XSW: wrapper attribute smuggling (xml:base)
        byte[] xswAttr = RewriteRawZip(validAsicE, entries =>
        {
            string s = Encoding.UTF8.GetString(entries[AsicConstants.DefaultSignaturesEntryPath]);
            entries[AsicConstants.DefaultSignaturesEntryPath] = Encoding.UTF8.GetBytes(
                s.Replace("<asic:XAdESSignatures ", "<asic:XAdESSignatures xml:base=\"http://evil.invalid/\" ", StringComparison.Ordinal));
        }, storeMimetypeFirst: true);
        AssertThrowsAsic(xswAttr, signerTrust, AsicFailureKind.InvalidSignatureWrapper);

        // 7. SHA-1 digest method injected into signature
        byte[] sha1Sig = RewriteRawZip(validAsicE, entries =>
        {
            string s = Encoding.UTF8.GetString(entries[AsicConstants.DefaultSignaturesEntryPath]);
            entries[AsicConstants.DefaultSignaturesEntryPath] = Encoding.UTF8.GetBytes(
                s.Replace("http://www.w3.org/2001/04/xmlenc#sha256", "http://www.w3.org/2000/09/xmldsig#sha1", StringComparison.Ordinal));
        }, storeMimetypeFirst: true);
        AssertThrowsAsic(sha1Sig, signerTrust, AsicFailureKind.SignatureVerificationFailed);
    }

    [Test]
    public async Task Asic_Negative_AsicS_Rules_ZipSlip_Symlink_And_Bomb()
    {
        using var pki = new SyntheticPki();
        XmlSigningCredentials creds = XmlSigningCredentials.FromRsa(pki.SignerRsa, pki.SignerRsaCert);
        var signerTrust = new PinnedCertificateTrustPolicy([pki.SignerRsaCert], enforceValidityWindow: false);

        // ASiC-S writer rejects multiple entries or subdirectory
        using (var ms = new MemoryStream())
        {
            await ShouldlyTestExtensions.ShouldThrowExactAsync<AsicException>(async () =>
                await AsicContainerWriter.CreateAndSignAsync(
                    ms,
                    [new AsicEntryInput("a.xml", SampleXml), new AsicEntryInput("b.xml", SamplePdf)],
                    creds,
                    new AsicSigningOptions { Kind = AsicContainerKind.AsicS }));
        }
        using (var ms = new MemoryStream())
        {
            await ShouldlyTestExtensions.ShouldThrowExactAsync<AsicException>(async () =>
                await AsicContainerWriter.CreateAndSignAsync(
                    ms,
                    [new AsicEntryInput("sub/a.xml", SampleXml)],
                    creds,
                    new AsicSigningOptions { Kind = AsicContainerKind.AsicS }));
        }

        // ASiC-S reader rejects extra entry injected into ZIP
        byte[] validAsicS = await CreateValidAsicBytesAsync(AsicContainerKind.AsicS, creds);
        byte[] asicSTwoFiles = RewriteRawZip(validAsicS, entries =>
        {
            entries["extra.bin"] = SampleBin;
        }, storeMimetypeFirst: true);
        AssertThrowsAsic(asicSTwoFiles, signerTrust, AsicFailureKind.ExtraEntry);

        // ZIP-slip ../ entry
        byte[] zipSlip = BuildZipWithRawEntry("mimetype", AsicConstants.AsicSMediaType, "../evil.xml", SampleXml, externalAttrs: 0);
        AssertThrowsAsic(zipSlip, signerTrust, AsicFailureKind.InvalidPath);

        // Symlink entry (POSIX S_IFLNK = 0xA000 << 16)
        byte[] symlink = BuildZipWithRawEntry("mimetype", AsicConstants.AsicSMediaType, "link.xml", "target"u8.ToArray(), externalAttrs: 0xA1FF0000u);
        AssertThrowsAsic(symlink, signerTrust, AsicFailureKind.InvalidPath);

        // Compression ratio bomb
        byte[] bombPayload = new byte[1024 * 1024]; // 1 MiB of zeros compresses > 1000:1
        using var bombStream = new MemoryStream();
        await AsicContainerWriter.CreateAndSignAsync(
            bombStream,
            [new AsicEntryInput("zeros.bin", bombPayload, "application/octet-stream", CompressionLevel.SmallestSize)],
            creds,
            new AsicSigningOptions { Kind = AsicContainerKind.AsicS },
            leaveOpen: true);
        bombStream.Position = 0;
        var ex = ShouldlyTestExtensions.ShouldThrowExact<AsicException>(() =>
            AsicContainerReader.Verify(
                bombStream,
                signerTrust,
                new AsicVerificationOptions { Limits = new AsicLimits { MaxCompressionRatio = 10.0 } }));
        ex.FailureKind.ShouldBe(AsicFailureKind.LimitExceeded);
    }

    [Test]
    public async Task Asic_MultipleSignatureFiles_AllVerified_And_RequireRevocationSignatures_DefaultTrue()
    {
        using var pki = new SyntheticPki();
        XmlSigningCredentials creds = XmlSigningCredentials.FromRsa(pki.SignerRsa, pki.SignerRsaCert);
        var signerTrust = new PinnedCertificateTrustPolicy([pki.SignerRsaCert], enforceValidityWindow: false);
        var tsaTrust = new PinnedCertificateTrustPolicy([pki.TsaCert], enforceValidityWindow: false);

        // Default RequireRevocationSignatures is true
        AsicVerificationOptions.Default.RequireRevocationSignatures.ShouldBeTrue();

        // B-LT container without RevocationTrustPolicy must fail by default!
        using var ltStream = new MemoryStream();
        await AsicContainerWriter.CreateAndSignAsync(
            ltStream,
            [new AsicEntryInput("doc.xml", SampleXml, "application/xml")],
            creds,
            new AsicSigningOptions
            {
                Kind = AsicContainerKind.AsicE,
                XadesLevel = XadesLevel.BaselineLT,
                SigningTimeUtc = pki.BaseTimeUtc,
                TimestampClient = pki.CreateOfflineTsaClient(),
                RevocationProvider = pki.CreateOfflineRevocationProvider(),
            },
            leaveOpen: true);
        ltStream.Position = 0;
        ShouldlyTestExtensions.ShouldThrowExact<AsicException>(() => AsicContainerReader.Verify(
            ltStream,
            signerTrust,
            new AsicVerificationOptions { MinimumLevel = XadesLevel.BaselineLT, TimestampTrustPolicy = tsaTrust }));

        // Multiple signature files (META-INF/signatures.xml and META-INF/signatures-2.xml) with DISTINCT unique signature IDs
        // AND payloadBytes <= MaxTotalBytes < sigCount * payloadBytes (proving single-pass verification + post-verify read works!).
        byte[] mediumPayload = new byte[128 * 1024];
        RandomNumberGenerator.Fill(mediumPayload);
        AsicEntryInput[] multiEntries =
        [
            new AsicEntryInput("invoice.xml", mediumPayload, "application/octet-stream", CompressionLevel.NoCompression),
            new AsicEntryInput("attachments/receipt.pdf", SamplePdf, "application/pdf", CompressionLevel.NoCompression),
        ];
        byte[] manifestBytes = AsicManifestCodec.WriteManifest(multiEntries, AsicConstants.AsicEMediaType, AsicLimits.Default);
        XmlDetachedResource[] sigRes1 =
        [
            XmlDetachedResource.FromBinary("invoice.xml", mediumPayload),
            XmlDetachedResource.FromBinary("attachments/receipt.pdf", SamplePdf),
            XmlDetachedResource.FromBinary(AsicConstants.ManifestEntryPath, manifestBytes),
        ];
        XmlDetachedResource[] sigRes2 =
        [
            XmlDetachedResource.FromBinary("invoice.xml", mediumPayload),
            XmlDetachedResource.FromBinary("attachments/receipt.pdf", SamplePdf),
            XmlDetachedResource.FromBinary(AsicConstants.ManifestEntryPath, manifestBytes),
        ];
        byte[] sig1 = await XadesSigner.SignDetachedAsync(sigRes1, creds, new XadesSigningOptions { Packaging = XadesPackaging.Detached, SignatureId = "sig-1", SignatureValueId = "sigval-1", SignedPropertiesId = "sp-1" });
        byte[] sig2 = await XadesSigner.SignDetachedAsync(sigRes2, creds, new XadesSigningOptions { Packaging = XadesPackaging.Detached, SignatureId = "sig-2", SignatureValueId = "sigval-2", SignedPropertiesId = "sp-2" });

        using var twoStream = new MemoryStream();
        using (XmlZipPackageWriter writer = XmlZipPackageWriter.Create(twoStream, leaveOpen: true))
        {
            writer.WriteStoredFirstEntry(AsicConstants.AsicEMediaType);
            writer.AddEntry("invoice.xml", mediumPayload, CompressionLevel.NoCompression);
            writer.AddEntry("attachments/receipt.pdf", SamplePdf, CompressionLevel.NoCompression);
            writer.AddEntry(AsicConstants.ManifestEntryPath, manifestBytes, CompressionLevel.NoCompression);
            writer.AddEntry("META-INF/signatures.xml", AsicSignaturesXmlCodec.WrapSignatures([sig1], AsicLimits.Default));
            writer.AddEntry("META-INF/signatures-2.xml", AsicSignaturesXmlCodec.WrapSignatures([sig2], AsicLimits.Default));
            writer.Finish();
        }
        twoStream.Position = 0;

        // MaxTotalBytes = 160 KiB: single payload pass (~128 KiB) fits, 2 * payload (~256 KiB) would NOT.
        var tightLimits = new AsicLimits { MaxTotalBytes = 160 * 1024 };
        using (AsicContainerReader twoReader = AsicContainerReader.Open(twoStream, new AsicVerificationOptions { Limits = tightLimits }, leaveOpen: true))
        {
            AsicVerificationResult twoRes = twoReader.Verify(signerTrust);
            twoRes.SignatureFiles.Count.ShouldBe(2);
            twoRes.SignatureResults.Count.ShouldBe(2);
            twoRes.TotalVerifiedPayloadBytes.ShouldBe(mediumPayload.Length + SamplePdf.Length);
            // Post-Verify() read must also succeed!
            twoReader.ReadVerifiedEntryBytes("invoice.xml").Length.ShouldBe(mediumPayload.Length);
        }

        // Duplicate ds:Signature/@Id across two signature files must FAIL!
        twoStream.Position = 0;
        byte[] dupCrossFile = RewriteRawZip(twoStream.ToArray(), entries =>
        {
            entries["META-INF/signatures-2.xml"] = entries["META-INF/signatures.xml"];
        }, storeMimetypeFirst: true);
        AssertThrowsAsic(dupCrossFile, signerTrust, AsicFailureKind.InvalidSignatureWrapper);

        // Unverified read throws InvalidOperationException
        twoStream.Position = 0;
        using AsicContainerReader unverifiedReader = AsicContainerReader.Open(twoStream, leaveOpen: true);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => unverifiedReader.ReadVerifiedEntryBytes("invoice.xml"));
    }

    [Test]
    public async Task Asic_And_Xades_Round2_Review_Hardening_Matrix()
    {
        using var pki = new SyntheticPki();
        XmlSigningCredentials creds = XmlSigningCredentials.FromRsa(pki.SignerRsa, pki.SignerRsaCert);
        var signerTrust = new PinnedCertificateTrustPolicy([pki.SignerRsaCert], enforceValidityWindow: false);
        byte[] validAsicE = await CreateValidAsicBytesAsync(AsicContainerKind.AsicE, creds);

        // 1. CDATA inside <asic:XAdESSignatures>
        byte[] cdataWrapper = RewriteRawZip(validAsicE, entries =>
        {
            string s = Encoding.UTF8.GetString(entries[AsicConstants.DefaultSignaturesEntryPath]);
            entries[AsicConstants.DefaultSignaturesEntryPath] = Encoding.UTF8.GetBytes(
                s.Replace("</asic:XAdESSignatures>", "<![CDATA[sneaky]]></asic:XAdESSignatures>", StringComparison.Ordinal));
        }, storeMimetypeFirst: true);
        AssertThrowsAsic(cdataWrapper, signerTrust, AsicFailureKind.InvalidSignatureWrapper);

        // 2. Nested <asic:XAdESSignatures>
        byte[] nestedWrapper = RewriteRawZip(validAsicE, entries =>
        {
            string s = Encoding.UTF8.GetString(entries[AsicConstants.DefaultSignaturesEntryPath]);
            entries[AsicConstants.DefaultSignaturesEntryPath] = Encoding.UTF8.GetBytes(
                s.Replace("</asic:XAdESSignatures>", "<asic:XAdESSignatures/></asic:XAdESSignatures>", StringComparison.Ordinal));
        }, storeMimetypeFirst: true);
        AssertThrowsAsic(nestedWrapper, signerTrust, AsicFailureKind.InvalidSignatureWrapper);

        // 3. Duplicate ds:Signature/@Id within a single wrapper
        byte[] dupInnerId = RewriteRawZip(validAsicE, entries =>
        {
            string s = Encoding.UTF8.GetString(entries[AsicConstants.DefaultSignaturesEntryPath]);
            int start = s.IndexOf("<Signature ", StringComparison.Ordinal);
            int end = s.IndexOf("</Signature>", start, StringComparison.Ordinal) + "</Signature>".Length;
            string sigFrag = s[start..end];
            entries[AsicConstants.DefaultSignaturesEntryPath] = Encoding.UTF8.GetBytes(
                s.Replace("</asic:XAdESSignatures>", sigFrag + "</asic:XAdESSignatures>", StringComparison.Ordinal));
        }, storeMimetypeFirst: true);
        AssertThrowsAsic(dupInnerId, signerTrust, AsicFailureKind.InvalidSignatureWrapper);

        // 4. Non-whitespace text & CDATA inside META-INF/manifest.xml
        byte[] textManifest = RewriteRawZip(validAsicE, entries =>
        {
            string m = Encoding.UTF8.GetString(entries[AsicConstants.ManifestEntryPath]);
            entries[AsicConstants.ManifestEntryPath] = Encoding.UTF8.GetBytes(
                m.Replace("</manifest:manifest>", "smuggled</manifest:manifest>", StringComparison.Ordinal));
        }, storeMimetypeFirst: true);
        AssertThrowsAsic(textManifest, signerTrust, AsicFailureKind.InvalidManifest);

        byte[] cdataManifest = RewriteRawZip(validAsicE, entries =>
        {
            string m = Encoding.UTF8.GetString(entries[AsicConstants.ManifestEntryPath]);
            entries[AsicConstants.ManifestEntryPath] = Encoding.UTF8.GetBytes(
                m.Replace("</manifest:manifest>", "<![CDATA[x]]></manifest:manifest>", StringComparison.Ordinal));
        }, storeMimetypeFirst: true);
        AssertThrowsAsic(cdataManifest, signerTrust, AsicFailureKind.InvalidManifest);

        // 5. NFC / NFD collision: writer rejects non-NFC path
        string nfdName = "cafe\u0301.xml";
        using (var ms = new MemoryStream())
        {
            await ShouldlyTestExtensions.ShouldThrowExactAsync<AsicException>(async () =>
                await AsicContainerWriter.CreateAndSignAsync(ms, [new AsicEntryInput(nfdName, SampleXml, "application/xml")], creds));
        }

        // 6. Percent-encoding attacks in ds:Reference/@URI (doc%2Exml, caf%c3%a9.xml, %2F, %2E%2E)
        foreach (string badUri in new[] { "doc%2Exml", "caf%c3%a9.xml", "a%2Fb.xml", "%2E%2E/evil.xml" })
        {
            byte[] badRef = RewriteRawZip(validAsicE, entries =>
            {
                string s = Encoding.UTF8.GetString(entries[AsicConstants.DefaultSignaturesEntryPath]);
                entries[AsicConstants.DefaultSignaturesEntryPath] = Encoding.UTF8.GetBytes(
                    s.Replace("URI=\"invoice.xml\"", $"URI=\"{badUri}\"", StringComparison.Ordinal));
            }, storeMimetypeFirst: true);
            AssertThrowsAsic(badRef, signerTrust, AsicFailureKind.SignatureVerificationFailed);
        }

        // 7. Media type missing '/' rejected by writer and reader
        using (var ms = new MemoryStream())
        {
            await ShouldlyTestExtensions.ShouldThrowExactAsync<AsicException>(async () =>
                await AsicContainerWriter.CreateAndSignAsync(ms, [new AsicEntryInput("invoice.xml", SampleXml, "notamimetype")], creds));
        }

        // 8. Reversed resource order in XadesVerifier.VerifyDetached still succeeds (exact 1-to-1 bijection)
        XmlDetachedResource[] origOrder =
        [
            XmlDetachedResource.FromBinary("first.bin", SampleBin),
            XmlDetachedResource.FromBinary("second.bin", SamplePdf),
        ];
        byte[] multiSig = await XadesSigner.SignDetachedAsync(origOrder, creds, new XadesSigningOptions { Packaging = XadesPackaging.Detached });
        XadesVerificationResult revRes = XadesVerifier.VerifyDetached(
            multiSig,
            [
                XmlDetachedResource.FromBinary("second.bin", SamplePdf),
                XmlDetachedResource.FromBinary("first.bin", SampleBin),
            ],
            signerTrust);
        revRes.VerifiedReferenceUris.Count.ShouldBe(3);

        // 9. cid: URI rejected by XAdES detached signing & verification
        await ShouldlyTestExtensions.ShouldThrowExactAsync<ArgumentException>(async () =>
            await XadesSigner.SignDetachedAsync(
                [XmlDetachedResource.ForAttachmentContentId("cid:part1@example.invalid", SampleBin)],
                creds,
                new XadesSigningOptions { Packaging = XadesPackaging.Detached }));

        // 10. Non-empty InclusiveNamespacePrefixes rejected cleanly on XAdES detached CanonicalizedXml
        await ShouldlyTestExtensions.ShouldThrowExactAsync<ArgumentException>(async () =>
            await XadesSigner.SignDetachedAsync(
                [XmlDetachedResource.FromXml("doc.xml", SampleXml, inclusiveNamespacePrefixes: ["p"])],
                creds,
                new XadesSigningOptions { Packaging = XadesPackaging.Detached }));

        // 11. Bloated signature XML > MaxSignatureFileBytes rejected even when MaxEntryBytes = 64 MiB
        var bloatedLimits = new AsicLimits { MaxSignatureFileBytes = 2048, MaxEntryBytes = 64L * 1024 * 1024 };
        using (var bloatedStream = new MemoryStream(validAsicE))
        {
            AsicException ex = ShouldlyTestExtensions.ShouldThrowExact<AsicException>(() =>
                AsicContainerReader.Verify(bloatedStream, signerTrust, new AsicVerificationOptions { Limits = bloatedLimits }));
            ex.FailureKind.ShouldBe(AsicFailureKind.LimitExceeded);
        }
    }

    [Test]
    public void Asic_Assembly_HasZero_Http_Or_LegacyXml_References()
    {
        Assembly asm = typeof(AsicContainerWriter).Assembly;
        string[] refs = asm.GetReferencedAssemblies().Select(a => a.Name!).ToArray();

        refs.Any(r => r.StartsWith("System.Net.Http", StringComparison.OrdinalIgnoreCase)).ShouldBeFalse();
        refs.Any(r => r.StartsWith("System.Xml", StringComparison.OrdinalIgnoreCase)).ShouldBeFalse();
        refs.Any(r => r.StartsWith("System.Security.Cryptography.Xml", StringComparison.OrdinalIgnoreCase)).ShouldBeFalse();
        refs.Contains("CoreXml", StringComparer.Ordinal).ShouldBeTrue();
        refs.Contains("CoreXml.Packaging.Zip", StringComparer.Ordinal).ShouldBeTrue();
        refs.Contains("CoreXml.Cryptography", StringComparer.Ordinal).ShouldBeTrue();
        refs.Contains("CoreXml.Cryptography.XAdES", StringComparer.Ordinal).ShouldBeTrue();
    }

    private static async Task<byte[]> CreateValidAsicBytesAsync(AsicContainerKind kind, XmlSigningCredentials creds)
    {
        using var ms = new MemoryStream();
        AsicEntryInput[] entries = kind == AsicContainerKind.AsicS
            ? [new AsicEntryInput("invoice.xml", SampleXml, "application/xml")]
            :
            [
                new AsicEntryInput("invoice.xml", SampleXml, "application/xml"),
                new AsicEntryInput("attachments/receipt.pdf", SamplePdf, "application/pdf"),
            ];
        await AsicContainerWriter.CreateAndSignAsync(ms, entries, creds, new AsicSigningOptions { Kind = kind });
        return ms.ToArray();
    }

    private static void AssertThrowsAsic(byte[] zipBytes, IXmlSignerTrustPolicy trustPolicy, AsicFailureKind expectedKind)
    {
        using var ms = new MemoryStream(zipBytes);
        AsicException ex = ShouldlyTestExtensions.ShouldThrowExact<AsicException>(() => AsicContainerReader.Verify(ms, trustPolicy));
        ex.FailureKind.ShouldBe(expectedKind);
    }

    private static async Task<byte[]> BuildAsicEWithPartialSignatureAsync(
        XmlSigningCredentials creds,
        bool includeManifestInSig,
        bool includeSecondPayloadInSig)
    {
        byte[] manifestBytes = AsicManifestCodec.WriteManifest(
            [
                new AsicEntryInput("invoice.xml", SampleXml, "application/xml"),
                new AsicEntryInput("attachments/receipt.pdf", SamplePdf, "application/pdf"),
            ],
            AsicConstants.AsicEMediaType,
            AsicLimits.Default);

        var resources = new List<XmlDetachedResource> { XmlDetachedResource.FromBinary("invoice.xml", SampleXml) };
        if (includeSecondPayloadInSig)
            resources.Add(XmlDetachedResource.FromBinary("attachments/receipt.pdf", SamplePdf));
        if (includeManifestInSig)
            resources.Add(XmlDetachedResource.FromBinary(AsicConstants.ManifestEntryPath, manifestBytes));

        byte[] sigXml = await XadesSigner.SignDetachedAsync(resources, creds, new XadesSigningOptions { Packaging = XadesPackaging.Detached });
        byte[] wrapped = AsicSignaturesXmlCodec.WrapSignatures([sigXml], AsicLimits.Default);

        using var ms = new MemoryStream();
        using (XmlZipPackageWriter writer = XmlZipPackageWriter.Create(ms, leaveOpen: true))
        {
            writer.WriteStoredFirstEntry(AsicConstants.AsicEMediaType);
            writer.AddEntry("invoice.xml", SampleXml);
            writer.AddEntry("attachments/receipt.pdf", SamplePdf);
            writer.AddEntry(AsicConstants.ManifestEntryPath, manifestBytes);
            writer.AddEntry(AsicConstants.DefaultSignaturesEntryPath, wrapped);
            writer.Finish();
        }
        return ms.ToArray();
    }

    private static byte[] RewriteRawZip(
        byte[] sourceZip,
        Action<Dictionary<string, byte[]>> mutate,
        bool storeMimetypeFirst,
        bool compressMimetype = false)
    {
        var entries = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        using (var srcMs = new MemoryStream(sourceZip))
        using (var src = new ZipArchive(srcMs, ZipArchiveMode.Read))
        {
            foreach (ZipArchiveEntry e in src.Entries)
            {
                using Stream es = e.Open();
                using var ems = new MemoryStream();
                es.CopyTo(ems);
                entries[e.FullName] = ems.ToArray();
            }
        }

        mutate(entries);

        using var dstMs = new MemoryStream();
        using (var dst = new ZipArchive(dstMs, ZipArchiveMode.Create, leaveOpen: true))
        {
            if (storeMimetypeFirst && entries.TryGetValue("mimetype", out byte[]? mime))
            {
                ZipArchiveEntry me = dst.CreateEntry("mimetype", compressMimetype ? CompressionLevel.Optimal : CompressionLevel.NoCompression);
                using Stream s = me.Open();
                s.Write(mime);
            }

            foreach ((string name, byte[] data) in entries)
            {
                if (storeMimetypeFirst && string.Equals(name, "mimetype", StringComparison.Ordinal))
                    continue;
                if (!storeMimetypeFirst && string.Equals(name, "mimetype", StringComparison.Ordinal))
                    continue;
                ZipArchiveEntry e = dst.CreateEntry(name, CompressionLevel.Fastest);
                using Stream s = e.Open();
                s.Write(data);
            }

            if (!storeMimetypeFirst && entries.TryGetValue("mimetype", out byte[]? trailingMime))
            {
                ZipArchiveEntry me = dst.CreateEntry("mimetype", compressMimetype ? CompressionLevel.Optimal : CompressionLevel.NoCompression);
                using Stream s = me.Open();
                s.Write(trailingMime);
            }
        }
        return dstMs.ToArray();
    }

    private static byte[] InjectLocalHeaderExtraFieldOnFirstEntry(byte[] zipBytes, byte[] extraField)
    {
        // Patch LFH at offset 0: extra field length is uint16 at offset 28, file name length at offset 26.
        ushort nameLen = BinaryPrimitives.ReadUInt16LittleEndian(zipBytes.AsSpan(26, 2));
        ushort oldExtraLen = BinaryPrimitives.ReadUInt16LittleEndian(zipBytes.AsSpan(28, 2));
        int insertAt = 30 + nameLen + oldExtraLen;

        byte[] patched = new byte[zipBytes.Length + extraField.Length];
        zipBytes.AsSpan(0, insertAt).CopyTo(patched);
        extraField.CopyTo(patched.AsSpan(insertAt));
        zipBytes.AsSpan(insertAt).CopyTo(patched.AsSpan(insertAt + extraField.Length));
        BinaryPrimitives.WriteUInt16LittleEndian(patched.AsSpan(28, 2), (ushort)(oldExtraLen + extraField.Length));

        // Update CD offset in EOCD (last 22 bytes, offset +16) and shift local header offsets of entries 1..N.
        int eocd = patched.Length - 22;
        uint oldCdOffset = BinaryPrimitives.ReadUInt32LittleEndian(patched.AsSpan(eocd + 16, 4));
        uint newCdOffset = (uint)(oldCdOffset + extraField.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(patched.AsSpan(eocd + 16, 4), newCdOffset);

        int cdPos = (int)newCdOffset;
        int entryIndex = 0;
        while (cdPos + 46 <= eocd && BinaryPrimitives.ReadUInt32LittleEndian(patched.AsSpan(cdPos, 4)) == 0x02014B50u)
        {
            if (entryIndex > 0)
            {
                uint oldLfh = BinaryPrimitives.ReadUInt32LittleEndian(patched.AsSpan(cdPos + 42, 4));
                BinaryPrimitives.WriteUInt32LittleEndian(patched.AsSpan(cdPos + 42, 4), (uint)(oldLfh + extraField.Length));
            }
            ushort fnLen = BinaryPrimitives.ReadUInt16LittleEndian(patched.AsSpan(cdPos + 28, 2));
            ushort exLen = BinaryPrimitives.ReadUInt16LittleEndian(patched.AsSpan(cdPos + 30, 2));
            ushort cmLen = BinaryPrimitives.ReadUInt16LittleEndian(patched.AsSpan(cdPos + 32, 2));
            cdPos += 46 + fnLen + exLen + cmLen;
            entryIndex++;
        }
        return patched;
    }

    private static byte[] BuildZipWithDuplicateEntry(byte[] sourceZip, string copyFrom, string duplicateName)
    {
        byte[] content;
        using var srcMs = new MemoryStream(sourceZip);
        using (var src = new ZipArchive(srcMs, ZipArchiveMode.Read))
        {
            using Stream es = src.GetEntry(copyFrom)!.Open();
            using var ems = new MemoryStream();
            es.CopyTo(ems);
            content = ems.ToArray();
        }

        using var copyMs = new MemoryStream();
        copyMs.Write(sourceZip);
        copyMs.Position = 0;
        using (var dst = new ZipArchive(copyMs, ZipArchiveMode.Update, leaveOpen: true))
        {
            ZipArchiveEntry dup = dst.CreateEntry(duplicateName);
            using Stream s = dup.Open();
            s.Write(content);
        }
        return copyMs.ToArray();
    }

    private static byte[] BuildZipWithRawEntry(string firstEntry, string firstContent, string secondEntry, byte[] secondContent, uint externalAttrs)
    {
        using var ms = new MemoryStream();
        using (var dst = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            ZipArchiveEntry e1 = dst.CreateEntry(firstEntry, CompressionLevel.NoCompression);
            using (Stream s1 = e1.Open())
                s1.Write(Encoding.ASCII.GetBytes(firstContent));

            ZipArchiveEntry e2 = dst.CreateEntry(secondEntry, CompressionLevel.NoCompression);
            e2.ExternalAttributes = unchecked((int)externalAttrs);
            using (Stream s2 = e2.Open())
                s2.Write(secondContent);
        }
        return ms.ToArray();
    }

    [Test]
    public async Task MultipleNonCanonicalOrder_BLTA_Signatures_VerifyWithoutExhaustingZipBudget()
    {
        using var pki = new SyntheticPki();
        XmlSigningCredentials creds = XmlSigningCredentials.FromRsa(pki.SignerRsa, pki.SignerRsaCert);
        var signerTrust = new PinnedCertificateTrustPolicy([pki.SignerRsaCert], enforceValidityWindow: false);
        var tsaTrust = new PinnedCertificateTrustPolicy([pki.TsaCert], enforceValidityWindow: false);
        var caTrust = new PinnedCertificateTrustPolicy([pki.CaCert], enforceValidityWindow: false);

        byte[] mediumPayload = new byte[128 * 1024];
        RandomNumberGenerator.Fill(mediumPayload);
        AsicEntryInput[] entries =
        [
            new AsicEntryInput("invoice.xml", mediumPayload, "application/octet-stream", CompressionLevel.NoCompression),
            new AsicEntryInput("attachments/receipt.pdf", SamplePdf, "application/pdf", CompressionLevel.NoCompression),
        ];
        byte[] manifestBytes = AsicManifestCodec.WriteManifest(entries, AsicConstants.AsicEMediaType, AsicLimits.Default);

        XadesSigningOptions MakeSignOpts(string suffix) => new()
        {
            Level = XadesLevel.BaselineLTA,
            Packaging = XadesPackaging.Detached,
            SignatureId = "sig-" + suffix,
            SignatureValueId = "sigval-" + suffix,
            SignedPropertiesId = "sp-" + suffix,
            SigningTimeUtc = pki.BaseTimeUtc,
            TimestampClient = pki.CreateOfflineTsaClient(),
            RevocationProvider = pki.CreateOfflineRevocationProvider(),
        };

        // Order A (non-canonical): receipt.pdf, invoice.xml, manifest.xml
        byte[] sig1 = await XadesSigner.SignDetachedAsync(
        [
            XmlDetachedResource.FromBinary("attachments/receipt.pdf", SamplePdf),
            XmlDetachedResource.FromBinary("invoice.xml", mediumPayload),
            XmlDetachedResource.FromBinary(AsicConstants.ManifestEntryPath, manifestBytes),
        ], creds, MakeSignOpts("1"));

        // Order B (distinct non-canonical): manifest.xml, receipt.pdf, invoice.xml
        byte[] sig2 = await XadesSigner.SignDetachedAsync(
        [
            XmlDetachedResource.FromBinary(AsicConstants.ManifestEntryPath, manifestBytes),
            XmlDetachedResource.FromBinary("attachments/receipt.pdf", SamplePdf),
            XmlDetachedResource.FromBinary("invoice.xml", mediumPayload),
        ], creds, MakeSignOpts("2"));

        // Order A again (coalesces with sig1 into a single pass)
        byte[] sig3 = await XadesSigner.SignDetachedAsync(
        [
            XmlDetachedResource.FromBinary("attachments/receipt.pdf", SamplePdf),
            XmlDetachedResource.FromBinary("invoice.xml", mediumPayload),
            XmlDetachedResource.FromBinary(AsicConstants.ManifestEntryPath, manifestBytes),
        ], creds, MakeSignOpts("3"));

        using var ms = new MemoryStream();
        using (XmlZipPackageWriter writer = XmlZipPackageWriter.Create(ms, leaveOpen: true))
        {
            writer.WriteStoredFirstEntry(AsicConstants.AsicEMediaType);
            writer.AddEntry("invoice.xml", mediumPayload, CompressionLevel.NoCompression);
            writer.AddEntry("attachments/receipt.pdf", SamplePdf, CompressionLevel.NoCompression);
            writer.AddEntry(AsicConstants.ManifestEntryPath, manifestBytes, CompressionLevel.NoCompression);
            writer.AddEntry("META-INF/signatures.xml", AsicSignaturesXmlCodec.WrapSignatures([sig1], AsicLimits.Default));
            writer.AddEntry("META-INF/signatures-2.xml", AsicSignaturesXmlCodec.WrapSignatures([sig2], AsicLimits.Default));
            writer.AddEntry("META-INF/signatures-3.xml", AsicSignaturesXmlCodec.WrapSignatures([sig3], AsicLimits.Default));
            writer.Finish();
        }
        ms.Position = 0;

        var tightLimits = new AsicLimits { MaxTotalBytes = 160 * 1024 };
        using AsicContainerReader reader = AsicContainerReader.Open(
            ms,
            new AsicVerificationOptions
            {
                ExpectedKind = AsicContainerKind.AsicE,
                MinimumLevel = XadesLevel.BaselineLTA,
                TimestampTrustPolicy = tsaTrust,
                RevocationTrustPolicy = caTrust,
                EvaluationTimeUtc = pki.BaseTimeUtc,
                Limits = tightLimits,
            },
            leaveOpen: true);

        AsicVerificationResult result = reader.Verify(signerTrust);
        result.SignatureResults.Count.ShouldBe(3);
        result.SignatureResults.ShouldAllMatch(r => r.VerifiedLevel.ShouldBe(XadesLevel.BaselineLTA));
        reader.ReadVerifiedEntryBytes("invoice.xml").Length.ShouldBe(mediumPayload.Length);
    }

    [Test]
    public void AsicLimits_ToXadesLimits_AlignsMaxDecodedWithMaxSignatureFileBytes()
    {
        const int customSigLimit = 64 * 1024;
        var asicLimits = new AsicLimits { MaxSignatureFileBytes = customSigLimit };
        XadesLimits xadesLimits = asicLimits.ToXadesLimits();

        xadesLimits.MaxInputBytes.ShouldBe(customSigLimit);
        xadesLimits.MaxDecodedCharacters.ShouldBe(customSigLimit);
        xadesLimits.MaxDecodedBase64Bytes.ShouldBe(customSigLimit);
        xadesLimits.MaxExpandedCanonicalBytes.ShouldBe(customSigLimit);
    }

    [Test]
    public async Task DirectoryEntries_AllowMetaInfAndManifestParents_RejectUnexpectedDirectories()
    {
        using var pki = new SyntheticPki();
        XmlSigningCredentials creds = XmlSigningCredentials.FromRsa(pki.SignerRsa, pki.SignerRsaCert);
        var signerTrust = new PinnedCertificateTrustPolicy([pki.SignerRsaCert], enforceValidityWindow: false);

        // ASiC-S: allow META-INF/, reject sub/
        using var asicsMs = new MemoryStream();
        await AsicContainerWriter.CreateAndSignAsync(
            asicsMs,
            [new AsicEntryInput("invoice.xml", SampleXml, "application/xml")],
            creds,
            new AsicSigningOptions { Kind = AsicContainerKind.AsicS, SigningTimeUtc = pki.BaseTimeUtc },
            leaveOpen: true);
        byte[] asicsBytes = asicsMs.ToArray();

        byte[] asicsWithMetaInf = AppendStoredDirectoryEntries(asicsBytes, "META-INF/");
        using (var ms = new MemoryStream(asicsWithMetaInf))
        {
            AsicVerificationResult ok = AsicContainerReader.Verify(ms, signerTrust, new AsicVerificationOptions { ExpectedKind = AsicContainerKind.AsicS, EvaluationTimeUtc = pki.BaseTimeUtc });
            ok.Kind.ShouldBe(AsicContainerKind.AsicS);
        }

        byte[] asicsWithSub = AppendStoredDirectoryEntries(asicsBytes, "META-INF/", "sub/");
        using (var ms = new MemoryStream(asicsWithSub))
        {
            AsicException ex = ShouldlyTestExtensions.ShouldThrowExact<AsicException>(() => AsicContainerReader.Verify(ms, signerTrust, new AsicVerificationOptions { ExpectedKind = AsicContainerKind.AsicS, EvaluationTimeUtc = pki.BaseTimeUtc }));
            ex.FailureCode.ShouldBe("CXML_ASIC_UNEXPECTED_DIRECTORY");
        }

        // ASiC-E: allow META-INF/ and parent dir of manifest entries, reject orphan dir
        using var asiceMs = new MemoryStream();
        await AsicContainerWriter.CreateAndSignAsync(
            asiceMs,
            [
                new AsicEntryInput("invoice.xml", SampleXml, "application/xml"),
                new AsicEntryInput("attachments/nested/receipt.pdf", SamplePdf, "application/pdf"),
            ],
            creds,
            new AsicSigningOptions { Kind = AsicContainerKind.AsicE, SigningTimeUtc = pki.BaseTimeUtc },
            leaveOpen: true);
        byte[] asiceBytes = asiceMs.ToArray();

        byte[] asiceValidDirs = AppendStoredDirectoryEntries(asiceBytes, "META-INF/", "attachments/", "attachments/nested/");
        using (var ms = new MemoryStream(asiceValidDirs))
        {
            AsicVerificationResult ok = AsicContainerReader.Verify(ms, signerTrust, new AsicVerificationOptions { ExpectedKind = AsicContainerKind.AsicE, EvaluationTimeUtc = pki.BaseTimeUtc });
            ok.Kind.ShouldBe(AsicContainerKind.AsicE);
        }

        byte[] asiceOrphanDir = AppendStoredDirectoryEntries(asiceBytes, "META-INF/", "orphan/");
        using (var ms = new MemoryStream(asiceOrphanDir))
        {
            AsicException ex = ShouldlyTestExtensions.ShouldThrowExact<AsicException>(() => AsicContainerReader.Verify(ms, signerTrust, new AsicVerificationOptions { ExpectedKind = AsicContainerKind.AsicE, EvaluationTimeUtc = pki.BaseTimeUtc }));
            ex.FailureCode.ShouldBe("CXML_ASIC_UNEXPECTED_DIRECTORY");
        }
    }

    [Test]
    public async Task Verify_RejectsEmptyReferenceUri_AsAsicException()
    {
        using var pki = new SyntheticPki();
        XmlSigningCredentials creds = XmlSigningCredentials.FromRsa(pki.SignerRsa, pki.SignerRsaCert);
        var signerTrust = new PinnedCertificateTrustPolicy([pki.SignerRsaCert], enforceValidityWindow: false);
        byte[] validAsicE = await CreateValidAsicBytesAsync(AsicContainerKind.AsicE, creds);

        byte[] tampered = RewriteRawZip(validAsicE, entries =>
        {
            string xml = Encoding.UTF8.GetString(entries[AsicConstants.DefaultSignaturesEntryPath]);
            entries[AsicConstants.DefaultSignaturesEntryPath] = Encoding.UTF8.GetBytes(
                xml.Replace("URI=\"invoice.xml\"", "URI=\"\"", StringComparison.Ordinal));
        }, storeMimetypeFirst: true);

        using var ms = new MemoryStream(tampered);
        AsicException ex = ShouldlyTestExtensions.ShouldThrowExact<AsicException>(() => AsicContainerReader.Verify(ms, signerTrust));
        ex.FailureCode.ShouldBe("CXML_XADES_INVALID_REF_URI");
    }

    private static byte[] AppendStoredDirectoryEntries(byte[] sourceZip, params string[] dirNames)
    {
        // Parse original entries while preserving exact stored-first mimetype bytes and appending zero-byte stored dirs.
        var files = new List<(string Name, byte[] Data, CompressionLevel Level)>();
        using (var srcMs = new MemoryStream(sourceZip))
        using (var src = new ZipArchive(srcMs, ZipArchiveMode.Read))
        {
            foreach (ZipArchiveEntry e in src.Entries)
            {
                using Stream es = e.Open();
                using var ems = new MemoryStream();
                es.CopyTo(ems);
                files.Add((e.FullName, ems.ToArray(), string.Equals(e.FullName, "mimetype", StringComparison.Ordinal) ? CompressionLevel.NoCompression : CompressionLevel.Fastest));
            }
        }

        using var ms = new MemoryStream();
        var cdRecords = new List<(byte[] NameBytes, uint CompSize, uint UncompSize, uint Crc32, ushort Method, uint LocalOffset)>();
        Span<byte> lfh = stackalloc byte[30];
        foreach ((string name, byte[] data, CompressionLevel level) in files)
        {
            byte[] nameBytes = Encoding.UTF8.GetBytes(name);
            uint localOffset = (uint)ms.Position;
            byte[] payload;
            ushort method;
            if (level == CompressionLevel.NoCompression)
            {
                payload = data;
                method = 0;
            }
            else
            {
                using var cms = new MemoryStream();
                using (var ds = new DeflateStream(cms, level, leaveOpen: true))
                    ds.Write(data);
                payload = cms.ToArray();
                method = 8;
            }

            uint crc = ComputeCrc32(data);
            lfh.Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(lfh[0..], 0x04034B50u);
            BinaryPrimitives.WriteUInt16LittleEndian(lfh[4..], 20);
            BinaryPrimitives.WriteUInt16LittleEndian(lfh[6..], 0x0800);
            BinaryPrimitives.WriteUInt16LittleEndian(lfh[8..], method);
            BinaryPrimitives.WriteUInt32LittleEndian(lfh[14..], crc);
            BinaryPrimitives.WriteUInt32LittleEndian(lfh[18..], (uint)payload.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(lfh[22..], (uint)data.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(lfh[26..], (ushort)nameBytes.Length);
            ms.Write(lfh);
            ms.Write(nameBytes);
            ms.Write(payload);
            cdRecords.Add((nameBytes, (uint)payload.Length, (uint)data.Length, crc, method, localOffset));
        }

        foreach (string dir in dirNames)
        {
            byte[] nameBytes = Encoding.UTF8.GetBytes(dir);
            uint localOffset = (uint)ms.Position;
            lfh.Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(lfh[0..], 0x04034B50u);
            BinaryPrimitives.WriteUInt16LittleEndian(lfh[4..], 20);
            BinaryPrimitives.WriteUInt16LittleEndian(lfh[6..], 0x0800);
            BinaryPrimitives.WriteUInt16LittleEndian(lfh[26..], (ushort)nameBytes.Length);
            ms.Write(lfh);
            ms.Write(nameBytes);
            cdRecords.Add((nameBytes, 0u, 0u, 0u, 0, localOffset));
        }

        uint cdOffset = (uint)ms.Position;
        Span<byte> cd = stackalloc byte[46];
        foreach ((byte[] nameBytes, uint compSize, uint uncompSize, uint crc, ushort method, uint localOffset) in cdRecords)
        {
            cd.Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(cd[0..], 0x02014B50u);
            BinaryPrimitives.WriteUInt16LittleEndian(cd[4..], 20);
            BinaryPrimitives.WriteUInt16LittleEndian(cd[6..], 20);
            BinaryPrimitives.WriteUInt16LittleEndian(cd[8..], 0x0800);
            BinaryPrimitives.WriteUInt16LittleEndian(cd[10..], method);
            BinaryPrimitives.WriteUInt32LittleEndian(cd[14..], crc);
            BinaryPrimitives.WriteUInt32LittleEndian(cd[20..], compSize);
            BinaryPrimitives.WriteUInt32LittleEndian(cd[24..], uncompSize);
            BinaryPrimitives.WriteUInt16LittleEndian(cd[28..], (ushort)nameBytes.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(cd[42..], localOffset);
            ms.Write(cd);
            ms.Write(nameBytes);
        }

        uint cdSize = (uint)ms.Position - cdOffset;
        Span<byte> eocd = stackalloc byte[22];
        eocd.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(eocd[0..], 0x06054B50u);
        BinaryPrimitives.WriteUInt16LittleEndian(eocd[8..], (ushort)cdRecords.Count);
        BinaryPrimitives.WriteUInt16LittleEndian(eocd[10..], (ushort)cdRecords.Count);
        BinaryPrimitives.WriteUInt32LittleEndian(eocd[12..], cdSize);
        BinaryPrimitives.WriteUInt32LittleEndian(eocd[16..], cdOffset);
        ms.Write(eocd);
        return ms.ToArray();
    }

    [Test]
    public void AsicSignaturesXmlCodec_ExtractStandalone_InheritedNamespaceWithSpecialChars_EscapedViaUtf8XmlWriter()
    {
        byte[] wrapper = Encoding.UTF8.GetBytes(
            """<?xml version="1.0" encoding="utf-8"?><asic:XAdESSignatures xmlns:asic="http://uri.etsi.org/02918/v1.2.1#" xmlns:ds="http://www.w3.org/2000/09/xmldsig#" xmlns:ext="urn:example:a&amp;b&gt;c"><ds:Signature Id="S1"><ds:Object><ext:Meta>ok</ext:Meta></ds:Object></ds:Signature></asic:XAdESSignatures>""");

        IReadOnlyList<ReadOnlyMemory<byte>> extracted = AsicSignaturesXmlCodec.ExtractSignatures(
            wrapper,
            AsicConstants.DefaultSignaturesEntryPath,
            AsicLimits.Default);

        ReadOnlyMemory<byte> sigBytes = extracted.ShouldHaveSingleItem();
        string sigXml = Encoding.UTF8.GetString(sigBytes.Span);
        sigXml.ShouldContain("xmlns:ds=\"http://www.w3.org/2000/09/xmldsig#\"",Shouldly.Case.Sensitive);
        sigXml.ShouldContain("xmlns:ext=\"urn:example:a&amp;b&gt;c\"",Shouldly.Case.Sensitive);
        sigXml.ShouldNotContain("xmlns:asic=",Shouldly.Case.Sensitive);

        using var doc = CoreXml.Dom.XmlDocument.Parse(sigBytes.Span);
        doc.RootElement.LocalName.ShouldBe("Signature");
        doc.RootElement.NamespaceUri.ShouldBe("http://www.w3.org/2000/09/xmldsig#");
    }

    private static uint ComputeCrc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFFu;
        for (int i = 0; i < data.Length; i++)
        {
            crc ^= data[i];
            for (int b = 0; b < 8; b++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }
        return ~crc;
    }

    private sealed class NonSeekableMemoryStream(byte[] data) : Stream
    {
        private int _pos;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = Math.Min(count, data.Length - _pos);
            if (n <= 0) return 0;
            data.AsSpan(_pos, n).CopyTo(buffer.AsSpan(offset, n));
            _pos += n;
            return n;
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int n = Math.Min(buffer.Length, data.Length - _pos);
            if (n <= 0) return ValueTask.FromResult(0);
            data.AsSpan(_pos, n).CopyTo(buffer.Span);
            _pos += n;
            return ValueTask.FromResult(n);
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
