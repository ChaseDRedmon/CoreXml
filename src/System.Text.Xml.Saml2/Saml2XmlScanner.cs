using System.Buffers;
using System.Text.Xml.Cryptography;

namespace System.Text.Xml.Saml2;

/// <summary>
/// Internal fail-closed UTF-8 XML scanner built on <see cref="Utf8XmlReader"/> with
/// <c>SkipComments = false</c> and <c>SkipProcessingInstructions = false</c>.
/// Enforces document-wide <c>ID</c> uniqueness, rejects comments/PIs inside SAML identifier/value elements
/// (defeating CVE-2017-11427 comment-injection attacks even under Exc-C14N without comments),
/// and validates exact structural slots for XSW 1-8 defense.
/// </summary>
internal static class Saml2XmlScanner
{
    internal static ReadOnlySpan<byte> AssertionNsUtf8 => "urn:oasis:names:tc:SAML:2.0:assertion"u8;
    internal static ReadOnlySpan<byte> ProtocolNsUtf8 => "urn:oasis:names:tc:SAML:2.0:protocol"u8;
    internal static ReadOnlySpan<byte> MetadataNsUtf8 => "urn:oasis:names:tc:SAML:2.0:metadata"u8;
    internal static ReadOnlySpan<byte> XmlDsigNsUtf8 => "http://www.w3.org/2000/09/xmldsig#"u8;
    internal static ReadOnlySpan<byte> XmlEncNsUtf8 => "http://www.w3.org/2001/04/xmlenc#"u8;

    internal readonly struct WireInspectionResult
    {
        public required string RootLocalName { get; init; }
        public required string RootNamespaceUri { get; init; }
        public required string? RootId { get; init; }
        public required int SignatureCount { get; init; }
        public required bool RootHasDirectSignature { get; init; }
        public required int DirectAssertionCount { get; init; }
        public required int DirectEncryptedAssertionCount { get; init; }
        public required bool DirectAssertionHasDirectSignature { get; init; }
        public required string? DirectAssertionId { get; init; }
        public required int TotalAssertionCount { get; init; }
        public required int TotalEncryptedAssertionCount { get; init; }
        public required bool DirectEncryptedAssertionHasSingleEncryptedData { get; init; }
        public required bool AnyCipherReference { get; init; }
    }

    internal static Utf8XmlReaderOptions CreateStrictReaderOptions(Saml2Limits limits) => new()
    {
        MaxDepth = limits.MaxDepth,
        MaxAttributes = limits.MaxAttributesPerElement,
        MaxNamespaceDeclarations = limits.MaxNamespaceBindings,
        SkipComments = false,
        SkipProcessingInstructions = false,
        SkipWhitespace = false,
    };

    /// <summary>
    /// Validates raw wire or decrypted UTF-8 XML bytes before cryptographic verification or parsing:
    /// checks DTD prohibition, bounds, duplicate IDs, comment/PI injection in identifier elements,
    /// and captures structural slot metadata for XSW 1-8 defense.
    /// </summary>
    internal static WireInspectionResult InspectWireSafety(ReadOnlySpan<byte> utf8, Saml2Limits limits)
    {
        if (utf8.IsEmpty)
            throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "STX_SAML2_EMPTY_INPUT");
        if (utf8.Length > limits.MaxXmlBytes)
            throw Saml2Exception.Create(Saml2FailureKind.LimitExceeded, "STX_SAML2_LIMIT_XML_BYTES");

        // Strip UTF-8 BOM if present for clean scanning; reader handles XML declaration directly.
        if (utf8.Length >= 3 && utf8[0] == 0xEF && utf8[1] == 0xBB && utf8[2] == 0xBF)
            utf8 = utf8[3..];

        var options = CreateStrictReaderOptions(limits);
        var reader = new Utf8XmlReader(utf8, isFinalBlock: true, new Utf8XmlReaderState(options));
        using var nsResolver = new Utf8XmlNamespaceResolver(limits.MaxNamespaceBindings);
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        var frames = new Stack<ElementFrame>();
        var pendingAttrs = new List<(string Prefix, string LocalName, string Value, bool IsNsDecl)>();

        string rootLocal = string.Empty;
        string rootNs = string.Empty;
        string? rootId = null;
        int signatureCount = 0;
        bool rootHasDirectSig = false;
        int directAssertionCount = 0;
        int directEncryptedAssertionCount = 0;
        bool directAssertionHasDirectSig = false;
        string? directAssertionId = null;
        int totalAssertionCount = 0;
        int totalEncryptedAssertionCount = 0;
        int directEncDataCount = 0;
        bool anyCipherRef = false;
        int pendingDepth = -1;
        bool pendingEmpty = false;
        string pendingElemPrefix = string.Empty;
        string pendingElemLocal = string.Empty;
        bool hasPendingElement = false;
        int depth = 0;

        try
        {
            while (reader.Read())
            {
                XmlTokenType token = reader.TokenType;
                if (token == XmlTokenType.Attribute)
                {
                    if (!hasPendingElement)
                        throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "STX_SAML2_MALFORMED_XML");
                    string aPrefix = DecodeUtf8String(reader.PrefixSpan);
                    string aLocal = DecodeUtf8String(reader.LocalNameSpan);
                    string aValue = DecodeAttributeValue(in reader);
                    bool isNsDecl = (aPrefix.Length == 0 && string.Equals(aLocal, "xmlns", StringComparison.Ordinal)) ||
                                    string.Equals(aPrefix, "xmlns", StringComparison.Ordinal);
                    pendingAttrs.Add((aPrefix, aLocal, aValue, isNsDecl));
                    continue;
                }

                if (hasPendingElement)
                {
                    FlushStartElement();
                }

                switch (token)
                {
                    case XmlTokenType.StartElement:
                        pendingElemPrefix = DecodeUtf8String(reader.PrefixSpan);
                        pendingElemLocal = DecodeUtf8String(reader.LocalNameSpan);
                        pendingEmpty = reader.IsEmptyElement;
                        pendingDepth = depth;
                        depth++;
                        if (depth > limits.MaxDepth)
                            throw Saml2Exception.Create(Saml2FailureKind.LimitExceeded, "STX_SAML2_LIMIT_DEPTH");
                        pendingAttrs.Clear();
                        hasPendingElement = true;
                        break;

                    case XmlTokenType.EndElement:
                        if (frames.Count == 0)
                            throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "STX_SAML2_MALFORMED_XML");
                        frames.Pop();
                        nsResolver.PopScope();
                        depth--;
                        break;

                    case XmlTokenType.Comment:
                        if (frames.Count > 0 && frames.Peek().ForbidCommentsAndPis)
                            throw Saml2Exception.Create(Saml2FailureKind.SecurityViolation, "STX_SAML2_COMMENT_INJECTION");
                        break;

                    case XmlTokenType.ProcessingInstruction:
                        if (frames.Count > 0 && frames.Peek().ForbidCommentsAndPis)
                            throw Saml2Exception.Create(Saml2FailureKind.SecurityViolation, "STX_SAML2_PI_INJECTION");
                        break;
                }
            }

            if (hasPendingElement)
                FlushStartElement();
        }
        catch (XmlProcessingException ex)
        {
            throw Saml2Exception.FromXmlProcessing(ex);
        }
        catch (FormatException ex)
        {
            throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "STX_SAML2_MALFORMED_XML", ex);
        }

        if (rootLocal.Length == 0)
            throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "STX_SAML2_EMPTY_DOCUMENT");

        return new WireInspectionResult
        {
            RootLocalName = rootLocal,
            RootNamespaceUri = rootNs,
            RootId = rootId,
            SignatureCount = signatureCount,
            RootHasDirectSignature = rootHasDirectSig,
            DirectAssertionCount = directAssertionCount,
            DirectEncryptedAssertionCount = directEncryptedAssertionCount,
            DirectAssertionHasDirectSignature = directAssertionHasDirectSig,
            DirectAssertionId = directAssertionId,
            TotalAssertionCount = totalAssertionCount,
            TotalEncryptedAssertionCount = totalEncryptedAssertionCount,
            DirectEncryptedAssertionHasSingleEncryptedData = directEncryptedAssertionCount == 1 && directEncDataCount == 1,
            AnyCipherReference = anyCipherRef,
        };

        void FlushStartElement()
        {
            hasPendingElement = false;
            nsResolver.PushScope();
            for (int i = 0; i < pendingAttrs.Count; i++)
            {
                var attr = pendingAttrs[i];
                if (!attr.IsNsDecl)
                    continue;
                string nsPrefix = attr.Prefix.Length == 0 ? string.Empty : attr.LocalName;
                nsResolver.Declare(nsPrefix.AsSpan(), attr.Value.AsSpan());
            }

            string elemNs = nsResolver.LookupNamespaceOrEmpty(pendingElemPrefix.AsSpan(), isAttribute: false);
            nsResolver.BeginAttributeCheck();

            string? idValue = null;
            for (int i = 0; i < pendingAttrs.Count; i++)
            {
                var attr = pendingAttrs[i];
                if (attr.IsNsDecl)
                    continue;
                string attrNs = attr.Prefix.Length == 0
                    ? string.Empty
                    : nsResolver.LookupNamespaceOrEmpty(attr.Prefix.AsSpan(), isAttribute: true);
                if (!nsResolver.TryAddExpandedAttribute(attrNs, attr.LocalName))
                    throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "STX_SAML2_DUPLICATE_ATTRIBUTE");

                if (attrNs.Length == 0 && string.Equals(attr.LocalName, "ID", StringComparison.Ordinal))
                {
                    if (string.IsNullOrWhiteSpace(attr.Value))
                        throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "STX_SAML2_EMPTY_ID");
                    if (seenIds.Count >= limits.MaxIdsInDocument)
                        throw Saml2Exception.Create(Saml2FailureKind.LimitExceeded, "STX_SAML2_LIMIT_IDS");
                    if (!seenIds.Add(attr.Value))
                        throw Saml2Exception.Create(Saml2FailureKind.AmbiguousTarget, "STX_SAML2_DUPLICATE_ID");
                    idValue = attr.Value;
                }
            }

            bool isRoot = pendingDepth == 0;
            ElementFrame? parent = frames.Count > 0 ? frames.Peek() : null;
            bool inDsig = (parent?.InDsig ?? false) ||
                          (string.Equals(elemNs, XmlSecurityAlgorithmUris.XmlDsigNamespace, StringComparison.Ordinal) &&
                           string.Equals(pendingElemLocal, "Signature", StringComparison.Ordinal));

            if (isRoot)
            {
                rootLocal = pendingElemLocal;
                rootNs = elemNs;
                rootId = idValue;
            }

            if (string.Equals(elemNs, XmlSecurityAlgorithmUris.XmlDsigNamespace, StringComparison.Ordinal) &&
                string.Equals(pendingElemLocal, "Signature", StringComparison.Ordinal))
            {
                signatureCount++;
                if (parent is { IsRoot: true })
                    rootHasDirectSig = true;
                else if (parent is { IsDirectAssertionOfResponse: true })
                    directAssertionHasDirectSig = true;
            }

            if (string.Equals(elemNs, XmlSecurityAlgorithmUris.XmlDsigNamespace, StringComparison.Ordinal) &&
                string.Equals(pendingElemLocal, "RetrievalMethod", StringComparison.Ordinal))
            {
                throw Saml2Exception.Create(Saml2FailureKind.SecurityViolation, "STX_SAML2_RETRIEVAL_METHOD_FORBIDDEN");
            }

            if (string.Equals(elemNs, XmlSecurityAlgorithmUris.XmlEncNamespace, StringComparison.Ordinal) &&
                string.Equals(pendingElemLocal, "CipherReference", StringComparison.Ordinal))
            {
                anyCipherRef = true;
            }

            bool isAssertion = string.Equals(elemNs, Saml2Constants.AssertionNamespace, StringComparison.Ordinal) &&
                               string.Equals(pendingElemLocal, "Assertion", StringComparison.Ordinal);
            bool isEncryptedAssertion = string.Equals(elemNs, Saml2Constants.AssertionNamespace, StringComparison.Ordinal) &&
                                        string.Equals(pendingElemLocal, "EncryptedAssertion", StringComparison.Ordinal);
            bool isResponseRoot = isRoot &&
                                  string.Equals(elemNs, Saml2Constants.ProtocolNamespace, StringComparison.Ordinal) &&
                                  string.Equals(pendingElemLocal, "Response", StringComparison.Ordinal);

            bool isDirectAssertionOfResponse = false;
            bool isDirectEncryptedAssertionOfResponse = false;

            if (isAssertion)
            {
                totalAssertionCount++;
                if (parent is { IsResponseRoot: true })
                {
                    directAssertionCount++;
                    isDirectAssertionOfResponse = true;
                    directAssertionId = idValue;
                }
            }

            if (isEncryptedAssertion)
            {
                totalEncryptedAssertionCount++;
                if (parent is { IsResponseRoot: true })
                {
                    directEncryptedAssertionCount++;
                    isDirectEncryptedAssertionOfResponse = true;
                }
            }

            if (parent is { IsDirectEncryptedAssertionOfResponse: true } &&
                string.Equals(elemNs, XmlSecurityAlgorithmUris.XmlEncNamespace, StringComparison.Ordinal) &&
                string.Equals(pendingElemLocal, "EncryptedData", StringComparison.Ordinal))
            {
                directEncDataCount++;
            }

            bool forbidComments = (parent?.ForbidCommentsAndPis ?? false) ||
                                  IsCommentForbiddenElement(elemNs, pendingElemLocal);

            if (pendingEmpty)
            {
                nsResolver.PopScope();
                depth--;
            }
            else
            {
                frames.Push(new ElementFrame(
                    IsRoot: isRoot,
                    IsResponseRoot: isResponseRoot,
                    IsDirectAssertionOfResponse: isDirectAssertionOfResponse,
                    IsDirectEncryptedAssertionOfResponse: isDirectEncryptedAssertionOfResponse,
                    InDsig: inDsig,
                    ForbidCommentsAndPis: forbidComments));
            }
        }
    }

    internal static bool IsCommentForbiddenElement(string namespaceUri, string localName)
    {
        if (string.Equals(namespaceUri, Saml2Constants.AssertionNamespace, StringComparison.Ordinal))
        {
            return localName is "NameID" or "BaseID" or "Issuer" or "Audience" or
                "AuthnContextClassRef" or "AuthnContextDeclRef" or "AuthenticatingAuthority" or
                "AttributeValue" or "SubjectConfirmationData";
        }

        if (string.Equals(namespaceUri, Saml2Constants.ProtocolNamespace, StringComparison.Ordinal))
        {
            return localName is "StatusMessage" or "SessionIndex" or "Artifact" or "RequesterID";
        }

        if (string.Equals(namespaceUri, Saml2Constants.MetadataNamespace, StringComparison.Ordinal))
        {
            return localName is "NameIDFormat" or "OrganizationName" or "OrganizationDisplayName" or
                "OrganizationURL" or "ServiceName" or "ServiceDescription" or "EmailAddress" or
                "Company" or "GivenName" or "SurName" or "TelephoneNumber";
        }

        if (string.Equals(namespaceUri, XmlSecurityAlgorithmUris.XmlDsigNamespace, StringComparison.Ordinal))
        {
            return localName is "KeyName" or "X509Certificate";
        }

        return false;
    }

    internal static string DecodeUtf8String(ReadOnlySpan<byte> utf8) =>
        utf8.IsEmpty ? string.Empty : Encoding.UTF8.GetString(utf8);

    internal static string DecodeAttributeValue(in Utf8XmlReader reader) =>
        DecodeTokenValue(in reader, XmlTokenType.Attribute);

    internal static string DecodeTextValue(in Utf8XmlReader reader) =>
        DecodeTokenValue(in reader, reader.TokenType);

    private static string DecodeTokenValue(in Utf8XmlReader reader, XmlTokenType tokenType)
    {
        if (!reader.HasValueSequence)
        {
            ReadOnlySpan<byte> raw = reader.ValueSpan;
            if (raw.IsEmpty)
                return string.Empty;
            if (!reader.ValueIsEscaped && tokenType is XmlTokenType.Text or XmlTokenType.CData or XmlTokenType.Whitespace)
                return Encoding.UTF8.GetString(raw);
            byte[]? rented = raw.Length > 256 ? ArrayPool<byte>.Shared.Rent(raw.Length) : null;
            Span<byte> dest = rented is not null ? rented.AsSpan(0, raw.Length) : stackalloc byte[raw.Length];
            try
            {
                if (!Utf8XmlReader.TryUnescapeUtf8(raw, tokenType, dest, out int written))
                    throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "STX_SAML2_MALFORMED_XML");
                return Encoding.UTF8.GetString(dest[..written]);
            }
            finally
            {
                if (rented is not null)
                    ArrayPool<byte>.Shared.Return(rented);
            }
        }
        ReadOnlySequence<byte> seq = reader.ValueSequence;
        int len = checked((int)seq.Length);
        byte[] rawBuf = ArrayPool<byte>.Shared.Rent(len);
        byte[] destBuf = ArrayPool<byte>.Shared.Rent(len);
        try
        {
            seq.CopyTo(rawBuf);
            ReadOnlySpan<byte> raw = rawBuf.AsSpan(0, len);
            if (!Utf8XmlReader.TryUnescapeUtf8(raw, tokenType, destBuf.AsSpan(0, len), out int written))
                throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "STX_SAML2_MALFORMED_XML");
            return Encoding.UTF8.GetString(destBuf.AsSpan(0, written));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rawBuf);
            ArrayPool<byte>.Shared.Return(destBuf);
        }
    }

    internal static XmlWriterOptions CreateWriterOptions(Saml2Limits limits) => new()
    {
        NamespaceMode = true,
        LexicalMode = false,
        MaxDepth = limits.MaxDepth,
        MaxNameLength = 4096,
        MaxAttributes = limits.MaxAttributesPerElement,
        MaxNamespaceDeclarations = limits.MaxNamespaceBindings,
        MaxDocumentBytes = limits.MaxXmlBytes,
    };

    private readonly record struct ElementFrame(
        bool IsRoot,
        bool IsResponseRoot,
        bool IsDirectAssertionOfResponse,
        bool IsDirectEncryptedAssertionOfResponse,
        bool InDsig,
        bool ForbidCommentsAndPis);
}
