using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Xml.Cryptography;
using System.Xml;

namespace System.Text.Xml.CoreWCF.Security;

public static partial class SoapAttachmentProcessor
{
    private static Dictionary<string, string?> VerifyMtomXopBindings(
        ReadOnlySpan<byte> verifiedBodyUtf8,
        IEnumerable<string> verifiedAttachmentCids,
        XmlSecurityLimits limits)
    {
        var expectedCids = new HashSet<string>(verifiedAttachmentCids, StringComparer.Ordinal);
        var docIdByCid = new Dictionary<string, string?>(expectedCids.Count, StringComparer.Ordinal);
        var seenDocIds = new HashSet<string>(StringComparer.Ordinal);
        var boundDocIds = new HashSet<string>(StringComparer.Ordinal);

        var reader = new Utf8XmlReader(verifiedBodyUtf8, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
        {
            MaxDepth = limits.MaxDepth,
            MaxAttributes = limits.MaxAttributesPerElement,
            MaxNamespaceDeclarations = limits.MaxNamespaceBindings,
            SkipComments = true,
            SkipProcessingInstructions = true,
            SkipWhitespace = true,
        }));

        var stack = new List<(string Local, string Ns, string? DocId, bool IsXopInclude)>(16);
        using var nsResolver = new Utf8XmlNamespaceResolver(limits.MaxNamespaceBindings);
        var rawAttrs = new List<(string Local, string Prefix, string Value)>(8);

        try
        {
            bool more = reader.Read();
            while (more)
            {
            if (reader.TokenType == XmlTokenType.StartElement)
            {
                if (stack.Count > 0 && stack[^1].IsXopInclude)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_ATT_INVALID_XOP_INCLUDE");

                int depth = stack.Count + 1;
                nsResolver.PushScope();
                string prefix = reader.GetPrefix();
                string local = reader.GetLocalName();
                rawAttrs.Clear();

                while ((more = reader.Read()) && reader.TokenType == XmlTokenType.Attribute)
                {
                    string ap = reader.GetPrefix();
                    string al = reader.GetLocalName();
                    string av = reader.GetString();
                    if (ap.Length == 0 && string.Equals(al, "xmlns", StringComparison.Ordinal))
                        SecurityFailures.DeclareNamespace(nsResolver, string.Empty, av, limits.MaxNamespaceBindings);
                    else if (string.Equals(ap, "xmlns", StringComparison.Ordinal))
                        SecurityFailures.DeclareNamespace(nsResolver, al, av, limits.MaxNamespaceBindings);
                    else
                        rawAttrs.Add((al, ap, av));
                }

                string ns = SecurityFailures.ResolveNamespace(nsResolver, prefix, isAttribute: false);
                string? curDocId = stack.Count > 0 ? stack[^1].DocId : null;
                bool isXop = false;

                if (string.Equals(local, "Document", StringComparison.Ordinal))
                {
                    string? idVal = GetUnqualifiedAttr(rawAttrs, "id");
                    if (!string.IsNullOrWhiteSpace(idVal))
                    {
                        if (!seenDocIds.Add(idVal))
                            throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_ATT_DUPLICATE_DOCUMENT_ID");
                        curDocId = idVal;
                    }
                }
                else if (string.Equals(local, "Include", StringComparison.Ordinal) &&
                    string.Equals(ns, XopNamespace, StringComparison.Ordinal))
                {
                    isXop = true;
                    string? href = GetUnqualifiedAttr(rawAttrs, "href");
                    if (href is null || !href.StartsWith("cid:", StringComparison.OrdinalIgnoreCase))
                        throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_ATT_INVALID_XOP_HREF");

                    string cid = NormalizeContentIdToken(href);
                    if (cid.Length == 0 || !expectedCids.Contains(cid))
                        throw SecurityFailures.Create(XmlSecurityFailureKind.TargetNotFound, "STX_ATT_MISSING_CONTENT_ID");
                    if (curDocId is not null && !boundDocIds.Add(curDocId))
                        throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_ATT_DUPLICATE_DOCUMENT_ID");
                    if (!docIdByCid.TryAdd(cid, curDocId))
                        throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_ATT_DUPLICATE_XOP_REFERENCE");
                }

                stack.Add((local, ns, curDocId, isXop));
                continue;
            }

            if (reader.TokenType is XmlTokenType.Text or XmlTokenType.CData && stack.Count > 0 && stack[^1].IsXopInclude)
            {
                if (!string.IsNullOrWhiteSpace(reader.GetString()))
                    throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_ATT_INVALID_XOP_INCLUDE");
            }
            else if (reader.TokenType == XmlTokenType.EndElement)
            {
                int depth = stack.Count;
                if (depth > 0)
                {
                    stack.RemoveAt(depth - 1);
                    nsResolver.PopScope();
                }
            }

            more = reader.Read();
            }
        }
        catch (XmlSecurityException) { throw; }
        catch (NotSupportedException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML", ex); }
        catch (XmlProcessingException ex) { throw SecurityFailures.FromProcessingException(ex); }
        catch (FormatException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML", ex); }

        if (docIdByCid.Count != expectedCids.Count)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_ATT_UNREFERENCED_PART");

        return docIdByCid;
    }

    private static (byte[] PreparedSoap, List<XmlTargetSelector> XmlTargets) PrepareSoap12ForAttachmentSigning(
        ReadOnlySpan<byte> soapUtf8,
        WsSecuritySoapProfile soapProfile,
        XmlSecurityLimits limits,
        DateTimeOffset nowUtc,
        TimeSpan timestampLifetime,
        CancellationToken cancellationToken)
    {
        var reader = new Utf8XmlReader(soapUtf8, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
        {
            MaxDepth = limits.MaxDepth,
            MaxAttributes = limits.MaxAttributesPerElement,
            SkipComments = false,
            SkipProcessingInstructions = false,
            SkipWhitespace = false,
        }));

        var stack = new List<(string Local, string Ns, int Start, int NameEnd, string RawQName, string? WsuId, int Slot)>(16);
        using var nsResolver = new Utf8XmlNamespaceResolver(limits.MaxNamespaceBindings);
        var rawAttrs = new List<(string Local, string Prefix, string Value)>(8);
        var envPrefixes = new HashSet<string>(StringComparer.Ordinal);

        string envPrefix = string.Empty;
        string? envWsuPrefix = null;
        int envNameEnd = -1;

        (int Start, int NameEnd, int End, bool SelfClosing, string QName, string? WsuId)? hdr = null;
        (int Start, int NameEnd, int End, bool SelfClosing, string QName, string? WsuId)? body = null;
        (int Start, int NameEnd, int End, bool SelfClosing, string QName, string? WsuId)? sec = null;
        (int Start, int NameEnd, int End, bool SelfClosing, string QName, string? WsuId)? act = null;
        (int Start, int NameEnd, int End, bool SelfClosing, string QName, string? WsuId)? to = null;
        (int Start, int NameEnd, int End, bool SelfClosing, string QName, string? WsuId)? mid = null;
        (int Start, int NameEnd, int End, bool SelfClosing, string QName, string? WsuId)? rel = null;

        try
        {
            bool more = reader.Read();
            while (more)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    int depth = stack.Count + 1;
                    nsResolver.PushScope();
                    int startOff = checked((int)reader.TokenStartIndex);
                    int nameEnd = startOff + 1 + reader.NameSpan.Length;
                string rawQName = Encoding.UTF8.GetString(reader.NameSpan);
                string prefix = reader.GetPrefix();
                string local = reader.GetLocalName();
                rawAttrs.Clear();

                while ((more = reader.Read()) && reader.TokenType == XmlTokenType.Attribute)
                {
                    string ap = reader.GetPrefix();
                    string al = reader.GetLocalName();
                    string av = reader.GetString();
                    if (ap.Length == 0 && string.Equals(al, "xmlns", StringComparison.Ordinal))
                        SecurityFailures.DeclareNamespace(nsResolver, string.Empty, av, limits.MaxNamespaceBindings);
                    else if (string.Equals(ap, "xmlns", StringComparison.Ordinal))
                    {
                        SecurityFailures.DeclareNamespace(nsResolver, al, av, limits.MaxNamespaceBindings);
                        if (depth == 1)
                        {
                            envPrefixes.Add(al);
                            if (string.Equals(av, WsSecuritySoapProtector.WsuNamespace, StringComparison.Ordinal) && envWsuPrefix is null)
                                envWsuPrefix = al;
                        }
                    }
                    else
                        rawAttrs.Add((al, ap, av));
                }

                string ns = SecurityFailures.ResolveNamespace(nsResolver, prefix, isAttribute: false);
                string? wsuId = null;
                for (int i = 0; i < rawAttrs.Count; i++)
                {
                    string aNs = SecurityFailures.ResolveNamespace(nsResolver, rawAttrs[i].Prefix, isAttribute: true);
                    if (string.Equals(aNs, WsSecuritySoapProtector.WsuNamespace, StringComparison.Ordinal) &&
                        string.Equals(rawAttrs[i].Local, "Id", StringComparison.Ordinal))
                    {
                        wsuId = rawAttrs[i].Value;
                    }
                }

                int slot = 0;
                if (depth == 1)
                {
                    if (!string.Equals(ns, WsSecuritySoapProtector.Soap12Namespace, StringComparison.Ordinal) ||
                        !string.Equals(local, "Envelope", StringComparison.Ordinal))
                    {
                        throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_NOT_SOAP12_ENVELOPE");
                    }
                    envPrefix = prefix;
                    envNameEnd = nameEnd;
                }
                else if (depth == 2 && string.Equals(ns, WsSecuritySoapProtector.Soap12Namespace, StringComparison.Ordinal))
                {
                    if (string.Equals(local, "Header", StringComparison.Ordinal))
                    {
                        if (body is not null)
                            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_INVALID_SOAP_STRUCTURE");
                        slot = 1;
                    }
                    else if (string.Equals(local, "Body", StringComparison.Ordinal)) slot = 2;
                }
                else if (depth == 3 && stack[^1].Slot == 1)
                {
                    if (string.Equals(ns, WsSecuritySoapProtector.WsseNamespace, StringComparison.Ordinal) && string.Equals(local, "Security", StringComparison.Ordinal)) slot = 3;
                    else if (string.Equals(ns, WsSecuritySoapProtector.WsaNamespace, StringComparison.Ordinal))
                    {
                        if (string.Equals(local, "Action", StringComparison.Ordinal)) slot = 4;
                        else if (string.Equals(local, "To", StringComparison.Ordinal)) slot = 5;
                        else if (string.Equals(local, "MessageID", StringComparison.Ordinal)) slot = 6;
                        else if (string.Equals(local, "RelatesTo", StringComparison.Ordinal)) slot = 7;
                    }
                }

                stack.Add((local, ns, startOff, nameEnd, rawQName, wsuId, slot));
                continue;
            }

            if (reader.TokenType == XmlTokenType.EndElement)
            {
                int depth = stack.Count;
                if (depth > 0)
                {
                    var f = stack[depth - 1];
                    stack.RemoveAt(depth - 1);
                    if (f.Slot != 0)
                    {
                        int endOff = checked((int)reader.BytesConsumed);
                        bool sc = endOff >= 2 && soapUtf8[endOff - 2] == (byte)'/' && soapUtf8[endOff - 1] == (byte)'>';
                        var val = (f.Start, f.NameEnd, endOff, sc, f.RawQName, f.WsuId);
                        switch (f.Slot)
                        {
                            case 1: hdr = val; break;
                            case 2: body = val; break;
                            case 3: sec = val; break;
                            case 4: act = val; break;
                            case 5: to = val; break;
                            case 6: mid = val; break;
                            case 7: rel = val; break;
                        }
                    }
                    nsResolver.PopScope();
                }
            }

            more = reader.Read();
            }
        }
        catch (XmlSecurityException) { throw; }
        catch (OperationCanceledException) { throw; }
        catch (NotSupportedException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML", ex); }
        catch (XmlProcessingException ex) { throw SecurityFailures.FromProcessingException(ex); }
        catch (FormatException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML", ex); }

        if (body is null)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_MISSING_OR_AMBIGUOUS_BODY");
        if (soapProfile.RequireActionHeader && act is null)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_MISSING_ACTION_HEADER");
        if (soapProfile.RequireToHeader && to is null)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_MISSING_TO_HEADER");
        if (soapProfile.RequireMessageIdHeader && mid is null)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_MISSING_MESSAGE_ID_HEADER");
        if (soapProfile.RequireRelatesToHeader && rel is null)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_MISSING_RELATES_TO_HEADER");

        string wsuPrefix = envWsuPrefix ?? ChooseUnusedPrefix("wsu", envPrefixes);
        string muAttr = envPrefix.Length > 0
            ? $" {envPrefix}:mustUnderstand=\"1\""
            : $" xmlns:s=\"{WsSecuritySoapProtector.Soap12Namespace}\" s:mustUnderstand=\"1\"";

        DateTimeOffset expiresUtc = nowUtc + timestampLifetime;
        string tsXml =
            $"<{wsuPrefix}:Timestamp {wsuPrefix}:Id=\"_stx_ts_{Guid.NewGuid():N}\">" +
            $"<{wsuPrefix}:Created>{nowUtc.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture)}</{wsuPrefix}:Created>" +
            $"<{wsuPrefix}:Expires>{expiresUtc.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture)}</{wsuPrefix}:Expires>" +
            $"</{wsuPrefix}:Timestamp>";

        var edits = new List<(int Start, int End, byte[] Replacement)>(8);
        if (envWsuPrefix is null)
            edits.Add((envNameEnd, envNameEnd, Encoding.UTF8.GetBytes($" xmlns:{wsuPrefix}=\"{WsSecuritySoapProtector.WsuNamespace}\"")));

        void EnsureId((int Start, int NameEnd, int End, bool SelfClosing, string QName, string? WsuId) slotInfo, string prefix)
        {
            if (string.IsNullOrEmpty(slotInfo.WsuId))
                edits.Add((slotInfo.NameEnd, slotInfo.NameEnd, Encoding.UTF8.GetBytes($" {wsuPrefix}:Id=\"{prefix}{Guid.NewGuid():N}\"")));
        }

        EnsureId(body.Value, "_stx_body_");
        var targets = new List<XmlTargetSelector>(6) { TimestampTargetSelector, BodyTargetSelector };
        if (act is not null) { EnsureId(act.Value, "_stx_act_"); targets.Add(ActionTargetSelector); }
        if (to is not null) { EnsureId(to.Value, "_stx_to_"); targets.Add(ToTargetSelector); }
        if (mid is not null) { EnsureId(mid.Value, "_stx_mid_"); targets.Add(MessageIdTargetSelector); }
        if (rel is not null && (soapProfile.RequireRelatesToHeader || soapProfile.SignRelatesToWhenPresent))
        {
            EnsureId(rel.Value, "_stx_rel_");
            targets.Add(RelatesToTargetSelector);
        }

        if (sec is { } existingSec)
        {
            if (existingSec.SelfClosing)
                edits.Add((existingSec.End - 2, existingSec.End, Encoding.UTF8.GetBytes($">{tsXml}</{existingSec.QName}>")));
            else
            {
                int closeStart = soapUtf8[..existingSec.End].LastIndexOf((byte)'<');
                edits.Add((closeStart, closeStart, Encoding.UTF8.GetBytes(tsXml)));
            }
        }
        else
        {
            string secXml = $"<wsse:Security xmlns:wsse=\"{WsSecuritySoapProtector.WsseNamespace}\"{muAttr}>{tsXml}</wsse:Security>";
            if (hdr is { } existingHdr)
            {
                if (existingHdr.SelfClosing)
                    edits.Add((existingHdr.End - 2, existingHdr.End, Encoding.UTF8.GetBytes($">{secXml}</{existingHdr.QName}>")));
                else
                {
                    int closeStart = soapUtf8[..existingHdr.End].LastIndexOf((byte)'<');
                    edits.Add((closeStart, closeStart, Encoding.UTF8.GetBytes(secXml)));
                }
            }
            else
            {
                string hdrXml = envPrefix.Length > 0
                    ? $"<{envPrefix}:Header>{secXml}</{envPrefix}:Header>"
                    : $"<Header xmlns=\"{WsSecuritySoapProtector.Soap12Namespace}\">{secXml}</Header>";
                edits.Add((body.Value.Start, body.Value.Start, Encoding.UTF8.GetBytes(hdrXml)));
            }
        }

        return (ApplyEdits(soapUtf8, edits), targets);
    }

    private static SoapHeaderSummary InspectSoapForAttachmentVerify(
        ReadOnlySpan<byte> soapUtf8,
        WsSecuritySoapProfile soapProfile,
        XmlSecurityLimits limits,
        CancellationToken cancellationToken)
    {
        var reader = new Utf8XmlReader(soapUtf8, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
        {
            MaxDepth = limits.MaxDepth,
            MaxAttributes = limits.MaxAttributesPerElement,
            SkipComments = false,
            SkipProcessingInstructions = false,
            SkipWhitespace = false,
        }));

        var stack = new List<(string Local, string Ns, int Start, int Slot)>(16);
        using var nsResolver = new Utf8XmlNamespaceResolver(limits.MaxNamespaceBindings);
        var rawAttrs = new List<(string Local, string Prefix, string Value)>(8);
        var seenWsuIds = new HashSet<string>(StringComparer.Ordinal);

        string? tsId = null, bodyId = null, actId = null, toId = null, midId = null, relId = null;
        int secStart = -1, secEnd = -1, headerCount = 0, bodyCount = 0, secCount = 0;
        int tsCount = 0, actCount = 0, toCount = 0, midCount = 0, relCount = 0;
        int bodyChildCount = 0, bodyEncDataCount = 0, totalEncDataCount = 0, totalEncKeyCount = 0;
        bool bodyHasNonWsText = false;
        string? bodyEncType = null;
        long workUnits = 0;
        long decodedChars = 0;

        try
        {
            bool more = reader.Read();
            while (more)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++workUnits > limits.MaxAggregateWorkUnits)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_WORK_UNITS");

                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    int depth = stack.Count + 1;
                    nsResolver.PushScope();
                    int startOff = checked((int)reader.TokenStartIndex);
                    string prefix = reader.GetPrefix();
                    string local = reader.GetLocalName();
                    rawAttrs.Clear();

                    while ((more = reader.Read()) && reader.TokenType == XmlTokenType.Attribute)
                    {
                        if (++workUnits > limits.MaxAggregateWorkUnits)
                            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_WORK_UNITS");

                        string ap = reader.GetPrefix();
                        string al = reader.GetLocalName();
                        string av = reader.GetString();
                        decodedChars += av.Length;
                        if (decodedChars > limits.MaxDecodedCharacters)
                            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_DECODED_CHARS");

                        if (ap.Length == 0 && string.Equals(al, "xmlns", StringComparison.Ordinal))
                        {
                            SecurityFailures.DeclareNamespace(nsResolver, string.Empty, av, limits.MaxNamespaceBindings);
                        }
                        else if (string.Equals(ap, "xmlns", StringComparison.Ordinal))
                        {
                            SecurityFailures.DeclareNamespace(nsResolver, al, av, limits.MaxNamespaceBindings);
                        }
                        else
                            rawAttrs.Add((al, ap, av));
                    }

                    string ns = SecurityFailures.ResolveNamespace(nsResolver, prefix, isAttribute: false);
                    string? wsuId = null;
                    string? mu = null;
                    string? soapRole = null;
                    string? typeAttr = null;
                    for (int i = 0; i < rawAttrs.Count; i++)
                    {
                        string aNs = SecurityFailures.ResolveNamespace(nsResolver, rawAttrs[i].Prefix, isAttribute: true);
                        if (string.Equals(aNs, WsSecuritySoapProtector.WsuNamespace, StringComparison.Ordinal) && string.Equals(rawAttrs[i].Local, "Id", StringComparison.Ordinal))
                        {
                            if (string.IsNullOrWhiteSpace(rawAttrs[i].Value) || !seenWsuIds.Add(rawAttrs[i].Value))
                                throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_WSSEC_DUPLICATE_WSU_ID");
                            if (seenWsuIds.Count > limits.MaxIdsInDocument)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_IDS");
                            wsuId = rawAttrs[i].Value;
                        }
                        else if (string.Equals(aNs, WsSecuritySoapProtector.Soap12Namespace, StringComparison.Ordinal))
                        {
                            if (string.Equals(rawAttrs[i].Local, "mustUnderstand", StringComparison.Ordinal)) mu = rawAttrs[i].Value;
                            else if (string.Equals(rawAttrs[i].Local, "role", StringComparison.Ordinal)) soapRole = rawAttrs[i].Value;
                        }
                        else if (aNs.Length == 0 && string.Equals(rawAttrs[i].Local, "Type", StringComparison.Ordinal))
                        {
                            typeAttr = rawAttrs[i].Value;
                        }
                    }

                    if (string.Equals(ns, XmlSecurityAlgorithmUris.XmlEncNamespace, StringComparison.Ordinal))
                    {
                        if (string.Equals(local, "EncryptedData", StringComparison.Ordinal)) totalEncDataCount++;
                        else if (string.Equals(local, "EncryptedKey", StringComparison.Ordinal)) totalEncKeyCount++;
                    }

                    int slot = 0;
                    if (depth == 1 && (!string.Equals(ns, WsSecuritySoapProtector.Soap12Namespace, StringComparison.Ordinal) || !string.Equals(local, "Envelope", StringComparison.Ordinal)))
                        throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_NOT_SOAP12_ENVELOPE");
                    else if (depth == 2 && string.Equals(ns, WsSecuritySoapProtector.Soap12Namespace, StringComparison.Ordinal))
                    {
                        if (string.Equals(local, "Header", StringComparison.Ordinal))
                        {
                            if (bodyCount > 0)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_INVALID_SOAP_STRUCTURE");
                            headerCount++;
                            slot = 1;
                        }
                        else if (string.Equals(local, "Body", StringComparison.Ordinal)) { bodyCount++; bodyId = wsuId; slot = 2; }
                    }
                    else if (depth == 3 && stack[^1].Slot == 2)
                    {
                        bodyChildCount++;
                        if (string.Equals(ns, XmlSecurityAlgorithmUris.XmlEncNamespace, StringComparison.Ordinal) && string.Equals(local, "EncryptedData", StringComparison.Ordinal))
                        {
                            bodyEncDataCount++;
                            bodyEncType = typeAttr;
                        }
                    }
                    else if (depth == 3 && stack[^1].Slot == 1)
                    {
                        if (string.Equals(ns, WsSecuritySoapProtector.WsseNamespace, StringComparison.Ordinal) && string.Equals(local, "Security", StringComparison.Ordinal))
                        {
                            secCount++;
                            if (secCount > 1)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_DUPLICATE_SECURITY_HEADER");
                            if (soapProfile.RequireMustUnderstand && !string.Equals(mu, "1", StringComparison.Ordinal) && !string.Equals(mu, "true", StringComparison.Ordinal))
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_MUST_UNDERSTAND_REQUIRED");
                            if (soapProfile.ExpectedSecurityHeaderRole is null)
                            {
                                if (soapRole is not null)
                                    throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_UNEXPECTED_SECURITY_ROLE");
                            }
                            else if (!string.Equals(soapRole, soapProfile.ExpectedSecurityHeaderRole, StringComparison.Ordinal))
                            {
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_UNEXPECTED_SECURITY_ROLE");
                            }
                            secStart = startOff;
                            slot = 3;
                        }
                        else if (string.Equals(ns, WsSecuritySoapProtector.WsaNamespace, StringComparison.Ordinal))
                        {
                            if (string.Equals(local, "Action", StringComparison.Ordinal))
                            {
                                if (++actCount > 1) throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_WSSEC_DUPLICATE_ACTION");
                                actId = wsuId;
                            }
                            else if (string.Equals(local, "To", StringComparison.Ordinal))
                            {
                                if (++toCount > 1) throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_WSSEC_DUPLICATE_TO");
                                toId = wsuId;
                            }
                            else if (string.Equals(local, "MessageID", StringComparison.Ordinal))
                            {
                                if (++midCount > 1) throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_WSSEC_DUPLICATE_MESSAGE_ID");
                                midId = wsuId;
                            }
                            else if (string.Equals(local, "RelatesTo", StringComparison.Ordinal))
                            {
                                if (++relCount > 1) throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_WSSEC_DUPLICATE_RELATES_TO");
                                relId = wsuId;
                            }
                        }
                    }
                    else if (depth == 4 && stack[^1].Slot == 3 &&
                        string.Equals(ns, WsSecuritySoapProtector.WsuNamespace, StringComparison.Ordinal) &&
                        string.Equals(local, "Timestamp", StringComparison.Ordinal))
                    {
                        if (++tsCount > 1) throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_DUPLICATE_TIMESTAMP");
                        tsId = wsuId;
                    }

                    stack.Add((local, ns, startOff, slot));
                    continue;
                }

                if (reader.TokenType is XmlTokenType.Text or XmlTokenType.CData && stack.Count == 2 && stack[^1].Slot == 2)
                {
                    if (!IsAllXmlWs(reader.ValueSpan))
                        bodyHasNonWsText = true;
                }
                else if (reader.TokenType == XmlTokenType.EndElement)
                {
                    int depth = stack.Count;
                    if (depth > 0)
                    {
                        if (stack[depth - 1].Slot == 3)
                            secEnd = checked((int)reader.BytesConsumed);
                        stack.RemoveAt(depth - 1);
                        nsResolver.PopScope();
                    }
                }

                more = reader.Read();
            }
        }
        catch (XmlSecurityException) { throw; }
        catch (OperationCanceledException) { throw; }
        catch (NotSupportedException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML", ex); }
        catch (XmlProcessingException ex) { throw SecurityFailures.FromProcessingException(ex); }
        catch (FormatException ex)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML", ex);
        }

        if (headerCount != 1 || bodyCount != 1 || secCount != 1 || tsCount != 1 || string.IsNullOrEmpty(tsId) || string.IsNullOrEmpty(bodyId))
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_INVALID_SOAP_STRUCTURE");
        if (soapProfile.RequireActionHeader && string.IsNullOrEmpty(actId))
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_MISSING_SIGNED_ACTION");
        if (soapProfile.RequireToHeader && string.IsNullOrEmpty(toId))
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_MISSING_SIGNED_TO");
        if (soapProfile.RequireMessageIdHeader && string.IsNullOrEmpty(midId))
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_MISSING_SIGNED_MESSAGE_ID");
        if ((soapProfile.RequireRelatesToHeader || (soapProfile.SignRelatesToWhenPresent && relCount > 0)) && string.IsNullOrEmpty(relId))
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_MISSING_SIGNED_RELATES_TO");

        return new SoapHeaderSummary(
            tsId, bodyId, actId, toId, midId, relId, secStart, secEnd,
            bodyChildCount, bodyEncDataCount, totalEncDataCount, totalEncKeyCount, bodyHasNonWsText, bodyEncType);
    }


    private static byte[] RemoveRange(ReadOnlySpan<byte> source, int start, int end)
    {
        byte[] res = new byte[source.Length - (end - start)];
        source[..start].CopyTo(res);
        source[end..].CopyTo(res.AsSpan(start));
        return res;
    }

    private static byte[] InsertRange(ReadOnlySpan<byte> source, int offset, ReadOnlySpan<byte> insertion)
    {
        byte[] res = new byte[source.Length + insertion.Length];
        source[..offset].CopyTo(res);
        insertion.CopyTo(res.AsSpan(offset));
        source[offset..].CopyTo(res.AsSpan(offset + insertion.Length));
        return res;
    }

    private static bool IsAllXmlWs(ReadOnlySpan<byte> span)
    {
        for (int i = 0; i < span.Length; i++)
            if (span[i] is not ((byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')) return false;
        return true;
    }


    private static byte[] SpliceIntoWsseSecurity(
        ReadOnlySpan<byte> signedSoapUtf8,
        ReadOnlySpan<byte> insertionUtf8,
        WsSecuritySoapProfile soapProfile,
        XmlSecurityLimits limits,
        CancellationToken cancellationToken)
    {
        SoapHeaderSummary summary = InspectSoapForAttachmentVerify(signedSoapUtf8, soapProfile, limits, cancellationToken);
        int closeStart = signedSoapUtf8[..summary.SecurityEnd].LastIndexOf((byte)'<');
        byte[] result = new byte[signedSoapUtf8.Length + insertionUtf8.Length];
        signedSoapUtf8[..closeStart].CopyTo(result);
        insertionUtf8.CopyTo(result.AsSpan(closeStart));
        signedSoapUtf8[closeStart..].CopyTo(result.AsSpan(closeStart + insertionUtf8.Length));
        return result;
    }

    private static byte[] RemoveRangesDescending(ReadOnlySpan<byte> source, List<AttachmentEncryptionDescriptor> descriptors)
    {
        var edits = new List<(int Start, int End, byte[] Replacement)>(descriptors.Count);
        for (int i = 0; i < descriptors.Count; i++)
            edits.Add((descriptors[i].StartOffset, descriptors[i].EndOffset, []));
        return ApplyEdits(source, edits);
    }

    private static byte[] ApplyEdits(ReadOnlySpan<byte> source, List<(int Start, int End, byte[] Replacement)> edits)
    {
        if (edits.Count == 0)
            return source.ToArray();
        edits.Sort(static (a, b) => a.Start.CompareTo(b.Start));
        int totalLen = source.Length;
        for (int i = 0; i < edits.Count; i++)
            totalLen += edits[i].Replacement.Length - (edits[i].End - edits[i].Start);

        byte[] output = new byte[totalLen];
        int srcPos = 0, dstPos = 0;
        for (int i = 0; i < edits.Count; i++)
        {
            var e = edits[i];
            int chunk = e.Start - srcPos;
            if (chunk > 0)
            {
                source.Slice(srcPos, chunk).CopyTo(output.AsSpan(dstPos));
                dstPos += chunk;
            }
            if (e.Replacement.Length > 0)
            {
                e.Replacement.CopyTo(output.AsSpan(dstPos));
                dstPos += e.Replacement.Length;
            }
            srcPos = e.End;
        }
        int tail = source.Length - srcPos;
        if (tail > 0)
            source.Slice(srcPos, tail).CopyTo(output.AsSpan(dstPos));
        return output;
    }


    private static (DateTimeOffset CreatedUtc, DateTimeOffset ExpiresUtc) ParseTimestampFromSelection(
        VerifiedXmlSelection selection,
        TimeSpan maxLifetime,
        TimeSpan clockSkew,
        DateTimeOffset nowUtc,
        XmlSecurityLimits limits)
    {
        byte[] bytes = selection.ToUtf8Bytes();
        try
        {
            var reader = new Utf8XmlReader(bytes, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
            {
                MaxDepth = Math.Min(limits.MaxDepth, 16),
                MaxAttributes = Math.Min(limits.MaxAttributesPerElement, 32),
                MaxNamespaceDeclarations = Math.Min(limits.MaxNamespaceBindings, 32),
                SkipComments = true,
                SkipProcessingInstructions = true,
                SkipWhitespace = true,
            }));

            var stack = new List<(string Local, string Ns)>(4);
            using var nsResolver = new Utf8XmlNamespaceResolver(limits.MaxNamespaceBindings);
            string? created = null, expires = null;
            int createdCount = 0, expiresCount = 0;
            int mode = 0;
            var sb = new StringBuilder(32);

            bool more = reader.Read();
            while (more)
            {
                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    int depth = stack.Count + 1;
                    nsResolver.PushScope();
                    string prefix = reader.GetPrefix();
                    string local = reader.GetLocalName();
                    while ((more = reader.Read()) && reader.TokenType == XmlTokenType.Attribute)
                    {
                        string ap = reader.GetPrefix();
                        string al = reader.GetLocalName();
                        string av = reader.GetString();
                        if (ap.Length == 0 && string.Equals(al, "xmlns", StringComparison.Ordinal))
                            SecurityFailures.DeclareNamespace(nsResolver, string.Empty, av, limits.MaxNamespaceBindings);
                        else if (string.Equals(ap, "xmlns", StringComparison.Ordinal))
                            SecurityFailures.DeclareNamespace(nsResolver, al, av, limits.MaxNamespaceBindings);
                    }

                    string ns = SecurityFailures.ResolveNamespace(nsResolver, prefix, isAttribute: false);
                    if (depth == 1)
                    {
                        if (!string.Equals(local, "Timestamp", StringComparison.Ordinal) ||
                            !string.Equals(ns, WsSecuritySoapProtector.WsuNamespace, StringComparison.Ordinal))
                        {
                            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_INVALID_TIMESTAMP");
                        }
                    }
                    else if (depth == 2 && string.Equals(ns, WsSecuritySoapProtector.WsuNamespace, StringComparison.Ordinal))
                    {
                        if (string.Equals(local, "Created", StringComparison.Ordinal))
                        {
                            if (++createdCount > 1) throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_INVALID_TIMESTAMP");
                            mode = 1;
                            sb.Clear();
                        }
                        else if (string.Equals(local, "Expires", StringComparison.Ordinal))
                        {
                            if (++expiresCount > 1) throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_INVALID_TIMESTAMP");
                            mode = 2;
                            sb.Clear();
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

                    stack.Add((local, ns));
                    continue;
                }

                if (mode != 0 && reader.TokenType is XmlTokenType.Text or XmlTokenType.CData)
                    sb.Append(reader.GetString());
                else if (reader.TokenType == XmlTokenType.EndElement)
                {
                    int depth = stack.Count;
                    if (depth == 2 && mode != 0)
                    {
                        if (mode == 1) created = sb.ToString().Trim();
                        else if (mode == 2) expires = sb.ToString().Trim();
                        mode = 0;
                    }
                    if (depth > 0)
                    {
                        stack.RemoveAt(depth - 1);
                        nsResolver.PopScope();
                    }
                }
                more = reader.Read();
            }

            if (createdCount != 1 || expiresCount != 1 || string.IsNullOrEmpty(created) || string.IsNullOrEmpty(expires))
                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_INVALID_TIMESTAMP");

            if (!TryParseStrictUtcTimestamp(created, out DateTimeOffset cUtc) ||
                !TryParseStrictUtcTimestamp(expires, out DateTimeOffset eUtc))
            {
                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_INVALID_TIMESTAMP");
            }

            DateTimeOffset maxNow = DateTimeOffset.MaxValue - nowUtc <= clockSkew ? DateTimeOffset.MaxValue : nowUtc + clockSkew;
            DateTimeOffset maxExp = DateTimeOffset.MaxValue - eUtc <= clockSkew ? DateTimeOffset.MaxValue : eUtc + clockSkew;

            if (eUtc < cUtc || (eUtc - cUtc) > maxLifetime)
                throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_WSSEC_INVALID_TIMESTAMP_WINDOW");
            if (cUtc > maxNow)
                throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_WSSEC_TIMESTAMP_FUTURE");
            if (nowUtc >= maxExp)
                throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_WSSEC_TIMESTAMP_EXPIRED");
            return (cUtc, eUtc);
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

    private static bool TryParseStrictUtcTimestamp(string text, out DateTimeOffset valueUtc)
    {
        bool hasZone = text.EndsWith('Z') || text.EndsWith('z') ||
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

    private static string ReadLeafText(VerifiedXmlSelection selection, XmlSecurityLimits limits, string code)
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
                    if (++depth > 1) throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, code);
                    while ((more = reader.Read()) && reader.TokenType == XmlTokenType.Attribute) { }
                    continue;
                }
                if (reader.TokenType is XmlTokenType.Text or XmlTokenType.CData or XmlTokenType.Whitespace)
                    sb.Append(reader.GetString());
                else if (reader.TokenType == XmlTokenType.EndElement)
                    depth--;
                more = reader.Read();
            }
            string v = sb.ToString().Trim();
            if (v.Length == 0) throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, code);
            return v;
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


    private static string? GetUnqualifiedAttr(List<(string Local, string Prefix, string Value)> attrs, string name)
    {
        for (int i = 0; i < attrs.Count; i++)
        {
            if (attrs[i].Prefix.Length == 0 && string.Equals(attrs[i].Local, name, StringComparison.Ordinal))
                return attrs[i].Value;
        }
        return null;
    }


    private static string ChooseUnusedPrefix(string preferred, HashSet<string> used)
    {
        if (!used.Contains(preferred)) return preferred;
        if (!used.Contains("stxwsu")) return "stxwsu";
        for (int i = 0; ; i++)
        {
            string c = "stxwsu" + i.ToString(CultureInfo.InvariantCulture);
            if (!used.Contains(c)) return c;
        }
    }


    private sealed record SoapHeaderSummary(
        string TimestampId,
        string BodyId,
        string? ActionId,
        string? ToId,
        string? MessageIdId,
        string? RelatesToId,
        int SecurityStart,
        int SecurityEnd,
        int BodyDirectChildCount,
        int BodyEncryptedDataCount,
        int TotalEncryptedDataCount,
        int TotalEncryptedKeyCount,
        bool BodyHasNonWhitespaceText,
        string? BodyEncryptedDataType);

}
