using System.Security.Cryptography.X509Certificates;
using CoreXml.Cryptography;

namespace CoreXml.Media.Imf;

/// <summary>
/// SMPTE ST 430-2 signer trust policy adapter implementing <see cref="IXmlSignerTrustPolicy"/>.
/// Strictly requires RSA-SHA256+ (minimum 2048-bit RSA key) and rejects SHA-1 XMLDSig fail-closed
/// without weakening <see cref="CoreXml.Cryptography"/>.
/// </summary>
public sealed class SmpteSt4302TrustPolicy : IXmlSignerTrustPolicy
{
    private const string RsaSha1Uri = "http://www.w3.org/2000/09/xmldsig#rsa-sha1";
    private const string DsaSha1Uri = "http://www.w3.org/2000/09/xmldsig#dsa-sha1";
    private const string HmacSha1Uri = "http://www.w3.org/2000/09/xmldsig#hmac-sha1";
    private const string Sha1Uri = "http://www.w3.org/2000/09/xmldsig#sha1";

    private readonly IXmlSignerTrustPolicy _innerPolicy;
    private readonly XmlKeyConstraintPolicy _keyConstraints;

    /// <summary>Gets the minimum required RSA key size in bits (at least 2048).</summary>
    public int MinimumRsaKeySizeBits { get; }

    /// <summary>Initializes an ST 430-2 trust policy backed by caller-pinned X.509 signer certificates.</summary>
    public SmpteSt4302TrustPolicy(
        IEnumerable<X509Certificate2> trustedCertificates,
        TimeProvider? timeProvider = null,
        TimeSpan? clockSkew = null,
        bool enforceValidityWindow = true,
        bool requireDigitalSignatureKeyUsage = true,
        int minimumRsaKeySizeBits = 2048)
        : this(
            new PinnedCertificateTrustPolicy(trustedCertificates, timeProvider, clockSkew, enforceValidityWindow, requireDigitalSignatureKeyUsage),
            minimumRsaKeySizeBits)
    {
    }

    /// <summary>Initializes an ST 430-2 trust policy wrapping an existing <see cref="IXmlSignerTrustPolicy"/>.</summary>
    public SmpteSt4302TrustPolicy(IXmlSignerTrustPolicy innerPolicy, int minimumRsaKeySizeBits = 2048)
        : this(
            innerPolicy,
            minimumRsaKeySizeBits,
            new XmlKeyConstraintPolicy(minimumRsaKeySizeBits, XmlKeyConstraintPolicy.Default.AllowedEcCurves))
    {
    }

    private SmpteSt4302TrustPolicy(IXmlSignerTrustPolicy innerPolicy, int minimumRsaKeySizeBits, XmlKeyConstraintPolicy keyConstraints)
    {
        ArgumentNullException.ThrowIfNull(innerPolicy);
        if (minimumRsaKeySizeBits < 2048)
            throw new ArgumentOutOfRangeException(nameof(minimumRsaKeySizeBits), "ST 430-2 trust policy requires at least 2048-bit RSA keys.");
        _innerPolicy = innerPolicy;
        MinimumRsaKeySizeBits = minimumRsaKeySizeBits;
        _keyConstraints = keyConstraints;
    }

    /// <summary>Creates a strict classical ST 430-2 trust policy backed by caller-pinned X.509 signer certificates (RSA >= 3072, <see cref="XmlKeyConstraintPolicy.StrictClassical"/>).</summary>
    public static SmpteSt4302TrustPolicy CreateStrictClassical(
        IEnumerable<X509Certificate2> trustedCertificates,
        TimeProvider? timeProvider = null,
        TimeSpan? clockSkew = null,
        bool enforceValidityWindow = true,
        bool requireDigitalSignatureKeyUsage = true,
        int minimumRsaKeySizeBits = 3072)
    {
        if (minimumRsaKeySizeBits < 3072)
            throw new ArgumentOutOfRangeException(nameof(minimumRsaKeySizeBits), "Strict classical ST 430-2 trust policy requires at least 3072-bit RSA keys.");
        return new SmpteSt4302TrustPolicy(
            new PinnedCertificateTrustPolicy(trustedCertificates, timeProvider, clockSkew, enforceValidityWindow, requireDigitalSignatureKeyUsage),
            minimumRsaKeySizeBits,
            new XmlKeyConstraintPolicy(minimumRsaKeySizeBits, XmlKeyConstraintPolicy.StrictClassical.AllowedEcCurves));
    }

    /// <summary>Creates a strict classical ST 430-2 trust policy wrapping an existing <see cref="IXmlSignerTrustPolicy"/> (RSA >= 3072, <see cref="XmlKeyConstraintPolicy.StrictClassical"/>).</summary>
    public static SmpteSt4302TrustPolicy CreateStrictClassical(IXmlSignerTrustPolicy innerPolicy, int minimumRsaKeySizeBits = 3072)
    {
        ArgumentNullException.ThrowIfNull(innerPolicy);
        if (minimumRsaKeySizeBits < 3072)
            throw new ArgumentOutOfRangeException(nameof(minimumRsaKeySizeBits), "Strict classical ST 430-2 trust policy requires at least 3072-bit RSA keys.");
        return new SmpteSt4302TrustPolicy(
            innerPolicy,
            minimumRsaKeySizeBits,
            new XmlKeyConstraintPolicy(minimumRsaKeySizeBits, XmlKeyConstraintPolicy.StrictClassical.AllowedEcCurves));
    }

    /// <inheritdoc/>
    public IReadOnlyList<X509Certificate2> ResolveCandidateCertificates(XmlSignerHint untrustedHint) =>
        _innerPolicy.ResolveCandidateCertificates(untrustedHint);

    /// <inheritdoc/>
    public XmlTrustDecision EvaluateSigner(X509Certificate2 verifiedCertificate, XmlSignatureAlgorithm algorithm, int minimumRsaKeySizeBits)
    {
        ArgumentNullException.ThrowIfNull(verifiedCertificate);

        if (algorithm is not (
            XmlSignatureAlgorithm.RsaSha256 or
            XmlSignatureAlgorithm.RsaSha384 or
            XmlSignatureAlgorithm.RsaSha512 or
            XmlSignatureAlgorithm.RsaPssSha256 or
            XmlSignatureAlgorithm.RsaPssSha384 or
            XmlSignatureAlgorithm.RsaPssSha512))
        {
            return XmlTrustDecision.Untrusted("IMF_ST4302_ALGORITHM_REJECTED");
        }

        int effectiveMinBits = Math.Max(MinimumRsaKeySizeBits, minimumRsaKeySizeBits);
        return _innerPolicy.EvaluateSigner(verifiedCertificate, algorithm, effectiveMinBits);
    }

    /// <inheritdoc/>
    public XmlTrustDecision EvaluateSigner(XmlSignerEvaluationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.BuiltInAlgorithm is not (
            XmlSignatureAlgorithm.RsaSha256 or
            XmlSignatureAlgorithm.RsaSha384 or
            XmlSignatureAlgorithm.RsaSha512 or
            XmlSignatureAlgorithm.RsaPssSha256 or
            XmlSignatureAlgorithm.RsaPssSha384 or
            XmlSignatureAlgorithm.RsaPssSha512))
        {
            return XmlTrustDecision.Untrusted("IMF_ST4302_ALGORITHM_REJECTED");
        }

        int effectiveMinBits = Math.Max(MinimumRsaKeySizeBits, context.KeyConstraints.MinimumRsaKeySizeBits);
        var effectiveCurves = new List<XmlEcCurve>(context.KeyConstraints.AllowedEcCurves.Count);
        for (int i = 0; i < context.KeyConstraints.AllowedEcCurves.Count; i++)
        {
            XmlEcCurve curve = context.KeyConstraints.AllowedEcCurves[i];
            if (_keyConstraints.IsEcCurveAllowed(curve))
                effectiveCurves.Add(curve);
        }
        if (effectiveCurves.Count == 0)
            return XmlTrustDecision.Untrusted("IMF_ST4302_KEY_CURVE_MISMATCH");

        var effectiveConstraints = new XmlKeyConstraintPolicy(effectiveMinBits, effectiveCurves);
        var innerContext = new XmlSignerEvaluationContext(
            context.VerifiedCertificate,
            context.AlgorithmUri,
            context.BuiltInAlgorithm,
            effectiveConstraints,
            context.Providers);
        return _innerPolicy.EvaluateSigner(innerContext);
    }

    /// <summary>
    /// Verifies an enveloped RSA-SHA256+ signed IMF Packing List (<c>PKL</c>) via <see cref="VerifiedXmlSelection"/>
    /// and parses the verified XML bytes exclusively. Rejects SHA-1 XMLDSig fail-closed.
    /// </summary>
    public static ImfVerifiedDocument<ImfPackingList> VerifySignedPackingList(
        ReadOnlySpan<byte> signedPklUtf8,
        SmpteSt4302TrustPolicy trustPolicy,
        XmlVerificationOptions? verificationOptions = null,
        ImfOptions? imfOptions = null)
    {
        ArgumentNullException.ThrowIfNull(trustPolicy);
        ImfOptions effectiveImf = imfOptions ?? ImfOptions.Default;
        XmlVerificationOptions opts = verificationOptions ?? XmlVerificationOptions.Default;
        EnforcePreVerifyLimits(signedPklUtf8, opts, effectiveImf);
        RejectSha1XmlDsigFailClosed(signedPklUtf8, opts, effectiveImf);

        string rootNs = DetectRootNamespace(signedPklUtf8, opts, effectiveImf);
        XmlTargetSelector target = XmlTargetSelector.ForWholeDocument(new XmlExpandedName("PackingList", rootNs));
        VerifiedXmlSelection selection = XmlEnvelopedSignature.Verify(signedPklUtf8, target, trustPolicy, opts);
        try
        {
            byte[] verifiedUtf8 = selection.ToUtf8Bytes();
            ImfPackingList pkl = ImfPackageReader.ReadPackingList(verifiedUtf8, effectiveImf) with { HasXmlSignature = true };
            return new ImfVerifiedDocument<ImfPackingList>(pkl, selection);
        }
        catch
        {
            selection.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Verifies an enveloped RSA-SHA256+ signed IMF Composition Playlist (<c>CPL</c>) via <see cref="VerifiedXmlSelection"/>
    /// and parses the verified XML bytes exclusively. Rejects SHA-1 XMLDSig fail-closed.
    /// </summary>
    public static ImfVerifiedDocument<ImfCompositionPlaylist> VerifySignedCompositionPlaylist(
        ReadOnlySpan<byte> signedCplUtf8,
        SmpteSt4302TrustPolicy trustPolicy,
        XmlVerificationOptions? verificationOptions = null,
        ImfOptions? imfOptions = null)
    {
        ArgumentNullException.ThrowIfNull(trustPolicy);
        ImfOptions effectiveImf = imfOptions ?? ImfOptions.Default;
        XmlVerificationOptions opts = verificationOptions ?? XmlVerificationOptions.Default;
        EnforcePreVerifyLimits(signedCplUtf8, opts, effectiveImf);
        RejectSha1XmlDsigFailClosed(signedCplUtf8, opts, effectiveImf);

        string rootNs = DetectRootNamespace(signedCplUtf8, opts, effectiveImf);
        XmlTargetSelector target = XmlTargetSelector.ForWholeDocument(new XmlExpandedName("CompositionPlaylist", rootNs));
        VerifiedXmlSelection selection = XmlEnvelopedSignature.Verify(signedCplUtf8, target, trustPolicy, opts);
        try
        {
            byte[] verifiedUtf8 = selection.ToUtf8Bytes();
            ImfCompositionPlaylist cpl = ImfPackageReader.ReadCompositionPlaylist(verifiedUtf8, effectiveImf) with { HasXmlSignature = true };
            return new ImfVerifiedDocument<ImfCompositionPlaylist>(cpl, selection);
        }
        catch
        {
            selection.Dispose();
            throw;
        }
    }

    private static void EnforcePreVerifyLimits(ReadOnlySpan<byte> utf8Xml, XmlVerificationOptions opts, ImfOptions imfOptions)
    {
        int effectiveMax = Math.Min(imfOptions.MaxXmlBytes, opts.Limits.MaxInputBytes);
        if (utf8Xml.Length > effectiveMax)
        {
            throw new XmlSecurityException(
                XmlSecurityFailureKind.LimitExceeded,
                "IMF_ST4302_DOC_TOO_LARGE",
                "Signed IMF XML document exceeds configured byte limit.");
        }
    }

    private static Utf8XmlReaderOptions CreatePreVerifyReaderOptions(XmlVerificationOptions opts, ImfOptions imfOptions) =>
        new()
        {
            SkipComments = true,
            SkipProcessingInstructions = true,
            SkipWhitespace = true,
            MaxDepth = Math.Min(Math.Max(1, imfOptions.MaxDepth), opts.Limits.MaxDepth),
            MaxAttributes = Math.Max(1, opts.Limits.MaxAttributesPerElement),
        };

    private static void RejectSha1XmlDsigFailClosed(ReadOnlySpan<byte> utf8Xml, XmlVerificationOptions opts, ImfOptions imfOptions)
    {
        try
        {
            var reader = new Utf8XmlReader(utf8Xml, isFinalBlock: true, new Utf8XmlReaderState(CreatePreVerifyReaderOptions(opts, imfOptions)));
            while (reader.Read())
            {
                if (reader.TokenType == XmlTokenType.Attribute && reader.LocalNameSpan.SequenceEqual("Algorithm"u8))
                {
                    string alg = reader.GetString();
                    if (string.Equals(alg, RsaSha1Uri, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(alg, DsaSha1Uri, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(alg, HmacSha1Uri, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(alg, Sha1Uri, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new XmlSecurityException(
                            XmlSecurityFailureKind.UnsupportedAlgorithm,
                            "IMF_ST4302_SHA1_XMLDSIG_REJECTED",
                            "SHA-1 XMLDSig signature and digest algorithms are strictly rejected by SMPTE ST 430-2 verification.");
                    }
                }
            }
        }
        catch (XmlSecurityException)
        {
            throw;
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException or InvalidOperationException)
        {
            throw new XmlSecurityException(
                XmlSecurityFailureKind.InvalidInput,
                "IMF_ST4302_PREVERIFY_FAILED",
                "Signed IMF XML document failed structural validation before signature verification.");
        }
    }

    private static string DetectRootNamespace(ReadOnlySpan<byte> utf8Xml, XmlVerificationOptions opts, ImfOptions imfOptions)
    {
        try
        {
            var reader = new Utf8XmlReader(utf8Xml, isFinalBlock: true, new Utf8XmlReaderState(CreatePreVerifyReaderOptions(opts, imfOptions)));
            using var ns = new Utf8XmlNamespaceResolver();
            while (reader.Read() && reader.TokenType != XmlTokenType.StartElement) { }
            if (reader.TokenType != XmlTokenType.StartElement)
                return string.Empty;

            ReadOnlySpan<byte> rootPrefix = reader.PrefixSpan;
            ns.PushScope();
            while (reader.Read() && reader.TokenType == XmlTokenType.Attribute)
            {
                if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(reader.PrefixSpan, reader.LocalNameSpan, out ReadOnlySpan<byte> dp))
                    _ = ns.DeclareAttributeValue(dp, ref reader);
            }
            return ns.TryLookupNamespace(rootPrefix, isAttribute: false, out ReadOnlySpan<byte> uri) && !uri.IsEmpty
                ? System.Text.Encoding.UTF8.GetString(uri)
                : string.Empty;
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException or InvalidOperationException)
        {
            throw new XmlSecurityException(
                XmlSecurityFailureKind.InvalidInput,
                "IMF_ST4302_PREVERIFY_FAILED",
                "Signed IMF XML document failed structural validation before signature verification.");
        }
    }
}
