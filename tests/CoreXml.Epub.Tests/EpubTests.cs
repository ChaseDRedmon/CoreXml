using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.Cryptography;
using CoreXml.Linking;
using CoreXml.Packaging.Zip;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Epub.Tests;

public sealed class EpubTests
{
    private const string DefaultContainerXml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
          <rootfiles>
            <rootfile full-path="EPUB/package.opf" media-type="application/oebps-package+xml"/>
          </rootfiles>
        </container>
        """;

    private const string DefaultOpf = """
        <?xml version="1.0" encoding="UTF-8"?>
        <package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="uid" xml:lang="en">
          <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
            <dc:identifier id="uid">urn:uuid:12345678-1234-1234-1234-1234567890ab</dc:identifier>
            <dc:title>Synthetic EPUB 3.3 Sample</dc:title>
            <dc:language>en</dc:language>
            <meta property="dcterms:modified">2026-01-01T00:00:00Z</meta>
            <meta property="dcterms:conformsTo">http://www.idpf.org/epub/a11y/accessibility-20230125.html#wcag-aa</meta>
            <meta property="schema:accessMode">textual</meta>
            <meta property="schema:accessModeSufficient">textual</meta>
            <meta property="schema:accessibilityFeature">structuralNavigation</meta>
            <meta property="schema:accessibilityHazard">none</meta>
            <meta property="schema:accessibilitySummary">Complete synthetic accessible EPUB 3.3 fixture.</meta>
            <meta property="a11y:certifiedBy">Synthetic Accessibility Lab</meta>
            <meta property="a11y:certifierCredential">https://example.invalid/cred</meta>
          </metadata>
          <manifest>
            <item id="nav" href="nav.xhtml" media-type="application/xhtml+xml" properties="nav"/>
            <item id="ch1" href="ch1.xhtml" media-type="application/xhtml+xml" media-overlay="mo1"/>
            <item id="mo1" href="ch1.smil" media-type="application/smil+xml"/>
            <item id="aud1" href="audio/ch1.mp3" media-type="audio/mpeg"/>
          </manifest>
          <spine>
            <itemref idref="ch1"/>
          </spine>
        </package>
        """;

    private const string DefaultNav = """
        <?xml version="1.0" encoding="UTF-8"?>
        <html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops" xml:lang="en">
          <head><title>Table of Contents</title></head>
          <body>
            <nav epub:type="toc">
              <ol>
                <li><a href="ch1.xhtml">Chapter 1</a></li>
              </ol>
            </nav>
          </body>
        </html>
        """;

    private const string DefaultChapter = """
        <?xml version="1.0" encoding="UTF-8"?>
        <html xmlns="http://www.w3.org/1999/xhtml" xml:lang="en">
          <head><title>Chapter 1</title></head>
          <body><p>Hello EPUB 3.3.</p></body>
        </html>
        """;

    private const string DefaultSmil = """
        <?xml version="1.0" encoding="UTF-8"?>
        <smil xmlns="http://www.w3.org/ns/SMIL" xmlns:epub="http://www.idpf.org/2007/ops" version="3.0">
          <body>
            <seq id="s1" epub:textref="ch1.xhtml">
              <par id="p1">
                <text src="ch1.xhtml#p1"/>
                <audio src="audio/ch1.mp3" clipBegin="0s" clipEnd="1s"/>
              </par>
            </seq>
          </body>
        </smil>
        """;

    [Test]
    public void ValidEpub33_PassesValidationAndAccessibility11()
    {
        using MemoryStream stream = BuildEpub(entries =>
        {
            entries["META-INF/container.xml"] = Encoding.UTF8.GetBytes(DefaultContainerXml);
            entries["EPUB/package.opf"] = Encoding.UTF8.GetBytes(DefaultOpf);
            entries["EPUB/nav.xhtml"] = Encoding.UTF8.GetBytes(DefaultNav);
            entries["EPUB/ch1.xhtml"] = Encoding.UTF8.GetBytes(DefaultChapter);
            entries["EPUB/ch1.smil"] = Encoding.UTF8.GetBytes(DefaultSmil);
            entries["EPUB/audio/ch1.mp3"] = [0x49, 0x44, 0x33, 0x03];
        });

        using EpubPackage pkg = EpubPackage.Open(stream);
        EpubValidationResult result = EpubValidator.Validate(pkg, new EpubValidationOptions
        {
            RequireAccessibilityMetadata = true,
            RequireAccessibilityCertification = true,
        });

        result.IsValid.ShouldBeTrue(string.Join("; ", result.Diagnostics));
        result.AccessibilityReport.IsConformant.ShouldBeTrue();
        result.AccessibilityReport.Languages[0].ShouldBe("en");
        result.AccessibilityReport.Title.ShouldBe("Synthetic EPUB 3.3 Sample");
        result.AccessibilityReport.HasNavigationDocument.ShouldBeTrue();
        result.AccessibilityReport.HasNavTitle.ShouldBeTrue();
        result.AccessibilityReport.CertifiedBy.Contains("Synthetic Accessibility Lab", StringComparer.Ordinal).ShouldBeTrue();
        result.RequiresDownstreamHtmlSanitizationAndCsp.ShouldBeTrue();
        result.Diagnostics.Any(d => string.Equals(d.Code, "EPUB_CONTENT_REQUIRES_DOWNSTREAM_CSP", StringComparison.Ordinal)).ShouldBeTrue();
    }

    [Test]
    public async Task SignaturesXml_ModernRsaSha256_VerifiesAndDetectsTampering()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        using RSA rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=epub-signer.example.invalid", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        using X509Certificate2 cert = req.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));

        byte[] opfBytes = Encoding.UTF8.GetBytes(DefaultOpf);
        byte[] navBytes = Encoding.UTF8.GetBytes(DefaultNav);

        byte[] dsSig = await XmlStreamingSignature.SignDetachedAsync(
            [
                XmlDetachedResource.FromBinary("EPUB/package.opf", opfBytes),
                XmlDetachedResource.FromBinary("EPUB/nav.xhtml", navBytes),
            ],
            XmlSigningCredentials.FromCertificate(cert));

        string sigContainer =
            "<signatures xmlns=\"urn:oasis:names:tc:opendocument:xmlns:container\">"
            + Encoding.UTF8.GetString(dsSig)
            + "</signatures>";

        using MemoryStream validStream = BuildEpub(entries =>
        {
            entries["META-INF/container.xml"] = Encoding.UTF8.GetBytes(DefaultContainerXml);
            entries["META-INF/signatures.xml"] = Encoding.UTF8.GetBytes(sigContainer);
            entries["EPUB/package.opf"] = opfBytes;
            entries["EPUB/nav.xhtml"] = navBytes;
            entries["EPUB/ch1.xhtml"] = Encoding.UTF8.GetBytes(DefaultChapter);
            entries["EPUB/ch1.smil"] = Encoding.UTF8.GetBytes(DefaultSmil);
            entries["EPUB/audio/ch1.mp3"] = [0x49, 0x44, 0x33, 0x03];
        });

        using (EpubPackage pkg = EpubPackage.Open(validStream))
        {
            // Missing trust policy must fail closed.
            EpubValidationResult noTrust = EpubValidator.Validate(pkg);
            noTrust.IsValid.ShouldBeFalse();
            noTrust.Diagnostics.Any(d => string.Equals(d.Code, "EPUB_SIG_TRUST_POLICY_MISSING", StringComparison.Ordinal)).ShouldBeTrue();

            // Valid pinned cert verifies cleanly via both sync and async paths.
            EpubValidationResult okSync = EpubValidator.Validate(pkg, new EpubValidationOptions
            {
                SignerTrustPolicy = new PinnedCertificateTrustPolicy([cert]),
            });
            okSync.IsValid.ShouldBeTrue(string.Join("; ", okSync.Diagnostics));
            okSync.VerifiedSignatureCount.ShouldBe(1);

            EpubValidationResult ok = await EpubValidator.ValidateAsync(pkg, new EpubValidationOptions
            {
                SignerTrustPolicy = new PinnedCertificateTrustPolicy([cert]),
            });
            ok.IsValid.ShouldBeTrue(string.Join("; ", ok.Diagnostics));
            ok.VerifiedSignatureCount.ShouldBe(1);
        }

        // Tamper with nav.xhtml -> verification must fail closed.
        using MemoryStream tamperedStream = BuildEpub(entries =>
        {
            entries["META-INF/container.xml"] = Encoding.UTF8.GetBytes(DefaultContainerXml);
            entries["META-INF/signatures.xml"] = Encoding.UTF8.GetBytes(sigContainer);
            entries["EPUB/package.opf"] = opfBytes;
            entries["EPUB/nav.xhtml"] = Encoding.UTF8.GetBytes(DefaultNav.Replace("Chapter 1", "Tampered", StringComparison.Ordinal));
            entries["EPUB/ch1.xhtml"] = Encoding.UTF8.GetBytes(DefaultChapter);
            entries["EPUB/ch1.smil"] = Encoding.UTF8.GetBytes(DefaultSmil);
            entries["EPUB/audio/ch1.mp3"] = [0x49, 0x44, 0x33, 0x03];
        });

        using (EpubPackage tamperedPkg = EpubPackage.Open(tamperedStream))
        {
            EpubValidationResult tampered = EpubValidator.Validate(tamperedPkg, new EpubValidationOptions
            {
                SignerTrustPolicy = new PinnedCertificateTrustPolicy([cert]),
            });
            tampered.IsValid.ShouldBeFalse();
            tampered.Diagnostics.Any(d => string.Equals(d.Code, "EPUB_SIG_VERIFICATION_FAILED", StringComparison.Ordinal)).ShouldBeTrue();
        }
    }

    [Test]
    public async Task StrictClassicalSignatureProfile_MetadataAndEnforcement()
    {
        PropertyInfo defaultProp = typeof(EpubValidator).GetProperty(nameof(EpubValidator.DefaultSignatureProfile), BindingFlags.Public | BindingFlags.Static)!;
        XmlAlgorithmLifecycleAttribute? attr = defaultProp.GetCustomAttribute<XmlAlgorithmLifecycleAttribute>();
        attr.ShouldNotBeNull();
        attr!.Stage.ShouldBe(XmlCryptoLifecycleStage.Deprecated);
        attr.SecurityTier.ShouldBe(XmlAlgorithmSecurityTier.LegacyCompat);
        attr.Replacement.ShouldBe(nameof(EpubValidator.StrictClassicalSignatureProfile));
        attr.TargetEvictionVersion.ShouldBe("2.0");

        XmlSignatureProfile strict = EpubValidator.StrictClassicalSignatureProfile;
        strict.MinimumRsaKeySizeBits.ShouldBe(3072);
        strict.KeyConstraints.IsEcCurveAllowed(XmlEcCurve.NistP256).ShouldBeFalse();
        strict.KeyConstraints.IsEcCurveAllowed(XmlEcCurve.NistP384).ShouldBeTrue();
        strict.AllowedDigestAlgorithms.ShouldNotContain(XmlDigestAlgorithm.Sha256);

        DateTimeOffset now = DateTimeOffset.UtcNow;
        byte[] opfBytes = Encoding.UTF8.GetBytes(DefaultOpf);
        byte[] navBytes = Encoding.UTF8.GetBytes(DefaultNav);

        async Task<MemoryStream> BuildSignedAsync(XmlSigningCredentials creds, XmlSigningOptions signOpts)
        {
            byte[] dsSig = await XmlStreamingSignature.SignDetachedAsync(
                [
                    XmlDetachedResource.FromBinary("EPUB/package.opf", opfBytes),
                    XmlDetachedResource.FromBinary("EPUB/nav.xhtml", navBytes),
                ],
                creds,
                signOpts);
            string sigContainer =
                "<signatures xmlns=\"urn:oasis:names:tc:opendocument:xmlns:container\">"
                + Encoding.UTF8.GetString(dsSig)
                + "</signatures>";
            return BuildEpub(entries =>
            {
                entries["META-INF/container.xml"] = Encoding.UTF8.GetBytes(DefaultContainerXml);
                entries["META-INF/signatures.xml"] = Encoding.UTF8.GetBytes(sigContainer);
                entries["EPUB/package.opf"] = opfBytes;
                entries["EPUB/nav.xhtml"] = navBytes;
                entries["EPUB/ch1.xhtml"] = Encoding.UTF8.GetBytes(DefaultChapter);
                entries["EPUB/ch1.smil"] = Encoding.UTF8.GetBytes(DefaultSmil);
                entries["EPUB/audio/ch1.mp3"] = [0x49, 0x44, 0x33, 0x03];
            });
        }

        using RSA rsa3072 = RSA.Create(3072);
        var req3072 = new CertificateRequest("CN=epub-rsa3072", rsa3072, HashAlgorithmName.SHA384, RSASignaturePadding.Pss);
        req3072.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        using X509Certificate2 cert3072 = req3072.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));

        using (MemoryStream stream3072 = await BuildSignedAsync(
            XmlSigningCredentials.FromCertificate(cert3072),
            new XmlSigningOptions { Profile = strict, SignatureAlgorithm = XmlSignatureAlgorithm.RsaPssSha384, DigestAlgorithm = XmlDigestAlgorithm.Sha384 }))
        using (EpubPackage pkg = EpubPackage.Open(stream3072))
        {
            EpubValidationResult ok = EpubValidator.Validate(pkg, new EpubValidationOptions
            {
                SignatureProfile = strict,
                SignerTrustPolicy = new PinnedCertificateTrustPolicy([cert3072]),
            });
            ok.IsValid.ShouldBeTrue(string.Join("; ", ok.Diagnostics));
            ok.VerifiedSignatureCount.ShouldBe(1);
        }

        // RSA-2048 rejected by StrictClassicalSignatureProfile.
        using RSA rsa2048 = RSA.Create(2048);
        var req2048 = new CertificateRequest("CN=epub-rsa2048", rsa2048, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req2048.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        using X509Certificate2 cert2048 = req2048.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));

        using (MemoryStream stream2048 = await BuildSignedAsync(
            XmlSigningCredentials.FromCertificate(cert2048),
            new XmlSigningOptions { Profile = EpubValidator.DefaultSignatureProfile }))
        using (EpubPackage pkg = EpubPackage.Open(stream2048))
        {
            EpubValidationResult bad = EpubValidator.Validate(pkg, new EpubValidationOptions
            {
                SignatureProfile = strict,
                SignerTrustPolicy = new PinnedCertificateTrustPolicy([cert2048]),
            });
            bad.IsValid.ShouldBeFalse();
        }

        // P-256 rejected by StrictClassicalSignatureProfile.
        using ECDsa ec256 = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req256 = new CertificateRequest("CN=epub-p256", ec256, HashAlgorithmName.SHA256);
        req256.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        using X509Certificate2 cert256 = req256.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));

        using (MemoryStream stream256 = await BuildSignedAsync(
            XmlSigningCredentials.FromCertificate(cert256),
            new XmlSigningOptions { Profile = EpubValidator.DefaultSignatureProfile, SignatureAlgorithm = XmlSignatureAlgorithm.EcdsaSha256 }))
        using (EpubPackage pkg = EpubPackage.Open(stream256))
        {
            EpubValidationResult bad = EpubValidator.Validate(pkg, new EpubValidationOptions
            {
                SignatureProfile = strict,
                SignerTrustPolicy = new PinnedCertificateTrustPolicy([cert256]),
            });
            bad.IsValid.ShouldBeFalse();
        }
    }
    [TestCase("http://www.w3.org/2001/04/xmlenc#aes128-cbc")]
    [TestCase("http://www.w3.org/2001/04/xmlenc#aes256-cbc")]
    [TestCase("http://www.w3.org/2001/04/xmlenc#tripledes-cbc")]
    [TestCase("http://www.w3.org/2001/04/xmlenc#rsa-1_5")]
    public void EncryptionXml_LegacyDrmAlgorithms_RejectedFailClosed(string legacyAlgorithm)
    {
        string encXml = $$"""
            <encryption xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
              <EncryptedData xmlns="http://www.w3.org/2001/04/xmlenc#">
                <EncryptionMethod Algorithm="{{legacyAlgorithm}}"/>
                <CipherData><CipherReference URI="EPUB/ch1.xhtml"/></CipherData>
              </EncryptedData>
            </encryption>
            """;

        using MemoryStream stream = BuildBasicEpub(extraEntries: new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["META-INF/encryption.xml"] = Encoding.UTF8.GetBytes(encXml),
        });

        using EpubPackage pkg = EpubPackage.Open(stream);
        EpubValidationResult result = EpubValidator.Validate(pkg);
        result.IsValid.ShouldBeFalse();
        result.Diagnostics.Any(d => string.Equals(d.Code, "EPUB_DRM_LEGACY_ALGORITHM_REJECTED", StringComparison.Ordinal)).ShouldBeTrue();
    }
    [TestCase("mimetype")]
    [TestCase("META-INF/container.xml")]
    [TestCase("META-INF/encryption.xml")]
    public void EncryptionXml_ForbiddenOcfTargets_NeverDecrypted(string forbiddenTarget)
    {
        string encXml = $$"""
            <encryption xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
              <EncryptedData xmlns="http://www.w3.org/2001/04/xmlenc#">
                <EncryptionMethod Algorithm="http://www.w3.org/2009/xmlenc11#aes256-gcm"/>
                <CipherData><CipherReference URI="{{forbiddenTarget}}"/></CipherData>
              </EncryptedData>
            </encryption>
            """;

        using MemoryStream stream = BuildBasicEpub(extraEntries: new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["META-INF/encryption.xml"] = Encoding.UTF8.GetBytes(encXml),
        });

        using EpubPackage pkg = EpubPackage.Open(stream);
        EpubValidationResult result = EpubValidator.Validate(pkg);
        result.IsValid.ShouldBeFalse();
        result.Diagnostics.Any(d => string.Equals(d.Code, "EPUB_ENC_FORBIDDEN_TARGET", StringComparison.Ordinal)).ShouldBeTrue();
    }

    [Test]
    public void EncryptionXml_DuplicateEncryptionMethodAndSecondForbiddenCipherRef_RejectedFailClosed()
    {
        // Legacy algorithm followed by font obfuscation URI must NOT bypass legacy DRM rejection.
        const string dupMethodXml = """
            <encryption xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
              <EncryptedData xmlns="http://www.w3.org/2001/04/xmlenc#">
                <EncryptionMethod Algorithm="http://www.w3.org/2001/04/xmlenc#aes128-cbc"/>
                <EncryptionMethod Algorithm="http://www.idpf.org/2008/embedding"/>
                <CipherData><CipherReference URI="EPUB/ch1.xhtml"/></CipherData>
              </EncryptedData>
            </encryption>
            """;

        using (MemoryStream stream = BuildBasicEpub(extraEntries: new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["META-INF/encryption.xml"] = Encoding.UTF8.GetBytes(dupMethodXml),
        }))
        {
            using EpubPackage pkg = EpubPackage.Open(stream);
            EpubValidationResult result = EpubValidator.Validate(pkg);
            result.IsValid.ShouldBeFalse();
            result.Diagnostics.Any(d => string.Equals(d.Code, "EPUB_ENC_DUPLICATE_ALGORITHM", StringComparison.Ordinal)).ShouldBeTrue();
            result.Diagnostics.Any(d => string.Equals(d.Code, "EPUB_DRM_LEGACY_ALGORITHM_REJECTED", StringComparison.Ordinal)).ShouldBeTrue();
        }

        // Duplicate CipherReference where the SECOND target is forbidden META-INF/container.xml.
        const string dupCipherRefXml = """
            <encryption xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
              <EncryptedData xmlns="http://www.w3.org/2001/04/xmlenc#">
                <EncryptionMethod Algorithm="http://www.w3.org/2009/xmlenc11#aes256-gcm"/>
                <CipherData>
                  <CipherReference URI="EPUB/ch1.xhtml"/>
                  <CipherReference URI="META-INF/container.xml"/>
                </CipherData>
              </EncryptedData>
            </encryption>
            """;

        using (MemoryStream stream = BuildBasicEpub(extraEntries: new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["META-INF/encryption.xml"] = Encoding.UTF8.GetBytes(dupCipherRefXml),
        }))
        {
            using EpubPackage pkg = EpubPackage.Open(stream);
            EpubValidationResult result = EpubValidator.Validate(pkg);
            result.IsValid.ShouldBeFalse();
            result.Diagnostics.Any(d => string.Equals(d.Code, "EPUB_ENC_DUPLICATE_CIPHER_REF", StringComparison.Ordinal)).ShouldBeTrue();
            result.Diagnostics.Any(d => string.Equals(d.Code, "EPUB_ENC_FORBIDDEN_TARGET", StringComparison.Ordinal)).ShouldBeTrue();
        }
    }

    [Test]
    public async Task SignaturesXml_AncestorDeclaredDsPrefix_VerifiesCleanly()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        using RSA rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=epub-prefix.example.invalid", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        using X509Certificate2 cert = req.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));

        byte[] opfBytes = Encoding.UTF8.GetBytes(DefaultOpf);
        string digestB64 = Convert.ToBase64String(SHA256.HashData(opfBytes));
        string certB64 = Convert.ToBase64String(cert.RawData);

        // Canonical exclusive form of <ds:SignedInfo> with ds prefix declared ONLY on <signatures>.
        string signedInfoInner =
            "<ds:CanonicalizationMethod Algorithm=\"http://www.w3.org/2001/10/xml-exc-c14n#\"></ds:CanonicalizationMethod>"
            + "<ds:SignatureMethod Algorithm=\"http://www.w3.org/2001/04/xmldsig-more#rsa-sha256\"></ds:SignatureMethod>"
            + "<ds:Reference URI=\"EPUB/package.opf\">"
            + "<ds:DigestMethod Algorithm=\"http://www.w3.org/2001/04/xmlenc#sha256\"></ds:DigestMethod>"
            + $"<ds:DigestValue>{digestB64}</ds:DigestValue>"
            + "</ds:Reference>";
        string canonicalSignedInfo =
            $"<ds:SignedInfo xmlns:ds=\"http://www.w3.org/2000/09/xmldsig#\">{signedInfoInner}</ds:SignedInfo>";
        string sigValB64 = Convert.ToBase64String(rsa.SignData(Encoding.UTF8.GetBytes(canonicalSignedInfo), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));

        string sigContainer =
            "<signatures xmlns=\"urn:oasis:names:tc:opendocument:xmlns:container\" xmlns:ds=\"http://www.w3.org/2000/09/xmldsig#\">"
            + "<ds:Signature>"
            + $"<ds:SignedInfo>{signedInfoInner}</ds:SignedInfo>"
            + $"<ds:SignatureValue>{sigValB64}</ds:SignatureValue>"
            + $"<ds:KeyInfo><ds:X509Data><ds:X509Certificate>{certB64}</ds:X509Certificate></ds:X509Data></ds:KeyInfo>"
            + "</ds:Signature>"
            + "</signatures>";

        using MemoryStream stream = BuildEpub(entries =>
        {
            entries["META-INF/container.xml"] = Encoding.UTF8.GetBytes(DefaultContainerXml);
            entries["META-INF/signatures.xml"] = Encoding.UTF8.GetBytes(sigContainer);
            entries["EPUB/package.opf"] = opfBytes;
            entries["EPUB/nav.xhtml"] = Encoding.UTF8.GetBytes(DefaultNav);
            entries["EPUB/ch1.xhtml"] = Encoding.UTF8.GetBytes(DefaultChapter);
            entries["EPUB/ch1.smil"] = Encoding.UTF8.GetBytes(DefaultSmil);
            entries["EPUB/audio/ch1.mp3"] = [0x49, 0x44, 0x33, 0x03];
        });

        using EpubPackage pkg = EpubPackage.Open(stream);
        EpubValidationResult ok = await EpubValidator.ValidateAsync(pkg, new EpubValidationOptions
        {
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([cert]),
        });
        ok.IsValid.ShouldBeTrue(string.Join("; ", ok.Diagnostics));
        ok.VerifiedSignatureCount.ShouldBe(1);
    }

    [Test]
    public void SvgSanitizer_InlineSvgWithAncestorDeclaredSvgAndXlinkPrefixes_StripsUnsafeContent()
    {
        const string xhtmlWithAncestorPrefixes = """
            <?xml version="1.0" encoding="UTF-8"?>
            <html xmlns="http://www.w3.org/1999/xhtml"
                  xmlns:svg="http://www.w3.org/2000/svg"
                  xmlns:xlink="http://www.w3.org/1999/xlink"
                  xml:lang="en">
              <head><title>Prefixed SVG</title></head>
              <body>
                <svg:svg viewBox="0 0 10 10">
                  <svg:script>alert(1)</svg:script>
                  <svg:a xlink:href="javascript:alert(2)"><svg:circle cx="5" cy="5" r="4"/></svg:a>
                </svg:svg>
              </body>
            </html>
            """;

        using MemoryStream stream = BuildBasicEpub(chapterOverride: xhtmlWithAncestorPrefixes);
        using EpubPackage pkg = EpubPackage.Open(stream);
        EpubValidationResult result = EpubValidator.Validate(pkg);

        result.IsValid.ShouldBeTrue(string.Join("; ", result.Diagnostics));
        result.SanitizedSvgs.TryGetValue("EPUB/ch1.xhtml#svg1", out var report).ShouldBeTrue();
        (report.StrippedElementCount >= 1).ShouldBeTrue();
        (report.BlockedUriCount >= 1).ShouldBeTrue();
        result.Diagnostics.Any(d => string.Equals(d.Code, "EPUB_SVG_SANITIZATION_FAILED", StringComparison.Ordinal)).ShouldBeFalse();
    }

    [Test]
    public void Opf_ManifestHrefWithFragment_Rejected()
    {
        string fragOpf = DefaultOpf.Replace("href=\"ch1.xhtml\"", "href=\"ch1.xhtml#sec1\"", StringComparison.Ordinal);
        using MemoryStream stream = BuildBasicEpub(opfOverride: fragOpf);
        using EpubPackage pkg = EpubPackage.Open(stream);
        EpubValidationResult result = EpubValidator.Validate(pkg);

        result.IsValid.ShouldBeFalse();
        result.Diagnostics.Any(d => string.Equals(d.Code, "EPUB_MANIFEST_INVALID_HREF", StringComparison.Ordinal)).ShouldBeTrue();
    }

    [Test]
    public void SignaturesXml_Sha1DigestAndRsaSha1_RejectedFailClosed()
    {
        const string legacySig = """
            <signatures xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
              <Signature xmlns="http://www.w3.org/2000/09/xmldsig#">
                <SignedInfo>
                  <CanonicalizationMethod Algorithm="http://www.w3.org/2001/10/xml-exc-c14n#"/>
                  <SignatureMethod Algorithm="http://www.w3.org/2000/09/xmldsig#rsa-sha1"/>
                  <Reference URI="EPUB/package.opf">
                    <DigestMethod Algorithm="http://www.w3.org/2000/09/xmldsig#sha1"/>
                    <DigestValue>AAAA</DigestValue>
                  </Reference>
                </SignedInfo>
                <SignatureValue>AAAA</SignatureValue>
              </Signature>
            </signatures>
            """;

        using MemoryStream stream = BuildBasicEpub(extraEntries: new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["META-INF/signatures.xml"] = Encoding.UTF8.GetBytes(legacySig),
        });

        using EpubPackage pkg = EpubPackage.Open(stream);
        EpubValidationResult result = EpubValidator.Validate(pkg);
        result.IsValid.ShouldBeFalse();
        result.Diagnostics.Count(d => string.Equals(d.Code, "EPUB_DRM_LEGACY_ALGORITHM_REJECTED", StringComparison.Ordinal)).ShouldBe(2);
    }

    [Test]
    public void Smil_ExternalSsrfUrls_BlockedFailClosed()
    {
        const string ssrfSmil = """
            <?xml version="1.0" encoding="UTF-8"?>
            <smil xmlns="http://www.w3.org/ns/SMIL" version="3.0">
              <body>
                <par id="p1">
                  <text src="ch1.xhtml#p1"/>
                  <audio src="https://169.254.169.254/latest/meta-data/"/>
                </par>
              </body>
            </smil>
            """;

        using MemoryStream stream = BuildBasicEpub(smilOverride: ssrfSmil);
        using EpubPackage pkg = EpubPackage.Open(stream);

        // Default deny-all.
        EpubValidationResult denied = EpubValidator.Validate(pkg);
        denied.IsValid.ShouldBeFalse();
        denied.Diagnostics.Any(d => string.Equals(d.Code, "EPUB_EXTERNAL_URI_BLOCKED", StringComparison.Ordinal)).ShouldBeTrue();

        // Even with allowlist policy for unrelated public host, metadata link-local IP is blocked.
        using var policy = new AllowlistedLinkResolverPolicy(allowedHosts: ["media.example.com"]);
        EpubValidationResult policyBlocked = EpubValidator.Validate(pkg, new EpubValidationOptions { LinkPolicy = policy });
        policyBlocked.IsValid.ShouldBeFalse();
        policyBlocked.Diagnostics.Any(d => string.Equals(d.Code, "EPUB_EXTERNAL_URI_BLOCKED", StringComparison.Ordinal)).ShouldBeTrue();
    }

    [Test]
    public void Opf_DuplicateIdsHrefsAndFallbackCycle_Detected()
    {
        const string badOpf = """
            <?xml version="1.0" encoding="UTF-8"?>
            <package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="uid">
              <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
                <dc:identifier id="uid">urn:uuid:11111111-1111-1111-1111-111111111111</dc:identifier>
                <dc:title>Broken</dc:title>
                <dc:language>en</dc:language>
              </metadata>
              <manifest>
                <item id="nav" href="nav.xhtml" media-type="application/xhtml+xml" properties="nav"/>
                <item id="ch1" href="ch1.xhtml" media-type="application/xhtml+xml"/>
                <item id="ch1" href="CH1.xhtml" media-type="application/xhtml+xml"/>
                <item id="dupHref" href="ch1.xhtml" media-type="application/xhtml+xml"/>
                <item id="fb1" href="a.bin" media-type="application/octet-stream" fallback="fb2"/>
                <item id="fb2" href="b.bin" media-type="application/octet-stream" fallback="fb1"/>
              </manifest>
              <spine>
                <itemref idref="ch1"/>
                <itemref idref="ch1"/>
              </spine>
            </package>
            """;

        using MemoryStream stream = BuildBasicEpub(opfOverride: badOpf, extraEntries: new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["EPUB/a.bin"] = [1],
            ["EPUB/b.bin"] = [2],
        });

        using EpubPackage pkg = EpubPackage.Open(stream);
        EpubValidationResult result = EpubValidator.Validate(pkg);
        result.IsValid.ShouldBeFalse();
        result.Diagnostics.Any(d => string.Equals(d.Code, "EPUB_MANIFEST_DUPLICATE_ID", StringComparison.Ordinal)).ShouldBeTrue();
        result.Diagnostics.Any(d => string.Equals(d.Code, "EPUB_MANIFEST_DUPLICATE_HREF", StringComparison.Ordinal)).ShouldBeTrue();
        result.Diagnostics.Any(d => string.Equals(d.Code, "EPUB_MANIFEST_FALLBACK_CYCLE", StringComparison.Ordinal)).ShouldBeTrue();
        result.Diagnostics.Any(d => string.Equals(d.Code, "EPUB_SPINE_DUPLICATE_IDREF", StringComparison.Ordinal)).ShouldBeTrue();
    }

    [Test]
    public void SvgSanitizer_StripsScriptAndEventHandlersFromInlineAndStandaloneSvg()
    {
        const string xhtmlWithSvg = """
            <?xml version="1.0" encoding="UTF-8"?>
            <html xmlns="http://www.w3.org/1999/xhtml" xml:lang="en">
              <head><title>SVG</title></head>
              <body>
                <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 10 10">
                  <script>alert(1)</script>
                  <circle cx="5" cy="5" r="4" onclick="evil()"/>
                </svg>
              </body>
            </html>
            """;

        using MemoryStream stream = BuildBasicEpub(chapterOverride: xhtmlWithSvg);
        using EpubPackage pkg = EpubPackage.Open(stream);
        EpubValidationResult result = EpubValidator.Validate(pkg);

        result.IsValid.ShouldBeTrue();
        result.SanitizedSvgs.TryGetValue("EPUB/ch1.xhtml#svg1", out var report).ShouldBeTrue();
        (report.StrippedElementCount >= 1).ShouldBeTrue();
        (report.StrippedAttributeCount >= 1).ShouldBeTrue();
        result.Diagnostics.Any(d => string.Equals(d.Code, "EPUB_SVG_UNSAFE_CONTENT_STRIPPED", StringComparison.Ordinal)).ShouldBeTrue();
    }

    [Test]
    public void FontDeobfuscator_IdpfAndAdobe_RoundTripAndRejectCryptoUris()
    {
        byte[] original = new byte[2048];
        for (int i = 0; i < original.Length; i++)
            original[i] = (byte)(i & 0xFF);

        // IDPF: whitespace stripped, SHA-1 key over first 1040 bytes only.
        const string idpfId = "urn:uuid: 12345678-1234-1234-1234-1234567890ab\t\n";
        byte[] idpfMasked = EpubFontDeobfuscator.Deobfuscate(original, EpubFontDeobfuscator.IdpfAlgorithmUri, idpfId);
        idpfMasked.AsSpan(0, EpubFontDeobfuscator.IdpfPrefixLength).SequenceEqual(original.AsSpan(0, EpubFontDeobfuscator.IdpfPrefixLength)).ShouldBeFalse();
        idpfMasked.AsSpan(EpubFontDeobfuscator.IdpfPrefixLength).SequenceEqual(original.AsSpan(EpubFontDeobfuscator.IdpfPrefixLength)).ShouldBeTrue();
        byte[] idpfRestored = EpubFontDeobfuscator.DeobfuscateIdpf(idpfMasked, "urn:uuid:12345678-1234-1234-1234-1234567890ab");
        idpfRestored.ShouldBe(original);

        // Adobe: 16-byte key over first 1024 bytes only.
        const string adobeId = "urn:uuid:a1b2c3d4-e5f6-0718-293a-4b5c6d7e8f90";
        byte[] adobeMasked = EpubFontDeobfuscator.Deobfuscate(original, EpubFontDeobfuscator.AdobeAlgorithmUri, adobeId);
        adobeMasked.AsSpan(0, EpubFontDeobfuscator.AdobePrefixLength).SequenceEqual(original.AsSpan(0, EpubFontDeobfuscator.AdobePrefixLength)).ShouldBeFalse();
        adobeMasked.AsSpan(EpubFontDeobfuscator.AdobePrefixLength).SequenceEqual(original.AsSpan(EpubFontDeobfuscator.AdobePrefixLength)).ShouldBeTrue();
        byte[] adobeRestored = EpubFontDeobfuscator.DeobfuscateAdobe(adobeMasked, adobeId);
        adobeRestored.ShouldBe(original);

        // Encryption/DRM URIs rejected fail-closed.
        ShouldlyTestExtensions.ShouldThrowExact<EpubException>(() => EpubFontDeobfuscator.Deobfuscate(original, "http://www.w3.org/2001/04/xmlenc#aes128-cbc", adobeId));
        ShouldlyTestExtensions.ShouldThrowExact<EpubException>(() => EpubFontDeobfuscator.DeriveAdobeMaskKey("not-a-uuid"));
    }

    [Test]
    public void Container_RejectsCompressedMimetype_ZipSlip_Symlink_AndBomb()
    {
        // 1. Compressed mimetype.
        var compressedMime = new MemoryStream();
        using (var zip = new ZipArchive(compressedMime, ZipArchiveMode.Create, leaveOpen: true))
        {
            ZipArchiveEntry e = zip.CreateEntry("mimetype", CompressionLevel.Optimal);
            using var w = new StreamWriter(e.Open(), Encoding.ASCII);
            w.Write("application/epub+zip");
        }
        compressedMime.Position = 0;
        EpubException exMime = ShouldlyTestExtensions.ShouldThrowExact<EpubException>(() => EpubPackage.Open(compressedMime));
        exMime.FailureKind.ShouldBe(EpubFailureKind.InvalidMimetype);

        // 2. ZIP-slip entry.
        using (var raw = new MemoryStream())
        {
            BuildZipWithRawEntryName("../escape.xhtml", Encoding.UTF8.GetBytes("x"), raw);
            raw.Position = 0;
            ShouldlyTestExtensions.ShouldThrowExact<EpubException>(() => EpubPackage.Open(raw));
        }

        // 3. Unix symlink entry (0xA000 mode bits in central directory external attributes).
        using (var symStream = new MemoryStream())
        {
            BuildZipWithRawEntryName("EPUB/link.xhtml", Encoding.UTF8.GetBytes("target"), symStream, unixSymlink: true);
            symStream.Position = 0;
            EpubException exSym = ShouldlyTestExtensions.ShouldThrowExact<EpubException>(() => EpubPackage.Open(symStream));
            exSym.FailureKind.ShouldBe(EpubFailureKind.InvalidPath);
        }

        // 4. Compression ratio bomb.
        byte[] zeros = new byte[256 * 1024];
        using MemoryStream bomb = BuildBasicEpub(extraEntries: new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["EPUB/bomb.txt"] = zeros,
        }, level: CompressionLevel.SmallestSize);
        var strictLimits = new EpubPackageLimits
        {
            ZipLimits = new XmlZipPackageLimits { MaxCompressionRatio = 10.0 },
        };
        using EpubPackage bombPkg = EpubPackage.Open(bomb, strictLimits);
        EpubException exBomb = ShouldlyTestExtensions.ShouldThrowExact<EpubException>(() => bombPkg.ReadEntryBytes("EPUB/bomb.txt"));
        exBomb.FailureKind.ShouldBe(EpubFailureKind.LimitExceeded);
    }

    [Test]
    public void DtdAndXxe_RefusedAcrossEpubXmlEntries()
    {
        const string xxeContainer = """
            <!DOCTYPE container [<!ENTITY xxe SYSTEM "file:///etc/passwd">]>
            <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
              <rootfiles><rootfile full-path="EPUB/package.opf" media-type="application/oebps-package+xml"/></rootfiles>
            </container>
            """;

        using MemoryStream containerStream = BuildEpub(entries =>
        {
            entries["META-INF/container.xml"] = Encoding.UTF8.GetBytes(xxeContainer);
            entries["EPUB/package.opf"] = Encoding.UTF8.GetBytes(DefaultOpf);
        });
        EpubException containerEx = ShouldlyTestExtensions.ShouldThrowExact<EpubException>(() => EpubPackage.Open(containerStream));
        containerEx.FailureKind.ShouldBe(EpubFailureKind.SecurityViolation);

        const string xxeChapter = """
            <!DOCTYPE html [<!ENTITY xxe SYSTEM "file:///etc/passwd">]>
            <html xmlns="http://www.w3.org/1999/xhtml"><head><title>X</title></head><body><p>&xxe;</p></body></html>
            """;
        using MemoryStream chStream = BuildBasicEpub(chapterOverride: xxeChapter);
        using EpubPackage pkg = EpubPackage.Open(chStream);
        EpubValidationResult res = EpubValidator.Validate(pkg);
        res.IsValid.ShouldBeFalse();
        res.Diagnostics.Any(d => string.Equals(d.Code, "EPUB_XHTML_INVALID_XML", StringComparison.Ordinal)).ShouldBeTrue();
    }

    [Test]
    public void AccessibilityReport_MissingMetadataFlaggedWhenRequired()
    {
        const string bareOpf = """
            <?xml version="1.0" encoding="UTF-8"?>
            <package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="uid">
              <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
                <dc:identifier id="uid">urn:uuid:22222222-2222-2222-2222-222222222222</dc:identifier>
                <dc:title>Minimal</dc:title>
                <dc:language>en</dc:language>
              </metadata>
              <manifest>
                <item id="nav" href="nav.xhtml" media-type="application/xhtml+xml" properties="nav"/>
                <item id="ch1" href="ch1.xhtml" media-type="application/xhtml+xml"/>
              </manifest>
              <spine><itemref idref="ch1"/></spine>
            </package>
            """;

        using MemoryStream stream = BuildBasicEpub(opfOverride: bareOpf);
        using EpubPackage pkg = EpubPackage.Open(stream);
        EpubValidationResult advisory = EpubValidator.Validate(pkg, new EpubValidationOptions { RequireAccessibilityMetadata = false });
        advisory.IsValid.ShouldBeTrue();
        advisory.AccessibilityReport.IsConformant.ShouldBeFalse();
        advisory.AccessibilityReport.MissingRequirements.ShouldNotBeEmpty();

        EpubValidationResult strict = EpubValidator.Validate(pkg, new EpubValidationOptions { RequireAccessibilityMetadata = true });
        strict.IsValid.ShouldBeFalse();
        strict.Diagnostics.Any(d => string.Equals(d.Code, "EPUB_A11Y_MISSING_REQUIREMENT", StringComparison.Ordinal)).ShouldBeTrue();
    }

    [Test]
    public void Open_ExactMaxXmlBytes_Succeeds_AndMinusOneFails()
    {
        int exactMax = Math.Max(Encoding.UTF8.GetByteCount(DefaultContainerXml), Encoding.UTF8.GetByteCount(DefaultOpf));
        using (MemoryStream stream = BuildBasicEpub(level: CompressionLevel.Fastest))
        using (EpubPackage pkg = EpubPackage.Open(stream, new EpubPackageLimits { MaxXmlBytes = exactMax }))
        {
            pkg.RootfilePath.ShouldBe("EPUB/package.opf");
        }

        using (MemoryStream stream = BuildBasicEpub(level: CompressionLevel.Fastest))
        {
            EpubException ex = ShouldlyTestExtensions.ShouldThrowExact<EpubException>(() => EpubPackage.Open(stream, new EpubPackageLimits { MaxXmlBytes = exactMax - 1 }));
            ex.FailureKind.ShouldBe(EpubFailureKind.LimitExceeded);
        }
    }

    [Test]
    public void XmlStylesheetPi_ProhibitedXsltAndExternalCssHref_FlaggedFailClosed()
    {
        const string xsltChapter = """
            <?xml version="1.0" encoding="UTF-8"?>
            <?xml-stylesheet type="text/xsl" href="evil.xsl"?>
            <html xmlns="http://www.w3.org/1999/xhtml" xml:lang="en">
              <head><title>Chapter 1</title></head>
              <body><p>Hello EPUB 3.3.</p></body>
            </html>
            """;

        using (MemoryStream xsltStream = BuildBasicEpub(chapterOverride: xsltChapter))
        using (EpubPackage xsltPkg = EpubPackage.Open(xsltStream))
        {
            EpubValidationResult xsltRes = EpubValidator.Validate(xsltPkg);
            xsltRes.IsValid.ShouldBeFalse();
            xsltRes.Diagnostics.Any(static d => string.Equals(d.Code, "EPUB_PROHIBITED_XML_STYLESHEET", StringComparison.Ordinal)).ShouldBeTrue();
        }

        const string externalCssPiChapter = """
            <?xml version="1.0" encoding="UTF-8"?>
            <?xml-stylesheet type="text/css" href="https://evil.example/leak.css"?>
            <html xmlns="http://www.w3.org/1999/xhtml" xml:lang="en">
              <head><title>Chapter 1</title></head>
              <body><p>Hello EPUB 3.3.</p></body>
            </html>
            """;

        using (MemoryStream extStream = BuildBasicEpub(chapterOverride: externalCssPiChapter))
        using (EpubPackage extPkg = EpubPackage.Open(extStream))
        {
            EpubValidationResult extRes = EpubValidator.Validate(extPkg);
            extRes.IsValid.ShouldBeFalse();
            extRes.Diagnostics.Any(static d => string.Equals(d.Code, "EPUB_EXTERNAL_URI_BLOCKED", StringComparison.Ordinal)).ShouldBeTrue();
        }

        // Case-shadowed pseudo-attributes (TYPE=, HREF=), CharRef-escaped type="text/&#x78;sl", and malformed PIs all fail closed
        string[] obfuscatedChapters =
        [
            """
            <?xml version="1.0" encoding="UTF-8"?>
            <?xml-stylesheet type="text/xsl" TYPE="text/css" href="sheet.css"?>
            <html xmlns="http://www.w3.org/1999/xhtml"><head><title>C1</title></head><body><p>x</p></body></html>
            """,
            """
            <?xml version="1.0" encoding="UTF-8"?>
            <?xml-stylesheet type="text/&#x78;sl" href="sheet.css"?>
            <html xmlns="http://www.w3.org/1999/xhtml"><head><title>C1</title></head><body><p>x</p></body></html>
            """,
            """
            <?xml version="1.0" encoding="UTF-8"?>
            <?xml-stylesheet type="text/css" href="https://evil.example/leak.css" HREF="sheet.css"?>
            <html xmlns="http://www.w3.org/1999/xhtml"><head><title>C1</title></head><body><p>x</p></body></html>
            """,
            """
            <?xml version="1.0" encoding="UTF-8"?>
            <?xml-stylesheet unquoted=1?>
            <html xmlns="http://www.w3.org/1999/xhtml"><head><title>C1</title></head><body><p>x</p></body></html>
            """,
        ];

        foreach (string obf in obfuscatedChapters)
        {
            using MemoryStream obfStream = BuildBasicEpub(chapterOverride: obf);
            using EpubPackage obfPkg = EpubPackage.Open(obfStream);
            EpubValidationResult obfRes = EpubValidator.Validate(obfPkg);
            obfRes.IsValid.ShouldBeFalse();
            obfRes.Diagnostics.Any(static d => string.Equals(d.Code, "EPUB_PROHIBITED_XML_STYLESHEET", StringComparison.Ordinal)).ShouldBeTrue();
        }
    }

    [Test]
    public void PrivacySafeDiagnostics_DefaultTrue_SuppressesAllWireValuesPathsAndExceptions_VerboseFalseRevealsThem()
    {
        const string canaryPrefix = "CANARY_EPUB_";
        const string opfPath = "CANARY_EPUB_DIR/CANARY_EPUB_PKG.opf";
        const string containerXml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <container version="CANARY_EPUB_CVER" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
              <rootfiles>
                <rootfile full-path="CANARY_EPUB_DIR/CANARY_EPUB_ALT.xml" media-type="CANARY_EPUB_ALT_MT"/>
                <rootfile full-path="CANARY_EPUB_DIR/CANARY_EPUB_PKG.opf" media-type="application/oebps-package+xml"/>
              </rootfiles>
            </container>
            """;

        const string canaryOpf = """
            <?xml version="1.0" encoding="UTF-8"?>
            <?xml-stylesheet type="application/CANARY_EPUB_XSL" href="CANARY_EPUB_STYLE.xsl"?>
            <package xmlns="http://www.idpf.org/2007/opf" version="CANARY_EPUB_VER" unique-identifier="CANARY_EPUB_UID">
              <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
                <dc:identifier id="CANARY_EPUB_UID">urn:uuid:a</dc:identifier>
                <dc:identifier id="CANARY_EPUB_UID">urn:uuid:b</dc:identifier>
                <meta property="dcterms:modified">CANARY_EPUB_BAD_DATE</meta>
              </metadata>
              <metadata/>
              <manifest>
                <item id="CANARY_EPUB_NAV" href="CANARY_EPUB_NAV.xhtml" media-type="application/xhtml+xml" properties="nav"/>
                <item id="CANARY_EPUB_CH1" href="CANARY_EPUB_CH1.xhtml" media-type="application/xhtml+xml" media-overlay="CANARY_EPUB_MISSING_MO"/>
                <item id="CANARY_EPUB_CH1" href="CANARY_EPUB_DUPID.xhtml" media-type="application/xhtml+xml"/>
                <item id="CANARY_EPUB_NOMT" href="CANARY_EPUB_NOMT.xhtml" media-type=""/>
                <item id="CANARY_EPUB_DUPHREF" href="CANARY_EPUB_CH1.xhtml" media-type="application/xhtml+xml"/>
                <item id="CANARY_EPUB_MISSING" href="CANARY_EPUB_ABSENT.xhtml" media-type="application/xhtml+xml"/>
                <item id="CANARY_EPUB_BADHREF" href="../CANARY_EPUB_ESCAPE.xhtml" media-type="application/xhtml+xml"/>
                <item id="CANARY_EPUB_EXT" href="https://CANARY_EPUB_HOST.example/ext" media-type="application/xhtml+xml"/>
                <item id="CANARY_EPUB_BADMO_REF" href="CANARY_EPUB_CH2.xhtml" media-type="application/xhtml+xml" media-overlay="CANARY_EPUB_BADMO"/>
                <item id="CANARY_EPUB_BADMO" href="CANARY_EPUB_BADMO.txt" media-type="CANARY_EPUB_NOT_SMIL"/>
                <item id="CANARY_EPUB_SMIL" href="CANARY_EPUB_MO.smil" media-type="application/smil+xml"/>
                <item id="CANARY_EPUB_SMIL_BADXML" href="CANARY_EPUB_BAD.smil" media-type="application/smil+xml"/>
                <item id="CANARY_EPUB_FB1" href="CANARY_EPUB_FB1.bin" media-type="CANARY_EPUB_CUSTOM_MT" fallback="CANARY_EPUB_FB2"/>
                <item id="CANARY_EPUB_FB2" href="CANARY_EPUB_FB2.bin" media-type="CANARY_EPUB_CUSTOM_MT2" fallback="CANARY_EPUB_FB1"/>
                <item id="CANARY_EPUB_FBMISS" href="CANARY_EPUB_FBMISS.bin" media-type="CANARY_EPUB_CUSTOM_MT3" fallback="CANARY_EPUB_NOFB"/>
                <item id="CANARY_EPUB_NONCORE" href="CANARY_EPUB_NC.bin" media-type="CANARY_EPUB_NC_MT"/>
                <item id="CANARY_EPUB_MATH" href="CANARY_EPUB_MATH.mml" media-type="application/mathml+xml"/>
                <item id="CANARY_EPUB_SVG_BAD" href="CANARY_EPUB_BAD.svg" media-type="image/svg+xml"/>
                <item id="CANARY_EPUB_SVG_UNSAFE" href="CANARY_EPUB_UNSAFE.svg" media-type="image/svg+xml"/>
                <item id="CANARY_EPUB_XHTML_BAD" href="CANARY_EPUB_BAD.xhtml" media-type="application/xhtml+xml"/>
              </manifest>
              <manifest/>
              <spine>
                <itemref idref="CANARY_EPUB_CH1"/>
                <itemref idref="CANARY_EPUB_CH1"/>
                <itemref idref="CANARY_EPUB_UNKNOWN_SPINE"/>
                <itemref idref="CANARY_EPUB_NONCORE"/>
              </spine>
              <spine/>
            </package>
            """;

        const string canaryNav = """
            <?xml version="1.0" encoding="UTF-8"?>
            <html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops" xml:lang="en">
              <head><title>Nav</title></head>
              <body>
                <nav epub:type="toc">
                  <ol>
                    <li><a href="CANARY_EPUB_NOENTRY.xhtml">Missing</a></li>
                    <li><a href="../CANARY_EPUB_NAV_TRAVERSE.xhtml">Traverse</a></li>
                    <li><a href="https://CANARY_EPUB_NAV_EXT.example/p">External</a></li>
                  </ol>
                </nav>
              </body>
            </html>
            """;

        const string canaryChapter = """
            <?xml version="1.0" encoding="UTF-8"?>
            <html xmlns="http://www.w3.org/1999/xhtml" xml:lang="en">
              <head><title>Ch1</title></head>
              <body>
                <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 10 10">
                  <script>alert('CANARY_EPUB_SCRIPT')</script>
                  <circle cx="5" cy="5" r="4"/>
                </svg>
              </body>
            </html>
            """;

        const string canarySmil = """
            <?xml version="1.0" encoding="UTF-8"?>
            <smil xmlns="http://www.w3.org/ns/SMIL" xmlns:epub="http://www.idpf.org/2007/ops" version="CANARY_EPUB_SMILVER">
              <body>
                <seq id="s1" epub:textref="#CANARY_EPUB_FRAG">
                  <par id="p1">
                    <text src="CANARY_EPUB_SMIL_MISS.xhtml"/>
                    <audio src="https://CANARY_EPUB_SSRF.example/a.mp3" clipBegin="CANARY_EPUB_BEGIN" clipEnd="CANARY_EPUB_END"/>
                  </par>
                  <par id="p2">
                    <audio clipBegin="10s" clipEnd="2s"/>
                  </par>
                </seq>
              </body>
            </smil>
            """;

        const string canaryEncryptionXml = """
            <encryption xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
              <EncryptedData xmlns="http://www.w3.org/2001/04/xmlenc#">
                <EncryptionMethod Algorithm="http://www.w3.org/2001/04/xmlenc#aes128-cbc"/>
                <CipherData><CipherReference URI="../CANARY_EPUB_BAD_CIPHER"/></CipherData>
              </EncryptedData>
              <EncryptedData xmlns="http://www.w3.org/2001/04/xmlenc#">
                <EncryptionMethod Algorithm="https://CANARY_EPUB_ALG.example/content"/>
                <KeyInfo xmlns="http://www.w3.org/2000/09/xmldsig#">
                  <EncryptedKey xmlns="http://www.w3.org/2001/04/xmlenc#">
                    <EncryptionMethod Algorithm="https://CANARY_EPUB_ALG.example/key"/>
                    <DigestMethod xmlns="http://www.w3.org/2000/09/xmldsig#" Algorithm="https://CANARY_EPUB_ALG.example/digest"/>
                  </EncryptedKey>
                </KeyInfo>
                <CipherData><CipherReference URI="CANARY_EPUB_DIR/CANARY_EPUB_CH1.xhtml"/></CipherData>
              </EncryptedData>
              <EncryptedData xmlns="http://www.w3.org/2001/04/xmlenc#">
                <EncryptionMethod Algorithm="http://www.idpf.org/2008/embedding"/>
                <CipherData><CipherReference URI="CANARY_EPUB_DIR/CANARY_EPUB_CH1.xhtml"/></CipherData>
              </EncryptedData>
              <EncryptedData xmlns="http://www.w3.org/2001/04/xmlenc#">
                <EncryptionMethod Algorithm="http://www.w3.org/2009/xmlenc11#aes256-gcm"/>
                <CipherData><CipherReference URI="MiMeTyPe"/></CipherData>
              </EncryptedData>
              <EncryptedData xmlns="http://www.w3.org/2001/04/xmlenc#">
                <CipherData><CipherReference URI="CANARY_EPUB_DIR/CANARY_EPUB_CH2.xhtml"/></CipherData>
              </EncryptedData>
              <EncryptedData xmlns="http://www.w3.org/2001/04/xmlenc#">
                <EncryptionMethod Algorithm="https://CANARY_EPUB_ALG.example/dup1"/>
                <EncryptionMethod Algorithm="https://CANARY_EPUB_ALG.example/dup2"/>
                <CipherData><CipherReference URI="CANARY_EPUB_DIR/CANARY_EPUB_BADMO.txt"/></CipherData>
              </EncryptedData>
            </encryption>
            """;

        const string canarySignaturesXml = """
            <signatures xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
              <Signature xmlns="http://www.w3.org/2000/09/xmldsig#">
                <SignedInfo>
                  <CanonicalizationMethod Algorithm="https://CANARY_EPUB_ALG.example/c14n"/>
                  <SignatureMethod Algorithm="https://CANARY_EPUB_ALG.example/sig"/>
                  <Reference URI="../CANARY_EPUB_SIG_INVALID">
                    <Transforms>
                      <Transform Algorithm="http://www.w3.org/2000/09/xmldsig#rsa-sha1#CANARY_EPUB_XFORM"/>
                    </Transforms>
                    <DigestMethod Algorithm="https://CANARY_EPUB_ALG.example/sigdigest"/>
                    <DigestValue>AAAA</DigestValue>
                  </Reference>
                  <Reference URI="CANARY_EPUB_DIR/CANARY_EPUB_CH1.xhtml">
                    <DigestMethod Algorithm="http://www.w3.org/2001/04/xmlenc#sha256"/>
                    <DigestValue>AAAA</DigestValue>
                  </Reference>
                  <Reference URI="CANARY_EPUB_DIR/CANARY_EPUB_CH1.xhtml">
                    <DigestMethod Algorithm="http://www.w3.org/2001/04/xmlenc#sha256"/>
                    <DigestValue>AAAA</DigestValue>
                  </Reference>
                  <Reference URI="CANARY_EPUB_DIR/CANARY_EPUB_MISSING_SIG_TARGET.xhtml">
                    <DigestMethod Algorithm="http://www.w3.org/2001/04/xmlenc#sha256"/>
                    <DigestValue>AAAA</DigestValue>
                  </Reference>
                </SignedInfo>
                <SignatureValue>AAAA</SignatureValue>
              </Signature>
            </signatures>
            """;

        const string unsafeSvg = """
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 10 10">
              <script>alert('CANARY_EPUB_SVG')</script>
              <rect width="10" height="10"/>
            </svg>
            """;

        using MemoryStream epubStream = BuildEpub(entries =>
        {
            entries["META-INF/container.xml"] = Encoding.UTF8.GetBytes(containerXml);
            entries["META-INF/encryption.xml"] = Encoding.UTF8.GetBytes(canaryEncryptionXml);
            entries["META-INF/signatures.xml"] = Encoding.UTF8.GetBytes(canarySignaturesXml);
            entries[opfPath] = Encoding.UTF8.GetBytes(canaryOpf);
            entries["CANARY_EPUB_DIR/CANARY_EPUB_NAV.xhtml"] = Encoding.UTF8.GetBytes(canaryNav);
            entries["CANARY_EPUB_DIR/CANARY_EPUB_CH1.xhtml"] = Encoding.UTF8.GetBytes(canaryChapter);
            entries["CANARY_EPUB_DIR/CANARY_EPUB_CH2.xhtml"] = Encoding.UTF8.GetBytes(DefaultChapter);
            entries["CANARY_EPUB_DIR/CANARY_EPUB_BADMO.txt"] = Encoding.UTF8.GetBytes("not smil");
            entries["CANARY_EPUB_DIR/CANARY_EPUB_MO.smil"] = Encoding.UTF8.GetBytes(canarySmil);
            entries["CANARY_EPUB_DIR/CANARY_EPUB_BAD.smil"] = Encoding.UTF8.GetBytes("<smil><broken");
            entries["CANARY_EPUB_DIR/CANARY_EPUB_FB1.bin"] = [1];
            entries["CANARY_EPUB_DIR/CANARY_EPUB_FB2.bin"] = [2];
            entries["CANARY_EPUB_DIR/CANARY_EPUB_FBMISS.bin"] = [3];
            entries["CANARY_EPUB_DIR/CANARY_EPUB_NC.bin"] = [4];
            entries["CANARY_EPUB_DIR/CANARY_EPUB_MATH.mml"] = Encoding.UTF8.GetBytes("<math><broken");
            entries["CANARY_EPUB_DIR/CANARY_EPUB_BAD.svg"] = Encoding.UTF8.GetBytes("<svg><broken");
            entries["CANARY_EPUB_DIR/CANARY_EPUB_UNSAFE.svg"] = Encoding.UTF8.GetBytes(unsafeSvg);
            entries["CANARY_EPUB_DIR/CANARY_EPUB_BAD.xhtml"] = Encoding.UTF8.GetBytes("<html><broken");
        });

        using var ssrfPolicy = new AllowlistedLinkResolverPolicy(allowedHosts: ["allowed.example"]);

        // 1. Default PrivacySafeDiagnostics = true must leak ZERO canary tokens or non-OCF paths.
        using (EpubPackage safePkg = EpubPackage.Open(epubStream, limits: null, leaveOpen: true))
        {
            EpubValidationResult safeRes = EpubValidator.Validate(safePkg, new EpubValidationOptions
            {
                LinkPolicy = ssrfPolicy,
                RequireAccessibilityMetadata = true,
            });
            safeRes.IsValid.ShouldBeFalse();
            safeRes.Diagnostics.Count.ShouldBeGreaterThan(25);

            // Structured SanitizedSvgs dictionary keys remain intact even in privacy-safe mode.
            safeRes.SanitizedSvgs.ContainsKey("CANARY_EPUB_DIR/CANARY_EPUB_CH1.xhtml#svg1").ShouldBeTrue();
            safeRes.SanitizedSvgs.ContainsKey("CANARY_EPUB_DIR/CANARY_EPUB_UNSAFE.svg").ShouldBeTrue();

            foreach (EpubDiagnostic d in safeRes.Diagnostics)
            {
                d.Message.Contains(canaryPrefix, StringComparison.OrdinalIgnoreCase).ShouldBeFalse($"Diagnostic {d.Code} leaked canary in Message: {d.Message}");
                d.Message.Contains("MiMeTyPe", StringComparison.Ordinal).ShouldBeFalse($"Diagnostic {d.Code} leaked mixed-case target in Message: {d.Message}");
                if (d.EntryPath is not null)
                {
                    bool isFixedOcfPath = d.EntryPath is "mimetype" or "META-INF/container.xml" or "META-INF/encryption.xml" or "META-INF/signatures.xml";
                    isFixedOcfPath.ShouldBeTrue($"Diagnostic {d.Code} leaked untrusted EntryPath: {d.EntryPath}");
                }
            }

            // Fixed OCF control paths remain reported where applicable.
            safeRes.Diagnostics.Any(static d => string.Equals(d.EntryPath, "META-INF/container.xml", StringComparison.Ordinal)).ShouldBeTrue();
            safeRes.Diagnostics.Any(static d => string.Equals(d.EntryPath, "META-INF/encryption.xml", StringComparison.Ordinal)).ShouldBeTrue();
            safeRes.Diagnostics.Any(static d => string.Equals(d.EntryPath, "META-INF/signatures.xml", StringComparison.Ordinal)).ShouldBeTrue();
        }

        // 2. Opting out via PrivacySafeDiagnostics = false on both package and validator reveals detailed wire values and paths.
        epubStream.Position = 0;
        using (EpubPackage verbosePkg = EpubPackage.Open(epubStream, new EpubPackageLimits { PrivacySafeDiagnostics = false }, leaveOpen: true))
        {
            EpubValidationResult verboseRes = EpubValidator.Validate(verbosePkg, new EpubValidationOptions
            {
                LinkPolicy = ssrfPolicy,
                RequireAccessibilityMetadata = true,
                PrivacySafeDiagnostics = false,
            });
            verboseRes.IsValid.ShouldBeFalse();
            verboseRes.Diagnostics.Any(static d => d.Message.Contains("CANARY_EPUB_VER", StringComparison.Ordinal)).ShouldBeTrue();
            verboseRes.Diagnostics.Any(static d => d.Message.Contains("MiMeTyPe", StringComparison.Ordinal)).ShouldBeTrue();
            verboseRes.Diagnostics.Any(static d => string.Equals(d.EntryPath, opfPath, StringComparison.Ordinal)).ShouldBeTrue();
            verboseRes.Diagnostics.Any(static d => string.Equals(d.EntryPath, "CANARY_EPUB_DIR/CANARY_EPUB_CH1.xhtml#svg1", StringComparison.Ordinal)).ShouldBeTrue();
        }
    }

    [Test]
    public void PrivacySafeDiagnostics_CrossOptionGuard_PackageFalseValidatorTrue_ScrubsAllLeaks()
    {
        const string canaryPrefix = "CANARY_CROSS_";
        const string opfPath = "CANARY_CROSS_DIR/CANARY_CROSS_PKG.opf";
        const string containerXml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <container version="CANARY_CROSS_CVER" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
              <rootfiles>
                <rootfile full-path="CANARY_CROSS_DIR/CANARY_CROSS_ALT.xml" media-type="CANARY_CROSS_ALT_MT"/>
                <rootfile full-path="CANARY_CROSS_DIR/CANARY_CROSS_PKG.opf" media-type="application/oebps-package+xml"/>
              </rootfiles>
            </container>
            """;

        const string opfXml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="CANARY_CROSS_UID">
              <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
                <dc:identifier id="CANARY_CROSS_UID">urn:uuid:1</dc:identifier>
                <dc:identifier id="CANARY_CROSS_UID">urn:uuid:2</dc:identifier>
                <dc:title>Cross</dc:title>
                <dc:language>en</dc:language>
              </metadata>
              <manifest>
                <item id="nav" href="CANARY_CROSS_NAV.xhtml" media-type="application/xhtml+xml" properties="nav"/>
                <item id="badhref" href="../../CANARY_CROSS_ESC.xhtml" media-type="application/xhtml+xml"/>
                <item id="ch1" href="CANARY_CROSS_BAD.xhtml" media-type="application/xhtml+xml"/>
              </manifest>
              <spine><itemref idref="ch1"/></spine>
            </package>
            """;

        using MemoryStream stream = BuildEpub(entries =>
        {
            entries["META-INF/container.xml"] = Encoding.UTF8.GetBytes(containerXml);
            entries[opfPath] = Encoding.UTF8.GetBytes(opfXml);
            entries["CANARY_CROSS_DIR/CANARY_CROSS_NAV.xhtml"] = Encoding.UTF8.GetBytes("<html xmlns=\"http://www.w3.org/1999/xhtml\"><broken");
            entries["CANARY_CROSS_DIR/CANARY_CROSS_BAD.xhtml"] = Encoding.UTF8.GetBytes("<html xmlns=\"http://www.w3.org/1999/xhtml\"><broken");
        });

        // Open package with PrivacySafeDiagnostics = false, validate with default PrivacySafeDiagnostics = true.
        using EpubPackage pkg = EpubPackage.Open(stream, new EpubPackageLimits { PrivacySafeDiagnostics = false });
        EpubValidationResult result = EpubValidator.Validate(pkg);
        result.IsValid.ShouldBeFalse();
        result.Diagnostics.Any(static d => string.Equals(d.Code, "EPUB_CONTAINER_VERSION", StringComparison.Ordinal)).ShouldBeTrue();
        result.Diagnostics.Any(static d => string.Equals(d.Code, "EPUB_CONTAINER_ROOTFILE_MEDIATYPE", StringComparison.Ordinal)).ShouldBeTrue();
        result.Diagnostics.Any(static d => string.Equals(d.Code, "EPUB_OPF_DUPLICATE_UNIQUE_ID", StringComparison.Ordinal)).ShouldBeTrue();
        result.Diagnostics.Any(static d => string.Equals(d.Code, "EPUB_MANIFEST_INVALID_HREF", StringComparison.Ordinal)).ShouldBeTrue();
        result.Diagnostics.Any(static d => string.Equals(d.Code, "EPUB_NAV_INVALID_XML", StringComparison.Ordinal)).ShouldBeTrue();
        result.Diagnostics.Any(static d => string.Equals(d.Code, "EPUB_XHTML_INVALID_XML", StringComparison.Ordinal)).ShouldBeTrue();

        foreach (EpubDiagnostic d in result.Diagnostics)
        {
            d.Message.Contains(canaryPrefix, StringComparison.OrdinalIgnoreCase).ShouldBeFalse($"Diagnostic {d.Code} leaked canary in Message: {d.Message}");
            if (d.EntryPath is not null)
            {
                bool isFixedOcfPath = d.EntryPath is "mimetype" or "META-INF/container.xml" or "META-INF/encryption.xml" or "META-INF/signatures.xml";
                isFixedOcfPath.ShouldBeTrue($"Diagnostic {d.Code} leaked untrusted EntryPath: {d.EntryPath}");
            }
        }
    }

    private static MemoryStream BuildBasicEpub(
        string? opfOverride = null,
        string? smilOverride = null,
        string? chapterOverride = null,
        Dictionary<string, byte[]>? extraEntries = null,
        CompressionLevel level = CompressionLevel.Fastest)
    {
        return BuildEpub(entries =>
        {
            entries["META-INF/container.xml"] = Encoding.UTF8.GetBytes(DefaultContainerXml);
            entries["EPUB/package.opf"] = Encoding.UTF8.GetBytes(opfOverride ?? DefaultOpf);
            entries["EPUB/nav.xhtml"] = Encoding.UTF8.GetBytes(DefaultNav);
            entries["EPUB/ch1.xhtml"] = Encoding.UTF8.GetBytes(chapterOverride ?? DefaultChapter);
            entries["EPUB/ch1.smil"] = Encoding.UTF8.GetBytes(smilOverride ?? DefaultSmil);
            entries["EPUB/audio/ch1.mp3"] = [0x49, 0x44, 0x33, 0x03];
            if (extraEntries is not null)
            {
                foreach (KeyValuePair<string, byte[]> kv in extraEntries)
                    entries[kv.Key] = kv.Value;
            }
        }, level);
    }

    private static MemoryStream BuildEpub(Action<Dictionary<string, byte[]>> populate, CompressionLevel level = CompressionLevel.Fastest)
    {
        var entries = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        populate(entries);
        var ms = new MemoryStream();
        using (var writer = XmlZipPackageWriter.Create(ms, leaveOpen: true))
        {
            writer.WriteStoredFirstEntry("application/epub+zip");
            foreach (KeyValuePair<string, byte[]> kv in entries)
                writer.AddEntry(kv.Key, kv.Value, level);
            writer.Finish();
        }
        ms.Position = 0;
        return ms;
    }

    private static void BuildZipWithRawEntryName(string maliciousName, byte[] payload, MemoryStream destination, bool unixSymlink = false)
    {
        using (var zip = new ZipArchive(destination, ZipArchiveMode.Create, leaveOpen: true))
        {
            ZipArchiveEntry mime = zip.CreateEntry("mimetype", CompressionLevel.NoCompression);
            using (Stream s = mime.Open())
                s.Write("application/epub+zip"u8);

            ZipArchiveEntry c = zip.CreateEntry("META-INF/container.xml", CompressionLevel.NoCompression);
            using (Stream s = c.Open())
                s.Write(Encoding.UTF8.GetBytes(DefaultContainerXml));

            ZipArchiveEntry evil = zip.CreateEntry(maliciousName, CompressionLevel.NoCompression);
            if (unixSymlink)
            {
                // Unix symlink S_IFLNK (0xA000) | 0777 shifted into upper 16 bits of external attributes.
                evil.ExternalAttributes = unchecked((int)(0xA1FFu << 16));
            }
            using (Stream s = evil.Open())
                s.Write(payload);
        }
    }
}
