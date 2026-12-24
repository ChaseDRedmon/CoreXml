using System.Buffers.Binary;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.Cryptography;
using CoreXml.Epub;
using CoreXml.Linking;
using CoreXml.Packaging.Zip;
using Xunit;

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

    [Fact]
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

        Assert.True(result.IsValid, string.Join("; ", result.Diagnostics));
        Assert.True(result.AccessibilityReport.IsConformant);
        Assert.Equal("en", result.AccessibilityReport.Languages[0]);
        Assert.Equal("Synthetic EPUB 3.3 Sample", result.AccessibilityReport.Title);
        Assert.True(result.AccessibilityReport.HasNavigationDocument);
        Assert.True(result.AccessibilityReport.HasNavTitle);
        Assert.Contains("Synthetic Accessibility Lab", result.AccessibilityReport.CertifiedBy, StringComparer.Ordinal);
        Assert.True(result.RequiresDownstreamHtmlSanitizationAndCsp);
        Assert.Contains(result.Diagnostics, d => string.Equals(d.Code, "EPUB_CONTENT_REQUIRES_DOWNSTREAM_CSP", StringComparison.Ordinal));
    }

    [Fact]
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
            Assert.False(noTrust.IsValid);
            Assert.Contains(noTrust.Diagnostics, d => string.Equals(d.Code, "EPUB_SIG_TRUST_POLICY_MISSING", StringComparison.Ordinal));

            // Valid pinned cert verifies cleanly via both sync and async paths.
            EpubValidationResult okSync = EpubValidator.Validate(pkg, new EpubValidationOptions
            {
                SignerTrustPolicy = new PinnedCertificateTrustPolicy([cert]),
            });
            Assert.True(okSync.IsValid, string.Join("; ", okSync.Diagnostics));
            Assert.Equal(1, okSync.VerifiedSignatureCount);

            EpubValidationResult ok = await EpubValidator.ValidateAsync(pkg, new EpubValidationOptions
            {
                SignerTrustPolicy = new PinnedCertificateTrustPolicy([cert]),
            });
            Assert.True(ok.IsValid, string.Join("; ", ok.Diagnostics));
            Assert.Equal(1, ok.VerifiedSignatureCount);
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
            Assert.False(tampered.IsValid);
            Assert.Contains(tampered.Diagnostics, d => string.Equals(d.Code, "EPUB_SIG_VERIFICATION_FAILED", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task StrictClassicalSignatureProfile_MetadataAndEnforcement()
    {
        PropertyInfo defaultProp = typeof(EpubValidator).GetProperty(nameof(EpubValidator.DefaultSignatureProfile), BindingFlags.Public | BindingFlags.Static)!;
        XmlAlgorithmLifecycleAttribute? attr = defaultProp.GetCustomAttribute<XmlAlgorithmLifecycleAttribute>();
        Assert.NotNull(attr);
        Assert.Equal(XmlCryptoLifecycleStage.Deprecated, attr!.Stage);
        Assert.Equal(XmlAlgorithmSecurityTier.LegacyCompat, attr.SecurityTier);
        Assert.Equal(nameof(EpubValidator.StrictClassicalSignatureProfile), attr.Replacement);
        Assert.Equal("2.0", attr.TargetEvictionVersion);

        XmlSignatureProfile strict = EpubValidator.StrictClassicalSignatureProfile;
        Assert.Equal(3072, strict.MinimumRsaKeySizeBits);
        Assert.False(strict.KeyConstraints.IsEcCurveAllowed(XmlEcCurve.NistP256));
        Assert.True(strict.KeyConstraints.IsEcCurveAllowed(XmlEcCurve.NistP384));
        Assert.DoesNotContain(XmlDigestAlgorithm.Sha256, strict.AllowedDigestAlgorithms);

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
            Assert.True(ok.IsValid, string.Join("; ", ok.Diagnostics));
            Assert.Equal(1, ok.VerifiedSignatureCount);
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
            Assert.False(bad.IsValid);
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
            Assert.False(bad.IsValid);
        }
    }

    [Theory]
    [InlineData("http://www.w3.org/2001/04/xmlenc#aes128-cbc")]
    [InlineData("http://www.w3.org/2001/04/xmlenc#aes256-cbc")]
    [InlineData("http://www.w3.org/2001/04/xmlenc#tripledes-cbc")]
    [InlineData("http://www.w3.org/2001/04/xmlenc#rsa-1_5")]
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
        Assert.False(result.IsValid);
        Assert.Contains(result.Diagnostics, d => string.Equals(d.Code, "EPUB_DRM_LEGACY_ALGORITHM_REJECTED", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("mimetype")]
    [InlineData("META-INF/container.xml")]
    [InlineData("META-INF/encryption.xml")]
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
        Assert.False(result.IsValid);
        Assert.Contains(result.Diagnostics, d => string.Equals(d.Code, "EPUB_ENC_FORBIDDEN_TARGET", StringComparison.Ordinal));
    }

    [Fact]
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
            Assert.False(result.IsValid);
            Assert.Contains(result.Diagnostics, d => string.Equals(d.Code, "EPUB_ENC_DUPLICATE_ALGORITHM", StringComparison.Ordinal));
            Assert.Contains(result.Diagnostics, d => string.Equals(d.Code, "EPUB_DRM_LEGACY_ALGORITHM_REJECTED", StringComparison.Ordinal));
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
            Assert.False(result.IsValid);
            Assert.Contains(result.Diagnostics, d => string.Equals(d.Code, "EPUB_ENC_DUPLICATE_CIPHER_REF", StringComparison.Ordinal));
            Assert.Contains(result.Diagnostics, d => string.Equals(d.Code, "EPUB_ENC_FORBIDDEN_TARGET", StringComparison.Ordinal));
        }
    }

    [Fact]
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
        Assert.True(ok.IsValid, string.Join("; ", ok.Diagnostics));
        Assert.Equal(1, ok.VerifiedSignatureCount);
    }

    [Fact]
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

        Assert.True(result.IsValid, string.Join("; ", result.Diagnostics));
        Assert.True(result.SanitizedSvgs.TryGetValue("EPUB/ch1.xhtml#svg1", out var report));
        Assert.True(report.StrippedElementCount >= 1);
        Assert.True(report.BlockedUriCount >= 1);
        Assert.DoesNotContain(result.Diagnostics, d => string.Equals(d.Code, "EPUB_SVG_SANITIZATION_FAILED", StringComparison.Ordinal));
    }

    [Fact]
    public void Opf_ManifestHrefWithFragment_Rejected()
    {
        string fragOpf = DefaultOpf.Replace("href=\"ch1.xhtml\"", "href=\"ch1.xhtml#sec1\"", StringComparison.Ordinal);
        using MemoryStream stream = BuildBasicEpub(opfOverride: fragOpf);
        using EpubPackage pkg = EpubPackage.Open(stream);
        EpubValidationResult result = EpubValidator.Validate(pkg);

        Assert.False(result.IsValid);
        Assert.Contains(result.Diagnostics, d => string.Equals(d.Code, "EPUB_MANIFEST_INVALID_HREF", StringComparison.Ordinal));
    }

    [Fact]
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
        Assert.False(result.IsValid);
        Assert.Equal(2, result.Diagnostics.Count(d => string.Equals(d.Code, "EPUB_DRM_LEGACY_ALGORITHM_REJECTED", StringComparison.Ordinal)));
    }

    [Fact]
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
        Assert.False(denied.IsValid);
        Assert.Contains(denied.Diagnostics, d => string.Equals(d.Code, "EPUB_EXTERNAL_URI_BLOCKED", StringComparison.Ordinal));

        // Even with allowlist policy for unrelated public host, metadata link-local IP is blocked.
        using var policy = new AllowlistedLinkResolverPolicy(allowedHosts: ["media.example.com"]);
        EpubValidationResult policyBlocked = EpubValidator.Validate(pkg, new EpubValidationOptions { LinkPolicy = policy });
        Assert.False(policyBlocked.IsValid);
        Assert.Contains(policyBlocked.Diagnostics, d => string.Equals(d.Code, "EPUB_EXTERNAL_URI_BLOCKED", StringComparison.Ordinal));
    }

    [Fact]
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
        Assert.False(result.IsValid);
        Assert.Contains(result.Diagnostics, d => string.Equals(d.Code, "EPUB_MANIFEST_DUPLICATE_ID", StringComparison.Ordinal));
        Assert.Contains(result.Diagnostics, d => string.Equals(d.Code, "EPUB_MANIFEST_DUPLICATE_HREF", StringComparison.Ordinal));
        Assert.Contains(result.Diagnostics, d => string.Equals(d.Code, "EPUB_MANIFEST_FALLBACK_CYCLE", StringComparison.Ordinal));
        Assert.Contains(result.Diagnostics, d => string.Equals(d.Code, "EPUB_SPINE_DUPLICATE_IDREF", StringComparison.Ordinal));
    }

    [Fact]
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

        Assert.True(result.IsValid);
        Assert.True(result.SanitizedSvgs.TryGetValue("EPUB/ch1.xhtml#svg1", out var report));
        Assert.True(report.StrippedElementCount >= 1);
        Assert.True(report.StrippedAttributeCount >= 1);
        Assert.Contains(result.Diagnostics, d => string.Equals(d.Code, "EPUB_SVG_UNSAFE_CONTENT_STRIPPED", StringComparison.Ordinal));
    }

    [Fact]
    public void FontDeobfuscator_IdpfAndAdobe_RoundTripAndRejectCryptoUris()
    {
        byte[] original = new byte[2048];
        for (int i = 0; i < original.Length; i++)
            original[i] = (byte)(i & 0xFF);

        // IDPF: whitespace stripped, SHA-1 key over first 1040 bytes only.
        const string idpfId = "urn:uuid: 12345678-1234-1234-1234-1234567890ab\t\n";
        byte[] idpfMasked = EpubFontDeobfuscator.Deobfuscate(original, EpubFontDeobfuscator.IdpfAlgorithmUri, idpfId);
        Assert.False(idpfMasked.AsSpan(0, EpubFontDeobfuscator.IdpfPrefixLength).SequenceEqual(original.AsSpan(0, EpubFontDeobfuscator.IdpfPrefixLength)));
        Assert.True(idpfMasked.AsSpan(EpubFontDeobfuscator.IdpfPrefixLength).SequenceEqual(original.AsSpan(EpubFontDeobfuscator.IdpfPrefixLength)));
        byte[] idpfRestored = EpubFontDeobfuscator.DeobfuscateIdpf(idpfMasked, "urn:uuid:12345678-1234-1234-1234-1234567890ab");
        Assert.Equal(original, idpfRestored);

        // Adobe: 16-byte key over first 1024 bytes only.
        const string adobeId = "urn:uuid:a1b2c3d4-e5f6-0718-293a-4b5c6d7e8f90";
        byte[] adobeMasked = EpubFontDeobfuscator.Deobfuscate(original, EpubFontDeobfuscator.AdobeAlgorithmUri, adobeId);
        Assert.False(adobeMasked.AsSpan(0, EpubFontDeobfuscator.AdobePrefixLength).SequenceEqual(original.AsSpan(0, EpubFontDeobfuscator.AdobePrefixLength)));
        Assert.True(adobeMasked.AsSpan(EpubFontDeobfuscator.AdobePrefixLength).SequenceEqual(original.AsSpan(EpubFontDeobfuscator.AdobePrefixLength)));
        byte[] adobeRestored = EpubFontDeobfuscator.DeobfuscateAdobe(adobeMasked, adobeId);
        Assert.Equal(original, adobeRestored);

        // Encryption/DRM URIs rejected fail-closed.
        Assert.Throws<EpubException>(() => EpubFontDeobfuscator.Deobfuscate(original, "http://www.w3.org/2001/04/xmlenc#aes128-cbc", adobeId));
        Assert.Throws<EpubException>(() => EpubFontDeobfuscator.DeriveAdobeMaskKey("not-a-uuid"));
    }

    [Fact]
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
        EpubException exMime = Assert.Throws<EpubException>(() => EpubPackage.Open(compressedMime));
        Assert.Equal(EpubFailureKind.InvalidMimetype, exMime.FailureKind);

        // 2. ZIP-slip entry.
        using (var raw = new MemoryStream())
        {
            BuildZipWithRawEntryName("../escape.xhtml", Encoding.UTF8.GetBytes("x"), raw);
            raw.Position = 0;
            Assert.Throws<EpubException>(() => EpubPackage.Open(raw));
        }

        // 3. Unix symlink entry (0xA000 mode bits in central directory external attributes).
        using (var symStream = new MemoryStream())
        {
            BuildZipWithRawEntryName("EPUB/link.xhtml", Encoding.UTF8.GetBytes("target"), symStream, unixSymlink: true);
            symStream.Position = 0;
            EpubException exSym = Assert.Throws<EpubException>(() => EpubPackage.Open(symStream));
            Assert.Equal(EpubFailureKind.InvalidPath, exSym.FailureKind);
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
        EpubException exBomb = Assert.Throws<EpubException>(() => bombPkg.ReadEntryBytes("EPUB/bomb.txt"));
        Assert.Equal(EpubFailureKind.LimitExceeded, exBomb.FailureKind);
    }

    [Fact]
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
        EpubException containerEx = Assert.Throws<EpubException>(() => EpubPackage.Open(containerStream));
        Assert.Equal(EpubFailureKind.SecurityViolation, containerEx.FailureKind);

        const string xxeChapter = """
            <!DOCTYPE html [<!ENTITY xxe SYSTEM "file:///etc/passwd">]>
            <html xmlns="http://www.w3.org/1999/xhtml"><head><title>X</title></head><body><p>&xxe;</p></body></html>
            """;
        using MemoryStream chStream = BuildBasicEpub(chapterOverride: xxeChapter);
        using EpubPackage pkg = EpubPackage.Open(chStream);
        EpubValidationResult res = EpubValidator.Validate(pkg);
        Assert.False(res.IsValid);
        Assert.Contains(res.Diagnostics, d => string.Equals(d.Code, "EPUB_XHTML_INVALID_XML", StringComparison.Ordinal));
    }

    [Fact]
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
        Assert.True(advisory.IsValid);
        Assert.False(advisory.AccessibilityReport.IsConformant);
        Assert.NotEmpty(advisory.AccessibilityReport.MissingRequirements);

        EpubValidationResult strict = EpubValidator.Validate(pkg, new EpubValidationOptions { RequireAccessibilityMetadata = true });
        Assert.False(strict.IsValid);
        Assert.Contains(strict.Diagnostics, d => string.Equals(d.Code, "EPUB_A11Y_MISSING_REQUIREMENT", StringComparison.Ordinal));
    }

    [Fact]
    public void Open_ExactMaxXmlBytes_Succeeds_AndMinusOneFails()
    {
        int exactMax = Math.Max(Encoding.UTF8.GetByteCount(DefaultContainerXml), Encoding.UTF8.GetByteCount(DefaultOpf));
        using (MemoryStream stream = BuildBasicEpub(level: CompressionLevel.Fastest))
        using (EpubPackage pkg = EpubPackage.Open(stream, new EpubPackageLimits { MaxXmlBytes = exactMax }))
        {
            Assert.Equal("EPUB/package.opf", pkg.RootfilePath);
        }

        using (MemoryStream stream = BuildBasicEpub(level: CompressionLevel.Fastest))
        {
            EpubException ex = Assert.Throws<EpubException>(() => EpubPackage.Open(stream, new EpubPackageLimits { MaxXmlBytes = exactMax - 1 }));
            Assert.Equal(EpubFailureKind.LimitExceeded, ex.FailureKind);
        }
    }

    [Fact]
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
            Assert.False(xsltRes.IsValid);
            Assert.Contains(xsltRes.Diagnostics, static d => string.Equals(d.Code, "EPUB_PROHIBITED_XML_STYLESHEET", StringComparison.Ordinal));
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
            Assert.False(extRes.IsValid);
            Assert.Contains(extRes.Diagnostics, static d => string.Equals(d.Code, "EPUB_EXTERNAL_URI_BLOCKED", StringComparison.Ordinal));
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
            Assert.False(obfRes.IsValid);
            Assert.Contains(obfRes.Diagnostics, static d => string.Equals(d.Code, "EPUB_PROHIBITED_XML_STYLESHEET", StringComparison.Ordinal));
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
