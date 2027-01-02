using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Cryptography.Tests;

public sealed class KeyInfoChainAndWsseStrTests : IDisposable
{
    private const string WsseNs = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd";
    private const string WsuNs = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd";
    private const string Base64EncodingType = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-soap-message-security-1.0#Base64Binary";
    private const string X509v3ValueType = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-x509-token-profile-1.0#X509v3";
    private const string SkiValueType = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-x509-token-profile-1.0#X509SubjectKeyIdentifier";
    private const string ThumbprintSha1ValueType = "http://docs.oasis-open.org/wss/oasis-wss-soap-message-security-1.1#ThumbprintSHA1";

    private readonly CertificateChainFixture _trustedChain;
    private readonly CertificateChainFixture _untrustedChain;
    private readonly X509Certificate2 _otherLeaf;
    private readonly XmlTargetSelector _wholeDocSelector =
        XmlTargetSelector.ForWholeDocument(new XmlExpandedName("Order", "urn:example:orders"));
    private readonly XmlTargetSelector _bodySelector =
        XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("Body", "urn:example:env"),
            XmlIdAttributeRule.Id,
            [new XmlExpandedName("Envelope", "urn:example:env")]);

    public KeyInfoChainAndWsseStrTests()
    {
        _trustedChain = CertificateChainFixture.Create("TrustedRoot", "TrustedIntermediate", "TrustedLeaf");
        _untrustedChain = CertificateChainFixture.Create("UntrustedRoot", "UntrustedIntermediate", "UntrustedLeaf");
        _otherLeaf = CreateLeafFromIssuer("OtherLeaf", _trustedChain.Intermediate);
    }

    public void Dispose()
    {
        _otherLeaf.Dispose();
        _untrustedChain.Dispose();
        _trustedChain.Dispose();
    }

    [Test]
    public async Task KeyInfoChain_LeafFirstEmission_And_X509ChainVerification_WithoutIntermediateInPolicy()
    {
        byte[] unsigned = Encoding.UTF8.GetBytes(
            "<Order xmlns=\"urn:example:orders\"><Item>Widget</Item></Order>");

        byte[] signed = XmlEnvelopedSignature.Sign(
            unsigned,
            _wholeDocSelector,
            XmlSigningCredentials.FromCertificate(_trustedChain.Leaf),
            new XmlSigningOptions
            {
                IncludeKeyInfoCertificate = true,
                AdditionalKeyInfoCertificates = [_trustedChain.IntermediatePublic],
            });

        // Caller certificates must remain undisposed.
        _trustedChain.Leaf.RawData.Length.ShouldBeGreaterThan(0);
        _trustedChain.IntermediatePublic.RawData.Length.ShouldBeGreaterThan(0);

        // Preflight extracts leaf-first chain.
        XmlSecurityPreflightResult preflight = XmlSecurityPreflight.Analyze(
            signed,
            _wholeDocSelector,
            signatureProfile: XmlSignatureProfile.EnvelopedRsaSha256ExcC14nV1);
        preflight.UntrustedSignerHint.CertificateChainDer.Count.ShouldBe(2);
        preflight.UntrustedSignerHint.CertificateChainDer[0].Span.SequenceEqual(_trustedChain.Leaf.RawData).ShouldBeTrue();
        preflight.UntrustedSignerHint.CertificateChainDer[1].Span.SequenceEqual(_trustedChain.IntermediatePublic.RawData).ShouldBeTrue();
        preflight.UntrustedSignerHint.RawCertificateDer.Span.SequenceEqual(_trustedChain.Leaf.RawData).ShouldBeTrue();

        // XmlKeyInfoMatcher extracts leaf-first chain.
        string keyInfoXml = ExtractKeyInfoXml(signed);
        XmlParsedKeyInfo parsedKeyInfo = XmlKeyInfoMatcher.ParseKeyInfo(Encoding.UTF8.GetBytes(keyInfoXml));
        parsedKeyInfo.CertificateChainDer.Count.ShouldBe(2);
        parsedKeyInfo.CertificateChainDer[0].Span.SequenceEqual(_trustedChain.Leaf.RawData).ShouldBeTrue();
        parsedKeyInfo.CertificateChainDer[1].Span.SequenceEqual(_trustedChain.IntermediatePublic.RawData).ShouldBeTrue();

        // Trust policy holds ONLY root CA — no intermediate in policy store!
        using var policy = new X509ChainTrustPolicy(new X509ChainTrustPolicyOptions
        {
            TrustedRootCertificates = [_trustedChain.RootPublic],
            IntermediateCertificates = [],
            RevocationMode = X509RevocationMode.NoCheck,
            RequireDigitalSignatureKeyUsage = true,
        });

        using VerifiedXmlSelection syncResult = XmlEnvelopedSignature.Verify(signed, _wholeDocSelector, policy);
        syncResult.Signer.ThumbprintSha256.ShouldBe(_trustedChain.Leaf.GetCertHashString(HashAlgorithmName.SHA256));

        using VerifiedXmlSelection asyncResult = await XmlEnvelopedSignature.VerifyAsync(signed.AsMemory(), _wholeDocSelector, policy);
        asyncResult.Signer.ThumbprintSha256.ShouldBe(_trustedChain.Leaf.GetCertHashString(HashAlgorithmName.SHA256));
    }

    [Test]
    public void KeyInfoChain_DeduplicatesCertificates_And_EnforcesMaxKeyInfoCertificatesCap()
    {
        byte[] unsigned = Encoding.UTF8.GetBytes(
            "<Order xmlns=\"urn:example:orders\"><Item>Dedup</Item></Order>");

        // Duplicate leaf and intermediate entries must be deduplicated before checking the cap.
        byte[] signed = XmlEnvelopedSignature.Sign(
            unsigned,
            _wholeDocSelector,
            XmlSigningCredentials.FromCertificate(_trustedChain.Leaf),
            new XmlSigningOptions
            {
                IncludeKeyInfoCertificate = true,
                AdditionalKeyInfoCertificates =
                [
                    _trustedChain.Leaf,
                    _trustedChain.IntermediatePublic,
                    _trustedChain.IntermediatePublic,
                ],
                Limits = new XmlSecurityLimits { MaxKeyInfoCertificates = 2 },
            });

        XmlSecurityPreflightResult preflight = XmlSecurityPreflight.Analyze(
            signed,
            _wholeDocSelector,
            signatureProfile: XmlSignatureProfile.EnvelopedRsaSha256ExcC14nV1,
            limits: new XmlSecurityLimits { MaxKeyInfoCertificates = 2 });
        preflight.UntrustedSignerHint.CertificateChainDer.Count.ShouldBe(2);

        // Signing fails closed when distinct cert count exceeds MaxKeyInfoCertificates.
        XmlSecurityException signEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Sign(
                unsigned,
                _wholeDocSelector,
                XmlSigningCredentials.FromCertificate(_trustedChain.Leaf),
                new XmlSigningOptions
                {
                    IncludeKeyInfoCertificate = true,
                    AdditionalKeyInfoCertificates = [_trustedChain.IntermediatePublic],
                    Limits = new XmlSecurityLimits { MaxKeyInfoCertificates = 1 },
                }));
        signEx.FailureKind.ShouldBe(XmlSecurityFailureKind.LimitExceeded);
        signEx.FailureCode.ShouldBe("CXML_SEC_LIMIT_CERTIFICATES");

        // Preflight and XmlKeyInfoMatcher fail closed when KeyInfo cert count exceeds MaxKeyInfoCertificates.
        XmlSecurityException preflightEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlSecurityPreflight.Analyze(
                signed,
                _wholeDocSelector,
                signatureProfile: XmlSignatureProfile.EnvelopedRsaSha256ExcC14nV1,
                limits: new XmlSecurityLimits { MaxKeyInfoCertificates = 1 }));
        preflightEx.FailureKind.ShouldBe(XmlSecurityFailureKind.LimitExceeded);
        preflightEx.FailureCode.ShouldBe("CXML_SEC_LIMIT_CERTIFICATES");

        string keyInfoXml = ExtractKeyInfoXml(signed);
        XmlSecurityException matcherEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlKeyInfoMatcher.ParseKeyInfo(
                Encoding.UTF8.GetBytes(keyInfoXml),
                new XmlSecurityLimits { MaxKeyInfoCertificates = 1 }));
        matcherEx.FailureKind.ShouldBe(XmlSecurityFailureKind.LimitExceeded);
        matcherEx.FailureCode.ShouldBe("CXML_SEC_LIMIT_CERTIFICATES");
    }

    [Test]
    public async Task KeyInfoChain_UntrustedIntermediateAndRoot_CannotActAsTrustAnchor()
    {
        byte[] unsigned = Encoding.UTF8.GetBytes(
            "<Order xmlns=\"urn:example:orders\"><Item>Untrusted</Item></Order>");

        byte[] signed = XmlEnvelopedSignature.Sign(
            unsigned,
            _wholeDocSelector,
            XmlSigningCredentials.FromCertificate(_untrustedChain.Leaf),
            new XmlSigningOptions
            {
                IncludeKeyInfoCertificate = true,
                AdditionalKeyInfoCertificates = [_untrustedChain.IntermediatePublic, _untrustedChain.RootPublic],
            });

        using var policy = new X509ChainTrustPolicy(new X509ChainTrustPolicyOptions
        {
            TrustedRootCertificates = [_trustedChain.RootPublic],
            IntermediateCertificates = [],
            RevocationMode = X509RevocationMode.NoCheck,
            RequireDigitalSignatureKeyUsage = true,
        });

        XmlSecurityException syncEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Verify(signed, _wholeDocSelector, policy));
        syncEx.FailureKind.ShouldBe(XmlSecurityFailureKind.UntrustedSigner);

        XmlSecurityException asyncEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await XmlEnvelopedSignature.VerifyAsync(signed.AsMemory(), _wholeDocSelector, policy));
        asyncEx.FailureKind.ShouldBe(XmlSecurityFailureKind.UntrustedSigner);

        // Direct EvaluateSigner with untrusted intermediates in context must also fail closed.
        XmlTrustDecision decision = policy.EvaluateSigner(new XmlSignerEvaluationContext(
            _untrustedChain.Leaf,
            XmlSecurityAlgorithmUris.RsaSha256,
            XmlSignatureAlgorithm.RsaSha256,
            XmlKeyConstraintPolicy.Default)
        {
            UntrustedIntermediateCertificatesDer = [_untrustedChain.IntermediatePublic.RawData, _untrustedChain.RootPublic.RawData],
        });
        decision.IsTrusted.ShouldBeFalse();
        decision.DiagnosticCode.ShouldBe("CXML_TRUST_CHAIN_UNTRUSTED_ROOT");
    }

    [Test]
    public async Task WsseStr_SameDocumentBinarySecurityToken_OptInWorksAndDefaultsFailClosed()
    {
        string bstXml = $"""<wsse:BinarySecurityToken xmlns:wsse="{WsseNs}" xmlns:wsu="{WsuNs}" wsu:Id="tok-1" ValueType="{X509v3ValueType}" EncodingType="{Base64EncodingType}">{Convert.ToBase64String(_trustedChain.Leaf.RawData)}</wsse:BinarySecurityToken>""";
        string keyInfoXml = $"""<KeyInfo><wsse:SecurityTokenReference xmlns:wsse="{WsseNs}"><wsse:Reference URI="#tok-1" ValueType="{X509v3ValueType}"/></wsse:SecurityTokenReference></KeyInfo>""";
        byte[] signed = CreateSignedEnvelope(bstXml, keyInfoXml);
        var trustPolicy = new PinnedCertificateTrustPolicy([_trustedChain.Leaf], requireDigitalSignatureKeyUsage: true);

        // Default (ResolveSameDocumentWsseBinarySecurityTokens = false) fails closed.
        XmlSecurityException syncDefaultEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Verify(signed, _bodySelector, trustPolicy));
        syncDefaultEx.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);
        syncDefaultEx.FailureCode.ShouldBe("CXML_SEC_STR_RESOLUTION_DISABLED");

        XmlSecurityException asyncDefaultEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await XmlEnvelopedSignature.VerifyAsync(signed.AsMemory(), _bodySelector, trustPolicy));
        asyncDefaultEx.FailureCode.ShouldBe("CXML_SEC_STR_RESOLUTION_DISABLED");

        // Opt-in succeeds for both Verify and VerifyAsync.
        var optIn = new XmlVerificationOptions { ResolveSameDocumentWsseBinarySecurityTokens = true };
        using VerifiedXmlSelection syncSel = XmlEnvelopedSignature.Verify(signed, _bodySelector, trustPolicy, optIn);
        syncSel.Signer.ThumbprintSha256.ShouldBe(_trustedChain.Leaf.GetCertHashString(HashAlgorithmName.SHA256));

        using VerifiedXmlSelection asyncSel = await XmlEnvelopedSignature.VerifyAsync(signed.AsMemory(), _bodySelector, trustPolicy, optIn);
        asyncSel.Signer.ThumbprintSha256.ShouldBe(_trustedChain.Leaf.GetCertHashString(HashAlgorithmName.SHA256));
    }

    [Test]
    public async Task WsseStr_DuplicateWsuId_And_ExternalUri_RejectedFailClosed()
    {
        string dupBstXml =
            $"""<wsse:BinarySecurityToken xmlns:wsse="{WsseNs}" xmlns:wsu="{WsuNs}" wsu:Id="tok-1" ValueType="{X509v3ValueType}" EncodingType="{Base64EncodingType}">{Convert.ToBase64String(_trustedChain.Leaf.RawData)}</wsse:BinarySecurityToken>""" +
            $"""<wsse:BinarySecurityToken xmlns:wsse="{WsseNs}" xmlns:wsu="{WsuNs}" wsu:Id="tok-1" ValueType="{X509v3ValueType}" EncodingType="{Base64EncodingType}">{Convert.ToBase64String(_otherLeaf.RawData)}</wsse:BinarySecurityToken>""";
        string refKeyInfoXml = $"""<KeyInfo><wsse:SecurityTokenReference xmlns:wsse="{WsseNs}"><wsse:Reference URI="#tok-1" ValueType="{X509v3ValueType}"/></wsse:SecurityTokenReference></KeyInfo>""";
        byte[] dupSigned = CreateSignedEnvelope(dupBstXml, refKeyInfoXml);

        var trustPolicy = new PinnedCertificateTrustPolicy([_trustedChain.Leaf], requireDigitalSignatureKeyUsage: true);
        var optIn = new XmlVerificationOptions { ResolveSameDocumentWsseBinarySecurityTokens = true };

        XmlSecurityException syncDupEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Verify(dupSigned, _bodySelector, trustPolicy, optIn));
        syncDupEx.FailureKind.ShouldBe(XmlSecurityFailureKind.AmbiguousTarget);
        syncDupEx.FailureCode.ShouldBe("CXML_SEC_DUPLICATE_ID");

        XmlSecurityException asyncDupEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await XmlEnvelopedSignature.VerifyAsync(dupSigned.AsMemory(), _bodySelector, trustPolicy, optIn));
        asyncDupEx.FailureCode.ShouldBe("CXML_SEC_DUPLICATE_ID");

        // External URI rejected fail-closed.
        string extKeyInfoXml = $"""<KeyInfo><wsse:SecurityTokenReference xmlns:wsse="{WsseNs}"><wsse:Reference URI="http://evil.example/cert.der" ValueType="{X509v3ValueType}"/></wsse:SecurityTokenReference></KeyInfo>""";
        byte[] extSigned = CreateSignedEnvelope(headerXml: string.Empty, extKeyInfoXml);

        XmlSecurityException syncExtEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Verify(extSigned, _bodySelector, trustPolicy, optIn));
        syncExtEx.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);
        syncExtEx.FailureCode.ShouldBe("CXML_SEC_EXTERNAL_KEY_REF");

        XmlSecurityException asyncExtEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await XmlEnvelopedSignature.VerifyAsync(extSigned.AsMemory(), _bodySelector, trustPolicy, optIn));
        asyncExtEx.FailureCode.ShouldBe("CXML_SEC_EXTERNAL_KEY_REF");
    }

    [Test]
    public async Task WsseStr_SubjectKeyIdentifier_MatchesInConstantTime()
    {
        byte[] ski = XmlVerifiedSigner.ExtractSubjectKeyIdentifier(_trustedChain.Leaf);
        ski.Length.ShouldBeGreaterThan(0);

        string skiKeyInfoXml = $"""<KeyInfo><wsse:SecurityTokenReference xmlns:wsse="{WsseNs}"><wsse:KeyIdentifier ValueType="{SkiValueType}" EncodingType="{Base64EncodingType}">{Convert.ToBase64String(ski)}</wsse:KeyIdentifier></wsse:SecurityTokenReference></KeyInfo>""";
        byte[] signed = CreateSignedEnvelope(headerXml: string.Empty, skiKeyInfoXml);

        var trustPolicy = new PinnedCertificateTrustPolicy([_otherLeaf, _trustedChain.Leaf], requireDigitalSignatureKeyUsage: true);
        using VerifiedXmlSelection syncSel = XmlEnvelopedSignature.Verify(signed, _bodySelector, trustPolicy);
        syncSel.Signer.ThumbprintSha256.ShouldBe(_trustedChain.Leaf.GetCertHashString(HashAlgorithmName.SHA256));

        using VerifiedXmlSelection asyncSel = await XmlEnvelopedSignature.VerifyAsync(signed.AsMemory(), _bodySelector, trustPolicy);
        asyncSel.Signer.ThumbprintSha256.ShouldBe(_trustedChain.Leaf.GetCertHashString(HashAlgorithmName.SHA256));

        // Mismatched SKI pointing to a different trusted cert filters out the actual signer and fails signature verification.
        byte[] wrongSki = XmlVerifiedSigner.ExtractSubjectKeyIdentifier(_otherLeaf);
        string wrongSkiKeyInfoXml = $"""<KeyInfo><wsse:SecurityTokenReference xmlns:wsse="{WsseNs}"><wsse:KeyIdentifier ValueType="{SkiValueType}" EncodingType="{Base64EncodingType}">{Convert.ToBase64String(wrongSki)}</wsse:KeyIdentifier></wsse:SecurityTokenReference></KeyInfo>""";
        byte[] wrongSkiSigned = CreateSignedEnvelope(headerXml: string.Empty, wrongSkiKeyInfoXml);

        XmlSecurityException mismatchEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Verify(wrongSkiSigned, _bodySelector, trustPolicy));
        mismatchEx.FailureKind.ShouldBe(XmlSecurityFailureKind.AuthenticationFailed);
        mismatchEx.FailureCode.ShouldBe("CXML_SEC_SIGNATURE_INVALID");

        // Unknown SKI matching no certificate in the trust policy fails closed with UntrustedSigner.
        byte[] unknownSki = new byte[20];
        Array.Fill(unknownSki, (byte)0xAA);
        string unknownSkiKeyInfoXml = $"""<KeyInfo><wsse:SecurityTokenReference xmlns:wsse="{WsseNs}"><wsse:KeyIdentifier ValueType="{SkiValueType}" EncodingType="{Base64EncodingType}">{Convert.ToBase64String(unknownSki)}</wsse:KeyIdentifier></wsse:SecurityTokenReference></KeyInfo>""";
        byte[] unknownSkiSigned = CreateSignedEnvelope(headerXml: string.Empty, unknownSkiKeyInfoXml);

        XmlSecurityException unknownEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Verify(unknownSkiSigned, _bodySelector, trustPolicy));
        unknownEx.FailureKind.ShouldBe(XmlSecurityFailureKind.UntrustedSigner);
        unknownEx.FailureCode.ShouldBe("CXML_SEC_NO_TRUSTED_CANDIDATE");
    }

    [Test]
    public async Task WsseStr_ThumbprintSha1_OptInOnly_And_KeepsSha256SignatureEnforced()
    {
        byte[] sha1Thumb = _trustedChain.Leaf.GetCertHash(HashAlgorithmName.SHA1);
        string thumbKeyInfoXml = $"""<KeyInfo><wsse:SecurityTokenReference xmlns:wsse="{WsseNs}"><wsse:KeyIdentifier ValueType="{ThumbprintSha1ValueType}" EncodingType="{Base64EncodingType}">{Convert.ToBase64String(sha1Thumb)}</wsse:KeyIdentifier></wsse:SecurityTokenReference></KeyInfo>""";
        byte[] signed = CreateSignedEnvelope(headerXml: string.Empty, thumbKeyInfoXml);

        var trustPolicy = new PinnedCertificateTrustPolicy([_otherLeaf, _trustedChain.Leaf], requireDigitalSignatureKeyUsage: true);

        // Disabled by default.
        XmlSecurityException syncDeniedEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Verify(signed, _bodySelector, trustPolicy));
        syncDeniedEx.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);
        syncDeniedEx.FailureCode.ShouldBe("CXML_SEC_STR_THUMBPRINT_SHA1_DISABLED");

        XmlSecurityException asyncDeniedEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await XmlEnvelopedSignature.VerifyAsync(signed.AsMemory(), _bodySelector, trustPolicy));
        asyncDeniedEx.FailureCode.ShouldBe("CXML_SEC_STR_THUMBPRINT_SHA1_DISABLED");

        // Enabled strictly as key lookup hint; signature algorithm remains RSA-SHA256.
        var optIn = new XmlVerificationOptions { AllowWsseThumbprintSha1KeyHint = true };
        using VerifiedXmlSelection syncSel = XmlEnvelopedSignature.Verify(signed, _bodySelector, trustPolicy, optIn);
        syncSel.AlgorithmUri.ShouldBe(XmlSecurityAlgorithmUris.RsaSha256);
        syncSel.DigestAlgorithmUri.ShouldBe(XmlSecurityAlgorithmUris.Sha256);
        syncSel.Signer.ThumbprintSha256.ShouldBe(_trustedChain.Leaf.GetCertHashString(HashAlgorithmName.SHA256));

        using VerifiedXmlSelection asyncSel = await XmlEnvelopedSignature.VerifyAsync(signed.AsMemory(), _bodySelector, trustPolicy, optIn);
        asyncSel.AlgorithmUri.ShouldBe(XmlSecurityAlgorithmUris.RsaSha256);
        asyncSel.Signer.ThumbprintSha256.ShouldBe(_trustedChain.Leaf.GetCertHashString(HashAlgorithmName.SHA256));
    }

    [Test]
    public async Task WsseStr_NestedX509Data_And_EmbeddedToken_And_CustomResolver_WorkEndToEnd()
    {
        // 1. Nested ds:X509Data inside wsse:SecurityTokenReference (leaf + intermediate)
        string nestedKeyInfoXml =
            $"""<KeyInfo><wsse:SecurityTokenReference xmlns:wsse="{WsseNs}" xmlns:wsu="{WsuNs}" wsu:Id="str-nested">""" +
            $"""<X509Data><X509Certificate>{Convert.ToBase64String(_trustedChain.Leaf.RawData)}</X509Certificate>""" +
            $"""<X509Certificate>{Convert.ToBase64String(_trustedChain.IntermediatePublic.RawData)}</X509Certificate></X509Data>""" +
            "</wsse:SecurityTokenReference></KeyInfo>";
        byte[] nestedSigned = CreateSignedEnvelope(headerXml: string.Empty, nestedKeyInfoXml);

        XmlParsedKeyInfo parsedNested = XmlKeyInfoMatcher.ParseKeyInfo(
            Encoding.UTF8.GetBytes(ExtractKeyInfoXml(nestedSigned)));
        parsedNested.SecurityTokenReference.ShouldNotBeNull();
        parsedNested.SecurityTokenReference!.TokenReferenceId.ShouldBe("str-nested");
        parsedNested.SecurityTokenReference.NestedX509CertificatesDer.Count.ShouldBe(2);

        using var chainPolicy = new X509ChainTrustPolicy(new X509ChainTrustPolicyOptions
        {
            TrustedRootCertificates = [_trustedChain.RootPublic],
            IntermediateCertificates = [],
            RevocationMode = X509RevocationMode.NoCheck,
            RequireDigitalSignatureKeyUsage = true,
        });

        using (VerifiedXmlSelection nestedSync = XmlEnvelopedSignature.Verify(nestedSigned, _bodySelector, chainPolicy))
            nestedSync.Signer.ThumbprintSha256.ShouldBe(_trustedChain.Leaf.GetCertHashString(HashAlgorithmName.SHA256));
        using (VerifiedXmlSelection nestedAsync = await XmlEnvelopedSignature.VerifyAsync(nestedSigned.AsMemory(), _bodySelector, chainPolicy))
            nestedAsync.Signer.ThumbprintSha256.ShouldBe(_trustedChain.Leaf.GetCertHashString(HashAlgorithmName.SHA256));

        // 2. Embedded BinarySecurityToken inside wsse:SecurityTokenReference
        string embeddedKeyInfoXml =
            $"""<KeyInfo><wsse:SecurityTokenReference xmlns:wsse="{WsseNs}"><wsse:Embedded>""" +
            $"""<wsse:BinarySecurityToken ValueType="{X509v3ValueType}" EncodingType="{Base64EncodingType}">{Convert.ToBase64String(_trustedChain.Leaf.RawData)}</wsse:BinarySecurityToken>""" +
            "</wsse:Embedded></wsse:SecurityTokenReference></KeyInfo>";
        byte[] embeddedSigned = CreateSignedEnvelope(headerXml: string.Empty, embeddedKeyInfoXml);

        XmlParsedKeyInfo parsedEmbedded = XmlKeyInfoMatcher.ParseKeyInfo(
            Encoding.UTF8.GetBytes(ExtractKeyInfoXml(embeddedSigned)));
        parsedEmbedded.SecurityTokenReference.ShouldNotBeNull();
        parsedEmbedded.SecurityTokenReference!.HasEmbeddedToken.ShouldBeTrue();
        parsedEmbedded.SecurityTokenReference.EmbeddedCertificateDer.Span.SequenceEqual(_trustedChain.Leaf.RawData).ShouldBeTrue();

        var pinned = new PinnedCertificateTrustPolicy([_trustedChain.Leaf], requireDigitalSignatureKeyUsage: true);
        using (VerifiedXmlSelection embSync = XmlEnvelopedSignature.Verify(embeddedSigned, _bodySelector, pinned))
            embSync.Signer.ThumbprintSha256.ShouldBe(_trustedChain.Leaf.GetCertHashString(HashAlgorithmName.SHA256));
        using (VerifiedXmlSelection embAsync = await XmlEnvelopedSignature.VerifyAsync(embeddedSigned.AsMemory(), _bodySelector, pinned))
            embAsync.Signer.ThumbprintSha256.ShouldBe(_trustedChain.Leaf.GetCertHashString(HashAlgorithmName.SHA256));

        // 3. Custom IXmlSecurityTokenReferenceResolver
        string customKeyInfoXml =
            $"""<KeyInfo><wsse:SecurityTokenReference xmlns:wsse="{WsseNs}"><wsse:Reference URI="urn:example:key:trusted-leaf"/></wsse:SecurityTokenReference></KeyInfo>""";
        byte[] customSigned = CreateSignedEnvelope(headerXml: string.Empty, customKeyInfoXml);

        var customResolver = new DictionaryStrResolver(new Dictionary<string, ReadOnlyMemory<byte>[]>(StringComparer.Ordinal)
        {
            ["urn:example:key:trusted-leaf"] = [_trustedChain.Leaf.RawData],
        });
        var customOptions = new XmlVerificationOptions { SecurityTokenReferenceResolver = customResolver };

        using (VerifiedXmlSelection customSync = XmlEnvelopedSignature.Verify(customSigned, _bodySelector, pinned, customOptions))
            customSync.Signer.ThumbprintSha256.ShouldBe(_trustedChain.Leaf.GetCertHashString(HashAlgorithmName.SHA256));
        using (VerifiedXmlSelection customAsync = await XmlEnvelopedSignature.VerifyAsync(customSigned.AsMemory(), _bodySelector, pinned, customOptions))
            customAsync.Signer.ThumbprintSha256.ShouldBe(_trustedChain.Leaf.GetCertHashString(HashAlgorithmName.SHA256));
        customResolver.Calls.ShouldBe(2);

        // Multiple competing STRs must fail closed.
        string multiStrXml =
            $"""<KeyInfo><wsse:SecurityTokenReference xmlns:wsse="{WsseNs}"/><wsse:SecurityTokenReference xmlns:wsse="{WsseNs}"/></KeyInfo>""";
        byte[] multiStrSigned = CreateSignedEnvelope(headerXml: string.Empty, multiStrXml);
        XmlSecurityException multiEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Verify(multiStrSigned, _bodySelector, pinned));
        multiEx.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);
        multiEx.FailureCode.ShouldBe("CXML_SEC_MULTIPLE_STR");
    }

    [Test]
    public async Task RetrievalMethod_RemainsPermanentlyRejected_EvenWithAllStrOptionsEnabled()
    {
        string retrievalKeyInfoXml =
            """<KeyInfo><RetrievalMethod URI="http://evil.example/key.cer"/></KeyInfo>""";
        byte[] signed = CreateSignedEnvelope(headerXml: string.Empty, retrievalKeyInfoXml);

        var trustPolicy = new PinnedCertificateTrustPolicy([_trustedChain.Leaf], requireDigitalSignatureKeyUsage: true);
        var allOptions = new XmlVerificationOptions
        {
            ResolveSameDocumentWsseBinarySecurityTokens = true,
            AllowWsseThumbprintSha1KeyHint = true,
            SecurityTokenReferenceResolver = new DictionaryStrResolver(new Dictionary<string, ReadOnlyMemory<byte>[]>(StringComparer.Ordinal)),
        };

        XmlSecurityException matcherEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlKeyInfoMatcher.ParseKeyInfo(Encoding.UTF8.GetBytes(
                """<ds:KeyInfo xmlns:ds="http://www.w3.org/2000/09/xmldsig#"><ds:RetrievalMethod URI="http://evil.example/key.cer"/></ds:KeyInfo>""")));
        matcherEx.FailureCode.ShouldBe("CXML_SEC_EXTERNAL_KEY_REF");

        XmlSecurityException syncEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Verify(signed, _bodySelector, trustPolicy, allOptions));
        syncEx.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);
        syncEx.FailureCode.ShouldBe("CXML_SEC_EXTERNAL_KEY_REF");

        XmlSecurityException asyncEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await XmlEnvelopedSignature.VerifyAsync(signed.AsMemory(), _bodySelector, trustPolicy, allOptions));
        asyncEx.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);
        asyncEx.FailureCode.ShouldBe("CXML_SEC_EXTERNAL_KEY_REF");
    }

    [Test]
    public void WsseStr_SuffixSpoofedValueTypes_And_UnknownEncodingType_FailClosed()
    {
        var trustPolicy = new PinnedCertificateTrustPolicy([_trustedChain.Leaf], requireDigitalSignatureKeyUsage: true);
        var optIn = new XmlVerificationOptions
        {
            ResolveSameDocumentWsseBinarySecurityTokens = true,
            AllowWsseThumbprintSha1KeyHint = true,
        };

        // 1. Suffix-spoofed Reference ValueType
        string bstHeader = $"""<wsse:Security xmlns:wsse="{WsseNs}" xmlns:wsu="{WsuNs}"><wsse:BinarySecurityToken wsu:Id="bst-spoof" ValueType="{X509v3ValueType}" EncodingType="{Base64EncodingType}">{Convert.ToBase64String(_trustedChain.Leaf.RawData)}</wsse:BinarySecurityToken></wsse:Security>""";
        string spoofRefKeyInfo = $"""<KeyInfo><wsse:SecurityTokenReference xmlns:wsse="{WsseNs}"><wsse:Reference URI="#bst-spoof" ValueType="urn:evil#X509v3"/></wsse:SecurityTokenReference></KeyInfo>""";
        byte[] spoofRefSigned = CreateSignedEnvelope(bstHeader, spoofRefKeyInfo);
        XmlSecurityException spoofRefEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Verify(spoofRefSigned, _bodySelector, trustPolicy, optIn));
        spoofRefEx.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);
        spoofRefEx.FailureCode.ShouldBe("CXML_SEC_STR_INVALID_VALUE_TYPE");

        // 2. Suffix-spoofed SKI and ThumbprintSHA1 ValueTypes
        byte[] ski = XmlVerifiedSigner.ExtractSubjectKeyIdentifier(_trustedChain.Leaf);
        string spoofSkiKeyInfo = $"""<KeyInfo><wsse:SecurityTokenReference xmlns:wsse="{WsseNs}"><wsse:KeyIdentifier ValueType="urn:evil#X509SubjectKeyIdentifier" EncodingType="{Base64EncodingType}">{Convert.ToBase64String(ski)}</wsse:KeyIdentifier></wsse:SecurityTokenReference></KeyInfo>""";
        byte[] spoofSkiSigned = CreateSignedEnvelope(string.Empty, spoofSkiKeyInfo);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Verify(spoofSkiSigned, _bodySelector, trustPolicy, optIn))
            .FailureCode.ShouldBe("CXML_SEC_STR_RESOLUTION_DISABLED");

        byte[] sha1 = _trustedChain.Leaf.GetCertHash(HashAlgorithmName.SHA1);
        string spoofThumbKeyInfo = $"""<KeyInfo><wsse:SecurityTokenReference xmlns:wsse="{WsseNs}"><wsse:KeyIdentifier ValueType="http://evil.example/#ThumbprintSHA1" EncodingType="{Base64EncodingType}">{Convert.ToBase64String(sha1)}</wsse:KeyIdentifier></wsse:SecurityTokenReference></KeyInfo>""";
        byte[] spoofThumbSigned = CreateSignedEnvelope(string.Empty, spoofThumbKeyInfo);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Verify(spoofThumbSigned, _bodySelector, trustPolicy, optIn))
            .FailureCode.ShouldBe("CXML_SEC_STR_RESOLUTION_DISABLED");

        // 3. Unknown EncodingType on SKI / ThumbprintSHA1 rejected fail-closed instead of UTF-8 fallback
        XmlSecurityException badEncSkiEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlKeyInfoMatcher.ParseKeyInfo(Encoding.UTF8.GetBytes(
                $"""<ds:KeyInfo xmlns:ds="http://www.w3.org/2000/09/xmldsig#"><wsse:SecurityTokenReference xmlns:wsse="{WsseNs}"><wsse:KeyIdentifier ValueType="{SkiValueType}" EncodingType="urn:unknown#Raw">abcd</wsse:KeyIdentifier></wsse:SecurityTokenReference></ds:KeyInfo>""")));
        badEncSkiEx.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);
        badEncSkiEx.FailureCode.ShouldBe("CXML_SEC_STR_INVALID_ENCODING_TYPE");

        XmlSecurityException badEncThumbEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlKeyInfoMatcher.ParseKeyInfo(Encoding.UTF8.GetBytes(
                $"""<ds:KeyInfo xmlns:ds="http://www.w3.org/2000/09/xmldsig#"><wsse:SecurityTokenReference xmlns:wsse="{WsseNs}"><wsse:KeyIdentifier ValueType="{ThumbprintSha1ValueType}" EncodingType="urn:unknown#Raw">abcd</wsse:KeyIdentifier></wsse:SecurityTokenReference></ds:KeyInfo>""")));
        badEncThumbEx.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);
        badEncThumbEx.FailureCode.ShouldBe("CXML_SEC_STR_INVALID_ENCODING_TYPE");

        // 4. Invalid ThumbprintSHA1 length (!= 20 bytes) and empty SKI
        string shortThumbKeyInfo = $"""<KeyInfo><wsse:SecurityTokenReference xmlns:wsse="{WsseNs}"><wsse:KeyIdentifier ValueType="{ThumbprintSha1ValueType}" EncodingType="{Base64EncodingType}">{Convert.ToBase64String(new byte[19])}</wsse:KeyIdentifier></wsse:SecurityTokenReference></KeyInfo>""";
        byte[] shortThumbSigned = CreateSignedEnvelope(string.Empty, shortThumbKeyInfo);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Verify(shortThumbSigned, _bodySelector, trustPolicy, optIn))
            .FailureCode.ShouldBe("CXML_SEC_INVALID_KEY_IDENTIFIER");

        string emptySkiKeyInfo = $"""<KeyInfo><wsse:SecurityTokenReference xmlns:wsse="{WsseNs}"><wsse:KeyIdentifier ValueType="{SkiValueType}" EncodingType="{Base64EncodingType}"></wsse:KeyIdentifier></wsse:SecurityTokenReference></KeyInfo>""";
        byte[] emptySkiSigned = CreateSignedEnvelope(string.Empty, emptySkiKeyInfo);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Verify(emptySkiSigned, _bodySelector, trustPolicy, optIn))
            .FailureCode.ShouldBe("CXML_SEC_INVALID_KEY_IDENTIFIER");

        // 5. Embedded BST with missing ValueType or missing EncodingType rejected fail-closed in both preflight and matcher
        string embeddedNoVt = $"""<ds:KeyInfo xmlns:ds="http://www.w3.org/2000/09/xmldsig#"><wsse:SecurityTokenReference xmlns:wsse="{WsseNs}"><wsse:Embedded><wsse:BinarySecurityToken EncodingType="{Base64EncodingType}">{Convert.ToBase64String(_trustedChain.Leaf.RawData)}</wsse:BinarySecurityToken></wsse:Embedded></wsse:SecurityTokenReference></ds:KeyInfo>""";
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlKeyInfoMatcher.ParseKeyInfo(Encoding.UTF8.GetBytes(embeddedNoVt)))
            .FailureCode.ShouldBe("CXML_SEC_STR_INVALID_VALUE_TYPE");

        string embeddedNoEt = $"""<ds:KeyInfo xmlns:ds="http://www.w3.org/2000/09/xmldsig#"><wsse:SecurityTokenReference xmlns:wsse="{WsseNs}"><wsse:Embedded><wsse:BinarySecurityToken ValueType="{X509v3ValueType}">{Convert.ToBase64String(_trustedChain.Leaf.RawData)}</wsse:BinarySecurityToken></wsse:Embedded></wsse:SecurityTokenReference></ds:KeyInfo>""";
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlKeyInfoMatcher.ParseKeyInfo(Encoding.UTF8.GetBytes(embeddedNoEt)))
            .FailureCode.ShouldBe("CXML_SEC_STR_INVALID_ENCODING_TYPE");

        byte[] embeddedNoVtSigned = CreateSignedEnvelope(string.Empty,
            $"""<KeyInfo><wsse:SecurityTokenReference xmlns:wsse="{WsseNs}"><wsse:Embedded><wsse:BinarySecurityToken EncodingType="{Base64EncodingType}">{Convert.ToBase64String(_trustedChain.Leaf.RawData)}</wsse:BinarySecurityToken></wsse:Embedded></wsse:SecurityTokenReference></KeyInfo>""");
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Verify(embeddedNoVtSigned, _bodySelector, trustPolicy, optIn))
            .FailureCode.ShouldBe("CXML_SEC_STR_INVALID_VALUE_TYPE");

        // 6. Cross-attribute ID collision (plain Id="bst-1" vs wsu:Id="bst-1") rejected fail-closed
        string crossAttrHeader = $"""<wsse:Security xmlns:wsse="{WsseNs}" xmlns:wsu="{WsuNs}"><Extra Id="bst-1"/><wsse:BinarySecurityToken wsu:Id="bst-1" ValueType="{X509v3ValueType}" EncodingType="{Base64EncodingType}">{Convert.ToBase64String(_trustedChain.Leaf.RawData)}</wsse:BinarySecurityToken></wsse:Security>""";
        string crossAttrKeyInfo = $"""<KeyInfo><wsse:SecurityTokenReference xmlns:wsse="{WsseNs}"><wsse:Reference URI="#bst-1" ValueType="{X509v3ValueType}"/></wsse:SecurityTokenReference></KeyInfo>""";
        byte[] crossAttrSigned = CreateSignedEnvelope(crossAttrHeader, crossAttrKeyInfo);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Verify(crossAttrSigned, _bodySelector, trustPolicy, optIn))
            .FailureCode.ShouldBe("CXML_SEC_DUPLICATE_ID");
    }

    [Test]
    public void WsseStr_CustomResolver_EnforcesLimits_And_TrustPolicy()
    {
        var trustPolicy = new PinnedCertificateTrustPolicy([_trustedChain.Leaf], requireDigitalSignatureKeyUsage: true);
        string keyInfoXml = $"""<KeyInfo><wsse:SecurityTokenReference xmlns:wsse="{WsseNs}"><wsse:Reference URI="#custom-1" ValueType="{X509v3ValueType}"/></wsse:SecurityTokenReference></KeyInfo>""";
        byte[] signed = CreateSignedEnvelope(string.Empty, keyInfoXml);

        // Resolver returning > MaxKeyInfoCertificates (default 16) fails closed.
        var tooMany = new ReadOnlyMemory<byte>[XmlSecurityLimits.Default.MaxKeyInfoCertificates + 1];
        Array.Fill(tooMany, _trustedChain.Leaf.RawDataMemory);
        var tooManyOpts = new XmlVerificationOptions
        {
            SecurityTokenReferenceResolver = new DictionaryStrResolver(
                new Dictionary<string, ReadOnlyMemory<byte>[]>(StringComparer.Ordinal) { ["#custom-1"] = tooMany }),
        };
        XmlSecurityException limitEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Verify(signed, _bodySelector, trustPolicy, tooManyOpts));
        limitEx.FailureKind.ShouldBe(XmlSecurityFailureKind.LimitExceeded);
        limitEx.FailureCode.ShouldBe("CXML_SEC_LIMIT_CERTIFICATES");

        // Resolver returning an untrusted certificate is still rejected by trust policy.
        var untrustedOpts = new XmlVerificationOptions
        {
            SecurityTokenReferenceResolver = new DictionaryStrResolver(
                new Dictionary<string, ReadOnlyMemory<byte>[]>(StringComparer.Ordinal) { ["#custom-1"] = [_otherLeaf.RawDataMemory] }),
        };
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Verify(signed, _bodySelector, trustPolicy, untrustedOpts))
            .FailureKind.ShouldBe(XmlSecurityFailureKind.UntrustedSigner);
    }

    [Test]
    public void KeyInfo_DefaultMaxCertificatesBoundary_16Accepted_17Rejected()
    {
        string xml = """<Envelope xmlns="urn:example:env"><Body Id="body-1"><Payload>boundary</Payload></Body></Envelope>""";
        byte[] xmlBytes = Encoding.UTF8.GetBytes(xml);
        var extras = new List<X509Certificate2>(16);
        try
        {
            for (int i = 0; i < 16; i++)
                extras.Add(CreateLeafFromIssuer($"ExtraLeaf-{i}", _trustedChain.Intermediate));

            // 1 leaf + 15 distinct intermediates/extras = 16 -> accepted
            byte[] signed16 = XmlEnvelopedSignature.Sign(
                xmlBytes,
                _bodySelector,
                XmlSigningCredentials.FromCertificate(_trustedChain.Leaf),
                new XmlSigningOptions
                {
                    IncludeKeyInfoCertificate = true,
                    AdditionalKeyInfoCertificates = extras.GetRange(0, 15),
                });
            XmlParsedKeyInfo parsed16 = XmlKeyInfoMatcher.ParseKeyInfo(Encoding.UTF8.GetBytes(ExtractKeyInfoXml(signed16)));
            parsed16.CertificateChainDer.Count.ShouldBe(16);

            // 1 leaf + 16 distinct extras = 17 -> rejected
            XmlSecurityException ex17 = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
                XmlEnvelopedSignature.Sign(
                    xmlBytes,
                    _bodySelector,
                    XmlSigningCredentials.FromCertificate(_trustedChain.Leaf),
                    new XmlSigningOptions
                    {
                        IncludeKeyInfoCertificate = true,
                        AdditionalKeyInfoCertificates = extras,
                    }));
            ex17.FailureKind.ShouldBe(XmlSecurityFailureKind.LimitExceeded);
            ex17.FailureCode.ShouldBe("CXML_SEC_LIMIT_CERTIFICATES");
        }
        finally
        {
            foreach (X509Certificate2 cert in extras)
                cert.Dispose();
        }
    }

    private byte[] CreateSignedEnvelope(string headerXml, string keyInfoXml)
    {
        string xml = $"""<Envelope xmlns="urn:example:env"><Header>{headerXml}</Header><Body Id="body-1"><Payload>data</Payload></Body></Envelope>""";
        byte[] signedWithoutKeyInfo = XmlEnvelopedSignature.Sign(
            Encoding.UTF8.GetBytes(xml),
            _bodySelector,
            XmlSigningCredentials.FromCertificate(_trustedChain.Leaf),
            new XmlSigningOptions { IncludeKeyInfoCertificate = false });

        string signedStr = Encoding.UTF8.GetString(signedWithoutKeyInfo);
        int sigValClose = signedStr.IndexOf("</SignatureValue>", StringComparison.Ordinal);
        sigValClose.ShouldBeGreaterThan(0);
        int insertPos = sigValClose + "</SignatureValue>".Length;
        string withKeyInfo = signedStr[..insertPos] + keyInfoXml + signedStr[insertPos..];
        return Encoding.UTF8.GetBytes(withKeyInfo);
    }

    private static string ExtractKeyInfoXml(byte[] signedXml)
    {
        string text = Encoding.UTF8.GetString(signedXml);
        int start = text.IndexOf("<KeyInfo>", StringComparison.Ordinal);
        int end = text.IndexOf("</KeyInfo>", StringComparison.Ordinal);
        start.ShouldBeGreaterThanOrEqualTo(0);
        end.ShouldBeGreaterThan(start);
        string inner = text[start..(end + "</KeyInfo>".Length)];
        return inner.Replace("<KeyInfo>", """<KeyInfo xmlns="http://www.w3.org/2000/09/xmldsig#">""", StringComparison.Ordinal);
    }

    private static X509Certificate2 CreateLeafFromIssuer(string cn, X509Certificate2 issuer)
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest($"CN={cn}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, critical: true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey, critical: false));
        byte[] serial = RandomNumberGenerator.GetBytes(16);
        serial[0] &= 0x7F;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        using X509Certificate2 ephemeral = req.Create(issuer, now.AddDays(-1), now.AddDays(30), serial);
        using X509Certificate2 withKey = ephemeral.CopyWithPrivateKey(rsa);
        return X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pfx), password: null);
    }

    private sealed class DictionaryStrResolver(Dictionary<string, ReadOnlyMemory<byte>[]> map) : IXmlSecurityTokenReferenceResolver
    {
        public int Calls { get; private set; }

        public IReadOnlyList<ReadOnlyMemory<byte>> ResolveCertificates(
            XmlSecurityTokenReference reference,
            ReadOnlyMemory<byte> documentUtf8,
            XmlSecurityLimits limits)
        {
            Calls++;
            if (reference.ReferenceUri is not null && map.TryGetValue(reference.ReferenceUri, out ReadOnlyMemory<byte>[]? certs))
                return certs;
            return [];
        }
    }

    private sealed class CertificateChainFixture : IDisposable
    {
        public X509Certificate2 Root { get; }
        public X509Certificate2 RootPublic { get; }
        public X509Certificate2 Intermediate { get; }
        public X509Certificate2 IntermediatePublic { get; }
        public X509Certificate2 Leaf { get; }

        private CertificateChainFixture(
            X509Certificate2 root,
            X509Certificate2 rootPublic,
            X509Certificate2 intermediate,
            X509Certificate2 intermediatePublic,
            X509Certificate2 leaf)
        {
            Root = root;
            RootPublic = rootPublic;
            Intermediate = intermediate;
            IntermediatePublic = intermediatePublic;
            Leaf = leaf;
        }

        public static CertificateChainFixture Create(string rootCn, string interCn, string leafCn)
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;

            using var rootKey = RSA.Create(2048);
            var rootReq = new CertificateRequest($"CN={rootCn}", rootKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            rootReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 1, critical: true));
            rootReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, critical: true));
            rootReq.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(rootReq.PublicKey, critical: false));
            using X509Certificate2 rootEphemeral = rootReq.CreateSelfSigned(now.AddDays(-5), now.AddDays(90));
            X509Certificate2 root = X509CertificateLoader.LoadPkcs12(rootEphemeral.Export(X509ContentType.Pfx), password: null);
            X509Certificate2 rootPublic = X509CertificateLoader.LoadCertificate(root.RawData);

            using var interKey = RSA.Create(2048);
            var interReq = new CertificateRequest($"CN={interCn}", interKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            interReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, critical: true));
            interReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, critical: true));
            interReq.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(interReq.PublicKey, critical: false));
            byte[] interSerial = RandomNumberGenerator.GetBytes(16);
            interSerial[0] &= 0x7F;
            using X509Certificate2 interEphemeral = interReq.Create(root, now.AddDays(-4), now.AddDays(60), interSerial);
            using X509Certificate2 interWithKey = interEphemeral.CopyWithPrivateKey(interKey);
            X509Certificate2 intermediate = X509CertificateLoader.LoadPkcs12(interWithKey.Export(X509ContentType.Pfx), password: null);
            X509Certificate2 intermediatePublic = X509CertificateLoader.LoadCertificate(intermediate.RawData);

            X509Certificate2 leaf = CreateLeafFromIssuer(leafCn, intermediate);
            return new CertificateChainFixture(root, rootPublic, intermediate, intermediatePublic, leaf);
        }

        public void Dispose()
        {
            Leaf.Dispose();
            IntermediatePublic.Dispose();
            Intermediate.Dispose();
            RootPublic.Dispose();
            Root.Dispose();
        }
    }
}
