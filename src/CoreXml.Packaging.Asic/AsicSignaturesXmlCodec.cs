using System.Buffers;
using System.Text;
using CoreXml.Dom;
using StxDomDocument = CoreXml.Dom.XmlDocument;

namespace CoreXml.Packaging.Asic;

internal static class AsicSignaturesXmlCodec
{
    private const string XmlNamespace = "http://www.w3.org/XML/1998/namespace";
    private const string WsuNamespace = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd";

    public static byte[] WrapSignatures(IReadOnlyList<byte[]> signatureFragmentsUtf8, AsicLimits limits)
    {
        if (signatureFragmentsUtf8.Count == 0)
            throw new AsicException(AsicFailureKind.MissingSignature, "CXML_ASIC_NO_SIGNATURES", "At least one XAdES signature is required.");
        if (signatureFragmentsUtf8.Count > limits.MaxSignaturesPerFile)
            throw new AsicException(AsicFailureKind.LimitExceeded, "CXML_ASIC_LIMIT_SIGNATURES", "Signature count exceeds MaxSignaturesPerFile.");

        long totalLen = 256;
        for (int i = 0; i < signatureFragmentsUtf8.Count; i++)
            totalLen += signatureFragmentsUtf8[i].Length;
        if (totalLen > limits.MaxSignatureFileBytes)
            throw new AsicException(AsicFailureKind.LimitExceeded, "CXML_ASIC_SIGNATURE_FILE_TOO_LARGE", "Generated signatures XML exceeds MaxSignatureFileBytes.");

        using var buf = new XmlPooledBufferWriter((int)Math.Min(totalLen, int.MaxValue));
        buf.Write("<?xml version=\"1.0\" encoding=\"utf-8\"?>"u8);
        buf.Write("<asic:XAdESSignatures xmlns:asic=\""u8);
        buf.Write(XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf8).GetBytes(AsicConstants.AsicNamespace));
        buf.Write("\">"u8);

        for (int i = 0; i < signatureFragmentsUtf8.Count; i++)
        {
            ReadOnlySpan<byte> frag = StripLeadingBomAndXmlDeclaration(signatureFragmentsUtf8[i]);
            buf.Write(frag);
        }

        buf.Write("</asic:XAdESSignatures>"u8);

        if (buf.WrittenCount > limits.MaxSignatureFileBytes)
            throw new AsicException(AsicFailureKind.LimitExceeded, "CXML_ASIC_SIGNATURE_FILE_TOO_LARGE", "Generated signatures XML exceeds MaxSignatureFileBytes.");

        return buf.WrittenSpan.ToArray();
    }

    public static IReadOnlyList<ReadOnlyMemory<byte>> ExtractSignatures(
        ReadOnlySpan<byte> wrapperXmlUtf8,
        string entryPath,
        AsicLimits limits)
    {
        if (wrapperXmlUtf8.IsEmpty)
            throw new AsicException(AsicFailureKind.InvalidSignatureWrapper, "CXML_ASIC_SIGNATURES_EMPTY", $"Signature file '{entryPath}' is empty.", entryPath);
        if (wrapperXmlUtf8.Length > limits.MaxSignatureFileBytes)
            throw new AsicException(AsicFailureKind.LimitExceeded, "CXML_ASIC_SIGNATURE_FILE_TOO_LARGE", $"Signature file '{entryPath}' exceeds MaxSignatureFileBytes.", entryPath);

        // Reject DTDs, comments, and processing instructions (other than optional XML declaration).
        AsicManifestCodec.RejectCommentsAndProcessingInstructions(
            wrapperXmlUtf8,
            limits,
            AsicFailureKind.InvalidSignatureWrapper,
            "CXML_ASIC_SIGNATURES_DISALLOWED_TOKEN",
            entryPath);

        StxDomDocument doc;
        try
        {
            doc = StxDomDocument.Parse(
                wrapperXmlUtf8,
                new XmlDocumentOptions
                {
                    MaxDocumentBytes = limits.MaxSignatureFileBytes,
                    ReaderOptions = new Utf8XmlReaderOptions
                    {
                        MaxDepth = limits.MaxXmlDepth,
                        MaxAttributes = limits.MaxAttributesPerElement,
                        MaxNamespaceDeclarations = limits.MaxNamespaceBindings,
                    },
                });
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException or DecoderFallbackException or NotSupportedException)
        {
            throw new AsicException(AsicFailureKind.InvalidSignatureWrapper, "CXML_ASIC_SIGNATURES_MALFORMED", $"Signature file '{entryPath}' is malformed or uses prohibited XML features.", entryPath, ex);
        }

        using (doc)
        {
            XmlElementView root = doc.RootElement;
            if (!root.LocalNameEquals("XAdESSignatures") || !root.NamespaceUriEquals(AsicConstants.AsicNamespace))
                throw new AsicException(AsicFailureKind.InvalidSignatureWrapper, "CXML_ASIC_SIGNATURES_BAD_ROOT", $"Signature file '{entryPath}' root element must be asic:XAdESSignatures.", entryPath);

            // Reject any attributes on asic:XAdESSignatures (prevents xml:base/xml:lang/xml:space/Id smuggling).
            foreach (XmlAttributeView attr in root.EnumerateAttributes())
                throw new AsicException(AsicFailureKind.InvalidSignatureWrapper, "CXML_ASIC_SIGNATURES_UNEXPECTED_ATTR", $"Unexpected attribute '{attr.LocalName}' on asic:XAdESSignatures.", entryPath);

            // Reject duplicate XML ID attributes across the entire wrapper document (anti-XSW).
            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (XmlElementView elem in root.EnumerateDescendants(includeSelf: true))
            {
                if (elem.LocalNameEquals("XAdESSignatures") && elem.NamespaceUriEquals(AsicConstants.AsicNamespace) && !elem.Equals(root))
                    throw new AsicException(AsicFailureKind.InvalidSignatureWrapper, "CXML_ASIC_NESTED_WRAPPER", "Nested asic:XAdESSignatures elements are forbidden.", entryPath);

                foreach (XmlAttributeView attr in elem.EnumerateAttributes())
                {
                    bool isId = (attr.NamespaceUri.Length == 0 && (attr.LocalNameEquals("Id"u8) || attr.LocalNameEquals("ID"u8)))
                        || (attr.NamespaceUriEquals(XmlNamespace) && attr.LocalNameEquals("id"u8))
                        || (attr.NamespaceUriEquals(WsuNamespace) && attr.LocalNameEquals("Id"u8));
                    if (isId && !seenIds.Add(attr.Value))
                        throw new AsicException(AsicFailureKind.InvalidSignatureWrapper, "CXML_ASIC_DUPLICATE_ID", $"Duplicate ID attribute '{attr.Value}' detected inside '{entryPath}'.", entryPath);
                }
            }

            // Ensure no unexpected non-whitespace text directly inside asic:XAdESSignatures.
            var sigElems = new List<ReadOnlyMemory<byte>>(4);
            foreach (XmlElementView child in root.EnumerateElements())
            {
                if (!child.LocalNameEquals("Signature") || !child.NamespaceUriEquals(AsicConstants.XmlDsigNamespace))
                    throw new AsicException(AsicFailureKind.InvalidSignatureWrapper, "CXML_ASIC_UNEXPECTED_WRAPPER_CHILD", $"Unexpected child element '{child.LocalName}' inside asic:XAdESSignatures.", entryPath);

                if (sigElems.Count >= limits.MaxSignaturesPerFile)
                    throw new AsicException(AsicFailureKind.LimitExceeded, "CXML_ASIC_LIMIT_SIGNATURES", $"Signature file '{entryPath}' exceeds MaxSignaturesPerFile.", entryPath);

                byte[] standalone = ExtractStandaloneElement(wrapperXmlUtf8, child, entryPath, limits);
                sigElems.Add(standalone);
            }

            RejectDirectNonWhitespaceText(wrapperXmlUtf8, entryPath, limits);

            if (sigElems.Count == 0)
                throw new AsicException(AsicFailureKind.MissingSignature, "CXML_ASIC_NO_SIGNATURES", $"Signature file '{entryPath}' contains zero ds:Signature elements.", entryPath);

            return sigElems;
        }
    }

    private static void RejectDirectNonWhitespaceText(ReadOnlySpan<byte> wrapperXmlUtf8, string entryPath, AsicLimits limits)
    {
        try
        {
            var reader = new Utf8XmlReader(
                wrapperXmlUtf8,
                isFinalBlock: true,
                new Utf8XmlReaderState(new Utf8XmlReaderOptions
                {
                    MaxDepth = limits.MaxXmlDepth,
                    MaxAttributes = limits.MaxAttributesPerElement,
                    MaxNamespaceDeclarations = limits.MaxNamespaceBindings,
                }));
            int depth = 0;
            while (reader.Read())
            {
                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    if (!reader.IsEmptyElement)
                        depth++;
                }
                else if (reader.TokenType == XmlTokenType.EndElement)
                {
                    depth--;
                }
                else if (depth == 1)
                {
                    if (reader.TokenType == XmlTokenType.Text)
                    {
                        ReadOnlySpan<byte> val = reader.ValueSpan;
                        for (int i = 0; i < val.Length; i++)
                        {
                            if (val[i] is not ((byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n'))
                                throw new AsicException(AsicFailureKind.InvalidSignatureWrapper, "CXML_ASIC_UNEXPECTED_WRAPPER_TEXT", $"Unexpected non-whitespace text inside asic:XAdESSignatures in '{entryPath}'.", entryPath);
                        }
                    }
                    else if (reader.TokenType == XmlTokenType.CData)
                    {
                        throw new AsicException(AsicFailureKind.InvalidSignatureWrapper, "CXML_ASIC_UNEXPECTED_WRAPPER_TOKEN", $"Disallowed token {reader.TokenType} inside asic:XAdESSignatures in '{entryPath}'.", entryPath);
                    }
                }
            }
        }
        catch (AsicException)
        {
            throw;
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException or DecoderFallbackException or NotSupportedException)
        {
            throw new AsicException(AsicFailureKind.InvalidSignatureWrapper, "CXML_ASIC_SIGNATURES_MALFORMED", $"Signature file '{entryPath}' is malformed or uses prohibited XML features.", entryPath, ex);
        }
    }

    private static byte[] ExtractStandaloneElement(ReadOnlySpan<byte> docUtf8, XmlElementView element, string entryPath, AsicLimits limits)
    {
        ReadOnlySpan<byte> raw = docUtf8.Slice(element.RawUtf8StartOffset, element.RawUtf8Length);
        int firstTagEnd = element.StartTagEndOffset - element.RawUtf8StartOffset;
        if (firstTagEnd <= 0 || firstTagEnd > raw.Length)
            return raw.ToArray();

        // Preserve any non-asic namespace declarations inherited from parent wrapper if not redeclared on ds:Signature.
        var bindings = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (XmlNamespaceView ns in element.EnumerateNamespaces())
        {
            if (string.Equals(ns.Prefix, "xml", StringComparison.Ordinal))
                continue;
            if (string.Equals(ns.NamespaceUri, AsicConstants.AsicNamespace, StringComparison.Ordinal) &&
                !string.Equals(element.Prefix, ns.Prefix, StringComparison.Ordinal))
            {
                continue;
            }
            bindings.TryAdd(ns.Prefix, ns.NamespaceUri);
        }

        var ownDeclared = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            var tagReader = new Utf8XmlReader(
                raw,
                isFinalBlock: true,
                new Utf8XmlReaderState(new Utf8XmlReaderOptions
                {
                    MaxDepth = limits.MaxXmlDepth,
                    MaxAttributes = limits.MaxAttributesPerElement,
                    MaxNamespaceDeclarations = limits.MaxNamespaceBindings,
                }));
            if (tagReader.Read() && tagReader.TokenType == XmlTokenType.StartElement)
            {
                while (tagReader.Read() && tagReader.TokenType == XmlTokenType.Attribute)
                {
                    ReadOnlySpan<byte> name = tagReader.NameSpan;
                    if (name.SequenceEqual("xmlns"u8))
                        ownDeclared.Add(string.Empty);
                    else if (name.StartsWith("xmlns:"u8))
                        ownDeclared.Add(Encoding.UTF8.GetString(name[6..]));
                }
            }
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException or DecoderFallbackException or NotSupportedException)
        {
            throw new AsicException(AsicFailureKind.InvalidSignatureWrapper, "CXML_ASIC_SIGNATURES_MALFORMED", $"Signature element in '{entryPath}' is malformed or exceeds XML limits.", entryPath, ex);
        }

        int extraCount = 0;
        int maxNameLen = 4096;
        foreach ((string prefix, _) in bindings)
        {
            if (ownDeclared.Contains(prefix))
                continue;
            extraCount++;
            int nameLen = prefix.Length == 0 ? 5 : 6 + prefix.Length;
            if (nameLen > maxNameLen)
                maxNameLen = nameLen;
        }

        if (extraCount == 0)
            return raw.ToArray();

        using var attrBuffer = new XmlPooledBufferWriter((int)Math.Min(extraCount * 48L, 65536L), zeroBuffersOnDispose: true);
        using (var xmlWriter = new Utf8XmlWriter(attrBuffer, new XmlWriterOptions
        {
            MaxDepth = 1,
            MaxNameLength = maxNameLen,
            MaxAttributes = extraCount,
            MaxDocumentBytes = Math.Max(docUtf8.Length * 6L + 1024L, 65536L),
            NamespaceMode = true,
        }))
        {
            xmlWriter.StartElementUtf8("_"u8);
            foreach ((string prefix, string uri) in bindings)
            {
                if (ownDeclared.Contains(prefix))
                    continue;
                xmlWriter.Attribute(prefix.Length == 0 ? "xmlns" : "xmlns:" + prefix, uri);
            }
            xmlWriter.EndElement();
            xmlWriter.Complete();
        }

        bool selfClosing = firstTagEnd >= 2 && raw[firstTagEnd - 2] == (byte)'/';
        int insertNsAt = selfClosing ? firstTagEnd - 2 : firstTagEnd - 1;
        ReadOnlySpan<byte> extraBytes = attrBuffer.WrittenSpan[2..^2];
        byte[] result = new byte[raw.Length + extraBytes.Length];
        raw[..insertNsAt].CopyTo(result);
        extraBytes.CopyTo(result.AsSpan(insertNsAt));
        raw[insertNsAt..].CopyTo(result.AsSpan(insertNsAt + extraBytes.Length));
        return result;
    }

    private static ReadOnlySpan<byte> StripLeadingBomAndXmlDeclaration(ReadOnlySpan<byte> utf8)
    {
        if (utf8.Length >= 3 && utf8[0] == 0xEF && utf8[1] == 0xBB && utf8[2] == 0xBF)
            utf8 = utf8[3..];

        int pos = 0;
        while (pos < utf8.Length && utf8[pos] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            pos++;

        if (utf8[pos..].StartsWith("<?xml"u8) &&
            pos + 5 < utf8.Length &&
            utf8[pos + 5] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
        {
            int end = utf8[pos..].IndexOf("?>"u8);
            if (end >= 0)
            {
                utf8 = utf8[(pos + end + 2)..];
                while (!utf8.IsEmpty && utf8[0] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
                    utf8 = utf8[1..];
            }
        }

        return utf8;
    }
}
