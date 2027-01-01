using System.Text;

namespace CoreXml.Manufacturing;

/// <summary>Parsed QIF 3.0 document header metadata.</summary>
public sealed record QifHeader(string? Application, string? Author, string? Organization, string? Description, DateTimeOffset? CreationDate);

/// <summary>Parsed QIF 3.0 linear or angular unit declaration.</summary>
public sealed record QifUnitInfo(string Kind, string UnitName, decimal? ConversionFactor);

/// <summary>Streamed QIF 3.0 characteristic nominal/measurement item with exact decimal values.</summary>
public sealed record QifCharacteristic(
    string Id,
    string Name,
    decimal? NominalValue,
    decimal? MeasuredValue,
    decimal? TolerancePlus,
    decimal? ToleranceMinus,
    string? Status);

/// <summary>Configuration and callbacks for <see cref="QifDocumentReader"/>.</summary>
public sealed class QifDocumentOptions
{
    /// <summary>Gets or sets the maximum XML element nesting depth. Defaults to <c>64</c>.</summary>
    public int MaxDepth { get; set; } = 64;

    /// <summary>Gets or sets the maximum streaming buffer size in bytes. Defaults to 8 MiB.</summary>
    public int MaxBufferBytes { get; set; } = 8 * 1024 * 1024;

    /// <summary>Gets or sets the maximum number of characteristics allowed. Defaults to <c>1,000,000</c>.</summary>
    public long MaxCharacteristics { get; set; } = 1_000_000;

    /// <summary>Gets or sets an optional callback invoked for each streamed characteristic.</summary>
    public Action<QifCharacteristic>? OnCharacteristic { get; set; }

    /// <summary>Gets or sets a value indicating whether diagnostics redact raw XML snippets, local paths, and URLs. Defaults to <see langword="true"/>.</summary>
    public bool PrivacySafeDiagnostics { get; set; } = true;

    internal void Validate()
    {
        if (MaxDepth <= 0)
            throw new InvalidOperationException("MaxDepth must be positive.");
        if (MaxBufferBytes <= 0)
            throw new InvalidOperationException("MaxBufferBytes must be positive.");
        if (MaxCharacteristics <= 0)
            throw new InvalidOperationException("MaxCharacteristics must be positive.");
    }
}

/// <summary>Summary produced by streaming a QIF 3.0 document.</summary>
public sealed record QifDocumentSummary(
    string Version,
    string? QpId,
    QifHeader? Header,
    IReadOnlyList<QifUnitInfo> Units,
    long CharacteristicCount,
    long PassCount,
    long FailCount);

/// <summary>
/// Streaming QIF 3.0 reader enforcing exact 28-digit decimal precision (never silently rounding),
/// safe date/UUID parsing, DTD refusal, and privacy-safe diagnostics.
/// </summary>
public static class QifDocumentReader
{
    /// <summary>Streams a QIF 3.0 document from <paramref name="stream"/>.</summary>
    public static QifDocumentSummary Read(Stream stream, QifDocumentOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        QifDocumentOptions opts = options ?? new QifDocumentOptions();
        opts.Validate();

        var state = new QifParseState(opts);
        var readerOptions = new Utf8XmlReaderOptions { MaxDepth = opts.MaxDepth, SkipComments = true, SkipProcessingInstructions = true, SkipWhitespace = true };

        try
        {
            using var sliding = new SlidingUtf8XmlReader(stream, readerOptions, initialBufferSize: 65536, opts.MaxBufferBytes, opts.PrivacySafeDiagnostics);
            while (true)
            {
                ReadOnlySpan<byte> chunk = sliding.GetNextChunk(out bool isFinal, out Utf8XmlReaderState readerState);
                long consumed = ProcessChunk(chunk, isFinal, ref readerState, state);
                if (!sliding.CommitAndContinue(consumed, readerState, isFinal))
                    break;
            }

            return state.Complete();
        }
        catch (ManufacturingException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (!state.InUserCallback && ex is XmlProcessingException or FormatException or InvalidOperationException or IOException or InvalidDataException or OverflowException or ArgumentException)
        {
            throw ManufacturingDiagnostics.WrapUnexpected(
                ManufacturingDiagnostics.ClassifyXmlException(ex),
                "MFG_QIF_PARSE_FAILED",
                "Failed to parse QIF 3.0 document safely.",
                ex,
                opts.PrivacySafeDiagnostics);
        }
    }

    private static long ProcessChunk(
        ReadOnlySpan<byte> chunk,
        bool isFinal,
        ref Utf8XmlReaderState readerState,
        QifParseState state)
    {
        var reader = new Utf8XmlReader(chunk, isFinal, readerState);
        while (reader.Read())
            state.Consume(ref reader);

        readerState = reader.CurrentState;
        return reader.BytesConsumed;
    }

    private sealed class QifParseState(QifDocumentOptions opts)
    {
        private const int MaxUnits = 64;
        private const int MaxTextLength = 65_536;
        private readonly StringBuilder _text = new();
        private readonly List<QifUnitInfo> _units = [];

        private bool _sawRoot;
        private bool _sawRootEnd;
        private string? _version;
        private bool _sawQpId;
        private bool _sawHeader;
        private bool _sawUnits;
        private bool _sawCharacteristics;
        private bool _sawResults;

        private string? _qpId;
        private bool _inQpId;
        private bool _inHeader;
        private string? _headerField;
        private int _headerFieldDepth;
        private string? _hdrApp;
        private string? _hdrAuthor;
        private string? _hdrOrg;
        private string? _hdrDesc;
        private DateTimeOffset? _hdrDate;

        private bool _inUnit;
        private int _unitDepth;
        private string? _unitKind;
        private string? _unitName;
        private decimal? _unitConv;
        private string? _unitField;
        private int _unitFieldDepth;

        private bool _inChar;
        private int _charDepth;
        private string? _charId;
        private string? _charName;
        private decimal? _charNominal;
        private decimal? _charValue;
        private decimal? _charTolPlus;
        private decimal? _charTolMinus;
        private string? _charStatus;
        private string? _charField;
        private int _charFieldDepth;

        private string? _activeAttrTarget;
        private int _skipDepth;
        private long _charCount;
        private long _passCount;
        private long _failCount;

        // Utf8XmlReader convention: StartElement depth is incremented (root=1, child=2); EndElement depth is decremented (root=0, child=1).
        internal void Consume(ref Utf8XmlReader reader)
        {
            if (_skipDepth > 0)
            {
                if (reader.TokenType == XmlTokenType.StartElement)
                    _skipDepth++;
                else if (reader.TokenType == XmlTokenType.EndElement)
                    _skipDepth--;
                return;
            }

            switch (reader.TokenType)
            {
                case XmlTokenType.StartElement:
                    OnStartElement(ref reader);
                    break;
                case XmlTokenType.Attribute:
                    OnAttribute(ref reader);
                    break;
                case XmlTokenType.Text:
                case XmlTokenType.CData:
                    if (_inQpId || _headerField is not null || _unitField is not null || _charField is not null)
                    {
                        string piece = reader.GetString();
                        if (_text.Length + piece.Length > MaxTextLength)
                        {
                            throw ManufacturingDiagnostics.Create(
                                ManufacturingFailureKind.LimitExceeded,
                                "MFG_QIF_TEXT_TOO_LONG",
                                "QIF element text exceeded maximum allowed length.",
                                opts.PrivacySafeDiagnostics);
                        }

                        _text.Append(piece);
                    }
                    break;
                case XmlTokenType.EndElement:
                    OnEndElement(ref reader);
                    break;
            }
        }

        private void OnStartElement(ref Utf8XmlReader reader)
        {
            _activeAttrTarget = null;
            int depth = reader.CurrentDepth;

            if (!_sawRoot)
            {
                if (!reader.LocalNameEquals("QIFDocument"u8))
                {
                    throw ManufacturingDiagnostics.Create(
                        ManufacturingFailureKind.InvalidXml,
                        "MFG_QIF_INVALID_ROOT",
                        "Expected QIF 3.0 root element <QIFDocument>.",
                        opts.PrivacySafeDiagnostics);
                }

                _sawRoot = true;
                _activeAttrTarget = "root";
                return;
            }

            if (depth == 2 && reader.LocalNameEquals("QPId"u8))
            {
                EnsureUnique(ref _sawQpId, "MFG_QIF_DUP_QPID", "Duplicate <QPId> element in QIF document.");
                _text.Clear();
                _inQpId = true;
                return;
            }

            if (depth == 2 && reader.LocalNameEquals("Header"u8))
            {
                EnsureUnique(ref _sawHeader, "MFG_QIF_DUP_HEADER", "Duplicate <Header> element in QIF document.");
                _inHeader = true;
                return;
            }

            if (_inHeader && depth == 3)
            {
                string local = reader.GetLocalName();
                if (local is "Application" or "Author" or "Organization" or "Description" or "Date")
                {
                    _headerField = local;
                    _headerFieldDepth = depth;
                    _text.Clear();
                }
                else
                {
                    _skipDepth = 1;
                }

                return;
            }

            if (depth == 2 && reader.LocalNameEquals("FileUnits"u8))
            {
                EnsureUnique(ref _sawUnits, "MFG_QIF_DUP_UNITS", "Duplicate <FileUnits> element in QIF document.");
                return;
            }

            if (depth == 3 && (reader.LocalNameEquals("PrimaryUnits"u8) || reader.LocalNameEquals("LinearUnit"u8) || reader.LocalNameEquals("AngularUnit"u8)))
            {
                if (_inUnit)
                {
                    throw ManufacturingDiagnostics.Create(
                        ManufacturingFailureKind.InvalidXml,
                        "MFG_QIF_NESTED_UNIT",
                        "Nested unit elements are not allowed in QIF FileUnits.",
                        opts.PrivacySafeDiagnostics);
                }

                _inUnit = true;
                _unitDepth = depth;
                _unitKind = reader.GetLocalName();
                _unitName = null;
                _unitConv = null;
                return;
            }

            if (_inUnit && depth == _unitDepth + 1 && (reader.LocalNameEquals("UnitName"u8) || reader.LocalNameEquals("Factor"u8)))
            {
                _unitField = reader.GetLocalName();
                _unitFieldDepth = depth;
                _text.Clear();
                return;
            }

            if (_inUnit)
            {
                _skipDepth = 1;
                return;
            }

            if (depth == 2 && reader.LocalNameEquals("Characteristics"u8))
            {
                EnsureUnique(ref _sawCharacteristics, "MFG_QIF_DUP_CHARS", "Duplicate <Characteristics> element in QIF document.");
                return;
            }

            if (depth == 2 && reader.LocalNameEquals("MeasurementsResults"u8))
            {
                EnsureUnique(ref _sawResults, "MFG_QIF_DUP_RESULTS", "Duplicate <MeasurementsResults> element in QIF document.");
                return;
            }

            if (reader.LocalNameEquals("CharacteristicNominal"u8) ||
                reader.LocalNameEquals("CharacteristicItem"u8) ||
                reader.LocalNameEquals("CharacteristicMeasurement"u8))
            {
                if (_inChar)
                {
                    throw ManufacturingDiagnostics.Create(
                        ManufacturingFailureKind.InvalidXml,
                        "MFG_QIF_NESTED_CHAR",
                        "Nested characteristic elements are not allowed in QIF.",
                        opts.PrivacySafeDiagnostics);
                }

                _inChar = true;
                _charDepth = depth;
                _charId = null;
                _charName = null;
                _charNominal = null;
                _charValue = null;
                _charTolPlus = null;
                _charTolMinus = null;
                _charStatus = null;
                _charField = null;
                _activeAttrTarget = "char";
                return;
            }

            if (_inChar)
            {
                if (depth == _charDepth + 1)
                {
                    string local = reader.GetLocalName();
                    if (local is "Name" or "TargetValue" or "Value" or "MaxValue" or "MinValue" or "PlusTolerance" or "MinusTolerance" or "Status")
                    {
                        _charField = local;
                        _charFieldDepth = depth;
                        _text.Clear();
                        return;
                    }
                }

                _skipDepth = 1;
                return;
            }

            if (reader.LocalNameEquals("CharacteristicNominals"u8) ||
                reader.LocalNameEquals("CharacteristicItems"u8) ||
                reader.LocalNameEquals("MeasurementResults"u8) ||
                reader.LocalNameEquals("CharacteristicMeasurements"u8) ||
                reader.LocalNameEquals("MeasuredCharacteristics"u8))
            {
                return;
            }

            if (depth >= 2)
                _skipDepth = 1;
        }

        private void OnAttribute(ref Utf8XmlReader reader)
        {
            if (string.Equals(_activeAttrTarget, "root", StringComparison.Ordinal) && reader.LocalNameEquals("versionQIF"u8))
                _version = reader.GetString();
            else if (string.Equals(_activeAttrTarget, "root", StringComparison.Ordinal) && reader.LocalNameEquals("version"u8) && _version is null)
                _version = reader.GetString();
            else if (string.Equals(_activeAttrTarget, "char", StringComparison.Ordinal) && reader.LocalNameEquals("id"u8))
                _charId = reader.GetString();
        }

        private void OnEndElement(ref Utf8XmlReader reader)
        {
            int endDepth = reader.CurrentDepth;
            if (_inQpId && endDepth == 1)
            {
                CommitQpId();
                return;
            }

            if (_inHeader && _headerField is not null && endDepth == _headerFieldDepth - 1)
            {
                CommitHeaderField();
                return;
            }

            if (_inHeader && endDepth == 1 && reader.LocalNameEquals("Header"u8))
            {
                _inHeader = false;
                return;
            }

            if (_inUnit && _unitField is not null && endDepth == _unitFieldDepth - 1)
            {
                CommitUnitField();
                return;
            }

            if (_inUnit && endDepth == _unitDepth - 1)
            {
                CommitUnit();
                return;
            }

            if (_inChar && _charField is not null && endDepth == _charFieldDepth - 1)
            {
                CommitCharField();
                return;
            }

            if (_inChar && endDepth == _charDepth - 1)
            {
                CommitCharacteristic();
                return;
            }

            if (endDepth == 0 && reader.LocalNameEquals("QIFDocument"u8))
                _sawRootEnd = true;
        }

        private void CommitQpId()
        {
            _inQpId = false;
            string raw = _text.ToString().Trim();
            _text.Clear();
            if (!Guid.TryParse(raw, out _))
            {
                throw ManufacturingDiagnostics.Create(
                    ManufacturingFailureKind.InvalidValue,
                    "MFG_QIF_INVALID_QPID",
                    "QIF QPId element is missing or not a valid UUID.",
                    opts.PrivacySafeDiagnostics);
            }

            _qpId = raw;
        }

        private void CommitHeaderField()
        {
            string raw = _text.ToString();
            _text.Clear();
            switch (_headerField)
            {
                case "Application": _hdrApp = raw.Trim(); break;
                case "Author": _hdrAuthor = raw.Trim(); break;
                case "Organization": _hdrOrg = raw.Trim(); break;
                case "Description": _hdrDesc = raw.Trim(); break;
                case "Date":
                    ReadOnlySpan<char> trimmedDate = raw.AsSpan().Trim(" \t\r\n");
                    if (!ManufacturingDecimalParser.TryParseSafeDateTimeOffset(trimmedDate, out DateTimeOffset dt))
                    {
                        throw ManufacturingDiagnostics.Create(
                            ManufacturingFailureKind.InvalidValue,
                            "MFG_QIF_INVALID_DATE",
                            "QIF header Date element is invalid or out of range.",
                            opts.PrivacySafeDiagnostics);
                    }
                    _hdrDate = dt;
                    break;
            }

            _headerField = null;
        }

        private void CommitUnitField()
        {
            string val = _text.ToString().Trim();
            _text.Clear();
            if (string.Equals(_unitField, "UnitName", StringComparison.Ordinal))
                _unitName = val;
            else if (string.Equals(_unitField, "Factor", StringComparison.Ordinal))
            {
                _unitConv = ManufacturingDecimalParser.ParseExactDecimalOrThrow(
                    val,
                    "MFG_QIF_INVALID_UNIT_FACTOR",
                    "QIF unit conversion factor is invalid or exceeds exact decimal limits.",
                    opts.PrivacySafeDiagnostics);
            }

            _unitField = null;
        }

        private void CommitUnit()
        {
            _inUnit = false;
            if (!string.IsNullOrEmpty(_unitName))
            {
                if (_units.Count >= MaxUnits)
                {
                    throw ManufacturingDiagnostics.Create(
                        ManufacturingFailureKind.LimitExceeded,
                        "MFG_QIF_MAX_UNITS",
                        "QIF document exceeded maximum allowed unit declarations.",
                        opts.PrivacySafeDiagnostics);
                }

                _units.Add(new QifUnitInfo(_unitKind ?? "Unit", _unitName, _unitConv));
            }
        }

        private void CommitCharField()
        {
            string val = _text.ToString().Trim();
            _text.Clear();
            string field = _charField!;
            _charField = null;

            switch (field)
            {
                case "Name": _charName = val; break;
                case "Status": _charStatus = val; break;
                case "TargetValue":
                    _charNominal = ManufacturingDecimalParser.ParseExactDecimalOrThrow(val, "MFG_QIF_INVALID_NOMINAL", "QIF characteristic TargetValue is invalid or exceeds exact decimal precision.", opts.PrivacySafeDiagnostics);
                    break;
                case "Value":
                    _charValue = ManufacturingDecimalParser.ParseExactDecimalOrThrow(val, "MFG_QIF_INVALID_VALUE", "QIF characteristic Value is invalid or exceeds exact decimal precision.", opts.PrivacySafeDiagnostics);
                    break;
                case "PlusTolerance":
                case "MaxValue":
                    _charTolPlus = ManufacturingDecimalParser.ParseExactDecimalOrThrow(val, "MFG_QIF_INVALID_TOL", "QIF tolerance value is invalid or exceeds exact decimal precision.", opts.PrivacySafeDiagnostics);
                    break;
                case "MinusTolerance":
                case "MinValue":
                    _charTolMinus = ManufacturingDecimalParser.ParseExactDecimalOrThrow(val, "MFG_QIF_INVALID_TOL", "QIF tolerance value is invalid or exceeds exact decimal precision.", opts.PrivacySafeDiagnostics);
                    break;
            }
        }

        private void CommitCharacteristic()
        {
            _inChar = false;
            if (string.IsNullOrEmpty(_charId))
            {
                throw ManufacturingDiagnostics.Create(
                    ManufacturingFailureKind.MissingRequiredContent,
                    "MFG_QIF_CHAR_MISSING_ID",
                    "QIF characteristic element is missing required id attribute.",
                    opts.PrivacySafeDiagnostics);
            }

            if (++_charCount > opts.MaxCharacteristics)
            {
                throw ManufacturingDiagnostics.Create(
                    ManufacturingFailureKind.LimitExceeded,
                    "MFG_QIF_MAX_CHARS",
                    "QIF document exceeded maximum allowed characteristic count.",
                    opts.PrivacySafeDiagnostics);
            }

            if (string.Equals(_charStatus, "PASS", StringComparison.OrdinalIgnoreCase))
                _passCount++;
            else if (string.Equals(_charStatus, "FAIL", StringComparison.OrdinalIgnoreCase))
                _failCount++;

            if (opts.OnCharacteristic is { } onChar)
            {
                InUserCallback = true;
                try
                {
                    onChar(new QifCharacteristic(
                        _charId,
                        _charName ?? string.Empty,
                        _charNominal,
                        _charValue,
                        _charTolPlus,
                        _charTolMinus,
                        _charStatus));
                }
                finally
                {
                    InUserCallback = false;
                }
            }
        }

        internal bool InUserCallback { get; private set; }

        private void EnsureUnique(ref bool flag, string code, string safeMessage)
        {
            if (flag)
                throw ManufacturingDiagnostics.Create(ManufacturingFailureKind.DuplicateElement, code, safeMessage, opts.PrivacySafeDiagnostics);
            flag = true;
        }

        internal QifDocumentSummary Complete()
        {
            if (!_sawRoot || !_sawRootEnd)
            {
                throw ManufacturingDiagnostics.Create(
                    ManufacturingFailureKind.MissingRequiredContent,
                    "MFG_QIF_INCOMPLETE",
                    "QIF document is incomplete or missing root element.",
                    opts.PrivacySafeDiagnostics);
            }

            if (_version is not ("3.0" or "3.0.0"))
            {
                throw ManufacturingDiagnostics.Create(
                    ManufacturingFailureKind.UnsupportedVersion,
                    "MFG_QIF_UNSUPPORTED_VERSION",
                    "Unsupported QIF document version; expected 3.0 or 3.0.0.",
                    opts.PrivacySafeDiagnostics);
            }

            QifHeader? header = _sawHeader ? new QifHeader(_hdrApp, _hdrAuthor, _hdrOrg, _hdrDesc, _hdrDate) : null;
            return new QifDocumentSummary(_version, _qpId, header, _units, _charCount, _passCount, _failCount);
        }
    }
}
