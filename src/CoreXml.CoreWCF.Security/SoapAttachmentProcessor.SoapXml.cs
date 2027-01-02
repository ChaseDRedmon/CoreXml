using System.Buffers;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using CoreXml.Cryptography;
using CoreXml.Internal;

namespace CoreXml.CoreWCF.Security;

public static partial class SoapAttachmentProcessor
{
    private static ReadOnlySpan<byte> Soap12NamespaceUtf8 => "http://www.w3.org/2003/05/soap-envelope"u8;
    private static ReadOnlySpan<byte> WsseNamespaceUtf8 => "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd"u8;
    private static ReadOnlySpan<byte> WsuNamespaceUtf8 => "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd"u8;
    private static ReadOnlySpan<byte> WsaNamespaceUtf8 => "http://www.w3.org/2005/08/addressing"u8;
    private static ReadOnlySpan<byte> XopNamespaceUtf8 => "http://www.w3.org/2004/08/xop/include"u8;
    private static ReadOnlySpan<byte> XmlEncNamespaceUtf8 => "http://www.w3.org/2001/04/xmlenc#"u8;

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct MtomStackFrame(string? DocId, bool IsXopInclude);
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct SoapVerifyStackFrame(int Start, int Slot);

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct SoapSignStackFrame(
        int Start,
        int NameEnd,
        string? RawQName,
        string? WsuId,
        int Slot);

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct SoapSignSlotInfo(
        int Start,
        int NameEnd,
        int End,
        bool SelfClosing,
        string? QName,
        string? WsuId);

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

        using var tag = new Utf8XmlStartTag(256, 8, zeroBuffersOnDispose: true);
        using var nsResolver = new Utf8XmlNamespaceResolver(limits.MaxNamespaceBindings);
        MtomStackFrame[] stack = ArrayPool<MtomStackFrame>.Shared.Rent(16);
        int stackDepth = 0;
        StackBuffer256<byte> textBufStorage = default;
        Span<byte> textBuf = textBufStorage.AsSpan();

        try
        {
            bool more = reader.Read();
            while (more)
            {
                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    if (stackDepth > 0 && stack[stackDepth - 1].IsXopInclude)
                        throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_ATT_INVALID_XOP_INCLUDE");

                    if (!tag.TryReadStartTag(ref reader, nsResolver, stageNamespaceDeclarations: false))
                        break;

                    ReadOnlySpan<byte> local = tag.ElementLocalNameUtf8;
                    ReadOnlySpan<byte> ns = tag.ElementNamespaceUriUtf8;
                    string? curDocId = stackDepth > 0 ? stack[stackDepth - 1].DocId : null;
                    bool isXop = false;

                    if (local.SequenceEqual("Document"u8))
                    {
                        if (tag.TryGetAttributeValue([], "id"u8, out ReadOnlySpan<byte> idUtf8) &&
                            !XmlWhitespace.IsAllXmlWhitespace(idUtf8))
                        {
                            string idVal = Encoding.UTF8.GetString(idUtf8);
                            if (!string.IsNullOrWhiteSpace(idVal))
                            {
                                if (!seenDocIds.Add(idVal))
                                    throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_ATT_DUPLICATE_DOCUMENT_ID");
                                curDocId = idVal;
                            }
                        }
                    }
                    else if (local.SequenceEqual("Include"u8) && ns.SequenceEqual(XopNamespaceUtf8))
                    {
                        isXop = true;
                        if (!tag.TryGetAttributeValue([], "href"u8, out ReadOnlySpan<byte> hrefUtf8))
                            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_ATT_INVALID_XOP_HREF");

                        string href = Encoding.UTF8.GetString(hrefUtf8);
                        if (!href.StartsWith("cid:", StringComparison.OrdinalIgnoreCase))
                            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_ATT_INVALID_XOP_HREF");

                        string cid = NormalizeContentIdToken(href);
                        if (cid.Length == 0 || !expectedCids.Contains(cid))
                            throw SecurityFailures.Create(XmlSecurityFailureKind.TargetNotFound, "CXML_ATT_MISSING_CONTENT_ID");
                        if (curDocId is not null && !boundDocIds.Add(curDocId))
                            throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_ATT_DUPLICATE_DOCUMENT_ID");
                        if (!docIdByCid.TryAdd(cid, curDocId))
                            throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_ATT_DUPLICATE_XOP_REFERENCE");
                    }

                    if (stackDepth == stack.Length)
                    {
                        MtomStackFrame[] grown = ArrayPool<MtomStackFrame>.Shared.Rent(stack.Length * 2);
                        stack.AsSpan(0, stackDepth).CopyTo(grown);
                        ArrayPool<MtomStackFrame>.Shared.Return(stack, clearArray: true);
                        stack = grown;
                    }
                    stack[stackDepth++] = new MtomStackFrame(curDocId, isXop);
                    continue;
                }

                if (reader.TokenType is XmlTokenType.Text or XmlTokenType.CData && stackDepth > 0 && stack[stackDepth - 1].IsXopInclude)
                {
                    if (!reader.HasValueSequence && !reader.ValueIsEscaped)
                    {
                        if (!XmlWhitespace.IsAllXmlWhitespace(reader.ValueSpan))
                            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_ATT_INVALID_XOP_INCLUDE");
                    }
                    else
                    {
                        int copied = WsSecurityXmlHelpers.CopyReaderValueUtf8(in reader, textBuf);
                        if (copied >= 0)
                        {
                            if (!XmlWhitespace.IsAllXmlWhitespace(textBuf[..copied]))
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_ATT_INVALID_XOP_INCLUDE");
                        }
                        else if (!string.IsNullOrWhiteSpace(reader.GetString()))
                        {
                            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_ATT_INVALID_XOP_INCLUDE");
                        }
                    }
                }
                else if (reader.TokenType == XmlTokenType.EndElement && stackDepth > 0)
                {
                    stackDepth--;
                    nsResolver.PopScope();
                }

                more = reader.Read();
            }
        }
        catch (XmlSecurityException) { throw; }
        catch (NotSupportedException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex); }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded && nsResolver.BindingCount >= limits.MaxNamespaceBindings)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_NAMESPACES", ex);
        }
        catch (XmlProcessingException ex) { throw SecurityFailures.FromProcessingException(ex); }
        catch (FormatException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex); }
        finally
        {
            ArrayPool<MtomStackFrame>.Shared.Return(stack, clearArray: true);
        }

        if (docIdByCid.Count != expectedCids.Count)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_ATT_UNREFERENCED_PART");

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

        using var tag = new Utf8XmlStartTag(512, 16, zeroBuffersOnDispose: true);
        using var nsResolver = new Utf8XmlNamespaceResolver(limits.MaxNamespaceBindings);
        SoapSignStackFrame[] stack = ArrayPool<SoapSignStackFrame>.Shared.Rent(16);
        int stackDepth = 0;
        HashSet<string>? envPrefixes = null;

        string envPrefix = string.Empty;
        string? envWsuPrefix = null;
        int envNameEnd = -1;

        SoapSignSlotInfo? hdr = null;
        SoapSignSlotInfo? body = null;
        SoapSignSlotInfo? sec = null;
        SoapSignSlotInfo? act = null;
        SoapSignSlotInfo? to = null;
        SoapSignSlotInfo? mid = null;
        SoapSignSlotInfo? rel = null;

        try
        {
            bool more = reader.Read();
            while (more)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    if (!tag.TryReadStartTag(ref reader, nsResolver, stageNamespaceDeclarations: true))
                        break;

                    int depth = stackDepth + 1;
                    int startOff = checked((int)tag.ElementTokenStartIndex);
                    ReadOnlySpan<byte> elemName = tag.ElementNameUtf8;
                    int nameEnd = startOff + 1 + elemName.Length;
                    ReadOnlySpan<byte> prefix = tag.ElementPrefixUtf8;
                    ReadOnlySpan<byte> local = tag.ElementLocalNameUtf8;
                    ReadOnlySpan<byte> ns = tag.ElementNamespaceUriUtf8;

                    if (depth == 1)
                    {
                        for (int i = 0; i < tag.AttributeCount; i++)
                        {
                            if (tag.GetAttributeIsNamespaceDeclaration(i) && !tag.GetAttributePrefixUtf8(i).IsEmpty)
                            {
                                string pStr = Encoding.UTF8.GetString(tag.GetAttributeLocalNameUtf8(i));
                                (envPrefixes ??= [with(StringComparer.Ordinal)]).Add(pStr);
                                if (envWsuPrefix is null && tag.GetAttributeValueUtf8(i).SequenceEqual(WsuNamespaceUtf8))
                                    envWsuPrefix = pStr;
                            }
                        }

                        if (!ns.SequenceEqual(Soap12NamespaceUtf8) || !local.SequenceEqual("Envelope"u8))
                            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_NOT_SOAP12_ENVELOPE");

                        envPrefix = prefix.IsEmpty ? string.Empty : Encoding.UTF8.GetString(prefix);
                        envNameEnd = nameEnd;
                    }

                    string? wsuId = null;
                    if (depth is 2 or 3 &&
                        tag.TryGetAttributeValue(WsuNamespaceUtf8, "Id"u8, out ReadOnlySpan<byte> wsuIdUtf8))
                    {
                        wsuId = Encoding.UTF8.GetString(wsuIdUtf8);
                    }

                    int slot = 0;
                    if (depth == 2 && ns.SequenceEqual(Soap12NamespaceUtf8))
                    {
                        if (local.SequenceEqual("Header"u8))
                        {
                            if (body is not null)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_INVALID_SOAP_STRUCTURE");
                            slot = 1;
                        }
                        else if (local.SequenceEqual("Body"u8))
                        {
                            slot = 2;
                        }
                    }
                    else if (depth == 3 && stackDepth > 0 && stack[stackDepth - 1].Slot == 1)
                    {
                        if (ns.SequenceEqual(WsseNamespaceUtf8) && local.SequenceEqual("Security"u8)) slot = 3;
                        else if (ns.SequenceEqual(WsaNamespaceUtf8))
                        {
                            if (local.SequenceEqual("Action"u8)) slot = 4;
                            else if (local.SequenceEqual("To"u8)) slot = 5;
                            else if (local.SequenceEqual("MessageID"u8)) slot = 6;
                            else if (local.SequenceEqual("RelatesTo"u8)) slot = 7;
                        }
                    }

                    string? rawQName = slot is 1 or 3 ? Encoding.UTF8.GetString(elemName) : null;
                    if (stackDepth == stack.Length)
                    {
                        SoapSignStackFrame[] grown = ArrayPool<SoapSignStackFrame>.Shared.Rent(stack.Length * 2);
                        stack.AsSpan(0, stackDepth).CopyTo(grown);
                        ArrayPool<SoapSignStackFrame>.Shared.Return(stack, clearArray: true);
                        stack = grown;
                    }
                    stack[stackDepth++] = new SoapSignStackFrame(startOff, nameEnd, rawQName, wsuId, slot);
                    continue;
                }

                if (reader.TokenType == XmlTokenType.EndElement && stackDepth > 0)
                {
                    SoapSignStackFrame f = stack[--stackDepth];
                    if (f.Slot != 0)
                    {
                        int endOff = checked((int)reader.BytesConsumed);
                        bool sc = endOff >= 2 && soapUtf8[endOff - 2] == (byte)'/' && soapUtf8[endOff - 1] == (byte)'>';
                        var val = new SoapSignSlotInfo(f.Start, f.NameEnd, endOff, sc, f.RawQName, f.WsuId);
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

                more = reader.Read();
            }
        }
        catch (XmlSecurityException) { throw; }
        catch (OperationCanceledException) { throw; }
        catch (NotSupportedException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex); }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded && nsResolver.BindingCount >= limits.MaxNamespaceBindings)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_NAMESPACES", ex);
        }
        catch (XmlProcessingException ex) { throw SecurityFailures.FromProcessingException(ex); }
        catch (FormatException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex); }
        finally
        {
            ArrayPool<SoapSignStackFrame>.Shared.Return(stack, clearArray: true);
        }

        if (body is null)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_MISSING_OR_AMBIGUOUS_BODY");
        if (soapProfile.RequireActionHeader && act is null)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_MISSING_ACTION_HEADER");
        if (soapProfile.RequireToHeader && to is null)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_MISSING_TO_HEADER");
        if (soapProfile.RequireMessageIdHeader && mid is null)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_MISSING_MESSAGE_ID_HEADER");
        if (soapProfile.RequireRelatesToHeader && rel is null)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_MISSING_RELATES_TO_HEADER");

        string wsuPrefix = envWsuPrefix ?? ChooseUnusedPrefix("wsu", envPrefixes);
        DateTimeOffset expiresUtc = nowUtc + timestampLifetime;

        using var arena = new XmlPooledBufferWriter(512, zeroBuffersOnDispose: true);
        using var fragmentScratch = new XmlPooledBufferWriter(256, zeroBuffersOnDispose: true);
        StackBuffer8<WsSecurityXmlHelpers.ByteEdit> editsStorage = default;
        Span<WsSecurityXmlHelpers.ByteEdit> edits = editsStorage.AsSpan();
        int editCount = 0;

        if (envWsuPrefix is null)
        {
            int off = arena.WrittenCount;
            arena.Write(" xmlns:"u8);
            WriteAsciiOrUtf8(arena, wsuPrefix);
            arena.Write("=\""u8);
            arena.Write(WsuNamespaceUtf8);
            arena.Write("\""u8);
            edits[editCount++] = new WsSecurityXmlHelpers.ByteEdit(envNameEnd, envNameEnd, off, arena.WrittenCount - off);
        }

        EnsureId(arena, edits, ref editCount, wsuPrefix, body.Value, "_stx_body_"u8);
        var targets = new List<XmlTargetSelector>(6) { TimestampTargetSelector, BodyTargetSelector };
        if (act is not null) { EnsureId(arena, edits, ref editCount, wsuPrefix, act.Value, "_stx_act_"u8); targets.Add(ActionTargetSelector); }
        if (to is not null) { EnsureId(arena, edits, ref editCount, wsuPrefix, to.Value, "_stx_to_"u8); targets.Add(ToTargetSelector); }
        if (mid is not null) { EnsureId(arena, edits, ref editCount, wsuPrefix, mid.Value, "_stx_mid_"u8); targets.Add(MessageIdTargetSelector); }
        if (rel is not null && (soapProfile.RequireRelatesToHeader || soapProfile.SignRelatesToWhenPresent))
        {
            EnsureId(arena, edits, ref editCount, wsuPrefix, rel.Value, "_stx_rel_"u8);
            targets.Add(RelatesToTargetSelector);
        }

        WriteAttachmentTimestampFragmentUtf8(fragmentScratch, wsuPrefix, nowUtc, expiresUtc);
        ReadOnlySpan<byte> tsUtf8 = fragmentScratch.WrittenSpan;

        if (sec is { } existingSec)
        {
            if (existingSec.SelfClosing)
            {
                int off = arena.WrittenCount;
                arena.Write(">"u8);
                arena.Write(tsUtf8);
                arena.Write("</"u8);
                WriteAsciiOrUtf8(arena, existingSec.QName!);
                arena.Write(">"u8);
                edits[editCount++] = new WsSecurityXmlHelpers.ByteEdit(existingSec.End - 2, existingSec.End, off, arena.WrittenCount - off);
            }
            else
            {
                int closeStart = soapUtf8[..existingSec.End].LastIndexOf((byte)'<');
                int off = arena.WrittenCount;
                arena.Write(tsUtf8);
                edits[editCount++] = new WsSecurityXmlHelpers.ByteEdit(closeStart, closeStart, off, arena.WrittenCount - off);
            }
        }
        else
        {
            using var secScratch = new XmlPooledBufferWriter(tsUtf8.Length + 256, zeroBuffersOnDispose: true);
            WriteAttachmentSecurityFragmentUtf8(secScratch, envPrefix, wsuPrefix, tsUtf8);
            ReadOnlySpan<byte> secUtf8 = secScratch.WrittenSpan;

            if (hdr is { } existingHdr)
            {
                if (existingHdr.SelfClosing)
                {
                    int off = arena.WrittenCount;
                    arena.Write(">"u8);
                    arena.Write(secUtf8);
                    arena.Write("</"u8);
                    WriteAsciiOrUtf8(arena, existingHdr.QName!);
                    arena.Write(">"u8);
                    edits[editCount++] = new WsSecurityXmlHelpers.ByteEdit(existingHdr.End - 2, existingHdr.End, off, arena.WrittenCount - off);
                }
                else
                {
                    int closeStart = soapUtf8[..existingHdr.End].LastIndexOf((byte)'<');
                    int off = arena.WrittenCount;
                    arena.Write(secUtf8);
                    edits[editCount++] = new WsSecurityXmlHelpers.ByteEdit(closeStart, closeStart, off, arena.WrittenCount - off);
                }
            }
            else
            {
                int off = arena.WrittenCount;
                WriteAttachmentHeaderFragmentUtf8(arena, envPrefix, wsuPrefix, secUtf8);
                edits[editCount++] = new WsSecurityXmlHelpers.ByteEdit(body.Value.Start, body.Value.Start, off, arena.WrittenCount - off);
            }
        }

        return (WsSecurityXmlHelpers.ApplyByteEdits(soapUtf8, edits[..editCount], arena.WrittenSpan), targets);
    }

    private static SoapHeaderSummary InspectSoapForAttachmentVerify(
        ReadOnlySpan<byte> soapUtf8,
        WsSecuritySoapProfile soapProfile,
        XmlSecurityLimits limits,
        bool enforceMustUnderstand,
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

        using var tag = new Utf8XmlStartTag(512, 16, zeroBuffersOnDispose: true);
        using var nsResolver = new Utf8XmlNamespaceResolver(limits.MaxNamespaceBindings);
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        int stackDepth = 0;
        string? tsId = null, bodyId = null, actId = null, toId = null, midId = null, relId = null;
        int secStart = -1, secEnd = -1, headerCount = 0, bodyCount = 0, secCount = 0;
        int tsCount = 0, actCount = 0, toCount = 0, midCount = 0, relCount = 0;
        int bodyChildCount = 0, bodyEncDataCount = 0, totalEncDataCount = 0, totalEncKeyCount = 0;
        bool bodyHasNonWsText = false;
        string? bodyEncType = null;
        long workUnits = 0;
        long decodedChars = 0;
        SoapVerifyStackFrame[] stack = ArrayPool<SoapVerifyStackFrame>.Shared.Rent(16);
        try
        {
            bool more = reader.Read();
            while (more)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++workUnits > limits.MaxAggregateWorkUnits)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_WORK_UNITS");

                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    if (!tag.TryReadStartTag(ref reader, nsResolver, stageNamespaceDeclarations: true))
                        break;

                    int depth = stackDepth + 1;
                    int attrCount = tag.AttributeCount;
                    workUnits += attrCount;
                    if (workUnits > limits.MaxAggregateWorkUnits)
                        throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_WORK_UNITS");

                    int startOff = checked((int)tag.ElementTokenStartIndex);
                    ReadOnlySpan<byte> local = tag.ElementLocalNameUtf8;
                    ReadOnlySpan<byte> ns = tag.ElementNamespaceUriUtf8;

                    string? wsuId = null;
                    bool hasMustUnderstand = false;
                    bool muOk = false;
                    bool muMandatory = false;
                    bool muInvalidValue = false;
                    bool hasRole = false;
                    ReadOnlySpan<byte> soapRoleUtf8 = default;
                    string? typeAttr = null;

                    for (int i = 0; i < attrCount; i++)
                    {
                        ReadOnlySpan<byte> aVal = tag.GetAttributeValueUtf8(i);
                        decodedChars += XmlEncoding.CountUtf16Chars(aVal);
                        if (decodedChars > limits.MaxDecodedCharacters)
                            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_DECODED_CHARS");

                        if (tag.GetAttributeIsNamespaceDeclaration(i))
                            continue;

                        ReadOnlySpan<byte> aLocal = tag.GetAttributeLocalNameUtf8(i);
                        ReadOnlySpan<byte> aNs = tag.GetAttributeNamespaceUriUtf8(i);

                        if (aNs.SequenceEqual(WsuNamespaceUtf8) && aLocal.SequenceEqual("Id"u8))
                        {
                            string aValStr = Encoding.UTF8.GetString(aVal);
                            if (string.IsNullOrWhiteSpace(aValStr) || !XmlName.IsValidNCName(aVal) || !seenIds.Add(aValStr))
                                throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WSSEC_DUPLICATE_WSU_ID");
                            if (seenIds.Count > limits.MaxIdsInDocument)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_IDS");
                            wsuId = aValStr;
                        }
                        else if (aNs.IsEmpty && aLocal.SequenceEqual("ID"u8))
                        {
                            string aValStr = Encoding.UTF8.GetString(aVal);
                            if (string.IsNullOrWhiteSpace(aValStr) || !XmlName.IsValidNCName(aVal) || !seenIds.Add(aValStr))
                                throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WSSEC_DUPLICATE_SAML_ID");
                            if (seenIds.Count > limits.MaxIdsInDocument)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_IDS");
                        }
                        else if ((aNs.IsEmpty && aLocal.SequenceEqual("Id"u8)) ||
                                 (aNs.SequenceEqual("http://www.w3.org/XML/1998/namespace"u8) && aLocal.SequenceEqual("id"u8)))
                        {
                            string aValStr = Encoding.UTF8.GetString(aVal);
                            if (string.IsNullOrWhiteSpace(aValStr) || !XmlName.IsValidNCName(aVal) || !seenIds.Add(aValStr))
                                throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WSSEC_DUPLICATE_ID");
                            if (seenIds.Count > limits.MaxIdsInDocument)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_IDS");
                        }
                        else if (aNs.SequenceEqual(Soap12NamespaceUtf8))
                        {
                            if (aLocal.SequenceEqual("mustUnderstand"u8))
                            {
                                hasMustUnderstand = true;
                                muOk = aVal.SequenceEqual("1"u8) || aVal.SequenceEqual("true"u8);
                                ReadOnlySpan<byte> trimmedMu = XmlWhitespace.Trim(aVal);
                                muMandatory = trimmedMu.SequenceEqual("1"u8) || trimmedMu.SequenceEqual("true"u8);
                                muInvalidValue = !muMandatory && !trimmedMu.SequenceEqual("0"u8) && !trimmedMu.SequenceEqual("false"u8);
                            }
                            else if (aLocal.SequenceEqual("role"u8))
                            {
                                hasRole = true;
                                soapRoleUtf8 = aVal;
                            }
                        }
                        else if (aNs.IsEmpty && aLocal.SequenceEqual("Type"u8))
                        {
                            typeAttr = Encoding.UTF8.GetString(aVal);
                        }
                    }

                    if (ns.SequenceEqual(XmlEncNamespaceUtf8))
                    {
                        if (local.SequenceEqual("EncryptedData"u8)) totalEncDataCount++;
                        else if (local.SequenceEqual("EncryptedKey"u8)) totalEncKeyCount++;
                    }

                    int slot = 0;
                    if (depth == 1 && (!ns.SequenceEqual(Soap12NamespaceUtf8) || !local.SequenceEqual("Envelope"u8)))
                        throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_NOT_SOAP12_ENVELOPE");
                    if (depth == 2 && ns.SequenceEqual(Soap12NamespaceUtf8))
                    {
                        if (local.SequenceEqual("Header"u8))
                        {
                            if (bodyCount > 0)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_INVALID_SOAP_STRUCTURE");
                            headerCount++;
                            slot = 1;
                        }
                        else if (local.SequenceEqual("Body"u8)) { bodyCount++; bodyId = wsuId; slot = 2; }
                    }
                    else if (depth == 3 && stackDepth > 0 && stack[stackDepth - 1].Slot == 2)
                    {
                        bodyChildCount++;
                        if (ns.SequenceEqual(XmlEncNamespaceUtf8) && local.SequenceEqual("EncryptedData"u8))
                        {
                            bodyEncDataCount++;
                            bodyEncType = typeAttr;
                        }
                    }
                    else if (depth == 3 && stackDepth > 0 && stack[stackDepth - 1].Slot == 1)
                    {
                        bool isUnderstoodHeader = false;
                        if (ns.SequenceEqual(WsseNamespaceUtf8) && local.SequenceEqual("Security"u8))
                        {
                            isUnderstoodHeader = true;
                            secCount++;
                            if (secCount > 1)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_DUPLICATE_SECURITY_HEADER");
                            if (soapProfile.RequireMustUnderstand && !muOk)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_MUST_UNDERSTAND_REQUIRED");
                            if (soapProfile.ExpectedSecurityHeaderRole is null)
                            {
                                if (hasRole)
                                    throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_UNEXPECTED_SECURITY_ROLE");
                            }
                            else if (!hasRole || !string.Equals(Encoding.UTF8.GetString(soapRoleUtf8), soapProfile.ExpectedSecurityHeaderRole, StringComparison.Ordinal))
                            {
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_UNEXPECTED_SECURITY_ROLE");
                            }
                            secStart = startOff;
                            slot = 3;
                        }
                        else if (ns.SequenceEqual(WsaNamespaceUtf8))
                        {
                            if (local.SequenceEqual("Action"u8))
                            {
                                isUnderstoodHeader = true;
                                if (++actCount > 1) throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WSSEC_DUPLICATE_ACTION");
                                actId = wsuId;
                            }
                            else if (local.SequenceEqual("To"u8))
                            {
                                isUnderstoodHeader = true;
                                if (++toCount > 1) throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WSSEC_DUPLICATE_TO");
                                toId = wsuId;
                            }
                            else if (local.SequenceEqual("MessageID"u8))
                            {
                                isUnderstoodHeader = true;
                                if (++midCount > 1) throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WSSEC_DUPLICATE_MESSAGE_ID");
                                midId = wsuId;
                            }
                            else if (local.SequenceEqual("RelatesTo"u8))
                            {
                                isUnderstoodHeader = soapProfile.RequireRelatesToHeader || soapProfile.SignRelatesToWhenPresent;
                                if (++relCount > 1) throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_WSSEC_DUPLICATE_RELATES_TO");
                                relId = wsuId;
                            }
                        }

                        if (enforceMustUnderstand && hasMustUnderstand)
                        {
                            if (muInvalidValue)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_WSSEC_INVALID_MUST_UNDERSTAND");

                            if (muMandatory &&
                                !isUnderstoodHeader &&
                                WsSecuritySoapProtector.IsSoapHeaderTargetedAtThisNode(
                                    isSoap11: false,
                                    hasSoapRole: hasRole,
                                    soapRoleUtf8: soapRoleUtf8,
                                    expectedSecurityHeaderRole: soapProfile.ExpectedSecurityHeaderRole))
                            {
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, WsSecuritySoapProtector.UnrecognizedMustUnderstandFailureCode);
                            }
                        }
                    }
                    else if (depth == 4 && stackDepth > 0 && stack[stackDepth - 1].Slot == 3 &&
                        ns.SequenceEqual(WsuNamespaceUtf8) &&
                        local.SequenceEqual("Timestamp"u8))
                    {
                        if (++tsCount > 1) throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_DUPLICATE_TIMESTAMP");
                        tsId = wsuId;
                    }

                    if (stackDepth == stack.Length)
                    {
                        SoapVerifyStackFrame[] grown = ArrayPool<SoapVerifyStackFrame>.Shared.Rent(stack.Length * 2);
                        stack.AsSpan(0, stackDepth).CopyTo(grown);
                        ArrayPool<SoapVerifyStackFrame>.Shared.Return(stack, clearArray: true);
                        stack = grown;
                    }
                    stack[stackDepth++] = new SoapVerifyStackFrame(startOff, slot);
                    continue;
                }

                if (reader.TokenType is XmlTokenType.Text or XmlTokenType.CData && stackDepth == 2 && stack[1].Slot == 2)
                {
                    if (!IsAllXmlWs(reader.ValueSpan))
                        bodyHasNonWsText = true;
                }
                else if (reader.TokenType == XmlTokenType.EndElement && stackDepth > 0)
                {
                    if (stack[--stackDepth].Slot == 3)
                        secEnd = checked((int)reader.BytesConsumed);
                    nsResolver.PopScope();
                }

                more = reader.Read();
            }
        }
        catch (XmlSecurityException) { throw; }
        catch (OperationCanceledException) { throw; }
        catch (NotSupportedException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex); }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded && nsResolver.BindingCount >= limits.MaxNamespaceBindings)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_NAMESPACES", ex);
        }
        catch (XmlProcessingException ex) { throw SecurityFailures.FromProcessingException(ex); }
        catch (FormatException ex)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex);
        }
        finally
        {
            ArrayPool<SoapVerifyStackFrame>.Shared.Return(stack, clearArray: true);
        }

        if (headerCount != 1 || bodyCount != 1 || secCount != 1 || tsCount != 1 || string.IsNullOrEmpty(tsId) || string.IsNullOrEmpty(bodyId))
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_INVALID_SOAP_STRUCTURE");
        if ((soapProfile.RequireActionHeader || actCount > 0) && string.IsNullOrEmpty(actId))
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_MISSING_SIGNED_ACTION");
        if ((soapProfile.RequireToHeader || toCount > 0) && string.IsNullOrEmpty(toId))
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_MISSING_SIGNED_TO");
        if ((soapProfile.RequireMessageIdHeader || midCount > 0) && string.IsNullOrEmpty(midId))
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_MISSING_SIGNED_MESSAGE_ID");
        if ((soapProfile.RequireRelatesToHeader || (soapProfile.SignRelatesToWhenPresent && relCount > 0)) && string.IsNullOrEmpty(relId))
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_MISSING_SIGNED_RELATES_TO");

        return new SoapHeaderSummary(
            tsId, bodyId, actId, toId, midId, relId, secStart, secEnd,
            bodyChildCount, bodyEncDataCount, totalEncDataCount, totalEncKeyCount, bodyHasNonWsText, bodyEncType);
    }

    private static void WriteAttachmentTimestampFragmentUtf8(
        XmlPooledBufferWriter buffer,
        string wsuPrefix,
        DateTimeOffset nowUtc,
        DateTimeOffset expiresUtc)
    {
        StackBuffer64<byte> guidBufStorage = default;
        Span<byte> guidBuf = guidBufStorage.AsSpan(40);
        "_stx_ts_"u8.CopyTo(guidBuf);
        Guid.NewGuid().TryFormat(guidBuf[8..], out int guidLen, "N");
        ReadOnlySpan<byte> tsIdUtf8 = guidBuf[..(8 + guidLen)];
        StackBuffer32<byte> timeBufStorage = default;
        Span<byte> timeBuf = timeBufStorage.AsSpan();

        using var writer = new Utf8XmlWriter(
            buffer,
            new XmlWriterOptions
            {
                MaxDepth = 8,
                MaxNameLength = 256,
                MaxAttributes = 8,
                MaxDocumentBytes = 64 * 1024,
                NamespaceMode = true,
                FragmentMode = true,
            });
        writer.AddInheritedNamespace(wsuPrefix, WsSecuritySoapProtector.WsuNamespace);

        writer.StartElement(wsuPrefix + ":Timestamp");
        writer.AttributeUtf8(wsuPrefix + ":Id", tsIdUtf8);

        writer.StartElement(wsuPrefix + ":Created");
        nowUtc.ToUniversalTime().TryFormat(timeBuf, out int createdLen, "yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
        writer.TextUtf8(timeBuf[..createdLen]);
        writer.EndElement();

        writer.StartElement(wsuPrefix + ":Expires");
        expiresUtc.ToUniversalTime().TryFormat(timeBuf, out int expiresLen, "yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
        writer.TextUtf8(timeBuf[..expiresLen]);
        writer.EndElement();

        writer.EndElement();
        writer.Complete();
    }

    private static void WriteAttachmentSecurityFragmentUtf8(
        XmlPooledBufferWriter buffer,
        string envPrefix,
        string wsuPrefix,
        ReadOnlySpan<byte> tsUtf8)
    {
        using var writer = new Utf8XmlWriter(
            buffer,
            new XmlWriterOptions
            {
                MaxDepth = 8,
                MaxNameLength = 256,
                MaxAttributes = 16,
                MaxDocumentBytes = 64 * 1024,
                NamespaceMode = true,
                FragmentMode = true,
            });
        if (envPrefix.Length > 0)
            writer.AddInheritedNamespace(envPrefix, WsSecuritySoapProtector.Soap12Namespace);
        writer.AddInheritedNamespace(wsuPrefix, WsSecuritySoapProtector.WsuNamespace);

        writer.StartElement("wsse:Security");
        writer.Attribute("xmlns:wsse", WsSecuritySoapProtector.WsseNamespace);
        if (envPrefix.Length == 0)
            writer.Attribute("xmlns:s", WsSecuritySoapProtector.Soap12Namespace);
        string soapPrefix = envPrefix.Length > 0 ? envPrefix : "s";
        writer.Attribute(soapPrefix + ":mustUnderstand", "1");
        writer.WriteRawUtf8(tsUtf8);
        writer.EndElement();
        writer.Complete();
    }

    private static void WriteAttachmentHeaderFragmentUtf8(
        XmlPooledBufferWriter buffer,
        string envPrefix,
        string wsuPrefix,
        ReadOnlySpan<byte> secUtf8)
    {
        using var writer = new Utf8XmlWriter(
            buffer,
            new XmlWriterOptions
            {
                MaxDepth = 12,
                MaxNameLength = 256,
                MaxAttributes = 16,
                MaxDocumentBytes = 64 * 1024,
                NamespaceMode = true,
                FragmentMode = true,
            });
        if (envPrefix.Length > 0)
            writer.AddInheritedNamespace(envPrefix, WsSecuritySoapProtector.Soap12Namespace);
        writer.AddInheritedNamespace(wsuPrefix, WsSecuritySoapProtector.WsuNamespace);

        if (envPrefix.Length > 0)
        {
            writer.StartElement(envPrefix + ":Header");
        }
        else
        {
            writer.StartElement("Header");
            writer.Attribute("xmlns", WsSecuritySoapProtector.Soap12Namespace);
        }
        writer.WriteRawUtf8(secUtf8);
        writer.EndElement();
        writer.Complete();
    }

    private static void WriteAsciiOrUtf8(XmlPooledBufferWriter writer, string value)
    {
        if (value.Length == 0)
            return;
        int maxBytes = Encoding.UTF8.GetMaxByteCount(value.Length);
        int written = Encoding.UTF8.GetBytes(value, writer.GetSpan(maxBytes));
        writer.Advance(written);
    }

    private static bool IsAllXmlWs(ReadOnlySpan<byte> span) =>
        WsSecurityXmlHelpers.IsAllXmlWhitespace(span);

    private static byte[] SpliceIntoWsseSecurity(
        ReadOnlySpan<byte> signedSoapUtf8,
        ReadOnlySpan<byte> insertionUtf8,
        WsSecuritySoapProfile soapProfile,
        XmlSecurityLimits limits,
        CancellationToken cancellationToken)
    {
        SoapHeaderSummary summary = InspectSoapForAttachmentVerify(signedSoapUtf8, soapProfile, limits, enforceMustUnderstand: false, cancellationToken);
        int closeStart = signedSoapUtf8[..summary.SecurityEnd].LastIndexOf((byte)'<');
        return WsSecurityXmlHelpers.InsertBytesAt(signedSoapUtf8, closeStart, insertionUtf8);
    }

    private static byte[] RemoveRangesDescending(ReadOnlySpan<byte> source, List<AttachmentEncryptionDescriptor> descriptors)
    {
        if (descriptors.Count == 0)
            return source.ToArray();

        WsSecurityXmlHelpers.ByteEdit[]? rented = descriptors.Count > 16
            ? ArrayPool<WsSecurityXmlHelpers.ByteEdit>.Shared.Rent(descriptors.Count)
            : null;
        StackBuffer16<WsSecurityXmlHelpers.ByteEdit> editsStorage = default;
        Span<WsSecurityXmlHelpers.ByteEdit> edits = rented is not null
            ? rented.AsSpan(0, descriptors.Count)
            : editsStorage.AsSpan(descriptors.Count);
        try
        {
            for (int i = 0; i < descriptors.Count; i++)
                edits[i] = new WsSecurityXmlHelpers.ByteEdit(descriptors[i].StartOffset, descriptors[i].EndOffset, 0, 0);
            return WsSecurityXmlHelpers.ApplyByteEdits(source, edits, []);
        }
        finally
        {
            if (rented is not null)
                ArrayPool<WsSecurityXmlHelpers.ByteEdit>.Shared.Return(rented, clearArray: true);
        }
    }

    private static void EnsureId(
        XmlPooledBufferWriter arena,
        Span<WsSecurityXmlHelpers.ByteEdit> edits,
        ref int editCount,
        string wsuPrefix,
        SoapSignSlotInfo slotInfo,
        ReadOnlySpan<byte> prefixUtf8)
    {
        if (string.IsNullOrEmpty(slotInfo.WsuId))
        {
            int off = arena.WrittenCount;
            arena.Write(" "u8);
            WriteAsciiOrUtf8(arena, wsuPrefix);
            arena.Write(":Id=\""u8);
            arena.Write(prefixUtf8);
            Span<byte> guidBuf = arena.GetSpan(32);
            Guid.NewGuid().TryFormat(guidBuf, out int guidLen, "N");
            arena.Advance(guidLen);
            arena.Write("\""u8);
            edits[editCount++] = new WsSecurityXmlHelpers.ByteEdit(slotInfo.NameEnd, slotInfo.NameEnd, off, arena.WrittenCount - off);
        }
    }

    private static string ChooseUnusedPrefix(string preferred, HashSet<string>? used)
    {
        if (used is null || !used.Contains(preferred)) return preferred;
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
