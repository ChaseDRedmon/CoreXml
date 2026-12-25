using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.Dom;
using CoreXml.Internal;
using StxDomDocument = CoreXml.Dom.XmlDocument;

namespace CoreXml.Cryptography.XAdES;

internal readonly record struct XadesDetachedPayload(
    string ReferenceUri,
    ReadOnlyMemory<byte> Content,
    XmlDetachedContentKind ContentKind);

internal readonly record struct XadesTargetReferenceSpec(
    string Uri,
    ReadOnlyMemory<byte> Digest,
    IReadOnlyList<XmlTransformAlgorithm> Transforms,
    IReadOnlyList<string>? InclusiveNamespacePrefixes = null);

internal static class XadesXmlHelpers
{
    private const string WsuNamespace = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd";
    private const string XmlNamespace = "http://www.w3.org/XML/1998/namespace";
    private const int DefaultMaxWriteNameLength = 4096;

    internal static readonly XmlExpandedName DsSignatureName = new("Signature", XadesConstants.XmlDsigNamespace);
    internal static readonly XmlExpandedName DsSignedInfoName = new("SignedInfo", XadesConstants.XmlDsigNamespace);
    internal static readonly XmlExpandedName DsSignatureValueName = new("SignatureValue", XadesConstants.XmlDsigNamespace);
    internal static readonly XmlExpandedName DsKeyInfoName = new("KeyInfo", XadesConstants.XmlDsigNamespace);
    internal static readonly XmlExpandedName DsObjectName = new("Object", XadesConstants.XmlDsigNamespace);
    internal static readonly XmlExpandedName XadesQualifyingPropertiesName = new("QualifyingProperties", XadesConstants.Xades132Namespace);
    internal static readonly XmlExpandedName XadesSignedPropertiesName = new("SignedProperties", XadesConstants.Xades132Namespace);
    internal static readonly XmlExpandedName XadesUnsignedPropertiesName = new("UnsignedProperties", XadesConstants.Xades132Namespace);
    internal static readonly XmlExpandedName XadesUnsignedSignaturePropertiesName = new("UnsignedSignatureProperties", XadesConstants.Xades132Namespace);

    public static StxDomDocument ParseDocumentBounded(ReadOnlySpan<byte> utf8Xml, XadesLimits limits)
    {
        if (utf8Xml.IsEmpty)
            throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_EMPTY_INPUT", "XML input cannot be empty.");
        if (utf8Xml.Length > limits.MaxInputBytes)
            throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "CXML_XADES_LIMIT_INPUT_BYTES", "XML input exceeds configured maximum byte length.");

        // Quick DTD prohibition check before DOM parse (Utf8XmlReader also rejects DTDs fail-closed).
        try
        {
            return StxDomDocument.Parse(
                utf8Xml,
                new XmlDocumentOptions
                {
                    MaxDocumentBytes = limits.MaxInputBytes,
                    ReaderOptions = new Utf8XmlReaderOptions
                    {
                        MaxDepth = limits.MaxDepth,
                        MaxAttributes = limits.MaxAttributesPerElement,
                        MaxNamespaceDeclarations = limits.MaxNamespaceBindings,
                    },
                });
        }
        catch (XmlProcessingException ex)
        {
            throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_MALFORMED_XML", "XML input is malformed or uses prohibited features.", ex);
        }
    }

    public static HashSet<string> CollectAndValidateAllIds(StxDomDocument doc, XadesLimits limits)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (XmlElementView elem in doc.RootElement.EnumerateDescendants(includeSelf: true))
        {
            foreach (XmlAttributeView attr in elem.EnumerateAttributes())
            {
                if (!IsIdAttribute(attr))
                    continue;

                string val = attr.Value;
                if (!XmlName.IsValidNCName(val))
                    throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_INVALID_ID", "XML ID attribute is not a valid NCName.");
                if (!ids.Add(val))
                    throw new XmlSecurityException(XmlSecurityFailureKind.AmbiguousTarget, "CXML_XADES_DUPLICATE_ID", "Document contains duplicate XML ID attributes.");
                if (ids.Count > limits.MaxIdsInDocument)
                    throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "CXML_XADES_LIMIT_IDS", "Document exceeds configured maximum ID count.");
            }
        }
        return ids;
    }

    public static bool IsIdAttribute(XmlAttributeView attr) =>
        (attr.NamespaceUri.Length == 0 && (attr.LocalNameEquals("Id"u8) || attr.LocalNameEquals("ID"u8))) ||
        (attr.NamespaceUriEquals(WsuNamespace) && attr.LocalNameEquals("Id"u8)) ||
        (attr.NamespaceUriEquals(XmlNamespace) && attr.LocalNameEquals("id"u8));

    public static void ValidateAndReserveId(HashSet<string> usedIds, string id, string paramName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id, paramName);
        if (!XmlName.IsValidNCName(id))
            throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_INVALID_ID", $"ID '{id}' is not a valid NCName.");
        if (!usedIds.Add(id))
            throw new XmlSecurityException(XmlSecurityFailureKind.AmbiguousTarget, "CXML_XADES_DUPLICATE_ID", $"Duplicate ID detected across document and signature elements.");
    }

    public static ReadOnlySpan<byte> StripLeadingBomAndXmlDeclaration(ReadOnlySpan<byte> utf8)
    {
        if (utf8.Length >= 3 && utf8[0] == 0xEF && utf8[1] == 0xBB && utf8[2] == 0xBF)
            utf8 = utf8[3..];

        int pos = 0;
        while (pos < utf8.Length && IsXmlWhitespace(utf8[pos]))
            pos++;

        if (utf8[pos..].StartsWith("<?xml"u8) &&
            pos + 5 < utf8.Length &&
            IsXmlWhitespace(utf8[pos + 5]))
        {
            int end = utf8[pos..].IndexOf("?>"u8);
            if (end < 0)
                throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_MALFORMED_XML", "Unterminated XML declaration.");
            utf8 = utf8[(pos + end + 2)..];
            while (!utf8.IsEmpty && IsXmlWhitespace(utf8[0]))
                utf8 = utf8[1..];
        }

        return utf8;
    }

    public static byte[] SpliceBeforeRootClose(ReadOnlySpan<byte> hostUtf8, XmlElementView root, ReadOnlySpan<byte> insertionUtf8)
    {
        int rawStart = root.RawUtf8StartOffset;
        int rawEnd = rawStart + root.RawUtf8Length;
        int startTagEnd = root.StartTagEndOffset;

        // Check self-closing root element `<Root .../>`
        if (startTagEnd >= rawStart + 2 && hostUtf8[startTagEnd - 2] == (byte)'/' && hostUtf8[startTagEnd - 1] == (byte)'>')
        {
            int prefixLen = root.Prefix.Length > 0 ? Encoding.UTF8.GetByteCount(root.Prefix) + 1 : 0;
            int localLen = Encoding.UTF8.GetByteCount(root.LocalName);
            int qNameLen = prefixLen + localLen;
            int slashIdx = startTagEnd - 2;
            ReadOnlySpan<byte> prefix = hostUtf8[..slashIdx];
            ReadOnlySpan<byte> suffix = hostUtf8[startTagEnd..];
            byte[] expanded = new byte[prefix.Length + 1 + insertionUtf8.Length + 2 + qNameLen + 1 + suffix.Length];
            int pos = 0;
            prefix.CopyTo(expanded.AsSpan(pos)); pos += prefix.Length;
            expanded[pos++] = (byte)'>';
            insertionUtf8.CopyTo(expanded.AsSpan(pos)); pos += insertionUtf8.Length;
            expanded[pos++] = (byte)'<';
            expanded[pos++] = (byte)'/';
            if (root.Prefix.Length > 0)
            {
                pos += Encoding.UTF8.GetBytes(root.Prefix, expanded.AsSpan(pos));
                expanded[pos++] = (byte)':';
            }
            pos += Encoding.UTF8.GetBytes(root.LocalName, expanded.AsSpan(pos));
            expanded[pos++] = (byte)'>';
            suffix.CopyTo(expanded.AsSpan(pos));
            return expanded;
        }

        // Find matching closing `</` inside the end of root raw span
        int closeIdx = hostUtf8[..rawEnd].LastIndexOf("</"u8);
        if (closeIdx < startTagEnd)
            throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_MALFORMED_XML", "Unable to locate root closing tag for signature insertion.");

        byte[] result = new byte[hostUtf8.Length + insertionUtf8.Length];
        hostUtf8[..closeIdx].CopyTo(result);
        insertionUtf8.CopyTo(result.AsSpan(closeIdx));
        hostUtf8[closeIdx..].CopyTo(result.AsSpan(closeIdx + insertionUtf8.Length));
        return result;
    }

    public static byte[] InsertUnsignedProperties(
        ReadOnlySpan<byte> signedDocUtf8,
        XadesLimits limits,
        Func<Utf8XmlWriter, XmlElementView?, bool> writeNewElements)
    {
        using StxDomDocument doc = ParseDocumentBounded(signedDocUtf8, limits);
        XmlElementView qp = FindSingleDescendant(doc.RootElement, "QualifyingProperties", XadesConstants.Xades132Namespace)
            ?? throw new XmlSecurityException(XmlSecurityFailureKind.TargetNotFound, "CXML_XADES_MISSING_QP", "QualifyingProperties not found.");

        XmlElementView? unsignedProps = FindDirectChild(qp, "UnsignedProperties", XadesConstants.Xades132Namespace);
        XmlElementView? unsignedSigProps = unsignedProps is { } up
            ? FindDirectChild(up, "UnsignedSignatureProperties", XadesConstants.Xades132Namespace)
            : null;

        var buf = new ArrayBufferWriter<byte>(2048);
        var writerOpts = new XmlWriterOptions
        {
            MaxDepth = Math.Max(64, limits.MaxDepth),
            MaxNameLength = DefaultMaxWriteNameLength,
            MaxAttributes = Math.Max(64, limits.MaxAttributesPerElement),
            MaxDocumentBytes = Math.Max(1024L * 1024L, limits.MaxInputBytes),
            NamespaceMode = true,
            FragmentMode = true,
        };

        int insertAt;
        if (unsignedSigProps is { } usp)
        {
            using (var w = new Utf8XmlWriter(buf, writerOpts))
            {
                w.AddInheritedNamespaceUtf8(""u8, Encoding.UTF8.GetBytes(XadesConstants.XmlDsigNamespace));
                w.AddInheritedNamespaceUtf8("xades"u8, Encoding.UTF8.GetBytes(XadesConstants.Xades132Namespace));
                _ = writeNewElements(w, usp);
                w.Complete();
            }

            if (usp.StartTagEndOffset >= usp.RawUtf8StartOffset + 2 &&
                signedDocUtf8[usp.StartTagEndOffset - 2] == (byte)'/' &&
                signedDocUtf8[usp.StartTagEndOffset - 1] == (byte)'>')
            {
                return SpliceBeforeRootClose(signedDocUtf8, usp, buf.WrittenSpan);
            }

            int rawEnd = usp.RawUtf8StartOffset + usp.RawUtf8Length;
            insertAt = signedDocUtf8[..rawEnd].LastIndexOf("</"u8);
            if (insertAt < usp.StartTagEndOffset)
                throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_MALFORMED_XML", "Unable to locate UnsignedSignatureProperties closing tag.");
        }
        else if (unsignedProps is { } up2)
        {
            using (var w = new Utf8XmlWriter(buf, writerOpts))
            {
                w.AddInheritedNamespaceUtf8(""u8, Encoding.UTF8.GetBytes(XadesConstants.XmlDsigNamespace));
                w.AddInheritedNamespaceUtf8("xades"u8, Encoding.UTF8.GetBytes(XadesConstants.Xades132Namespace));
                w.StartElement("xades:UnsignedSignatureProperties");
                _ = writeNewElements(w, null);
                w.EndElement();
                w.Complete();
            }

            if (up2.StartTagEndOffset >= up2.RawUtf8StartOffset + 2 &&
                signedDocUtf8[up2.StartTagEndOffset - 2] == (byte)'/' &&
                signedDocUtf8[up2.StartTagEndOffset - 1] == (byte)'>')
            {
                return SpliceBeforeRootClose(signedDocUtf8, up2, buf.WrittenSpan);
            }

            int rawEnd = up2.RawUtf8StartOffset + up2.RawUtf8Length;
            insertAt = signedDocUtf8[..rawEnd].LastIndexOf("</"u8);
            if (insertAt < up2.StartTagEndOffset)
                throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_MALFORMED_XML", "Unable to locate UnsignedProperties closing tag.");
        }
        else
        {
            using (var w = new Utf8XmlWriter(buf, writerOpts))
            {
                w.AddInheritedNamespaceUtf8(""u8, Encoding.UTF8.GetBytes(XadesConstants.XmlDsigNamespace));
                w.AddInheritedNamespaceUtf8("xades"u8, Encoding.UTF8.GetBytes(XadesConstants.Xades132Namespace));
                w.StartElement("xades:UnsignedProperties");
                w.StartElement("xades:UnsignedSignatureProperties");
                _ = writeNewElements(w, null);
                w.EndElement();
                w.EndElement();
                w.Complete();
            }

            int rawEnd = qp.RawUtf8StartOffset + qp.RawUtf8Length;
            insertAt = signedDocUtf8[..rawEnd].LastIndexOf("</"u8);
            if (insertAt < qp.StartTagEndOffset)
                throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_MALFORMED_XML", "Unable to locate QualifyingProperties closing tag.");
        }

        byte[] updated = new byte[signedDocUtf8.Length + buf.WrittenCount];
        signedDocUtf8[..insertAt].CopyTo(updated);
        buf.WrittenSpan.CopyTo(updated.AsSpan(insertAt));
        signedDocUtf8[insertAt..].CopyTo(updated.AsSpan(insertAt + buf.WrittenCount));
        return updated;
    }

    public static byte[] BuildQualifyingPropertiesXml(
        string signatureId,
        string signedPropertiesId,
        string? qualifyingPropertiesId,
        DateTimeOffset signingTimeUtc,
        X509Certificate2 signerCert,
        XmlDigestAlgorithm digestAlgorithm,
        string targetReferenceUri,
        XadesDataObjectFormat? dataObjectFormat,
        XadesLimits limits)
    {
        byte[] certDigest = XadesConstants.ComputeHash(digestAlgorithm, signerCert.RawDataMemory.Span);
        byte[] issuerSerialDer = XadesTimestampCodec.EncodeIssuerSerial(signerCert);
        string digestAlgUri = XmlSecurityAlgorithmUris.GetUri(digestAlgorithm);
        string signingTimeText = signingTimeUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

        var buf = new ArrayBufferWriter<byte>(1024);
        var writerOpts = new XmlWriterOptions
        {
            MaxDepth = Math.Max(64, limits.MaxDepth),
            MaxNameLength = DefaultMaxWriteNameLength,
            MaxAttributes = Math.Max(64, limits.MaxAttributesPerElement),
            MaxDocumentBytes = Math.Max(1024L * 1024L, limits.MaxInputBytes),
            NamespaceMode = true,
            FragmentMode = true,
        };
        using (var w = new Utf8XmlWriter(buf, writerOpts))
        {
            w.AddInheritedNamespaceUtf8(""u8, Encoding.UTF8.GetBytes(XadesConstants.XmlDsigNamespace));
            w.StartElement("xades:QualifyingProperties");
            w.Attribute("xmlns:xades", XadesConstants.Xades132Namespace);
            w.Attribute("Target", "#" + signatureId);
            if (qualifyingPropertiesId is not null)
                w.Attribute("Id", qualifyingPropertiesId);

            w.StartElement("xades:SignedProperties");
            w.Attribute("Id", signedPropertiesId);

            w.StartElement("xades:SignedSignatureProperties");
            w.StartElement("xades:SigningTime");
            w.Text(signingTimeText);
            w.EndElement(); // SigningTime

            w.StartElement("xades:SigningCertificateV2");
            w.StartElement("xades:Cert");
            w.StartElement("xades:CertDigest");
            w.StartElement("DigestMethod");
            w.Attribute("Algorithm", digestAlgUri);
            w.EndElement();
            w.StartElement("DigestValue");
            w.Base64Value(certDigest);
            w.EndElement();
            w.EndElement(); // CertDigest
            w.StartElement("xades:IssuerSerialV2");
            w.Base64Value(issuerSerialDer);
            w.EndElement();
            w.EndElement(); // Cert
            w.EndElement(); // SigningCertificateV2
            w.EndElement(); // SignedSignatureProperties

            if (dataObjectFormat is not null)
            {
                w.StartElement("xades:SignedDataObjectProperties");
                w.StartElement("xades:DataObjectFormat");
                w.Attribute("ObjectReference", dataObjectFormat.ObjectReference ?? targetReferenceUri);
                if (!string.IsNullOrEmpty(dataObjectFormat.Description))
                {
                    w.StartElement("xades:Description");
                    w.Text(dataObjectFormat.Description);
                    w.EndElement();
                }
                if (!string.IsNullOrEmpty(dataObjectFormat.MimeType))
                {
                    w.StartElement("xades:MimeType");
                    w.Text(dataObjectFormat.MimeType);
                    w.EndElement();
                }
                if (!string.IsNullOrEmpty(dataObjectFormat.Encoding))
                {
                    w.StartElement("xades:Encoding");
                    w.Text(dataObjectFormat.Encoding);
                    w.EndElement();
                }
                w.EndElement(); // DataObjectFormat
                w.EndElement(); // SignedDataObjectProperties
            }

            w.EndElement(); // SignedProperties
            w.EndElement(); // QualifyingProperties
            w.Complete();
        }

        return buf.WrittenSpan.ToArray();
    }

    public static void WriteSignedInfoXml(
        Utf8XmlWriter writer,
        bool includeXmlns,
        XmlCanonicalizationAlgorithm c14nAlg,
        XmlSignatureAlgorithm sigAlg,
        XmlDigestAlgorithm digestAlg,
        string targetRefUri,
        ReadOnlySpan<byte> targetDigest,
        IReadOnlyList<XmlTransformAlgorithm> targetTransforms,
        string signedPropertiesId,
        ReadOnlySpan<byte> signedPropertiesDigest,
        XmlCanonicalizationAlgorithm signedPropsC14nAlg)
    {
        WriteSignedInfoXml(
            writer,
            includeXmlns,
            c14nAlg,
            sigAlg,
            digestAlg,
            [new XadesTargetReferenceSpec(targetRefUri, targetDigest.ToArray(), targetTransforms)],
            signedPropertiesId,
            signedPropertiesDigest,
            signedPropsC14nAlg);
    }

    public static void WriteSignedInfoXml(
        Utf8XmlWriter writer,
        bool includeXmlns,
        XmlCanonicalizationAlgorithm c14nAlg,
        XmlSignatureAlgorithm sigAlg,
        XmlDigestAlgorithm digestAlg,
        IReadOnlyList<XadesTargetReferenceSpec> targetReferences,
        string signedPropertiesId,
        ReadOnlySpan<byte> signedPropertiesDigest,
        XmlCanonicalizationAlgorithm signedPropsC14nAlg,
        string? signatureAlgorithmUri = null)
    {
        writer.StartElement("SignedInfo");
        if (includeXmlns)
            writer.Attribute("xmlns", XadesConstants.XmlDsigNamespace);

        writer.StartElement("CanonicalizationMethod");
        writer.Attribute("Algorithm", XmlSecurityAlgorithmUris.GetUri(c14nAlg));
        writer.EndElement();

        writer.StartElement("SignatureMethod");
        writer.Attribute("Algorithm", signatureAlgorithmUri ?? XmlSecurityAlgorithmUris.GetUri(sigAlg));
        writer.EndElement();

        // Target reference(s) in deterministic order
        for (int i = 0; i < targetReferences.Count; i++)
        {
            XadesTargetReferenceSpec spec = targetReferences[i];
            WriteReferenceXml(writer, spec.Uri, referenceType: null, spec.Transforms, digestAlg, spec.Digest.Span, spec.InclusiveNamespacePrefixes);
        }

        // SignedProperties reference
        WriteReferenceXml(
            writer,
            "#" + signedPropertiesId,
            XadesConstants.SignedPropertiesReferenceType,
            [XadesConstants.MapCanonicalizationToTransform(signedPropsC14nAlg)],
            digestAlg,
            signedPropertiesDigest,
            inclusiveNamespacePrefixes: null);

        writer.EndElement(); // SignedInfo
    }

    private static void WriteReferenceXml(
        Utf8XmlWriter writer,
        string uri,
        string? referenceType,
        IReadOnlyList<XmlTransformAlgorithm> transforms,
        XmlDigestAlgorithm digestAlg,
        ReadOnlySpan<byte> digestBytes,
        IReadOnlyList<string>? inclusiveNamespacePrefixes)
    {
        writer.StartElement("Reference");
        writer.Attribute("URI", uri);
        if (referenceType is not null)
            writer.Attribute("Type", referenceType);

        if (transforms.Count > 0)
        {
            writer.StartElement("Transforms");
            for (int i = 0; i < transforms.Count; i++)
            {
                XmlTransformAlgorithm transform = transforms[i];
                writer.StartElement("Transform");
                writer.Attribute("Algorithm", XmlSecurityAlgorithmUris.GetUri(transform));
                if (inclusiveNamespacePrefixes is { Count: > 0 } &&
                    transform is XmlTransformAlgorithm.ExclusiveC14n10WithoutComments or XmlTransformAlgorithm.ExclusiveC14n10WithComments)
                {
                    writer.StartElement("InclusiveNamespaces");
                    writer.Attribute("xmlns", XadesConstants.ExcC14nNamespace);
                    writer.Attribute("PrefixList", string.Join(' ', inclusiveNamespacePrefixes));
                    writer.EndElement();
                }
                writer.EndElement();
            }
            writer.EndElement();
        }

        writer.StartElement("DigestMethod");
        writer.Attribute("Algorithm", XmlSecurityAlgorithmUris.GetUri(digestAlg));
        writer.EndElement();

        writer.StartElement("DigestValue");
        writer.Base64Value(digestBytes);
        writer.EndElement();

        writer.EndElement(); // Reference
    }

    internal sealed class XadesCanonicalBudget
    {
        public long RemainingCanonicalBytes;
        public long RemainingWorkUnits;

        public XadesCanonicalBudget(XadesLimits limits)
        {
            RemainingCanonicalBytes = limits.MaxExpandedCanonicalBytes;
            RemainingWorkUnits = limits.MaxAggregateWorkUnits;
        }

        public XmlSecurityLimits CreateScopedLimits(XmlSecurityLimits baseLimits, int minInputBytes = 0)
        {
            if (RemainingCanonicalBytes <= 0)
                throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_CANONICAL_BYTES", "Aggregate canonical output bytes exceeded configured limit.");
            if (RemainingWorkUnits <= 0)
                throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_WORK_UNITS", "Aggregate canonical work units exceeded configured limit.");

            return new XmlSecurityLimits
            {
                MaxInputBytes = Math.Max(baseLimits.MaxInputBytes, minInputBytes),
                MaxDecodedCharacters = Math.Max(baseLimits.MaxDecodedCharacters, minInputBytes),
                MaxDepth = baseLimits.MaxDepth,
                MaxAttributesPerElement = baseLimits.MaxAttributesPerElement,
                MaxNamespaceBindings = baseLimits.MaxNamespaceBindings,
                MaxIdsInDocument = baseLimits.MaxIdsInDocument,
                MaxReferences = baseLimits.MaxReferences,
                MaxTransformsPerReference = baseLimits.MaxTransformsPerReference,
                MaxCertificatesInKeyInfo = baseLimits.MaxCertificatesInKeyInfo,
                MaxDecodedBase64Bytes = baseLimits.MaxDecodedBase64Bytes,
                MaxExpandedCanonicalBytes = (int)Math.Min(baseLimits.MaxExpandedCanonicalBytes, RemainingCanonicalBytes),
                MaxAggregateWorkUnits = Math.Min(baseLimits.MaxAggregateWorkUnits, RemainingWorkUnits),
                MaxCandidateVerificationAttempts = baseLimits.MaxCandidateVerificationAttempts,
            };
        }

        public void Debit(long writtenBytes)
        {
            long bytes = Math.Max(0L, writtenBytes);
            RemainingCanonicalBytes -= bytes;
            RemainingWorkUnits -= Math.Max(1L, bytes);
            if (RemainingCanonicalBytes < 0)
                throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_CANONICAL_BYTES", "Aggregate canonical output bytes exceeded configured limit.");
            if (RemainingWorkUnits < 0)
                throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_WORK_UNITS", "Aggregate canonical work units exceeded configured limit.");
        }
    }

    internal static bool IsExclusiveCanonicalization(XmlCanonicalizationAlgorithm alg) =>
        alg is XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments or XmlCanonicalizationAlgorithm.ExclusiveC14n10WithComments;

    internal static IReadOnlyList<string> ResolveInclusivePrefixes(XmlCanonicalizationAlgorithm alg, IReadOnlyList<string>? prefixes) =>
        IsExclusiveCanonicalization(alg) && prefixes is { Count: > 0 } ? prefixes : [];

    public static byte[] ComputeCanonicalDigest(
        ReadOnlySpan<byte> xmlUtf8,
        XmlDigestAlgorithm digestAlg,
        XmlCanonicalizationAlgorithm c14nAlg,
        XmlTargetSelector targetSelector,
        bool excludeEnvelopedSignature,
        XadesLimits limits,
        CancellationToken cancellationToken = default) =>
        ComputeCanonicalDigest(
            xmlUtf8,
            digestAlg,
            c14nAlg,
            targetSelector,
            excludeEnvelopedSignature,
            limits,
            inclusiveNamespacePrefixes: null,
            cancellationToken);

    public static byte[] ComputeCanonicalDigest(
        ReadOnlySpan<byte> xmlUtf8,
        XmlDigestAlgorithm digestAlg,
        XmlCanonicalizationAlgorithm c14nAlg,
        XmlTargetSelector targetSelector,
        bool excludeEnvelopedSignature,
        XadesLimits limits,
        IReadOnlyList<string>? inclusiveNamespacePrefixes,
        CancellationToken cancellationToken = default)
    {
        return Utf8Canonicalizer.ComputeDigest(
            xmlUtf8,
            digestAlg,
            new XmlCanonicalizationOptions
            {
                Algorithm = c14nAlg,
                InclusiveNamespacePrefixes = ResolveInclusivePrefixes(c14nAlg, inclusiveNamespacePrefixes),
                TargetSelector = targetSelector,
                ExcludeEnvelopedSignature = excludeEnvelopedSignature,
                Limits = limits.ToXmlSecurityLimits(),
            },
            cancellationToken);
    }

    public static (byte[] CanonicalBytes, byte[] Digest) ComputeCanonicalBytesAndDigest(
        ReadOnlySpan<byte> xmlUtf8,
        XmlDigestAlgorithm digestAlg,
        XmlCanonicalizationAlgorithm c14nAlg,
        XmlTargetSelector targetSelector,
        bool excludeEnvelopedSignature,
        XadesLimits limits,
        IReadOnlyList<string>? inclusiveNamespacePrefixes,
        CancellationToken cancellationToken = default)
    {
        byte[] canonicalBytes = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(
            xmlUtf8,
            new XmlCanonicalizationOptions
            {
                Algorithm = c14nAlg,
                InclusiveNamespacePrefixes = ResolveInclusivePrefixes(c14nAlg, inclusiveNamespacePrefixes),
                TargetSelector = targetSelector,
                ExcludeEnvelopedSignature = excludeEnvelopedSignature,
                Limits = limits.ToXmlSecurityLimits(),
            },
            cancellationToken);
        byte[] digest = XadesConstants.ComputeHash(digestAlg, canonicalBytes);
        return (canonicalBytes, digest);
    }

    public static byte[] ComputeArchiveTimestampImprint(
        ReadOnlySpan<byte> signedDocUtf8,
        XmlElementView sigElem,
        XadesPackaging packaging,
        XmlDigestAlgorithm atsDigestAlg,
        XmlCanonicalizationAlgorithm atsC14nAlg,
        XmlCanonicalizationAlgorithm targetC14nAlg,
        IReadOnlyList<XmlTransformAlgorithm> targetTransforms,
        string? envelopingObjectId,
        XadesDetachedPayload? detachedPayload,
        XmlElementView? unsignedSigProps,
        int exclusiveArchiveTimestampIndex,
        XadesLimits limits,
        CancellationToken cancellationToken = default) =>
        ComputeArchiveTimestampImprint(
            signedDocUtf8,
            sigElem,
            packaging,
            atsDigestAlg,
            atsC14nAlg,
            targetC14nAlg,
            targetTransforms,
            envelopingObjectId,
            detachedPayload,
            unsignedSigProps,
            exclusiveArchiveTimestampIndex,
            limits,
            targetInclusiveNamespacePrefixes: null,
            spInclusiveNamespacePrefixes: null,
            atsInclusiveNamespacePrefixes: null,
            sharedBudget: null,
            unsignedPropCache: null,
            cancellationToken);

    public static byte[] ComputeArchiveTimestampImprint(
        ReadOnlySpan<byte> signedDocUtf8,
        XmlElementView sigElem,
        XadesPackaging packaging,
        XmlDigestAlgorithm atsDigestAlg,
        XmlCanonicalizationAlgorithm atsC14nAlg,
        XmlCanonicalizationAlgorithm targetC14nAlg,
        IReadOnlyList<XmlTransformAlgorithm> targetTransforms,
        string? envelopingObjectId,
        XadesDetachedPayload? detachedPayload,
        XmlElementView? unsignedSigProps,
        int exclusiveArchiveTimestampIndex,
        XadesLimits limits,
        IReadOnlyList<string>? targetInclusiveNamespacePrefixes,
        IReadOnlyList<string>? spInclusiveNamespacePrefixes,
        IReadOnlyList<string>? atsInclusiveNamespacePrefixes,
        XadesCanonicalBudget? sharedBudget,
        Dictionary<(int ChildIndex, XmlCanonicalizationAlgorithm C14nAlg, string PrefixKey), byte[]>? unsignedPropCache,
        CancellationToken cancellationToken = default)
    {
        HashAlgorithmName hashName = XadesConstants.GetHashAlgorithmName(atsDigestAlg);
        using IncrementalHash hasher = IncrementalHash.CreateHash(hashName);
        return FinalizeArchiveTimestampImprint(
            signedDocUtf8,
            sigElem,
            packaging,
            hasher,
            dataAlreadyFed: false,
            atsC14nAlg,
            targetC14nAlg,
            targetTransforms,
            envelopingObjectId,
            detachedPayload,
            unsignedSigProps,
            exclusiveArchiveTimestampIndex,
            limits,
            targetInclusiveNamespacePrefixes,
            spInclusiveNamespacePrefixes,
            atsInclusiveNamespacePrefixes,
            sharedBudget,
            unsignedPropCache,
            cancellationToken);
    }

    public static byte[] ComputeArchiveTimestampImprintFromPrefedHasher(
        ReadOnlySpan<byte> signedDocUtf8,
        XmlElementView sigElem,
        XadesPackaging packaging,
        IncrementalHash prefedDataHasher,
        XmlCanonicalizationAlgorithm atsC14nAlg,
        XmlElementView? unsignedSigProps,
        int exclusiveArchiveTimestampIndex,
        XadesLimits limits,
        CancellationToken cancellationToken = default) =>
        ComputeArchiveTimestampImprintFromPrefedHasher(
            signedDocUtf8,
            sigElem,
            packaging,
            prefedDataHasher,
            atsC14nAlg,
            unsignedSigProps,
            exclusiveArchiveTimestampIndex,
            limits,
            spInclusiveNamespacePrefixes: null,
            atsInclusiveNamespacePrefixes: null,
            sharedBudget: null,
            unsignedPropCache: null,
            cancellationToken);

    public static byte[] ComputeArchiveTimestampImprintFromPrefedHasher(
        ReadOnlySpan<byte> signedDocUtf8,
        XmlElementView sigElem,
        XadesPackaging packaging,
        IncrementalHash prefedDataHasher,
        XmlCanonicalizationAlgorithm atsC14nAlg,
        XmlElementView? unsignedSigProps,
        int exclusiveArchiveTimestampIndex,
        XadesLimits limits,
        IReadOnlyList<string>? spInclusiveNamespacePrefixes,
        IReadOnlyList<string>? atsInclusiveNamespacePrefixes,
        XadesCanonicalBudget? sharedBudget,
        Dictionary<(int ChildIndex, XmlCanonicalizationAlgorithm C14nAlg, string PrefixKey), byte[]>? unsignedPropCache,
        CancellationToken cancellationToken = default)
    {
        return FinalizeArchiveTimestampImprint(
            signedDocUtf8,
            sigElem,
            packaging,
            prefedDataHasher,
            dataAlreadyFed: true,
            atsC14nAlg,
            targetC14nAlg: atsC14nAlg,
            targetTransforms: [],
            envelopingObjectId: null,
            detachedPayload: null,
            unsignedSigProps,
            exclusiveArchiveTimestampIndex,
            limits,
            targetInclusiveNamespacePrefixes: null,
            spInclusiveNamespacePrefixes,
            atsInclusiveNamespacePrefixes,
            sharedBudget,
            unsignedPropCache,
            cancellationToken);
    }

    private static byte[] FinalizeArchiveTimestampImprint(
        ReadOnlySpan<byte> signedDocUtf8,
        XmlElementView sigElem,
        XadesPackaging packaging,
        IncrementalHash hasher,
        bool dataAlreadyFed,
        XmlCanonicalizationAlgorithm atsC14nAlg,
        XmlCanonicalizationAlgorithm targetC14nAlg,
        IReadOnlyList<XmlTransformAlgorithm> targetTransforms,
        string? envelopingObjectId,
        XadesDetachedPayload? detachedPayload,
        XmlElementView? unsignedSigProps,
        int exclusiveArchiveTimestampIndex,
        XadesLimits limits,
        IReadOnlyList<string>? targetInclusiveNamespacePrefixes,
        IReadOnlyList<string>? spInclusiveNamespacePrefixes,
        IReadOnlyList<string>? atsInclusiveNamespacePrefixes,
        XadesCanonicalBudget? sharedBudget,
        Dictionary<(int ChildIndex, XmlCanonicalizationAlgorithm C14nAlg, string PrefixKey), byte[]>? unsignedPropCache,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        XmlSecurityLimits xmlLimits = limits.ToXmlSecurityLimits();
        XadesCanonicalBudget budget = sharedBudget ?? new XadesCanonicalBudget(limits);
        IReadOnlyList<string> resolvedAtsPrefixes = ResolveInclusivePrefixes(atsC14nAlg, atsInclusiveNamespacePrefixes);
        IReadOnlyList<string> resolvedSpPrefixes = ResolveInclusivePrefixes(atsC14nAlg, spInclusiveNamespacePrefixes ?? atsInclusiveNamespacePrefixes);
        IReadOnlyList<string> resolvedTargetPrefixes = ResolveInclusivePrefixes(targetC14nAlg, targetInclusiveNamespacePrefixes);
        using var hashSink = new IncrementalHashBufferWriter(hasher);

        XmlExpandedName[] sigPath = packaging == XadesPackaging.Enveloped
            ? [new XmlExpandedName(sigElem.OwnerDocument.RootElement.LocalName, sigElem.OwnerDocument.RootElement.NamespaceUri), DsSignatureName]
            : [DsSignatureName];

        // Step 1: Referenced signed data object(s) in order.
        if (!dataAlreadyFed)
        {
            switch (packaging)
            {
                case XadesPackaging.Enveloped:
                {
                    XmlExpandedName rootName = new(sigElem.OwnerDocument.RootElement.LocalName, sigElem.OwnerDocument.RootElement.NamespaceUri);
                    long written = Utf8Canonicalizer.Canonicalize(
                        signedDocUtf8,
                        hashSink,
                        new XmlCanonicalizationOptions
                        {
                            Algorithm = targetC14nAlg,
                            InclusiveNamespacePrefixes = resolvedTargetPrefixes,
                            TargetSelector = XmlTargetSelector.ForWholeDocument(rootName),
                            ExcludeEnvelopedSignature = true,
                            Limits = budget.CreateScopedLimits(xmlLimits),
                        },
                        cancellationToken);
                    budget.Debit(written);
                    break;
                }
                case XadesPackaging.Enveloping:
                {
                    if (string.IsNullOrEmpty(envelopingObjectId))
                        throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_MISSING_OBJECT_ID", "Enveloping object ID is missing.");
                    long written = Utf8Canonicalizer.Canonicalize(
                        signedDocUtf8,
                        hashSink,
                        new XmlCanonicalizationOptions
                        {
                            Algorithm = targetC14nAlg,
                            InclusiveNamespacePrefixes = resolvedTargetPrefixes,
                            TargetSelector = XmlTargetSelector.ForIdentifiedElement(DsObjectName, XmlIdAttributeRule.Id, sigPath),
                            Limits = budget.CreateScopedLimits(xmlLimits),
                        },
                        cancellationToken);
                    budget.Debit(written);
                    break;
                }
                case XadesPackaging.Detached:
                {
                    if (detachedPayload is null)
                        throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_MISSING_DETACHED", "Detached resource is required for ArchiveTimeStamp.");
                    AppendDetachedPayload(hashSink, hasher, detachedPayload.Value, targetC14nAlg, targetTransforms, resolvedTargetPrefixes, xmlLimits, budget, cancellationToken);
                    break;
                }
            }
        }

        // Step 2: SignedProperties (the second ds:Reference in our deterministic ordering).
        XmlExpandedName[] spAncestors = [.. sigPath, DsObjectName, XadesQualifyingPropertiesName];
        long spWritten = Utf8Canonicalizer.Canonicalize(
            signedDocUtf8,
            hashSink,
            new XmlCanonicalizationOptions
            {
                Algorithm = atsC14nAlg,
                InclusiveNamespacePrefixes = resolvedSpPrefixes,
                TargetSelector = XmlTargetSelector.ForIdentifiedElement(XadesSignedPropertiesName, XmlIdAttributeRule.Id, spAncestors),
                Limits = budget.CreateScopedLimits(xmlLimits),
            },
            cancellationToken);
        budget.Debit(spWritten);

        // Step 3: ds:SignedInfo
        long siWritten = Utf8Canonicalizer.Canonicalize(
            signedDocUtf8,
            hashSink,
            new XmlCanonicalizationOptions
            {
                Algorithm = atsC14nAlg,
                InclusiveNamespacePrefixes = resolvedAtsPrefixes,
                TargetSelector = XmlTargetSelector.ForElement(DsSignedInfoName, sigPath),
                Limits = budget.CreateScopedLimits(xmlLimits),
            },
            cancellationToken);
        budget.Debit(siWritten);

        // Step 4: ds:SignatureValue
        long svWritten = Utf8Canonicalizer.Canonicalize(
            signedDocUtf8,
            hashSink,
            new XmlCanonicalizationOptions
            {
                Algorithm = atsC14nAlg,
                InclusiveNamespacePrefixes = resolvedAtsPrefixes,
                TargetSelector = XmlTargetSelector.ForElement(DsSignatureValueName, sigPath),
                Limits = budget.CreateScopedLimits(xmlLimits),
            },
            cancellationToken);
        budget.Debit(svWritten);

        // Step 5: ds:KeyInfo (if present)
        if (FindDirectChild(sigElem, "KeyInfo", XadesConstants.XmlDsigNamespace) is not null)
        {
            long kiWritten = Utf8Canonicalizer.Canonicalize(
                signedDocUtf8,
                hashSink,
                new XmlCanonicalizationOptions
                {
                    Algorithm = atsC14nAlg,
                    InclusiveNamespacePrefixes = resolvedAtsPrefixes,
                    TargetSelector = XmlTargetSelector.ForElement(DsKeyInfoName, sigPath),
                    Limits = budget.CreateScopedLimits(xmlLimits),
                },
                cancellationToken);
            budget.Debit(kiWritten);
        }

        // Step 6: Preceding children of xades:UnsignedSignatureProperties (SignatureTimeStamp, CertificateValues, RevocationValues, prior ArchiveTimeStamps).
        // Canonicalize each preceding child element under the shared aggregate budget and memoize across multiple ArchiveTimeStamps.
        if (unsignedSigProps is { } usp)
        {
            string prefixKey = resolvedAtsPrefixes.Count == 0 ? string.Empty : string.Join(' ', resolvedAtsPrefixes);
            int idx = 0;
            foreach (XmlElementView child in usp.EnumerateElements())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (exclusiveArchiveTimestampIndex >= 0 && idx >= exclusiveArchiveTimestampIndex)
                    break;
                if (idx >= limits.MaxUnsignedProperties)
                    throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "CXML_XADES_LIMIT_UNSIGNED_PROPS", "UnsignedSignatureProperties exceeds configured maximum child count.");

                var cacheKey = (idx, atsC14nAlg, prefixKey);
                if (unsignedPropCache is not null && unsignedPropCache.TryGetValue(cacheKey, out byte[]? cachedCanonical))
                {
                    hasher.AppendData(cachedCanonical);
                }
                else
                {
                    byte[] wrapped = WrapElementWithAncestorNamespaces(signedDocUtf8, child, atsC14nAlg);
                    XmlSecurityLimits scopedLimits = budget.CreateScopedLimits(xmlLimits, minInputBytes: wrapped.Length);
                    var c14nOpts = new XmlCanonicalizationOptions
                    {
                        Algorithm = atsC14nAlg,
                        InclusiveNamespacePrefixes = resolvedAtsPrefixes,
                        Limits = scopedLimits,
                    };

                    if (unsignedPropCache is not null)
                    {
                        byte[] canonicalChild = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(wrapped, c14nOpts, cancellationToken);
                        budget.Debit(canonicalChild.Length);
                        hasher.AppendData(canonicalChild);
                        unsignedPropCache[cacheKey] = canonicalChild;
                    }
                    else
                    {
                        long written = Utf8Canonicalizer.Canonicalize(wrapped, hashSink, c14nOpts, cancellationToken);
                        budget.Debit(written);
                    }
                }
                idx++;
            }
        }

        return hasher.GetHashAndReset();
    }

    private static void AppendDetachedPayload(
        IncrementalHashBufferWriter hashSink,
        IncrementalHash hasher,
        XadesDetachedPayload resource,
        XmlCanonicalizationAlgorithm c14nAlg,
        IReadOnlyList<XmlTransformAlgorithm> transforms,
        IReadOnlyList<string> inclusiveNamespacePrefixes,
        XmlSecurityLimits xmlLimits,
        XadesCanonicalBudget budget,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        switch (resource.ContentKind)
        {
            case XmlDetachedContentKind.BinaryOctets:
            {
                hasher.AppendData(resource.Content.Span);
                break;
            }
            case XmlDetachedContentKind.Base64Text:
            {
                byte[] decoded = DecodeBase64Bounded(Encoding.UTF8.GetString(resource.Content.Span), xmlLimits.MaxDecodedBase64Bytes, "CXML_XADES_LIMIT_BASE64");
                hasher.AppendData(decoded);
                break;
            }
            case XmlDetachedContentKind.CanonicalizedXml:
            {
                XmlCanonicalizationAlgorithm effC14n = c14nAlg;
                if (transforms.Count == 1 && XadesConstants.TryMapTransformToCanonicalization(transforms[0], out XmlCanonicalizationAlgorithm mapped))
                    effC14n = mapped;
                long written = Utf8Canonicalizer.Canonicalize(
                    resource.Content.Span,
                    hashSink,
                    new XmlCanonicalizationOptions
                    {
                        Algorithm = effC14n,
                        InclusiveNamespacePrefixes = ResolveInclusivePrefixes(effC14n, inclusiveNamespacePrefixes),
                        Limits = budget.CreateScopedLimits(xmlLimits),
                    },
                    cancellationToken);
                budget.Debit(written);
                break;
            }
            default:
                throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_UNSUPPORTED_DETACHED_KIND", "Unsupported detached resource kind.");
        }
    }

    internal static byte[] ComputeDetachedDigest(
        XadesDetachedPayload payload,
        XmlDigestAlgorithm digestAlg,
        XmlCanonicalizationAlgorithm c14nAlg,
        XadesLimits limits,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        switch (payload.ContentKind)
        {
            case XmlDetachedContentKind.BinaryOctets:
                if (payload.Content.Length > limits.MaxInputBytes)
                    throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "CXML_XADES_LIMIT_INPUT_BYTES", "Detached payload exceeds configured limit.");
                return XadesConstants.ComputeHash(digestAlg, payload.Content.Span);
            case XmlDetachedContentKind.Base64Text:
                if (payload.Content.Length > limits.MaxInputBytes)
                    throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, "CXML_XADES_LIMIT_INPUT_BYTES", "Detached Base64 payload exceeds configured limit.");
                byte[] decoded = DecodeBase64Bounded(Encoding.UTF8.GetString(payload.Content.Span), limits.MaxDecodedBase64Bytes, "CXML_XADES_LIMIT_BASE64");
                return XadesConstants.ComputeHash(digestAlg, decoded);
            case XmlDetachedContentKind.CanonicalizedXml:
                return Utf8Canonicalizer.ComputeDigest(
                    payload.Content.Span,
                    digestAlg,
                    new XmlCanonicalizationOptions
                    {
                        Algorithm = c14nAlg,
                        Limits = limits.ToXmlSecurityLimits(),
                    },
                    cancellationToken);
            default:
                throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_XADES_UNSUPPORTED_DETACHED_KIND", "Unsupported detached resource kind.");
        }
    }

    /// <summary>
    /// Wraps a subtree slice with the exact in-scope namespace declarations (and Inclusive C14N <c>xml:*</c> attributes) from its ancestors so
    /// <see cref="Utf8Canonicalizer"/> can canonicalize individual <c>UnsignedSignatureProperties</c> children deterministically.
    /// </summary>
    internal static byte[] WrapElementWithAncestorNamespaces(
        ReadOnlySpan<byte> docUtf8,
        XmlElementView element,
        XmlCanonicalizationAlgorithm c14nAlg)
    {
        ReadOnlySpan<byte> raw = docUtf8.Slice(element.RawUtf8StartOffset, element.RawUtf8Length);
        int firstTagEnd = element.StartTagEndOffset - element.RawUtf8StartOffset;
        if (firstTagEnd <= 0 || firstTagEnd > raw.Length)
            return raw.ToArray();

        // Collect all in-scope namespace bindings on this element (nearest declaration wins).
        var bindings = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (XmlNamespaceView ns in element.EnumerateNamespaces())
            bindings.TryAdd(ns.Prefix, ns.NamespaceUri);

        // Determine which xmlns declarations are already lexically present on this element's own start tag,
        // and locate any own xml:base attribute span for C14N 1.1 relative base fixup.
        var ownDeclared = new HashSet<string>(StringComparer.Ordinal);
        int ownBaseAttrStart = -1;
        int ownBaseAttrEnd = -1;
        var tagReader = new Utf8XmlReader(raw);
        if (tagReader.Read() && tagReader.TokenType == XmlTokenType.StartElement)
        {
            while (tagReader.Read() && tagReader.TokenType == XmlTokenType.Attribute)
            {
                ReadOnlySpan<byte> name = tagReader.NameSpan;
                if (name.SequenceEqual("xmlns"u8))
                    ownDeclared.Add(string.Empty);
                else if (name.StartsWith("xmlns:"u8))
                    ownDeclared.Add(Encoding.UTF8.GetString(name[6..]));
                else if (name.SequenceEqual("xml:base"u8))
                {
                    ownBaseAttrStart = checked((int)tagReader.TokenStartIndex);
                    ownBaseAttrEnd = checked((int)tagReader.BytesConsumed);
                }
            }
        }

        bool selfClosing = firstTagEnd >= 2 && raw[firstTagEnd - 2] == (byte)'/';
        int insertNsAt = selfClosing ? firstTagEnd - 2 : firstTagEnd - 1;

        // Per W3C Exc-C14N §3, ancestor xml:* attributes are NEVER inherited under Exclusive C14N.
        // Under Inclusive C14N 1.0/1.1 (§2.4), inherit xml:lang, xml:space, and xml:base (with C14N 1.1 relative xml:base fixup via XmlBaseUri.JoinC14n11), never xml:id.
        var xmlAttrs = new Dictionary<string, string>(StringComparer.Ordinal);
        var ownXmlAttrs = new HashSet<string>(StringComparer.Ordinal);
        bool stripOwnBaseAttr = false;
        bool isExclusive = IsExclusiveCanonicalization(c14nAlg);
        if (!isExclusive)
        {
            bool isC14n11 = c14nAlg is XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments or XmlCanonicalizationAlgorithm.InclusiveC14n11WithComments;
            List<string>? baseChain = isC14n11 ? [] : null;
            string? ownBaseValue = null;

            foreach (XmlAttributeView attr in element.EnumerateAttributes())
            {
                if (attr.NamespaceUriEquals(XmlNamespace))
                {
                    ownXmlAttrs.Add(attr.LocalName);
                    if (attr.LocalNameEquals("base"u8))
                        ownBaseValue = attr.Value;
                }
            }

            XmlElementView? cur = element.Parent;
            while (cur is { } e)
            {
                foreach (XmlAttributeView attr in e.EnumerateAttributes())
                {
                    if (!attr.NamespaceUriEquals(XmlNamespace))
                        continue;

                    if (attr.LocalNameEquals("lang"u8) || attr.LocalNameEquals("space"u8))
                    {
                        xmlAttrs.TryAdd(attr.LocalName, attr.Value);
                    }
                    else if (attr.LocalNameEquals("base"u8))
                    {
                        if (isC14n11)
                            baseChain!.Add(attr.Value);
                        else
                            xmlAttrs.TryAdd("base", attr.Value);
                    }
                }
                cur = e.Parent;
            }

            if (isC14n11 && baseChain!.Count > 0)
            {
                // Join ancestor xml:base values from outermost ancestor down toward element per W3C C14N 1.1 §2.4 / Appendix A.
                string accumulatedBase = baseChain[^1];
                for (int i = baseChain.Count - 2; i >= 0; i--)
                    accumulatedBase = XmlBaseUri.JoinC14n11(accumulatedBase, baseChain[i]);

                string resolvedBase;
                if (ownBaseValue is not null)
                {
                    resolvedBase = XmlBaseUri.JoinC14n11(accumulatedBase, ownBaseValue);
                    if (ownBaseAttrStart >= 0 && ownBaseAttrEnd > ownBaseAttrStart && ownBaseAttrEnd <= insertNsAt)
                    {
                        stripOwnBaseAttr = true;
                        ownXmlAttrs.Remove("base");
                    }
                }
                else if (baseChain.Count == 1)
                {
                    // Normalize single omitted ancestor's xml:base (strips fragment, resolves dot-segments, normalizes trailing "..").
                    resolvedBase = XmlBaseUri.JoinC14n11(accumulatedBase, string.Empty);
                }
                else
                {
                    resolvedBase = accumulatedBase;
                }

                if (resolvedBase.Length > 0)
                    xmlAttrs["base"] = resolvedBase;
            }
        }

        int extraCount = 0;
        int maxNameLen = DefaultMaxWriteNameLength;
        foreach ((string prefix, _) in bindings)
        {
            if (prefix.Equals("xml", StringComparison.Ordinal) || ownDeclared.Contains(prefix))
                continue;
            extraCount++;
            int nameLen = prefix.Length == 0 ? 5 : 6 + prefix.Length;
            if (nameLen > maxNameLen)
                maxNameLen = nameLen;
        }
        foreach ((string localName, _) in xmlAttrs)
        {
            if (ownXmlAttrs.Contains(localName))
                continue;
            extraCount++;
            int nameLen = 4 + localName.Length;
            if (nameLen > maxNameLen)
                maxNameLen = nameLen;
        }

        if (extraCount == 0 && !stripOwnBaseAttr)
            return raw.ToArray();

        ReadOnlySpan<byte> extraBytes = ReadOnlySpan<byte>.Empty;
        using XmlPooledBufferWriter? attrBuffer = extraCount > 0
            ? new XmlPooledBufferWriter((int)Math.Min((long)extraCount * 48L, 65536L), zeroBuffersOnDispose: true)
            : null;
        if (attrBuffer is not null)
        {
            using (var xmlWriter = new Utf8XmlWriter(attrBuffer, new XmlWriterOptions
            {
                MaxDepth = 1,
                MaxNameLength = maxNameLen,
                MaxAttributes = extraCount,
                MaxDocumentBytes = Math.Max((long)docUtf8.Length * 6L + 1024L, 65536L),
                NamespaceMode = true,
            }))
            {
                xmlWriter.StartElementUtf8("_"u8);
                foreach ((string prefix, string uri) in bindings)
                {
                    if (prefix.Equals("xml", StringComparison.Ordinal) || ownDeclared.Contains(prefix))
                        continue;
                    xmlWriter.Attribute(prefix.Length == 0 ? "xmlns" : "xmlns:" + prefix, uri);
                }
                foreach ((string localName, string value) in xmlAttrs)
                {
                    if (!ownXmlAttrs.Contains(localName))
                        xmlWriter.Attribute("xml:" + localName, value);
                }
                xmlWriter.EndElement();
                xmlWriter.Complete();
            }
            extraBytes = attrBuffer.WrittenSpan[2..^2];
        }

        if (!stripOwnBaseAttr)
        {
            byte[] result = new byte[raw.Length + extraBytes.Length];
            raw[..insertNsAt].CopyTo(result);
            extraBytes.CopyTo(result.AsSpan(insertNsAt));
            raw[insertNsAt..].CopyTo(result.AsSpan(insertNsAt + extraBytes.Length));
            return result;
        }

        int removedLen = ownBaseAttrEnd - ownBaseAttrStart;
        byte[] rewritten = new byte[raw.Length - removedLen + extraBytes.Length];
        int dst = 0;
        raw[..ownBaseAttrStart].CopyTo(rewritten.AsSpan(dst));
        dst += ownBaseAttrStart;
        int midLen = insertNsAt - ownBaseAttrEnd;
        if (midLen > 0)
        {
            raw.Slice(ownBaseAttrEnd, midLen).CopyTo(rewritten.AsSpan(dst));
            dst += midLen;
        }
        if (!extraBytes.IsEmpty)
        {
            extraBytes.CopyTo(rewritten.AsSpan(dst));
            dst += extraBytes.Length;
        }
        raw[insertNsAt..].CopyTo(rewritten.AsSpan(dst));
        return rewritten;
    }

    public static byte[] DecodeBase64Bounded(string base64Text, int maxDecodedBytes, string limitCode)
    {
        if (string.IsNullOrWhiteSpace(base64Text))
            throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_INVALID_BASE64", "Base64 element content is empty.");

        // Quick upper bound check before decoding (accounting for exact trailing '=' padding).
        int nonWsLen = 0;
        char last1 = '\0';
        char last2 = '\0';
        char last3 = '\0';
        for (int i = 0; i < base64Text.Length; i++)
        {
            char c = base64Text[i];
            if (!char.IsWhiteSpace(c))
            {
                nonWsLen++;
                last3 = last2;
                last2 = last1;
                last1 = c;
            }
        }
        int padding = 0;
        if (nonWsLen >= 4)
        {
            if (last1 == '=') padding++;
            if (last2 == '=') padding++;
        }
        long estimatedMax = ((long)(nonWsLen / 4) + 1L) * 3L;
        long decodedEstimate = ((long)(nonWsLen / 4) * 3L) - padding;
        if (decodedEstimate > maxDecodedBytes)
            throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, limitCode, "Base64 payload exceeds configured limit.");

        int bufLen = (int)Math.Min(estimatedMax, (long)maxDecodedBytes + 3L);
        byte[]? rented = bufLen > 256 ? ArrayPool<byte>.Shared.Rent(bufLen) : null;
        StackBuffer256<byte> stackBufStorage = default;
        Span<byte> buffer = rented is not null ? rented.AsSpan(0, bufLen) : stackBufStorage.AsSpan(bufLen);
        try
        {
            if (!Convert.TryFromBase64String(base64Text, buffer, out int written))
                throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_INVALID_BASE64", "Base64 element content is invalid.");
            if (padding == 2 && last3 is not ('A' or 'Q' or 'g' or 'w'))
                throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_INVALID_BASE64", "Base64 element content has non-canonical padding bits.");
            if (padding == 1 && last2 is not ('A' or 'E' or 'I' or 'M' or 'Q' or 'U' or 'Y' or 'c' or 'g' or 'k' or 'o' or 's' or 'w' or '0' or '4' or '8'))
                throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_XADES_INVALID_BASE64", "Base64 element content has non-canonical padding bits.");
            if (written > maxDecodedBytes)
                throw new XmlSecurityException(XmlSecurityFailureKind.LimitExceeded, limitCode, "Decoded Base64 payload exceeds configured limit.");

            return buffer[..written].ToArray();
        }
        finally
        {
            if (rented is not null)
                ArrayPool<byte>.Shared.Return(rented, clearArray: true);
            else
                CryptographicOperations.ZeroMemory(buffer);
        }
    }

    public static XmlElementView? FindDirectChild(XmlElementView parent, string localName, string namespaceUri)
    {
        foreach (XmlElementView child in parent.EnumerateElements())
        {
            if (child.LocalNameEquals(localName) && child.NamespaceUriEquals(namespaceUri))
                return child;
        }
        return null;
    }

    public static XmlElementView? FindSingleDescendant(XmlElementView root, string localName, string namespaceUri)
    {
        XmlElementView? found = null;
        foreach (XmlElementView elem in root.EnumerateDescendants(includeSelf: true))
        {
            if (elem.LocalNameEquals(localName) && elem.NamespaceUriEquals(namespaceUri))
            {
                if (found is not null)
                    throw new XmlSecurityException(XmlSecurityFailureKind.AmbiguousTarget, "CXML_XADES_AMBIGUOUS_ELEMENT", $"Multiple <{localName}> elements found where exactly one is required.");
                found = elem;
            }
        }
        return found;
    }

    public static int CountDescendants(XmlElementView root, string localName, string namespaceUri)
    {
        int count = 0;
        foreach (XmlElementView elem in root.EnumerateDescendants(includeSelf: true))
        {
            if (elem.LocalNameEquals(localName) && elem.NamespaceUriEquals(namespaceUri))
                count++;
        }
        return count;
    }

    public static bool IsXmlWhitespace(byte b) => b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n';
}
