using System.Buffers;
using System.Globalization;

namespace System.Text.Xml.As4;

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
        if (string.IsNullOrWhiteSpace(value))
            return false;

        string s = value.Trim();
        int tIdx = s.IndexOf('T', StringComparison.Ordinal);
        if (tIdx <= 0 || tIdx == s.Length - 1)
            return false;

        // Require explicit UTC 'Z' or +/-HH:MM timezone designator after 'T'.
        ReadOnlySpan<char> timePart = s.AsSpan(tIdx + 1);
        bool hasTimezone = timePart[^1] == 'Z';
        if (!hasTimezone && timePart.Length >= 6)
        {
            char sign = timePart[^6];
            hasTimezone = (sign == '+' || sign == '-') && timePart[^3] == ':';
        }
        if (!hasTimezone)
            return false;

        return DateTimeOffset.TryParse(
            s,
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind | DateTimeStyles.AdjustToUniversal,
            out result);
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
        var scanner = new Scanner(envelopeUtf8, options, nsResolver);
        return scanner.Run();
    }

    private ref struct Scanner
    {
        private readonly ReadOnlySpan<byte> _xml;
        private Utf8XmlReader _reader;
        private bool _hasToken;
        private readonly Utf8XmlNamespaceResolver _nsResolver;
        private readonly ArrayBufferWriter<byte> _prefixScratch;
        private readonly ArrayBufferWriter<byte> _valueScratch;
        private readonly List<(int PrefixOffset, int PrefixLength, bool IsId, int ValueOffset, int ValueLength)> _prefixedAttrs;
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

        public Scanner(ReadOnlySpan<byte> xml, Utf8XmlReaderOptions options, Utf8XmlNamespaceResolver nsResolver)
        {
            _xml = xml;
            _reader = new Utf8XmlReader(_xml, isFinalBlock: true, new Utf8XmlReaderState(options));
            _hasToken = false;
            _nsResolver = nsResolver;
            _prefixScratch = new ArrayBufferWriter<byte>(64);
            _valueScratch = new ArrayBufferWriter<byte>(64);
            _prefixedAttrs = [];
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
            _prefixScratch.ResetWrittenCount();
            _valueScratch.ResetWrittenCount();
            int pfxLen = _reader.PrefixSpan.Length;
            if (pfxLen > 0)
            {
                _reader.PrefixSpan.CopyTo(_prefixScratch.GetSpan(pfxLen));
                _prefixScratch.Advance(pfxLen);
            }
            string local = ReadLocalNameString();
            _prefixedAttrs.Clear();

            string? wsuId = null;
            string? algorithmAttr = null;
            string? uriAttr = null;
            string? prefixListAttr = null;

            _hasToken = _reader.Read();
            while (_hasToken && _reader.TokenType == XmlTokenType.Attribute)
            {
                if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(_reader.PrefixSpan, _reader.LocalNameSpan, out ReadOnlySpan<byte> declaredPrefix))
                {
                    _nsResolver.DeclareAttributeValue(declaredPrefix, ref _reader);
                }
                else if (!_reader.PrefixSpan.IsEmpty)
                {
                    int apOff = _prefixScratch.WrittenCount;
                    int apLen = _reader.PrefixSpan.Length;
                    _reader.PrefixSpan.CopyTo(_prefixScratch.GetSpan(apLen));
                    _prefixScratch.Advance(apLen);
                    if (_reader.LocalNameSpan.SequenceEqual("Id"u8))
                    {
                        (int valOff, int valLen) = CopyValueBytes();
                        _prefixedAttrs.Add((apOff, apLen, true, valOff, valLen));
                    }
                    else
                    {
                        _prefixedAttrs.Add((apOff, apLen, false, 0, 0));
                    }
                }
                else if (_reader.LocalNameSpan.SequenceEqual("Algorithm"u8))
                {
                    algorithmAttr = ReadValueString();
                }
                else if (_reader.LocalNameSpan.SequenceEqual("URI"u8))
                {
                    uriAttr = ReadValueString();
                }
                else if (_reader.LocalNameSpan.SequenceEqual("PrefixList"u8))
                {
                    prefixListAttr = ReadValueString();
                }
                _hasToken = _reader.Read();
            }

            ReadOnlySpan<byte> scratch = _prefixScratch.WrittenSpan;
            ReadOnlySpan<byte> valScratch = _valueScratch.WrittenSpan;
            ReadOnlySpan<byte> nsUtf8 = ResolveNamespace(scratch.Slice(0, pfxLen), isAttribute: false);
            string ns = DecodeKnownNamespace(nsUtf8);
            _elemStack.Add((ns, local));

            for (int i = 0; i < _prefixedAttrs.Count; i++)
            {
                (int apOff, int apLen, bool isId, int valOff, int valLen) = _prefixedAttrs[i];
                ReadOnlySpan<byte> ansUtf8 = ResolveNamespace(scratch.Slice(apOff, apLen), isAttribute: true);
                if (isId &&
                    ansUtf8.SequenceEqual("http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd"u8))
                {
                    wsuId = valLen == 0 ? string.Empty : Encoding.UTF8.GetString(valScratch.Slice(valOff, valLen));
                    if (string.IsNullOrWhiteSpace(wsuId))
                        throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_EMPTY_WSU_ID");
                    if (!_seenWsuIds.TryAdd(wsuId, true))
                        throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_WSU_ID");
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
                string txt = _tsText?.ToString().Trim() ?? string.Empty;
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

        private readonly ReadOnlySpan<byte> ResolveNamespace(ReadOnlySpan<byte> prefixUtf8, bool isAttribute)
        {
            if (_nsResolver.TryLookupNamespace(prefixUtf8, isAttribute, out ReadOnlySpan<byte> uri))
                return uri;
            throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_UNDECLARED_NAMESPACE");
        }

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

        private readonly (int Offset, int Length) CopyValueBytes()
        {
            int offset = _valueScratch.WrittenCount;
            if (!_reader.ValueIsEscaped && !_reader.HasValueSequence)
            {
                ReadOnlySpan<byte> span = _reader.ValueSpan;
                if (!span.IsEmpty)
                {
                    span.CopyTo(_valueScratch.GetSpan(span.Length));
                    _valueScratch.Advance(span.Length);
                }
                return (offset, span.Length);
            }

            int len = checked((int)(_reader.HasValueSequence ? _reader.ValueSequence.Length : _reader.ValueSpan.Length));
            if (len == 0)
                return (offset, 0);
            Span<byte> dest = _valueScratch.GetSpan(len);
            if (!_reader.TryCopyValueTo(dest, out int written))
                throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_VALUE_COPY_FAILED");
            _valueScratch.Advance(written);
            return (offset, written);
        }

        private readonly string ReadLocalNameString()
        {
            ReadOnlySpan<byte> span = _reader.LocalNameSpan;
            return span.IsEmpty ? string.Empty : Encoding.UTF8.GetString(span);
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
