using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Xml.Cryptography;
using System.Text.Xml.Dom;
using System.Xml;
using StxXmlDocument = System.Text.Xml.Dom.XmlDocument;

namespace System.Text.Xml.CoreWCF.Security;

/// <summary>
/// Shared internal XML security parsing, timestamp validation, and native UTF-8 DOM serialization helpers
/// used across WS-Security, SOAP attachments, WS-Trust, and XUA SAML validation.
/// </summary>
internal static class WsSecurityXmlHelpers
{
    private static ReadOnlySpan<byte> WsuNamespaceUtf8 => "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd"u8;

    internal static DateTimeOffset AddSkewClamped(DateTimeOffset valueUtc, TimeSpan skew) =>
        DateTimeOffset.MaxValue - valueUtc <= skew ? DateTimeOffset.MaxValue : valueUtc + skew;

    internal static (DateTimeOffset CreatedUtc, DateTimeOffset ExpiresUtc) ParseAndValidateTimestamp(
        VerifiedXmlSelection selection,
        TimeSpan maxLifetime,
        TimeSpan clockSkew,
        DateTimeOffset nowUtc,
        XmlSecurityLimits limits)
    {
        byte[] tsBytes = selection.ToUtf8Bytes();
        try
        {
            var reader = new Utf8XmlReader(tsBytes, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
            {
                MaxDepth = Math.Min(limits.MaxDepth, 16),
                MaxAttributes = Math.Min(limits.MaxAttributesPerElement, 32),
                MaxNamespaceDeclarations = Math.Min(limits.MaxNamespaceBindings, 32),
                SkipComments = true,
                SkipProcessingInstructions = true,
                SkipWhitespace = true,
            }));

            using var nsResolver = new Utf8XmlNamespaceResolver(limits.MaxNamespaceBindings);
            int depth = 0;
            string? createdText = null;
            string? expiresText = null;
            int createdCount = 0;
            int expiresCount = 0;
            StringBuilder? activeText = null;
            int activeKind = 0; // 1 = Created, 2 = Expires
            Span<byte> unescapeScratch = stackalloc byte[256];
            ReadOnlySpan<byte> tsSpan = tsBytes;

            bool more = reader.Read();
            while (more)
            {
                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    depth++;
                    nsResolver.PushScope();
                    int elemStart = checked((int)reader.TokenStartIndex);
                    int pLen = reader.PrefixSpan.Length;
                    int lLen = reader.LocalNameSpan.Length;
                    int pOff = elemStart + 1;
                    int lOff = pLen > 0 ? pOff + pLen + 1 : pOff;

                    while ((more = reader.Read()) && reader.TokenType == XmlTokenType.Attribute)
                    {
                        if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(reader.PrefixSpan, reader.LocalNameSpan, out ReadOnlySpan<byte> declPrefix))
                        {
                            if (nsResolver.BindingCount >= limits.MaxNamespaceBindings)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_NAMESPACES");
                            DeclareUtf8Value(nsResolver, declPrefix, ref reader, unescapeScratch);
                        }
                    }

                    ReadOnlySpan<byte> elemPrefix = pLen == 0 ? default : tsSpan.Slice(pOff, pLen);
                    ReadOnlySpan<byte> elemLocal = tsSpan.Slice(lOff, lLen);
                    nsResolver.TryLookupNamespace(elemPrefix, isAttribute: false, out ReadOnlySpan<byte> ns);

                    if (depth == 1)
                    {
                        if (!elemLocal.SequenceEqual("Timestamp"u8) || !ns.SequenceEqual(WsuNamespaceUtf8))
                            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_INVALID_TIMESTAMP");
                    }
                    else if (depth == 2 && ns.SequenceEqual(WsuNamespaceUtf8))
                    {
                        if (elemLocal.SequenceEqual("Created"u8))
                        {
                            if (++createdCount > 1)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_INVALID_TIMESTAMP");
                            activeKind = 1;
                            activeText = new StringBuilder(32);
                        }
                        else if (elemLocal.SequenceEqual("Expires"u8))
                        {
                            if (++expiresCount > 1)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_INVALID_TIMESTAMP");
                            activeKind = 2;
                            activeText = new StringBuilder(32);
                        }
                        else
                        {
                            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_INVALID_TIMESTAMP");
                        }
                    }
                    else
                    {
                        throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_INVALID_TIMESTAMP");
                    }

                    continue;
                }

                if (reader.TokenType is XmlTokenType.Text or XmlTokenType.CData && activeText is not null)
                {
                    activeText.Append(reader.GetString());
                }
                else if (reader.TokenType == XmlTokenType.EndElement)
                {
                    if (depth == 2 && activeText is not null)
                    {
                        if (activeKind == 1) createdText = activeText.ToString().Trim();
                        else if (activeKind == 2) expiresText = activeText.ToString().Trim();
                        activeText = null;
                        activeKind = 0;
                    }
                    if (depth > 0)
                    {
                        depth--;
                        nsResolver.PopScope();
                    }
                }

                more = reader.Read();
            }

            if (createdCount != 1 || expiresCount != 1 || string.IsNullOrEmpty(createdText) || string.IsNullOrEmpty(expiresText))
                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_INVALID_TIMESTAMP");

            if (!TryParseStrictUtcTimestamp(createdText, out DateTimeOffset createdUtc) ||
                !TryParseStrictUtcTimestamp(expiresText, out DateTimeOffset expiresUtc))
            {
                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_INVALID_TIMESTAMP");
            }

            if (expiresUtc < createdUtc || (expiresUtc - createdUtc) > maxLifetime)
                throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_WSSEC_INVALID_TIMESTAMP_WINDOW");
            if (createdUtc > AddSkewClamped(nowUtc, clockSkew))
                throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_WSSEC_TIMESTAMP_FUTURE");
            if (nowUtc >= AddSkewClamped(expiresUtc, clockSkew))
                throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_WSSEC_TIMESTAMP_EXPIRED");

            return (createdUtc, expiresUtc);
        }
        catch (XmlSecurityException) { throw; }
        catch (NotSupportedException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML", ex); }
        catch (XmlProcessingException ex) { throw SecurityFailures.FromProcessingException(ex); }
        catch (FormatException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML", ex); }
        finally
        {
            CryptographicOperations.ZeroMemory(tsBytes);
        }
    }

    internal static bool TryParseStrictUtcTimestamp(string text, out DateTimeOffset valueUtc)
    {
        // Require explicit timezone indicator ('Z' or +/-HH:MM) per WS-Security 1.1.1 §10.
        bool hasZone = (text.Length > 0 && text[^1] is 'Z' or 'z') ||
            (text.Length >= 6 && (text[^6] is '+' or '-') && text[^3] == ':');
        if (!hasZone)
        {
            valueUtc = default;
            return false;
        }

        try
        {
            valueUtc = XmlConvert.ToDateTimeOffset(text).ToUniversalTime();
            return true;
        }
        catch (FormatException)
        {
            valueUtc = default;
            return false;
        }
    }

    internal static string ReadVerifiedLeafElementText(VerifiedXmlSelection selection, XmlSecurityLimits limits, string errorCode)
    {
        byte[] bytes = selection.ToUtf8Bytes();
        try
        {
            var reader = new Utf8XmlReader(bytes, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
            {
                MaxDepth = 4,
                MaxAttributes = Math.Min(limits.MaxAttributesPerElement, 32),
                MaxNamespaceDeclarations = Math.Min(limits.MaxNamespaceBindings, 32),
                SkipComments = true,
                SkipProcessingInstructions = true,
                SkipWhitespace = false,
            }));

            int depth = 0;
            var sb = new StringBuilder(128);
            bool more = reader.Read();
            while (more)
            {
                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    if (++depth > 1)
                        throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, errorCode);
                    while ((more = reader.Read()) && reader.TokenType == XmlTokenType.Attribute) { }
                    continue;
                }
                if (reader.TokenType is XmlTokenType.Text or XmlTokenType.CData or XmlTokenType.Whitespace)
                {
                    sb.Append(reader.GetString());
                }
                else if (reader.TokenType == XmlTokenType.EndElement)
                {
                    depth--;
                }
                more = reader.Read();
            }

            string value = sb.ToString().Trim();
            if (value.Length == 0)
                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, errorCode);
            return value;
        }
        catch (XmlSecurityException) { throw; }
        catch (NotSupportedException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML", ex); }
        catch (XmlProcessingException ex) { throw SecurityFailures.FromProcessingException(ex); }
        catch (FormatException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML", ex); }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    internal static StxXmlDocument LoadBoundedDomDocument(ReadOnlySpan<byte> utf8Xml, XmlSecurityLimits limits)
    {
        try
        {
            return StxXmlDocument.Parse(
                utf8Xml,
                new Utf8XmlReaderOptions
                {
                    MaxDepth = limits.MaxDepth,
                    MaxAttributes = limits.MaxAttributesPerElement,
                    MaxNamespaceDeclarations = limits.MaxNamespaceBindings,
                    SkipComments = false,
                    SkipProcessingInstructions = false,
                    SkipWhitespace = false,
                },
                limits.MaxInputBytes);
        }
        catch (XmlSecurityException) { throw; }
        catch (XmlProcessingException ex) { throw SecurityFailures.FromProcessingException(ex); }
        catch (NotSupportedException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML", ex); }
        catch (FormatException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML", ex); }
        catch (InvalidOperationException ex)
        {
            if (utf8Xml.Length > limits.MaxInputBytes)
                throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_INPUT_BYTES", ex);
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML", ex);
        }
    }

    internal static byte[] SerializeElementWithInScopeNamespaces(XmlElementView element, XmlSecurityLimits limits)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        int maxAttributes = (int)Math.Min((long)limits.MaxAttributesPerElement + limits.MaxNamespaceBindings, 4096);
        long maxDocumentBytes = Math.Max(limits.MaxInputBytes, limits.MaxExpandedCanonicalBytes);
        using (var writer = new Utf8XmlWriter(
            buffer,
            maxDepth: limits.MaxDepth,
            maxNameLength: 1024,
            maxAttributes: maxAttributes,
            maxDocumentBytes: maxDocumentBytes,
            namespaceMode: true,
            lexicalMode: true))
        {
            element.WriteTo(writer);
            writer.Complete();
        }
        return buffer.WrittenSpan.ToArray();
    }

    internal static ReadOnlySpan<byte> DeclareUtf8Value(
        Utf8XmlNamespaceResolver nsResolver,
        scoped ReadOnlySpan<byte> declaredPrefix,
        ref Utf8XmlReader reader,
        scoped Span<byte> scratch)
    {
        ReadOnlySpan<byte> raw = reader.ValueSpan;
        if (!reader.ValueIsEscaped)
        {
            nsResolver.Declare(declaredPrefix, raw);
            nsResolver.GetBinding(nsResolver.BindingCount - 1, out _, out _, out ReadOnlySpan<byte> stored);
            return stored;
        }

        byte[]? rented = raw.Length > scratch.Length ? ArrayPool<byte>.Shared.Rent(raw.Length) : null;
        Span<byte> dest = rented is not null ? rented.AsSpan(0, raw.Length) : scratch;
        try
        {
            if (!Utf8XmlReader.TryUnescapeUtf8(raw, XmlTokenType.Attribute, dest, out int written))
                throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML");
            nsResolver.Declare(declaredPrefix, dest[..written]);
            nsResolver.GetBinding(nsResolver.BindingCount - 1, out _, out _, out ReadOnlySpan<byte> storedUri);
            return storedUri;
        }
        finally
        {
            if (rented is not null) ArrayPool<byte>.Shared.Return(rented, clearArray: true);
        }
    }
}
