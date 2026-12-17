using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Xml.CoreWCF;
using System.Text.Xml.Cryptography;
using System.Xml;

namespace System.Text.Xml.CoreWCF.Security;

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
    private const string Saml2Namespace = "urn:oasis:names:tc:SAML:2.0:assertion";
    private const string Saml2KeyIdValueType = "http://docs.oasis-open.org/wss/oasis-wss-saml-token-profile-1.1#SAMLID";

    /// <summary>Serializes a WS-Trust 1.3/1.4 <see cref="WsTrustRequestSecurityToken"/> to UTF-8 XML bytes.</summary>
    public static byte[] SerializeRst(WsTrustRequestSecurityToken request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.RequestType);
        if (!Enum.IsDefined(request.Version))
            throw new ArgumentOutOfRangeException(nameof(request), "Invalid WsTrustVersion.");

        var buffer = new ArrayBufferWriter<byte>(512);
        using (var writer = new Utf8XmlWriter(buffer, maxDepth: 64, maxNameLength: 256, maxAttributes: 32, maxDocumentBytes: 16 * 1024 * 1024, namespaceMode: true))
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
                writer.Text(keySize.ToString(CultureInfo.InvariantCulture));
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
                writer.Text(Convert.ToBase64String(request.UseKeyCertificateDer.Span));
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

        // Bounded Utf8XmlReader preflight (enforces DTD prohibition, MaxDepth, MaxAttributes, MaxWorkUnits, and captures raw ActAs slice).
        byte[]? rawActAsSlice = PreflightRstAndExtractActAsUtf8(utf8Xml, effectiveLimits);

        XmlDocument doc = LoadBoundedDocument(utf8Xml, effectiveLimits);
        XmlElement? root = doc.DocumentElement;
        if (root is null ||
            !string.Equals(root.LocalName, "RequestSecurityToken", StringComparison.Ordinal) ||
            !IsWsTrustNamespace(root.NamespaceURI))
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WST_INVALID_RST_ROOT");
        }

        var result = new WsTrustRequestSecurityToken
        {
            Version = string.Equals(root.NamespaceURI, WsTrustConstants.WsTrust14Namespace, StringComparison.Ordinal)
                ? WsTrustVersion.WsTrust14
                : WsTrustVersion.WsTrust13,
            Context = root.HasAttribute("Context") ? root.GetAttribute("Context") : null,
        };

        string? requestType = null;
        foreach (XmlNode node in root.ChildNodes)
        {
            if (node is not XmlElement child)
                continue;

            if (string.Equals(child.NamespaceURI, WsTrustConstants.WsTrust14Namespace, StringComparison.Ordinal) &&
                string.Equals(child.LocalName, "ActAs", StringComparison.Ordinal))
            {
                result.Version = WsTrustVersion.WsTrust14;
                if (rawActAsSlice is not null)
                {
                    result.ActAsRawXmlUtf8 = rawActAsSlice;
                }
                else
                {
                    XmlElement? innerElem = FindFirstChildElement(child);
                    if (innerElem is not null)
                        result.ActAsRawXmlUtf8 = SerializeElementWithInScopeNamespaces(innerElem);
                }
                continue;
            }

            if (string.Equals(child.NamespaceURI, WsTrustConstants.WsPolicyNamespace, StringComparison.Ordinal) &&
                string.Equals(child.LocalName, "AppliesTo", StringComparison.Ordinal))
            {
                result.AppliesTo = ParseAppliesTo(child);
                continue;
            }

            if (!IsWsTrustNamespace(child.NamespaceURI))
                continue;

            switch (child.LocalName)
            {
                case "RequestType":
                    requestType = child.InnerText.Trim();
                    break;
                case "TokenType":
                    result.TokenType = child.InnerText.Trim();
                    break;
                case "KeyType":
                    result.KeyType = child.InnerText.Trim();
                    break;
                case "KeySize":
                    if (!int.TryParse(child.InnerText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int ks) || ks <= 0)
                        throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_WST_INVALID_KEY_SIZE");
                    result.KeySize = ks;
                    break;
                case "Lifetime":
                    result.Lifetime = ParseLifetime(child);
                    break;
                case "UseKey":
                    ParseUseKey(child, result, effectiveLimits);
                    break;
                case "Claims":
                    ParseClaims(child, result);
                    break;
            }
        }

        if (string.IsNullOrWhiteSpace(requestType))
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WST_MISSING_REQUEST_TYPE");
        result.RequestType = requestType;
        return result;
    }

    /// <summary>Serializes a WS-Trust 1.3/1.4 <see cref="WsTrustRequestSecurityTokenResponse"/> to UTF-8 XML bytes.</summary>
    public static byte[] SerializeRstr(WsTrustRequestSecurityTokenResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        if (!Enum.IsDefined(response.Version))
            throw new ArgumentOutOfRangeException(nameof(response), "Invalid WsTrustVersion.");

        var buffer = new ArrayBufferWriter<byte>(1024);
        using (var writer = new Utf8XmlWriter(buffer, maxDepth: 64, maxNameLength: 256, maxAttributes: 32, maxDocumentBytes: 16 * 1024 * 1024, namespaceMode: true))
        {
            WriteRstrElement(writer, response, declareNamespace: true);
            writer.Complete();
        }
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>Serializes a WS-Trust 1.3/1.4 <see cref="WsTrustRequestSecurityTokenResponseCollection"/> to UTF-8 XML bytes.</summary>
    public static byte[] SerializeRstrCollection(WsTrustRequestSecurityTokenResponseCollection collection)
    {
        ArgumentNullException.ThrowIfNull(collection);
        if (!Enum.IsDefined(collection.Version))
            throw new ArgumentOutOfRangeException(nameof(collection), "Invalid WsTrustVersion.");
        if (collection.Responses.Count == 0)
            throw new ArgumentException("At least one RequestSecurityTokenResponse is required.", nameof(collection));

        var buffer = new ArrayBufferWriter<byte>(1024);
        using (var writer = new Utf8XmlWriter(buffer, maxDepth: 64, maxNameLength: 256, maxAttributes: 32, maxDocumentBytes: 16 * 1024 * 1024, namespaceMode: true))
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

        List<byte[]?> perRstrTokens = ExtractRequestedSecurityTokenSlicesUtf8(utf8Xml, effectiveLimits, isCollection: false);
        XmlDocument doc = LoadBoundedDocument(utf8Xml, effectiveLimits);
        XmlElement? root = doc.DocumentElement;
        if (root is null ||
            !string.Equals(root.LocalName, "RequestSecurityTokenResponse", StringComparison.Ordinal) ||
            !IsWsTrustNamespace(root.NamespaceURI))
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WST_INVALID_RSTR_ROOT");
        }

        byte[] tokenBytes = perRstrTokens.Count == 1 && perRstrTokens[0] is not null ? perRstrTokens[0]! : [];
        return ParseRstrElement(root, tokenBytes);
    }

    /// <summary>Deserializes a bounded WS-Trust 1.3/1.4 <c>RequestSecurityTokenResponseCollection</c> (RSTRC), preserving exact token bytes.</summary>
    public static WsTrustRequestSecurityTokenResponseCollection DeserializeRstrCollection(ReadOnlySpan<byte> utf8Xml, XmlSecurityLimits? limits = null)
    {
        XmlSecurityLimits effectiveLimits = limits ?? XmlSecurityLimits.Default;
        ValidateInputBounds(utf8Xml, effectiveLimits);

        List<byte[]?> perRstrTokens = ExtractRequestedSecurityTokenSlicesUtf8(utf8Xml, effectiveLimits, isCollection: true);
        XmlDocument doc = LoadBoundedDocument(utf8Xml, effectiveLimits);
        XmlElement? root = doc.DocumentElement;
        if (root is null ||
            !string.Equals(root.LocalName, "RequestSecurityTokenResponseCollection", StringComparison.Ordinal) ||
            !IsWsTrustNamespace(root.NamespaceURI))
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WST_INVALID_RSTRC_ROOT");
        }

        var collection = new WsTrustRequestSecurityTokenResponseCollection
        {
            Version = string.Equals(root.NamespaceURI, WsTrustConstants.WsTrust14Namespace, StringComparison.Ordinal)
                ? WsTrustVersion.WsTrust14
                : WsTrustVersion.WsTrust13,
        };

        int rstrIdx = 0;
        foreach (XmlNode node in root.ChildNodes)
        {
            if (node is XmlElement elem &&
                IsWsTrustNamespace(elem.NamespaceURI) &&
                string.Equals(elem.LocalName, "RequestSecurityTokenResponse", StringComparison.Ordinal))
            {
                byte[] tokenBytes = rstrIdx < perRstrTokens.Count && perRstrTokens[rstrIdx] is not null
                    ? perRstrTokens[rstrIdx]!
                    : [];
                rstrIdx++;
                collection.Responses.Add(ParseRstrElement(elem, tokenBytes));
            }
        }

        if (collection.Responses.Count == 0)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WST_EMPTY_RSTRC");

        return collection;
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
            SkipComments = false,
            SkipProcessingInstructions = false,
            SkipWhitespace = false,
        }));

        using var nsResolver = new Utf8XmlNamespaceResolver(effectiveLimits.MaxNamespaceBindings);
        var stack = new List<(string Local, string Ns, int Start)>(16);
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
                    throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_WORK_UNITS");

                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    int start = checked((int)reader.TokenStartIndex);
                    nsResolver.PushScope();
                    string prefix = reader.GetPrefix();
                    string local = reader.GetLocalName();

                    while ((more = reader.Read()) && reader.TokenType == XmlTokenType.Attribute)
                    {
                        if (++workUnits > effectiveLimits.MaxAggregateWorkUnits)
                            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_WORK_UNITS");

                        string aPrefix = reader.GetPrefix();
                        string aLocal = reader.GetLocalName();
                        string aVal = reader.GetString();
                        if (aPrefix.Length == 0 && string.Equals(aLocal, "xmlns", StringComparison.Ordinal))
                            SecurityFailures.DeclareNamespace(nsResolver, string.Empty, aVal, effectiveLimits.MaxNamespaceBindings);
                        else if (string.Equals(aPrefix, "xmlns", StringComparison.Ordinal))
                            SecurityFailures.DeclareNamespace(nsResolver, aLocal, aVal, effectiveLimits.MaxNamespaceBindings);
                    }

                    string ns = SecurityFailures.ResolveNamespace(nsResolver, prefix, isAttribute: false);
                    bool validParentChain = IsExactRequestedSecurityTokenChain(stack, isCollection: false) ||
                        IsExactRequestedSecurityTokenChain(stack, isCollection: true);

                    if (validParentChain &&
                        string.Equals(local, "Assertion", StringComparison.Ordinal) &&
                        string.Equals(ns, Saml2Namespace, StringComparison.Ordinal))
                    {
                        assertionCount++;
                        if (assertionCount > 1)
                            throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_WST_MULTIPLE_ISSUED_ASSERTIONS");
                        assertionStart = start;
                    }

                    stack.Add((local, ns, start));
                    continue;
                }

                if (reader.TokenType == XmlTokenType.EndElement && stack.Count > 0)
                {
                    (string closedLocal, string closedNs, int closedStart) = stack[^1];
                    stack.RemoveAt(stack.Count - 1);
                    nsResolver.PopScope();

                    if (closedStart == assertionStart &&
                        string.Equals(closedLocal, "Assertion", StringComparison.Ordinal) &&
                        string.Equals(closedNs, Saml2Namespace, StringComparison.Ordinal))
                    {
                        assertionEnd = checked((int)reader.BytesConsumed);
                    }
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
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_DTD_PROHIBITED", ex);
        }
        catch (XmlProcessingException ex)
        {
            throw SecurityFailures.FromProcessingException(ex);
        }
        catch (FormatException ex)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML", ex);
        }

        if (assertionCount != 1 || assertionStart < 0 || assertionEnd <= assertionStart)
            throw SecurityFailures.Create(XmlSecurityFailureKind.TargetNotFound, "STX_WST_ISSUED_ASSERTION_NOT_FOUND");

        return rstrOrRstrcUtf8.Slice(assertionStart, assertionEnd - assertionStart).ToArray();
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
            writer.Text(keySize.ToString(CultureInfo.InvariantCulture));
            writer.EndElement();
        }

        writer.EndElement();
    }

    private static void WriteAppliesTo(Utf8XmlWriter writer, WsAddressingEndpointReference epr)
    {
        writer.StartElement("wsp:AppliesTo");
        writer.Attribute("xmlns:wsp", WsTrustConstants.WsPolicyNamespace);

        using var ms = new MemoryStream(256);
        using (XmlDictionaryWriter eprWriter = XmlDictionaryWriter.CreateTextWriter(ms, Encoding.UTF8, ownsStream: false))
        {
            epr.WriteTo(eprWriter, WsAddressing10.EndpointReferenceElementName, WsAddressing10.Namespace);
            eprWriter.Flush();
        }
        writer.WriteRawUtf8(ms.GetBuffer().AsSpan(0, (int)ms.Length));
        writer.EndElement();
    }

    private static void WriteLifetime(Utf8XmlWriter writer, WsTrustLifetime lifetime)
    {
        writer.StartElement("wst:Lifetime");
        writer.Attribute("xmlns:wsu", WsuNamespace);
        if (lifetime.CreatedUtc is DateTimeOffset created)
        {
            writer.StartElement("wsu:Created");
            writer.Text(created.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture));
            writer.EndElement();
        }
        if (lifetime.ExpiresUtc is DateTimeOffset expires)
        {
            writer.StartElement("wsu:Expires");
            writer.Text(expires.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture));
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

    private static WsTrustRequestSecurityTokenResponse ParseRstrElement(XmlElement rstr, byte[] rawTokenUtf8)
    {
        var result = new WsTrustRequestSecurityTokenResponse
        {
            Version = string.Equals(rstr.NamespaceURI, WsTrustConstants.WsTrust14Namespace, StringComparison.Ordinal)
                ? WsTrustVersion.WsTrust14
                : WsTrustVersion.WsTrust13,
            Context = rstr.HasAttribute("Context") ? rstr.GetAttribute("Context") : null,
            RequestedSecurityTokenUtf8 = rawTokenUtf8.Length > 0 ? rawTokenUtf8 : ReadOnlyMemory<byte>.Empty,
        };

        foreach (XmlNode node in rstr.ChildNodes)
        {
            if (node is not XmlElement child)
                continue;

            if (string.Equals(child.NamespaceURI, WsTrustConstants.WsPolicyNamespace, StringComparison.Ordinal) &&
                string.Equals(child.LocalName, "AppliesTo", StringComparison.Ordinal))
            {
                result.AppliesTo = ParseAppliesTo(child);
                continue;
            }

            if (!IsWsTrustNamespace(child.NamespaceURI))
                continue;

            switch (child.LocalName)
            {
                case "TokenType":
                    result.TokenType = child.InnerText.Trim();
                    break;
                case "Lifetime":
                    result.Lifetime = ParseLifetime(child);
                    break;
                case "KeySize":
                    if (!int.TryParse(child.InnerText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int ks) || ks <= 0)
                        throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_WST_INVALID_KEY_SIZE");
                    result.KeySize = ks;
                    break;
                case "RequestedAttachedReference":
                    result.RequestedAttachedReferenceId = ParseTokenReferenceId(child);
                    break;
                case "RequestedUnattachedReference":
                    result.RequestedUnattachedReferenceId = ParseTokenReferenceId(child);
                    break;
            }
        }

        return result;
    }

    private static WsAddressingEndpointReference ParseAppliesTo(XmlElement appliesTo)
    {
        foreach (XmlNode node in appliesTo.ChildNodes)
        {
            if (node is XmlElement eprElem &&
                string.Equals(eprElem.NamespaceURI, WsAddressing10.Namespace, StringComparison.Ordinal) &&
                string.Equals(eprElem.LocalName, WsAddressing10.EndpointReferenceElementName, StringComparison.Ordinal))
            {
                using var nodeReader = new XmlNodeReader(eprElem);
                using XmlDictionaryReader dictReader = XmlDictionaryReader.CreateDictionaryReader(nodeReader);
                return WsAddressingEndpointReference.ReadFrom(dictReader);
            }
        }
        throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WST_INVALID_APPLIES_TO");
    }

    private static WsTrustLifetime ParseLifetime(XmlElement lifetimeElem)
    {
        DateTimeOffset? created = null;
        DateTimeOffset? expires = null;
        foreach (XmlNode node in lifetimeElem.ChildNodes)
        {
            if (node is not XmlElement child || !string.Equals(child.NamespaceURI, WsuNamespace, StringComparison.Ordinal))
                continue;
            if (string.Equals(child.LocalName, "Created", StringComparison.Ordinal))
            {
                if (!DateTimeOffset.TryParse(child.InnerText.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset dt))
                    throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_WST_INVALID_LIFETIME");
                created = dt;
            }
            else if (string.Equals(child.LocalName, "Expires", StringComparison.Ordinal))
            {
                if (!DateTimeOffset.TryParse(child.InnerText.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset dt))
                    throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_WST_INVALID_LIFETIME");
                expires = dt;
            }
        }
        return new WsTrustLifetime(created, expires);
    }

    private static void ParseUseKey(XmlElement useKeyElem, WsTrustRequestSecurityToken target, XmlSecurityLimits limits)
    {
        XmlElement? firstChild = FindFirstChildElement(useKeyElem);
        if (firstChild is null)
            return;

        byte[] raw = SerializeElementWithInScopeNamespaces(firstChild);
        if (string.Equals(firstChild.NamespaceURI, XmlDsigNamespace, StringComparison.Ordinal) &&
            string.Equals(firstChild.LocalName, "KeyInfo", StringComparison.Ordinal))
        {
            XmlParsedKeyInfo parsed = XmlKeyInfoMatcher.ParseKeyInfo(raw, limits);
            if (!parsed.RawCertificateDer.IsEmpty)
            {
                target.UseKeyCertificateDer = parsed.RawCertificateDer;
                return;
            }
        }

        target.UseKeyRawXmlUtf8 = raw;
    }

    private static void ParseClaims(XmlElement claimsElem, WsTrustRequestSecurityToken target)
    {
        target.ClaimsDialect = claimsElem.HasAttribute("Dialect") ? claimsElem.GetAttribute("Dialect") : null;
        foreach (XmlNode node in claimsElem.ChildNodes)
        {
            if (node is XmlElement claimElem &&
                string.Equals(claimElem.LocalName, "ClaimType", StringComparison.Ordinal))
            {
                string uri = claimElem.GetAttribute("Uri");
                if (string.IsNullOrWhiteSpace(uri))
                    throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_WST_INVALID_CLAIM");
                bool isOptional = string.Equals(claimElem.GetAttribute("Optional"), "true", StringComparison.OrdinalIgnoreCase);
                target.Claims.Add(new WsTrustClaimType(uri, isOptional));
            }
        }
    }

    private static string? ParseTokenReferenceId(XmlElement refContainer)
    {
        foreach (XmlNode node in refContainer.ChildNodes)
        {
            if (node is XmlElement str &&
                string.Equals(str.NamespaceURI, WsseNamespace, StringComparison.Ordinal) &&
                string.Equals(str.LocalName, "SecurityTokenReference", StringComparison.Ordinal))
            {
                foreach (XmlNode child in str.ChildNodes)
                {
                    if (child is XmlElement elem && string.Equals(elem.NamespaceURI, WsseNamespace, StringComparison.Ordinal))
                    {
                        if (string.Equals(elem.LocalName, "KeyIdentifier", StringComparison.Ordinal))
                            return elem.InnerText.Trim();
                        if (string.Equals(elem.LocalName, "Reference", StringComparison.Ordinal))
                        {
                            string uri = elem.GetAttribute("URI");
                            return uri.StartsWith('#') ? uri[1..] : uri;
                        }
                    }
                }
            }
        }
        return null;
    }

    private static byte[]? PreflightRstAndExtractActAsUtf8(ReadOnlySpan<byte> utf8Xml, XmlSecurityLimits limits)
    {
        var reader = new Utf8XmlReader(utf8Xml, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
        {
            MaxDepth = limits.MaxDepth,
            MaxAttributes = limits.MaxAttributesPerElement,
            SkipComments = false,
            SkipProcessingInstructions = false,
            SkipWhitespace = false,
        }));

        using var nsResolver = new Utf8XmlNamespaceResolver(limits.MaxNamespaceBindings);
        var stack = new List<(string Local, string Ns, int Start)>(16);
        int activeActAsStart = -1;
        byte[]? actAsSlice = null;
        long workUnits = 0;

        try
        {
            bool more = reader.Read();
            while (more)
            {
                if (++workUnits > limits.MaxAggregateWorkUnits)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_WORK_UNITS");

                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    int start = checked((int)reader.TokenStartIndex);
                    nsResolver.PushScope();
                    string prefix = reader.GetPrefix();
                    string local = reader.GetLocalName();

                    while ((more = reader.Read()) && reader.TokenType == XmlTokenType.Attribute)
                    {
                        if (++workUnits > limits.MaxAggregateWorkUnits)
                            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_WORK_UNITS");

                        string aPrefix = reader.GetPrefix();
                        string aLocal = reader.GetLocalName();
                        string aVal = reader.GetString();
                        if (aPrefix.Length == 0 && string.Equals(aLocal, "xmlns", StringComparison.Ordinal))
                            SecurityFailures.DeclareNamespace(nsResolver, string.Empty, aVal, limits.MaxNamespaceBindings);
                        else if (string.Equals(aPrefix, "xmlns", StringComparison.Ordinal))
                            SecurityFailures.DeclareNamespace(nsResolver, aLocal, aVal, limits.MaxNamespaceBindings);
                    }

                    string ns = SecurityFailures.ResolveNamespace(nsResolver, prefix, isAttribute: false);
                    if (stack.Count == 2 &&
                        activeActAsStart < 0 &&
                        actAsSlice is null &&
                        string.Equals(stack[0].Local, "RequestSecurityToken", StringComparison.Ordinal) &&
                        IsWsTrustNamespace(stack[0].Ns) &&
                        string.Equals(stack[1].Local, "ActAs", StringComparison.Ordinal) &&
                        string.Equals(stack[1].Ns, WsTrustConstants.WsTrust14Namespace, StringComparison.Ordinal))
                    {
                        activeActAsStart = start;
                    }

                    stack.Add((local, ns, start));
                    continue;
                }

                if (reader.TokenType == XmlTokenType.EndElement && stack.Count > 0)
                {
                    (_, _, int closedStart) = stack[^1];
                    int depth = stack.Count;
                    stack.RemoveAt(depth - 1);
                    nsResolver.PopScope();

                    if (depth == 3 && closedStart == activeActAsStart && activeActAsStart >= 0)
                    {
                        int end = checked((int)reader.BytesConsumed);
                        actAsSlice = utf8Xml.Slice(activeActAsStart, end - activeActAsStart).ToArray();
                        activeActAsStart = -1;
                    }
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
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_DTD_PROHIBITED", ex);
        }
        catch (XmlProcessingException ex)
        {
            throw SecurityFailures.FromProcessingException(ex);
        }
        catch (FormatException ex)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML", ex);
        }

        return actAsSlice;
    }

    private static List<byte[]?> ExtractRequestedSecurityTokenSlicesUtf8(
        ReadOnlySpan<byte> utf8Xml,
        XmlSecurityLimits limits,
        bool isCollection)
    {
        var results = new List<byte[]?>();
        var reader = new Utf8XmlReader(utf8Xml, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
        {
            MaxDepth = limits.MaxDepth,
            MaxAttributes = limits.MaxAttributesPerElement,
            SkipComments = false,
            SkipProcessingInstructions = false,
            SkipWhitespace = false,
        }));

        using var nsResolver = new Utf8XmlNamespaceResolver(limits.MaxNamespaceBindings);
        var stack = new List<(string Local, string Ns, int Start)>(16);
        int expectedRstrDepth = isCollection ? 2 : 1;
        int expectedTokenDepth = isCollection ? 4 : 3;
        int activeRstrIndex = -1;
        int activeTokenStart = -1;
        long workUnits = 0;

        try
        {
            bool more = reader.Read();
            while (more)
            {
                if (++workUnits > limits.MaxAggregateWorkUnits)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_WORK_UNITS");

                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    int start = checked((int)reader.TokenStartIndex);
                    nsResolver.PushScope();
                    string prefix = reader.GetPrefix();
                    string local = reader.GetLocalName();

                    while ((more = reader.Read()) && reader.TokenType == XmlTokenType.Attribute)
                    {
                        if (++workUnits > limits.MaxAggregateWorkUnits)
                            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_WORK_UNITS");

                        string aPrefix = reader.GetPrefix();
                        string aLocal = reader.GetLocalName();
                        string aVal = reader.GetString();
                        if (aPrefix.Length == 0 && string.Equals(aLocal, "xmlns", StringComparison.Ordinal))
                            SecurityFailures.DeclareNamespace(nsResolver, string.Empty, aVal, limits.MaxNamespaceBindings);
                        else if (string.Equals(aPrefix, "xmlns", StringComparison.Ordinal))
                            SecurityFailures.DeclareNamespace(nsResolver, aLocal, aVal, limits.MaxNamespaceBindings);
                    }

                    string ns = SecurityFailures.ResolveNamespace(nsResolver, prefix, isAttribute: false);
                    int depth = stack.Count + 1;

                    if (depth == expectedRstrDepth &&
                        string.Equals(local, "RequestSecurityTokenResponse", StringComparison.Ordinal) &&
                        IsWsTrustNamespace(ns) &&
                        (!isCollection || (stack.Count == 1 &&
                            string.Equals(stack[0].Local, "RequestSecurityTokenResponseCollection", StringComparison.Ordinal) &&
                            IsWsTrustNamespace(stack[0].Ns))))
                    {
                        results.Add(null);
                        activeRstrIndex = results.Count - 1;
                    }
                    else if (depth == expectedTokenDepth &&
                        activeRstrIndex >= 0 &&
                        IsExactRequestedSecurityTokenChain(stack, isCollection))
                    {
                        if (results[activeRstrIndex] is not null || activeTokenStart >= 0)
                            throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_WST_MULTIPLE_TOKENS");
                        activeTokenStart = start;
                    }

                    stack.Add((local, ns, start));
                    continue;
                }

                if (reader.TokenType == XmlTokenType.EndElement && stack.Count > 0)
                {
                    (_, _, int closedStart) = stack[^1];
                    int depth = stack.Count;
                    stack.RemoveAt(depth - 1);
                    nsResolver.PopScope();

                    if (depth == expectedTokenDepth && closedStart == activeTokenStart && activeTokenStart >= 0 && activeRstrIndex >= 0)
                    {
                        int end = checked((int)reader.BytesConsumed);
                        results[activeRstrIndex] = utf8Xml.Slice(activeTokenStart, end - activeTokenStart).ToArray();
                        activeTokenStart = -1;
                    }
                    else if (depth == expectedRstrDepth)
                    {
                        activeRstrIndex = -1;
                    }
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
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_DTD_PROHIBITED", ex);
        }
        catch (XmlProcessingException ex)
        {
            throw SecurityFailures.FromProcessingException(ex);
        }
        catch (FormatException ex)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML", ex);
        }

        return results;
    }

    private static bool IsExactRequestedSecurityTokenChain(List<(string Local, string Ns, int Start)> stack, bool isCollection)
    {
        if (isCollection)
        {
            return stack.Count == 3 &&
                string.Equals(stack[0].Local, "RequestSecurityTokenResponseCollection", StringComparison.Ordinal) &&
                IsWsTrustNamespace(stack[0].Ns) &&
                string.Equals(stack[1].Local, "RequestSecurityTokenResponse", StringComparison.Ordinal) &&
                IsWsTrustNamespace(stack[1].Ns) &&
                string.Equals(stack[2].Local, "RequestedSecurityToken", StringComparison.Ordinal) &&
                IsWsTrustNamespace(stack[2].Ns);
        }

        return stack.Count == 2 &&
            string.Equals(stack[0].Local, "RequestSecurityTokenResponse", StringComparison.Ordinal) &&
            IsWsTrustNamespace(stack[0].Ns) &&
            string.Equals(stack[1].Local, "RequestedSecurityToken", StringComparison.Ordinal) &&
            IsWsTrustNamespace(stack[1].Ns);
    }

    private static byte[] SerializeElementWithInScopeNamespaces(XmlElement element)
    {
        using var ms = new MemoryStream(256);
        using (var writer = XmlWriter.Create(ms, new XmlWriterSettings { OmitXmlDeclaration = true, Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false) }))
        using (var nodeReader = new XmlNodeReader(element))
        {
            writer.WriteNode(nodeReader, defattr: false);
        }
        return ms.ToArray();
    }

    private static XmlDocument LoadBoundedDocument(ReadOnlySpan<byte> utf8Xml, XmlSecurityLimits limits)
    {
        try
        {
            using var ms = new MemoryStream(utf8Xml.ToArray(), writable: false);
            using var reader = XmlReader.Create(ms, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = limits.MaxDecodedCharacters,
            });
            var doc = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
            doc.Load(reader);
            return doc;
        }
        catch (XmlException ex)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML", ex);
        }
    }

    private static void ValidateInputBounds(ReadOnlySpan<byte> utf8Xml, XmlSecurityLimits limits)
    {
        if (utf8Xml.IsEmpty)
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_WST_EMPTY_INPUT");
        if (utf8Xml.Length > limits.MaxInputBytes)
            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_INPUT_BYTES");
    }

    private static bool IsWsTrustNamespace(string? ns) =>
        string.Equals(ns, WsTrustConstants.WsTrust13Namespace, StringComparison.Ordinal) ||
        string.Equals(ns, WsTrustConstants.WsTrust14Namespace, StringComparison.Ordinal);

    private static XmlElement? FindFirstChildElement(XmlElement parent)
    {
        foreach (XmlNode node in parent.ChildNodes)
        {
            if (node is XmlElement elem)
                return elem;
        }
        return null;
    }
}
