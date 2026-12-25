using System.Buffers;
using System.Buffers.Text;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using CoreXml.CoreWCF;
using CoreXml.Cryptography;
using CoreXml.Internal;
using System.Xml;

namespace CoreXml.CoreWCF.Security;

/// <summary>
/// Bounded, DTD-prohibiting UTF-8 serializer and deserializer for WS-Trust 1.3 and WS-Trust 1.4
/// <c>RequestSecurityToken</c> (RST), <c>RequestSecurityTokenResponse</c> (RSTR), and
/// <c>RequestSecurityTokenResponseCollection</c> (RSTRC) messages.
/// Preserves exact byte-for-byte whitespace of <c>wst:RequestedSecurityToken</c> so issued SAML 2.0 XMLDSig signatures verify intact.
/// </summary>
public static class WsTrustSerializer
{
    private const string WsuNamespace = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd";
    private const string WsseNamespace = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd";
    private const string XmlDsigNamespace = "http://www.w3.org/2000/09/xmldsig#";
    private const string Saml2KeyIdValueType = "http://docs.oasis-open.org/wss/oasis-wss-saml-token-profile-1.1#SAMLID";

    private static ReadOnlySpan<byte> WsTrust13NamespaceUtf8 => "http://docs.oasis-open.org/ws-sx/ws-trust/200512"u8;
    private static ReadOnlySpan<byte> WsTrust14NamespaceUtf8 => "http://docs.oasis-open.org/ws-sx/ws-trust/200802"u8;
    private static ReadOnlySpan<byte> WsPolicyNamespaceUtf8 => "http://schemas.xmlsoap.org/ws/2004/09/policy"u8;
    private static ReadOnlySpan<byte> WsaNamespaceUtf8 => "http://www.w3.org/2005/08/addressing"u8;
    private static ReadOnlySpan<byte> WsuNamespaceUtf8 => "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd"u8;
    private static ReadOnlySpan<byte> WsseNamespaceUtf8 => "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd"u8;
    private static ReadOnlySpan<byte> XmlDsigNamespaceUtf8 => "http://www.w3.org/2000/09/xmldsig#"u8;
    private static ReadOnlySpan<byte> Saml2NamespaceUtf8 => "urn:oasis:names:tc:SAML:2.0:assertion"u8;

    /// <summary>Serializes a WS-Trust 1.3/1.4 <see cref="WsTrustRequestSecurityToken"/> to UTF-8 XML bytes.</summary>
    public static byte[] SerializeRst(WsTrustRequestSecurityToken request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.RequestType, nameof(request));
        if (!Enum.IsDefined(request.Version))
            throw new ArgumentOutOfRangeException(nameof(request), "Invalid WsTrustVersion.");

        using var buffer = new XmlPooledBufferWriter(512, zeroBuffersOnDispose: true);
        using (var writer = new Utf8XmlWriter(buffer, maxDepth: 64, maxNameLength: 256, maxAttributes: 32, maxDocumentBytes: 16 * 1024 * 1024, namespaceMode: true, lexicalMode: true))
        {
            writer.StartElement("wst:RequestSecurityToken");
            writer.Attribute("xmlns:wst", WsTrustConstants.WsTrust13Namespace);
            if (request.Version == WsTrustVersion.WsTrust14 || !request.ActAsRawXmlUtf8.IsEmpty)
                writer.Attribute("xmlns:wst14", WsTrustConstants.WsTrust14Namespace);
            if (!string.IsNullOrWhiteSpace(request.Context))
                writer.Attribute("Context", request.Context);

            writer.StartElement("wst:RequestType");
            writer.Text(request.RequestType);
            writer.EndElement();

            if (!string.IsNullOrWhiteSpace(request.TokenType))
            {
                writer.StartElement("wst:TokenType");
                writer.Text(request.TokenType);
                writer.EndElement();
            }

            if (request.AppliesTo is not null)
                WriteAppliesTo(writer, request.AppliesTo);

            if (!string.IsNullOrWhiteSpace(request.KeyType))
            {
                writer.StartElement("wst:KeyType");
                writer.Text(request.KeyType);
                writer.EndElement();
            }

            if (request.KeySize is int keySize)
            {
                if (keySize <= 0)
                    throw new ArgumentOutOfRangeException(nameof(request), "KeySize must be positive.");
                writer.StartElement("wst:KeySize");
                writer.TextValue(keySize);
                writer.EndElement();
            }

            if (request.Lifetime is not null)
                WriteLifetime(writer, request.Lifetime);

            if (!request.UseKeyCertificateDer.IsEmpty)
            {
                writer.StartElement("wst:UseKey");
                writer.StartElement("ds:KeyInfo");
                writer.Attribute("xmlns:ds", XmlDsigNamespace);
                writer.StartElement("ds:X509Data");
                writer.StartElement("ds:X509Certificate");
                WriteBase64Text(writer, request.UseKeyCertificateDer.Span);
                writer.EndElement();
                writer.EndElement();
                writer.EndElement();
                writer.EndElement();
            }
            else if (!request.UseKeyRawXmlUtf8.IsEmpty)
            {
                writer.StartElement("wst:UseKey");
                writer.WriteRawUtf8(request.UseKeyRawXmlUtf8.Span);
                writer.EndElement();
            }

            if (!request.ActAsRawXmlUtf8.IsEmpty)
            {
                writer.StartElement("wst14:ActAs");
                writer.WriteRawUtf8(request.ActAsRawXmlUtf8.Span);
                writer.EndElement();
            }

            if (request.Claims.Count > 0)
            {
                string dialect = string.IsNullOrWhiteSpace(request.ClaimsDialect)
                    ? WsTrustConstants.IdentityClaimsDialect
                    : request.ClaimsDialect;
                writer.StartElement("wst:Claims");
                writer.Attribute("Dialect", dialect);
                for (int i = 0; i < request.Claims.Count; i++)
                {
                    WsTrustClaimType claim = request.Claims[i]
                        ?? throw new ArgumentException("Claims collection cannot contain null entries.", nameof(request));
                    writer.StartElement("i:ClaimType");
                    writer.Attribute("xmlns:i", dialect);
                    writer.Attribute("Uri", claim.Uri);
                    if (claim.IsOptional)
                        writer.Attribute("Optional", "true");
                    writer.EndElement();
                }
                writer.EndElement();
            }

            writer.EndElement();
            writer.Complete();
        }

        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>Deserializes a bounded WS-Trust 1.3/1.4 <c>RequestSecurityToken</c> (RST) from UTF-8 XML bytes.</summary>
    public static WsTrustRequestSecurityToken DeserializeRst(ReadOnlySpan<byte> utf8Xml, XmlSecurityLimits? limits = null)
    {
        XmlSecurityLimits effectiveLimits = limits ?? XmlSecurityLimits.Default;
        ValidateInputBounds(utf8Xml, effectiveLimits);

        var reader = new Utf8XmlReader(utf8Xml, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
        {
            MaxDepth = effectiveLimits.MaxDepth,
            MaxAttributes = effectiveLimits.MaxAttributesPerElement,
            MaxNamespaceDeclarations = effectiveLimits.MaxNamespaceBindings,
            SkipComments = false,
            SkipProcessingInstructions = false,
            SkipWhitespace = false,
        }));

        using var tag = new Utf8XmlStartTag(512, 16, zeroBuffersOnDispose: true);
        using var nsResolver = new Utf8XmlNamespaceResolver(effectiveLimits.MaxNamespaceBindings);
        using var textBuffer = new XmlPooledBufferWriter(256, zeroBuffersOnDispose: true);
        using var sliceScratch = new XmlPooledBufferWriter(512, zeroBuffersOnDispose: true);
        var ancestorNs = new List<(int Depth, byte[] Prefix, byte[] Uri)>(4);

        WsTrustRequestSecurityToken? result = null;
        string? requestType = null;

        int depth = 0;
        RstSlot slot2 = RstSlot.None;
        RstLeaf leaf = RstLeaf.None;

        // ActAs tracking
        bool seenActAs = false;
        bool seenActAsChild = false;
        int actAsChildStart = -1;

        // UseKey tracking
        int useKeyChildStart = -1;
        int useKeyChildNameEnd = -1;
        bool useKeyChildIsKeyInfo = false;
        int useKeyBindingCount = 0;
        bool useKeyDone = false;

        // Singleton element tracking
        bool seenAppliesTo = false;
        bool seenRequestType = false;
        bool seenTokenType = false;
        bool seenKeyType = false;
        bool seenKeySize = false;
        bool seenLifetime = false;
        bool seenUseKey = false;
        bool seenEntropy = false;
        bool seenBinarySecretInEntropy = false;
        bool hasAppliesToEpr = false;
        int eprStart = -1;
        int eprNameEnd = -1;
        int eprBindingCount = 0;
        bool eprRequiresFullReader = false;
        string? eprAddress = null;
        bool seenEprAddress = false;
        bool inEprAddress = false;
        bool eprAddressHasChild = false;

        // Lifetime tracking
        bool seenLifetimeCreated = false;
        bool seenLifetimeExpires = false;
        DateTimeOffset? lifetimeCreated = null;
        DateTimeOffset? lifetimeExpires = null;

        long workUnits = 0;

        try
        {
            bool more = reader.Read();
            while (more)
            {
                if (++workUnits > effectiveLimits.MaxAggregateWorkUnits)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_WORK_UNITS");

                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    int start = checked((int)reader.TokenStartIndex);
                    if (!tag.TryReadStartTag(ref reader, nsResolver, stageNamespaceDeclarations: true))
                        break;

                    depth++;
                    workUnits += tag.AttributeCount;
                    if (workUnits > effectiveLimits.MaxAggregateWorkUnits)
                        throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_WORK_UNITS");

                    ReadOnlySpan<byte> local = tag.ElementLocalNameUtf8;
                    ReadOnlySpan<byte> ns = tag.ElementNamespaceUriUtf8;

                    if (depth <= 4)
                        CaptureNamespaceDeclarations(tag, depth, ancestorNs);

                    if (depth == 1)
                    {
                        if (!local.SequenceEqual("RequestSecurityToken"u8) || !IsWsTrustNamespaceUtf8(ns))
                            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WST_INVALID_RST_ROOT");

                        result = new WsTrustRequestSecurityToken
                        {
                            Version = ns.SequenceEqual(WsTrust14NamespaceUtf8)
                                ? WsTrustVersion.WsTrust14
                                : WsTrustVersion.WsTrust13,
                            Context = tag.TryGetAttributeValue(ReadOnlySpan<byte>.Empty, "Context"u8, out ReadOnlySpan<byte> ctx)
                                ? Encoding.UTF8.GetString(ctx)
                                : null,
                        };
                    }
                    else if (depth == 2)
                    {
                        slot2 = RstSlot.None;
                        leaf = RstLeaf.None;

                        if (ns.SequenceEqual(WsTrust14NamespaceUtf8) && local.SequenceEqual("ActAs"u8))
                        {
                            if (seenActAs)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WST_DUPLICATE_ACT_AS");
                            seenActAs = true;
                            seenActAsChild = false;
                            actAsChildStart = -1;
                            result!.Version = WsTrustVersion.WsTrust14;
                            slot2 = RstSlot.ActAs;
                        }
                        else if (ns.SequenceEqual(WsPolicyNamespaceUtf8) && local.SequenceEqual("AppliesTo"u8))
                        {
                            if (seenAppliesTo)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WST_DUPLICATE_APPLIES_TO");
                            seenAppliesTo = true;
                            slot2 = RstSlot.AppliesTo;
                            hasAppliesToEpr = false;
                        }
                        else if (IsWsTrustNamespaceUtf8(ns))
                        {
                            if (local.SequenceEqual("RequestType"u8))
                            {
                                if (seenRequestType)
                                    throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WST_DUPLICATE_REQUEST_TYPE");
                                seenRequestType = true;
                                leaf = RstLeaf.RequestType;
                                textBuffer.Reset();
                            }
                            else if (local.SequenceEqual("TokenType"u8))
                            {
                                if (seenTokenType)
                                    throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WST_DUPLICATE_TOKEN_TYPE");
                                seenTokenType = true;
                                leaf = RstLeaf.TokenType;
                                textBuffer.Reset();
                            }
                            else if (local.SequenceEqual("KeyType"u8))
                            {
                                if (seenKeyType)
                                    throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WST_DUPLICATE_KEY_TYPE");
                                seenKeyType = true;
                                leaf = RstLeaf.KeyType;
                                textBuffer.Reset();
                            }
                            else if (local.SequenceEqual("KeySize"u8))
                            {
                                if (seenKeySize)
                                    throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WST_DUPLICATE_KEY_SIZE");
                                seenKeySize = true;
                                leaf = RstLeaf.KeySize;
                                textBuffer.Reset();
                            }
                            else if (local.SequenceEqual("Lifetime"u8))
                            {
                                if (seenLifetime)
                                    throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WST_DUPLICATE_LIFETIME");
                                seenLifetime = true;
                                seenLifetimeCreated = false;
                                seenLifetimeExpires = false;
                                slot2 = RstSlot.Lifetime;
                                lifetimeCreated = null;
                                lifetimeExpires = null;
                            }
                            else if (local.SequenceEqual("UseKey"u8))
                            {
                                if (seenUseKey)
                                    throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WST_DUPLICATE_USE_KEY");
                                seenUseKey = true;
                                slot2 = RstSlot.UseKey;
                                useKeyDone = false;
                                useKeyChildStart = -1;
                            }
                            else if (local.SequenceEqual("Entropy"u8))
                            {
                                if (seenEntropy)
                                    throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WST_DUPLICATE_ENTROPY");
                                seenEntropy = true;
                                seenBinarySecretInEntropy = false;
                                slot2 = RstSlot.Entropy;
                            }
                            else if (local.SequenceEqual("Claims"u8))
                            {
                                slot2 = RstSlot.Claims;
                                if (tag.TryGetAttributeValue(ReadOnlySpan<byte>.Empty, "Dialect"u8, out ReadOnlySpan<byte> dialect))
                                    result!.ClaimsDialect = Encoding.UTF8.GetString(dialect);
                            }
                        }
                    }
                    else if (depth == 3)
                    {
                        if (slot2 == RstSlot.ActAs)
                        {
                            if (seenActAsChild || actAsChildStart >= 0)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WST_DUPLICATE_ACT_AS");
                            seenActAsChild = true;
                            actAsChildStart = start;
                        }
                        else if (slot2 == RstSlot.UseKey)
                        {
                            if (useKeyDone || useKeyChildStart >= 0)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WST_DUPLICATE_USE_KEY");
                            useKeyChildStart = start;
                            useKeyChildNameEnd = start + 1 + tag.ElementNameUtf8.Length;
                            useKeyChildIsKeyInfo = ns.SequenceEqual(XmlDsigNamespaceUtf8) && local.SequenceEqual("KeyInfo"u8);
                            useKeyBindingCount = CountBindingsBeforeDepth(ancestorNs, depth);
                        }
                        else if (slot2 == RstSlot.AppliesTo &&
                            ns.SequenceEqual(WsaNamespaceUtf8) && local.SequenceEqual("EndpointReference"u8))
                        {
                            if (hasAppliesToEpr)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WST_DUPLICATE_APPLIES_TO");
                            hasAppliesToEpr = true;
                            eprStart = start;
                            eprNameEnd = start + 1 + tag.ElementNameUtf8.Length;
                            eprBindingCount = CountBindingsBeforeDepth(ancestorNs, depth);
                            eprRequiresFullReader = false;
                            eprAddress = null;
                            seenEprAddress = false;
                            inEprAddress = false;
                            eprAddressHasChild = false;
                        }
                        else if (slot2 == RstSlot.Lifetime && ns.SequenceEqual(WsuNamespaceUtf8))
                        {
                            if (local.SequenceEqual("Created"u8))
                            {
                                if (seenLifetimeCreated)
                                    throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WST_DUPLICATE_LIFETIME_CREATED");
                                seenLifetimeCreated = true;
                                leaf = RstLeaf.LifetimeCreated;
                                textBuffer.Reset();
                            }
                            else if (local.SequenceEqual("Expires"u8))
                            {
                                if (seenLifetimeExpires)
                                    throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WST_DUPLICATE_LIFETIME_EXPIRES");
                                seenLifetimeExpires = true;
                                leaf = RstLeaf.LifetimeExpires;
                                textBuffer.Reset();
                            }
                        }
                        else if (slot2 == RstSlot.Entropy && IsWsTrustNamespaceUtf8(ns) && local.SequenceEqual("BinarySecret"u8))
                        {
                            if (seenBinarySecretInEntropy)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WST_DUPLICATE_BINARY_SECRET");
                            seenBinarySecretInEntropy = true;
                        }
                        else if (slot2 == RstSlot.Claims && local.SequenceEqual("ClaimType"u8))
                        {
                            if (!tag.TryGetAttributeValue(ReadOnlySpan<byte>.Empty, "Uri"u8, out ReadOnlySpan<byte> uriUtf8) ||
                                XmlWhitespace.IsAllXmlWhitespace(uriUtf8))
                            {
                                throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_WST_INVALID_CLAIM");
                            }
                            string uri = Encoding.UTF8.GetString(uriUtf8);
                            if (string.IsNullOrWhiteSpace(uri))
                                throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_WST_INVALID_CLAIM");
                            bool isOptional = tag.TryGetAttributeValue(ReadOnlySpan<byte>.Empty, "Optional"u8, out ReadOnlySpan<byte> optUtf8) &&
                                Ascii.EqualsIgnoreCase(optUtf8, "true"u8);
                            result!.Claims.Add(new WsTrustClaimType(uri, isOptional));
                        }
                    }
                    else if (depth == 4 && slot2 == RstSlot.AppliesTo && hasAppliesToEpr && !eprRequiresFullReader)
                    {
                        if (ns.SequenceEqual(WsaNamespaceUtf8))
                        {
                            if (local.SequenceEqual("Address"u8))
                            {
                                if (seenEprAddress)
                                    throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WST_DUPLICATE_EPR_ADDRESS");
                                seenEprAddress = true;
                                inEprAddress = true;
                                leaf = RstLeaf.EprAddress;
                                textBuffer.Reset();
                            }
                            else if (local.SequenceEqual("ReferenceParameters"u8) || local.SequenceEqual("Metadata"u8))
                            {
                                eprRequiresFullReader = true;
                            }
                        }
                    }
                    else if (depth == 5 && slot2 == RstSlot.AppliesTo && inEprAddress)
                    {
                        eprAddressHasChild = true;
                        eprRequiresFullReader = true;
                        leaf = RstLeaf.None;
                    }

                    continue;
                }

                if (reader.TokenType is XmlTokenType.Text or XmlTokenType.CData or XmlTokenType.Whitespace)
                {
                    if (leaf != RstLeaf.None)
                        WsSecurityXmlHelpers.AppendReaderValueUtf8(in reader, textBuffer);
                }
                else if (reader.TokenType == XmlTokenType.EndElement)
                {
                    if (leaf != RstLeaf.None)
                    {
                        switch (leaf)
                        {
                            case RstLeaf.RequestType when depth == 2:
                                requestType = DecodeTrimmedString(textBuffer.WrittenSpan);
                                break;
                            case RstLeaf.TokenType when depth == 2:
                                result!.TokenType = DecodeTrimmedString(textBuffer.WrittenSpan);
                                break;
                            case RstLeaf.KeyType when depth == 2:
                                result!.KeyType = DecodeTrimmedString(textBuffer.WrittenSpan);
                                break;
                            case RstLeaf.KeySize when depth == 2:
                                result!.KeySize = ParsePositiveInt(textBuffer.WrittenSpan);
                                break;
                            case RstLeaf.LifetimeCreated when depth == 3:
                                lifetimeCreated = ParseLifetimeTimestamp(textBuffer.WrittenSpan);
                                break;
                            case RstLeaf.LifetimeExpires when depth == 3:
                                lifetimeExpires = ParseLifetimeTimestamp(textBuffer.WrittenSpan);
                                break;
                            case RstLeaf.EprAddress when depth == 4:
                                if (!eprAddressHasChild)
                                    eprAddress = DecodeTrimmedString(textBuffer.WrittenSpan);
                                inEprAddress = false;
                                break;
                        }
                        leaf = RstLeaf.None;
                    }

                    if (depth == 3)
                    {
                        if (slot2 == RstSlot.ActAs && actAsChildStart >= 0)
                        {
                            int actAsChildEnd = checked((int)reader.BytesConsumed);
                            result!.ActAsRawXmlUtf8 = utf8Xml.Slice(actAsChildStart, actAsChildEnd - actAsChildStart).ToArray();
                            actAsChildStart = -1;
                        }
                        else if (slot2 == RstSlot.UseKey && useKeyChildStart >= 0 && !useKeyDone)
                        {
                            int useKeyChildEnd = checked((int)reader.BytesConsumed);
                            ReadOnlySpan<byte> rawSlice = BuildSliceWithInheritedNamespaces(
                                utf8Xml.Slice(useKeyChildStart, useKeyChildEnd - useKeyChildStart),
                                useKeyChildNameEnd - useKeyChildStart,
                                ancestorNs,
                                useKeyBindingCount,
                                sliceScratch);

                            bool storedCert = false;
                            if (useKeyChildIsKeyInfo)
                            {
                                XmlParsedKeyInfo parsed = XmlKeyInfoMatcher.ParseKeyInfo(rawSlice, effectiveLimits);
                                if (!parsed.RawCertificateDer.IsEmpty)
                                {
                                    result!.UseKeyCertificateDer = parsed.RawCertificateDer;
                                    storedCert = true;
                                }
                            }
                            if (!storedCert)
                                result!.UseKeyRawXmlUtf8 = rawSlice.ToArray();

                            useKeyDone = true;
                            useKeyChildStart = -1;
                        }
                        else if (slot2 == RstSlot.AppliesTo && hasAppliesToEpr && eprStart >= 0)
                        {
                            if (!eprRequiresFullReader)
                            {
                                if (string.IsNullOrWhiteSpace(eprAddress))
                                    throw new FormatException("WS-Addressing 1.0 endpoint reference is missing required wsa:Address.");
                                result!.AppliesTo = new WsAddressingEndpointReference(eprAddress);
                            }
                            else
                            {
                                int eprEnd = checked((int)reader.BytesConsumed);
                                ReadOnlySpan<byte> eprSlice = BuildSliceWithInheritedNamespaces(
                                    utf8Xml.Slice(eprStart, eprEnd - eprStart),
                                    eprNameEnd - eprStart,
                                    ancestorNs,
                                    eprBindingCount,
                                    sliceScratch);
                                byte[] eprBytes = eprSlice.ToArray();
                                result!.AppliesTo = ReadEndpointReferenceFromBytes(eprBytes, effectiveLimits);
                            }
                            eprStart = -1;
                        }
                    }
                    else if (depth == 2)
                    {
                        if (slot2 == RstSlot.Lifetime)
                            result!.Lifetime = new WsTrustLifetime(lifetimeCreated, lifetimeExpires);
                        else if (slot2 == RstSlot.AppliesTo && !hasAppliesToEpr)
                            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WST_INVALID_APPLIES_TO");
                        slot2 = RstSlot.None;
                    }

                    if (depth <= 4)
                        PopAncestorNamespaces(ancestorNs, depth);

                    if (depth > 0)
                    {
                        depth--;
                        nsResolver.PopScope();
                    }
                }

                more = reader.Read();
            }
        }
        catch (XmlSecurityException) { throw; }
        catch (NotSupportedException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex); }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded && nsResolver.BindingCount >= effectiveLimits.MaxNamespaceBindings)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_NAMESPACES", ex);
        }
        catch (XmlProcessingException ex) { throw SecurityFailures.FromProcessingException(ex); }
        catch (FormatException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex); }
        catch (XmlException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex); }

        if (result is null)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WST_INVALID_RST_ROOT");
        if (string.IsNullOrWhiteSpace(requestType))
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WST_MISSING_REQUEST_TYPE");
        result.RequestType = requestType;
        return result;
    }

    /// <summary>Serializes a WS-Trust 1.3/1.4 <see cref="WsTrustRequestSecurityTokenResponse"/> to UTF-8 XML bytes.</summary>
    public static byte[] SerializeRstr(WsTrustRequestSecurityTokenResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        if (!Enum.IsDefined(response.Version))
            throw new ArgumentOutOfRangeException(nameof(response), "Invalid WsTrustVersion.");

        using var buffer = new XmlPooledBufferWriter(1024, zeroBuffersOnDispose: true);
        using (var writer = new Utf8XmlWriter(buffer, maxDepth: 64, maxNameLength: 256, maxAttributes: 32, maxDocumentBytes: 16 * 1024 * 1024, namespaceMode: true, lexicalMode: true))
        {
            WriteRstrElement(writer, response, declareNamespace: true);
            writer.Complete();
        }
        return buffer.ToArray();
    }

    /// <summary>Serializes a WS-Trust 1.3/1.4 <see cref="WsTrustRequestSecurityTokenResponseCollection"/> to UTF-8 XML bytes.</summary>
    public static byte[] SerializeRstrCollection(WsTrustRequestSecurityTokenResponseCollection collection)
    {
        ArgumentNullException.ThrowIfNull(collection);
        if (!Enum.IsDefined(collection.Version))
            throw new ArgumentOutOfRangeException(nameof(collection), "Invalid WsTrustVersion.");
        if (collection.Responses.Count == 0)
            throw new ArgumentException("At least one RequestSecurityTokenResponse is required.", nameof(collection));

        using var buffer = new XmlPooledBufferWriter(1024, zeroBuffersOnDispose: true);
        using (var writer = new Utf8XmlWriter(buffer, maxDepth: 64, maxNameLength: 256, maxAttributes: 32, maxDocumentBytes: 16 * 1024 * 1024, namespaceMode: true, lexicalMode: true))
        {
            writer.StartElement("wst:RequestSecurityTokenResponseCollection");
            writer.Attribute("xmlns:wst", WsTrustConstants.WsTrust13Namespace);
            for (int i = 0; i < collection.Responses.Count; i++)
            {
                WsTrustRequestSecurityTokenResponse resp = collection.Responses[i]
                    ?? throw new ArgumentException("Responses collection cannot contain null entries.", nameof(collection));
                WriteRstrElement(writer, resp, declareNamespace: false);
            }
            writer.EndElement();
            writer.Complete();
        }
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>Deserializes a bounded WS-Trust 1.3/1.4 <c>RequestSecurityTokenResponse</c> (RSTR), preserving exact token bytes.</summary>
    public static WsTrustRequestSecurityTokenResponse DeserializeRstr(ReadOnlySpan<byte> utf8Xml, XmlSecurityLimits? limits = null)
    {
        XmlSecurityLimits effectiveLimits = limits ?? XmlSecurityLimits.Default;
        ValidateInputBounds(utf8Xml, effectiveLimits);
        DeserializeRstrCore(utf8Xml, effectiveLimits, isCollection: false, out WsTrustRequestSecurityTokenResponse? single, out _);
        return single!;
    }

    /// <summary>Deserializes a bounded WS-Trust 1.3/1.4 <c>RequestSecurityTokenResponseCollection</c> (RSTRC), preserving exact token bytes.</summary>
    public static WsTrustRequestSecurityTokenResponseCollection DeserializeRstrCollection(ReadOnlySpan<byte> utf8Xml, XmlSecurityLimits? limits = null)
    {
        XmlSecurityLimits effectiveLimits = limits ?? XmlSecurityLimits.Default;
        ValidateInputBounds(utf8Xml, effectiveLimits);
        DeserializeRstrCore(utf8Xml, effectiveLimits, isCollection: true, out _, out WsTrustRequestSecurityTokenResponseCollection? collection);
        return collection!;
    }

    /// <summary>
    /// Extracts the exact UTF-8 bytes of a single issued <c>&lt;saml:Assertion&gt;</c> from an RSTR or RSTRC
    /// without altering whitespace or XMLDSig canonicalization context.
    /// </summary>
    public static byte[] ExtractIssuedSaml2AssertionUtf8(ReadOnlySpan<byte> rstrOrRstrcUtf8, XmlSecurityLimits? limits = null)
    {
        XmlSecurityLimits effectiveLimits = limits ?? XmlSecurityLimits.Default;
        ValidateInputBounds(rstrOrRstrcUtf8, effectiveLimits);

        var reader = new Utf8XmlReader(rstrOrRstrcUtf8, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
        {
            MaxDepth = effectiveLimits.MaxDepth,
            MaxAttributes = effectiveLimits.MaxAttributesPerElement,
            MaxNamespaceDeclarations = effectiveLimits.MaxNamespaceBindings,
            SkipComments = false,
            SkipProcessingInstructions = false,
            SkipWhitespace = false,
        }));

        using var tag = new Utf8XmlStartTag(256, 8, zeroBuffersOnDispose: true);
        using var nsResolver = new Utf8XmlNamespaceResolver(effectiveLimits.MaxNamespaceBindings);
        ExtractFrame[] stack = ArrayPool<ExtractFrame>.Shared.Rent(16);
        int stackDepth = 0;

        int assertionStart = -1;
        int assertionEnd = -1;
        int assertionCount = 0;
        long workUnits = 0;

        try
        {
            bool more = reader.Read();
            while (more)
            {
                if (++workUnits > effectiveLimits.MaxAggregateWorkUnits)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_WORK_UNITS");

                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    int start = checked((int)reader.TokenStartIndex);
                    if (!tag.TryReadStartTag(ref reader, nsResolver, stageNamespaceDeclarations: true))
                        break;

                    workUnits += tag.AttributeCount;
                    if (workUnits > effectiveLimits.MaxAggregateWorkUnits)
                        throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_WORK_UNITS");

                    ReadOnlySpan<byte> local = tag.ElementLocalNameUtf8;
                    ReadOnlySpan<byte> ns = tag.ElementNamespaceUriUtf8;

                    ExtractSlot slot = ExtractSlot.None;
                    if (stackDepth == 0)
                    {
                        if (IsWsTrustNamespaceUtf8(ns))
                        {
                            if (local.SequenceEqual("RequestSecurityTokenResponseCollection"u8))
                                slot = ExtractSlot.RstrCollection;
                            else if (local.SequenceEqual("RequestSecurityTokenResponse"u8))
                                slot = ExtractSlot.Rstr;
                        }
                    }
                    else if (stackDepth == 1 && stack[0].Slot == ExtractSlot.RstrCollection &&
                        IsWsTrustNamespaceUtf8(ns) && local.SequenceEqual("RequestSecurityTokenResponse"u8))
                    {
                        slot = ExtractSlot.Rstr;
                    }
                    else if (stackDepth == 1 && stack[0].Slot == ExtractSlot.Rstr &&
                        IsWsTrustNamespaceUtf8(ns) && local.SequenceEqual("RequestedSecurityToken"u8))
                    {
                        slot = ExtractSlot.RequestedSecurityToken;
                    }
                    else if (stackDepth == 2 && stack[1].Slot == ExtractSlot.Rstr &&
                        IsWsTrustNamespaceUtf8(ns) && local.SequenceEqual("RequestedSecurityToken"u8))
                    {
                        slot = ExtractSlot.RequestedSecurityToken;
                    }
                    else if (stackDepth >= 2 && stack[stackDepth - 1].Slot == ExtractSlot.RequestedSecurityToken &&
                        local.SequenceEqual("Assertion"u8) && ns.SequenceEqual(Saml2NamespaceUtf8))
                    {
                        assertionCount++;
                        if (assertionCount > 1)
                            throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WST_MULTIPLE_ISSUED_ASSERTIONS");
                        assertionStart = start;
                        slot = ExtractSlot.Assertion;
                    }

                    if (stackDepth == stack.Length)
                    {
                        ExtractFrame[] grown = ArrayPool<ExtractFrame>.Shared.Rent(stack.Length * 2);
                        stack.AsSpan(0, stackDepth).CopyTo(grown);
                        ArrayPool<ExtractFrame>.Shared.Return(stack, clearArray: true);
                        stack = grown;
                    }
                    stack[stackDepth++] = new ExtractFrame(slot, start);
                    continue;
                }

                if (reader.TokenType == XmlTokenType.EndElement && stackDepth > 0)
                {
                    ExtractFrame closed = stack[--stackDepth];
                    nsResolver.PopScope();

                    if (closed.Start == assertionStart && closed.Slot == ExtractSlot.Assertion)
                        assertionEnd = checked((int)reader.BytesConsumed);
                }

                more = reader.Read();
            }
        }
        catch (XmlSecurityException)
        {
            throw;
        }
        catch (NotSupportedException ex)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex);
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded && nsResolver.BindingCount >= effectiveLimits.MaxNamespaceBindings)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_NAMESPACES", ex);
        }
        catch (XmlProcessingException ex)
        {
            throw SecurityFailures.FromProcessingException(ex);
        }
        catch (FormatException ex)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex);
        }
        finally
        {
            ArrayPool<ExtractFrame>.Shared.Return(stack, clearArray: true);
        }

        if (assertionCount != 1 || assertionStart < 0 || assertionEnd <= assertionStart)
            throw SecurityFailures.Create(XmlSecurityFailureKind.TargetNotFound, "CXML_WST_ISSUED_ASSERTION_NOT_FOUND");

        return rstrOrRstrcUtf8.Slice(assertionStart, assertionEnd - assertionStart).ToArray();
    }

    private static void WriteBase64Text(Utf8XmlWriter writer, ReadOnlySpan<byte> derBytes)
    {
        int b64Len = Base64.GetMaxEncodedToUtf8Length(derBytes.Length);
        byte[]? rented = b64Len > 512 ? ArrayPool<byte>.Shared.Rent(b64Len) : null;
        StackBuffer512<byte> b64BufStorage = default;
        Span<byte> b64Buf = rented is not null ? rented.AsSpan(0, b64Len) : b64BufStorage.AsSpan();
        try
        {
            Base64.EncodeToUtf8(derBytes, b64Buf, out _, out int written, isFinalBlock: true);
            writer.TextUtf8(b64Buf[..written]);
        }
        finally
        {
            if (rented is not null)
                ArrayPool<byte>.Shared.Return(rented, clearArray: true);
        }
    }

    private static void WriteRstrElement(Utf8XmlWriter writer, WsTrustRequestSecurityTokenResponse response, bool declareNamespace)
    {
        writer.StartElement("wst:RequestSecurityTokenResponse");
        if (declareNamespace)
            writer.Attribute("xmlns:wst", WsTrustConstants.WsTrust13Namespace);
        if (!string.IsNullOrWhiteSpace(response.Context))
            writer.Attribute("Context", response.Context);

        if (!string.IsNullOrWhiteSpace(response.TokenType))
        {
            writer.StartElement("wst:TokenType");
            writer.Text(response.TokenType);
            writer.EndElement();
        }

        if (response.AppliesTo is not null)
            WriteAppliesTo(writer, response.AppliesTo);

        if (response.Lifetime is not null)
            WriteLifetime(writer, response.Lifetime);

        if (!response.RequestedSecurityTokenUtf8.IsEmpty)
        {
            writer.StartElement("wst:RequestedSecurityToken");
            writer.WriteRawUtf8(response.RequestedSecurityTokenUtf8.Span);
            writer.EndElement();
        }

        if (!string.IsNullOrWhiteSpace(response.RequestedAttachedReferenceId))
            WriteTokenReference(writer, "wst:RequestedAttachedReference", response.RequestedAttachedReferenceId);

        if (!string.IsNullOrWhiteSpace(response.RequestedUnattachedReferenceId))
            WriteTokenReference(writer, "wst:RequestedUnattachedReference", response.RequestedUnattachedReferenceId);

        if (response.KeySize is int keySize)
        {
            if (keySize <= 0)
                throw new ArgumentOutOfRangeException(nameof(response), "KeySize must be positive.");
            writer.StartElement("wst:KeySize");
            writer.TextValue(keySize);
            writer.EndElement();
        }

        writer.EndElement();
    }

    private static void WriteAppliesTo(Utf8XmlWriter writer, WsAddressingEndpointReference epr)
    {
        writer.StartElement("wsp:AppliesTo");
        writer.Attribute("xmlns:wsp", WsTrustConstants.WsPolicyNamespace);
        epr.WriteTo(writer, WsAddressing10.EndpointReferenceElementName, WsAddressing10.Namespace);
        writer.EndElement();
    }

    private static void WriteLifetime(Utf8XmlWriter writer, WsTrustLifetime lifetime)
    {
        StackBuffer32<byte> timeBufStorage = default;
        Span<byte> timeBuf = timeBufStorage.AsSpan();
        writer.StartElement("wst:Lifetime");
        writer.Attribute("xmlns:wsu", WsuNamespace);
        if (lifetime.CreatedUtc is DateTimeOffset created)
        {
            writer.StartElement("wsu:Created");
            created.ToUniversalTime().TryFormat(timeBuf, out int written, "yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
            writer.TextUtf8(timeBuf[..written]);
            writer.EndElement();
        }
        if (lifetime.ExpiresUtc is DateTimeOffset expires)
        {
            writer.StartElement("wsu:Expires");
            expires.ToUniversalTime().TryFormat(timeBuf, out int written, "yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
            writer.TextUtf8(timeBuf[..written]);
            writer.EndElement();
        }
        writer.EndElement();
    }

    private static void WriteTokenReference(Utf8XmlWriter writer, string elementQName, string tokenId)
    {
        writer.StartElement(elementQName);
        writer.StartElement("wsse:SecurityTokenReference");
        writer.Attribute("xmlns:wsse", WsseNamespace);
        writer.StartElement("wsse:KeyIdentifier");
        writer.Attribute("ValueType", Saml2KeyIdValueType);
        writer.Text(tokenId);
        writer.EndElement();
        writer.EndElement();
        writer.EndElement();
    }

    private static void DeserializeRstrCore(
        ReadOnlySpan<byte> utf8Xml,
        XmlSecurityLimits effectiveLimits,
        bool isCollection,
        out WsTrustRequestSecurityTokenResponse? singleResult,
        out WsTrustRequestSecurityTokenResponseCollection? collectionResult)
    {
        var reader = new Utf8XmlReader(utf8Xml, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
        {
            MaxDepth = effectiveLimits.MaxDepth,
            MaxAttributes = effectiveLimits.MaxAttributesPerElement,
            MaxNamespaceDeclarations = effectiveLimits.MaxNamespaceBindings,
            SkipComments = false,
            SkipProcessingInstructions = false,
            SkipWhitespace = false,
        }));

        using var tag = new Utf8XmlStartTag(512, 16, zeroBuffersOnDispose: true);
        using var nsResolver = new Utf8XmlNamespaceResolver(effectiveLimits.MaxNamespaceBindings);
        using var textBuffer = new XmlPooledBufferWriter(256, zeroBuffersOnDispose: true);
        using var sliceScratch = new XmlPooledBufferWriter(512, zeroBuffersOnDispose: true);
        var ancestorNs = new List<(int Depth, byte[] Prefix, byte[] Uri)>(4);

        singleResult = null;
        collectionResult = null;
        WsTrustRequestSecurityTokenResponse? activeRstr = null;

        int rstrDepth = isCollection ? 2 : 1;
        int rstrChildDepth = rstrDepth + 1;
        int tokenDepth = rstrDepth + 2;
        int eprDepth = rstrDepth + 2;
        int eprChildDepth = rstrDepth + 3;
        int strDepth = rstrDepth + 2;
        int strChildDepth = rstrDepth + 3;

        int depth = 0;
        RstrSlot childSlot = RstrSlot.None;
        RstrLeaf leaf = RstLeafToRstrLeaf();
        static RstrLeaf RstLeafToRstrLeaf() => RstrLeaf.None;

        bool hasTokenForActiveRstr = false;
        bool seenRequestedTokenForActiveRstr = false;
        int activeTokenStart = -1;

        bool seenTokenTypeForActiveRstr = false;
        bool seenKeyTypeForActiveRstr = false;
        bool seenKeySizeForActiveRstr = false;
        bool seenLifetimeForActiveRstr = false;
        bool seenAttachedRefForActiveRstr = false;
        bool seenUnattachedRefForActiveRstr = false;
        bool seenProofTokenForActiveRstr = false;
        bool seenEntropyForActiveRstr = false;
        bool seenBinarySecretInChild = false;

        bool seenLifetimeCreated = false;
        bool seenLifetimeExpires = false;
        DateTimeOffset? lifetimeCreated = null;
        DateTimeOffset? lifetimeExpires = null;

        bool seenAppliesToForActiveRstr = false;
        bool hasAppliesToEpr = false;
        int eprStart = -1;
        int eprNameEnd = -1;
        int eprBindingCount = 0;
        bool eprRequiresFullReader = false;
        string? eprAddress = null;
        bool seenEprAddress = false;
        bool inEprAddress = false;
        bool eprAddressHasChild = false;

        bool inStr = false;
        bool seenStrInRef = false;
        bool seenTokenRefValue = false;
        string? refId = null;

        long workUnits = 0;

        try
        {
            bool more = reader.Read();
            while (more)
            {
                if (++workUnits > effectiveLimits.MaxAggregateWorkUnits)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_WORK_UNITS");

                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    int start = checked((int)reader.TokenStartIndex);
                    if (!tag.TryReadStartTag(ref reader, nsResolver, stageNamespaceDeclarations: true))
                        break;

                    depth++;
                    workUnits += tag.AttributeCount;
                    if (workUnits > effectiveLimits.MaxAggregateWorkUnits)
                        throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_WORK_UNITS");

                    ReadOnlySpan<byte> local = tag.ElementLocalNameUtf8;
                    ReadOnlySpan<byte> ns = tag.ElementNamespaceUriUtf8;

                    if (depth <= eprDepth + 1)
                        CaptureNamespaceDeclarations(tag, depth, ancestorNs);

                    if (isCollection && depth == 1)
                    {
                        if (!local.SequenceEqual("RequestSecurityTokenResponseCollection"u8) || !IsWsTrustNamespaceUtf8(ns))
                            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WST_INVALID_RSTRC_ROOT");

                        collectionResult = new WsTrustRequestSecurityTokenResponseCollection
                        {
                            Version = ns.SequenceEqual(WsTrust14NamespaceUtf8)
                                ? WsTrustVersion.WsTrust14
                                : WsTrustVersion.WsTrust13,
                        };
                    }
                    else if (depth == rstrDepth)
                    {
                        if (!local.SequenceEqual("RequestSecurityTokenResponse"u8) || !IsWsTrustNamespaceUtf8(ns))
                        {
                            if (!isCollection)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WST_INVALID_RSTR_ROOT");
                            activeRstr = null;
                        }
                        else
                        {
                            activeRstr = new WsTrustRequestSecurityTokenResponse
                            {
                                Version = ns.SequenceEqual(WsTrust14NamespaceUtf8)
                                    ? WsTrustVersion.WsTrust14
                                    : WsTrustVersion.WsTrust13,
                                Context = tag.TryGetAttributeValue(ReadOnlySpan<byte>.Empty, "Context"u8, out ReadOnlySpan<byte> ctx)
                                    ? Encoding.UTF8.GetString(ctx)
                                    : null,
                            };
                            hasTokenForActiveRstr = false;
                            seenRequestedTokenForActiveRstr = false;
                            seenAppliesToForActiveRstr = false;
                            seenTokenTypeForActiveRstr = false;
                            seenKeyTypeForActiveRstr = false;
                            seenKeySizeForActiveRstr = false;
                            seenLifetimeForActiveRstr = false;
                            seenAttachedRefForActiveRstr = false;
                            seenUnattachedRefForActiveRstr = false;
                            seenProofTokenForActiveRstr = false;
                            seenEntropyForActiveRstr = false;
                            activeTokenStart = -1;
                        }
                    }
                    else if (activeRstr is not null)
                    {
                        if (depth == rstrChildDepth)
                        {
                            childSlot = RstrSlot.None;
                            leaf = RstrLeaf.None;

                            if (ns.SequenceEqual(WsPolicyNamespaceUtf8) && local.SequenceEqual("AppliesTo"u8))
                            {
                                if (seenAppliesToForActiveRstr)
                                    throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WST_DUPLICATE_APPLIES_TO");
                                seenAppliesToForActiveRstr = true;
                                childSlot = RstrSlot.AppliesTo;
                                hasAppliesToEpr = false;
                            }
                            else if (IsWsTrustNamespaceUtf8(ns))
                            {
                                if (local.SequenceEqual("TokenType"u8))
                                {
                                    if (seenTokenTypeForActiveRstr)
                                        throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WST_DUPLICATE_TOKEN_TYPE");
                                    seenTokenTypeForActiveRstr = true;
                                    leaf = RstrLeaf.TokenType;
                                    textBuffer.Reset();
                                }
                                else if (local.SequenceEqual("KeyType"u8))
                                {
                                    if (seenKeyTypeForActiveRstr)
                                        throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WST_DUPLICATE_KEY_TYPE");
                                    seenKeyTypeForActiveRstr = true;
                                }
                                else if (local.SequenceEqual("KeySize"u8))
                                {
                                    if (seenKeySizeForActiveRstr)
                                        throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WST_DUPLICATE_KEY_SIZE");
                                    seenKeySizeForActiveRstr = true;
                                    leaf = RstrLeaf.KeySize;
                                    textBuffer.Reset();
                                }
                                else if (local.SequenceEqual("Lifetime"u8))
                                {
                                    if (seenLifetimeForActiveRstr)
                                        throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WST_DUPLICATE_LIFETIME");
                                    seenLifetimeForActiveRstr = true;
                                    seenLifetimeCreated = false;
                                    seenLifetimeExpires = false;
                                    childSlot = RstrSlot.Lifetime;
                                    lifetimeCreated = null;
                                    lifetimeExpires = null;
                                }
                                else if (local.SequenceEqual("RequestedSecurityToken"u8))
                                {
                                    if (seenRequestedTokenForActiveRstr)
                                        throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WST_MULTIPLE_TOKENS");
                                    seenRequestedTokenForActiveRstr = true;
                                    childSlot = RstrSlot.RequestedSecurityToken;
                                }
                                else if (local.SequenceEqual("RequestedAttachedReference"u8))
                                {
                                    if (seenAttachedRefForActiveRstr)
                                        throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WST_DUPLICATE_ATTACHED_REFERENCE");
                                    seenAttachedRefForActiveRstr = true;
                                    childSlot = RstrSlot.RequestedAttachedReference;
                                    inStr = false;
                                    seenStrInRef = false;
                                    seenTokenRefValue = false;
                                    refId = null;
                                }
                                else if (local.SequenceEqual("RequestedUnattachedReference"u8))
                                {
                                    if (seenUnattachedRefForActiveRstr)
                                        throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WST_DUPLICATE_UNATTACHED_REFERENCE");
                                    seenUnattachedRefForActiveRstr = true;
                                    childSlot = RstrSlot.RequestedUnattachedReference;
                                    inStr = false;
                                    seenStrInRef = false;
                                    seenTokenRefValue = false;
                                    refId = null;
                                }
                                else if (local.SequenceEqual("RequestedProofToken"u8))
                                {
                                    if (seenProofTokenForActiveRstr)
                                        throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WST_DUPLICATE_PROOF_TOKEN");
                                    seenProofTokenForActiveRstr = true;
                                    seenBinarySecretInChild = false;
                                    childSlot = RstrSlot.RequestedProofToken;
                                }
                                else if (local.SequenceEqual("Entropy"u8))
                                {
                                    if (seenEntropyForActiveRstr)
                                        throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WST_DUPLICATE_ENTROPY");
                                    seenEntropyForActiveRstr = true;
                                    seenBinarySecretInChild = false;
                                    childSlot = RstrSlot.Entropy;
                                }
                            }
                        }
                        else if (depth == tokenDepth && childSlot == RstrSlot.RequestedSecurityToken)
                        {
                            if (hasTokenForActiveRstr || activeTokenStart >= 0)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WST_MULTIPLE_TOKENS");
                            activeTokenStart = start;
                        }
                        else if (depth == eprDepth && childSlot == RstrSlot.AppliesTo &&
                            ns.SequenceEqual(WsaNamespaceUtf8) && local.SequenceEqual("EndpointReference"u8))
                        {
                            if (hasAppliesToEpr)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WST_DUPLICATE_APPLIES_TO");
                            hasAppliesToEpr = true;
                            eprStart = start;
                            eprNameEnd = start + 1 + tag.ElementNameUtf8.Length;
                            eprBindingCount = CountBindingsBeforeDepth(ancestorNs, depth);
                            eprRequiresFullReader = false;
                            eprAddress = null;
                            seenEprAddress = false;
                            inEprAddress = false;
                            eprAddressHasChild = false;
                        }
                        else if (depth == eprChildDepth && childSlot == RstrSlot.AppliesTo && hasAppliesToEpr && !eprRequiresFullReader)
                        {
                            if (ns.SequenceEqual(WsaNamespaceUtf8))
                            {
                                if (local.SequenceEqual("Address"u8))
                                {
                                    if (seenEprAddress)
                                        throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WST_DUPLICATE_EPR_ADDRESS");
                                    seenEprAddress = true;
                                    inEprAddress = true;
                                    leaf = RstrLeaf.EprAddress;
                                    textBuffer.Reset();
                                }
                                else if (local.SequenceEqual("ReferenceParameters"u8) || local.SequenceEqual("Metadata"u8))
                                {
                                    eprRequiresFullReader = true;
                                }
                            }
                        }
                        else if (depth == eprChildDepth + 1 && childSlot == RstrSlot.AppliesTo && inEprAddress)
                        {
                            eprAddressHasChild = true;
                            eprRequiresFullReader = true;
                            leaf = RstrLeaf.None;
                        }
                        else if (depth == rstrChildDepth + 1 && childSlot == RstrSlot.Lifetime && ns.SequenceEqual(WsuNamespaceUtf8))
                        {
                            if (local.SequenceEqual("Created"u8))
                            {
                                if (seenLifetimeCreated)
                                    throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WST_DUPLICATE_LIFETIME_CREATED");
                                seenLifetimeCreated = true;
                                leaf = RstrLeaf.LifetimeCreated;
                                textBuffer.Reset();
                            }
                            else if (local.SequenceEqual("Expires"u8))
                            {
                                if (seenLifetimeExpires)
                                    throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WST_DUPLICATE_LIFETIME_EXPIRES");
                                seenLifetimeExpires = true;
                                leaf = RstrLeaf.LifetimeExpires;
                                textBuffer.Reset();
                            }
                        }
                        else if (depth == rstrChildDepth + 1 &&
                            childSlot is RstrSlot.Entropy or RstrSlot.RequestedProofToken &&
                            IsWsTrustNamespaceUtf8(ns) && local.SequenceEqual("BinarySecret"u8))
                        {
                            if (seenBinarySecretInChild)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WST_DUPLICATE_BINARY_SECRET");
                            seenBinarySecretInChild = true;
                        }
                        else if (depth == strDepth &&
                            childSlot is RstrSlot.RequestedAttachedReference or RstrSlot.RequestedUnattachedReference &&
                            ns.SequenceEqual(WsseNamespaceUtf8) && local.SequenceEqual("SecurityTokenReference"u8))
                        {
                            if (seenStrInRef)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WST_DUPLICATE_TOKEN_REFERENCE");
                            seenStrInRef = true;
                            inStr = true;
                        }
                        else if (depth == strChildDepth && inStr && ns.SequenceEqual(WsseNamespaceUtf8))
                        {
                            if (local.SequenceEqual("KeyIdentifier"u8))
                            {
                                if (seenTokenRefValue)
                                    throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WST_DUPLICATE_TOKEN_REFERENCE");
                                seenTokenRefValue = true;
                                leaf = RstrLeaf.KeyIdentifier;
                                textBuffer.Reset();
                            }
                            else if (local.SequenceEqual("Reference"u8))
                            {
                                if (seenTokenRefValue)
                                    throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WST_DUPLICATE_TOKEN_REFERENCE");
                                seenTokenRefValue = true;
                                if (tag.TryGetAttributeValue(ReadOnlySpan<byte>.Empty, "URI"u8, out ReadOnlySpan<byte> uriUtf8) && !uriUtf8.IsEmpty)
                                {
                                    if (uriUtf8[0] == (byte)'#')
                                        uriUtf8 = uriUtf8[1..];
                                    refId = Encoding.UTF8.GetString(uriUtf8);
                                }
                                else
                                {
                                    refId = string.Empty;
                                }
                            }
                        }
                    }

                    continue;
                }

                if (reader.TokenType is XmlTokenType.Text or XmlTokenType.CData or XmlTokenType.Whitespace)
                {
                    if (leaf != RstrLeaf.None)
                        WsSecurityXmlHelpers.AppendReaderValueUtf8(in reader, textBuffer);
                }
                else if (reader.TokenType == XmlTokenType.EndElement)
                {
                    if (leaf != RstrLeaf.None && activeRstr is not null)
                    {
                        switch (leaf)
                        {
                            case RstrLeaf.TokenType when depth == rstrChildDepth:
                                activeRstr.TokenType = DecodeTrimmedString(textBuffer.WrittenSpan);
                                break;
                            case RstrLeaf.KeySize when depth == rstrChildDepth:
                                activeRstr.KeySize = ParsePositiveInt(textBuffer.WrittenSpan);
                                break;
                            case RstrLeaf.LifetimeCreated when depth == rstrChildDepth + 1:
                                lifetimeCreated = ParseLifetimeTimestamp(textBuffer.WrittenSpan);
                                break;
                            case RstrLeaf.LifetimeExpires when depth == rstrChildDepth + 1:
                                lifetimeExpires = ParseLifetimeTimestamp(textBuffer.WrittenSpan);
                                break;
                            case RstrLeaf.EprAddress when depth == eprChildDepth:
                                if (!eprAddressHasChild)
                                    eprAddress = DecodeTrimmedString(textBuffer.WrittenSpan);
                                inEprAddress = false;
                                break;
                            case RstrLeaf.KeyIdentifier when depth == strChildDepth:
                                refId = DecodeTrimmedString(textBuffer.WrittenSpan);
                                break;
                        }
                        leaf = RstrLeaf.None;
                    }

                    if (activeRstr is not null)
                    {
                        if (depth == tokenDepth && childSlot == RstrSlot.RequestedSecurityToken && activeTokenStart >= 0)
                        {
                            int end = checked((int)reader.BytesConsumed);
                            activeRstr.RequestedSecurityTokenUtf8 = utf8Xml.Slice(activeTokenStart, end - activeTokenStart).ToArray();
                            hasTokenForActiveRstr = true;
                            activeTokenStart = -1;
                        }
                        else if (depth == eprDepth && childSlot == RstrSlot.AppliesTo && hasAppliesToEpr && eprStart >= 0)
                        {
                            if (!eprRequiresFullReader)
                            {
                                if (string.IsNullOrWhiteSpace(eprAddress))
                                    throw new FormatException("WS-Addressing 1.0 endpoint reference is missing required wsa:Address.");
                                activeRstr.AppliesTo = new WsAddressingEndpointReference(eprAddress);
                            }
                            else
                            {
                                int eprEnd = checked((int)reader.BytesConsumed);
                                ReadOnlySpan<byte> eprSlice = BuildSliceWithInheritedNamespaces(
                                    utf8Xml.Slice(eprStart, eprEnd - eprStart),
                                    eprNameEnd - eprStart,
                                    ancestorNs,
                                    eprBindingCount,
                                    sliceScratch);
                                activeRstr.AppliesTo = ReadEndpointReferenceFromBytes(eprSlice.ToArray(), effectiveLimits);
                            }
                            eprStart = -1;
                        }
                        else if (depth == strDepth && inStr)
                        {
                            inStr = false;
                        }
                        else if (depth == rstrChildDepth)
                        {
                            if (childSlot == RstrSlot.Lifetime)
                                activeRstr.Lifetime = new WsTrustLifetime(lifetimeCreated, lifetimeExpires);
                            else if (childSlot == RstrSlot.AppliesTo && !hasAppliesToEpr)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WST_INVALID_APPLIES_TO");
                            else if (childSlot == RstrSlot.RequestedAttachedReference && activeRstr.RequestedAttachedReferenceId is null)
                                activeRstr.RequestedAttachedReferenceId = refId;
                            else if (childSlot == RstrSlot.RequestedUnattachedReference && activeRstr.RequestedUnattachedReferenceId is null)
                                activeRstr.RequestedUnattachedReferenceId = refId;

                            childSlot = RstrSlot.None;
                        }
                        else if (depth == rstrDepth)
                        {
                            if (isCollection)
                                collectionResult!.Responses.Add(activeRstr);
                            else
                                singleResult = activeRstr;
                            activeRstr = null;
                        }
                    }

                    if (depth <= eprDepth + 1)
                        PopAncestorNamespaces(ancestorNs, depth);

                    if (depth > 0)
                    {
                        depth--;
                        nsResolver.PopScope();
                    }
                }

                more = reader.Read();
            }
        }
        catch (XmlSecurityException) { throw; }
        catch (NotSupportedException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex); }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded && nsResolver.BindingCount >= effectiveLimits.MaxNamespaceBindings)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_NAMESPACES", ex);
        }
        catch (XmlProcessingException ex) { throw SecurityFailures.FromProcessingException(ex); }
        catch (FormatException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex); }
        catch (XmlException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex); }

        if (isCollection)
        {
            if (collectionResult is null)
                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WST_INVALID_RSTRC_ROOT");
            if (collectionResult.Responses.Count == 0)
                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WST_EMPTY_RSTRC");
        }
        else if (singleResult is null)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WST_INVALID_RSTR_ROOT");
        }
    }

    private static WsAddressingEndpointReference ReadEndpointReferenceFromBytes(byte[] eprBytes, XmlSecurityLimits limits)
    {
        var quotas = new XmlDictionaryReaderQuotas
        {
            MaxDepth = limits.MaxDepth,
            MaxStringContentLength = limits.MaxDecodedCharacters,
            MaxBytesPerRead = limits.MaxInputBytes,
            MaxNameTableCharCount = limits.MaxDecodedCharacters,
        };
        using XmlDictionaryReader dictReader = XmlDictionaryReader.CreateTextReader(
            eprBytes,
            0,
            eprBytes.Length,
            Encoding.UTF8,
            quotas,
            onClose: null);
        return WsAddressingEndpointReference.ReadFrom(dictReader);
    }

    private static string DecodeTrimmedString(ReadOnlySpan<byte> utf8)
    {
        if (utf8.IsEmpty)
            return string.Empty;

        int charCount = XmlEncoding.CountUtf16Chars(utf8);
        char[]? rented = charCount > 256 ? ArrayPool<char>.Shared.Rent(charCount) : null;
        StackBuffer256<char> charsStorage = default;
        Span<char> chars = rented is not null ? rented.AsSpan(0, charCount) : charsStorage.AsSpan();
        try
        {
            int actual = Encoding.UTF8.GetChars(utf8, chars);
            return new string(chars[..actual].Trim());
        }
        finally
        {
            if (rented is not null)
                ArrayPool<char>.Shared.Return(rented, clearArray: true);
        }
    }

    private static int ParsePositiveInt(ReadOnlySpan<byte> utf8)
    {
        ReadOnlySpan<byte> trimmed = XmlWhitespace.Trim(utf8);
        if (!Utf8Parser.TryParse(trimmed, out int value, out int consumed) || consumed != trimmed.Length || value <= 0)
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_WST_INVALID_KEY_SIZE");
        return value;
    }

    private static DateTimeOffset ParseLifetimeTimestamp(ReadOnlySpan<byte> utf8)
    {
        int charCount = XmlEncoding.CountUtf16Chars(utf8);
        char[]? rented = charCount > 128 ? ArrayPool<char>.Shared.Rent(charCount) : null;
        StackBuffer128<char> charsStorage = default;
        Span<char> chars = rented is not null ? rented.AsSpan(0, charCount) : charsStorage.AsSpan();
        try
        {
            int actual = Encoding.UTF8.GetChars(utf8, chars);
            if (!DateTimeOffset.TryParse(
                chars[..actual].Trim(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out DateTimeOffset dt))
            {
                throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_WST_INVALID_LIFETIME");
            }
            return dt;
        }
        finally
        {
            if (rented is not null)
                ArrayPool<char>.Shared.Return(rented, clearArray: true);
        }
    }

    private static void CaptureNamespaceDeclarations(
        Utf8XmlStartTag tag,
        int depth,
        List<(int Depth, byte[] Prefix, byte[] Uri)> ancestorNs)
    {
        for (int i = 0; i < tag.AttributeCount; i++)
        {
            if (tag.GetAttributeIsNamespaceDeclaration(i))
            {
                ReadOnlySpan<byte> declPrefix = tag.GetAttributePrefixUtf8(i).IsEmpty
                    ? ReadOnlySpan<byte>.Empty
                    : tag.GetAttributeLocalNameUtf8(i);
                ancestorNs.Add((depth, declPrefix.ToArray(), tag.GetAttributeValueUtf8(i).ToArray()));
            }
        }
    }

    private static int CountBindingsBeforeDepth(List<(int Depth, byte[] Prefix, byte[] Uri)> ancestorNs, int depth)
    {
        int count = 0;
        for (int i = 0; i < ancestorNs.Count; i++)
        {
            if (ancestorNs[i].Depth < depth)
                count++;
        }
        return count;
    }

    private static void PopAncestorNamespaces(List<(int Depth, byte[] Prefix, byte[] Uri)> ancestorNs, int depth)
    {
        while (ancestorNs.Count > 0 && ancestorNs[^1].Depth >= depth)
            ancestorNs.RemoveAt(ancestorNs.Count - 1);
    }

    private static ReadOnlySpan<byte> BuildSliceWithInheritedNamespaces(
        ReadOnlySpan<byte> slice,
        int nameEndRelative,
        List<(int Depth, byte[] Prefix, byte[] Uri)> bindings,
        int inheritedCount,
        XmlPooledBufferWriter scratch)
    {
        if (inheritedCount == 0)
            return slice;

        StackBuffer64<int> pickedStorage = default;
        Span<int> picked = inheritedCount <= 64 ? pickedStorage.AsSpan() : new int[inheritedCount];
        int pickedCount = 0;
        int maxNameLen = 1024;

        for (int i = 0; i < inheritedCount; i++)
        {
            byte[] prefix = bindings[i].Prefix;
            bool shadowed = false;
            for (int j = i + 1; j < bindings.Count; j++)
            {
                if (bindings[j].Prefix.AsSpan().SequenceEqual(prefix))
                {
                    shadowed = true;
                    break;
                }
            }
            if (shadowed)
                continue;

            byte[] uri = bindings[i].Uri;
            if (prefix.Length == 0 && uri.Length == 0)
                continue;

            picked[pickedCount++] = i;
            int nameLen = prefix.Length == 0 ? 5 : 6 + prefix.Length;
            if (nameLen > maxNameLen)
                maxNameLen = nameLen;
        }

        if (pickedCount == 0)
            return slice;

        using var attrBuffer = new XmlPooledBufferWriter((int)Math.Min((long)pickedCount * 48L, 65536L), zeroBuffersOnDispose: true);
        StackBuffer128<byte> stackNameBufStorage = default;
        Span<byte> stackNameBuf = stackNameBufStorage.AsSpan();
        using (var xmlWriter = new Utf8XmlWriter(attrBuffer, new XmlWriterOptions
        {
            MaxDepth = 1,
            MaxNameLength = maxNameLen,
            MaxAttributes = pickedCount,
            MaxDocumentBytes = long.MaxValue,
            NamespaceMode = true,
        }))
        {
            xmlWriter.StartElementUtf8("_"u8);
            for (int p = 0; p < pickedCount; p++)
            {
                (int _, byte[] prefix, byte[] uri) = bindings[picked[p]];
                if (prefix.Length == 0)
                {
                    xmlWriter.AttributeUtf8("xmlns"u8, uri);
                }
                else
                {
                    int nameByteLen = 6 + prefix.Length;
                    byte[]? rentedName = nameByteLen > stackNameBuf.Length ? ArrayPool<byte>.Shared.Rent(nameByteLen) : null;
                    Span<byte> nameBuf = rentedName is not null ? rentedName.AsSpan(0, nameByteLen) : stackNameBuf[..nameByteLen];
                    try
                    {
                        "xmlns:"u8.CopyTo(nameBuf);
                        prefix.CopyTo(nameBuf[6..]);
                        xmlWriter.AttributeUtf8(nameBuf, uri);
                    }
                    finally
                    {
                        if (rentedName is not null)
                            ArrayPool<byte>.Shared.Return(rentedName, clearArray: true);
                    }
                }
            }
            xmlWriter.EndElement();
            xmlWriter.Complete();
        }

        scratch.Reset();
        scratch.Write(slice[..nameEndRelative]);
        scratch.Write(attrBuffer.WrittenSpan[2..^2]);
        scratch.Write(slice[nameEndRelative..]);
        return scratch.WrittenSpan;
    }

    private static void ValidateInputBounds(ReadOnlySpan<byte> utf8Xml, XmlSecurityLimits limits)
    {
        if (utf8Xml.IsEmpty)
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_WST_EMPTY_INPUT");
        if (utf8Xml.Length > limits.MaxInputBytes)
            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");
    }

    private static bool IsWsTrustNamespaceUtf8(ReadOnlySpan<byte> ns) =>
        ns.SequenceEqual(WsTrust13NamespaceUtf8) || ns.SequenceEqual(WsTrust14NamespaceUtf8);

    private enum RstSlot : byte
    {
        None = 0,
        ActAs,
        AppliesTo,
        Lifetime,
        UseKey,
        Entropy,
        Claims,
    }

    private enum RstLeaf : byte
    {
        None = 0,
        RequestType,
        TokenType,
        KeyType,
        KeySize,
        LifetimeCreated,
        LifetimeExpires,
        EprAddress,
    }

    private enum RstrSlot : byte
    {
        None = 0,
        AppliesTo,
        Lifetime,
        RequestedSecurityToken,
        RequestedAttachedReference,
        RequestedUnattachedReference,
        RequestedProofToken,
        Entropy,
    }

    private enum RstrLeaf : byte
    {
        None = 0,
        TokenType,
        KeySize,
        LifetimeCreated,
        LifetimeExpires,
        EprAddress,
        KeyIdentifier,
    }

    private enum ExtractSlot : byte
    {
        None = 0,
        RstrCollection,
        Rstr,
        RequestedSecurityToken,
        Assertion,
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct ExtractFrame(ExtractSlot Slot, int Start);
}
