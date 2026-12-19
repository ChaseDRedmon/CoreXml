using System.Buffers;
using System.Globalization;
using System.Text.Xml.Mtom;

namespace System.Text.Xml.As4;

/// <summary>
/// Strict UTF-8 serializer and parser for OASIS ebMS 3.0 Core <c>eb:Messaging</c> headers
/// (including <c>UserMessage</c> and <c>SignalMessage</c> with <c>Receipt</c>/<c>ebbp:NonRepudiationInformation</c>,
/// <c>PullRequest</c>, and <c>Error</c>). Uses <see cref="Utf8XmlReader"/> and <see cref="Utf8XmlWriter"/> exclusively.
/// </summary>
public static class EbMs3HeaderSerializer
{
    private const string ExcC14nNs = "http://www.w3.org/2001/10/xml-exc-c14n#";

    /// <summary>Serializes an <see cref="EbMs3Messaging"/> header block to UTF-8 bytes.</summary>
    public static byte[] SerializeToUtf8Bytes(
        EbMs3Messaging messaging,
        bool includeSoapMustUnderstand = true,
        bool includeWsuNamespace = false)
    {
        ArgumentNullException.ThrowIfNull(messaging);
        ValidateMessaging(messaging);

        var buffer = new ArrayBufferWriter<byte>(1024);
        var writerOptions = new XmlWriterOptions
        {
            NamespaceMode = true,
            MaxDepth = 32,
            MaxAttributes = 32,
            MaxNameLength = 256,
            MaxDocumentBytes = 4 * 1024 * 1024,
        };
        using (var writer = new Utf8XmlWriter(buffer, writerOptions))
        {
            WriteTo(writer, messaging, includeSoapMustUnderstand, includeWsuNamespace);
            writer.Complete();
        }
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>Writes an <see cref="EbMs3Messaging"/> header block into an existing <see cref="Utf8XmlWriter"/>.</summary>
    public static void WriteTo(
        Utf8XmlWriter writer,
        EbMs3Messaging messaging,
        bool includeSoapMustUnderstand = true,
        bool includeWsuNamespace = false)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(messaging);
        ValidateMessaging(messaging);

        writer.StartElement("eb:Messaging");
        writer.Attribute("xmlns:eb", As4Namespaces.EbMs3);
        if (includeSoapMustUnderstand)
        {
            writer.Attribute("xmlns:s", As4Namespaces.Soap12);
            writer.Attribute("s:mustUnderstand", "true");
        }
        if (includeWsuNamespace || !string.IsNullOrEmpty(messaging.WsuId))
        {
            writer.Attribute("xmlns:wsu", As4Namespaces.Wsu);
        }
        if (!string.IsNullOrEmpty(messaging.WsuId))
        {
            writer.Attribute("wsu:Id", messaging.WsuId);
        }

        if (messaging.UserMessage is not null)
        {
            WriteUserMessage(writer, messaging.UserMessage);
        }
        else if (messaging.SignalMessage is not null)
        {
            WriteSignalMessage(writer, messaging.SignalMessage);
        }

        writer.EndElement(); // eb:Messaging
    }

    /// <summary>
    /// Parses and strictly validates an <c>eb:Messaging</c> UTF-8 XML fragment.
    /// Rejects DTDs, comments inside identifier elements, duplicate cardinality-1 elements,
    /// duplicate <c>cid:</c> part references, invalid timestamps, and banned digest/transform URIs.
    /// </summary>
    public static EbMs3Messaging Parse(ReadOnlySpan<byte> utf8Xml, As4Limits? limits = null)
    {
        As4Limits effective = limits ?? As4Limits.Default;
        if (utf8Xml.IsEmpty)
            throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_EMPTY_HEADER");
        if (utf8Xml.Length > effective.MaxEnvelopeBytes)
            throw As4Exception.Create(As4FailureKind.LimitExceeded, "AS4_LIMIT_ENVELOPE_BYTES");

        var readerOptions = new Utf8XmlReaderOptions
        {
            MaxDepth = effective.MaxXmlDepth,
            MaxAttributes = effective.MaxXmlAttributes,
            SkipComments = false,
            SkipProcessingInstructions = false,
            SkipWhitespace = true,
        };

        using var nsResolver = new Utf8XmlNamespaceResolver();
        var parser = new HeaderParser(utf8Xml, readerOptions, nsResolver);
        return parser.ParseRoot();
    }

    private static void ValidateMessaging(EbMs3Messaging messaging)
    {
        bool hasUser = messaging.UserMessage is not null;
        bool hasSignal = messaging.SignalMessage is not null;
        if (hasUser == hasSignal)
            throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_MESSAGING_CARDINALITY");

        if (messaging.UserMessage is { PayloadInfo: { Count: > 0 } parts })
        {
            var seenCids = new Dictionary<string, bool>(StringComparer.Ordinal);
            for (int i = 0; i < parts.Count; i++)
            {
                string? href = parts[i].Href;
                if (href is not null && href.StartsWith("cid:", StringComparison.OrdinalIgnoreCase))
                {
                    if (!XmlXopCid.TryParseCidHref(href, out string? cid))
                        throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_INVALID_CID_HREF");
                    if (!seenCids.TryAdd(cid, true))
                        throw As4Exception.Create(As4FailureKind.DuplicateContentId, "AS4_DUPLICATE_PART_CID");
                }
            }
        }
    }

    private static void WriteUserMessage(Utf8XmlWriter writer, EbMs3UserMessage msg)
    {
        writer.StartElement("eb:UserMessage");
        if (!string.IsNullOrEmpty(msg.Mpc))
            writer.Attribute("mpc", msg.Mpc);

        WriteMessageInfo(writer, msg.MessageInfo);

        writer.StartElement("eb:PartyInfo");
        WriteParty(writer, "eb:From", msg.PartyInfo.From);
        WriteParty(writer, "eb:To", msg.PartyInfo.To);
        writer.EndElement();

        writer.StartElement("eb:CollaborationInfo");
        if (msg.CollaborationInfo.AgreementRef is not null)
        {
            writer.StartElement("eb:AgreementRef");
            if (!string.IsNullOrEmpty(msg.CollaborationInfo.AgreementRef.Type))
                writer.Attribute("type", msg.CollaborationInfo.AgreementRef.Type);
            if (!string.IsNullOrEmpty(msg.CollaborationInfo.AgreementRef.PMode))
                writer.Attribute("pmode", msg.CollaborationInfo.AgreementRef.PMode);
            writer.Text(msg.CollaborationInfo.AgreementRef.Value);
            writer.EndElement();
        }
        writer.StartElement("eb:Service");
        if (!string.IsNullOrEmpty(msg.CollaborationInfo.Service.Type))
            writer.Attribute("type", msg.CollaborationInfo.Service.Type);
        writer.Text(msg.CollaborationInfo.Service.Value);
        writer.EndElement();
        writer.StartElement("eb:Action");
        writer.Text(msg.CollaborationInfo.Action);
        writer.EndElement();
        writer.StartElement("eb:ConversationId");
        writer.Text(msg.CollaborationInfo.ConversationId);
        writer.EndElement();
        writer.EndElement(); // eb:CollaborationInfo

        if (msg.MessageProperties is { Count: > 0 })
        {
            writer.StartElement("eb:MessageProperties");
            WriteProperties(writer, msg.MessageProperties);
            writer.EndElement();
        }

        if (msg.PayloadInfo is { Count: > 0 })
        {
            writer.StartElement("eb:PayloadInfo");
            for (int i = 0; i < msg.PayloadInfo.Count; i++)
            {
                EbMs3PartInfo part = msg.PayloadInfo[i];
                writer.StartElement("eb:PartInfo");
                if (!string.IsNullOrEmpty(part.Href))
                    writer.Attribute("href", part.Href);
                if (part.PartProperties is { Count: > 0 })
                {
                    writer.StartElement("eb:PartProperties");
                    WriteProperties(writer, part.PartProperties);
                    writer.EndElement();
                }
                writer.EndElement();
            }
            writer.EndElement();
        }

        writer.EndElement(); // eb:UserMessage
    }

    private static void WriteSignalMessage(Utf8XmlWriter writer, EbMs3SignalMessage sig)
    {
        writer.StartElement("eb:SignalMessage");
        WriteMessageInfo(writer, sig.MessageInfo);

        if (sig.Receipt is not null)
        {
            writer.StartElement("eb:Receipt");
            writer.StartElement("ebbp:NonRepudiationInformation");
            writer.Attribute("xmlns:ebbp", As4Namespaces.EbbpSignals20);
            for (int i = 0; i < sig.Receipt.References.Count; i++)
            {
                EbMs3NonRepudiationReference nr = sig.Receipt.References[i];
                writer.StartElement("ebbp:MessagePartNRInformation");
                writer.StartElement("ds:Reference");
                writer.Attribute("xmlns:ds", As4Namespaces.XmlDsig);
                writer.Attribute("URI", nr.Uri);
                if (nr.TransformAlgorithms is { Count: > 0 })
                {
                    writer.StartElement("ds:Transforms");
                    for (int t = 0; t < nr.TransformAlgorithms.Count; t++)
                    {
                        string tAlg = nr.TransformAlgorithms[t];
                        writer.StartElement("ds:Transform");
                        writer.Attribute("Algorithm", tAlg);
                        if (!string.IsNullOrEmpty(nr.InclusiveNamespacesPrefixList) &&
                            string.Equals(tAlg, ExcC14nNs, StringComparison.Ordinal))
                        {
                            writer.StartElement("ec:InclusiveNamespaces");
                            writer.Attribute("xmlns:ec", ExcC14nNs);
                            writer.Attribute("PrefixList", nr.InclusiveNamespacesPrefixList);
                            writer.EndElement();
                        }
                        writer.EndElement();
                    }
                    writer.EndElement();
                }
                writer.StartElement("ds:DigestMethod");
                writer.Attribute("Algorithm", nr.DigestMethodAlgorithm);
                writer.EndElement();
                writer.StartElement("ds:DigestValue");
                writer.Text(nr.DigestValueBase64);
                writer.EndElement();
                writer.EndElement(); // ds:Reference
                writer.EndElement(); // ebbp:MessagePartNRInformation
            }
            writer.EndElement(); // ebbp:NonRepudiationInformation
            writer.EndElement(); // eb:Receipt
        }

        if (sig.PullRequest is not null)
        {
            writer.StartElement("eb:PullRequest");
            if (!string.IsNullOrEmpty(sig.PullRequest.Mpc))
                writer.Attribute("mpc", sig.PullRequest.Mpc);
            writer.EndElement();
        }

        if (sig.Errors is { Count: > 0 })
        {
            for (int i = 0; i < sig.Errors.Count; i++)
            {
                EbMs3Error err = sig.Errors[i];
                writer.StartElement("eb:Error");
                writer.Attribute("errorCode", err.ErrorCode);
                writer.Attribute("severity", err.Severity);
                if (!string.IsNullOrEmpty(err.RefToMessageInError))
                    writer.Attribute("refToMessageInError", err.RefToMessageInError);
                if (!string.IsNullOrEmpty(err.Category))
                    writer.Attribute("category", err.Category);
                if (!string.IsNullOrEmpty(err.Origin))
                    writer.Attribute("origin", err.Origin);
                if (!string.IsNullOrEmpty(err.ShortDescription))
                {
                    writer.StartElement("eb:ShortDescription");
                    writer.Text(err.ShortDescription);
                    writer.EndElement();
                }
                if (!string.IsNullOrEmpty(err.Description))
                {
                    writer.StartElement("eb:Description");
                    if (!string.IsNullOrEmpty(err.DescriptionLanguage))
                        writer.Attribute("xml:lang", err.DescriptionLanguage);
                    writer.Text(err.Description);
                    writer.EndElement();
                }
                writer.EndElement();
            }
        }

        writer.EndElement(); // eb:SignalMessage
    }

    private static void WriteMessageInfo(Utf8XmlWriter writer, EbMs3MessageInfo info)
    {
        writer.StartElement("eb:MessageInfo");
        writer.StartElement("eb:Timestamp");
        writer.Text(info.Timestamp.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture));
        writer.EndElement();
        writer.StartElement("eb:MessageId");
        writer.Text(info.MessageId);
        writer.EndElement();
        if (!string.IsNullOrEmpty(info.RefToMessageId))
        {
            writer.StartElement("eb:RefToMessageId");
            writer.Text(info.RefToMessageId);
            writer.EndElement();
        }
        writer.EndElement();
    }

    private static void WriteParty(Utf8XmlWriter writer, string elementName, EbMs3Party party)
    {
        writer.StartElement(elementName);
        for (int i = 0; i < party.PartyIds.Count; i++)
        {
            EbMs3PartyId pid = party.PartyIds[i];
            writer.StartElement("eb:PartyId");
            if (!string.IsNullOrEmpty(pid.Type))
                writer.Attribute("type", pid.Type);
            writer.Text(pid.Value);
            writer.EndElement();
        }
        writer.StartElement("eb:Role");
        writer.Text(party.Role);
        writer.EndElement();
        writer.EndElement();
    }

    private static void WriteProperties(Utf8XmlWriter writer, IReadOnlyList<EbMs3Property> properties)
    {
        for (int i = 0; i < properties.Count; i++)
        {
            EbMs3Property prop = properties[i];
            writer.StartElement("eb:Property");
            writer.Attribute("name", prop.Name);
            if (!string.IsNullOrEmpty(prop.Type))
                writer.Attribute("type", prop.Type);
            writer.Text(prop.Value);
            writer.EndElement();
        }
    }

    private ref struct HeaderParser
    {
        private readonly ReadOnlySpan<byte> _xml;
        private Utf8XmlReader _reader;
        private bool _hasToken;
        private readonly Utf8XmlNamespaceResolver _nsResolver;
        private readonly ArrayBufferWriter<byte> _prefixScratch;
        private readonly List<(int PrefixOffset, int PrefixLength, string Local, string Value)> _rawAttrs;

        public HeaderParser(ReadOnlySpan<byte> xml, Utf8XmlReaderOptions options, Utf8XmlNamespaceResolver nsResolver)
        {
            _xml = xml;
            _reader = new Utf8XmlReader(_xml, isFinalBlock: true, new Utf8XmlReaderState(options));
            _hasToken = false;
            _nsResolver = nsResolver;
            _prefixScratch = new ArrayBufferWriter<byte>(64);
            _rawAttrs = [];
        }

        public EbMs3Messaging ParseRoot()
        {
            try
            {
                Advance();
                while (_hasToken && _reader.TokenType is XmlTokenType.XmlDeclaration or XmlTokenType.Comment or XmlTokenType.ProcessingInstruction or XmlTokenType.Whitespace)
                {
                    Advance();
                }

                if (!_hasToken || _reader.TokenType != XmlTokenType.StartElement)
                    throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_EXPECTED_MESSAGING_ROOT");

                (string ns, string local, Dictionary<string, string> attrs) = ReadStartElementWithAttrs();
                if (!string.Equals(ns, As4Namespaces.EbMs3, StringComparison.Ordinal) ||
                    !string.Equals(local, "Messaging", StringComparison.Ordinal))
                {
                    throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_EXPECTED_MESSAGING_ROOT");
                }

                string? wsuId = GetAttr(attrs, As4Namespaces.Wsu, "Id");
                EbMs3UserMessage? userMessage = null;
                EbMs3SignalMessage? signalMessage = null;

                while (_hasToken && _reader.TokenType != XmlTokenType.EndElement)
                {
                    if (_reader.TokenType == XmlTokenType.Comment)
                    {
                        Advance();
                        continue;
                    }
                    if (_reader.TokenType != XmlTokenType.StartElement)
                    {
                        Advance();
                        continue;
                    }

                    (string childNs, string childLocal, Dictionary<string, string> childAttrs) = ReadStartElementWithAttrs();
                    if (string.Equals(childNs, As4Namespaces.EbMs3, StringComparison.Ordinal) &&
                        string.Equals(childLocal, "UserMessage", StringComparison.Ordinal))
                    {
                        if (userMessage is not null || signalMessage is not null)
                            throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_MESSAGE_UNIT");
                        userMessage = ParseUserMessage(childAttrs);
                    }
                    else if (string.Equals(childNs, As4Namespaces.EbMs3, StringComparison.Ordinal) &&
                             string.Equals(childLocal, "SignalMessage", StringComparison.Ordinal))
                    {
                        if (signalMessage is not null || userMessage is not null)
                            throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_MESSAGE_UNIT");
                        signalMessage = ParseSignalMessage();
                    }
                    else
                    {
                        throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_UNEXPECTED_MESSAGING_CHILD");
                    }
                }

                ExpectEndElement();

                if (userMessage is null && signalMessage is null)
                    throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_EMPTY_MESSAGING");

                return new EbMs3Messaging(userMessage, signalMessage, wsuId);
            }
            catch (As4Exception)
            {
                throw;
            }
            catch (XmlProcessingException ex)
            {
                throw As4Exception.Create(
                    ex.FailureKind is XmlProcessingFailureKind.MaxDepthExceeded or
                        XmlProcessingFailureKind.MaxAttributesExceeded or
                        XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded or
                        XmlProcessingFailureKind.MaxSizeExceeded
                        ? As4FailureKind.LimitExceeded
                        : As4FailureKind.InvalidMessage,
                    ex.FailureKind == XmlProcessingFailureKind.DtdProhibited ? "AS4_DTD_PROHIBITED" : "AS4_MALFORMED_XML",
                    ex);
            }
            catch (FormatException ex)
            {
                throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_MALFORMED_XML", ex);
            }
        }

        private EbMs3UserMessage ParseUserMessage(Dictionary<string, string> attrs)
        {
            string? mpc = GetAttr(attrs, string.Empty, "mpc");
            EbMs3MessageInfo? messageInfo = null;
            EbMs3PartyInfo? partyInfo = null;
            EbMs3CollaborationInfo? collabInfo = null;
            List<EbMs3Property>? msgProps = null;
            List<EbMs3PartInfo>? payloadInfo = null;

            while (_hasToken && _reader.TokenType != XmlTokenType.EndElement)
            {
                if (_reader.TokenType != XmlTokenType.StartElement) { Advance(); continue; }
                (string ns, string local, _) = ReadStartElementWithAttrs();
                if (!string.Equals(ns, As4Namespaces.EbMs3, StringComparison.Ordinal))
                    throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_UNEXPECTED_USER_MESSAGE_CHILD");

                switch (local)
                {
                    case "MessageInfo":
                        if (messageInfo is not null) throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_MESSAGE_INFO");
                        messageInfo = ParseMessageInfo();
                        break;
                    case "PartyInfo":
                        if (partyInfo is not null) throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_PARTY_INFO");
                        partyInfo = ParsePartyInfo();
                        break;
                    case "CollaborationInfo":
                        if (collabInfo is not null) throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_COLLAB_INFO");
                        collabInfo = ParseCollaborationInfo();
                        break;
                    case "MessageProperties":
                        if (msgProps is not null) throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_MSG_PROPERTIES");
                        msgProps = ParseProperties(rejectDuplicateCompressionOrMime: false);
                        break;
                    case "PayloadInfo":
                        if (payloadInfo is not null) throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_PAYLOAD_INFO");
                        payloadInfo = ParsePayloadInfo();
                        break;
                    default:
                        throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_UNEXPECTED_USER_MESSAGE_CHILD");
                }
            }

            ExpectEndElement();
            if (messageInfo is null || partyInfo is null || collabInfo is null)
                throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_MISSING_REQUIRED_USER_MESSAGE_SECTION");

            return new EbMs3UserMessage(messageInfo, partyInfo, collabInfo, msgProps, payloadInfo, mpc);
        }

        private EbMs3SignalMessage ParseSignalMessage()
        {
            EbMs3MessageInfo? messageInfo = null;
            EbMs3Receipt? receipt = null;
            EbMs3PullRequest? pullRequest = null;
            List<EbMs3Error>? errors = null;

            while (_hasToken && _reader.TokenType != XmlTokenType.EndElement)
            {
                if (_reader.TokenType != XmlTokenType.StartElement) { Advance(); continue; }
                (string ns, string local, Dictionary<string, string> attrs) = ReadStartElementWithAttrs();
                if (!string.Equals(ns, As4Namespaces.EbMs3, StringComparison.Ordinal))
                    throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_UNEXPECTED_SIGNAL_CHILD");

                switch (local)
                {
                    case "MessageInfo":
                        if (messageInfo is not null) throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_MESSAGE_INFO");
                        messageInfo = ParseMessageInfo();
                        break;
                    case "Receipt":
                        if (receipt is not null) throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_RECEIPT");
                        receipt = ParseReceipt();
                        break;
                    case "PullRequest":
                        if (pullRequest is not null) throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_PULL_REQUEST");
                        pullRequest = new EbMs3PullRequest(GetAttr(attrs, string.Empty, "mpc"));
                        SkipEmptyElement();
                        break;
                    case "Error":
                        (errors ??= []).Add(ParseError(attrs));
                        break;
                    default:
                        throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_UNEXPECTED_SIGNAL_CHILD");
                }
            }

            ExpectEndElement();
            if (messageInfo is null)
                throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_MISSING_MESSAGE_INFO");

            return new EbMs3SignalMessage(messageInfo, receipt, pullRequest, errors);
        }

        private EbMs3MessageInfo ParseMessageInfo()
        {
            DateTimeOffset? ts = null;
            string? msgId = null;
            string? refTo = null;

            while (_hasToken && _reader.TokenType != XmlTokenType.EndElement)
            {
                if (_reader.TokenType != XmlTokenType.StartElement) { Advance(); continue; }
                (string ns, string local, _) = ReadStartElementWithAttrs();
                if (!string.Equals(ns, As4Namespaces.EbMs3, StringComparison.Ordinal))
                    throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_UNEXPECTED_MESSAGE_INFO_CHILD");

                switch (local)
                {
                    case "Timestamp":
                        if (ts is not null) throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_TIMESTAMP");
                        string tsText = ReadIdentifierText("Timestamp");
                        if (!As4SoapEnvelopeReader.TryParseXsdDateTimeWithTimezone(tsText, out DateTimeOffset parsedTs))
                            throw As4Exception.Create(As4FailureKind.TimestampInvalid, "AS4_INVALID_TIMESTAMP");
                        ts = parsedTs;
                        break;
                    case "MessageId":
                        if (msgId is not null) throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_MESSAGE_ID");
                        msgId = ReadIdentifierText("MessageId");
                        if (string.IsNullOrWhiteSpace(msgId))
                            throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_EMPTY_MESSAGE_ID");
                        break;
                    case "RefToMessageId":
                        if (refTo is not null) throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_REF_TO_MESSAGE_ID");
                        refTo = ReadIdentifierText("RefToMessageId");
                        break;
                    default:
                        throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_UNEXPECTED_MESSAGE_INFO_CHILD");
                }
            }

            ExpectEndElement();
            if (ts is null || msgId is null)
                throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_MISSING_MESSAGE_INFO_FIELD");

            return new EbMs3MessageInfo(ts.Value, msgId, refTo);
        }

        private EbMs3PartyInfo ParsePartyInfo()
        {
            EbMs3Party? from = null;
            EbMs3Party? to = null;

            while (_hasToken && _reader.TokenType != XmlTokenType.EndElement)
            {
                if (_reader.TokenType != XmlTokenType.StartElement) { Advance(); continue; }
                (string ns, string local, _) = ReadStartElementWithAttrs();
                if (!string.Equals(ns, As4Namespaces.EbMs3, StringComparison.Ordinal))
                    throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_UNEXPECTED_PARTY_INFO_CHILD");

                switch (local)
                {
                    case "From":
                        if (from is not null) throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_FROM");
                        from = ParseParty();
                        break;
                    case "To":
                        if (to is not null) throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_TO");
                        to = ParseParty();
                        break;
                    default:
                        throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_UNEXPECTED_PARTY_INFO_CHILD");
                }
            }

            ExpectEndElement();
            if (from is null || to is null)
                throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_MISSING_PARTY");

            return new EbMs3PartyInfo(from, to);
        }

        private EbMs3Party ParseParty()
        {
            var ids = new List<EbMs3PartyId>(2);
            string? role = null;

            while (_hasToken && _reader.TokenType != XmlTokenType.EndElement)
            {
                if (_reader.TokenType != XmlTokenType.StartElement) { Advance(); continue; }
                (string ns, string local, Dictionary<string, string> attrs) = ReadStartElementWithAttrs();
                if (!string.Equals(ns, As4Namespaces.EbMs3, StringComparison.Ordinal))
                    throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_UNEXPECTED_PARTY_CHILD");

                switch (local)
                {
                    case "PartyId":
                        ids.Add(new EbMs3PartyId(ReadIdentifierText("PartyId"), GetAttr(attrs, string.Empty, "type")));
                        break;
                    case "Role":
                        if (role is not null) throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_ROLE");
                        role = ReadIdentifierText("Role");
                        break;
                    default:
                        throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_UNEXPECTED_PARTY_CHILD");
                }
            }

            ExpectEndElement();
            if (ids.Count == 0 || role is null)
                throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_MISSING_PARTY_FIELD");

            return new EbMs3Party(ids, role);
        }

        private EbMs3CollaborationInfo ParseCollaborationInfo()
        {
            EbMs3AgreementRef? agreement = null;
            EbMs3Service? service = null;
            string? action = null;
            string? conversationId = null;

            while (_hasToken && _reader.TokenType != XmlTokenType.EndElement)
            {
                if (_reader.TokenType != XmlTokenType.StartElement) { Advance(); continue; }
                (string ns, string local, Dictionary<string, string> attrs) = ReadStartElementWithAttrs();
                if (!string.Equals(ns, As4Namespaces.EbMs3, StringComparison.Ordinal))
                    throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_UNEXPECTED_COLLAB_CHILD");

                switch (local)
                {
                    case "AgreementRef":
                        if (agreement is not null) throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_AGREEMENT_REF");
                        agreement = new EbMs3AgreementRef(
                            ReadIdentifierText("AgreementRef"),
                            GetAttr(attrs, string.Empty, "type"),
                            GetAttr(attrs, string.Empty, "pmode"));
                        break;
                    case "Service":
                        if (service is not null) throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_SERVICE");
                        service = new EbMs3Service(ReadIdentifierText("Service"), GetAttr(attrs, string.Empty, "type"));
                        break;
                    case "Action":
                        if (action is not null) throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_ACTION");
                        action = ReadIdentifierText("Action");
                        break;
                    case "ConversationId":
                        if (conversationId is not null) throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_CONVERSATION_ID");
                        conversationId = ReadIdentifierText("ConversationId");
                        break;
                    default:
                        throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_UNEXPECTED_COLLAB_CHILD");
                }
            }

            ExpectEndElement();
            if (service is null || action is null || conversationId is null)
                throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_MISSING_COLLAB_FIELD");

            return new EbMs3CollaborationInfo(service, action, conversationId, agreement);
        }

        private List<EbMs3Property> ParseProperties(bool rejectDuplicateCompressionOrMime)
        {
            var list = new List<EbMs3Property>(4);
            bool seenCompression = false;
            bool seenMime = false;

            while (_hasToken && _reader.TokenType != XmlTokenType.EndElement)
            {
                if (_reader.TokenType != XmlTokenType.StartElement) { Advance(); continue; }
                (string ns, string local, Dictionary<string, string> attrs) = ReadStartElementWithAttrs();
                if (!string.Equals(ns, As4Namespaces.EbMs3, StringComparison.Ordinal) ||
                    !string.Equals(local, "Property", StringComparison.Ordinal))
                {
                    throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_UNEXPECTED_PROPERTY_CHILD");
                }

                string? name = GetAttr(attrs, string.Empty, "name");
                if (string.IsNullOrWhiteSpace(name))
                    throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_MISSING_PROPERTY_NAME");

                if (rejectDuplicateCompressionOrMime)
                {
                    if (string.Equals(name, As4Namespaces.CompressionTypeProperty, StringComparison.Ordinal))
                    {
                        if (seenCompression)
                            throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_COMPRESSION_TYPE");
                        seenCompression = true;
                    }
                    else if (string.Equals(name, As4Namespaces.MimeTypeProperty, StringComparison.Ordinal))
                    {
                        if (seenMime)
                            throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_MIME_TYPE");
                        seenMime = true;
                    }
                }

                string value = ReadIdentifierText("Property");
                list.Add(new EbMs3Property(name, value, GetAttr(attrs, string.Empty, "type")));
            }

            ExpectEndElement();
            return list;
        }

        private List<EbMs3PartInfo> ParsePayloadInfo()
        {
            var parts = new List<EbMs3PartInfo>(4);
            var seenCids = new Dictionary<string, bool>(StringComparer.Ordinal);

            while (_hasToken && _reader.TokenType != XmlTokenType.EndElement)
            {
                if (_reader.TokenType != XmlTokenType.StartElement) { Advance(); continue; }
                (string ns, string local, Dictionary<string, string> attrs) = ReadStartElementWithAttrs();
                if (!string.Equals(ns, As4Namespaces.EbMs3, StringComparison.Ordinal) ||
                    !string.Equals(local, "PartInfo", StringComparison.Ordinal))
                {
                    throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_UNEXPECTED_PAYLOAD_CHILD");
                }

                string? href = GetAttr(attrs, string.Empty, "href");
                if (href is not null && href.StartsWith("cid:", StringComparison.OrdinalIgnoreCase))
                {
                    if (!XmlXopCid.TryParseCidHref(href, out string? cid))
                        throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_INVALID_CID_HREF");
                    if (!seenCids.TryAdd(cid, true))
                        throw As4Exception.Create(As4FailureKind.DuplicateContentId, "AS4_DUPLICATE_PART_CID");
                }

                List<EbMs3Property>? partProps = null;
                while (_hasToken && _reader.TokenType != XmlTokenType.EndElement)
                {
                    if (_reader.TokenType != XmlTokenType.StartElement) { Advance(); continue; }
                    (string pns, string plocal, _) = ReadStartElementWithAttrs();
                    if (string.Equals(pns, As4Namespaces.EbMs3, StringComparison.Ordinal) &&
                        string.Equals(plocal, "PartProperties", StringComparison.Ordinal))
                    {
                        if (partProps is not null)
                            throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_PART_PROPERTIES");
                        partProps = ParseProperties(rejectDuplicateCompressionOrMime: true);
                    }
                    else
                    {
                        SkipElement();
                    }
                }
                ExpectEndElement();
                parts.Add(new EbMs3PartInfo(href, partProps));
            }

            ExpectEndElement();
            return parts;
        }

        private EbMs3Receipt ParseReceipt()
        {
            List<EbMs3NonRepudiationReference>? refs = null;

            while (_hasToken && _reader.TokenType != XmlTokenType.EndElement)
            {
                if (_reader.TokenType != XmlTokenType.StartElement) { Advance(); continue; }
                (string ns, string local, _) = ReadStartElementWithAttrs();
                if (!string.Equals(ns, As4Namespaces.EbbpSignals20, StringComparison.Ordinal) ||
                    !string.Equals(local, "NonRepudiationInformation", StringComparison.Ordinal))
                {
                    throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_UNEXPECTED_RECEIPT_CHILD");
                }

                if (refs is not null)
                    throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_NRR_INFO");
                refs = ParseNrrInformation();
            }

            ExpectEndElement();
            if (refs is null || refs.Count == 0)
                throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_EMPTY_RECEIPT");

            return new EbMs3Receipt(refs);
        }

        private List<EbMs3NonRepudiationReference> ParseNrrInformation()
        {
            var refs = new List<EbMs3NonRepudiationReference>(4);
            var seenUris = new Dictionary<string, bool>(StringComparer.Ordinal);

            while (_hasToken && _reader.TokenType != XmlTokenType.EndElement)
            {
                if (_reader.TokenType != XmlTokenType.StartElement) { Advance(); continue; }
                (string ns, string local, _) = ReadStartElementWithAttrs();
                if (!string.Equals(ns, As4Namespaces.EbbpSignals20, StringComparison.Ordinal) ||
                    !string.Equals(local, "MessagePartNRInformation", StringComparison.Ordinal))
                {
                    throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_UNEXPECTED_NRR_CHILD");
                }

                EbMs3NonRepudiationReference? nr = null;
                while (_hasToken && _reader.TokenType != XmlTokenType.EndElement)
                {
                    if (_reader.TokenType != XmlTokenType.StartElement) { Advance(); continue; }
                    (string rns, string rlocal, Dictionary<string, string> rattrs) = ReadStartElementWithAttrs();
                    if (!string.Equals(rns, As4Namespaces.XmlDsig, StringComparison.Ordinal) ||
                        !string.Equals(rlocal, "Reference", StringComparison.Ordinal))
                    {
                        throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_EXPECTED_NRR_REFERENCE");
                    }
                    if (nr is not null)
                        throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_NRR_REFERENCE");
                    nr = ParseDsReference(rattrs);
                    if (!seenUris.TryAdd(nr.Uri, true))
                        throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_NRR_URI");
                }
                ExpectEndElement();

                if (nr is null)
                    throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_EMPTY_NRR_PART");
                refs.Add(nr);
            }

            ExpectEndElement();
            return refs;
        }

        private EbMs3NonRepudiationReference ParseDsReference(Dictionary<string, string> attrs)
        {
            string? uri = GetAttr(attrs, string.Empty, "URI");
            if (string.IsNullOrEmpty(uri))
                throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_MISSING_NRR_URI");

            List<string>? transforms = null;
            string? prefixList = null;
            string? digestMethod = null;
            string? digestValue = null;

            while (_hasToken && _reader.TokenType != XmlTokenType.EndElement)
            {
                if (_reader.TokenType != XmlTokenType.StartElement) { Advance(); continue; }
                (string ns, string local, Dictionary<string, string> childAttrs) = ReadStartElementWithAttrs();
                if (!string.Equals(ns, As4Namespaces.XmlDsig, StringComparison.Ordinal))
                    throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_UNEXPECTED_DS_REF_CHILD");

                switch (local)
                {
                    case "Transforms":
                        if (transforms is not null) throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_TRANSFORMS");
                        transforms = [];
                        while (_hasToken && _reader.TokenType != XmlTokenType.EndElement)
                        {
                            if (_reader.TokenType != XmlTokenType.StartElement) { Advance(); continue; }
                            (string tns, string tlocal, Dictionary<string, string> tattrs) = ReadStartElementWithAttrs();
                            if (!string.Equals(tns, As4Namespaces.XmlDsig, StringComparison.Ordinal) ||
                                !string.Equals(tlocal, "Transform", StringComparison.Ordinal))
                            {
                                throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_UNEXPECTED_TRANSFORM");
                            }
                            string? tAlg = GetAttr(tattrs, string.Empty, "Algorithm");
                            if (string.IsNullOrEmpty(tAlg) || As4SecurityProfile.IsPermanentlyBannedUri(tAlg))
                                throw As4Exception.Create(As4FailureKind.AlgorithmNotAllowed, "AS4_BANNED_TRANSFORM");
                            transforms.Add(tAlg);

                            while (_hasToken && _reader.TokenType != XmlTokenType.EndElement)
                            {
                                if (_reader.TokenType != XmlTokenType.StartElement) { Advance(); continue; }
                                (string ecns, string eclocal, Dictionary<string, string> ecattrs) = ReadStartElementWithAttrs();
                                if (string.Equals(ecns, ExcC14nNs, StringComparison.Ordinal) &&
                                    string.Equals(eclocal, "InclusiveNamespaces", StringComparison.Ordinal))
                                {
                                    prefixList = GetAttr(ecattrs, string.Empty, "PrefixList");
                                }
                                SkipEmptyElement();
                            }
                            ExpectEndElement();
                        }
                        ExpectEndElement();
                        break;

                    case "DigestMethod":
                        if (digestMethod is not null) throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_DIGEST_METHOD");
                        digestMethod = GetAttr(childAttrs, string.Empty, "Algorithm");
                        if (string.IsNullOrEmpty(digestMethod) || As4SecurityProfile.IsPermanentlyBannedUri(digestMethod))
                            throw As4Exception.Create(As4FailureKind.AlgorithmNotAllowed, "AS4_BANNED_DIGEST_METHOD");
                        SkipEmptyElement();
                        break;

                    case "DigestValue":
                        if (digestValue is not null) throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_DIGEST_VALUE");
                        digestValue = ReadIdentifierText("DigestValue").Trim();
                        if (digestValue.Length == 0)
                            throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_EMPTY_DIGEST_VALUE");
                        // Validate well-formed Base64 without allocating unnecessarily on invalid input.
                        byte[] b64Check = new byte[128];
                        if (!Convert.TryFromBase64String(digestValue, b64Check, out _))
                            throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_INVALID_DIGEST_BASE64");
                        break;

                    default:
                        throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_UNEXPECTED_DS_REF_CHILD");
                }
            }

            ExpectEndElement();
            if (digestMethod is null || digestValue is null)
                throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_MISSING_NRR_DIGEST");

            return new EbMs3NonRepudiationReference(uri, digestMethod, digestValue, transforms, prefixList);
        }

        private EbMs3Error ParseError(Dictionary<string, string> attrs)
        {
            string? errorCode = GetAttr(attrs, string.Empty, "errorCode");
            string? severity = GetAttr(attrs, string.Empty, "severity");
            if (string.IsNullOrEmpty(errorCode) || string.IsNullOrEmpty(severity))
                throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_MISSING_ERROR_ATTR");

            string? refTo = GetAttr(attrs, string.Empty, "refToMessageInError");
            string? category = GetAttr(attrs, string.Empty, "category");
            string? origin = GetAttr(attrs, string.Empty, "origin");
            string? shortDesc = null;
            string? desc = null;
            string? descLang = null;

            while (_hasToken && _reader.TokenType != XmlTokenType.EndElement)
            {
                if (_reader.TokenType != XmlTokenType.StartElement) { Advance(); continue; }
                (string ns, string local, Dictionary<string, string> childAttrs) = ReadStartElementWithAttrs();
                if (!string.Equals(ns, As4Namespaces.EbMs3, StringComparison.Ordinal))
                    throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_UNEXPECTED_ERROR_CHILD");

                switch (local)
                {
                    case "ShortDescription":
                        if (shortDesc is not null) throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_SHORT_DESC");
                        shortDesc = ReadSimpleText();
                        break;
                    case "Description":
                        if (desc is not null) throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_DESC");
                        descLang = GetAttr(childAttrs, "http://www.w3.org/XML/1998/namespace", "lang");
                        desc = ReadSimpleText();
                        break;
                    default:
                        throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_UNEXPECTED_ERROR_CHILD");
                }
            }

            ExpectEndElement();
            return new EbMs3Error(errorCode, severity, shortDesc, desc, refTo, category, origin, descLang);
        }

        private string ReadIdentifierText(string elementName)
        {
            var sb = new StringBuilder();
            while (_hasToken && _reader.TokenType != XmlTokenType.EndElement)
            {
                if (_reader.TokenType == XmlTokenType.Comment)
                    throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_COMMENT_IN_IDENTIFIER");
                if (_reader.TokenType is XmlTokenType.Text or XmlTokenType.CData or XmlTokenType.Whitespace)
                {
                    sb.Append(GetValueString());
                    Advance();
                }
                else
                {
                    throw As4Exception.Create(As4FailureKind.InvalidMessage, $"AS4_UNEXPECTED_NODE_IN_{elementName.ToUpperInvariant()}");
                }
            }
            ExpectEndElement();
            return sb.ToString();
        }

        private string ReadSimpleText()
        {
            var sb = new StringBuilder();
            while (_hasToken && _reader.TokenType != XmlTokenType.EndElement)
            {
                if (_reader.TokenType is XmlTokenType.Text or XmlTokenType.CData or XmlTokenType.Whitespace)
                {
                    sb.Append(GetValueString());
                    Advance();
                }
                else if (_reader.TokenType == XmlTokenType.Comment)
                {
                    Advance();
                }
                else
                {
                    throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_UNEXPECTED_TEXT_CHILD");
                }
            }
            ExpectEndElement();
            return sb.ToString();
        }

        private void SkipEmptyElement()
        {
            while (_hasToken && _reader.TokenType != XmlTokenType.EndElement)
            {
                if (_reader.TokenType == XmlTokenType.StartElement)
                    throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_UNEXPECTED_ELEMENT_CONTENT");
                Advance();
            }
            ExpectEndElement();
        }

        private void SkipElement()
        {
            int depth = 1;
            while (_hasToken && depth > 0)
            {
                if (_reader.TokenType == XmlTokenType.StartElement)
                {
                    PushScopeAndSkipAttrs();
                    depth++;
                    continue;
                }
                if (_reader.TokenType == XmlTokenType.EndElement)
                {
                    PopScope();
                    depth--;
                }
                Advance();
            }
        }

        private void PushScopeAndSkipAttrs()
        {
            _nsResolver.PushScope();
            Advance();
            while (_hasToken && _reader.TokenType == XmlTokenType.Attribute)
                Advance();
        }

        private (string Namespace, string LocalName, Dictionary<string, string> Attributes) ReadStartElementWithAttrs()
        {
            _nsResolver.PushScope();
            _prefixScratch.ResetWrittenCount();
            int pfxLen = _reader.PrefixSpan.Length;
            if (pfxLen > 0)
            {
                _reader.PrefixSpan.CopyTo(_prefixScratch.GetSpan(pfxLen));
                _prefixScratch.Advance(pfxLen);
            }
            string local = GetLocalNameString();
            _rawAttrs.Clear();

            Advance();
            while (_hasToken && _reader.TokenType == XmlTokenType.Attribute)
            {
                if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(_reader.PrefixSpan, _reader.LocalNameSpan, out ReadOnlySpan<byte> declaredPrefix))
                {
                    _nsResolver.DeclareAttributeValue(declaredPrefix, ref _reader);
                }
                else
                {
                    int apOff = 0;
                    int apLen = _reader.PrefixSpan.Length;
                    if (apLen > 0)
                    {
                        apOff = _prefixScratch.WrittenCount;
                        _reader.PrefixSpan.CopyTo(_prefixScratch.GetSpan(apLen));
                        _prefixScratch.Advance(apLen);
                    }
                    _rawAttrs.Add((apOff, apLen, GetLocalNameString(), GetValueString()));
                }
                Advance();
            }

            ReadOnlySpan<byte> scratch = _prefixScratch.WrittenSpan;
            string elemNs = DecodeKnownNamespace(ResolveNamespace(scratch.Slice(0, pfxLen), isAttribute: false));
            var resolvedAttrs = new Dictionary<string, string>(_rawAttrs.Count, StringComparer.Ordinal);
            for (int i = 0; i < _rawAttrs.Count; i++)
            {
                (int apOff, int apLen, string al, string av) = _rawAttrs[i];
                ReadOnlySpan<byte> ansUtf8 = apLen == 0
                    ? ReadOnlySpan<byte>.Empty
                    : ResolveNamespace(scratch.Slice(apOff, apLen), isAttribute: true);
                string ans = ansUtf8.IsEmpty ? string.Empty : DecodeKnownNamespace(ansUtf8);
                string key = ans.Length == 0 ? al : ans + "\0" + al;
                if (!resolvedAttrs.TryAdd(key, av))
                    throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_ATTRIBUTE");
            }

            return (elemNs, local, resolvedAttrs);
        }

        private void ExpectEndElement()
        {
            if (!_hasToken || _reader.TokenType != XmlTokenType.EndElement)
                throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_EXPECTED_END_ELEMENT");
            PopScope();
            Advance();
        }

        private readonly void PopScope()
        {
            if (_nsResolver.CurrentDepth > 0)
                _nsResolver.PopScope();
        }

        private readonly ReadOnlySpan<byte> ResolveNamespace(ReadOnlySpan<byte> prefixUtf8, bool isAttribute)
        {
            if (_nsResolver.TryLookupNamespace(prefixUtf8, isAttribute, out ReadOnlySpan<byte> uri))
                return uri;
            throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_UNDECLARED_NAMESPACE");
        }

        private static string DecodeKnownNamespace(ReadOnlySpan<byte> nsUtf8)
        {
            if (nsUtf8.IsEmpty) return string.Empty;
            if (nsUtf8.SequenceEqual("http://docs.oasis-open.org/ebxml-msg/ebms/v3.0/ns/core/200704/"u8)) return As4Namespaces.EbMs3;
            if (nsUtf8.SequenceEqual("http://docs.oasis-open.org/ebxml-bp/ebbp-signals-2.0"u8)) return As4Namespaces.EbbpSignals20;
            if (nsUtf8.SequenceEqual("http://www.w3.org/2000/09/xmldsig#"u8)) return As4Namespaces.XmlDsig;
            if (nsUtf8.SequenceEqual("http://www.w3.org/2001/10/xml-exc-c14n#"u8)) return ExcC14nNs;
            if (nsUtf8.SequenceEqual("http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd"u8)) return As4Namespaces.Wsu;
            if (nsUtf8.SequenceEqual("http://www.w3.org/XML/1998/namespace"u8)) return "http://www.w3.org/XML/1998/namespace";
            return Encoding.UTF8.GetString(nsUtf8);
        }

        private static string? GetAttr(Dictionary<string, string> attrs, string ns, string local)
        {
            string key = ns.Length == 0 ? local : ns + "\0" + local;
            return attrs.TryGetValue(key, out string? v) ? v : null;
        }

        private void Advance() => _hasToken = _reader.Read();

        private readonly string GetLocalNameString()
        {
            ReadOnlySpan<byte> span = _reader.LocalNameSpan;
            return span.IsEmpty ? string.Empty : Encoding.UTF8.GetString(span);
        }

        private readonly string GetValueString()
        {
            if (!_reader.ValueIsEscaped && !_reader.HasValueSequence)
                return Encoding.UTF8.GetString(_reader.ValueSpan);

            int len = checked((int)(_reader.HasValueSequence ? _reader.ValueSequence.Length : _reader.ValueSpan.Length));
            if (len == 0)
                return string.Empty;
            byte[] rented = ArrayPool<byte>.Shared.Rent(len);
            try
            {
                if (!_reader.TryCopyValueTo(rented, out int written))
                    throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_VALUE_COPY_FAILED");
                return Encoding.UTF8.GetString(rented.AsSpan(0, written));
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented, clearArray: true);
            }
        }
    }
}
