using System.Runtime.InteropServices;

namespace CoreXml.Manufacturing;

/// <summary>Supported IPC-2581 specification revisions.</summary>
public enum Ipc2581Revision
{
    /// <summary>Unknown revision.</summary>
    Unknown = 0,
    /// <summary>IPC-2581 Revision B.</summary>
    RevB = 2,
    /// <summary>IPC-2581 Revision C (adds enhanced DFX measurement metadata).</summary>
    RevC = 3,
}

/// <summary>Streamed IPC-2581 BOM item summary.</summary>
public sealed record Ipc2581BomItem(
    string? OemDesignNumberRef,
    string? Description,
    decimal Quantity,
    string? Category,
    int RefDesCount);

/// <summary>Streamed IPC-2581 stackup layer summary.</summary>
public sealed record Ipc2581StackupLayer(
    string Name,
    string? LayerFunction,
    string? Side,
    string? Polarity,
    decimal? Thickness);

/// <summary>Streamed IPC-2581 logical net summary.</summary>
public sealed record Ipc2581Net(string Name, int PinRefCount);

/// <summary>Streamed IPC-2581 DFX measurement (including Rev C enhancements).</summary>
public sealed record Ipc2581DfxMeasurement(
    string Id,
    string? Severity,
    string? Category,
    string? MeasurementMode,
    bool IsRevCEnhanced);

/// <summary>Configuration and streaming callbacks for <see cref="Ipc2581Reader"/>.</summary>
public sealed class Ipc2581ReaderOptions
{
    /// <summary>Gets or sets the maximum XML element nesting depth. Defaults to <c>64</c>.</summary>
    public int MaxDepth { get; set; } = 64;

    /// <summary>Gets or sets the maximum streaming buffer size in bytes. Defaults to 8 MiB.</summary>
    public int MaxBufferBytes { get; set; } = 8 * 1024 * 1024;

    /// <summary>Gets or sets an optional streaming callback for each BOM item.</summary>
    public Action<Ipc2581BomItem>? OnBomItem { get; set; }

    /// <summary>Gets or sets an optional streaming callback for each stackup layer.</summary>
    public Action<Ipc2581StackupLayer>? OnStackupLayer { get; set; }

    /// <summary>Gets or sets an optional streaming callback for each logical net.</summary>
    public Action<Ipc2581Net>? OnNet { get; set; }

    /// <summary>Gets or sets an optional streaming callback for each DFX measurement.</summary>
    public Action<Ipc2581DfxMeasurement>? OnDfxMeasurement { get; set; }

    /// <summary>Gets or sets a value indicating whether diagnostics redact raw XML snippets, local paths, and URLs. Defaults to <see langword="true"/>.</summary>
    public bool PrivacySafeDiagnostics { get; set; } = true;

    internal void Validate()
    {
        if (MaxDepth <= 0)
            throw new InvalidOperationException("MaxDepth must be positive.");
        if (MaxBufferBytes <= 0)
            throw new InvalidOperationException("MaxBufferBytes must be positive.");
    }
}

/// <summary>Bounded-heap summary produced by streaming an IPC-2581 Rev B/C document.</summary>
public sealed record Ipc2581Summary(
    Ipc2581Revision Revision,
    long TotalBytesRead,
    long BomItemCount,
    decimal TotalBomQuantity,
    long RefDesCount,
    long StackupLayerCount,
    long LogicalNetCount,
    long PinRefCount,
    long DfxMeasurementCount,
    long RevCDfxEnhancedCount,
    IReadOnlyDictionary<string, long> DfxSeverityCounts);

/// <summary>
/// Bounded-heap streaming reader for large (<c>&gt;500 MiB</c>) IPC-2581 Rev B and Rev C XML files
/// covering BOM, stackup, logical nets, and Rev B/C DFX deltas.
/// </summary>
public static class Ipc2581Reader
{
    /// <summary>Streams an IPC-2581 Rev B/C document from <paramref name="stream"/> in bounded heap memory.</summary>
    public static Ipc2581Summary Read(Stream stream, Ipc2581ReaderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        Ipc2581ReaderOptions opts = options ?? new Ipc2581ReaderOptions();
        opts.Validate();

        var state = new IpcParseState(opts);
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

            return state.Complete(sliding.TotalBytesRead);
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
                "MFG_IPC_PARSE_FAILED",
                "Failed to parse IPC-2581 document safely.",
                ex,
                opts.PrivacySafeDiagnostics);
        }
    }

    private static long ProcessChunk(
        ReadOnlySpan<byte> chunk,
        bool isFinal,
        ref Utf8XmlReaderState readerState,
        IpcParseState state)
    {
        var reader = new Utf8XmlReader(chunk, isFinal, readerState);
        while (reader.Read())
            state.Consume(ref reader);

        readerState = reader.CurrentState;
        return reader.BytesConsumed;
    }

    private sealed class IpcParseState(Ipc2581ReaderOptions opts)
    {
        private bool _sawRoot;
        private bool _sawRootEnd;
        private Ipc2581Revision _revision;
        private bool _sawContent;
        private bool _sawEcad;
        private bool _sawBom;
        private bool _sawStackup;
        private bool _inStackup;
        private int _stackupDepth;
        private bool _sawCadHeader;

        private int _skipDepth;

        private bool _inBomItem;
        private int _bomItemDepth;
        private string? _bomOemRef;
        private string? _bomDesc;
        private string? _bomQtyRaw;
        private string? _bomCategory;
        private int _bomRefDesCount;

        private bool _inLayer;
        private int _layerDepth;
        private bool _inLayerSpec;
        private int _layerSpecDepth;
        private string? _layerName;
        private string? _layerFunc;
        private string? _layerSide;
        private string? _layerPolarity;
        private decimal? _layerThickness;

        private bool _inLogicalNet;
        private int _netDepth;
        private string? _netName;
        private int _netPinRefs;

        private bool _inDfx;
        private int _dfxDepth;
        private string? _dfxId;
        private string? _dfxSeverity;
        private string? _dfxCategory;
        private string? _dfxMode;
        private bool _dfxRevC;

        private string? _activeAttrTarget;

        private long _bomItemCount;
        private decimal _totalBomQty;
        private long _totalRefDes;
        private long _stackupLayerCount;
        private long _logicalNetCount;
        private long _totalPinRefs;
        private long _dfxCount;
        private long _revCDfxCount;
        private const int MaxDistinctSeverities = 64;
        private readonly Dictionary<string, long> _severityCounts = [with(StringComparer.Ordinal)];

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
                if (!reader.LocalNameEquals("IPC-2581"u8))
                {
                    throw ManufacturingDiagnostics.Create(
                        ManufacturingFailureKind.InvalidXml,
                        "MFG_IPC_INVALID_ROOT",
                        "Expected IPC-2581 root element.",
                        opts.PrivacySafeDiagnostics);
                }

                _sawRoot = true;
                _activeAttrTarget = "root";
                return;
            }

            if (reader.LocalNameEquals("Content"u8) && depth == 2)
            {
                EnsureUnique(ref _sawContent, "MFG_IPC_DUP_CONTENT", "Duplicate <Content> section in IPC-2581 document.");
                return;
            }

            if (reader.LocalNameEquals("Ecad"u8) && depth == 2)
            {
                EnsureUnique(ref _sawEcad, "MFG_IPC_DUP_ECAD", "Duplicate <Ecad> section in IPC-2581 document.");
                return;
            }

            if (reader.LocalNameEquals("CadHeader"u8) && depth == 3)
            {
                EnsureUnique(ref _sawCadHeader, "MFG_IPC_DUP_CADHEADER", "Duplicate <CadHeader> section in IPC-2581 document.");
                _skipDepth = 1;
                return;
            }

            if (reader.LocalNameEquals("Bom"u8))
            {
                EnsureUnique(ref _sawBom, "MFG_IPC_DUP_BOM", "Duplicate <Bom> section in IPC-2581 document.");
                return;
            }

            if (reader.LocalNameEquals("Stackup"u8))
            {
                EnsureUnique(ref _sawStackup, "MFG_IPC_DUP_STACKUP", "Duplicate <Stackup> section in IPC-2581 document.");
                _inStackup = true;
                _stackupDepth = depth;
                return;
            }

            if (reader.LocalNameEquals("BomItem"u8))
            {
                if (_inBomItem)
                {
                    throw ManufacturingDiagnostics.Create(
                        ManufacturingFailureKind.InvalidXml,
                        "MFG_IPC_NESTED_BOMITEM",
                        "Nested <BomItem> elements are not allowed in IPC-2581.",
                        opts.PrivacySafeDiagnostics);
                }

                _inBomItem = true;
                _bomItemDepth = depth;
                _bomOemRef = null;
                _bomDesc = null;
                _bomQtyRaw = null;
                _bomCategory = null;
                _bomRefDesCount = 0;
                _activeAttrTarget = "bom";
                return;
            }

            if (_inBomItem && reader.LocalNameEquals("RefDes"u8))
            {
                _bomRefDesCount++;
                _skipDepth = 1;
                return;
            }

            if (reader.LocalNameEquals("Layer"u8) && _inStackup && !_inLogicalNet && !_inBomItem)
            {
                if (_inLayer)
                {
                    throw ManufacturingDiagnostics.Create(
                        ManufacturingFailureKind.InvalidXml,
                        "MFG_IPC_NESTED_LAYER",
                        "Nested <Layer> elements are not allowed inside IPC-2581 <Stackup>.",
                        opts.PrivacySafeDiagnostics);
                }

                _inLayer = true;
                _layerDepth = depth;
                _layerName = null;
                _layerFunc = null;
                _layerSide = null;
                _layerPolarity = null;
                _layerThickness = null;
                _activeAttrTarget = "layer";
                return;
            }

            if (_inLayer && reader.LocalNameEquals("Spec"u8))
            {
                if (_inLayerSpec)
                {
                    throw ManufacturingDiagnostics.Create(
                        ManufacturingFailureKind.InvalidXml,
                        "MFG_IPC_NESTED_SPEC",
                        "Nested <Spec> elements are not allowed inside IPC-2581 <Layer>.",
                        opts.PrivacySafeDiagnostics);
                }

                _inLayerSpec = true;
                _layerSpecDepth = depth;
                _activeAttrTarget = "layerSpec";
                return;
            }

            if (reader.LocalNameEquals("LogicalNet"u8))
            {
                if (_inLogicalNet)
                {
                    throw ManufacturingDiagnostics.Create(
                        ManufacturingFailureKind.InvalidXml,
                        "MFG_IPC_NESTED_NET",
                        "Nested <LogicalNet> elements are not allowed in IPC-2581.",
                        opts.PrivacySafeDiagnostics);
                }

                _inLogicalNet = true;
                _netDepth = depth;
                _netName = null;
                _netPinRefs = 0;
                _activeAttrTarget = "net";
                return;
            }

            if (_inLogicalNet && reader.LocalNameEquals("PinRef"u8))
            {
                _netPinRefs++;
                _skipDepth = 1;
                return;
            }

            if (reader.LocalNameEquals("DfxMeasurement"u8))
            {
                if (_inDfx)
                {
                    throw ManufacturingDiagnostics.Create(
                        ManufacturingFailureKind.InvalidXml,
                        "MFG_IPC_NESTED_DFX",
                        "Nested <DfxMeasurement> elements are not allowed in IPC-2581.",
                        opts.PrivacySafeDiagnostics);
                }

                _inDfx = true;
                _dfxDepth = depth;
                _dfxId = null;
                _dfxSeverity = null;
                _dfxCategory = null;
                _dfxMode = null;
                _dfxRevC = false;
                _activeAttrTarget = "dfx";
                return;
            }

            if (_inDfx && reader.LocalNameEquals("DfxQuery"u8))
            {
                _dfxRevC = true;
                _skipDepth = 1;
                return;
            }

            if (reader.LocalNameEquals("CadData"u8) ||
                reader.LocalNameEquals("Step"u8) ||
                reader.LocalNameEquals("DfxMeasurementList"u8) ||
                reader.LocalNameEquals("DfxDetails"u8) ||
                reader.LocalNameEquals("BomHeader"u8) ||
                reader.LocalNameEquals("LogisticsHeader"u8))
            {
                return;
            }

            if (_inBomItem || _inLayer || _inLogicalNet || _inDfx || depth >= 3)
                _skipDepth = 1;
        }

        private void OnAttribute(ref Utf8XmlReader reader)
        {
            switch (_activeAttrTarget)
            {
                case "root" when reader.LocalNameEquals("revision"u8):
                    string rev = reader.GetString();
                    _revision = rev switch
                    {
                        "B" => Ipc2581Revision.RevB,
                        "C" => Ipc2581Revision.RevC,
                        _ => throw ManufacturingDiagnostics.Create(
                            ManufacturingFailureKind.UnsupportedVersion,
                            "MFG_IPC_UNSUPPORTED_REV",
                            "Unsupported IPC-2581 revision; expected B or C.",
                            opts.PrivacySafeDiagnostics),
                    };
                    break;

                case "bom":
                    if (reader.LocalNameEquals("OEMDesignNumberRef"u8)) _bomOemRef = reader.GetString();
                    else if (reader.LocalNameEquals("description"u8)) _bomDesc = reader.GetString();
                    else if (reader.LocalNameEquals("quantity"u8)) _bomQtyRaw = reader.GetString();
                    else if (reader.LocalNameEquals("category"u8)) _bomCategory = reader.GetString();
                    break;

                case "layer":
                    if (reader.LocalNameEquals("name"u8)) _layerName = reader.GetString();
                    else if (reader.LocalNameEquals("layerFunction"u8)) _layerFunc = reader.GetString();
                    else if (reader.LocalNameEquals("side"u8)) _layerSide = reader.GetString();
                    else if (reader.LocalNameEquals("polarity"u8)) _layerPolarity = reader.GetString();
                    break;

                case "layerSpec":
                    if (reader.LocalNameEquals("thickness"u8))
                    {
                        _layerThickness = ManufacturingDecimalParser.ParseExactDecimalOrThrow(
                            reader.GetString(),
                            "MFG_IPC_INVALID_THICKNESS",
                            "IPC-2581 stackup thickness exceeds exact decimal precision or is invalid.",
                            opts.PrivacySafeDiagnostics);
                    }
                    break;

                case "net":
                    if (reader.LocalNameEquals("name"u8)) _netName = reader.GetString();
                    break;

                case "dfx":
                    if (reader.LocalNameEquals("id"u8)) _dfxId = reader.GetString();
                    else if (reader.LocalNameEquals("severity"u8)) _dfxSeverity = reader.GetString();
                    else if (reader.LocalNameEquals("category"u8)) _dfxCategory = reader.GetString();
                    else if (reader.LocalNameEquals("measurementMode"u8))
                    {
                        _dfxMode = reader.GetString();
                        _dfxRevC = true;
                    }
                    break;
            }
        }

        private void OnEndElement(ref Utf8XmlReader reader)
        {
            int endDepth = reader.CurrentDepth;
            if (_inBomItem && endDepth == _bomItemDepth - 1)
            {
                CommitBomItem();
                return;
            }

            if (_inLayerSpec && endDepth == _layerSpecDepth - 1)
            {
                _inLayerSpec = false;
                return;
            }

            if (_inLayer && endDepth == _layerDepth - 1)
            {
                CommitLayer();
                return;
            }

            if (_inLogicalNet && endDepth == _netDepth - 1)
            {
                CommitNet();
                return;
            }

            if (_inDfx && endDepth == _dfxDepth - 1)
            {
                CommitDfx();
                return;
            }

            if (_inStackup && endDepth == _stackupDepth - 1 && reader.LocalNameEquals("Stackup"u8))
            {
                _inStackup = false;
                return;
            }

            if (endDepth == 0 && reader.LocalNameEquals("IPC-2581"u8))
                _sawRootEnd = true;
        }

        private void CommitBomItem()
        {
            _inBomItem = false;
            if (string.IsNullOrEmpty(_bomQtyRaw))
            {
                throw ManufacturingDiagnostics.Create(
                    ManufacturingFailureKind.MissingRequiredContent,
                    "MFG_IPC_BOM_MISSING_QTY",
                    "IPC-2581 BomItem is missing required quantity attribute.",
                    opts.PrivacySafeDiagnostics);
            }

            decimal qty = ManufacturingDecimalParser.ParseExactDecimalOrThrow(
                _bomQtyRaw,
                "MFG_IPC_BOM_INVALID_QTY",
                "IPC-2581 BomItem quantity is invalid or exceeds exact decimal limits.",
                opts.PrivacySafeDiagnostics);

            try
            {
                _totalBomQty += qty;
            }
            catch (OverflowException ex)
            {
                throw ManufacturingDiagnostics.Create(
                    ManufacturingFailureKind.NumericPrecisionExceeded,
                    "MFG_IPC_BOM_QTY_OVERFLOW",
                    "Aggregate IPC-2581 BomItem quantity overflowed exact decimal range.",
                    opts.PrivacySafeDiagnostics,
                    ex);
            }

            _bomItemCount++;
            _totalRefDes += _bomRefDesCount;
            if (opts.OnBomItem is { } onBom)
            {
                InUserCallback = true;
                try { onBom(new Ipc2581BomItem(_bomOemRef, _bomDesc, qty, _bomCategory, _bomRefDesCount)); }
                finally { InUserCallback = false; }
            }
        }

        private void CommitLayer()
        {
            _inLayer = false;
            if (string.IsNullOrEmpty(_layerName))
            {
                throw ManufacturingDiagnostics.Create(
                    ManufacturingFailureKind.MissingRequiredContent,
                    "MFG_IPC_LAYER_MISSING_NAME",
                    "IPC-2581 Stackup Layer is missing required name attribute.",
                    opts.PrivacySafeDiagnostics);
            }

            _stackupLayerCount++;
            if (opts.OnStackupLayer is { } onLayer)
            {
                InUserCallback = true;
                try { onLayer(new Ipc2581StackupLayer(_layerName, _layerFunc, _layerSide, _layerPolarity, _layerThickness)); }
                finally { InUserCallback = false; }
            }
        }

        private void CommitNet()
        {
            _inLogicalNet = false;
            if (string.IsNullOrEmpty(_netName))
            {
                throw ManufacturingDiagnostics.Create(
                    ManufacturingFailureKind.MissingRequiredContent,
                    "MFG_IPC_NET_MISSING_NAME",
                    "IPC-2581 LogicalNet is missing required name attribute.",
                    opts.PrivacySafeDiagnostics);
            }

            _logicalNetCount++;
            _totalPinRefs += _netPinRefs;
            if (opts.OnNet is { } onNet)
            {
                InUserCallback = true;
                try { onNet(new Ipc2581Net(_netName, _netPinRefs)); }
                finally { InUserCallback = false; }
            }
        }

        private void CommitDfx()
        {
            _inDfx = false;
            if (string.IsNullOrEmpty(_dfxId))
            {
                throw ManufacturingDiagnostics.Create(
                    ManufacturingFailureKind.MissingRequiredContent,
                    "MFG_IPC_DFX_MISSING_ID",
                    "IPC-2581 DfxMeasurement is missing required id attribute.",
                    opts.PrivacySafeDiagnostics);
            }

            _dfxCount++;
            if (_dfxRevC)
                _revCDfxCount++;

            string sev = string.IsNullOrEmpty(_dfxSeverity) ? "UNKNOWN" : _dfxSeverity;
            if (_severityCounts.Count < MaxDistinctSeverities || _severityCounts.ContainsKey(sev))
            {
                CollectionsMarshal.GetValueRefOrAddDefault(_severityCounts, sev, out _)++;
            }
            else
            {
                CollectionsMarshal.GetValueRefOrAddDefault(_severityCounts, "OTHER", out _)++;
            }
            if (opts.OnDfxMeasurement is { } onDfx)
            {
                InUserCallback = true;
                try { onDfx(new Ipc2581DfxMeasurement(_dfxId, _dfxSeverity, _dfxCategory, _dfxMode, _dfxRevC)); }
                finally { InUserCallback = false; }
            }
        }

        internal bool InUserCallback { get; private set; }

        private void EnsureUnique(ref bool flag, string code, string safeMessage)
        {
            if (flag)
                throw ManufacturingDiagnostics.Create(ManufacturingFailureKind.DuplicateElement, code, safeMessage, opts.PrivacySafeDiagnostics);
            flag = true;
        }

        internal Ipc2581Summary Complete(long totalBytesRead)
        {
            if (!_sawRoot || !_sawRootEnd)
            {
                throw ManufacturingDiagnostics.Create(
                    ManufacturingFailureKind.MissingRequiredContent,
                    "MFG_IPC_INCOMPLETE",
                    "IPC-2581 document is incomplete or missing root element.",
                    opts.PrivacySafeDiagnostics);
            }

            if (_revision == Ipc2581Revision.Unknown)
            {
                throw ManufacturingDiagnostics.Create(
                    ManufacturingFailureKind.UnsupportedVersion,
                    "MFG_IPC_MISSING_REV",
                    "IPC-2581 document is missing required revision attribute.",
                    opts.PrivacySafeDiagnostics);
            }

            return new Ipc2581Summary(
                _revision,
                totalBytesRead,
                _bomItemCount,
                _totalBomQty,
                _totalRefDes,
                _stackupLayerCount,
                _logicalNetCount,
                _totalPinRefs,
                _dfxCount,
                _revCDfxCount,
                _severityCounts);
        }
    }
}
