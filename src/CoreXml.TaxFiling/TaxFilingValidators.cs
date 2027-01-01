using System.Globalization;
using System.Security.Cryptography;
using CoreXml.Internal;
using CoreXml.Packaging.Zip;
using System.Text;

namespace CoreXml.TaxFiling;

internal static class TaxAttrHelper
{
    internal static ReadOnlySpan<byte> Find(
        ReadOnlySpan<byte> attrArena,
        ReadOnlySpan<StreamingAttributeSlot> attrs,
        ReadOnlySpan<byte> localName,
        out bool found)
    {
        for (int i = 0; i < attrs.Length; i++)
        {
            StreamingAttributeSlot slot = attrs[i];
            if (slot.NsLength == 0 && attrArena.Slice(slot.LocalStart, slot.LocalLength).SequenceEqual(localName))
            {
                found = true;
                return attrArena.Slice(slot.ValueStart, slot.ValueLength);
            }
        }

        found = false;
        return default;
    }

    internal static bool IsEqual(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right) => left.SequenceEqual(right);

    internal static bool TryEncodeStrictUtf8(
        string xml,
        TaxFilingFormat format,
        string? schemaVersion,
        TaxFilingValidationOptions? options,
        out byte[] utf8,
        out TaxFilingValidationResult? errorResult)
    {
        ArgumentNullException.ThrowIfNull(xml);
        TaxFilingValidationOptions effective = options ?? new TaxFilingValidationOptions();
        effective.Validate();
        effective.CancellationToken.ThrowIfCancellationRequested();
        if (xml.Length > effective.MaxDocumentBytes)
        {
            utf8 = [];
            errorResult = new TaxFilingValidationResult(
                format,
                schemaVersion,
                [new TaxFilingDiagnostic("TAX-SIZE-LIMIT", TaxDiagnosticSeverity.Error, 0, 0, "/", string.Create(CultureInfo.InvariantCulture, $"Input exceeds MaxDocumentBytes ({effective.MaxDocumentBytes})."))],
                bytesProcessed: 0,
                elementsProcessed: 0,
                recordCount: 0,
                maxDepthObserved: 0,
                truncated: false);
            return false;
        }

        try
        {
            utf8 = XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf8).GetBytes(xml);
            errorResult = null;
            return true;
        }
        catch (EncoderFallbackException)
        {
            utf8 = [];
            errorResult = new TaxFilingValidationResult(
                format,
                schemaVersion,
                [new TaxFilingDiagnostic("XML-SYNTAX", TaxDiagnosticSeverity.Error, 0, 0, "/", "XML input contains invalid UTF-16 surrogate code units.")],
                bytesProcessed: 0,
                elementsProcessed: 0,
                recordCount: 0,
                maxDepthObserved: 0,
                truncated: false);
            return false;
        }
    }
}

internal sealed class OecdExchangeHandler : IStreamingTaxHandler
{
    private readonly TaxFilingFormat _format;
    private readonly ReadOnlyMemory<byte> _expectedRoot;
    private readonly ReadOnlyMemory<byte> _expectedNs;
    private readonly ReadOnlyMemory<byte> _legacyNs1;
    private readonly ReadOnlyMemory<byte> _legacyNs2;
    private readonly ReadOnlyMemory<byte> _bodyName;
    private readonly ReadOnlyMemory<byte> _expectedMsgType;
    private readonly ReadOnlyMemory<byte> _requiredVersionPrefix;
    private readonly TaxDiagnosticCollector _diag;

    private enum LeafField : byte
    {
        None = 0,
        TransmittingCountry,
        ReceivingCountry,
        MessageType,
        MessageRefId,
        MessageTypeIndic,
        ReportingPeriod,
        AccountBalance,
        PaymentAmnt,
        DocTypeIndic,
        DocRefId,
        RevenuesTotal,
        ProfitOrLoss,
        TaxPaid,
    }

    private LeafField _currentLeaf;
    private bool _sawLeafText;
    private bool _rootSeen;
    private bool _rootRejected;
    private bool _messageSpecSeen;
    private bool _inMessageSpec;
    private int _bodyCount;
    private bool _inBody;
    private int _txCountryCount;
    private int _rxCountryCount;
    private int _msgTypeCount;
    private int _msgRefCount;
    private int _msgTypeIndicCount;
    private int _reportingPeriodCount;
    private bool _hasBalanceCurrency;
    private bool _hasPaymentCurrency;
    private int _docSpecDepth = -1;
    private int _docTypeCount;
    private int _docRefCount;

    internal string? SchemaVersion { get; private set; }
    internal long RecordCount { get; private set; }
    internal decimal ControlTotal { get; private set; }
    internal bool HasControlTotal { get; private set; }

    internal OecdExchangeHandler(
        TaxFilingFormat format,
        ReadOnlyMemory<byte> expectedRoot,
        ReadOnlyMemory<byte> expectedNs,
        ReadOnlyMemory<byte> legacyNs1,
        ReadOnlyMemory<byte> legacyNs2,
        ReadOnlyMemory<byte> bodyName,
        ReadOnlyMemory<byte> expectedMsgType,
        ReadOnlyMemory<byte> requiredVersionPrefix,
        TaxDiagnosticCollector diag)
    {
        _format = format;
        _expectedRoot = expectedRoot;
        _expectedNs = expectedNs;
        _legacyNs1 = legacyNs1;
        _legacyNs2 = legacyNs2;
        _bodyName = bodyName;
        _expectedMsgType = expectedMsgType;
        _requiredVersionPrefix = requiredVersionPrefix;
        _diag = diag;
    }

    private string CodePrefix => _format switch
    {
        TaxFilingFormat.Crs30 => "CRS",
        TaxFilingFormat.Fatca201 => "FATCA",
        _ => "CBC",
    };

    public void OnStartElement(
        ReadOnlySpan<byte> namespaceUri,
        ReadOnlySpan<byte> localName,
        int depth,
        long byteOffset,
        ReadOnlySpan<byte> attrArena,
        ReadOnlySpan<StreamingAttributeSlot> attributes,
        out bool skipSubtree)
    {
        skipSubtree = false;
        _currentLeaf = LeafField.None;
        _sawLeafText = false;

        if (depth == 1)
        {
            _rootSeen = true;
            ReadOnlySpan<byte> versionSpan = TaxAttrHelper.Find(attrArena, attributes, "version"u8, out bool hasVersion);
            if (hasVersion)
                SchemaVersion = Encoding.UTF8.GetString(versionSpan);

            if ((!_legacyNs1.IsEmpty && namespaceUri.SequenceEqual(_legacyNs1.Span)) ||
                (!_legacyNs2.IsEmpty && namespaceUri.SequenceEqual(_legacyNs2.Span)) ||
                (_format == TaxFilingFormat.Crs30 && hasVersion && versionSpan.StartsWith("2."u8)) ||
                (_format == TaxFilingFormat.Crs30 && hasVersion && versionSpan.StartsWith("1."u8)) ||
                (_format == TaxFilingFormat.Cbc20 && hasVersion && versionSpan.StartsWith("1."u8)))
            {
                _diag.Add($"{CodePrefix}-LEGACY-VERSION", TaxDiagnosticSeverity.Error, byteOffset, depth, "/",
                    $"Legacy {_format} namespace or version is explicitly rejected.");
                _rootRejected = true;
                skipSubtree = true;
                return;
            }

            if (!localName.SequenceEqual(_expectedRoot.Span) || !namespaceUri.SequenceEqual(_expectedNs.Span))
            {
                _diag.Add($"{CodePrefix}-ROOT", TaxDiagnosticSeverity.Error, byteOffset, depth, "/",
                    $"Unexpected root element or namespace for {_format}.");
                _rootRejected = true;
                skipSubtree = true;
                return;
            }

            if (!hasVersion || !versionSpan.StartsWith(_requiredVersionPrefix.Span))
            {
                _diag.Add($"{CodePrefix}-VERSION", TaxDiagnosticSeverity.Error, byteOffset, depth, "/@version",
                    $"Invalid or missing version attribute for {_format}.");
            }

            return;
        }

        if (_rootRejected)
        {
            skipSubtree = true;
            return;
        }

        if (depth == 2)
        {
            if (localName.SequenceEqual("MessageSpec"u8))
            {
                if (_messageSpecSeen)
                {
                    _diag.Add($"{CodePrefix}-DUP-HEADER", TaxDiagnosticSeverity.Error, byteOffset, depth, "/MessageSpec", "Duplicate MessageSpec element is not allowed.");
                    skipSubtree = true;
                    return;
                }

                _messageSpecSeen = true;
                _inMessageSpec = true;
                return;
            }

            if (localName.SequenceEqual(_bodyName.Span))
            {
                _bodyCount++;
                _inBody = true;
                return;
            }

            // Unknown extension element at depth 2: skip cleanly without truncating siblings.
            skipSubtree = true;
            return;
        }

        if (_inMessageSpec && depth == 3)
        {
            if (localName.SequenceEqual("TransmittingCountry"u8))
            {
                CheckSingle(ref _txCountryCount, "TransmittingCountry", byteOffset, depth);
                _currentLeaf = LeafField.TransmittingCountry;
            }
            else if (localName.SequenceEqual("ReceivingCountry"u8))
            {
                CheckSingle(ref _rxCountryCount, "ReceivingCountry", byteOffset, depth);
                _currentLeaf = LeafField.ReceivingCountry;
            }
            else if (localName.SequenceEqual("MessageType"u8))
            {
                CheckSingle(ref _msgTypeCount, "MessageType", byteOffset, depth);
                _currentLeaf = LeafField.MessageType;
            }
            else if (localName.SequenceEqual("MessageRefId"u8))
            {
                CheckSingle(ref _msgRefCount, "MessageRefId", byteOffset, depth);
                _currentLeaf = LeafField.MessageRefId;
            }
            else if (localName.SequenceEqual("MessageTypeIndic"u8))
            {
                CheckSingle(ref _msgTypeIndicCount, "MessageTypeIndic", byteOffset, depth);
                _currentLeaf = LeafField.MessageTypeIndic;
            }
            else if (localName.SequenceEqual("ReportingPeriod"u8))
            {
                CheckSingle(ref _reportingPeriodCount, "ReportingPeriod", byteOffset, depth);
                _currentLeaf = LeafField.ReportingPeriod;
            }
            else
            {
                skipSubtree = true;
            }

            return;
        }

        if (_inBody)
        {
            if (localName.SequenceEqual("AccountReport"u8) || localName.SequenceEqual("CbcReports"u8))
            {
                RecordCount++;
                return;
            }

            if (localName.SequenceEqual("DocSpec"u8))
            {
                _docSpecDepth = depth;
                _docTypeCount = 0;
                _docRefCount = 0;
                return;
            }

            if (_docSpecDepth >= 0 && depth == _docSpecDepth + 1)
            {
                if (localName.SequenceEqual("DocTypeIndic"u8))
                {
                    CheckSingle(ref _docTypeCount, "DocTypeIndic", byteOffset, depth);
                    _currentLeaf = LeafField.DocTypeIndic;
                }
                else if (localName.SequenceEqual("DocRefId"u8))
                {
                    CheckSingle(ref _docRefCount, "DocRefId", byteOffset, depth);
                    _currentLeaf = LeafField.DocRefId;
                }

                return;
            }

            if (localName.SequenceEqual("AccountBalance"u8))
            {
                ReadOnlySpan<byte> ccy = TaxAttrHelper.Find(attrArena, attributes, "currCode"u8, out bool hasCcy);
                _hasBalanceCurrency = hasCcy && StreamingTaxScanner.IsAsciiUpperLetters(ccy, 3);
                if (!_hasBalanceCurrency)
                {
                    _diag.Add($"{CodePrefix}-CURRENCY", TaxDiagnosticSeverity.Error, byteOffset, depth, "/AccountBalance/@currCode", "AccountBalance requires a 3-letter ISO currency code.");
                }

                _currentLeaf = LeafField.AccountBalance;
                return;
            }

            if (localName.SequenceEqual("PaymentAmnt"u8))
            {
                ReadOnlySpan<byte> ccy = TaxAttrHelper.Find(attrArena, attributes, "currCode"u8, out bool hasCcy);
                _hasPaymentCurrency = hasCcy && StreamingTaxScanner.IsAsciiUpperLetters(ccy, 3);
                if (!_hasPaymentCurrency)
                {
                    _diag.Add($"{CodePrefix}-CURRENCY", TaxDiagnosticSeverity.Error, byteOffset, depth, "/PaymentAmnt/@currCode", "PaymentAmnt requires a 3-letter ISO currency code.");
                }

                _currentLeaf = LeafField.PaymentAmnt;
                return;
            }

            if (_format == TaxFilingFormat.Cbc20)
            {
                if (localName.SequenceEqual("Total"u8))
                {
                    _currentLeaf = LeafField.RevenuesTotal;
                    return;
                }

                if (localName.SequenceEqual("ProfitOrLoss"u8))
                {
                    _currentLeaf = LeafField.ProfitOrLoss;
                    return;
                }

                if (localName.SequenceEqual("TaxPaid"u8))
                {
                    _currentLeaf = LeafField.TaxPaid;
                    return;
                }
            }

            if (depth >= 4 &&
                !localName.SequenceEqual("ReportingGroup"u8) &&
                !localName.SequenceEqual("Payment"u8) &&
                !localName.SequenceEqual("Summary"u8) &&
                !localName.SequenceEqual("Revenues"u8))
            {
                skipSubtree = true;
            }
        }
    }

    public void OnText(ReadOnlySpan<byte> utf8Text, int depth, long byteOffset)
    {
        if (_currentLeaf == LeafField.None)
            return;

        _sawLeafText = true;
        ReadOnlySpan<byte> trimmed = StreamingTaxScanner.TrimAsciiWhitespace(utf8Text);
        switch (_currentLeaf)
        {
            case LeafField.TransmittingCountry:
            case LeafField.ReceivingCountry:
                if (!StreamingTaxScanner.IsAsciiUpperLetters(trimmed, 2))
                {
                    _diag.Add($"{CodePrefix}-COUNTRY", TaxDiagnosticSeverity.Error, byteOffset, depth, "/MessageSpec", "Country code must be 2 uppercase ASCII letters.");
                }

                break;

            case LeafField.MessageType:
                if (!trimmed.SequenceEqual(_expectedMsgType.Span))
                {
                    _diag.Add($"{CodePrefix}-MSG-TYPE", TaxDiagnosticSeverity.Error, byteOffset, depth, "/MessageSpec/MessageType", $"MessageType must match {_format}.");
                }

                break;

            case LeafField.MessageRefId:
                if (trimmed.IsEmpty)
                {
                    _diag.Add($"{CodePrefix}-MSG-REF", TaxDiagnosticSeverity.Error, byteOffset, depth, "/MessageSpec/MessageRefId", "MessageRefId must be non-empty.");
                }

                break;

            case LeafField.MessageTypeIndic:
                bool validIndic = _format switch
                {
                    TaxFilingFormat.Crs30 => trimmed.SequenceEqual("CRS701"u8) || trimmed.SequenceEqual("CRS702"u8) || trimmed.SequenceEqual("CRS703"u8),
                    TaxFilingFormat.Cbc20 => trimmed.SequenceEqual("CBC401"u8) || trimmed.SequenceEqual("CBC402"u8),
                    _ => !trimmed.IsEmpty,
                };
                if (!validIndic)
                {
                    _diag.Add($"{CodePrefix}-MSG-INDIC", TaxDiagnosticSeverity.Error, byteOffset, depth, "/MessageSpec/MessageTypeIndic", "Invalid MessageTypeIndic value.");
                }

                break;

            case LeafField.ReportingPeriod:
                if (!StreamingTaxScanner.IsIsoDateUtf8(trimmed))
                {
                    _diag.Add($"{CodePrefix}-PERIOD", TaxDiagnosticSeverity.Error, byteOffset, depth, "/MessageSpec/ReportingPeriod", "ReportingPeriod must be YYYY-MM-DD.");
                }

                break;

            case LeafField.DocTypeIndic:
                if (!IsValidDocTypeIndic(trimmed))
                {
                    _diag.Add($"{CodePrefix}-DOC-TYPE", TaxDiagnosticSeverity.Error, byteOffset, depth, "/DocSpec/DocTypeIndic", "Invalid DocTypeIndic code.");
                }

                break;

            case LeafField.DocRefId:
                if (trimmed.IsEmpty)
                {
                    _diag.Add($"{CodePrefix}-DOC-REF", TaxDiagnosticSeverity.Error, byteOffset, depth, "/DocSpec/DocRefId", "DocRefId must be non-empty.");
                }

                break;

            case LeafField.AccountBalance:
            case LeafField.PaymentAmnt:
            case LeafField.RevenuesTotal:
            case LeafField.ProfitOrLoss:
            case LeafField.TaxPaid:
                if (!XmlScalar.TryParseExactDecimal(trimmed, out decimal amount))
                {
                    _diag.Add($"{CodePrefix}-DECIMAL", TaxDiagnosticSeverity.Error, byteOffset, depth, $"/{_currentLeaf}", "Amount must be a valid exact decimal.");
                }
                else
                {
                    try
                    {
                        ControlTotal = checked(ControlTotal + amount);
                        HasControlTotal = true;
                    }
                    catch (OverflowException)
                    {
                        _diag.Add($"{CodePrefix}-OVERFLOW", TaxDiagnosticSeverity.Error, byteOffset, depth, $"/{_currentLeaf}", "Control total overflowed decimal range.");
                    }
                }

                break;
        }
    }

    public void OnEndElement(int depth, long byteOffset)
    {
        if (_currentLeaf != LeafField.None && !_sawLeafText)
            OnText([], depth, byteOffset);
        _currentLeaf = LeafField.None;
        _sawLeafText = false;
        if (depth == 2)
        {
            _inMessageSpec = false;
            _inBody = false;
        }
        else if (depth == _docSpecDepth)
        {
            if (_docTypeCount == 0)
                _diag.Add($"{CodePrefix}-DOC-TYPE", TaxDiagnosticSeverity.Error, byteOffset, depth, "/DocSpec/DocTypeIndic", "DocSpec requires DocTypeIndic.");
            if (_docRefCount == 0)
                _diag.Add($"{CodePrefix}-DOC-REF", TaxDiagnosticSeverity.Error, byteOffset, depth, "/DocSpec/DocRefId", "DocSpec requires DocRefId.");
            _docSpecDepth = -1;
        }
    }

    public void OnComplete(long bytesProcessed, long elementsProcessed, int maxDepthObserved)
    {
        if (!_rootSeen)
        {
            _diag.Add($"{CodePrefix}-ROOT", TaxDiagnosticSeverity.Error, bytesProcessed, 0, "/", "Document has no root element.");
            return;
        }

        if (_rootRejected)
            return;

        if (!_messageSpecSeen)
            _diag.Add($"{CodePrefix}-HEADER", TaxDiagnosticSeverity.Error, bytesProcessed, 1, "/MessageSpec", "MessageSpec header is required.");
        if (_txCountryCount == 0)
            _diag.Add($"{CodePrefix}-COUNTRY", TaxDiagnosticSeverity.Error, bytesProcessed, 2, "/MessageSpec/TransmittingCountry", "TransmittingCountry is required.");
        if (_rxCountryCount == 0)
            _diag.Add($"{CodePrefix}-COUNTRY", TaxDiagnosticSeverity.Error, bytesProcessed, 2, "/MessageSpec/ReceivingCountry", "ReceivingCountry is required.");
        if (_msgTypeCount == 0)
            _diag.Add($"{CodePrefix}-MSG-TYPE", TaxDiagnosticSeverity.Error, bytesProcessed, 2, "/MessageSpec/MessageType", "MessageType is required.");
        if (_msgRefCount == 0)
            _diag.Add($"{CodePrefix}-MSG-REF", TaxDiagnosticSeverity.Error, bytesProcessed, 2, "/MessageSpec/MessageRefId", "MessageRefId is required.");
        if (_reportingPeriodCount == 0)
            _diag.Add($"{CodePrefix}-PERIOD", TaxDiagnosticSeverity.Error, bytesProcessed, 2, "/MessageSpec/ReportingPeriod", "ReportingPeriod is required.");
        if (_format is TaxFilingFormat.Crs30 or TaxFilingFormat.Cbc20 && _msgTypeIndicCount == 0)
            _diag.Add($"{CodePrefix}-MSG-INDIC", TaxDiagnosticSeverity.Error, bytesProcessed, 2, "/MessageSpec/MessageTypeIndic", "MessageTypeIndic is required.");
        if (_bodyCount == 0)
            _diag.Add($"{CodePrefix}-BODY", TaxDiagnosticSeverity.Error, bytesProcessed, 1, "/", "At least one reporting body element is required.");
    }

    private void CheckSingle(ref int counter, string fieldName, long byteOffset, int depth)
    {
        counter++;
        if (counter > 1)
        {
            _diag.Add($"{CodePrefix}-DUP-FIELD", TaxDiagnosticSeverity.Error, byteOffset, depth, $"/{fieldName}", $"Duplicate '{fieldName}' element is not allowed.");
        }
    }

    private static bool IsValidDocTypeIndic(ReadOnlySpan<byte> value) =>
        value.SequenceEqual("OECD0"u8) ||
        value.SequenceEqual("OECD1"u8) ||
        value.SequenceEqual("OECD2"u8) ||
        value.SequenceEqual("OECD3"u8) ||
        value.SequenceEqual("OECD10"u8) ||
        value.SequenceEqual("OECD11"u8) ||
        value.SequenceEqual("OECD12"u8) ||
        value.SequenceEqual("OECD13"u8) ||
        value.SequenceEqual("FATCA1"u8) ||
        value.SequenceEqual("FATCA2"u8) ||
        value.SequenceEqual("FATCA3"u8) ||
        value.SequenceEqual("FATCA4"u8) ||
        value.SequenceEqual("FATCA11"u8) ||
        value.SequenceEqual("FATCA12"u8) ||
        value.SequenceEqual("FATCA13"u8) ||
        value.SequenceEqual("FATCA14"u8);
}

internal sealed class Saft20Handler : IStreamingTaxHandler
{
    private enum LeafField : byte
    {
        None = 0,
        AuditFileVersion,
        AuditFileCountry,
        DefaultCurrencyCode,
        NumberOfEntries,
        TotalDebit,
        TotalCredit,
        LineDebitAmount,
        LineCreditAmount,
    }

    private readonly TaxDiagnosticCollector _diag;
    private bool _rootSeen;
    private bool _rootRejected;
    private int _headerCount;
    private bool _inHeader;
    private int _versionCount;
    private int _countryCount;
    private int _currencyCount;
    private int _glEntriesCount;
    private bool _inGlEntries;
    private int _numEntriesCount;
    private int _totalDebitCount;
    private int _totalCreditCount;
    private bool _inDebitAmount;
    private bool _inCreditAmount;
    private LeafField _currentLeaf;
    private bool _sawLeafText;

    private long? _declaredEntries;
    private decimal? _declaredDebit;
    private decimal? _declaredCredit;
    private decimal _observedDebit;
    private decimal _observedCredit;
    private bool _sumsValid = true;

    internal string? SchemaVersion { get; private set; }
    internal long RecordCount { get; private set; }
    internal decimal DebitTotal => _observedDebit;
    internal decimal CreditTotal => _observedCredit;

    internal Saft20Handler(TaxDiagnosticCollector diag)
    {
        _diag = diag;
    }

    public void OnStartElement(
        ReadOnlySpan<byte> namespaceUri,
        ReadOnlySpan<byte> localName,
        int depth,
        long byteOffset,
        ReadOnlySpan<byte> attrArena,
        ReadOnlySpan<StreamingAttributeSlot> attributes,
        out bool skipSubtree)
    {
        skipSubtree = false;
        _currentLeaf = LeafField.None;
        _sawLeafText = false;

        if (depth == 1)
        {
            _rootSeen = true;
            if (!localName.SequenceEqual("AuditFile"u8) || !namespaceUri.SequenceEqual("urn:OECD:StandardAuditFile-Tax:2.00"u8))
            {
                _diag.Add("SAFT-ROOT", TaxDiagnosticSeverity.Error, byteOffset, depth, "/", "Expected AuditFile root in urn:OECD:StandardAuditFile-Tax:2.00 namespace.");
                _rootRejected = true;
                skipSubtree = true;
            }

            return;
        }

        if (_rootRejected)
        {
            skipSubtree = true;
            return;
        }

        if (depth == 2)
        {
            if (localName.SequenceEqual("Header"u8))
            {
                _headerCount++;
                if (_headerCount > 1)
                {
                    _diag.Add("SAFT-DUP-HEADER", TaxDiagnosticSeverity.Error, byteOffset, depth, "/AuditFile/Header", "Duplicate Header element is not allowed.");
                    skipSubtree = true;
                    return;
                }

                _inHeader = true;
                return;
            }

            if (localName.SequenceEqual("GeneralLedgerEntries"u8))
            {
                _glEntriesCount++;
                if (_glEntriesCount > 1)
                {
                    _diag.Add("SAFT-DUP-HEADER", TaxDiagnosticSeverity.Error, byteOffset, depth, "/AuditFile/GeneralLedgerEntries", "Duplicate GeneralLedgerEntries element is not allowed.");
                    skipSubtree = true;
                    return;
                }

                _inGlEntries = true;
                return;
            }

            // Skip MasterFiles/SourceDocuments/unknown extensions cleanly in O(1) state.
            skipSubtree = true;
            return;
        }

        if (_inHeader && depth == 3)
        {
            if (localName.SequenceEqual("AuditFileVersion"u8))
            {
                CheckSingle(ref _versionCount, "AuditFileVersion", byteOffset, depth);
                _currentLeaf = LeafField.AuditFileVersion;
            }
            else if (localName.SequenceEqual("AuditFileCountry"u8))
            {
                CheckSingle(ref _countryCount, "AuditFileCountry", byteOffset, depth);
                _currentLeaf = LeafField.AuditFileCountry;
            }
            else if (localName.SequenceEqual("DefaultCurrencyCode"u8))
            {
                CheckSingle(ref _currencyCount, "DefaultCurrencyCode", byteOffset, depth);
                _currentLeaf = LeafField.DefaultCurrencyCode;
            }
            else
            {
                skipSubtree = true;
            }

            return;
        }

        if (_inGlEntries)
        {
            if (depth == 3)
            {
                if (localName.SequenceEqual("NumberOfEntries"u8))
                {
                    CheckSingle(ref _numEntriesCount, "NumberOfEntries", byteOffset, depth);
                    _currentLeaf = LeafField.NumberOfEntries;
                }
                else if (localName.SequenceEqual("TotalDebit"u8))
                {
                    CheckSingle(ref _totalDebitCount, "TotalDebit", byteOffset, depth);
                    _currentLeaf = LeafField.TotalDebit;
                }
                else if (localName.SequenceEqual("TotalCredit"u8))
                {
                    CheckSingle(ref _totalCreditCount, "TotalCredit", byteOffset, depth);
                    _currentLeaf = LeafField.TotalCredit;
                }
                else if (!localName.SequenceEqual("Journal"u8))
                {
                    skipSubtree = true;
                }

                return;
            }

            if (depth == 4)
            {
                if (localName.SequenceEqual("Transaction"u8))
                {
                    RecordCount++;
                }
                else
                {
                    skipSubtree = true;
                }

                return;
            }

            if (depth == 5)
            {
                if (!localName.SequenceEqual("Line"u8))
                    skipSubtree = true;
                return;
            }

            if (depth == 6)
            {
                if (localName.SequenceEqual("DebitAmount"u8))
                    _inDebitAmount = true;
                else if (localName.SequenceEqual("CreditAmount"u8))
                    _inCreditAmount = true;
                else
                    skipSubtree = true;
                return;
            }

            if (depth == 7)
            {
                if (localName.SequenceEqual("Amount"u8))
                {
                    if (_inDebitAmount)
                        _currentLeaf = LeafField.LineDebitAmount;
                    else if (_inCreditAmount)
                        _currentLeaf = LeafField.LineCreditAmount;
                }
                else
                {
                    skipSubtree = true;
                }
            }
        }
    }

    public void OnText(ReadOnlySpan<byte> utf8Text, int depth, long byteOffset)
    {
        if (_currentLeaf == LeafField.None)
            return;

        _sawLeafText = true;
        ReadOnlySpan<byte> trimmed = StreamingTaxScanner.TrimAsciiWhitespace(utf8Text);
        switch (_currentLeaf)
        {
            case LeafField.AuditFileVersion:
                SchemaVersion = Encoding.UTF8.GetString(trimmed);
                if (!trimmed.SequenceEqual("2.00"u8) && !trimmed.SequenceEqual("2.0"u8))
                {
                    _diag.Add("SAFT-VERSION", TaxDiagnosticSeverity.Error, byteOffset, depth, "/Header/AuditFileVersion", "Expected SAF-T version 2.00.");
                }

                break;

            case LeafField.AuditFileCountry:
                if (!StreamingTaxScanner.IsAsciiUpperLetters(trimmed, 2))
                    _diag.Add("SAFT-COUNTRY", TaxDiagnosticSeverity.Error, byteOffset, depth, "/Header/AuditFileCountry", "AuditFileCountry must be 2 uppercase letters.");
                break;

            case LeafField.DefaultCurrencyCode:
                if (!StreamingTaxScanner.IsAsciiUpperLetters(trimmed, 3))
                    _diag.Add("SAFT-CURRENCY", TaxDiagnosticSeverity.Error, byteOffset, depth, "/Header/DefaultCurrencyCode", "DefaultCurrencyCode must be 3 uppercase ISO 4217 letters.");
                break;

            case LeafField.NumberOfEntries:
                if (!StreamingTaxScanner.TryParseLongUtf8(trimmed, out long count) || count < 0)
                    _diag.Add("SAFT-COUNT", TaxDiagnosticSeverity.Error, byteOffset, depth, "/GeneralLedgerEntries/NumberOfEntries", "NumberOfEntries must be a non-negative integer.");
                else
                    _declaredEntries = count;
                break;

            case LeafField.TotalDebit:
                if (!XmlScalar.TryParseExactDecimal(trimmed, out decimal td))
                    _diag.Add("SAFT-DECIMAL", TaxDiagnosticSeverity.Error, byteOffset, depth, "/GeneralLedgerEntries/TotalDebit", "TotalDebit must be a valid exact decimal.");
                else
                    _declaredDebit = td;
                break;

            case LeafField.TotalCredit:
                if (!XmlScalar.TryParseExactDecimal(trimmed, out decimal tc))
                    _diag.Add("SAFT-DECIMAL", TaxDiagnosticSeverity.Error, byteOffset, depth, "/GeneralLedgerEntries/TotalCredit", "TotalCredit must be a valid exact decimal.");
                else
                    _declaredCredit = tc;
                break;

            case LeafField.LineDebitAmount:
                if (!XmlScalar.TryParseExactDecimal(trimmed, out decimal ld))
                {
                    _diag.Add("SAFT-DECIMAL", TaxDiagnosticSeverity.Error, byteOffset, depth, "/Line/DebitAmount/Amount", "Debit Amount must be a valid exact decimal.");
                    _sumsValid = false;
                }
                else
                {
                    try
                    {
                        _observedDebit = checked(_observedDebit + ld);
                    }
                    catch (OverflowException)
                    {
                        _diag.Add("SAFT-OVERFLOW", TaxDiagnosticSeverity.Error, byteOffset, depth, "/Line/DebitAmount/Amount", "Debit sum overflowed decimal range.");
                        _sumsValid = false;
                    }
                }

                break;

            case LeafField.LineCreditAmount:
                if (!XmlScalar.TryParseExactDecimal(trimmed, out decimal lc))
                {
                    _diag.Add("SAFT-DECIMAL", TaxDiagnosticSeverity.Error, byteOffset, depth, "/Line/CreditAmount/Amount", "Credit Amount must be a valid exact decimal.");
                    _sumsValid = false;
                }
                else
                {
                    try
                    {
                        _observedCredit = checked(_observedCredit + lc);
                    }
                    catch (OverflowException)
                    {
                        _diag.Add("SAFT-OVERFLOW", TaxDiagnosticSeverity.Error, byteOffset, depth, "/Line/CreditAmount/Amount", "Credit sum overflowed decimal range.");
                        _sumsValid = false;
                    }
                }

                break;
        }
    }

    public void OnEndElement(int depth, long byteOffset)
    {
        if (_currentLeaf != LeafField.None && !_sawLeafText)
            OnText([], depth, byteOffset);
        _currentLeaf = LeafField.None;
        _sawLeafText = false;
        if (depth == 2)
        {
            _inHeader = false;
            _inGlEntries = false;
        }
        else if (depth == 6)
        {
            _inDebitAmount = false;
            _inCreditAmount = false;
        }
    }

    public void OnComplete(long bytesProcessed, long elementsProcessed, int maxDepthObserved)
    {
        if (!_rootSeen)
        {
            _diag.Add("SAFT-ROOT", TaxDiagnosticSeverity.Error, bytesProcessed, 0, "/", "Document has no root element.");
            return;
        }

        if (_rootRejected)
            return;

        if (_headerCount == 0)
            _diag.Add("SAFT-HEADER", TaxDiagnosticSeverity.Error, bytesProcessed, 1, "/AuditFile/Header", "SAF-T Header is required.");
        if (_versionCount == 0)
            _diag.Add("SAFT-VERSION", TaxDiagnosticSeverity.Error, bytesProcessed, 2, "/Header/AuditFileVersion", "AuditFileVersion is required.");
        if (_glEntriesCount == 0)
            _diag.Add("SAFT-GL-MISSING", TaxDiagnosticSeverity.Error, bytesProcessed, 1, "/AuditFile/GeneralLedgerEntries", "GeneralLedgerEntries is required.");
        if (_numEntriesCount == 0)
            _diag.Add("SAFT-ENTRY-COUNT", TaxDiagnosticSeverity.Error, bytesProcessed, 2, "/GeneralLedgerEntries/NumberOfEntries", "NumberOfEntries is required.");
        if (_totalDebitCount == 0)
            _diag.Add("SAFT-DEBIT-TOTAL", TaxDiagnosticSeverity.Error, bytesProcessed, 2, "/GeneralLedgerEntries/TotalDebit", "TotalDebit is required.");
        if (_totalCreditCount == 0)
            _diag.Add("SAFT-CREDIT-TOTAL", TaxDiagnosticSeverity.Error, bytesProcessed, 2, "/GeneralLedgerEntries/TotalCredit", "TotalCredit is required.");

        if (_declaredEntries is long expectedCount && expectedCount != RecordCount)
        {
            _diag.Add("SAFT-ENTRY-COUNT", TaxDiagnosticSeverity.Error, bytesProcessed, 2, "/GeneralLedgerEntries/NumberOfEntries",
                string.Create(CultureInfo.InvariantCulture, $"Declared NumberOfEntries ({expectedCount}) does not match observed Transaction count ({RecordCount})."));
        }

        if (_sumsValid && _declaredDebit is decimal dd && dd != _observedDebit)
        {
            _diag.Add("SAFT-DEBIT-TOTAL", TaxDiagnosticSeverity.Error, bytesProcessed, 2, "/GeneralLedgerEntries/TotalDebit",
                string.Create(CultureInfo.InvariantCulture, $"Declared TotalDebit {dd:F2} does not equal summed debits {_observedDebit:F2}."));
        }

        if (_sumsValid && _declaredCredit is decimal dc && dc != _observedCredit)
        {
            _diag.Add("SAFT-CREDIT-TOTAL", TaxDiagnosticSeverity.Error, bytesProcessed, 2, "/GeneralLedgerEntries/TotalCredit",
                string.Create(CultureInfo.InvariantCulture, $"Declared TotalCredit {dc:F2} does not equal summed credits {_observedCredit:F2}."));
        }

        if (_sumsValid && _observedDebit != _observedCredit)
        {
            _diag.Add("SAFT-UNBALANCED", TaxDiagnosticSeverity.Error, bytesProcessed, 2, "/GeneralLedgerEntries",
                string.Create(CultureInfo.InvariantCulture, $"SAF-T journal entries do not balance: debit {_observedDebit:F2} != credit {_observedCredit:F2}."));
        }
    }

    private void CheckSingle(ref int counter, string fieldName, long byteOffset, int depth)
    {
        counter++;
        if (counter > 1)
            _diag.Add("SAFT-DUP-FIELD", TaxDiagnosticSeverity.Error, byteOffset, depth, $"/{fieldName}", $"Duplicate '{fieldName}' element is not allowed.");
    }
}

internal sealed class IrsMefManifestHandler : IStreamingTaxHandler
{
    private enum LeafField : byte
    {
        None = 0,
        SubmissionId,
        Efin,
        TaxYr,
        GovernmentCd,
        FederalSubmissionTypeCd,
    }

    private readonly TaxDiagnosticCollector _diag;
    private bool _rootSeen;
    private bool _rootRejected;
    private int _subIdCount;
    private int _efinCount;
    private int _taxYrCount;
    private int _govCdCount;
    private int _subTypeCount;
    private LeafField _currentLeaf;
    private bool _sawLeafText;

    internal string? SubmissionId { get; private set; }
    internal long RecordCount { get; private set; }

    internal IrsMefManifestHandler(TaxDiagnosticCollector diag)
    {
        _diag = diag;
    }

    public void OnStartElement(
        ReadOnlySpan<byte> namespaceUri,
        ReadOnlySpan<byte> localName,
        int depth,
        long byteOffset,
        ReadOnlySpan<byte> attrArena,
        ReadOnlySpan<StreamingAttributeSlot> attributes,
        out bool skipSubtree)
    {
        skipSubtree = false;
        _currentLeaf = LeafField.None;
        _sawLeafText = false;

        if (depth == 1)
        {
            _rootSeen = true;
            if (!localName.SequenceEqual("IRSSubmissionManifest"u8) || !namespaceUri.SequenceEqual("http://www.irs.gov/efile"u8))
            {
                _diag.Add("MEF-ROOT", TaxDiagnosticSeverity.Error, byteOffset, depth, "/", "Expected IRSSubmissionManifest root in http://www.irs.gov/efile namespace.");
                _rootRejected = true;
                skipSubtree = true;
                return;
            }

            RecordCount = 1;
            return;
        }

        if (_rootRejected)
        {
            skipSubtree = true;
            return;
        }

        if (depth == 2)
        {
            if (localName.SequenceEqual("SubmissionId"u8))
            {
                CheckSingle(ref _subIdCount, "SubmissionId", byteOffset, depth);
                _currentLeaf = LeafField.SubmissionId;
            }
            else if (localName.SequenceEqual("EFIN"u8))
            {
                CheckSingle(ref _efinCount, "EFIN", byteOffset, depth);
                _currentLeaf = LeafField.Efin;
            }
            else if (localName.SequenceEqual("TaxYr"u8))
            {
                CheckSingle(ref _taxYrCount, "TaxYr", byteOffset, depth);
                _currentLeaf = LeafField.TaxYr;
            }
            else if (localName.SequenceEqual("GovernmentCd"u8))
            {
                CheckSingle(ref _govCdCount, "GovernmentCd", byteOffset, depth);
                _currentLeaf = LeafField.GovernmentCd;
            }
            else if (localName.SequenceEqual("FederalSubmissionTypeCd"u8) || localName.SequenceEqual("SubmissionTypeCd"u8))
            {
                CheckSingle(ref _subTypeCount, "SubmissionTypeCd", byteOffset, depth);
                _currentLeaf = LeafField.FederalSubmissionTypeCd;
            }
            else
            {
                skipSubtree = true;
            }
        }
    }

    public void OnText(ReadOnlySpan<byte> utf8Text, int depth, long byteOffset)
    {
        if (_currentLeaf == LeafField.None)
            return;

        _sawLeafText = true;
        ReadOnlySpan<byte> trimmed = StreamingTaxScanner.TrimAsciiWhitespace(utf8Text);
        switch (_currentLeaf)
        {
            case LeafField.SubmissionId:
                SubmissionId = Encoding.UTF8.GetString(trimmed);
                if (!StreamingTaxScanner.IsAsciiDigits(trimmed, 20))
                    _diag.Add("MEF-SUB-ID", TaxDiagnosticSeverity.Error, byteOffset, depth, "/SubmissionId", "IRS MeF SubmissionId must be exactly 20 ASCII digits.");
                break;

            case LeafField.Efin:
                if (!StreamingTaxScanner.IsAsciiDigits(trimmed, 6))
                    _diag.Add("MEF-EFIN", TaxDiagnosticSeverity.Error, byteOffset, depth, "/EFIN", "IRS MeF EFIN must be exactly 6 ASCII digits.");
                break;

            case LeafField.TaxYr:
                if (!StreamingTaxScanner.IsAsciiDigits(trimmed, 4) || trimmed[0] == (byte)'0')
                    _diag.Add("MEF-TAX-YR", TaxDiagnosticSeverity.Error, byteOffset, depth, "/TaxYr", "IRS MeF TaxYr must be a 4-digit year (1000-9999).");
                break;

            case LeafField.GovernmentCd:
                if (trimmed.IsEmpty)
                    _diag.Add("MEF-GOV-CD", TaxDiagnosticSeverity.Error, byteOffset, depth, "/GovernmentCd", "GovernmentCd must be non-empty.");
                break;

            case LeafField.FederalSubmissionTypeCd:
                if (trimmed.IsEmpty)
                    _diag.Add("MEF-SUB-TYPE", TaxDiagnosticSeverity.Error, byteOffset, depth, "/FederalSubmissionTypeCd", "SubmissionTypeCd must be non-empty.");
                break;
        }
    }

    public void OnEndElement(int depth, long byteOffset)
    {
        if (_currentLeaf != LeafField.None && !_sawLeafText)
            OnText([], depth, byteOffset);
        _currentLeaf = LeafField.None;
        _sawLeafText = false;
    }

    public void OnComplete(long bytesProcessed, long elementsProcessed, int maxDepthObserved)
    {
        if (!_rootSeen)
        {
            _diag.Add("MEF-ROOT", TaxDiagnosticSeverity.Error, bytesProcessed, 0, "/", "Manifest has no root element.");
            return;
        }

        if (_rootRejected)
            return;

        if (_subIdCount == 0)
            _diag.Add("MEF-SUB-ID", TaxDiagnosticSeverity.Error, bytesProcessed, 2, "/SubmissionId", "SubmissionId is required.");
        if (_efinCount == 0)
            _diag.Add("MEF-EFIN", TaxDiagnosticSeverity.Error, bytesProcessed, 2, "/EFIN", "EFIN is required.");
        if (_taxYrCount == 0)
            _diag.Add("MEF-TAX-YR", TaxDiagnosticSeverity.Error, bytesProcessed, 2, "/TaxYr", "TaxYr is required.");
    }

    private void CheckSingle(ref int counter, string fieldName, long byteOffset, int depth)
    {
        counter++;
        if (counter > 1)
            _diag.Add("MEF-DUP-FIELD", TaxDiagnosticSeverity.Error, byteOffset, depth, $"/{fieldName}", $"Duplicate '{fieldName}' element is not allowed.");
    }
}

internal sealed class WellFormedOnlyHandler : IStreamingTaxHandler
{
    public void OnStartElement(ReadOnlySpan<byte> namespaceUri, ReadOnlySpan<byte> localName, int depth, long byteOffset, ReadOnlySpan<byte> attrArena, ReadOnlySpan<StreamingAttributeSlot> attributes, out bool skipSubtree)
    {
        skipSubtree = false;
    }

    public void OnText(ReadOnlySpan<byte> utf8Text, int depth, long byteOffset) { }

    public void OnEndElement(int depth, long byteOffset) { }

    public void OnComplete(long bytesProcessed, long elementsProcessed, int maxDepthObserved) { }
}

/// <summary>Streaming O(depth) validator for OECD CRS v3.0 (explicitly rejecting legacy v2.0 and v1.0 payloads).</summary>
public static class CrsV3Validator
{
    /// <summary>Validates a CRS v3.0 UTF-8 XML stream in O(depth) memory.</summary>
    public static TaxFilingValidationResult Validate(Stream utf8Stream, TaxFilingValidationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(utf8Stream);
        TaxFilingValidationOptions effective = options ?? new TaxFilingValidationOptions();
        effective.Validate();
        var diag = new TaxDiagnosticCollector(effective.MaxDiagnostics);
        var handler = new OecdExchangeHandler(TaxFilingFormat.Crs30, "CRS_OECD"u8.ToArray(), "urn:oecd:ties:crs:v3"u8.ToArray(), "urn:oecd:ties:crs:v2"u8.ToArray(), "urn:oecd:ties:crs:v1"u8.ToArray(), "CrsBody"u8.ToArray(), "CRS"u8.ToArray(), "3."u8.ToArray(), diag);
        (long bytes, long elements, int maxDepth) = StreamingTaxScanner.RunStream(utf8Stream, effective, diag, handler);
        return new TaxFilingValidationResult(TaxFilingFormat.Crs30, handler.SchemaVersion, diag.Diagnostics, bytes, elements, handler.RecordCount, maxDepth, diag.Truncated, handler.HasControlTotal ? handler.ControlTotal : null);
    }

    /// <summary>Validates a CRS v3.0 UTF-8 XML span in O(depth) memory.</summary>
    public static TaxFilingValidationResult Validate(ReadOnlySpan<byte> utf8Xml, TaxFilingValidationOptions? options = null)
    {
        TaxFilingValidationOptions effective = options ?? new TaxFilingValidationOptions();
        effective.Validate();
        var diag = new TaxDiagnosticCollector(effective.MaxDiagnostics);
        var handler = new OecdExchangeHandler(TaxFilingFormat.Crs30, "CRS_OECD"u8.ToArray(), "urn:oecd:ties:crs:v3"u8.ToArray(), "urn:oecd:ties:crs:v2"u8.ToArray(), "urn:oecd:ties:crs:v1"u8.ToArray(), "CrsBody"u8.ToArray(), "CRS"u8.ToArray(), "3."u8.ToArray(), diag);
        (long bytes, long elements, int maxDepth) = StreamingTaxScanner.RunSpan(utf8Xml, effective, diag, handler);
        return new TaxFilingValidationResult(TaxFilingFormat.Crs30, handler.SchemaVersion, diag.Diagnostics, bytes, elements, handler.RecordCount, maxDepth, diag.Truncated, handler.HasControlTotal ? handler.ControlTotal : null);
    }

    /// <summary>Validates a CRS v3.0 XML string in O(depth) memory.</summary>
    public static TaxFilingValidationResult Validate(string xml, TaxFilingValidationOptions? options = null)
    {
        if (!TaxAttrHelper.TryEncodeStrictUtf8(xml, TaxFilingFormat.Crs30, schemaVersion: null, options, out byte[] utf8, out TaxFilingValidationResult? err))
            return err!;
        return Validate(utf8, options);
    }
}

/// <summary>Streaming O(depth) validator for IRS FATCA XML Schema v2.0.1.</summary>
public static class Fatca201Validator
{
    /// <summary>Validates a FATCA v2.0.1 UTF-8 XML stream in O(depth) memory.</summary>
    public static TaxFilingValidationResult Validate(Stream utf8Stream, TaxFilingValidationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(utf8Stream);
        TaxFilingValidationOptions effective = options ?? new TaxFilingValidationOptions();
        effective.Validate();
        var diag = new TaxDiagnosticCollector(effective.MaxDiagnostics);
        var handler = new OecdExchangeHandler(TaxFilingFormat.Fatca201, "FATCA_OECD"u8.ToArray(), "urn:oecd:ties:fatca:v2"u8.ToArray(), ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty, "FATCA"u8.ToArray(), "FATCA"u8.ToArray(), "2."u8.ToArray(), diag);
        (long bytes, long elements, int maxDepth) = StreamingTaxScanner.RunStream(utf8Stream, effective, diag, handler);
        return new TaxFilingValidationResult(TaxFilingFormat.Fatca201, handler.SchemaVersion, diag.Diagnostics, bytes, elements, handler.RecordCount, maxDepth, diag.Truncated, handler.HasControlTotal ? handler.ControlTotal : null);
    }

    /// <summary>Validates a FATCA v2.0.1 UTF-8 XML span in O(depth) memory.</summary>
    public static TaxFilingValidationResult Validate(ReadOnlySpan<byte> utf8Xml, TaxFilingValidationOptions? options = null)
    {
        TaxFilingValidationOptions effective = options ?? new TaxFilingValidationOptions();
        effective.Validate();
        var diag = new TaxDiagnosticCollector(effective.MaxDiagnostics);
        var handler = new OecdExchangeHandler(TaxFilingFormat.Fatca201, "FATCA_OECD"u8.ToArray(), "urn:oecd:ties:fatca:v2"u8.ToArray(), ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty, "FATCA"u8.ToArray(), "FATCA"u8.ToArray(), "2."u8.ToArray(), diag);
        (long bytes, long elements, int maxDepth) = StreamingTaxScanner.RunSpan(utf8Xml, effective, diag, handler);
        return new TaxFilingValidationResult(TaxFilingFormat.Fatca201, handler.SchemaVersion, diag.Diagnostics, bytes, elements, handler.RecordCount, maxDepth, diag.Truncated, handler.HasControlTotal ? handler.ControlTotal : null);
    }

    /// <summary>Validates a FATCA v2.0.1 XML string in O(depth) memory.</summary>
    public static TaxFilingValidationResult Validate(string xml, TaxFilingValidationOptions? options = null)
    {
        if (!TaxAttrHelper.TryEncodeStrictUtf8(xml, TaxFilingFormat.Fatca201, schemaVersion: null, options, out byte[] utf8, out TaxFilingValidationResult? err))
            return err!;
        return Validate(utf8, options);
    }
}

/// <summary>Streaming O(depth) validator for OECD Country-by-Country Reporting v2.0 (rejecting legacy v1.0).</summary>
public static class CbcV2Validator
{
    /// <summary>Validates a CbC v2.0 UTF-8 XML stream in O(depth) memory.</summary>
    public static TaxFilingValidationResult Validate(Stream utf8Stream, TaxFilingValidationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(utf8Stream);
        TaxFilingValidationOptions effective = options ?? new TaxFilingValidationOptions();
        effective.Validate();
        var diag = new TaxDiagnosticCollector(effective.MaxDiagnostics);
        var handler = new OecdExchangeHandler(TaxFilingFormat.Cbc20, "CBC_OECD"u8.ToArray(), "urn:oecd:ties:cbc:v2"u8.ToArray(), "urn:oecd:ties:cbc:v1"u8.ToArray(), ReadOnlyMemory<byte>.Empty, "CbcBody"u8.ToArray(), "CBC"u8.ToArray(), "2."u8.ToArray(), diag);
        (long bytes, long elements, int maxDepth) = StreamingTaxScanner.RunStream(utf8Stream, effective, diag, handler);
        return new TaxFilingValidationResult(TaxFilingFormat.Cbc20, handler.SchemaVersion, diag.Diagnostics, bytes, elements, handler.RecordCount, maxDepth, diag.Truncated, handler.HasControlTotal ? handler.ControlTotal : null);
    }

    /// <summary>Validates a CbC v2.0 UTF-8 XML span in O(depth) memory.</summary>
    public static TaxFilingValidationResult Validate(ReadOnlySpan<byte> utf8Xml, TaxFilingValidationOptions? options = null)
    {
        TaxFilingValidationOptions effective = options ?? new TaxFilingValidationOptions();
        effective.Validate();
        var diag = new TaxDiagnosticCollector(effective.MaxDiagnostics);
        var handler = new OecdExchangeHandler(TaxFilingFormat.Cbc20, "CBC_OECD"u8.ToArray(), "urn:oecd:ties:cbc:v2"u8.ToArray(), "urn:oecd:ties:cbc:v1"u8.ToArray(), ReadOnlyMemory<byte>.Empty, "CbcBody"u8.ToArray(), "CBC"u8.ToArray(), "2."u8.ToArray(), diag);
        (long bytes, long elements, int maxDepth) = StreamingTaxScanner.RunSpan(utf8Xml, effective, diag, handler);
        return new TaxFilingValidationResult(TaxFilingFormat.Cbc20, handler.SchemaVersion, diag.Diagnostics, bytes, elements, handler.RecordCount, maxDepth, diag.Truncated, handler.HasControlTotal ? handler.ControlTotal : null);
    }

    /// <summary>Validates a CbC v2.0 XML string in O(depth) memory.</summary>
    public static TaxFilingValidationResult Validate(string xml, TaxFilingValidationOptions? options = null)
    {
        if (!TaxAttrHelper.TryEncodeStrictUtf8(xml, TaxFilingFormat.Cbc20, schemaVersion: null, options, out byte[] utf8, out TaxFilingValidationResult? err))
            return err!;
        return Validate(utf8, options);
    }
}

/// <summary>Streaming O(depth) validator for OECD SAF-T 2.0 audit files with exact decimal journal reconciliation.</summary>
public static class Saft20Validator
{
    /// <summary>Validates a SAF-T 2.0 UTF-8 XML stream in O(depth) memory.</summary>
    public static TaxFilingValidationResult Validate(Stream utf8Stream, TaxFilingValidationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(utf8Stream);
        TaxFilingValidationOptions effective = options ?? new TaxFilingValidationOptions();
        effective.Validate();
        var diag = new TaxDiagnosticCollector(effective.MaxDiagnostics);
        var handler = new Saft20Handler(diag);
        (long bytes, long elements, int maxDepth) = StreamingTaxScanner.RunStream(utf8Stream, effective, diag, handler);
        return new TaxFilingValidationResult(TaxFilingFormat.Saft20, handler.SchemaVersion, diag.Diagnostics, bytes, elements, handler.RecordCount, maxDepth, diag.Truncated, debitTotal: handler.DebitTotal, creditTotal: handler.CreditTotal);
    }

    /// <summary>Validates a SAF-T 2.0 UTF-8 XML span in O(depth) memory.</summary>
    public static TaxFilingValidationResult Validate(ReadOnlySpan<byte> utf8Xml, TaxFilingValidationOptions? options = null)
    {
        TaxFilingValidationOptions effective = options ?? new TaxFilingValidationOptions();
        effective.Validate();
        var diag = new TaxDiagnosticCollector(effective.MaxDiagnostics);
        var handler = new Saft20Handler(diag);
        (long bytes, long elements, int maxDepth) = StreamingTaxScanner.RunSpan(utf8Xml, effective, diag, handler);
        return new TaxFilingValidationResult(TaxFilingFormat.Saft20, handler.SchemaVersion, diag.Diagnostics, bytes, elements, handler.RecordCount, maxDepth, diag.Truncated, debitTotal: handler.DebitTotal, creditTotal: handler.CreditTotal);
    }

    /// <summary>Validates a SAF-T 2.0 XML string in O(depth) memory.</summary>
    public static TaxFilingValidationResult Validate(string xml, TaxFilingValidationOptions? options = null)
    {
        if (!TaxAttrHelper.TryEncodeStrictUtf8(xml, TaxFilingFormat.Saft20, schemaVersion: null, options, out byte[] utf8, out TaxFilingValidationResult? err))
            return err!;
        return Validate(utf8, options);
    }
}

/// <summary>Streaming IRS MeF submission manifest and guarded ZIP package validator.</summary>
public static class IrsMefValidator
{
    /// <summary>Validates an IRS MeF submission manifest UTF-8 XML stream in O(depth) memory.</summary>
    public static TaxFilingValidationResult ValidateManifest(Stream utf8Stream, TaxFilingValidationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(utf8Stream);
        TaxFilingValidationOptions effective = options ?? new TaxFilingValidationOptions();
        effective.Validate();
        var diag = new TaxDiagnosticCollector(effective.MaxDiagnostics);
        var handler = new IrsMefManifestHandler(diag);
        (long bytes, long elements, int maxDepth) = StreamingTaxScanner.RunStream(utf8Stream, effective, diag, handler);
        return new TaxFilingValidationResult(TaxFilingFormat.IrsMef, "MeF", diag.Diagnostics, bytes, elements, handler.RecordCount, maxDepth, diag.Truncated, submissionId: handler.SubmissionId);
    }

    /// <summary>Validates an IRS MeF submission manifest UTF-8 XML span in O(depth) memory.</summary>
    public static TaxFilingValidationResult ValidateManifest(ReadOnlySpan<byte> utf8Xml, TaxFilingValidationOptions? options = null)
    {
        TaxFilingValidationOptions effective = options ?? new TaxFilingValidationOptions();
        effective.Validate();
        var diag = new TaxDiagnosticCollector(effective.MaxDiagnostics);
        var handler = new IrsMefManifestHandler(diag);
        (long bytes, long elements, int maxDepth) = StreamingTaxScanner.RunSpan(utf8Xml, effective, diag, handler);
        return new TaxFilingValidationResult(TaxFilingFormat.IrsMef, "MeF", diag.Diagnostics, bytes, elements, handler.RecordCount, maxDepth, diag.Truncated, submissionId: handler.SubmissionId);
    }

    /// <summary>Validates an IRS MeF submission manifest XML string in O(depth) memory.</summary>
    public static TaxFilingValidationResult ValidateManifest(string xml, TaxFilingValidationOptions? options = null)
    {
        if (!TaxAttrHelper.TryEncodeStrictUtf8(xml, TaxFilingFormat.IrsMef, schemaVersion: "MeF", options, out byte[] utf8, out TaxFilingValidationResult? err))
            return err!;
        return ValidateManifest(utf8, options);
    }

    /// <summary>Validates an IRS MeF submission ZIP package using <see cref="XmlZipPackageReader"/> with bomb, zip-slip, duplicate, and symlink guards.</summary>
    public static TaxFilingValidationResult ValidateSubmissionZip(Stream zipStream, TaxFilingValidationOptions? options = null, bool leaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(zipStream);
        TaxFilingValidationOptions effective = options ?? new TaxFilingValidationOptions();
        effective.Validate();
        var diag = new TaxDiagnosticCollector(effective.MaxDiagnostics);

        var limits = new XmlZipPackageLimits
        {
            MaxEntries = effective.MaxZipEntries,
            MaxEntryBytes = effective.MaxZipEntryBytes,
            MaxTotalBytes = effective.MaxZipTotalBytes,
            MaxCompressionRatio = effective.MaxZipCompressionRatio,
            AllowNestedArchives = false,
            AllowDirectoryEntries = false,
        };

        long totalBytes = 0;
        long totalElements = 0;
        int maxDepth = 0;
        int entryCount = 0;
        string? submissionId = null;
        long recordCount = 0;
        XmlZipPackageReader? reader = null;
        StackBuffer4096<byte> attachmentSinkStorage = default;
        Span<byte> attachmentSink = attachmentSinkStorage.AsSpan();

        try
        {
            effective.CancellationToken.ThrowIfCancellationRequested();
            reader = XmlZipPackageReader.Open(zipStream, limits, leaveOpen);
            entryCount = reader.Entries.Count;
            bool manifestFound = false;

            for (int i = 0; i < reader.Entries.Count; i++)
            {
                effective.CancellationToken.ThrowIfCancellationRequested();
                XmlZipEntryInfo entry = reader.Entries[i];
                if (!IsSafeArchivePath(entry.NormalizedPath))
                {
                    diag.Add("MEF-ZIP-PATH", TaxDiagnosticSeverity.Error, entry.LocalHeaderOffset, 0, "/", "ZIP entry path contains prohibited characters or traversal segments.");
                    continue;
                }

                if (string.Equals(entry.NormalizedPath, "manifest/manifest.xml", StringComparison.OrdinalIgnoreCase))
                {
                    manifestFound = true;
                    using Stream ms = reader.OpenEntryStream(entry.NormalizedPath);
                    var manifestHandler = new IrsMefManifestHandler(diag);
                    (long mb, long me, int md) = StreamingTaxScanner.RunStream(ms, effective, diag, manifestHandler);
                    totalBytes += mb;
                    totalElements += me;
                    if (md > maxDepth) maxDepth = md;
                    submissionId = manifestHandler.SubmissionId;
                    recordCount = manifestHandler.RecordCount;
                }
                else if (entry.NormalizedPath.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                {
                    using Stream xs = reader.OpenEntryStream(entry.NormalizedPath);
                    var wfHandler = new WellFormedOnlyHandler();
                    (long xb, long xe, int xd) = StreamingTaxScanner.RunStream(xs, effective, diag, wfHandler);
                    totalBytes += xb;
                    totalElements += xe;
                    if (xd > maxDepth) maxDepth = xd;
                }
                else
                {
                    // Stream-read non-XML attachments only to verify decompression limits and bombs.
                    using Stream att = reader.OpenEntryStream(entry.NormalizedPath);
                    int read;
                    while ((read = att.Read(attachmentSink)) > 0)
                    {
                        effective.CancellationToken.ThrowIfCancellationRequested();
                        totalBytes += read;
                    }
                }
            }

            if (!manifestFound)
            {
                diag.Add("MEF-MANIFEST-MISSING", TaxDiagnosticSeverity.Error, 0, 0, "manifest/manifest.xml", "IRS MeF submission ZIP requires manifest/manifest.xml.");
            }
        }
        catch (XmlZipPackageException ex)
        {
            diag.Add($"MEF-ZIP-{ex.FailureKind}", TaxDiagnosticSeverity.Error, 0, 0, "/", "IRS MeF submission ZIP package failed validation.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(attachmentSink);
            if (reader is not null)
                reader.Dispose();
            else if (!leaveOpen)
                zipStream.Dispose();
        }

        return new TaxFilingValidationResult(
            TaxFilingFormat.IrsMef,
            "MeF",
            diag.Diagnostics,
            totalBytes,
            totalElements,
            recordCount,
            maxDepth,
            diag.Truncated,
            submissionId: submissionId,
            zipEntryCount: entryCount);
    }

    private static bool IsSafeArchivePath(string path)
    {
        if (string.IsNullOrEmpty(path) || path[0] is '/' or '\\')
            return false;

        if (path.StartsWith("//", StringComparison.Ordinal) || path.StartsWith(@"\\", StringComparison.Ordinal))
            return false;

        for (int i = 0; i < path.Length; i++)
        {
            char ch = path[i];
            if (ch < 0x20 || ch == 0x7F || ch == '\\')
                return false;
        }

        if (path.Contains(':', StringComparison.Ordinal))
            return false;

        ReadOnlySpan<char> pathSpan = path.AsSpan();
        foreach (Range segmentRange in pathSpan.Split('/'))
        {
            ReadOnlySpan<char> segment = pathSpan[segmentRange];
            if (segment.IsEmpty || segment is "." or "..")
                return false;
        }

        return true;
    }
}
