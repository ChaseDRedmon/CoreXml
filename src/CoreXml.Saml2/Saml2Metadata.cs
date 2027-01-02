using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using CoreXml.Cryptography;
using CoreXml.Dom;
using System.Text;

namespace CoreXml.Saml2;

/// <summary>
/// Bounded, NativeAOT-compatible reader for OASIS SAML 2.0 metadata (<c>md:EntityDescriptor</c> and <c>md:EntitiesDescriptor</c>).
/// Supports streaming parsing of large federation metadata bundles without DOM allocation.
/// </summary>
public static class Saml2MetadataReader
{
    /// <summary>Reads a single <c>md:EntityDescriptor</c> from UTF-8 XML bytes.</summary>
    public static Saml2EntityDescriptor ReadEntityDescriptor(
        ReadOnlySpan<byte> utf8Xml,
        Saml2Limits? limits = null,
        TimeProvider? timeProvider = null,
        TimeSpan? clockSkew = null,
        bool validateValidity = false)
    {
        Saml2Limits effective = limits ?? Saml2Limits.Default;
        _ = Saml2XmlScanner.InspectWireSafety(utf8Xml, effective);
        using XmlDocument doc = Saml2ProtocolSerializer.ParseStrictDocument(utf8Xml, effective);
        XmlElementView root = doc.RootElement;
        Saml2ProtocolSerializer.ExpectElement(root, Saml2Constants.MetadataNamespace, "EntityDescriptor");
        Saml2EntityDescriptor entity = ParseEntityDescriptor(root, effective);
        if (validateValidity)
            ValidateValidity(entity.ValidUntil, timeProvider ?? TimeProvider.System, clockSkew ?? TimeSpan.FromMinutes(2));
        return entity;
    }

    /// <summary>Reads an <c>md:EntitiesDescriptor</c> federation bundle from UTF-8 XML bytes in a single streaming pass.</summary>
    public static Saml2EntitiesDescriptor ReadEntitiesDescriptor(
        ReadOnlySpan<byte> utf8Xml,
        Saml2Limits? limits = null,
        TimeProvider? timeProvider = null,
        TimeSpan? clockSkew = null,
        bool validateValidity = false)
    {
        Saml2Limits effective = limits ?? Saml2Limits.FederationMetadata;
        if (utf8Xml.IsEmpty)
            throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "CXML_SAML2_EMPTY_INPUT");
        if (utf8Xml.Length > effective.MaxXmlBytes)
            throw Saml2Exception.Create(Saml2FailureKind.LimitExceeded, "CXML_SAML2_LIMIT_XML_BYTES");

        utf8Xml = Saml2XmlScanner.StripSingleUtf8Bom(utf8Xml);

        Saml2EntitiesDescriptor bundle = ParseEntitiesDescriptorStreaming(utf8Xml, effective);
        if (validateValidity)
        {
            TimeProvider tp = timeProvider ?? TimeProvider.System;
            TimeSpan skew = clockSkew ?? TimeSpan.FromMinutes(2);
            ValidateValidity(bundle.ValidUntil, tp, skew);
            foreach (Saml2EntityDescriptor entity in bundle.Entities)
                ValidateValidity(entity.ValidUntil, tp, skew);
        }

        return bundle;
    }

    /// <summary>Validates that an optional <c>validUntil</c> timestamp has not expired.</summary>
    public static void ValidateValidity(DateTimeOffset? validUntil, TimeProvider timeProvider, TimeSpan clockSkew)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        if (validUntil.HasValue && Saml2ProtocolSerializer.SubtractSkewClamped(timeProvider.GetUtcNow(), clockSkew) >= validUntil.Value)
            throw Saml2Exception.Create(Saml2FailureKind.ValidityWindowFailed, "CXML_SAML2_METADATA_EXPIRED");
    }

    /// <summary>
    /// Materializes a <see cref="Saml2TrustedEntity"/> from an entity descriptor, separating signing and encryption keys
    /// (including multiple rollover certificates per role).
    /// </summary>
    public static Saml2TrustedEntity ResolveTrustedEntity(Saml2EntityDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        var signingCerts = new List<X509Certificate2>();
        var encryptionCerts = new List<X509Certificate2>();
        var loadedByDer = new List<(ReadOnlyMemory<byte> Der, X509Certificate2 Cert)>();
        var ssoServices = new List<Saml2Endpoint>();
        var acsServices = new List<Saml2IndexedEndpoint>();

        try
        {
            if (descriptor.IdpSsoDescriptor is { } idp)
            {
                AddCertificates(idp.KeyDescriptors, signingCerts, encryptionCerts, loadedByDer);
                ssoServices.AddRange(idp.SingleSignOnServices);
            }

            if (descriptor.SpSsoDescriptor is { } sp)
            {
                AddCertificates(sp.KeyDescriptors, signingCerts, encryptionCerts, loadedByDer);
                acsServices.AddRange(sp.AssertionConsumerServices);
            }

            var ownedCerts = new X509Certificate2[loadedByDer.Count];
            for (int i = 0; i < loadedByDer.Count; i++)
                ownedCerts[i] = loadedByDer[i].Cert;

            return new Saml2TrustedEntity(
                descriptor.EntityId,
                descriptor.ValidUntil,
                [.. signingCerts],
                [.. encryptionCerts],
                ssoServices,
                acsServices,
                ownedCerts);
        }
        catch
        {
            for (int i = 0; i < loadedByDer.Count; i++)
                loadedByDer[i].Cert.Dispose();
            throw;
        }
    }

    private static void AddCertificates(
        IReadOnlyList<Saml2KeyDescriptor> descriptors,
        List<X509Certificate2> signingCerts,
        List<X509Certificate2> encryptionCerts,
        List<(ReadOnlyMemory<byte> Der, X509Certificate2 Cert)> loadedByDer)
    {
        foreach (Saml2KeyDescriptor kd in descriptors)
        {
            foreach (ReadOnlyMemory<byte> der in kd.CertificatesDer)
            {
                X509Certificate2? cert = null;
                for (int i = 0; i < loadedByDer.Count; i++)
                {
                    if (loadedByDer[i].Der.Span.SequenceEqual(der.Span))
                    {
                        cert = loadedByDer[i].Cert;
                        break;
                    }
                }

                if (cert is null)
                {
                    try
                    {
                        cert = X509CertificateLoader.LoadCertificate(der.Span);
                    }
                    catch (CryptographicException ex)
                    {
                        throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "CXML_SAML2_INVALID_CERTIFICATE", ex);
                    }
                    loadedByDer.Add((der, cert));
                }

                if (kd.Use is Saml2KeyUse.Signing or Saml2KeyUse.Unspecified && !signingCerts.Contains(cert))
                    signingCerts.Add(cert);
                if (kd.Use is Saml2KeyUse.Encryption or Saml2KeyUse.Unspecified && !encryptionCerts.Contains(cert))
                    encryptionCerts.Add(cert);
            }
        }
    }

    internal static Saml2EntityDescriptor ParseEntityDescriptor(XmlElementView elem, Saml2Limits limits)
    {
        string entityId = Saml2ProtocolSerializer.RequireAttr(elem, "entityID");
        string? id = Saml2ProtocolSerializer.GetAttr(elem, "ID");
        DateTimeOffset? validUntil = Saml2ProtocolSerializer.ParseOptionalInstant(Saml2ProtocolSerializer.GetAttr(elem, "validUntil"));
        TimeSpan? cacheDuration = ParseOptionalDuration(Saml2ProtocolSerializer.GetAttr(elem, "cacheDuration"));
        Saml2IdpSsoDescriptor? idp = null;
        Saml2SpSsoDescriptor? sp = null;
        int entityCertCount = 0;

        foreach (XmlElementView child in elem.Elements())
        {
            if (Saml2ProtocolSerializer.IsElement(child, Saml2Constants.MetadataNamespace, "IDPSSODescriptor"))
            {
                if (idp is not null)
                    throw Saml2Exception.Create(Saml2FailureKind.AmbiguousTarget, "CXML_SAML2_AMBIGUOUS_ELEMENT");
                idp = ParseIdpSsoDescriptor(child, limits, ref entityCertCount);
            }
            else if (Saml2ProtocolSerializer.IsElement(child, Saml2Constants.MetadataNamespace, "SPSSODescriptor"))
            {
                if (sp is not null)
                    throw Saml2Exception.Create(Saml2FailureKind.AmbiguousTarget, "CXML_SAML2_AMBIGUOUS_ELEMENT");
                sp = ParseSpSsoDescriptor(child, limits, ref entityCertCount);
            }
        }

        return new Saml2EntityDescriptor(entityId, id, validUntil, cacheDuration, idp, sp);
    }

    private static Saml2IdpSsoDescriptor ParseIdpSsoDescriptor(XmlElementView elem, Saml2Limits limits, ref int entityCertCount)
    {
        string[] protocols = SplitProtocols(Saml2ProtocolSerializer.RequireAttr(elem, "protocolSupportEnumeration"));
        var keys = new List<Saml2KeyDescriptor>();
        var sso = new List<Saml2Endpoint>();
        List<Saml2Endpoint>? slo = null;
        List<string>? formats = null;

        foreach (XmlElementView child in elem.Elements())
        {
            if (Saml2ProtocolSerializer.IsElement(child, Saml2Constants.MetadataNamespace, "KeyDescriptor"))
            {
                if (keys.Count >= limits.MaxKeyDescriptorsPerRole)
                    throw Saml2Exception.Create(Saml2FailureKind.LimitExceeded, "CXML_SAML2_LIMIT_KEY_DESCRIPTORS");
                keys.Add(ParseKeyDescriptor(child, limits, ref entityCertCount));
            }
            else if (Saml2ProtocolSerializer.IsElement(child, Saml2Constants.MetadataNamespace, "SingleSignOnService"))
            {
                if (sso.Count >= limits.MaxEndpointsPerRole)
                    throw Saml2Exception.Create(Saml2FailureKind.LimitExceeded, "CXML_SAML2_LIMIT_ENDPOINTS");
                sso.Add(ParseEndpoint(child));
            }
            else if (Saml2ProtocolSerializer.IsElement(child, Saml2Constants.MetadataNamespace, "SingleLogoutService"))
            {
                slo ??= [];
                if (slo.Count >= limits.MaxEndpointsPerRole)
                    throw Saml2Exception.Create(Saml2FailureKind.LimitExceeded, "CXML_SAML2_LIMIT_ENDPOINTS");
                slo.Add(ParseEndpoint(child));
            }
            else if (Saml2ProtocolSerializer.IsElement(child, Saml2Constants.MetadataNamespace, "NameIDFormat"))
            {
                formats ??= [];
                formats.Add(child.GetInnerText());
            }
        }

        return new Saml2IdpSsoDescriptor(
            protocols,
            keys,
            sso,
            slo,
            formats,
            Saml2ProtocolSerializer.ParseOptionalBool(Saml2ProtocolSerializer.GetAttr(elem, "WantAuthnRequestsSigned")));
    }

    private static Saml2SpSsoDescriptor ParseSpSsoDescriptor(XmlElementView elem, Saml2Limits limits, ref int entityCertCount)
    {
        string[] protocols = SplitProtocols(Saml2ProtocolSerializer.RequireAttr(elem, "protocolSupportEnumeration"));
        var keys = new List<Saml2KeyDescriptor>();
        var acs = new List<Saml2IndexedEndpoint>();
        List<Saml2Endpoint>? slo = null;
        List<string>? formats = null;

        foreach (XmlElementView child in elem.Elements())
        {
            if (Saml2ProtocolSerializer.IsElement(child, Saml2Constants.MetadataNamespace, "KeyDescriptor"))
            {
                if (keys.Count >= limits.MaxKeyDescriptorsPerRole)
                    throw Saml2Exception.Create(Saml2FailureKind.LimitExceeded, "CXML_SAML2_LIMIT_KEY_DESCRIPTORS");
                keys.Add(ParseKeyDescriptor(child, limits, ref entityCertCount));
            }
            else if (Saml2ProtocolSerializer.IsElement(child, Saml2Constants.MetadataNamespace, "AssertionConsumerService"))
            {
                if (acs.Count >= limits.MaxEndpointsPerRole)
                    throw Saml2Exception.Create(Saml2FailureKind.LimitExceeded, "CXML_SAML2_LIMIT_ENDPOINTS");
                acs.Add(ParseIndexedEndpoint(child));
            }
            else if (Saml2ProtocolSerializer.IsElement(child, Saml2Constants.MetadataNamespace, "SingleLogoutService"))
            {
                slo ??= [];
                if (slo.Count >= limits.MaxEndpointsPerRole)
                    throw Saml2Exception.Create(Saml2FailureKind.LimitExceeded, "CXML_SAML2_LIMIT_ENDPOINTS");
                slo.Add(ParseEndpoint(child));
            }
            else if (Saml2ProtocolSerializer.IsElement(child, Saml2Constants.MetadataNamespace, "NameIDFormat"))
            {
                formats ??= [];
                formats.Add(child.GetInnerText());
            }
        }

        return new Saml2SpSsoDescriptor(
            protocols,
            keys,
            acs,
            slo,
            formats,
            Saml2ProtocolSerializer.ParseOptionalBool(Saml2ProtocolSerializer.GetAttr(elem, "AuthnRequestsSigned")),
            Saml2ProtocolSerializer.ParseOptionalBool(Saml2ProtocolSerializer.GetAttr(elem, "WantAssertionsSigned")));
    }

    private static Saml2KeyDescriptor ParseKeyDescriptor(XmlElementView elem, Saml2Limits limits, ref int entityCertCount)
    {
        Saml2KeyUse use = ParseKeyUse(Saml2ProtocolSerializer.GetAttr(elem, "use"));
        var certs = new List<ReadOnlyMemory<byte>>();
        string? keyName = null;
        bool seenKeyInfo = false;
        bool seenKeyName = false;

        foreach (XmlElementView child in elem.Elements())
        {
            if (Saml2ProtocolSerializer.IsElement(child, XmlSecurityAlgorithmUris.XmlDsigNamespace, "KeyInfo"))
            {
                if (seenKeyInfo)
                    throw Saml2Exception.Create(Saml2FailureKind.AmbiguousTarget, "CXML_SAML2_AMBIGUOUS_ELEMENT");
                seenKeyInfo = true;
                foreach (XmlElementView kiChild in child.Elements())
                {
                    if (Saml2ProtocolSerializer.IsElement(kiChild, XmlSecurityAlgorithmUris.XmlDsigNamespace, "KeyName"))
                    {
                        if (seenKeyName)
                            throw Saml2Exception.Create(Saml2FailureKind.AmbiguousTarget, "CXML_SAML2_AMBIGUOUS_ELEMENT");
                        seenKeyName = true;
                        keyName = kiChild.GetInnerText();
                    }
                    else if (Saml2ProtocolSerializer.IsElement(kiChild, XmlSecurityAlgorithmUris.XmlDsigNamespace, "X509Data"))
                    {
                        foreach (XmlElementView xChild in kiChild.Elements())
                        {
                            if (Saml2ProtocolSerializer.IsElement(xChild, XmlSecurityAlgorithmUris.XmlDsigNamespace, "X509Certificate"))
                            {
                                if (++entityCertCount > limits.MaxCertificatesPerEntity)
                                    throw Saml2Exception.Create(Saml2FailureKind.LimitExceeded, "CXML_SAML2_LIMIT_CERTS_PER_ENTITY");
                                certs.Add(DecodeCertificateBase64(xChild.GetInnerText()));
                            }
                        }
                    }
                }
            }
        }

        return new Saml2KeyDescriptor(use, certs, keyName);
    }

    private static Saml2EntitiesDescriptor ParseEntitiesDescriptorStreaming(ReadOnlySpan<byte> utf8Xml, Saml2Limits limits)
    {
        var reader = new Utf8XmlReader(utf8Xml, isFinalBlock: true, new Utf8XmlReaderState(Saml2XmlScanner.CreateStrictReaderOptions(limits)));
        using var nsResolver = new Utf8XmlNamespaceResolver(limits.MaxNamespaceBindings);
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        var pendingAttrs = new List<(string Prefix, string LocalName, string Value, bool IsNsDecl)>();
        var stack = new Stack<string>(); // local name markers

        bool hasPending = false;
        string pPrefix = string.Empty;
        string pLocal = string.Empty;
        bool pEmpty = false;
        int depth = 0;

        string? bundleId = null;
        string? bundleName = null;
        DateTimeOffset? bundleValidUntil = null;
        TimeSpan? bundleCacheDuration = null;
        var entities = new List<Saml2EntityDescriptor>();

        // Current entity builder state
        bool inEntity = false;
        string? curEntityId = null;
        string? curId = null;
        DateTimeOffset? curValidUntil = null;
        TimeSpan? curCacheDuration = null;
        bool inIdp = false;
        bool inSp = false;
        string[]? curProtocols = null;
        bool? curWantAuthnSigned = null;
        bool? curAuthnSigned = null;
        bool? curWantAssertionsSigned = null;
        var curKeys = new List<Saml2KeyDescriptor>();
        var curSso = new List<Saml2Endpoint>();
        var curAcs = new List<Saml2IndexedEndpoint>();
        List<Saml2Endpoint>? curSlo = null;
        List<string>? curFormats = null;
        Saml2IdpSsoDescriptor? curIdp = null;
        Saml2SpSsoDescriptor? curSp = null;

        bool inKeyDesc = false;
        Saml2KeyUse curKeyUse = Saml2KeyUse.Unspecified;
        string? curKeyName = null;
        bool curKeyInfoSeen = false;
        bool curKeyNameSeen = false;
        var curCerts = new List<ReadOnlyMemory<byte>>();
        int curEntityCertCount = 0;
        bool inKeyName = false;
        bool inX509Cert = false;
        bool inNameIdFormat = false;
        int forbidCommentDepth = 0;
        var textAcc = new StringBuilder();
        bool rootSeen = false;

        try
        {
            while (reader.Read())
            {
                XmlTokenType token = reader.TokenType;
                if (token == XmlTokenType.Attribute)
                {
                    string aPrefix = Saml2XmlScanner.DecodeUtf8String(reader.PrefixSpan);
                    string aLocal = Saml2XmlScanner.DecodeUtf8String(reader.LocalNameSpan);
                    string aValue = Saml2XmlScanner.DecodeAttributeValue(in reader);
                    bool isNs = (aPrefix.Length == 0 && string.Equals(aLocal, "xmlns", StringComparison.Ordinal)) ||
                                string.Equals(aPrefix, "xmlns", StringComparison.Ordinal);
                    pendingAttrs.Add((aPrefix, aLocal, aValue, isNs));
                    continue;
                }

                if (hasPending)
                    FlushStart();

                switch (token)
                {
                    case XmlTokenType.StartElement:
                        pPrefix = Saml2XmlScanner.DecodeUtf8String(reader.PrefixSpan);
                        pLocal = Saml2XmlScanner.DecodeUtf8String(reader.LocalNameSpan);
                        pEmpty = reader.IsEmptyElement;
                        depth++;
                        if (depth > limits.MaxDepth)
                            throw Saml2Exception.Create(Saml2FailureKind.LimitExceeded, "CXML_SAML2_LIMIT_DEPTH");
                        pendingAttrs.Clear();
                        hasPending = true;
                        break;

                    case XmlTokenType.Text:
                    case XmlTokenType.CData:
                    case XmlTokenType.Whitespace:
                        if (inKeyName || inX509Cert || inNameIdFormat)
                            textAcc.Append(Saml2XmlScanner.DecodeTextValue(in reader));
                        break;

                    case XmlTokenType.Comment:
                        if (forbidCommentDepth > 0)
                            throw Saml2Exception.Create(Saml2FailureKind.SecurityViolation, "CXML_SAML2_COMMENT_INJECTION");
                        break;

                    case XmlTokenType.ProcessingInstruction:
                        if (forbidCommentDepth > 0)
                            throw Saml2Exception.Create(Saml2FailureKind.SecurityViolation, "CXML_SAML2_PI_INJECTION");
                        break;

                    case XmlTokenType.EndElement:
                        string closed = stack.Pop();
                        HandleEnd(closed);
                        nsResolver.PopScope();
                        depth--;
                        break;
                }
            }

            if (hasPending)
                FlushStart();
        }
        catch (XmlProcessingException ex)
        {
            throw Saml2Exception.FromXmlProcessing(ex);
        }
        catch (FormatException ex)
        {
            throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "CXML_SAML2_MALFORMED_XML", ex);
        }

        if (!rootSeen)
            throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "CXML_SAML2_EMPTY_DOCUMENT");

        return new Saml2EntitiesDescriptor(entities, bundleId, bundleName, bundleValidUntil, bundleCacheDuration);

        void FlushStart()
        {
            hasPending = false;
            nsResolver.PushScope();
            for (int i = 0; i < pendingAttrs.Count; i++)
            {
                var (Prefix, LocalName, Value, IsNsDecl) = pendingAttrs[i];
                if (!IsNsDecl)
                    continue;
                string nsPrefix = Prefix.Length == 0 ? string.Empty : LocalName;
                nsResolver.Declare(nsPrefix.AsSpan(), Value.AsSpan());
            }

            string elemNs = nsResolver.LookupNamespaceOrEmpty(pPrefix.AsSpan(), isAttribute: false);
            nsResolver.BeginAttributeCheck();
            for (int i = 0; i < pendingAttrs.Count; i++)
            {
                var (Prefix, LocalName, Value, IsNsDecl) = pendingAttrs[i];
                if (IsNsDecl)
                    continue;
                string attrNs = Prefix.Length == 0 ? string.Empty : nsResolver.LookupNamespaceOrEmpty(Prefix.AsSpan(), isAttribute: true);
                if (!nsResolver.TryAddExpandedAttribute(attrNs, LocalName))
                    throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "CXML_SAML2_DUPLICATE_ATTRIBUTE");
                if (attrNs.Length == 0 && string.Equals(LocalName, "ID", StringComparison.Ordinal))
                {
                    if (string.IsNullOrWhiteSpace(Value))
                        throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "CXML_SAML2_EMPTY_ID");
                    if (!XmlName.IsValidNCName(Value))
                        throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "CXML_SAML2_INVALID_ID");
                    if (seenIds.Count >= limits.MaxIdsInDocument)
                        throw Saml2Exception.Create(Saml2FailureKind.LimitExceeded, "CXML_SAML2_LIMIT_IDS");
                    if (!seenIds.Add(Value))
                        throw Saml2Exception.Create(Saml2FailureKind.AmbiguousTarget, "CXML_SAML2_DUPLICATE_ID");
                }
            }

            string marker = string.Empty;
            bool enteredNoComment = false;
            if (inKeyName || inX509Cert || inNameIdFormat)
                throw Saml2Exception.Create(Saml2FailureKind.SecurityViolation, "CXML_SAML2_UNEXPECTED_NESTED_ELEMENT");

            if (!rootSeen)
            {
                rootSeen = true;
                if (!string.Equals(elemNs, Saml2Constants.MetadataNamespace, StringComparison.Ordinal) ||
                    !string.Equals(pLocal, "EntitiesDescriptor", StringComparison.Ordinal))
                {
                    throw Saml2Exception.Create(Saml2FailureKind.SecurityViolation, "CXML_SAML2_UNEXPECTED_ROOT");
                }
                bundleId = FindAttr("ID");
                bundleName = FindAttr("Name");
                bundleValidUntil = Saml2ProtocolSerializer.ParseOptionalInstant(FindAttr("validUntil"));
                bundleCacheDuration = ParseOptionalDuration(FindAttr("cacheDuration"));
                marker = "EntitiesDescriptor";
            }
            else if (string.Equals(elemNs, Saml2Constants.MetadataNamespace, StringComparison.Ordinal))
            {
                if (string.Equals(pLocal, "EntitiesDescriptor", StringComparison.Ordinal))
                {
                    throw Saml2Exception.Create(Saml2FailureKind.SecurityViolation, "CXML_SAML2_NESTED_ENTITIES_DESCRIPTOR");
                }
                if (string.Equals(pLocal, "EntityDescriptor", StringComparison.Ordinal))
                {
                    if (inEntity)
                        throw Saml2Exception.Create(Saml2FailureKind.SecurityViolation, "CXML_SAML2_NESTED_ENTITY_DESCRIPTOR");
                    if (entities.Count >= limits.MaxEntitiesInBundle)
                        throw Saml2Exception.Create(Saml2FailureKind.LimitExceeded, "CXML_SAML2_LIMIT_ENTITIES");
                    inEntity = true;
                    curEntityId = FindAttr("entityID") ?? throw Saml2Exception.Create(Saml2FailureKind.TargetNotFound, "CXML_SAML2_MISSING_ATTRIBUTE");
                    curId = FindAttr("ID");
                    curValidUntil = Saml2ProtocolSerializer.ParseOptionalInstant(FindAttr("validUntil"));
                    curCacheDuration = ParseOptionalDuration(FindAttr("cacheDuration"));
                    curIdp = null;
                    curSp = null;
                    curEntityCertCount = 0;
                    marker = "EntityDescriptor";
                }
                else if (string.Equals(pLocal, "IDPSSODescriptor", StringComparison.Ordinal) && inEntity)
                {
                    if (inIdp || inSp)
                        throw Saml2Exception.Create(Saml2FailureKind.SecurityViolation, "CXML_SAML2_NESTED_ROLE_DESCRIPTOR");
                    if (curIdp is not null)
                        throw Saml2Exception.Create(Saml2FailureKind.AmbiguousTarget, "CXML_SAML2_AMBIGUOUS_ELEMENT");
                    inIdp = true;
                    curProtocols = SplitProtocols(FindAttr("protocolSupportEnumeration") ?? throw Saml2Exception.Create(Saml2FailureKind.TargetNotFound, "CXML_SAML2_MISSING_ATTRIBUTE"));
                    curWantAuthnSigned = Saml2ProtocolSerializer.ParseOptionalBool(FindAttr("WantAuthnRequestsSigned"));
                    curKeys.Clear();
                    curSso.Clear();
                    curSlo = null;
                    curFormats = null;
                    marker = "IDPSSODescriptor";
                }
                else if (string.Equals(pLocal, "SPSSODescriptor", StringComparison.Ordinal) && inEntity)
                {
                    if (inIdp || inSp)
                        throw Saml2Exception.Create(Saml2FailureKind.SecurityViolation, "CXML_SAML2_NESTED_ROLE_DESCRIPTOR");
                    if (curSp is not null)
                        throw Saml2Exception.Create(Saml2FailureKind.AmbiguousTarget, "CXML_SAML2_AMBIGUOUS_ELEMENT");
                    inSp = true;
                    curProtocols = SplitProtocols(FindAttr("protocolSupportEnumeration") ?? throw Saml2Exception.Create(Saml2FailureKind.TargetNotFound, "CXML_SAML2_MISSING_ATTRIBUTE"));
                    curAuthnSigned = Saml2ProtocolSerializer.ParseOptionalBool(FindAttr("AuthnRequestsSigned"));
                    curWantAssertionsSigned = Saml2ProtocolSerializer.ParseOptionalBool(FindAttr("WantAssertionsSigned"));
                    curKeys.Clear();
                    curAcs.Clear();
                    curSlo = null;
                    curFormats = null;
                    marker = "SPSSODescriptor";
                }
                else if (string.Equals(pLocal, "KeyDescriptor", StringComparison.Ordinal) && (inIdp || inSp))
                {
                    if (inKeyDesc)
                        throw Saml2Exception.Create(Saml2FailureKind.SecurityViolation, "CXML_SAML2_NESTED_KEY_DESCRIPTOR");
                    if (curKeys.Count >= limits.MaxKeyDescriptorsPerRole)
                        throw Saml2Exception.Create(Saml2FailureKind.LimitExceeded, "CXML_SAML2_LIMIT_KEY_DESCRIPTORS");
                    inKeyDesc = true;
                    curKeyUse = ParseKeyUse(FindAttr("use"));
                    curKeyName = null;
                    curKeyInfoSeen = false;
                    curKeyNameSeen = false;
                    curCerts.Clear();
                    marker = "KeyDescriptor";
                }
                else if (string.Equals(pLocal, "SingleSignOnService", StringComparison.Ordinal) && inIdp)
                {
                    if (curSso.Count >= limits.MaxEndpointsPerRole)
                        throw Saml2Exception.Create(Saml2FailureKind.LimitExceeded, "CXML_SAML2_LIMIT_ENDPOINTS");
                    curSso.Add(new Saml2Endpoint(
                        FindAttr("Binding") ?? throw Saml2Exception.Create(Saml2FailureKind.TargetNotFound, "CXML_SAML2_MISSING_ATTRIBUTE"),
                        FindAttr("Location") ?? throw Saml2Exception.Create(Saml2FailureKind.TargetNotFound, "CXML_SAML2_MISSING_ATTRIBUTE"),
                        FindAttr("ResponseLocation")));
                }
                else if (string.Equals(pLocal, "AssertionConsumerService", StringComparison.Ordinal) && inSp)
                {
                    if (curAcs.Count >= limits.MaxEndpointsPerRole)
                        throw Saml2Exception.Create(Saml2FailureKind.LimitExceeded, "CXML_SAML2_LIMIT_ENDPOINTS");
                    string indexText = FindAttr("index") ?? throw Saml2Exception.Create(Saml2FailureKind.TargetNotFound, "CXML_SAML2_MISSING_ATTRIBUTE");
                    if (!int.TryParse(indexText, NumberStyles.None, CultureInfo.InvariantCulture, out int index))
                        throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "CXML_SAML2_INVALID_INDEX");
                    curAcs.Add(new Saml2IndexedEndpoint(
                        FindAttr("Binding") ?? throw Saml2Exception.Create(Saml2FailureKind.TargetNotFound, "CXML_SAML2_MISSING_ATTRIBUTE"),
                        FindAttr("Location") ?? throw Saml2Exception.Create(Saml2FailureKind.TargetNotFound, "CXML_SAML2_MISSING_ATTRIBUTE"),
                        index,
                        Saml2ProtocolSerializer.ParseOptionalBool(FindAttr("isDefault")),
                        FindAttr("ResponseLocation")));
                }
                else if (string.Equals(pLocal, "SingleLogoutService", StringComparison.Ordinal) && (inIdp || inSp))
                {
                    curSlo ??= [];
                    if (curSlo.Count >= limits.MaxEndpointsPerRole)
                        throw Saml2Exception.Create(Saml2FailureKind.LimitExceeded, "CXML_SAML2_LIMIT_ENDPOINTS");
                    curSlo.Add(new Saml2Endpoint(
                        FindAttr("Binding") ?? throw Saml2Exception.Create(Saml2FailureKind.TargetNotFound, "CXML_SAML2_MISSING_ATTRIBUTE"),
                        FindAttr("Location") ?? throw Saml2Exception.Create(Saml2FailureKind.TargetNotFound, "CXML_SAML2_MISSING_ATTRIBUTE"),
                        FindAttr("ResponseLocation")));
                }
                else if (string.Equals(pLocal, "NameIDFormat", StringComparison.Ordinal) && (inIdp || inSp))
                {
                    inNameIdFormat = true;
                    enteredNoComment = true;
                    textAcc.Clear();
                    marker = "NameIDFormat";
                }
                else if (Saml2XmlScanner.IsCommentForbiddenElement(elemNs, pLocal))
                {
                    enteredNoComment = true;
                    marker = "NoComment";
                }
            }
            else if (string.Equals(elemNs, XmlSecurityAlgorithmUris.XmlDsigNamespace, StringComparison.Ordinal))
            {
                if (string.Equals(pLocal, "RetrievalMethod", StringComparison.Ordinal))
                    throw Saml2Exception.Create(Saml2FailureKind.SecurityViolation, "CXML_SAML2_RETRIEVAL_METHOD_FORBIDDEN");
                if (inKeyDesc && string.Equals(pLocal, "KeyInfo", StringComparison.Ordinal))
                {
                    if (curKeyInfoSeen)
                        throw Saml2Exception.Create(Saml2FailureKind.AmbiguousTarget, "CXML_SAML2_AMBIGUOUS_ELEMENT");
                    curKeyInfoSeen = true;
                }
                else if (inKeyDesc && string.Equals(pLocal, "KeyName", StringComparison.Ordinal))
                {
                    if (curKeyNameSeen)
                        throw Saml2Exception.Create(Saml2FailureKind.AmbiguousTarget, "CXML_SAML2_AMBIGUOUS_ELEMENT");
                    curKeyNameSeen = true;
                    inKeyName = true;
                    enteredNoComment = true;
                    textAcc.Clear();
                    marker = "KeyName";
                }
                else if (inKeyDesc && string.Equals(pLocal, "X509Certificate", StringComparison.Ordinal))
                {
                    if (++curEntityCertCount > limits.MaxCertificatesPerEntity)
                        throw Saml2Exception.Create(Saml2FailureKind.LimitExceeded, "CXML_SAML2_LIMIT_CERTS_PER_ENTITY");
                    inX509Cert = true;
                    enteredNoComment = true;
                    textAcc.Clear();
                    marker = "X509Certificate";
                }
            }
            else if (Saml2XmlScanner.IsCommentForbiddenElement(elemNs, pLocal))
            {
                enteredNoComment = true;
                marker = "NoComment";
            }

            if (enteredNoComment)
                forbidCommentDepth++;

            if (pEmpty)
            {
                HandleEnd(marker);
                nsResolver.PopScope();
                depth--;
            }
            else
            {
                stack.Push(marker);
            }
        }

        void HandleEnd(string closed)
        {
            switch (closed)
            {
                case "KeyName":
                    inKeyName = false;
                    forbidCommentDepth--;
                    curKeyName = textAcc.ToString();
                    break;
                case "X509Certificate":
                    inX509Cert = false;
                    forbidCommentDepth--;
                    curCerts.Add(DecodeCertificateBase64(textAcc.ToString()));
                    break;
                case "NameIDFormat":
                    inNameIdFormat = false;
                    forbidCommentDepth--;
                    curFormats ??= [];
                    curFormats.Add(textAcc.ToString());
                    break;
                case "NoComment":
                    forbidCommentDepth--;
                    break;
                case "KeyDescriptor":
                    inKeyDesc = false;
                    curKeys.Add(new Saml2KeyDescriptor(curKeyUse, [.. curCerts], curKeyName));
                    break;
                case "IDPSSODescriptor":
                    inIdp = false;
                    curIdp = new Saml2IdpSsoDescriptor(curProtocols!, [.. curKeys], [.. curSso], curSlo, curFormats, curWantAuthnSigned);
                    break;
                case "SPSSODescriptor":
                    inSp = false;
                    curSp = new Saml2SpSsoDescriptor(curProtocols!, [.. curKeys], [.. curAcs], curSlo, curFormats, curAuthnSigned, curWantAssertionsSigned);
                    break;
                case "EntityDescriptor":
                    inEntity = false;
                    entities.Add(new Saml2EntityDescriptor(curEntityId!, curId, curValidUntil, curCacheDuration, curIdp, curSp));
                    break;
            }
        }

        string? FindAttr(string localName)
        {
            for (int i = 0; i < pendingAttrs.Count; i++)
            {
                var (Prefix, LocalName, Value, IsNsDecl) = pendingAttrs[i];
                if (!IsNsDecl && Prefix.Length == 0 && string.Equals(LocalName, localName, StringComparison.Ordinal))
                    return Value;
            }
            return null;
        }
    }

    private static Saml2Endpoint ParseEndpoint(XmlElementView elem) =>
        new(
            Saml2ProtocolSerializer.RequireAttr(elem, "Binding"),
            Saml2ProtocolSerializer.RequireAttr(elem, "Location"),
            Saml2ProtocolSerializer.GetAttr(elem, "ResponseLocation"));

    private static Saml2IndexedEndpoint ParseIndexedEndpoint(XmlElementView elem)
    {
        string indexText = Saml2ProtocolSerializer.RequireAttr(elem, "index");
        if (!int.TryParse(indexText, NumberStyles.None, CultureInfo.InvariantCulture, out int index))
            throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "CXML_SAML2_INVALID_INDEX");
        return new Saml2IndexedEndpoint(
            Saml2ProtocolSerializer.RequireAttr(elem, "Binding"),
            Saml2ProtocolSerializer.RequireAttr(elem, "Location"),
            index,
            Saml2ProtocolSerializer.ParseOptionalBool(Saml2ProtocolSerializer.GetAttr(elem, "isDefault")),
            Saml2ProtocolSerializer.GetAttr(elem, "ResponseLocation"));
    }

    private static Saml2KeyUse ParseKeyUse(string? use) => use switch
    {
        null or "" => Saml2KeyUse.Unspecified,
        "signing" => Saml2KeyUse.Signing,
        "encryption" => Saml2KeyUse.Encryption,
        _ => throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "CXML_SAML2_INVALID_KEY_USE"),
    };

    private static string[] SplitProtocols(string value)
    {
        string[] parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "CXML_SAML2_EMPTY_PROTOCOLS");
        return parts;
    }

    private static ReadOnlyMemory<byte> DecodeCertificateBase64(string base64)
    {
        if (!Utf8XmlBase64Decoder.HasCanonicalPaddingBits(base64.AsSpan()))
            throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "CXML_SAML2_INVALID_CERTIFICATE_BASE64");
        try
        {
            return Convert.FromBase64String(base64);
        }
        catch (FormatException ex)
        {
            throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "CXML_SAML2_INVALID_CERTIFICATE_BASE64", ex);
        }
    }

    internal static TimeSpan? ParseOptionalDuration(string? value)
    {
        if (value is null)
            return null;
        if (!TryParseIsoDuration(value, out TimeSpan result))
            throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "CXML_SAML2_INVALID_DURATION");
        return result;
    }

    private static bool TryParseIsoDuration(string value, out TimeSpan result)
    {
        result = default;
        ReadOnlySpan<char> span = XmlWhitespace.Trim(value.AsSpan());
        if (span.Length < 2 || span[0] != 'P')
            return false;
        span = span[1..];

        long totalTicks = 0;
        bool inTime = false;
        bool sawComponentAfterT = false;
        int seenDateUnits = 0; // bit0=Y, bit1=M, bit2=D
        int seenTimeUnits = 0; // bit0=H, bit1=M, bit2=S
        int lastDateRank = -1;
        int lastTimeRank = -1;
        int i = 0;
        bool anyComponent = false;

        try
        {
            checked
            {
                while (i < span.Length)
                {
                    if (span[i] == 'T')
                    {
                        if (inTime)
                            return false;
                        inTime = true;
                        i++;
                        continue;
                    }

                    int start = i;
                    while (i < span.Length && (char.IsAsciiDigit(span[i]) || span[i] == '.'))
                        i++;
                    if (i == start || i >= span.Length)
                        return false;

                    ReadOnlySpan<char> num = span[start..i];
                    char unit = span[i++];
                    anyComponent = true;

                    if (!inTime)
                    {
                        if (!TryParseAsciiNonNegativeInt64Checked(num, out long v))
                            return false;
                        int rank = unit switch { 'Y' => 0, 'M' => 1, 'D' => 2, _ => -1 };
                        if (rank < 0 || rank <= lastDateRank || (seenDateUnits & (1 << rank)) != 0)
                            return false;
                        lastDateRank = rank;
                        seenDateUnits |= 1 << rank;
                        long unitDays = unit switch
                        {
                            'D' => v,
                            'Y' => v * 365L,
                            'M' => v * 30L,
                            _ => throw new OverflowException(),
                        };
                        totalTicks += unitDays * TimeSpan.TicksPerDay;
                    }
                    else
                    {
                        sawComponentAfterT = true;
                        int rank = unit switch { 'H' => 0, 'M' => 1, 'S' => 2, _ => -1 };
                        if (rank < 0 || rank <= lastTimeRank || (seenTimeUnits & (1 << rank)) != 0)
                            return false;
                        lastTimeRank = rank;
                        seenTimeUnits |= 1 << rank;
                        switch (unit)
                        {
                            case 'H':
                                if (!TryParseAsciiNonNegativeInt64Checked(num, out long h))
                                    return false;
                                totalTicks += h * TimeSpan.TicksPerHour;
                                break;
                            case 'M':
                                if (!TryParseAsciiNonNegativeInt64Checked(num, out long m))
                                    return false;
                                totalTicks += m * TimeSpan.TicksPerMinute;
                                break;
                            case 'S':
                                if (!TryParseFractionalSecondsTicksChecked(num, out long secTicks))
                                    return false;
                                totalTicks += secTicks;
                                break;
                        }
                    }
                }
            }

            if (!anyComponent || (inTime && !sawComponentAfterT) || totalTicks < 0)
                return false;

            result = new TimeSpan(totalTicks);
            return true;
        }
        catch (OverflowException)
        {
            return false;
        }
    }

    private static bool TryParseAsciiNonNegativeInt64Checked(ReadOnlySpan<char> digits, out long value)
    {
        value = 0;
        if (digits.IsEmpty)
            return false;
        for (int i = 0; i < digits.Length; i++)
        {
            char c = digits[i];
            if (!char.IsAsciiDigit(c))
                return false;
            value = checked(value * 10 + (c - '0'));
        }
        return true;
    }

    private static bool TryParseFractionalSecondsTicksChecked(ReadOnlySpan<char> num, out long ticks)
    {
        ticks = 0;
        int dotIdx = num.IndexOf('.');
        if (dotIdx < 0)
        {
            if (!TryParseAsciiNonNegativeInt64Checked(num, out long wholeSecs))
                return false;
            ticks = checked(wholeSecs * TimeSpan.TicksPerSecond);
            return true;
        }

        if (dotIdx == 0 || dotIdx == num.Length - 1)
            return false;

        if (!TryParseAsciiNonNegativeInt64Checked(num[..dotIdx], out long secs))
            return false;

        ReadOnlySpan<char> fracPart = num[(dotIdx + 1)..];
        long fracTicks = 0;
        long scale = TimeSpan.TicksPerSecond / 10;
        for (int j = 0; j < fracPart.Length; j++)
        {
            char c = fracPart[j];
            if (!char.IsAsciiDigit(c))
                return false;
            if (scale > 0)
            {
                fracTicks += (c - '0') * scale;
                scale /= 10;
            }
        }

        ticks = checked(checked(secs * TimeSpan.TicksPerSecond) + fracTicks);
        return true;
    }
}

/// <summary>Bounded, NativeAOT-compatible writer for OASIS SAML 2.0 metadata (<c>md:EntityDescriptor</c> and <c>md:EntitiesDescriptor</c>).</summary>
public static class Saml2MetadataWriter
{
    /// <summary>Writes a single <see cref="Saml2EntityDescriptor"/> to UTF-8 XML bytes.</summary>
    public static byte[] WriteEntityDescriptor(Saml2EntityDescriptor entity, Saml2Limits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(entity);
        using var buffer = new XmlPooledBufferWriter(2048);
        WriteEntityDescriptor(buffer, entity, limits);
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>Writes a single <see cref="Saml2EntityDescriptor"/> as UTF-8 XML into <paramref name="destination"/>.</summary>
    public static void WriteEntityDescriptor(IBufferWriter<byte> destination, Saml2EntityDescriptor entity, Saml2Limits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(entity);
        Saml2Limits effective = limits ?? Saml2Limits.Default;
        using var writer = new Utf8XmlWriter(destination, Saml2XmlScanner.CreateWriterOptions(effective));
        WriteEntityCore(writer, entity, declareNamespaces: true);
        writer.Complete();
    }

    /// <summary>Writes an <see cref="Saml2EntitiesDescriptor"/> bundle to UTF-8 XML bytes.</summary>
    public static byte[] WriteEntitiesDescriptor(Saml2EntitiesDescriptor bundle, Saml2Limits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        using var buffer = new XmlPooledBufferWriter(Math.Min(bundle.Entities.Count * 1536 + 512, 16 * 1024 * 1024));
        WriteEntitiesDescriptor(buffer, bundle, limits);
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>Writes an <see cref="Saml2EntitiesDescriptor"/> bundle as UTF-8 XML into <paramref name="destination"/>.</summary>
    public static void WriteEntitiesDescriptor(IBufferWriter<byte> destination, Saml2EntitiesDescriptor bundle, Saml2Limits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(bundle);
        Saml2Limits effective = limits ?? Saml2Limits.FederationMetadata;
        using var writer = new Utf8XmlWriter(destination, Saml2XmlScanner.CreateWriterOptions(effective));
        writer.StartElement("md:EntitiesDescriptor");
        writer.Attribute("xmlns:md", Saml2Constants.MetadataNamespace);
        writer.Attribute("xmlns:ds", XmlSecurityAlgorithmUris.XmlDsigNamespace);
        if (bundle.Id is not null)
            writer.Attribute("ID", bundle.Id);
        if (bundle.Name is not null)
            writer.Attribute("Name", bundle.Name);
        if (bundle.ValidUntil.HasValue)
            writer.Attribute("validUntil", Saml2ProtocolSerializer.FormatInstant(bundle.ValidUntil.Value));
        if (bundle.CacheDuration.HasValue)
            writer.Attribute("cacheDuration", FormatDuration(bundle.CacheDuration.Value));

        foreach (Saml2EntityDescriptor entity in bundle.Entities)
            WriteEntityCore(writer, entity, declareNamespaces: false);

        writer.EndElement();
        writer.Complete();
    }

    private static void WriteEntityCore(Utf8XmlWriter writer, Saml2EntityDescriptor entity, bool declareNamespaces)
    {
        writer.StartElement("md:EntityDescriptor");
        if (declareNamespaces)
        {
            writer.Attribute("xmlns:md", Saml2Constants.MetadataNamespace);
            writer.Attribute("xmlns:ds", XmlSecurityAlgorithmUris.XmlDsigNamespace);
        }
        if (entity.Id is not null)
            writer.Attribute("ID", entity.Id);
        writer.Attribute("entityID", entity.EntityId);
        if (entity.ValidUntil.HasValue)
            writer.Attribute("validUntil", Saml2ProtocolSerializer.FormatInstant(entity.ValidUntil.Value));
        if (entity.CacheDuration.HasValue)
            writer.Attribute("cacheDuration", FormatDuration(entity.CacheDuration.Value));

        if (entity.IdpSsoDescriptor is { } idp)
        {
            writer.StartElement("md:IDPSSODescriptor");
            writer.Attribute("protocolSupportEnumeration", string.Join(' ', idp.ProtocolSupportEnumeration));
            if (idp.WantAuthnRequestsSigned.HasValue)
                writer.Attribute("WantAuthnRequestsSigned", idp.WantAuthnRequestsSigned.Value ? "true" : "false");
            WriteKeyDescriptors(writer, idp.KeyDescriptors);
            WriteEndpoints(writer, "md:SingleLogoutService", idp.SingleLogoutServices);
            WriteNameIdFormats(writer, idp.NameIdFormats);
            WriteEndpoints(writer, "md:SingleSignOnService", idp.SingleSignOnServices);
            writer.EndElement();
        }

        if (entity.SpSsoDescriptor is { } sp)
        {
            writer.StartElement("md:SPSSODescriptor");
            writer.Attribute("protocolSupportEnumeration", string.Join(' ', sp.ProtocolSupportEnumeration));
            if (sp.AuthnRequestsSigned.HasValue)
                writer.Attribute("AuthnRequestsSigned", sp.AuthnRequestsSigned.Value ? "true" : "false");
            if (sp.WantAssertionsSigned.HasValue)
                writer.Attribute("WantAssertionsSigned", sp.WantAssertionsSigned.Value ? "true" : "false");
            WriteKeyDescriptors(writer, sp.KeyDescriptors);
            WriteEndpoints(writer, "md:SingleLogoutService", sp.SingleLogoutServices);
            WriteNameIdFormats(writer, sp.NameIdFormats);
            foreach (Saml2IndexedEndpoint acs in sp.AssertionConsumerServices)
            {
                writer.StartElement("md:AssertionConsumerService");
                writer.Attribute("Binding", acs.Binding);
                writer.Attribute("Location", acs.Location);
                writer.Attribute("index", acs.Index.ToString(CultureInfo.InvariantCulture));
                if (acs.IsDefault.HasValue)
                    writer.Attribute("isDefault", acs.IsDefault.Value ? "true" : "false");
                if (acs.ResponseLocation is not null)
                    writer.Attribute("ResponseLocation", acs.ResponseLocation);
                writer.EndElement();
            }
            writer.EndElement();
        }

        writer.EndElement();
    }

    private static void WriteKeyDescriptors(Utf8XmlWriter writer, IReadOnlyList<Saml2KeyDescriptor> descriptors)
    {
        foreach (Saml2KeyDescriptor kd in descriptors)
        {
            writer.StartElement("md:KeyDescriptor");
            if (kd.Use == Saml2KeyUse.Signing)
                writer.Attribute("use", "signing");
            else if (kd.Use == Saml2KeyUse.Encryption)
                writer.Attribute("use", "encryption");

            writer.StartElement("ds:KeyInfo");
            if (kd.KeyName is not null)
            {
                writer.StartElement("ds:KeyName");
                writer.Text(kd.KeyName);
                writer.EndElement();
            }
            if (kd.CertificatesDer.Count > 0)
            {
                writer.StartElement("ds:X509Data");
                foreach (ReadOnlyMemory<byte> der in kd.CertificatesDer)
                {
                    writer.StartElement("ds:X509Certificate");
                    writer.Base64Value(der.Span);
                    writer.EndElement();
                }
                writer.EndElement();
            }
            writer.EndElement();
            writer.EndElement();
        }
    }

    private static void WriteEndpoints(Utf8XmlWriter writer, string elementName, IReadOnlyList<Saml2Endpoint>? endpoints)
    {
        if (endpoints is null)
            return;
        foreach (Saml2Endpoint ep in endpoints)
        {
            writer.StartElement(elementName);
            writer.Attribute("Binding", ep.Binding);
            writer.Attribute("Location", ep.Location);
            if (ep.ResponseLocation is not null)
                writer.Attribute("ResponseLocation", ep.ResponseLocation);
            writer.EndElement();
        }
    }

    private static void WriteNameIdFormats(Utf8XmlWriter writer, IReadOnlyList<string>? formats)
    {
        if (formats is null)
            return;
        foreach (string fmt in formats)
        {
            writer.StartElement("md:NameIDFormat");
            writer.Text(fmt);
            writer.EndElement();
        }
    }

    private static string FormatDuration(TimeSpan duration)
    {
        if (duration < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(duration), "Duration must be non-negative.");

        long totalSeconds = duration.Ticks / TimeSpan.TicksPerSecond;
        long fracTicks = duration.Ticks % TimeSpan.TicksPerSecond;
        if (fracTicks == 0)
            return string.Create(CultureInfo.InvariantCulture, $"PT{totalSeconds}S");

        string frac = fracTicks.ToString("D7", CultureInfo.InvariantCulture).TrimEnd('0');
        return string.Create(CultureInfo.InvariantCulture, $"PT{totalSeconds}.{frac}S");
    }
}

/// <summary>Enveloped XMLDSig signing and fail-closed verification for SAML 2.0 metadata.</summary>
public static class Saml2MetadataVerifier
{
    /// <summary>Signs an <c>md:EntityDescriptor</c> root element using <see cref="XmlIdAttributeRule.SamlId"/>.</summary>
    public static byte[] SignEntityDescriptor(
        ReadOnlySpan<byte> metadataXml,
        XmlSigningCredentials credentials,
        XmlSignatureAlgorithm algorithm = XmlSignatureAlgorithm.RsaSha256,
        XmlDigestAlgorithm digestAlgorithm = XmlDigestAlgorithm.Sha256,
        Saml2Limits? limits = null) =>
        SignCore(metadataXml, Saml2Constants.EntityDescriptorElement, credentials, algorithm, digestAlgorithm, limits ?? Saml2Limits.Default);

    /// <summary>Signs an <c>md:EntitiesDescriptor</c> root element using <see cref="XmlIdAttributeRule.SamlId"/>.</summary>
    public static byte[] SignEntitiesDescriptor(
        ReadOnlySpan<byte> metadataXml,
        XmlSigningCredentials credentials,
        XmlSignatureAlgorithm algorithm = XmlSignatureAlgorithm.RsaSha256,
        XmlDigestAlgorithm digestAlgorithm = XmlDigestAlgorithm.Sha256,
        Saml2Limits? limits = null) =>
        SignCore(metadataXml, Saml2Constants.EntitiesDescriptorElement, credentials, algorithm, digestAlgorithm, limits ?? Saml2Limits.FederationMetadata);

    /// <summary>Verifies a signed <c>md:EntityDescriptor</c>, enforces <c>validUntil</c>, and parses strictly the verified bytes.</summary>
    public static Saml2VerifiedMetadata<Saml2EntityDescriptor> VerifyEntityDescriptor(
        ReadOnlySpan<byte> metadataXml,
        IXmlSignerTrustPolicy trustPolicy,
        Saml2VerificationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(trustPolicy);
        Saml2VerificationOptions effective = options ?? Saml2VerificationOptions.Default;
        long startTs = Stopwatch.GetTimestamp();
        using Activity? activity = Saml2Telemetry.StartActivity("verify-entity-metadata");
        try
        {
            Saml2XmlScanner.WireInspectionResult wire = Saml2XmlScanner.InspectWireSafety(metadataXml, effective.Limits);
            if (!string.Equals(wire.RootNamespaceUri, Saml2Constants.MetadataNamespace, StringComparison.Ordinal) ||
                !string.Equals(wire.RootLocalName, "EntityDescriptor", StringComparison.Ordinal))
            {
                throw Saml2Exception.Create(Saml2FailureKind.SecurityViolation, "CXML_SAML2_UNEXPECTED_ROOT");
            }
            if (wire.SignatureCount != 1 || !wire.RootHasDirectSignature)
                throw Saml2Exception.Create(Saml2FailureKind.SecurityViolation, "CXML_SAML2_INVALID_SIGNATURE_SLOT");

            var selector = XmlTargetSelector.ForIdentifiedElement(Saml2Constants.EntityDescriptorElement, XmlIdAttributeRule.SamlId);
            using VerifiedXmlSelection verified = Saml2ProtocolVerifier.VerifyXml(metadataXml, selector, trustPolicy, effective);
            using XmlDocument doc = verified.OpenVerifiedDocument(Saml2XmlScanner.CreateStrictReaderOptions(effective.Limits));
            Saml2EntityDescriptor entity = Saml2MetadataReader.ParseEntityDescriptor(doc.RootElement, effective.Limits);
            if (effective.ValidateLifetime)
                Saml2MetadataReader.ValidateValidity(entity.ValidUntil, effective.TimeProvider, effective.ClockSkew);
            Saml2Telemetry.RecordSuccess(
                activity,
                "verify-entity-metadata",
                verified.ProfileName,
                verified.AlgorithmUri,
                verified.SecurityTier,
                verified.Signer.ThumbprintSha256,
                replayKeyHashSha256: null,
                startTs,
                effective);
            return new Saml2VerifiedMetadata<Saml2EntityDescriptor>(entity, verified.Signer, verified.ProfileName);
        }
        catch (Saml2Exception ex)
        {
            Saml2Telemetry.RecordFailure(activity, "verify-entity-metadata", ex, startTs, effective);
            throw;
        }
    }

    /// <summary>Verifies a signed <c>md:EntitiesDescriptor</c> bundle, enforces <c>validUntil</c>, and parses strictly the verified bytes.</summary>
    public static Saml2VerifiedMetadata<Saml2EntitiesDescriptor> VerifyEntitiesDescriptor(
        ReadOnlySpan<byte> metadataXml,
        IXmlSignerTrustPolicy trustPolicy,
        Saml2VerificationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(trustPolicy);
        Saml2VerificationOptions effective = options ?? new Saml2VerificationOptions { Limits = Saml2Limits.FederationMetadata };
        long startTs = Stopwatch.GetTimestamp();
        using Activity? activity = Saml2Telemetry.StartActivity("verify-entities-metadata");
        try
        {
            Saml2XmlScanner.WireInspectionResult wire = Saml2XmlScanner.InspectWireSafety(metadataXml, effective.Limits);
            if (!string.Equals(wire.RootNamespaceUri, Saml2Constants.MetadataNamespace, StringComparison.Ordinal) ||
                !string.Equals(wire.RootLocalName, "EntitiesDescriptor", StringComparison.Ordinal))
            {
                throw Saml2Exception.Create(Saml2FailureKind.SecurityViolation, "CXML_SAML2_UNEXPECTED_ROOT");
            }
            if (wire.SignatureCount != 1 || !wire.RootHasDirectSignature)
                throw Saml2Exception.Create(Saml2FailureKind.SecurityViolation, "CXML_SAML2_INVALID_SIGNATURE_SLOT");

            var selector = XmlTargetSelector.ForIdentifiedElement(Saml2Constants.EntitiesDescriptorElement, XmlIdAttributeRule.SamlId);
            using VerifiedXmlSelection verified = Saml2ProtocolVerifier.VerifyXml(metadataXml, selector, trustPolicy, effective);
            byte[] verifiedBytes = verified.ToUtf8Bytes();
            Saml2EntitiesDescriptor bundle = Saml2MetadataReader.ReadEntitiesDescriptor(
                verifiedBytes,
                effective.Limits,
                effective.TimeProvider,
                effective.ClockSkew,
                effective.ValidateLifetime);
            Saml2Telemetry.RecordSuccess(
                activity,
                "verify-entities-metadata",
                verified.ProfileName,
                verified.AlgorithmUri,
                verified.SecurityTier,
                verified.Signer.ThumbprintSha256,
                replayKeyHashSha256: null,
                startTs,
                effective);
            return new Saml2VerifiedMetadata<Saml2EntitiesDescriptor>(bundle, verified.Signer, verified.ProfileName);
        }
        catch (Saml2Exception ex)
        {
            Saml2Telemetry.RecordFailure(activity, "verify-entities-metadata", ex, startTs, effective);
            throw;
        }
    }

    private static byte[] SignCore(
        ReadOnlySpan<byte> xml,
        XmlExpandedName rootElement,
        XmlSigningCredentials credentials,
        XmlSignatureAlgorithm algorithm,
        XmlDigestAlgorithm digestAlgorithm,
        Saml2Limits limits)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        var selector = XmlTargetSelector.ForIdentifiedElement(rootElement, XmlIdAttributeRule.SamlId);
        try
        {
            return XmlEnvelopedSignature.Sign(
                xml,
                selector,
                credentials,
                new XmlSigningOptions
                {
                    Profile = Saml2SignatureProfiles.ModernV1,
                    Limits = limits.ToXmlSecurityLimits(),
                    SignatureAlgorithm = algorithm,
                    DigestAlgorithm = digestAlgorithm,
                });
        }
        catch (XmlSecurityException ex)
        {
            throw Saml2Exception.FromXmlSecurity(ex);
        }
    }
}
