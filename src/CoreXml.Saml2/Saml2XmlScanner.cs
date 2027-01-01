using System.Buffers;
using System.Runtime.InteropServices;
using System.Text;
using CoreXml.Cryptography;
using CoreXml.Internal;

namespace CoreXml.Saml2;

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
    private static ReadOnlySpan<byte> WsuNsUtf8 => "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd"u8;
    private static ReadOnlySpan<byte> XmlNsUtf8 => "http://www.w3.org/XML/1998/namespace"u8;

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

    internal static ReadOnlySpan<byte> StripSingleUtf8Bom(ReadOnlySpan<byte> utf8)
    {
        if (utf8.Length >= 3 && utf8[0] == 0xEF && utf8[1] == 0xBB && utf8[2] == 0xBF)
        {
            utf8 = utf8[3..];
            if (utf8.Length >= 3 && utf8[0] == 0xEF && utf8[1] == 0xBB && utf8[2] == 0xBF)
                throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "CXML_SAML2_MALFORMED_XML");
        }
        return utf8;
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
            throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "CXML_SAML2_EMPTY_INPUT");
        if (utf8.Length > limits.MaxXmlBytes)
            throw Saml2Exception.Create(Saml2FailureKind.LimitExceeded, "CXML_SAML2_LIMIT_XML_BYTES");

        // Strip at most a single leading UTF-8 BOM; reject a second leading UTF-8 BOM fail-closed.
        utf8 = StripSingleUtf8Bom(utf8);

        var options = CreateStrictReaderOptions(limits);
        var reader = new Utf8XmlReader(utf8, isFinalBlock: true, new Utf8XmlReaderState(options));
        using var nsResolver = new Utf8XmlNamespaceResolver(limits.MaxNamespaceBindings);
        using var tag = new Utf8XmlStartTag(
            initialByteCapacity: 512,
            initialAttributeCapacity: 16,
            zeroBuffersOnDispose: true,
            maxBytes: limits.MaxXmlBytes);
        var seenIds = new PooledUtf8IdSet();
        StackBuffer64<ElementFrame> inlineFramesStorage = default;
        Span<ElementFrame> inlineFrames = inlineFramesStorage.AsSpan();
        List<ElementFrame>? overflowFrames = null;
        int frameCount = 0;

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
        int depth = 0;

        try
        {
            try
            {
                bool more = reader.Read();
                while (more)
                {
                    XmlTokenType token = reader.TokenType;
                    if (token == XmlTokenType.StartElement)
                    {
                        int currentDepth = depth;
                        depth++;
                        if (depth > limits.MaxDepth)
                            throw Saml2Exception.Create(Saml2FailureKind.LimitExceeded, "CXML_SAML2_LIMIT_DEPTH");

                        more = tag.TryReadStartTag(ref reader, nsResolver, stageNamespaceDeclarations: false, checkDuplicateExpandedAttributes: false);
                        if (!more)
                        {
                            depth--;
                            break;
                        }

                        ReadOnlySpan<byte> elemNs = tag.ElementNamespaceUriUtf8;
                        ReadOnlySpan<byte> elemLocal = tag.ElementLocalNameUtf8;
                        nsResolver.BeginAttributeCheck();

                        int idAttrIndex = -1;
                        int attrCount = tag.AttributeCount;
                        for (int i = 0; i < attrCount; i++)
                        {
                            ReadOnlySpan<byte> attrNs = tag.GetAttributeNamespaceUriUtf8(i);
                            ReadOnlySpan<byte> attrLocal = tag.GetAttributeLocalNameUtf8(i);
                            if (!nsResolver.TryAddExpandedAttribute(attrNs, attrLocal))
                                throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "CXML_SAML2_DUPLICATE_ATTRIBUTE");

                            bool isSamlId = attrNs.IsEmpty && attrLocal.SequenceEqual("ID"u8);
                            bool isCrossId = !isSamlId &&
                                ((attrNs.IsEmpty && attrLocal.SequenceEqual("Id"u8)) ||
                                 (attrNs.SequenceEqual(XmlNsUtf8) && attrLocal.SequenceEqual("id"u8)) ||
                                 (attrNs.SequenceEqual(WsuNsUtf8) && attrLocal.SequenceEqual("Id"u8)));

                            if (isSamlId || isCrossId)
                            {
                                ReadOnlySpan<byte> attrVal = tag.GetAttributeValueUtf8(i);
                                if (IsWhiteSpaceOnlyUtf8(attrVal))
                                    throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "CXML_SAML2_EMPTY_ID");
                                if (!XmlName.IsValidNCName(attrVal))
                                    throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "CXML_SAML2_INVALID_ID");
                                if (seenIds.Count >= limits.MaxIdsInDocument)
                                    throw Saml2Exception.Create(Saml2FailureKind.LimitExceeded, "CXML_SAML2_LIMIT_IDS");
                                if (!seenIds.TryAdd(attrVal))
                                    throw Saml2Exception.Create(Saml2FailureKind.AmbiguousTarget, "CXML_SAML2_DUPLICATE_ID");
                                if (isSamlId)
                                    idAttrIndex = i;
                            }
                        }

                        bool isRoot = currentDepth == 0;
                        bool hasParent = frameCount > 0;
                        ElementFrame parent = hasParent
                            ? (frameCount <= inlineFrames.Length ? inlineFrames[frameCount - 1] : overflowFrames![frameCount - inlineFrames.Length - 1])
                            : default;

                        bool isDsigNs = elemNs.SequenceEqual(XmlDsigNsUtf8);
                        bool isEncNs = !isDsigNs && elemNs.SequenceEqual(XmlEncNsUtf8);
                        bool isAssertionNs = !isDsigNs && !isEncNs && elemNs.SequenceEqual(AssertionNsUtf8);
                        bool isProtocolNs = !isDsigNs && !isEncNs && !isAssertionNs && elemNs.SequenceEqual(ProtocolNsUtf8);

                        bool isSignature = isDsigNs && elemLocal.SequenceEqual("Signature"u8);
                        bool inDsig = (hasParent && parent.InDsig) || isSignature;

                        if (isRoot)
                        {
                            rootLocal = DecodeUtf8String(elemLocal);
                            rootNs = DecodeUtf8String(elemNs);
                            rootId = idAttrIndex >= 0 ? DecodeUtf8String(tag.GetAttributeValueUtf8(idAttrIndex)) : null;
                        }

                        if (isSignature)
                        {
                            signatureCount++;
                            if (hasParent && parent.IsRoot)
                                rootHasDirectSig = true;
                            else if (hasParent && parent.IsDirectAssertionOfResponse)
                                directAssertionHasDirectSig = true;
                        }

                        if (isDsigNs && elemLocal.SequenceEqual("RetrievalMethod"u8))
                            throw Saml2Exception.Create(Saml2FailureKind.SecurityViolation, "CXML_SAML2_RETRIEVAL_METHOD_FORBIDDEN");

                        if (isEncNs && elemLocal.SequenceEqual("CipherReference"u8))
                            anyCipherRef = true;

                        bool isAssertion = isAssertionNs && elemLocal.SequenceEqual("Assertion"u8);
                        bool isEncryptedAssertion = isAssertionNs && !isAssertion && elemLocal.SequenceEqual("EncryptedAssertion"u8);
                        bool isResponseRoot = isRoot && isProtocolNs && elemLocal.SequenceEqual("Response"u8);

                        bool isDirectAssertionOfResponse = false;
                        bool isDirectEncryptedAssertionOfResponse = false;

                        if (isAssertion)
                        {
                            totalAssertionCount++;
                            if (hasParent && parent.IsResponseRoot)
                            {
                                directAssertionCount++;
                                isDirectAssertionOfResponse = true;
                                directAssertionId = idAttrIndex >= 0 ? DecodeUtf8String(tag.GetAttributeValueUtf8(idAttrIndex)) : null;
                            }
                        }

                        if (isEncryptedAssertion)
                        {
                            totalEncryptedAssertionCount++;
                            if (hasParent && parent.IsResponseRoot)
                            {
                                directEncryptedAssertionCount++;
                                isDirectEncryptedAssertionOfResponse = true;
                            }
                        }

                        if (hasParent && parent.IsDirectEncryptedAssertionOfResponse &&
                            isEncNs && elemLocal.SequenceEqual("EncryptedData"u8))
                        {
                            directEncDataCount++;
                        }

                        bool forbidComments = (hasParent && parent.ForbidCommentsAndPis) ||
                                              IsCommentForbiddenElement(elemNs, elemLocal);

                        var frame = new ElementFrame(
                            IsRoot: isRoot,
                            IsResponseRoot: isResponseRoot,
                            IsDirectAssertionOfResponse: isDirectAssertionOfResponse,
                            IsDirectEncryptedAssertionOfResponse: isDirectEncryptedAssertionOfResponse,
                            InDsig: inDsig,
                            ForbidCommentsAndPis: forbidComments);

                        if (frameCount < inlineFrames.Length)
                            inlineFrames[frameCount] = frame;
                        else
                            (overflowFrames ??= [with(16)]).Add(frame);
                        frameCount++;
                        continue;
                    }

                    switch (token)
                    {
                        case XmlTokenType.EndElement:
                            if (frameCount == 0)
                                throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "CXML_SAML2_MALFORMED_XML");
                            frameCount--;
                            if (frameCount >= inlineFrames.Length)
                                overflowFrames!.RemoveAt(overflowFrames.Count - 1);
                            nsResolver.PopScope();
                            depth--;
                            break;

                        case XmlTokenType.Comment:
                            if (frameCount > 0)
                            {
                                ElementFrame top = frameCount <= inlineFrames.Length
                                    ? inlineFrames[frameCount - 1]
                                    : overflowFrames![frameCount - inlineFrames.Length - 1];
                                if (top.ForbidCommentsAndPis)
                                    throw Saml2Exception.Create(Saml2FailureKind.SecurityViolation, "CXML_SAML2_COMMENT_INJECTION");
                            }
                            break;

                        case XmlTokenType.ProcessingInstruction:
                            if (frameCount > 0)
                            {
                                ElementFrame top = frameCount <= inlineFrames.Length
                                    ? inlineFrames[frameCount - 1]
                                    : overflowFrames![frameCount - inlineFrames.Length - 1];
                                if (top.ForbidCommentsAndPis)
                                    throw Saml2Exception.Create(Saml2FailureKind.SecurityViolation, "CXML_SAML2_PI_INJECTION");
                            }
                            break;

                        case XmlTokenType.Attribute:
                            throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "CXML_SAML2_MALFORMED_XML");
                    }

                    more = reader.Read();
                }
            }
            finally
            {
                seenIds.Dispose();
            }
        }
        catch (XmlProcessingException ex)
        {
            throw Saml2Exception.FromXmlProcessing(ex);
        }
        catch (FormatException ex)
        {
            throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "CXML_SAML2_MALFORMED_XML", ex);
        }

        if (rootLocal.Length == 0)
            throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "CXML_SAML2_EMPTY_DOCUMENT");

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
    }

    internal static bool IsCommentForbiddenElement(ReadOnlySpan<byte> namespaceUriUtf8, ReadOnlySpan<byte> localNameUtf8)
    {
        if (namespaceUriUtf8.SequenceEqual(AssertionNsUtf8))
        {
            return localNameUtf8.SequenceEqual("NameID"u8) ||
                   localNameUtf8.SequenceEqual("BaseID"u8) ||
                   localNameUtf8.SequenceEqual("Issuer"u8) ||
                   localNameUtf8.SequenceEqual("Audience"u8) ||
                   localNameUtf8.SequenceEqual("AuthnContextClassRef"u8) ||
                   localNameUtf8.SequenceEqual("AuthnContextDeclRef"u8) ||
                   localNameUtf8.SequenceEqual("AuthenticatingAuthority"u8) ||
                   localNameUtf8.SequenceEqual("AttributeValue"u8) ||
                   localNameUtf8.SequenceEqual("SubjectConfirmationData"u8);
        }

        if (namespaceUriUtf8.SequenceEqual(ProtocolNsUtf8))
        {
            return localNameUtf8.SequenceEqual("StatusMessage"u8) ||
                   localNameUtf8.SequenceEqual("SessionIndex"u8) ||
                   localNameUtf8.SequenceEqual("Artifact"u8) ||
                   localNameUtf8.SequenceEqual("RequesterID"u8);
        }

        if (namespaceUriUtf8.SequenceEqual(MetadataNsUtf8))
        {
            return localNameUtf8.SequenceEqual("NameIDFormat"u8) ||
                   localNameUtf8.SequenceEqual("OrganizationName"u8) ||
                   localNameUtf8.SequenceEqual("OrganizationDisplayName"u8) ||
                   localNameUtf8.SequenceEqual("OrganizationURL"u8) ||
                   localNameUtf8.SequenceEqual("ServiceName"u8) ||
                   localNameUtf8.SequenceEqual("ServiceDescription"u8) ||
                   localNameUtf8.SequenceEqual("EmailAddress"u8) ||
                   localNameUtf8.SequenceEqual("Company"u8) ||
                   localNameUtf8.SequenceEqual("GivenName"u8) ||
                   localNameUtf8.SequenceEqual("SurName"u8) ||
                   localNameUtf8.SequenceEqual("TelephoneNumber"u8);
        }

        if (namespaceUriUtf8.SequenceEqual(XmlDsigNsUtf8))
        {
            return localNameUtf8.SequenceEqual("KeyName"u8) ||
                   localNameUtf8.SequenceEqual("X509Certificate"u8);
        }

        return false;
    }

    private static bool IsWhiteSpaceOnlyUtf8(ReadOnlySpan<byte> utf8)
    {
        int i = 0;
        while (i < utf8.Length)
        {
            byte b = utf8[i];
            if (b < 0x80)
            {
                if (!char.IsWhiteSpace((char)b))
                    return false;
                i++;
                continue;
            }
            if (Rune.DecodeFromUtf8(utf8[i..], out Rune rune, out int consumed) != OperationStatus.Done ||
                !Rune.IsWhiteSpace(rune))
            {
                return false;
            }
            i += consumed;
        }
        return true;
    }

    [StructLayout(LayoutKind.Auto)]
    private ref struct PooledUtf8IdSet
    {
        [StructLayout(LayoutKind.Auto)]
        private struct Entry
        {
            public int OffsetPlusOne;
            public int Length;
            public uint Hash;
        }

        private byte[]? _arena;
        private int _arenaUsed;
        private Entry[]? _buckets;
        private int _capacity;
        private int _count;

        public readonly int Count => _count;

        public bool TryAdd(ReadOnlySpan<byte> idUtf8)
        {
            if (_buckets is null)
            {
                _capacity = 32;
                _buckets = ArrayPool<Entry>.Shared.Rent(_capacity);
                _buckets.AsSpan(0, _capacity).Clear();
            }
            else if (_count >= _capacity - (_capacity >> 2))
            {
                GrowBuckets();
            }

            uint hash = ComputeHash(idUtf8);
            int mask = _capacity - 1;
            int slot = (int)(hash & (uint)mask);
            Entry[] buckets = _buckets;
            byte[]? arena = _arena;
            while (true)
            {
                ref Entry entry = ref buckets[slot];
                if (entry.OffsetPlusOne == 0)
                {
                    int offset = AppendArena(idUtf8);
                    entry.OffsetPlusOne = offset + 1;
                    entry.Length = idUtf8.Length;
                    entry.Hash = hash;
                    _count++;
                    return true;
                }
                if (entry.Hash == hash && entry.Length == idUtf8.Length &&
                    arena.AsSpan(entry.OffsetPlusOne - 1, entry.Length).SequenceEqual(idUtf8))
                {
                    return false;
                }
                slot = (slot + 1) & mask;
            }
        }

        private int AppendArena(ReadOnlySpan<byte> value)
        {
            int offset = _arenaUsed;
            int required = checked(offset + value.Length);
            if (_arena is null || required > _arena.Length)
            {
                int nextSize = _arena is null ? Math.Max(256, required) : (int)Math.Min(Math.Max(_arena.Length * 2L, required), Array.MaxLength);
                byte[] next = ArrayPool<byte>.Shared.Rent(nextSize);
                byte[]? old = _arena;
                if (old is not null)
                {
                    if (_arenaUsed > 0)
                        old.AsSpan(0, _arenaUsed).CopyTo(next);
                    _arena = next;
                    ZeroingArrayPool.Return(old);
                }
                else
                {
                    _arena = next;
                }
            }
            if (!value.IsEmpty)
                value.CopyTo(_arena.AsSpan(offset));
            _arenaUsed = required;
            return offset;
        }

        private void GrowBuckets()
        {
            int newCapacity = checked(_capacity * 2);
            Entry[] next = ArrayPool<Entry>.Shared.Rent(newCapacity);
            next.AsSpan(0, newCapacity).Clear();
            int mask = newCapacity - 1;
            Entry[] old = _buckets!;
            for (int i = 0; i < _capacity; i++)
            {
                Entry e = old[i];
                if (e.OffsetPlusOne == 0)
                    continue;
                int slot = (int)(e.Hash & (uint)mask);
                while (next[slot].OffsetPlusOne != 0)
                    slot = (slot + 1) & mask;
                next[slot] = e;
            }
            ArrayPool<Entry>.Shared.Return(old, clearArray: true);
            _buckets = next;
            _capacity = newCapacity;
        }

        public void Dispose()
        {
            byte[]? arena = _arena;
            _arena = null;
            Entry[]? buckets = _buckets;
            _buckets = null;
            _arenaUsed = 0;
            _capacity = 0;
            _count = 0;
            try
            {
                if (arena is not null)
                    ZeroingArrayPool.Return(arena);
            }
            finally
            {
                if (buckets is not null)
                    ArrayPool<Entry>.Shared.Return(buckets, clearArray: true);
            }
        }

        private static uint ComputeHash(ReadOnlySpan<byte> data)
        {
            // Use process-randomized System.HashCode (Marvin32) to prevent O(n^2) HashDoS on untrusted IDs.
            var hash = new HashCode();
            hash.AddBytes(data);
            return (uint)hash.ToHashCode();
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
            StackBuffer256<byte> destStorage = default;
            Span<byte> dest = rented is not null ? rented.AsSpan(0, raw.Length) : destStorage.AsSpan(raw.Length);
            try
            {
                if (!Utf8XmlReader.TryUnescapeUtf8(raw, tokenType, dest, out int written))
                    throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "CXML_SAML2_MALFORMED_XML");
                return Encoding.UTF8.GetString(dest[..written]);
            }
            finally
            {
                if (rented is not null)
                    ZeroingArrayPool.Return(rented);
            }
        }
        ReadOnlySequence<byte> seq = reader.ValueSequence;
        int len = checked((int)seq.Length);
        byte[] rawBuf = ArrayPool<byte>.Shared.Rent(len);
        byte[]? destBuf = null;
        try
        {
            destBuf = ArrayPool<byte>.Shared.Rent(len);
            seq.CopyTo(rawBuf);
            ReadOnlySpan<byte> raw = rawBuf.AsSpan(0, len);
            if (!Utf8XmlReader.TryUnescapeUtf8(raw, tokenType, destBuf.AsSpan(0, len), out int written))
                throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "CXML_SAML2_MALFORMED_XML");
            return Encoding.UTF8.GetString(destBuf.AsSpan(0, written));
        }
        finally
        {
            try
            {
                ZeroingArrayPool.Return(rawBuf);
            }
            finally
            {
                if (destBuf is not null)
                    ZeroingArrayPool.Return(destBuf);
            }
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
