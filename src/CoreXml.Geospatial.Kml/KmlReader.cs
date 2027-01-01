using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Unicode;
using CoreXml.Internal;
using CoreXml.Linking;

namespace CoreXml.Geospatial.Kml;

/// <summary>
/// Streaming, DTD-rejecting KML 2.2/2.3 (+ <c>gx:</c> extensions) reader backed by <see cref="Utf8XmlReader"/>
/// with deny-by-default <see cref="KmlLinkPolicy"/> SSRF enforcement on <c>&lt;NetworkLink&gt;</c> elements.
/// </summary>
public sealed class KmlReader : IDisposable
{
    private const int InitialBufferSize = 65536;
    private const int MaxSingleTokenBytes = 16 * 1024 * 1024;

    private readonly Utf8XmlStreamBuffer _streamBuffer;
    private readonly KmlOptions _options;
    private readonly Utf8XmlReaderOptions _readerOptions;
    private readonly Utf8XmlNamespaceResolver _namespaces;
    private readonly List<PendingAttr> _pendingAttrs = [with(8)];

    private Utf8XmlReaderState _state;
    private bool _disposed;
    private long _featureCount;
    private long _coordinateCount;

    private readonly struct PendingAttr(string prefix, string localName, string value)
    {
        public readonly string Prefix = prefix;
        public readonly string LocalName = localName;
        public readonly string Value = value;
    }

    /// <summary>Creates a streaming KML reader over a UTF-8 stream.</summary>
    public KmlReader(Stream utf8Xml, KmlOptions? options = null, bool leaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        if (!utf8Xml.CanRead)
            throw new ArgumentException("Stream must be readable.", nameof(utf8Xml));

        _options = options ?? KmlOptions.Default;
        _options.Validate();
        _readerOptions = CreateReaderOptions(_options);
        _state = new Utf8XmlReaderState(_readerOptions);
        int maxBufferBytes = _options.MaxDocumentBytes < MaxSingleTokenBytes
            ? (int)(_options.MaxDocumentBytes + 1)
            : MaxSingleTokenBytes;
        int initialBufferSize = Math.Min(InitialBufferSize, maxBufferBytes);
        _namespaces = new Utf8XmlNamespaceResolver(maxBindings: 128);
        try
        {
            var boundedStream = new BoundedKmlReadStream(utf8Xml, _options.MaxDocumentBytes, leaveOpen);
            _streamBuffer = new Utf8XmlStreamBuffer(boundedStream, initialBufferSize, maxBufferBytes: maxBufferBytes, leaveOpen: false);
        }
        catch
        {
            _namespaces.Dispose();
            throw;
        }
    }

    private static Utf8XmlReaderOptions CreateReaderOptions(KmlOptions options, bool skipTrivia = true) =>
        new()
        {
            MaxDepth = options.MaxDepth,
            MaxAttributes = options.MaxAttributes,
            SkipComments = skipTrivia,
            SkipProcessingInstructions = skipTrivia,
            SkipWhitespace = skipTrivia,
        };

    /// <summary>Reads a KML document from UTF-8 bytes directly over <see cref="Utf8XmlReader"/>.</summary>
    public static KmlDocument Read(ReadOnlySpan<byte> utf8Xml, KmlOptions? options = null)
    {
        KmlOptions effective = options ?? KmlOptions.Default;
        effective.Validate();
        if (utf8Xml.Length > effective.MaxDocumentBytes)
        {
            throw new KmlException(
                KmlFailureKind.LimitExceeded,
                string.Create(CultureInfo.InvariantCulture, $"KML document exceeded MaxDocumentBytes ({effective.MaxDocumentBytes})."));
        }
        Utf8XmlReaderOptions readerOptions = CreateReaderOptions(effective, skipTrivia: false);
        using var namespaces = new Utf8XmlNamespaceResolver(maxBindings: 128);
        var pendingAttrs = new List<PendingAttr>(8);
        var state = new Utf8XmlReaderState(readerOptions);
        var parser = new KmlDocumentParser(utf8Xml, streamBuffer: null, effective, readerOptions, namespaces, pendingAttrs, state, featureCount: 0, coordinateCount: 0);
        return parser.ReadDocument();
    }

    /// <summary>Reads a KML document from a UTF-8 stream.</summary>
    public static KmlDocument Read(Stream utf8Xml, KmlOptions? options = null, bool leaveOpen = false)
    {
        using var reader = new KmlReader(utf8Xml, options, leaveOpen);
        return reader.ReadDocument();
    }

    /// <summary>Reads a KML document from a string.</summary>
    public static KmlDocument Read(string xml, KmlOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(xml);
        if (xml.Length == 0)
            return Read([], options);

        KmlOptions effective = options ?? KmlOptions.Default;
        effective.Validate();
        if (xml.Length > effective.MaxDocumentBytes)
        {
            throw new KmlException(
                KmlFailureKind.LimitExceeded,
                string.Create(CultureInfo.InvariantCulture, $"KML document exceeded MaxDocumentBytes ({effective.MaxDocumentBytes})."));
        }
        int byteCount;
        try
        {
            byteCount = XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf8).GetByteCount(xml);
        }
        catch (EncoderFallbackException)
        {
            throw new KmlException(KmlFailureKind.InvalidXml, "KML XML text contains invalid UTF-16 characters.");
        }

        if (byteCount > effective.MaxDocumentBytes)
        {
            throw new KmlException(
                KmlFailureKind.LimitExceeded,
                string.Create(CultureInfo.InvariantCulture, $"KML document exceeded MaxDocumentBytes ({effective.MaxDocumentBytes})."));
        }

        byte[] rented = ArrayPool<byte>.Shared.Rent(byteCount);
        try
        {
            if (Utf8.FromUtf16(xml.AsSpan(), rented, out _, out int written, replaceInvalidSequences: false) != OperationStatus.Done)
                throw new KmlException(KmlFailureKind.InvalidXml, "Invalid UTF-16 surrogate in KML input.");
            return Read(rented.AsSpan(0, written), effective);
        }
        finally
        {
            ZeroingArrayPool.Return(rented);
        }
    }

    /// <summary>Reads and validates the entire KML document.</summary>
    public KmlDocument ReadDocument()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var parser = new KmlDocumentParser([], _streamBuffer, _options, _readerOptions, _namespaces, _pendingAttrs, _state, _featureCount, _coordinateCount);
        try
        {
            return parser.ReadDocument();
        }
        finally
        {
            _state = parser.State;
            _featureCount = parser.FeatureCount;
            _coordinateCount = parser.CoordinateCount;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        try
        {
            _namespaces.Dispose();
        }
        finally
        {
            _streamBuffer.Dispose();
        }
    }

    private ref struct KmlDocumentParser
    {
        private readonly ReadOnlySpan<byte> _span;
        private readonly Utf8XmlStreamBuffer? _streamBuffer;
        private readonly KmlOptions _options;
        private readonly Utf8XmlReaderOptions _readerOptions;
        private readonly Utf8XmlNamespaceResolver _namespaces;
        private readonly List<PendingAttr> _pendingAttrs;

        private int _spanOffset;
        private Utf8XmlReaderState _state;
        private XmlTokenType _tokenType;
        private int _localStart;
        private int _localLength;
        private int _prefixStart;
        private int _prefixLength;
        private int _valueStart;
        private int _valueLength;
        private bool _valueIsEscaped;
        private int _currentDepth;
        private long _featureCount;
        private long _coordinateCount;

        public KmlDocumentParser(
            ReadOnlySpan<byte> span,
            Utf8XmlStreamBuffer? streamBuffer,
            KmlOptions options,
            Utf8XmlReaderOptions readerOptions,
            Utf8XmlNamespaceResolver namespaces,
            List<PendingAttr> pendingAttrs,
            Utf8XmlReaderState state,
            long featureCount,
            long coordinateCount)
        {
            _span = span;
            _streamBuffer = streamBuffer;
            _options = options;
            _readerOptions = readerOptions;
            _namespaces = namespaces;
            _pendingAttrs = pendingAttrs;
            _state = state;
            _featureCount = featureCount;
            _coordinateCount = coordinateCount;
        }

        public readonly Utf8XmlReaderState State => _state;
        public readonly long FeatureCount => _featureCount;
        public readonly long CoordinateCount => _coordinateCount;

        public KmlDocument ReadDocument()
        {
            while (ReadToken())
            {
            if (_tokenType != XmlTokenType.StartElement)
                continue;

            string local = GetLocalName();
            string prefix = GetPrefix();
            ReadAttributesAndPushScope();
            string ns = LookupNamespaceSafe(prefix);
            if (!string.Equals(local, "kml", StringComparison.Ordinal))
                throw new KmlException(KmlFailureKind.InvalidStructure, "Expected root element <kml>.");
            if (_options.RequireKmlNamespace && !string.Equals(ns, KmlConstants.Kml22NamespaceUri, StringComparison.Ordinal))
                throw new KmlException(KmlFailureKind.InvalidStructure, $"Expected KML 2.2/2.3 namespace '{KmlConstants.Kml22NamespaceUri}'.");

            var doc = new KmlDocument { Hint = FindPendingAttr("hint") };
            int targetDepth = _currentDepth - 1;
            while (ReadToken())
            {
                if (_tokenType == XmlTokenType.EndElement && _currentDepth == targetDepth)
                {
                    _namespaces.PopScope();
                    return doc;
                }
                if (_tokenType != XmlTokenType.StartElement)
                    continue;

                string childLocal = GetLocalName();
                string childPrefix = GetPrefix();
                ReadAttributesAndPushScope();
                string childNs = LookupNamespaceSafe(childPrefix);
                KmlFeature? feature = TryReadFeature(childLocal, childNs);
                if (feature is not null)
                    doc.Feature = feature;
                else
                    SkipCurrentElement();
            }

            throw new KmlException(KmlFailureKind.InvalidXml, "Unexpected end of KML document before </kml>.");
        }

        throw new KmlException(KmlFailureKind.InvalidXml, "KML document contains no root element.");
        }

        private KmlFeature? TryReadFeature(string local, string ns)
    {
        if (!IsKmlNamespace(ns))
            return null;

        return local switch
        {
            "Document" => ReadContainer(isDocument: true),
            "Folder" => ReadContainer(isDocument: false),
            "Placemark" => ReadPlacemark(),
            "NetworkLink" => ReadNetworkLink(),
            _ => null,
        };
    }

    private void CountFeature()
    {
        if (++_featureCount > _options.MaxFeatures)
            throw new KmlException(KmlFailureKind.LimitExceeded, string.Create(CultureInfo.InvariantCulture, $"KML feature count exceeded MaxFeatures ({_options.MaxFeatures})."));
    }

    private KmlContainer ReadContainer(bool isDocument)
    {
        CountFeature();
        var container = new KmlContainer(isDocument) { Id = FindPendingAttr("id") };
        int targetDepth = _currentDepth - 1;
        while (ReadToken())
        {
            if (_tokenType == XmlTokenType.EndElement && _currentDepth == targetDepth)
            {
                _namespaces.PopScope();
                return container;
            }
            if (_tokenType != XmlTokenType.StartElement)
                continue;

            string local = GetLocalName();
            string prefix = GetPrefix();
            ReadAttributesAndPushScope();
            string ns = LookupNamespaceSafe(prefix);
            if (!TryReadCommonFeatureField(container, local, ns))
            {
                KmlFeature? child = TryReadFeature(local, ns);
                if (child is not null)
                    container.Features.Add(child);
                else
                    SkipCurrentElement();
            }
        }
        throw new KmlException(KmlFailureKind.InvalidXml, "Unexpected end of KML inside container.");
    }

    private KmlPlacemark ReadPlacemark()
    {
        CountFeature();
        var placemark = new KmlPlacemark { Id = FindPendingAttr("id") };
        int targetDepth = _currentDepth - 1;
        while (ReadToken())
        {
            if (_tokenType == XmlTokenType.EndElement && _currentDepth == targetDepth)
            {
                _namespaces.PopScope();
                return placemark;
            }
            if (_tokenType != XmlTokenType.StartElement)
                continue;

            string local = GetLocalName();
            string prefix = GetPrefix();
            ReadAttributesAndPushScope();
            string ns = LookupNamespaceSafe(prefix);
            if (!TryReadCommonFeatureField(placemark, local, ns))
            {
                KmlGeometry? geom = TryReadGeometry(local, ns);
                if (geom is not null)
                    placemark.Geometry = geom;
                else
                    SkipCurrentElement();
            }
        }
        throw new KmlException(KmlFailureKind.InvalidXml, "Unexpected end of KML inside <Placemark>.");
    }

    private KmlNetworkLink ReadNetworkLink()
    {
        CountFeature();
        var link = new KmlNetworkLink { Id = FindPendingAttr("id") };
        bool seenLink = false;
        int targetDepth = _currentDepth - 1;
        while (ReadToken())
        {
            if (_tokenType == XmlTokenType.EndElement && _currentDepth == targetDepth)
            {
                _namespaces.PopScope();
                return link;
            }
            if (_tokenType != XmlTokenType.StartElement)
                continue;

            string local = GetLocalName();
            string prefix = GetPrefix();
            ReadAttributesAndPushScope();
            string ns = LookupNamespaceSafe(prefix);
            if (!TryReadCommonFeatureField(link, local, ns))
            {
                if (IsKmlNamespace(ns) && (string.Equals(local, "Link", StringComparison.Ordinal) || string.Equals(local, "Url", StringComparison.Ordinal)))
                {
                    if (seenLink)
                        throw new KmlException(KmlFailureKind.InvalidStructure, "Duplicate <Link>/<Url> element inside <NetworkLink>.");
                    seenLink = true;
                    ReadLinkElement(link);
                }
                else
                {
                    SkipCurrentElement();
                }
            }
        }
        throw new KmlException(KmlFailureKind.InvalidXml, "Unexpected end of KML inside <NetworkLink>.");
    }

    private void ReadLinkElement(KmlNetworkLink target)
    {
        bool seenHref = false;
        int targetDepth = _currentDepth - 1;
        while (ReadToken())
        {
            if (_tokenType == XmlTokenType.EndElement && _currentDepth == targetDepth)
            {
                _namespaces.PopScope();
                return;
            }
            if (_tokenType != XmlTokenType.StartElement)
                continue;

            string local = GetLocalName();
            ReadAttributesAndPushScope();
            switch (local)
            {
                case "href":
                    if (seenHref)
                        throw new KmlException(KmlFailureKind.InvalidStructure, "Duplicate <href> element inside <Link>/<Url>.");
                    seenHref = true;
                    string href = ReadElementText().Trim();
                    if (href.Length == 0)
                        throw new KmlException(KmlFailureKind.InvalidStructure, "Empty or whitespace-only <href> element inside <Link>/<Url>.");
                    EnforceLinkPolicy(href);
                    target.Href = href;
                    break;
                case "refreshMode":
                    target.RefreshMode = ReadElementText().Trim();
                    break;
                case "refreshInterval":
                    string raw = ReadElementText().Trim();
                    if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double interval) || !double.IsFinite(interval) || interval < 0)
                        throw new KmlException(KmlFailureKind.InvalidStructure, "Invalid KML refreshInterval value.");
                    target.RefreshInterval = interval;
                    break;
                default:
                    SkipCurrentElement();
                    break;
            }
        }
        throw new KmlException(KmlFailureKind.InvalidXml, "Unexpected end of KML inside <Link>.");
    }

    private readonly void EnforceLinkPolicy(string href)
    {
        XmlLinkUriDecision decision = _options.LinkPolicy.Evaluate(href, _options.BaseUri);
        if (!decision.IsAllowed && _options.LinkPolicy.ThrowOnDenied)
            throw new KmlException(KmlFailureKind.NetworkLinkDenied, $"{decision.ReasonCode}: {decision.Reason}", href);
    }

    private bool TryReadCommonFeatureField(KmlFeature feature, string local, string ns)
    {
        if (!IsKmlNamespace(ns))
            return false;

        switch (local)
        {
            case "name":
                feature.Name = ReadElementText();
                return true;
            case "description":
                feature.Description = ReadElementText();
                return true;
            case "styleUrl":
                feature.StyleUrl = ReadElementText().Trim();
                return true;
            case "visibility":
                feature.Visibility = ParseKmlBoolean(ReadElementText().Trim());
                return true;
            case "ExtendedData":
                ReadExtendedData(feature.ExtendedData);
                return true;
            default:
                return false;
        }
    }

    private void ReadExtendedData(IList<KmlDataItem> target)
    {
        int targetDepth = _currentDepth - 1;
        while (ReadToken())
        {
            if (_tokenType == XmlTokenType.EndElement && _currentDepth == targetDepth)
            {
                _namespaces.PopScope();
                return;
            }
            if (_tokenType != XmlTokenType.StartElement)
                continue;

            string local = GetLocalName();
            ReadAttributesAndPushScope();
            if (string.Equals(local, "Data", StringComparison.Ordinal))
            {
                string name = FindPendingAttr("name") ?? string.Empty;
                var item = new KmlDataItem { Name = name };
                int dataDepth = _currentDepth - 1;
                while (ReadToken())
                {
                    if (_tokenType == XmlTokenType.EndElement && _currentDepth == dataDepth)
                    {
                        _namespaces.PopScope();
                        break;
                    }
                    if (_tokenType != XmlTokenType.StartElement)
                        continue;
                    string subLocal = GetLocalName();
                    ReadAttributesAndPushScope();
                    switch (subLocal)
                    {
                        case "displayName":
                            item.DisplayName = ReadElementText();
                            break;
                        case "value":
                            item.Value = ReadElementText();
                            break;
                        default:
                            SkipCurrentElement();
                            break;
                    }
                }
                target.Add(item);
            }
            else
            {
                SkipCurrentElement();
            }
        }
        throw new KmlException(KmlFailureKind.InvalidXml, "Unexpected end of KML inside <ExtendedData>.");
    }

    private KmlGeometry? TryReadGeometry(string local, string ns)
    {
        if (string.Equals(ns, KmlConstants.GxNamespaceUri, StringComparison.Ordinal) && string.Equals(local, "Track", StringComparison.Ordinal))
            return ReadGxTrack();

        if (!IsKmlNamespace(ns))
            return null;

        return local switch
        {
            "Point" => ReadPoint(),
            "LineString" => ReadLineString(),
            "LinearRing" => ReadLinearRing(),
            "Polygon" => ReadPolygon(),
            "MultiGeometry" => ReadMultiGeometry(),
            _ => null,
        };
    }

    private KmlPoint ReadPoint()
    {
        var point = new KmlPoint();
        int targetDepth = _currentDepth - 1;
        while (ReadToken())
        {
            if (_tokenType == XmlTokenType.EndElement && _currentDepth == targetDepth)
            {
                _namespaces.PopScope();
                return point;
            }
            if (_tokenType != XmlTokenType.StartElement)
                continue;

            string local = GetLocalName();
            string prefix = GetPrefix();
            ReadAttributesAndPushScope();
            string ns = LookupNamespaceSafe(prefix);
            if (TryReadAltitudeMode(point, local, ns))
                continue;
            if (string.Equals(local, "coordinates", StringComparison.Ordinal))
            {
                var coords = new List<KmlCoordinate>(1);
                ParseCoordinates(ReadElementText(), coords);
                if (coords.Count != 1)
                    throw new KmlException(KmlFailureKind.InvalidCoordinate, string.Create(CultureInfo.InvariantCulture, $"<Point> expected exactly 1 coordinate, got {coords.Count}."));
                point.Coordinate = coords[0];
            }
            else
            {
                SkipCurrentElement();
            }
        }
        throw new KmlException(KmlFailureKind.InvalidXml, "Unexpected end of KML inside <Point>.");
    }

    private KmlLineString ReadLineString()
    {
        var line = new KmlLineString();
        int targetDepth = _currentDepth - 1;
        while (ReadToken())
        {
            if (_tokenType == XmlTokenType.EndElement && _currentDepth == targetDepth)
            {
                _namespaces.PopScope();
                return line;
            }
            if (_tokenType != XmlTokenType.StartElement)
                continue;

            string local = GetLocalName();
            string prefix = GetPrefix();
            ReadAttributesAndPushScope();
            string ns = LookupNamespaceSafe(prefix);
            if (TryReadAltitudeMode(line, local, ns))
                continue;
            switch (local)
            {
                case "tessellate":
                    line.Tessellate = ParseKmlBoolean(ReadElementText().Trim());
                    break;
                case "coordinates":
                    ParseCoordinates(ReadElementText(), line.Coordinates);
                    break;
                default:
                    SkipCurrentElement();
                    break;
            }
        }
        throw new KmlException(KmlFailureKind.InvalidXml, "Unexpected end of KML inside <LineString>.");
    }

    private KmlLinearRing ReadLinearRing()
    {
        var ring = new KmlLinearRing();
        int targetDepth = _currentDepth - 1;
        while (ReadToken())
        {
            if (_tokenType == XmlTokenType.EndElement && _currentDepth == targetDepth)
            {
                _namespaces.PopScope();
                return ring;
            }
            if (_tokenType != XmlTokenType.StartElement)
                continue;

            string local = GetLocalName();
            string prefix = GetPrefix();
            ReadAttributesAndPushScope();
            string ns = LookupNamespaceSafe(prefix);
            if (TryReadAltitudeMode(ring, local, ns))
                continue;
            if (string.Equals(local, "coordinates", StringComparison.Ordinal))
                ParseCoordinates(ReadElementText(), ring.Coordinates);
            else
                SkipCurrentElement();
        }
        throw new KmlException(KmlFailureKind.InvalidXml, "Unexpected end of KML inside <LinearRing>.");
    }

    private KmlPolygon ReadPolygon()
    {
        var poly = new KmlPolygon();
        int targetDepth = _currentDepth - 1;
        while (ReadToken())
        {
            if (_tokenType == XmlTokenType.EndElement && _currentDepth == targetDepth)
            {
                _namespaces.PopScope();
                return poly;
            }
            if (_tokenType != XmlTokenType.StartElement)
                continue;

            string local = GetLocalName();
            string prefix = GetPrefix();
            ReadAttributesAndPushScope();
            string ns = LookupNamespaceSafe(prefix);
            if (TryReadAltitudeMode(poly, local, ns))
                continue;
            switch (local)
            {
                case "outerBoundaryIs":
                    poly.OuterBoundary = ReadBoundaryRing();
                    break;
                case "innerBoundaryIs":
                    if (ReadBoundaryRing() is KmlLinearRing inner)
                        poly.InnerBoundaries.Add(inner);
                    break;
                default:
                    SkipCurrentElement();
                    break;
            }
        }
        throw new KmlException(KmlFailureKind.InvalidXml, "Unexpected end of KML inside <Polygon>.");
    }

    private KmlLinearRing? ReadBoundaryRing()
    {
        KmlLinearRing? ring = null;
        int targetDepth = _currentDepth - 1;
        while (ReadToken())
        {
            if (_tokenType == XmlTokenType.EndElement && _currentDepth == targetDepth)
            {
                _namespaces.PopScope();
                return ring;
            }
            if (_tokenType != XmlTokenType.StartElement)
                continue;
            string local = GetLocalName();
            ReadAttributesAndPushScope();
            if (string.Equals(local, "LinearRing", StringComparison.Ordinal))
                ring = ReadLinearRing();
            else
                SkipCurrentElement();
        }
        throw new KmlException(KmlFailureKind.InvalidXml, "Unexpected end of KML inside boundary element.");
    }

    private KmlMultiGeometry ReadMultiGeometry()
    {
        var multi = new KmlMultiGeometry();
        int targetDepth = _currentDepth - 1;
        while (ReadToken())
        {
            if (_tokenType == XmlTokenType.EndElement && _currentDepth == targetDepth)
            {
                _namespaces.PopScope();
                return multi;
            }
            if (_tokenType != XmlTokenType.StartElement)
                continue;
            string local = GetLocalName();
            string prefix = GetPrefix();
            ReadAttributesAndPushScope();
            string ns = LookupNamespaceSafe(prefix);
            KmlGeometry? child = TryReadGeometry(local, ns);
            if (child is not null)
                multi.Geometries.Add(child);
            else
                SkipCurrentElement();
        }
        throw new KmlException(KmlFailureKind.InvalidXml, "Unexpected end of KML inside <MultiGeometry>.");
    }

    private KmlGxTrack ReadGxTrack()
    {
        var track = new KmlGxTrack();
        int targetDepth = _currentDepth - 1;
        while (ReadToken())
        {
            if (_tokenType == XmlTokenType.EndElement && _currentDepth == targetDepth)
            {
                _namespaces.PopScope();
                return track;
            }
            if (_tokenType != XmlTokenType.StartElement)
                continue;

            string local = GetLocalName();
            string prefix = GetPrefix();
            ReadAttributesAndPushScope();
            string ns = LookupNamespaceSafe(prefix);
            if (TryReadAltitudeMode(track, local, ns))
                continue;
            if (IsKmlNamespace(ns) && string.Equals(local, "when", StringComparison.Ordinal))
            {
                string when = ReadElementText().Trim();
                if (when.Length > 0 && !IsValidKmlDateTime(when.AsSpan()))
                    throw new KmlException(KmlFailureKind.InvalidStructure, "Invalid KML <when> dateTime value.");
                track.When.Add(when);
            }
            else if (string.Equals(ns, KmlConstants.GxNamespaceUri, StringComparison.Ordinal) && string.Equals(local, "coord", StringComparison.Ordinal))
            {
                track.Coordinates.Add(ParseGxCoord(ReadElementText()));
            }
            else
            {
                SkipCurrentElement();
            }
        }
        throw new KmlException(KmlFailureKind.InvalidXml, "Unexpected end of KML inside <gx:Track>.");
    }

    private static bool IsValidKmlDateTime(ReadOnlySpan<char> value)
    {
        // OGC KML 2.2 kml:dateTimeType: gYear | gYearMonth | date | dateTime
        if (value.Length == 4)
            return TryParseFixedDigits(value, 0, 4, out int y4) && y4 >= 1;

        if (value.Length == 7)
            return value[4] == '-' &&
                   TryParseFixedDigits(value, 0, 4, out int y7) && y7 >= 1 &&
                   TryParseFixedDigits(value, 5, 2, out int m7) && m7 is >= 1 and <= 12;

        if (value.Length < 10)
            return false;

        if (value[4] != '-' || value[7] != '-' ||
            !TryParseFixedDigits(value, 0, 4, out int year) || year < 1 ||
            !TryParseFixedDigits(value, 5, 2, out int month) || month is < 1 or > 12 ||
            !TryParseFixedDigits(value, 8, 2, out int day) || day < 1 || day > DateTime.DaysInMonth(year, month))
        {
            return false;
        }

        int pos = 10;
        if (pos == value.Length)
            return true;

        if (value[pos] == 'T')
        {
            if (value.Length < 19 || value[13] != ':' || value[16] != ':' ||
                !TryParseFixedDigits(value, 11, 2, out int hour) ||
                !TryParseFixedDigits(value, 14, 2, out int minute) ||
                !TryParseFixedDigits(value, 17, 2, out int second))
            {
                return false;
            }

            pos = 19;
            bool allFracZero = true;
            if (pos < value.Length && value[pos] == '.')
            {
                pos++;
                int fracStart = pos;
                while (pos < value.Length && (uint)(value[pos] - '0') <= 9)
                {
                    if (value[pos] != '0')
                        allFracZero = false;
                    pos++;
                }
                if (pos == fracStart)
                    return false;
            }

            bool validTime = (hour <= 23 && minute <= 59 && second <= 59) ||
                             (hour == 24 && minute == 0 && second == 0 && allFracZero);
            if (!validTime)
                return false;

            if (pos == value.Length)
                return true;
        }

        char tz = value[pos];
        if (tz == 'Z')
            return pos + 1 == value.Length;

        if (tz is '+' or '-' &&
            pos + 6 == value.Length &&
            value[pos + 3] == ':' &&
            TryParseFixedDigits(value, pos + 1, 2, out int offHour) &&
            TryParseFixedDigits(value, pos + 4, 2, out int offMin))
        {
            return offHour <= 14 && offMin <= 59 && (offHour < 14 || offMin == 0);
        }

        return false;
    }

    private static bool TryParseFixedDigits(ReadOnlySpan<char> span, int start, int length, out int value)
    {
        int result = 0;
        for (int i = 0; i < length; i++)
        {
            int d = span[start + i] - '0';
            if ((uint)d > 9)
            {
                value = 0;
                return false;
            }
            result = (result * 10) + d;
        }
        value = result;
        return true;
    }

    private bool TryReadAltitudeMode(KmlGeometry geom, string local, string ns)
    {
        if (string.Equals(local, "altitudeMode", StringComparison.Ordinal))
        {
            if (string.Equals(ns, KmlConstants.GxNamespaceUri, StringComparison.Ordinal))
            {
                geom.AltitudeMode = ReadElementText().Trim();
                geom.IsGxAltitudeMode = true;
                return true;
            }
            if (IsKmlNamespace(ns))
            {
                geom.AltitudeMode = ReadElementText().Trim();
                geom.IsGxAltitudeMode = false;
                return true;
            }
        }
        return false;
    }

    private void ParseCoordinates(string raw, IList<KmlCoordinate> destination)
    {
        ReadOnlySpan<char> span = raw.AsSpan();
        int pos = 0;
        while (pos < span.Length)
        {
            while (pos < span.Length && char.IsWhiteSpace(span[pos]))
                pos++;
            if (pos >= span.Length)
                break;

            int end = pos;
            while (end < span.Length && !char.IsWhiteSpace(span[end]))
                end++;

            ReadOnlySpan<char> tuple = span[pos..end];
            pos = end;

            int c1 = tuple.IndexOf(',');
            if (c1 < 0)
                throw new KmlException(KmlFailureKind.InvalidCoordinate, "Invalid KML coordinate tuple.");
            ReadOnlySpan<char> rest = tuple[(c1 + 1)..];
            int c2 = rest.IndexOf(',');
            ReadOnlySpan<char> lonSpan = tuple[..c1];
            ReadOnlySpan<char> latSpan = c2 < 0 ? rest : rest[..c2];
            double lon = ParseFiniteCoord(lonSpan, "longitude");
            double lat = ParseFiniteCoord(latSpan, "latitude");
            double? alt = null;
            if (c2 >= 0)
            {
                ReadOnlySpan<char> altSpan = rest[(c2 + 1)..];
                if (altSpan.IndexOf(',') >= 0)
                    throw new KmlException(KmlFailureKind.InvalidCoordinate, "Too many components in KML coordinate tuple.");
                alt = ParseFiniteCoord(altSpan, "altitude");
            }

            var coord = new KmlCoordinate(lon, lat, alt);
            coord.Validate();
            if (++_coordinateCount > _options.MaxCoordinates)
                throw new KmlException(KmlFailureKind.LimitExceeded, string.Create(CultureInfo.InvariantCulture, $"KML coordinate count exceeded MaxCoordinates ({_options.MaxCoordinates})."));
            destination.Add(coord);
        }
    }

    private KmlCoordinate ParseGxCoord(string raw)
    {
        ReadOnlySpan<char> span = raw.AsSpan().Trim();
        int s1 = IndexOfWhitespace(span);
        if (s1 < 0)
            throw new KmlException(KmlFailureKind.InvalidCoordinate, "Invalid KML gx:coord value.");
        double lon = ParseFiniteCoord(span[..s1], "longitude");
        span = span[(s1 + 1)..].TrimStart();
        int s2 = IndexOfWhitespace(span);
        double lat;
        double? alt = null;
        if (s2 < 0)
        {
            lat = ParseFiniteCoord(span, "latitude");
        }
        else
        {
            lat = ParseFiniteCoord(span[..s2], "latitude");
            ReadOnlySpan<char> altSpan = span[(s2 + 1)..].Trim();
            if (!altSpan.IsEmpty)
                alt = ParseFiniteCoord(altSpan, "altitude");
        }

        var coord = new KmlCoordinate(lon, lat, alt);
        coord.Validate();
        if (++_coordinateCount > _options.MaxCoordinates)
            throw new KmlException(KmlFailureKind.LimitExceeded, string.Create(CultureInfo.InvariantCulture, $"KML coordinate count exceeded MaxCoordinates ({_options.MaxCoordinates})."));
        return coord;
    }

    private static int IndexOfWhitespace(ReadOnlySpan<char> span)
    {
        for (int i = 0; i < span.Length; i++)
        {
            if (char.IsWhiteSpace(span[i]))
                return i;
        }
        return -1;
    }

    private static double ParseFiniteCoord(ReadOnlySpan<char> text, string component)
    {
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || !double.IsFinite(value))
            throw new KmlException(KmlFailureKind.InvalidCoordinate, $"Invalid finite KML {component} value.");
        return value;
    }

    private static bool ParseKmlBoolean(string text) => text switch
    {
        "1" or "true" => true,
        "0" or "false" => false,
        _ => throw new KmlException(KmlFailureKind.InvalidStructure, "Invalid KML boolean value."),
    };

    private readonly bool IsKmlNamespace(string ns) =>
        !_options.RequireKmlNamespace
        || string.Equals(ns, KmlConstants.Kml22NamespaceUri, StringComparison.Ordinal)
        || string.IsNullOrEmpty(ns);

    private void SkipCurrentElement()
    {
        int targetDepth = _currentDepth - 1;
        while (ReadToken())
        {
            if (_tokenType == XmlTokenType.StartElement)
            {
                ReadAttributesAndPushScope();
            }
            else if (_tokenType == XmlTokenType.EndElement)
            {
                _namespaces.PopScope();
                if (_currentDepth == targetDepth)
                    return;
            }
        }
        throw new KmlException(KmlFailureKind.InvalidXml, "Unexpected end of KML while skipping element.");
    }

    private string ReadElementText()
    {
        int targetDepth = _currentDepth - 1;
        long maxTextChars = Math.Min(_options.MaxDocumentBytes, MaxSingleTokenBytes);
        long totalChars = 0;
        StringBuilder? sb = null;
        string? first = null;
        while (ReadToken())
        {
            if (_tokenType == XmlTokenType.EndElement && _currentDepth == targetDepth)
            {
                _namespaces.PopScope();
                return sb is not null ? sb.ToString() : first ?? string.Empty;
            }
            if (_tokenType is XmlTokenType.Text or XmlTokenType.CData)
            {
                string chunk = GetString();
                totalChars += chunk.Length;
                if (totalChars > maxTextChars)
                {
                    throw new KmlException(
                        KmlFailureKind.LimitExceeded,
                        string.Create(CultureInfo.InvariantCulture, $"KML element text exceeded maximum permitted length ({maxTextChars} characters)."));
                }
                if (first is null)
                {
                    first = chunk;
                }
                else
                {
                    sb ??= new StringBuilder(first);
                    sb.Append(chunk);
                }
            }
            else if (_tokenType == XmlTokenType.StartElement)
            {
                throw new KmlException(KmlFailureKind.InvalidStructure, "Unexpected child element where scalar text was expected.");
            }
        }
        throw new KmlException(KmlFailureKind.InvalidXml, "Unexpected end of KML while reading element text.");
    }

    private void ReadAttributesAndPushScope()
    {
        _pendingAttrs.Clear();
        _namespaces.PushScope();
        while (PeekIsAttribute())
        {
            _ = ReadToken();
            string prefix = GetPrefix();
            string local = GetLocalName();
            string value = GetString();
            if ((string.IsNullOrEmpty(prefix) && string.Equals(local, "xmlns", StringComparison.Ordinal))
                || string.Equals(prefix, "xmlns", StringComparison.Ordinal))
            {
                string declaredPrefix = string.IsNullOrEmpty(prefix) ? string.Empty : local;
                try
                {
                    _namespaces.Declare(declaredPrefix.AsSpan(), value.AsSpan());
                }
                catch (Exception ex) when (ex is XmlProcessingException or InvalidOperationException or FormatException or ArgumentException)
                {
                    throw new KmlException(KmlFailureKind.InvalidXml, "Invalid XML namespace declaration in KML document.");
                }
            }
            _pendingAttrs.Add(new PendingAttr(prefix, local, value));
        }
    }

    private readonly bool PeekIsAttribute()
    {
        if (_streamBuffer is null)
        {
            ReadOnlySpan<byte> remaining = _span[_spanOffset..];
            if (remaining.IsEmpty)
                return false;

            var peek = new Utf8XmlReader(remaining, isFinalBlock: true, _state);
            try
            {
                return peek.Read() && peek.TokenType == XmlTokenType.Attribute;
            }
            catch (XmlProcessingException)
            {
                throw new KmlException(KmlFailureKind.InvalidXml, "Malformed KML XML document.");
            }
            catch (FormatException)
            {
                throw new KmlException(KmlFailureKind.InvalidXml, "Malformed KML XML document.");
            }
        }

        while (true)
        {
            if (_streamBuffer.Buffer.IsEmpty && !_streamBuffer.IsEndOfStream)
                FillBuffer();
            if (_streamBuffer.Buffer.IsEmpty && _streamBuffer.IsEndOfStream)
                return false;

            var peek = new Utf8XmlReader(_streamBuffer.Buffer, _streamBuffer.IsEndOfStream, _state);
            try
            {
                if (peek.Read())
                    return peek.TokenType == XmlTokenType.Attribute;
            }
            catch (XmlProcessingException)
            {
                throw new KmlException(KmlFailureKind.InvalidXml, "Malformed KML XML document.");
            }
            catch (FormatException)
            {
                throw new KmlException(KmlFailureKind.InvalidXml, "Malformed KML XML document.");
            }

            if (_streamBuffer.IsEndOfStream)
                return false;
            int prev = _streamBuffer.Buffer.Length;
            FillBuffer();
            if (_streamBuffer.Buffer.Length == prev && _streamBuffer.IsEndOfStream)
                continue;
        }
    }

    private bool ReadToken()
    {
        if (_streamBuffer is null)
        {
            ReadOnlySpan<byte> remaining = _span[_spanOffset..];
            if (remaining.IsEmpty)
            {
                _tokenType = XmlTokenType.None;
                return false;
            }

            var reader = new Utf8XmlReader(remaining, isFinalBlock: true, _state);
            try
            {
                long prevConsumed = 0;
                while (reader.Read())
                {
                    long consumedNow = reader.BytesConsumed;
                    if (consumedNow - prevConsumed > MaxSingleTokenBytes)
                        throw new KmlException(KmlFailureKind.LimitExceeded, "Single XML token exceeded maximum buffer size (16 MiB).");

                    XmlTokenType tokenType = reader.TokenType;
                    if (tokenType is XmlTokenType.Comment or XmlTokenType.ProcessingInstruction or XmlTokenType.Whitespace)
                    {
                        prevConsumed = consumedNow;
                        continue;
                    }

                    int tokenBase = _spanOffset;
                    _state = reader.CurrentState;
                    _tokenType = tokenType;
                    _currentDepth = reader.CurrentDepth;
                    _valueIsEscaped = reader.ValueIsEscaped;
                    _localStart = reader.TryGetLocalNameRange(out int localRel, out _localLength) && _localLength > 0 ? tokenBase + localRel : 0;
                    _prefixStart = reader.TryGetPrefixRange(out int prefixRel, out _prefixLength) && _prefixLength > 0 ? tokenBase + prefixRel : 0;
                    _valueStart = reader.TryGetValueRange(out int valueRel, out _valueLength) && _valueLength > 0 ? tokenBase + valueRel : 0;
                    if (_localLength > MaxSingleTokenBytes || _prefixLength > MaxSingleTokenBytes || _valueLength > MaxSingleTokenBytes)
                        throw new KmlException(KmlFailureKind.LimitExceeded, "Single XML token exceeded maximum buffer size (16 MiB).");
                    _spanOffset += (int)consumedNow;
                    return true;
                }
            }
            catch (XmlProcessingException)
            {
                throw new KmlException(KmlFailureKind.InvalidXml, "Malformed KML XML document.");
            }
            catch (FormatException)
            {
                throw new KmlException(KmlFailureKind.InvalidXml, "Malformed KML XML document.");
            }

            _spanOffset = _span.Length;
            _tokenType = XmlTokenType.None;
            return false;
        }

        while (true)
        {
            if (_streamBuffer.Buffer.IsEmpty && !_streamBuffer.IsEndOfStream)
                FillBuffer();
            if (_streamBuffer.Buffer.IsEmpty && _streamBuffer.IsEndOfStream)
            {
                _tokenType = XmlTokenType.None;
                return false;
            }

            var reader = new Utf8XmlReader(_streamBuffer.Buffer, _streamBuffer.IsEndOfStream, _state);
            try
            {
                if (reader.Read())
                {
                    int tokenBase = _streamBuffer.BufferOffset;
                    int consumed = (int)reader.BytesConsumed;
                    _state = reader.CurrentState;
                    _tokenType = reader.TokenType;
                    _currentDepth = reader.CurrentDepth;
                    _valueIsEscaped = reader.ValueIsEscaped;
                    _localStart = reader.TryGetLocalNameRange(out int localRel, out _localLength) && _localLength > 0 ? tokenBase + localRel : 0;
                    _prefixStart = reader.TryGetPrefixRange(out int prefixRel, out _prefixLength) && _prefixLength > 0 ? tokenBase + prefixRel : 0;
                    _valueStart = reader.TryGetValueRange(out int valueRel, out _valueLength) && _valueLength > 0 ? tokenBase + valueRel : 0;
                    _streamBuffer.Advance(consumed);
                    return true;
                }

                int partialConsumed = (int)reader.BytesConsumed;
                if (partialConsumed > 0)
                {
                    _state = reader.CurrentState;
                    _streamBuffer.Advance(partialConsumed);
                }
            }
            catch (XmlProcessingException)
            {
                throw new KmlException(KmlFailureKind.InvalidXml, "Malformed KML XML document.");
            }
            catch (FormatException)
            {
                throw new KmlException(KmlFailureKind.InvalidXml, "Malformed KML XML document.");
            }

            if (_streamBuffer.IsEndOfStream)
            {
                _tokenType = XmlTokenType.None;
                return false;
            }

            int prev = _streamBuffer.Buffer.Length;
            FillBuffer();
            if (_streamBuffer.Buffer.Length == prev && _streamBuffer.IsEndOfStream)
                continue;
        }
    }

    private readonly void FillBuffer()
    {
        if (!_streamBuffer!.TryFill(InitialBufferSize / 2) && _streamBuffer.IsBufferLimitReached)
            throw new KmlException(KmlFailureKind.LimitExceeded, "Single XML token exceeded maximum buffer size (16 MiB).");
    }

    private readonly ReadOnlySpan<byte> GetRetainedSlice(int start, int length) =>
        _streamBuffer is null ? _span.Slice(start, length) : _streamBuffer.GetRetainedSlice(start, length);

    private readonly string GetLocalName() => _localLength == 0 ? string.Empty : Encoding.UTF8.GetString(GetRetainedSlice(_localStart, _localLength));
    private readonly string GetPrefix() => _prefixLength == 0 ? string.Empty : Encoding.UTF8.GetString(GetRetainedSlice(_prefixStart, _prefixLength));

    private readonly string GetString()
    {
        if (_valueLength == 0)
            return string.Empty;
        ReadOnlySpan<byte> raw = GetRetainedSlice(_valueStart, _valueLength);
        if (!_valueIsEscaped)
            return Encoding.UTF8.GetString(raw);

        byte[]? rented = null;
        StackBuffer256<byte> destStorage = default;
        try
        {
            Span<byte> dest = raw.Length <= 256 ? destStorage.AsSpan() : (rented = ArrayPool<byte>.Shared.Rent(raw.Length));
            while (true)
            {
                try
                {
                    if (Utf8XmlReader.TryUnescapeUtf8(raw, _tokenType, _readerOptions.Version, dest, out int written))
                        return Encoding.UTF8.GetString(dest[..written]);
                }
                catch (FormatException)
                {
                    throw new KmlException(KmlFailureKind.InvalidXml, "Invalid XML escape sequence in KML document.");
                }
                byte[] grown = ArrayPool<byte>.Shared.Rent(checked(dest.Length * 2));
                if (rented is not null)
                    ZeroingArrayPool.Return(rented);
                rented = grown;
                dest = grown;
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(destStorage.AsSpan());
            if (rented is not null)
                ZeroingArrayPool.Return(rented);
        }
    }

    private readonly string LookupNamespaceSafe(string prefix)
    {
        try
        {
            return _namespaces.LookupNamespace(prefix.AsSpan());
        }
        catch (Exception ex) when (ex is XmlProcessingException or InvalidOperationException or FormatException)
        {
            throw new KmlException(KmlFailureKind.InvalidXml, "Invalid or undeclared XML namespace prefix in KML document.");
        }
    }

    private readonly string? FindPendingAttr(string localName)
    {
        for (int i = 0; i < _pendingAttrs.Count; i++)
        {
            PendingAttr a = _pendingAttrs[i];
            if (string.IsNullOrEmpty(a.Prefix) && string.Equals(a.LocalName, localName, StringComparison.Ordinal))
                return a.Value;
        }
        return null;
    }
    }

    private sealed class BoundedKmlReadStream(Stream inner, long maxBytes, bool leaveOpen) : Stream
    {
        private long _bytesRead;
        private bool _limitExceeded;
        private bool _disposed;

        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() => inner.Flush();

        public override int ReadByte()
        {
            if (_limitExceeded)
                ThrowLimitExceeded();
            int b = inner.ReadByte();
            if (b >= 0)
                ChargeRead(1);
            return b;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            ValidateBufferArguments(buffer, offset, count);
            if (_limitExceeded)
                ThrowLimitExceeded();
            if (count == 0)
                return 0;

            int maxToRead = ComputeMaxToRead(count);
            int read = inner.Read(buffer, offset, maxToRead);
            ChargeRead(read);
            return read;
        }

        public override int Read(Span<byte> buffer)
        {
            if (_limitExceeded)
                ThrowLimitExceeded();
            if (buffer.IsEmpty)
                return 0;

            int maxToRead = ComputeMaxToRead(buffer.Length);
            int read = inner.Read(buffer[..maxToRead]);
            ChargeRead(read);
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            ValidateBufferArguments(buffer, offset, count);
            return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_limitExceeded)
                ThrowLimitExceeded();
            if (buffer.IsEmpty)
                return 0;

            int maxToRead = ComputeMaxToRead(buffer.Length);
            int read = await inner.ReadAsync(buffer[..maxToRead], cancellationToken).ConfigureAwait(false);
            ChargeRead(read);
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_disposed)
            {
                _disposed = true;
                if (!leaveOpen)
                    inner.Dispose();
            }
            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            if (!_disposed)
            {
                _disposed = true;
                if (!leaveOpen)
                    await inner.DisposeAsync().ConfigureAwait(false);
            }
            await base.DisposeAsync().ConfigureAwait(false);
        }

        private int ComputeMaxToRead(int count)
        {
            long remaining = maxBytes - _bytesRead;
            return remaining >= count
                ? count
                : (int)Math.Min(count, remaining + 1);
        }

        private void ChargeRead(int read)
        {
            if (read <= 0)
                return;

            long remaining = maxBytes - _bytesRead;
            if (read > remaining)
            {
                _limitExceeded = true;
                ThrowLimitExceeded();
            }

            _bytesRead += read;
        }

        private void ThrowLimitExceeded() =>
            throw new KmlException(
                KmlFailureKind.LimitExceeded,
                string.Create(CultureInfo.InvariantCulture, $"KML document exceeded MaxDocumentBytes ({maxBytes})."));
    }
}
