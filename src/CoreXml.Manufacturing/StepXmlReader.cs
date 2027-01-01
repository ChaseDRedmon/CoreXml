using System.Text;
using CoreXml.Packaging.Zip;

namespace CoreXml.Manufacturing;

/// <summary>Configuration and safety quotas for <see cref="StepXmlReader"/>.</summary>
public sealed class StepXmlReaderOptions
{
    /// <summary>Gets or sets the maximum number of entities kept in memory before spilling to disk bucket files. Defaults to <c>10,000</c>.</summary>
    public int InMemoryRefThreshold { get; set; } = 10_000;

    /// <summary>Gets or sets an optional temp spill directory root (defaults to the OS temp directory when null).</summary>
    public string? SpillDirectory { get; set; }

    /// <summary>Gets or sets the maximum XML element nesting depth. Defaults to <c>64</c>.</summary>
    public int MaxDepth { get; set; } = 64;

    /// <summary>Gets or sets the maximum streaming buffer size in bytes. Defaults to 8 MiB.</summary>
    public int MaxBufferBytes { get; set; } = 8 * 1024 * 1024;

    /// <summary>Gets or sets the maximum number of entities permitted. Defaults to <c>5,000,000</c>.</summary>
    public long MaxEntities { get; set; } = 5_000_000;

    /// <summary>Gets or sets the maximum bytes written to temporary spill files. Defaults to 1 GiB.</summary>
    public long MaxSpillBytes { get; set; } = 1L * 1024 * 1024 * 1024;

    /// <summary>Gets or sets the maximum number of <see langword="ref"/> edges recorded per entity. Defaults to <c>65,536</c>.</summary>
    public int MaxReferencesPerEntity { get; set; } = 65_536;

    /// <summary>Gets or sets the maximum length in UTF-16 code units for a header field value. Defaults to <c>65,536</c>.</summary>
    public int MaxHeaderFieldLength { get; set; } = 65_536;

    /// <summary>Gets or sets the ZIP container limits used when reading <c>.stpxz</c> archives.</summary>
    public XmlZipPackageLimits ZipLimits { get; set; } = new()
    {
        MaxEntries = 64,
        MaxEntryBytes = 64L * 1024 * 1024,
        MaxTotalBytes = 256L * 1024 * 1024,
        MaxCompressionRatio = 100.0,
        AllowNestedArchives = false,
    };

    /// <summary>Gets or sets an optional callback invoked for each streamed entity.</summary>
    public Action<StepEntityInfo>? OnEntity { get; set; }

    /// <summary>Gets or sets a value indicating whether to build the spill-backed <c>id</c>/<see langword="ref"/> index. Defaults to <see langword="true"/>.</summary>
    public bool BuildReferenceIndex { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether diagnostics redact raw XML snippets, local paths, spill paths, and URLs. Defaults to <see langword="true"/>.</summary>
    public bool PrivacySafeDiagnostics { get; set; } = true;

    internal void Validate()
    {
        if (InMemoryRefThreshold <= 0)
            throw new InvalidOperationException("InMemoryRefThreshold must be positive.");
        if (MaxDepth <= 0)
            throw new InvalidOperationException("MaxDepth must be positive.");
        if (MaxBufferBytes <= 0)
            throw new InvalidOperationException("MaxBufferBytes must be positive.");
        if (MaxEntities <= 0)
            throw new InvalidOperationException("MaxEntities must be positive.");
        if (MaxSpillBytes <= 0)
            throw new InvalidOperationException("MaxSpillBytes must be positive.");
        if (MaxReferencesPerEntity <= 0)
            throw new InvalidOperationException("MaxReferencesPerEntity must be positive.");
        if (MaxHeaderFieldLength <= 0)
            throw new InvalidOperationException("MaxHeaderFieldLength must be positive.");
        ZipLimits.Validate();
    }
}

/// <summary>
/// Streaming STEP-XML AP242 (<c>&lt;uos&gt;</c>) reader over <c>.stpx</c> streams and hardened <c>.stpxz</c>
/// archives (<see cref="XmlZipPackageReader"/>), with a spill-backed <c>id</c>/<see langword="ref"/> graph index.
/// </summary>
public static class StepXmlReader
{
    /// <summary>Reads a STEP-XML AP242 <c>.stpx</c> stream into a disposable <see cref="StepXmlIndex"/>.</summary>
    public static StepXmlIndex ReadStpx(Stream stream, StepXmlReaderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        StepXmlReaderOptions opts = options ?? new StepXmlReaderOptions();
        opts.Validate();

        var index = new StepXmlIndex(opts.InMemoryRefThreshold, opts.SpillDirectory, opts.PrivacySafeDiagnostics, opts.MaxSpillBytes);
        var readerOptions = new Utf8XmlReaderOptions { MaxDepth = opts.MaxDepth, SkipComments = true, SkipProcessingInstructions = true, SkipWhitespace = true };
        var state = new StepParseState(index, opts);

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

            state.Finish();
            if (opts.BuildReferenceIndex)
                index.Complete();

            return index;
        }
        catch (ManufacturingException)
        {
            index.Dispose();
            throw;
        }
        catch (OperationCanceledException)
        {
            index.Dispose();
            throw;
        }
        catch (Exception ex) when (!state.InUserCallback && ex is XmlProcessingException or FormatException or InvalidOperationException or IOException or InvalidDataException or OverflowException or ArgumentException)
        {
            index.Dispose();
            throw ManufacturingDiagnostics.WrapUnexpected(
                ManufacturingDiagnostics.ClassifyXmlException(ex),
                "MFG_STEP_PARSE_FAILED",
                "Failed to parse STEP-XML document safely.",
                ex,
                opts.PrivacySafeDiagnostics);
        }
        catch
        {
            index.Dispose();
            throw;
        }
    }

    /// <summary>Reads a compressed STEP-XML AP242 <c>.stpxz</c> archive via <see cref="XmlZipPackageReader"/>.</summary>
    public static StepXmlIndex ReadStpxz(Stream stream, StepXmlReaderOptions? options = null, bool leaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(stream);
        StepXmlReaderOptions opts = options ?? new StepXmlReaderOptions();
        opts.Validate();

        XmlZipPackageReader zip;
        try
        {
            zip = XmlZipPackageReader.Open(stream, opts.ZipLimits, leaveOpen);
        }
        catch (Exception ex) when (ex is XmlZipPackageException or IOException or InvalidDataException or InvalidOperationException)
        {
            throw ManufacturingDiagnostics.WrapUnexpected(
                ManufacturingFailureKind.InvalidPackage,
                "MFG_STEP_ZIP_OPEN_FAILED",
                "Failed to open .stpxz archive safely.",
                ex,
                opts.PrivacySafeDiagnostics);
        }

        using (zip)
        {
            string? targetEntry = null;
            for (int i = 0; i < zip.Entries.Count; i++)
            {
                string path = zip.Entries[i].NormalizedPath;
                if (path.EndsWith(".stpx", StringComparison.OrdinalIgnoreCase) ||
                    path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                {
                    if (targetEntry is not null)
                    {
                        throw ManufacturingDiagnostics.Create(
                            ManufacturingFailureKind.DuplicateElement,
                            "MFG_STEP_ZIP_MULTIPLE_ENTRIES",
                            "Archive contains multiple STEP-XML entries.",
                            opts.PrivacySafeDiagnostics);
                    }

                    targetEntry = path;
                }
            }

            if (targetEntry is null)
            {
                throw ManufacturingDiagnostics.Create(
                    ManufacturingFailureKind.MissingRequiredContent,
                    "MFG_STEP_ZIP_NO_ENTRY",
                    "Archive does not contain a STEP-XML (.stpx or .xml) entry.",
                    opts.PrivacySafeDiagnostics);
            }

            Stream entryStream;
            try
            {
                entryStream = zip.OpenEntryStream(targetEntry);
            }
            catch (Exception ex) when (ex is XmlZipPackageException or IOException or InvalidDataException or InvalidOperationException)
            {
                throw ManufacturingDiagnostics.WrapUnexpected(
                    ManufacturingFailureKind.InvalidPackage,
                    "MFG_STEP_ZIP_READ_FAILED",
                    "Failed to open .stpxz STEP-XML entry safely.",
                    ex,
                    opts.PrivacySafeDiagnostics);
            }

            using (entryStream)
            {
                try
                {
                    return ReadStpx(entryStream, opts);
                }
                catch (XmlZipPackageException ex)
                {
                    throw ManufacturingDiagnostics.WrapUnexpected(
                        ManufacturingFailureKind.InvalidPackage,
                        "MFG_STEP_ZIP_READ_FAILED",
                        "Failed to read .stpxz STEP-XML entry safely.",
                        ex,
                        opts.PrivacySafeDiagnostics);
                }
            }
        }
    }

    private static long ProcessChunk(
        ReadOnlySpan<byte> chunk,
        bool isFinal,
        ref Utf8XmlReaderState readerState,
        StepParseState state)
    {
        var reader = new Utf8XmlReader(chunk, isFinal, readerState);
        while (reader.Read())
            state.Consume(ref reader);

        readerState = reader.CurrentState;
        return reader.BytesConsumed;
    }

    private sealed class StepParseState(StepXmlIndex index, StepXmlReaderOptions opts)
    {
        private readonly StringBuilder _textBuf = new();
        private readonly List<string> _entityRefs = [];
        private readonly HashSet<string> _seenHeaderFields = [with(StringComparer.Ordinal)];

        private bool _sawRoot;
        private bool _sawUosEnd;
        private bool _sawHeader;
        private bool _inHeader;
        private string? _headerField;
        private int _headerFieldDepth;
        private string? _hdrName;
        private string? _hdrTime;
        private string? _hdrAuthor;
        private string? _hdrOrg;
        private string? _hdrPrep;
        private string? _hdrOrig;
        private string? _hdrAuth;

        private bool _sawData;
        private bool _inData;
        private int _dataDepth;
        private bool _inEntity;
        private int _entityDepth;
        private string? _entityType;
        private string? _entityId;
        private bool _sawEntityIdAttr;

        private int _skipDepth;
        private long _entityCount;
        private bool _pendingUosXmlns;
        private string? _uosXmlnsAttrName;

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
                    if (_inHeader && _headerField is not null)
                    {
                        string piece = reader.GetString();
                        if (_textBuf.Length + piece.Length > opts.MaxHeaderFieldLength)
                        {
                            throw ManufacturingDiagnostics.Create(
                                ManufacturingFailureKind.LimitExceeded,
                                "MFG_STEP_HEADER_TOO_LONG",
                                "STEP-XML header field exceeded maximum allowed length.",
                                opts.PrivacySafeDiagnostics);
                        }

                        _textBuf.Append(piece);
                    }
                    break;
                case XmlTokenType.EndElement:
                    OnEndElement(ref reader);
                    break;
            }
        }

        private void OnStartElement(ref Utf8XmlReader reader)
        {
            _pendingUosXmlns = false;
            int depth = reader.CurrentDepth;

            if (!_sawRoot)
            {
                if (!reader.LocalNameEquals("uos"u8))
                {
                    throw ManufacturingDiagnostics.Create(
                        ManufacturingFailureKind.InvalidXml,
                        "MFG_STEP_INVALID_ROOT",
                        "Expected STEP-XML root element <uos>.",
                        opts.PrivacySafeDiagnostics);
                }

                _sawRoot = true;
                _pendingUosXmlns = true;
                string prefix = reader.PrefixSpan.Length == 0 ? string.Empty : Encoding.UTF8.GetString(reader.PrefixSpan);
                _uosXmlnsAttrName = prefix.Length == 0 ? "xmlns" : string.Concat("xmlns:", prefix);
                return;
            }

            if (depth == 2 && reader.LocalNameEquals("header"u8))
            {
                if (_sawHeader)
                {
                    throw ManufacturingDiagnostics.Create(
                        ManufacturingFailureKind.DuplicateElement,
                        "MFG_STEP_DUPLICATE_HEADER",
                        "STEP-XML document contains duplicate <header> elements.",
                        opts.PrivacySafeDiagnostics);
                }

                _sawHeader = true;
                _inHeader = true;
                return;
            }

            if (_inHeader && depth == 3)
            {
                string local = reader.GetLocalName();
                if (local is "name" or "time_stamp" or "author" or "organization" or "preprocessor_version" or "originating_system" or "authorization")
                {
                    if (!_seenHeaderFields.Add(local))
                    {
                        throw ManufacturingDiagnostics.Create(
                            ManufacturingFailureKind.DuplicateElement,
                            "MFG_STEP_DUPLICATE_HEADER_FIELD",
                            "STEP-XML header contains duplicate singleton field elements.",
                            opts.PrivacySafeDiagnostics);
                    }

                    _headerField = local;
                    _headerFieldDepth = depth;
                    _textBuf.Clear();
                }
                else
                {
                    _skipDepth = 1;
                }

                return;
            }

            if (depth == 2 && reader.LocalNameEquals("data"u8))
            {
                if (_sawData)
                {
                    throw ManufacturingDiagnostics.Create(
                        ManufacturingFailureKind.DuplicateElement,
                        "MFG_STEP_DUPLICATE_DATA",
                        "STEP-XML document contains duplicate <data> sections.",
                        opts.PrivacySafeDiagnostics);
                }

                _sawData = true;
                _inData = true;
                _dataDepth = depth;
                return;
            }

            if (!_inEntity && ((_inData && depth == _dataDepth + 1) || (!_inData && depth == 2)))
            {
                _entityType = reader.GetLocalName();
                _entityId = null;
                _sawEntityIdAttr = false;
                _entityRefs.Clear();
                _inEntity = true;
                _entityDepth = depth;
                return;
            }

            if (_inEntity)
                return;

            _skipDepth = 1;
        }

        private void OnAttribute(ref Utf8XmlReader reader)
        {
            if (_pendingUosXmlns && _uosXmlnsAttrName is not null && string.Equals(reader.GetName(), _uosXmlnsAttrName, StringComparison.Ordinal))
            {
                index.UosNamespaceUri = reader.GetString();
                return;
            }

            if (!_inEntity)
                return;

            if (reader.CurrentDepth == _entityDepth && reader.LocalNameEquals("id"u8))
            {
                if (_sawEntityIdAttr)
                {
                    throw ManufacturingDiagnostics.Create(
                        ManufacturingFailureKind.DuplicateElement,
                        "MFG_STEP_DUPLICATE_ID_ATTR",
                        "STEP-XML entity contains duplicate id attributes.",
                        opts.PrivacySafeDiagnostics);
                }

                _sawEntityIdAttr = true;
                string idVal = reader.GetString();
                if (idVal.Length == 0)
                {
                    throw ManufacturingDiagnostics.Create(
                        ManufacturingFailureKind.MissingRequiredContent,
                        "MFG_STEP_EMPTY_ID_ATTR",
                        "STEP-XML entity id attribute must not be empty.",
                        opts.PrivacySafeDiagnostics);
                }

                _entityId = idVal;
            }
            else if (reader.LocalNameEquals("ref"u8))
            {
                string val = reader.GetString();
                if (val.Length > 0)
                {
                    if (_entityRefs.Count >= opts.MaxReferencesPerEntity)
                    {
                        throw ManufacturingDiagnostics.Create(
                            ManufacturingFailureKind.LimitExceeded,
                            "MFG_STEP_MAX_REFS_PER_ENTITY",
                            "STEP-XML entity exceeded maximum allowed reference count.",
                            opts.PrivacySafeDiagnostics);
                    }

                    _entityRefs.Add(val);
                }
            }
        }

        private void OnEndElement(ref Utf8XmlReader reader)
        {
            int endDepth = reader.CurrentDepth;
            if (_inHeader && _headerField is not null && endDepth == _headerFieldDepth - 1)
            {
                CommitHeaderField();
                return;
            }

            if (_inHeader && endDepth == 1 && reader.LocalNameEquals("header"u8))
            {
                _inHeader = false;
                index.Header = new StepXmlHeader(_hdrName, _hdrTime, _hdrAuthor, _hdrOrg, _hdrPrep, _hdrOrig, _hdrAuth);
                return;
            }

            if (_inEntity && endDepth == _entityDepth - 1)
            {
                FlushPendingEntity();
                return;
            }

            if (_inData && endDepth == _dataDepth - 1 && reader.LocalNameEquals("data"u8))
            {
                _inData = false;
                return;
            }

            if (endDepth == 0 && reader.LocalNameEquals("uos"u8))
                _sawUosEnd = true;
        }

        private void CommitHeaderField()
        {
            string val = _textBuf.ToString().Trim();
            _textBuf.Clear();
            switch (_headerField)
            {
                case "name": _hdrName = val; break;
                case "time_stamp":
                    if (val.Length > 0 && !ManufacturingDecimalParser.TryParseSafeDateTimeOffset(val.AsSpan(), out _))
                    {
                        throw ManufacturingDiagnostics.Create(
                            ManufacturingFailureKind.InvalidValue,
                            "MFG_STEP_INVALID_TIMESTAMP",
                            "STEP-XML header time_stamp element is not a valid ISO-8601 dateTime.",
                            opts.PrivacySafeDiagnostics);
                    }
                    _hdrTime = val;
                    break;
                case "author": _hdrAuthor = val; break;
                case "organization": _hdrOrg = val; break;
                case "preprocessor_version": _hdrPrep = val; break;
                case "originating_system": _hdrOrig = val; break;
                case "authorization": _hdrAuth = val; break;
            }

            _headerField = null;
        }

        private void FlushPendingEntity()
        {
            if (!_inEntity)
                return;

            _inEntity = false;
            if (string.IsNullOrEmpty(_entityId))
            {
                _entityType = null;
                _entityRefs.Clear();
                return;
            }

            if (++_entityCount > opts.MaxEntities)
            {
                throw ManufacturingDiagnostics.Create(
                    ManufacturingFailureKind.LimitExceeded,
                    "MFG_STEP_MAX_ENTITIES",
                    "STEP-XML document exceeded maximum allowed entity count.",
                    opts.PrivacySafeDiagnostics);
            }

            string[] refs = _entityRefs.Count == 0 ? [] : [.. _entityRefs];
            var info = new StepEntityInfo(_entityId, _entityType ?? string.Empty, refs);
            _entityType = null;
            _entityId = null;
            _entityRefs.Clear();

            if (opts.OnEntity is { } onEntity)
            {
                InUserCallback = true;
                try { onEntity(info); }
                finally { InUserCallback = false; }
            }
            if (opts.BuildReferenceIndex)
                index.Add(info);
        }

        internal bool InUserCallback { get; private set; }

        internal void Finish()
        {
            if (!_sawRoot || !_sawUosEnd)
            {
                throw ManufacturingDiagnostics.Create(
                    ManufacturingFailureKind.MissingRequiredContent,
                    "MFG_STEP_INCOMPLETE_DOCUMENT",
                    "STEP-XML document is missing required <uos> root element.",
                    opts.PrivacySafeDiagnostics);
            }
        }
    }
}
