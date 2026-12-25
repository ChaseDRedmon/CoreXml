using System.Buffers;
using System.Globalization;
using System.Text;

namespace CoreXml.As4;

/// <summary>Result of preflighting and locating key SOAP 1.2 / WS-Security elements inside an AS4 envelope.</summary>
internal sealed class As4SoapEnvelopeInfo
{
    public required byte[] MessagingElementUtf8 { get; init; }
    public string? MessagingWsuId { get; init; }
    public required byte[] BodyElementUtf8 { get; init; }
    public string? BodyWsuId { get; init; }
    public bool HasSecurityHeader { get; init; }
    public bool HasSignature { get; init; }
    public bool HasTimestamp { get; init; }
    public string? TimestampWsuId { get; init; }
    public DateTimeOffset? CreatedUtc { get; init; }
    public DateTimeOffset? ExpiresUtc { get; init; }
    public IReadOnlyList<EbMs3NonRepudiationReference> SignatureReferences { get; init; } = [];
}

/// <summary>
/// Single-pass SOAP 1.2 envelope scanner built on <see cref="Utf8XmlReader"/>.
/// Enforces DTD prohibition, global <c>wsu:Id</c> uniqueness, banned security elements/algorithms,
/// and exact extraction of <c>eb:Messaging</c>, <c>wsu:Timestamp</c>, <c>s:Body</c>, and <c>ds:Reference</c> metadata.
/// </summary>
internal static class As4SoapEnvelopeReader
{
    private const string ExcC14nNs = "http://www.w3.org/2001/10/xml-exc-c14n#";

    internal static bool TryParseXsdDateTimeWithTimezone(string value, out DateTimeOffset result)
    {
        result = default;
        if (value is null)
            return false;

        ReadOnlySpan<char> s = XmlWhitespace.Trim(value.AsSpan());
        if (s.Length < 20 || s[4] != '-' || s[7] != '-' || s[10] != 'T' || s[13] != ':' || s[16] != ':')
            return false;

        if (!TryParseFixedDigits(s, 0, 4, out int year) ||
            !TryParseFixedDigits(s, 5, 2, out int month) ||
            !TryParseFixedDigits(s, 8, 2, out int day) ||
            !TryParseFixedDigits(s, 11, 2, out int hour) ||
            !TryParseFixedDigits(s, 14, 2, out int minute) ||
            !TryParseFixedDigits(s, 17, 2, out int second))
        {
            return false;
        }

        if (year < 1 || month < 1 || month > 12 || day < 1 || day > DateTime.DaysInMonth(year, month))
            return false;

        int fracEnd;
        long offsetTicks = 0;
        if (s[^1] == 'Z')
        {
            fracEnd = s.Length - 1;
        }
        else if (s.Length >= 25 && (s[^6] is '+' or '-') && s[^3] == ':')
        {
            if (!TryParseFixedDigits(s, s.Length - 5, 2, out int zh) ||
                !TryParseFixedDigits(s, s.Length - 2, 2, out int zm) ||
                zh > 14 || zm > 59 || (zh == 14 && zm != 0))
            {
                return false;
            }
            offsetTicks = ((zh * 60L) + zm) * TimeSpan.TicksPerMinute;
            if (s[^6] == '-')
                offsetTicks = -offsetTicks;
            fracEnd = s.Length - 6;
        }
        else
        {
            return false;
        }

        long fracTicks = 0;
        bool allFracZero = true;
        if (fracEnd != 19)
        {
            if (fracEnd < 21 || s[19] != '.')
                return false;
            long scale = TimeSpan.TicksPerSecond / 10;
            for (int i = 20; i < fracEnd; i++)
            {
                char c = s[i];
                if (!char.IsAsciiDigit(c))
                    return false;
                int d = c - '0';
                if (d != 0)
                    allFracZero = false;
                if (scale > 0)
                {
                    fracTicks += d * scale;
                    scale /= 10;
                }
            }
        }

        long baseUtcTicks;
        if (hour == 24)
        {
            if (minute != 0 || second != 0 || !allFracZero || (year == 9999 && month == 12 && day == 31))
                return false;
            baseUtcTicks = new DateTime(year, month, day, 0, 0, 0, DateTimeKind.Utc).AddDays(1).Ticks;
        }
        else
        {
            if (hour > 23 || minute > 59 || second > 59)
                return false;
            baseUtcTicks = new DateTime(year, month, day, hour, minute, second, DateTimeKind.Utc).Ticks + fracTicks;
        }

        long utcTicks = baseUtcTicks - offsetTicks;
        if (utcTicks < DateTimeOffset.MinValue.Ticks || utcTicks > DateTimeOffset.MaxValue.Ticks)
            return false;

        result = new DateTimeOffset(utcTicks, TimeSpan.Zero);
        return true;
    }

    private static bool TryParseFixedDigits(ReadOnlySpan<char> s, int start, int count, out int value)
    {
        value = 0;
        for (int i = 0; i < count; i++)
        {
            char c = s[start + i];
            if (!char.IsAsciiDigit(c))
                return false;
            value = value * 10 + (c - '0');
        }
        return true;
    }

    internal static As4SoapEnvelopeInfo Inspect(ReadOnlySpan<byte> envelopeUtf8, As4Limits limits)
    {
        if (envelopeUtf8.IsEmpty)
            throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_EMPTY_ENVELOPE");
        if (envelopeUtf8.Length > limits.MaxEnvelopeBytes)
            throw As4Exception.Create(As4FailureKind.LimitExceeded, "AS4_LIMIT_ENVELOPE_BYTES");

        var options = new Utf8XmlReaderOptions
        {
            MaxDepth = limits.MaxXmlDepth,
            MaxAttributes = limits.MaxXmlAttributes,
            SkipComments = false,
            SkipProcessingInstructions = false,
            SkipWhitespace = false,
        };

        using var nsResolver = new Utf8XmlNamespaceResolver();
        using var startTag = new Utf8XmlStartTag();
        int maxIdsInDocument = limits.ToXmlSecurityLimits().MaxIdsInDocument;
        var scanner = new Scanner(envelopeUtf8, options, maxIdsInDocument, nsResolver, startTag);
        return scanner.Run();
    }

    private ref struct Scanner
    {
        private readonly ReadOnlySpan<byte> _xml;
        private Utf8XmlReader _reader;
        private bool _hasToken;
        private readonly int _maxIdsInDocument;
        private readonly Utf8XmlNamespaceResolver _nsResolver;
        private readonly Utf8XmlStartTag _startTag;
        private readonly List<(string Ns, string Local)> _elemStack;
        private readonly Dictionary<string, bool> _seenWsuIds;

        private int _headerDepth;
        private int _bodyDepth;
        private int _securityDepth;
        private int _messagingDepth;
        private int _timestampDepth;
        private int _signatureDepth;
        private int _signedInfoDepth;
        private int _referenceDepth;
        private int _transformsDepth;
        private int _transformDepth;

        private int _headerCount;
        private int _bodyCount;
        private int _securityCount;
        private int _messagingCount;
        private int _timestampCount;
        private int _signatureCount;

        private int _messagingStart;
        private int _messagingEnd;
        private string? _messagingWsuId;

        private int _bodyStart;
        private int _bodyEnd;
        private string? _bodyWsuId;

        private string? _timestampWsuId;
        private int _tsChildMode; // 1 = Created, 2 = Expires
        private StringBuilder? _tsText;
        private DateTimeOffset? _createdUtc;
        private DateTimeOffset? _expiresUtc;

        private readonly List<EbMs3NonRepudiationReference> _sigRefs;
        private string? _curRefUri;
        private List<string>? _curRefTransforms;
        private string? _curRefPrefixList;
        private string? _curRefDigestMethod;
        private StringBuilder? _curRefDigestValue;
        private int _refChildMode; // 1 = DigestValue

        public Scanner(ReadOnlySpan<byte> xml, Utf8XmlReaderOptions options, int maxIdsInDocument, Utf8XmlNamespaceResolver nsResolver, Utf8XmlStartTag startTag)
        {
            _xml = xml;
            _reader = new Utf8XmlReader(_xml, isFinalBlock: true, new Utf8XmlReaderState(options));
            _hasToken = false;
            _maxIdsInDocument = maxIdsInDocument;
            _nsResolver = nsResolver;
            _startTag = startTag;
            _elemStack = [];
            _seenWsuIds = new Dictionary<string, bool>(StringComparer.Ordinal);
            _sigRefs = [];
            _headerDepth = _bodyDepth = _securityDepth = _messagingDepth = -1;
            _timestampDepth = _signatureDepth = _signedInfoDepth = _referenceDepth = -1;
            _transformsDepth = _transformDepth = -1;
            _messagingStart = _messagingEnd = _bodyStart = _bodyEnd = -1;
        }

        public As4SoapEnvelopeInfo Run()
        {
            try
            {
                _hasToken = _reader.Read();
                bool sawRoot = false;
                while (_hasToken)
                {
                    switch (_reader.TokenType)
                    {
                        case XmlTokenType.StartElement:
                            HandleStartElement(ref sawRoot);
                            continue;
                        case XmlTokenType.EndElement:
                            HandleEndElement();
                            break;
                        case XmlTokenType.Comment:
                        case XmlTokenType.ProcessingInstruction:
                            if (_tsChildMode != 0 || _refChildMode != 0)
                                throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_COMMENT_IN_IDENTIFIER");
                            break;
                        case XmlTokenType.Text:
                        case XmlTokenType.CData:
                        case XmlTokenType.Whitespace:
                            if (_tsChildMode != 0)
                                (_tsText ??= new StringBuilder()).Append(ReadValueString());
                            else if (_refChildMode != 0)
                                (_curRefDigestValue ??= new StringBuilder()).Append(ReadValueString());
                            break;
                    }
                    _hasToken = _reader.Read();
                }

                if (!sawRoot || _bodyCount != 1 || _bodyStart < 0 || _bodyEnd <= _bodyStart)
                    throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_MISSING_SOAP_BODY");
                if (_messagingCount != 1 || _messagingStart < 0 || _messagingEnd <= _messagingStart)
                    throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_MISSING_EB_MESSAGING");

                return new As4SoapEnvelopeInfo
                {
                    MessagingElementUtf8 = _xml.Slice(_messagingStart, _messagingEnd - _messagingStart).ToArray(),
                    MessagingWsuId = _messagingWsuId,
                    BodyElementUtf8 = _xml.Slice(_bodyStart, _bodyEnd - _bodyStart).ToArray(),
                    BodyWsuId = _bodyWsuId,
                    HasSecurityHeader = _securityCount > 0,
                    HasSignature = _signatureCount > 0,
                    HasTimestamp = _timestampCount > 0,
                    TimestampWsuId = _timestampWsuId,
                    CreatedUtc = _createdUtc,
                    ExpiresUtc = _expiresUtc,
                    SignatureReferences = _sigRefs,
                };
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
                    ex.FailureKind == XmlProcessingFailureKind.DtdProhibited ? "AS4_DTD_PROHIBITED" : "AS4_MALFORMED_SOAP",
                    ex);
            }
            catch (FormatException ex)
            {
                throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_MALFORMED_SOAP", ex);
            }
        }

        private void HandleStartElement(ref bool sawRoot)
        {
            int startOffset = checked((int)_reader.TokenStartIndex);
            int depth = _elemStack.Count + 1;
            _nsResolver.PushScope();
            _startTag.SetElement(in _reader);

            _hasToken = _reader.Read();
            while (_hasToken && _reader.TokenType == XmlTokenType.Attribute)
            {
                if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(_reader.PrefixSpan, _reader.LocalNameSpan, out ReadOnlySpan<byte> declaredPrefix))
                {
                    _nsResolver.DeclareAttributeValue(declaredPrefix, ref _reader);
                }
                else
                {
                    _startTag.AddAttribute(in _reader, skipNamespaceDeclarations: true);
                }
                _hasToken = _reader.Read();
            }

            if (!_startTag.TryResolveNamespaces(_nsResolver, out _, checkDuplicateExpandedAttributes: true))
                throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_UNDECLARED_NAMESPACE");

            string local = Encoding.UTF8.GetString(_startTag.ElementLocalNameUtf8);
            string ns = DecodeKnownNamespace(_startTag.ElementNamespaceUriUtf8);
            _elemStack.Add((ns, local));

            string? wsuId = null;
            string? algorithmAttr = null;
            string? uriAttr = null;
            string? prefixListAttr = null;

            for (int i = 0; i < _startTag.AttributeCount; i++)
            {
                ReadOnlySpan<byte> ansUtf8 = _startTag.GetAttributeNamespaceUriUtf8(i);
                ReadOnlySpan<byte> alocalUtf8 = _startTag.GetAttributeLocalNameUtf8(i);
                if (ansUtf8.IsEmpty)
                {
                    if (alocalUtf8.SequenceEqual("Algorithm"u8))
                        algorithmAttr = DecodeUtf8(_startTag.GetAttributeValueUtf8(i));
                    else if (alocalUtf8.SequenceEqual("URI"u8))
                        uriAttr = DecodeUtf8(_startTag.GetAttributeValueUtf8(i));
                    else if (alocalUtf8.SequenceEqual("PrefixList"u8))
                        prefixListAttr = DecodeUtf8(_startTag.GetAttributeValueUtf8(i));
                }
                else if (alocalUtf8.SequenceEqual("Id"u8) &&
                         ansUtf8.SequenceEqual("http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd"u8))
                {
                    ReadOnlySpan<byte> idValUtf8 = _startTag.GetAttributeValueUtf8(i);
                    if (idValUtf8.IsEmpty || XmlWhitespace.IsAllXmlWhitespace(idValUtf8))
                        throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_EMPTY_WSU_ID");
                    if (!XmlName.IsValidNCName(idValUtf8))
                        throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_INVALID_WSU_ID");

                    wsuId = DecodeUtf8(idValUtf8);
                    if (_seenWsuIds.ContainsKey(wsuId))
                        throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_WSU_ID");
                    if (_seenWsuIds.Count >= _maxIdsInDocument)
                        throw As4Exception.Create(As4FailureKind.LimitExceeded, "AS4_LIMIT_WSU_IDS");
                    _seenWsuIds.Add(wsuId, true);
                }
            }

            if (depth == 1)
            {
                if (!string.Equals(ns, As4Namespaces.Soap12, StringComparison.Ordinal) ||
                    !string.Equals(local, "Envelope", StringComparison.Ordinal))
                {
                    throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_EXPECTED_SOAP12_ENVELOPE");
                }
                sawRoot = true;
            }
            else if (depth == 2 && string.Equals(ns, As4Namespaces.Soap12, StringComparison.Ordinal))
            {
                if (string.Equals(local, "Header", StringComparison.Ordinal))
                {
                    if (++_headerCount > 1) throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_SOAP_HEADER");
                    _headerDepth = depth;
                }
                else if (string.Equals(local, "Body", StringComparison.Ordinal))
                {
                    if (++_bodyCount > 1) throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_SOAP_BODY");
                    _bodyDepth = depth;
                    _bodyStart = startOffset;
                    _bodyWsuId = wsuId;
                }
            }
            else if (_headerDepth == 2 && depth == 3 && _bodyDepth < 0)
            {
                if (string.Equals(ns, As4Namespaces.EbMs3, StringComparison.Ordinal) &&
                    string.Equals(local, "Messaging", StringComparison.Ordinal))
                {
                    if (++_messagingCount > 1) throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_EB_MESSAGING");
                    _messagingDepth = depth;
                    _messagingStart = startOffset;
                    _messagingWsuId = wsuId;
                }
                else if (string.Equals(ns, As4Namespaces.Wsse, StringComparison.Ordinal) &&
                         string.Equals(local, "Security", StringComparison.Ordinal))
                {
                    if (++_securityCount > 1) throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_WSSE_SECURITY");
                    _securityDepth = depth;
                }
            }
            else if (_securityDepth == 3 && depth > 3)
            {
                // Ban forbidden security constructs unconditionally anywhere under wsse:Security.
                if ((string.Equals(ns, As4Namespaces.XmlDsig, StringComparison.Ordinal) && string.Equals(local, "RetrievalMethod", StringComparison.Ordinal)) ||
                    (string.Equals(ns, As4Namespaces.XmlEnc, StringComparison.Ordinal) && string.Equals(local, "OAEPparams", StringComparison.Ordinal)) ||
                    string.Equals(local, "RSAPSSParams", StringComparison.Ordinal))
                {
                    throw As4Exception.Create(As4FailureKind.AlgorithmNotAllowed, "AS4_BANNED_SECURITY_ELEMENT");
                }

                if (algorithmAttr is not null && As4SecurityProfile.IsPermanentlyBannedUri(algorithmAttr))
                    throw As4Exception.Create(As4FailureKind.AlgorithmNotAllowed, "AS4_BANNED_ALGORITHM_URI");

                if (depth == 4 && string.Equals(ns, As4Namespaces.Wsu, StringComparison.Ordinal) && string.Equals(local, "Timestamp", StringComparison.Ordinal))
                {
                    if (++_timestampCount > 1) throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_TIMESTAMP");
                    _timestampDepth = depth;
                    _timestampWsuId = wsuId;
                }
                else if (_timestampDepth == 4 && depth == 5 && string.Equals(ns, As4Namespaces.Wsu, StringComparison.Ordinal))
                {
                    if (string.Equals(local, "Created", StringComparison.Ordinal))
                    {
                        if (_createdUtc is not null) throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_CREATED");
                        _tsChildMode = 1;
                        _tsText = new StringBuilder();
                    }
                    else if (string.Equals(local, "Expires", StringComparison.Ordinal))
                    {
                        if (_expiresUtc is not null) throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_EXPIRES");
                        _tsChildMode = 2;
                        _tsText = new StringBuilder();
                    }
                }
                else if (depth == 4 && string.Equals(ns, As4Namespaces.XmlDsig, StringComparison.Ordinal) && string.Equals(local, "Signature", StringComparison.Ordinal))
                {
                    if (++_signatureCount > 1) throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_SIGNATURE");
                    _signatureDepth = depth;
                }
                else if (_signatureDepth == 4 && depth == 5 && string.Equals(ns, As4Namespaces.XmlDsig, StringComparison.Ordinal) && string.Equals(local, "SignedInfo", StringComparison.Ordinal))
                {
                    _signedInfoDepth = depth;
                }
                else if (_signedInfoDepth == 5 && depth == 6 && string.Equals(ns, As4Namespaces.XmlDsig, StringComparison.Ordinal) && string.Equals(local, "Reference", StringComparison.Ordinal))
                {
                    _referenceDepth = depth;
                    _curRefUri = uriAttr;
                    _curRefTransforms = null;
                    _curRefPrefixList = null;
                    _curRefDigestMethod = null;
                    _curRefDigestValue = null;
                }
                else if (_referenceDepth == 6 && depth == 7 && string.Equals(ns, As4Namespaces.XmlDsig, StringComparison.Ordinal))
                {
                    if (string.Equals(local, "Transforms", StringComparison.Ordinal))
                    {
                        _transformsDepth = depth;
                        _curRefTransforms = [];
                    }
                    else if (string.Equals(local, "DigestMethod", StringComparison.Ordinal))
                    {
                        _curRefDigestMethod = algorithmAttr;
                    }
                    else if (string.Equals(local, "DigestValue", StringComparison.Ordinal))
                    {
                        _refChildMode = 1;
                        _curRefDigestValue = new StringBuilder();
                    }
                }
                else if (_transformsDepth == 7 && depth == 8 && string.Equals(ns, As4Namespaces.XmlDsig, StringComparison.Ordinal) && string.Equals(local, "Transform", StringComparison.Ordinal))
                {
                    _transformDepth = depth;
                    if (!string.IsNullOrEmpty(algorithmAttr))
                        _curRefTransforms?.Add(algorithmAttr);
                }
                else if (_transformDepth == 8 && depth == 9 && string.Equals(ns, ExcC14nNs, StringComparison.Ordinal) && string.Equals(local, "InclusiveNamespaces", StringComparison.Ordinal))
                {
                    _curRefPrefixList = prefixListAttr;
                }
            }
        }

        private void HandleEndElement()
        {
            int depth = _elemStack.Count;
            int endOffset = checked((int)_reader.BytesConsumed);

            if (_tsChildMode != 0 && _timestampDepth == 4 && depth == 5)
            {
                string txt = _tsText?.ToString() ?? string.Empty;
                if (!TryParseXsdDateTimeWithTimezone(txt, out DateTimeOffset parsed))
                    throw As4Exception.Create(As4FailureKind.TimestampInvalid, "AS4_INVALID_TIMESTAMP");
                if (_tsChildMode == 1) _createdUtc = parsed;
                else _expiresUtc = parsed;
                _tsChildMode = 0;
                _tsText = null;
            }
            if (_refChildMode != 0 && _referenceDepth == 6 && depth == 7)
            {
                _refChildMode = 0;
            }
            if (depth == _transformDepth) _transformDepth = -1;
            if (depth == _transformsDepth) _transformsDepth = -1;
            if (depth == _referenceDepth)
            {
                if (!string.IsNullOrEmpty(_curRefUri) && !string.IsNullOrEmpty(_curRefDigestMethod) && _curRefDigestValue is not null)
                {
                    _sigRefs.Add(new EbMs3NonRepudiationReference(
                        _curRefUri,
                        _curRefDigestMethod,
                        _curRefDigestValue.ToString().Trim(),
                        _curRefTransforms,
                        _curRefPrefixList));
                }
                _referenceDepth = -1;
            }
            if (depth == _signedInfoDepth) _signedInfoDepth = -1;
            if (depth == _signatureDepth) _signatureDepth = -1;
            if (depth == _timestampDepth) _timestampDepth = -1;
            if (depth == _messagingDepth)
            {
                _messagingEnd = endOffset;
                _messagingDepth = -1;
            }
            if (depth == _securityDepth) _securityDepth = -1;
            if (depth == _bodyDepth)
            {
                _bodyEnd = endOffset;
                _bodyDepth = -1;
            }
            if (depth == _headerDepth) _headerDepth = -1;

            if (_elemStack.Count > 0)
                _elemStack.RemoveAt(_elemStack.Count - 1);
            if (_nsResolver.CurrentDepth > 0)
                _nsResolver.PopScope();
        }

        private static string DecodeUtf8(ReadOnlySpan<byte> bytes) =>
            bytes.IsEmpty ? string.Empty : Encoding.UTF8.GetString(bytes);

        private static string DecodeKnownNamespace(ReadOnlySpan<byte> nsUtf8)
        {
            if (nsUtf8.IsEmpty) return string.Empty;
            if (nsUtf8.SequenceEqual("http://www.w3.org/2003/05/soap-envelope"u8)) return As4Namespaces.Soap12;
            if (nsUtf8.SequenceEqual("http://docs.oasis-open.org/ebxml-msg/ebms/v3.0/ns/core/200704/"u8)) return As4Namespaces.EbMs3;
            if (nsUtf8.SequenceEqual("http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd"u8)) return As4Namespaces.Wsse;
            if (nsUtf8.SequenceEqual("http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd"u8)) return As4Namespaces.Wsu;
            if (nsUtf8.SequenceEqual("http://www.w3.org/2000/09/xmldsig#"u8)) return As4Namespaces.XmlDsig;
            if (nsUtf8.SequenceEqual("http://www.w3.org/2001/04/xmlenc#"u8)) return As4Namespaces.XmlEnc;
            if (nsUtf8.SequenceEqual("http://www.w3.org/2001/10/xml-exc-c14n#"u8)) return ExcC14nNs;
            return Encoding.UTF8.GetString(nsUtf8);
        }

        private readonly string ReadValueString()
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
