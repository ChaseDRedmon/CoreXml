using System.Buffers;
using System.Globalization;
using System.Text.Xml.Linking;

namespace System.Text.Xml.Geospatial.Kml;

/// <summary>
/// Streaming, DTD-rejecting KML 2.2/2.3 (+ <c>gx:</c> extensions) reader backed by <see cref="Utf8XmlReader"/>
/// with deny-by-default <see cref="KmlLinkPolicy"/> SSRF enforcement on <c>&lt;NetworkLink&gt;</c> elements.
/// </summary>
public sealed class KmlReader : IDisposable
{
    private const int InitialBufferSize = 65536;

    private readonly Stream _stream;
    private readonly bool _leaveOpen;
    private readonly KmlOptions _options;
    private readonly Utf8XmlReaderOptions _readerOptions;
    private readonly Utf8XmlNamespaceResolver _namespaces;
    private readonly List<PendingAttr> _pendingAttrs = new(8);

    private byte[] _buffer;
    private int _offset;
    private int _count;
    private bool _eof;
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

        _stream = utf8Xml;
        _leaveOpen = leaveOpen;
        _options = options ?? KmlOptions.Default;
        _options.Validate();
        _readerOptions = new Utf8XmlReaderOptions
        {
            MaxDepth = _options.MaxDepth,
            MaxAttributes = _options.MaxAttributes,
            SkipComments = true,
            SkipProcessingInstructions = true,
            SkipWhitespace = true,
        };
        _namespaces = new Utf8XmlNamespaceResolver(maxBindings: 128);
        _buffer = ArrayPool<byte>.Shared.Rent(InitialBufferSize);
        _state = new Utf8XmlReaderState(_readerOptions);
    }

    /// <summary>Reads a KML document from UTF-8 bytes.</summary>
    public static KmlDocument Read(ReadOnlySpan<byte> utf8Xml, KmlOptions? options = null)
    {
        using var ms = new MemoryStream(utf8Xml.ToArray(), writable: false);
        using var reader = new KmlReader(ms, options);
        return reader.ReadDocument();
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
        using var ms = new MemoryStream(Encoding.UTF8.GetBytes(xml), writable: false);
        using var reader = new KmlReader(ms, options);
        return reader.ReadDocument();
    }

    /// <summary>Reads and validates the entire KML document.</summary>
    public KmlDocument ReadDocument()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        while (ReadToken())
        {
            if (_tokenType != XmlTokenType.StartElement)
                continue;

            string local = GetLocalName();
            string prefix = GetPrefix();
            ReadAttributesAndPushScope();
            string ns = _namespaces.LookupNamespace(prefix.AsSpan());
            if (!string.Equals(local, "kml", StringComparison.Ordinal))
                throw new KmlException(KmlFailureKind.InvalidStructure, $"Expected root element <kml>, found <{local}>.");
            if (_options.RequireKmlNamespace && !string.Equals(ns, KmlConstants.Kml22NamespaceUri, StringComparison.Ordinal))
                throw new KmlException(KmlFailureKind.InvalidStructure, $"Expected KML 2.2/2.3 namespace '{KmlConstants.Kml22NamespaceUri}', found '{ns}'.");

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
                string childNs = _namespaces.LookupNamespace(childPrefix.AsSpan());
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

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _namespaces.Dispose();
        ArrayPool<byte>.Shared.Return(_buffer);
        _buffer = [];
        if (!_leaveOpen)
            _stream.Dispose();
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
            string ns = _namespaces.LookupNamespace(prefix.AsSpan());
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
            string ns = _namespaces.LookupNamespace(prefix.AsSpan());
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
            string ns = _namespaces.LookupNamespace(prefix.AsSpan());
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
                        throw new KmlException(KmlFailureKind.InvalidStructure, $"Invalid refreshInterval '{raw}'.");
                    target.RefreshInterval = interval;
                    break;
                default:
                    SkipCurrentElement();
                    break;
            }
        }
        throw new KmlException(KmlFailureKind.InvalidXml, "Unexpected end of KML inside <Link>.");
    }

    private void EnforceLinkPolicy(string href)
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
            string ns = _namespaces.LookupNamespace(prefix.AsSpan());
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
            string ns = _namespaces.LookupNamespace(prefix.AsSpan());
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
            string ns = _namespaces.LookupNamespace(prefix.AsSpan());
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
            string ns = _namespaces.LookupNamespace(prefix.AsSpan());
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
            string ns = _namespaces.LookupNamespace(prefix.AsSpan());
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
            string ns = _namespaces.LookupNamespace(prefix.AsSpan());
            if (TryReadAltitudeMode(track, local, ns))
                continue;
            if (IsKmlNamespace(ns) && string.Equals(local, "when", StringComparison.Ordinal))
            {
                track.When.Add(ReadElementText().Trim());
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
                throw new KmlException(KmlFailureKind.InvalidCoordinate, $"Invalid KML coordinate tuple '{tuple.ToString()}'.");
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
                    throw new KmlException(KmlFailureKind.InvalidCoordinate, $"Too many components in KML coordinate '{tuple.ToString()}'.");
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
            throw new KmlException(KmlFailureKind.InvalidCoordinate, $"Invalid gx:coord '{raw}'.");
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
            throw new KmlException(KmlFailureKind.InvalidCoordinate, $"Invalid finite KML {component} '{text.ToString()}'.");
        return value;
    }

    private static bool ParseKmlBoolean(string text) => text switch
    {
        "1" or "true" => true,
        "0" or "false" => false,
        _ => throw new KmlException(KmlFailureKind.InvalidStructure, $"Invalid KML boolean '{text}'."),
    };

    private bool IsKmlNamespace(string ns) =>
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
                _namespaces.Declare(declaredPrefix.AsSpan(), value.AsSpan());
            }
            _pendingAttrs.Add(new PendingAttr(prefix, local, value));
        }
    }

    private bool PeekIsAttribute()
    {
        while (true)
        {
            if (_count == 0 && !_eof)
                FillBuffer(forceGrow: false);
            if (_count == 0 && _eof)
                return false;

            var peek = new Utf8XmlReader(_buffer.AsSpan(_offset, _count), _eof, _state);
            try
            {
                if (peek.Read())
                    return peek.TokenType == XmlTokenType.Attribute;
            }
            catch (XmlProcessingException ex)
            {
                throw new KmlException(KmlFailureKind.InvalidXml, ex.Message, innerException: ex);
            }
            catch (FormatException ex)
            {
                throw new KmlException(KmlFailureKind.InvalidXml, ex.Message, innerException: ex);
            }

            if (_eof)
                return false;
            int prev = _count;
            FillBuffer(forceGrow: prev >= _buffer.Length);
            if (_count == prev && _eof)
                continue;
        }
    }

    private bool ReadToken()
    {
        while (true)
        {
            if (_count == 0 && !_eof)
                FillBuffer(forceGrow: false);
            if (_count == 0 && _eof)
            {
                _tokenType = XmlTokenType.None;
                return false;
            }

            var reader = new Utf8XmlReader(_buffer.AsSpan(_offset, _count), _eof, _state);
            try
            {
                if (reader.Read())
                {
                    int tokenBase = _offset;
                    int consumed = (int)reader.BytesConsumed;
                    _state = reader.CurrentState;
                    _tokenType = reader.TokenType;
                    _currentDepth = reader.CurrentDepth;
                    _valueIsEscaped = reader.ValueIsEscaped;
                    CaptureSlice(reader.LocalNameSpan, tokenBase, out _localStart, out _localLength);
                    CaptureSlice(reader.PrefixSpan, tokenBase, out _prefixStart, out _prefixLength);
                    CaptureSlice(reader.ValueSpan, tokenBase, out _valueStart, out _valueLength);
                    _offset += consumed;
                    _count -= consumed;
                    return true;
                }
            }
            catch (XmlProcessingException ex)
            {
                throw new KmlException(KmlFailureKind.InvalidXml, ex.Message, innerException: ex);
            }
            catch (FormatException ex)
            {
                throw new KmlException(KmlFailureKind.InvalidXml, ex.Message, innerException: ex);
            }

            if (_eof)
            {
                _tokenType = XmlTokenType.None;
                return false;
            }

            int prev = _count;
            FillBuffer(forceGrow: prev >= _buffer.Length);
            if (_count == prev && _eof)
                continue;
        }
    }

    private void FillBuffer(bool forceGrow)
    {
        if (forceGrow)
        {
            const int maxGrow = 16 * 1024 * 1024;
            if (_buffer.Length >= maxGrow)
                throw new KmlException(KmlFailureKind.LimitExceeded, "Single XML token exceeded maximum buffer size (16 MiB).");
            int nextSize = Math.Min(checked(_buffer.Length * 2), maxGrow);
            byte[] grown = ArrayPool<byte>.Shared.Rent(nextSize);
            if (_count > 0)
                _buffer.AsSpan(_offset, _count).CopyTo(grown);
            ArrayPool<byte>.Shared.Return(_buffer);
            _buffer = grown;
            _offset = 0;
        }
        else if (_offset > 0)
        {
            if (_count > 0)
                _buffer.AsSpan(_offset, _count).CopyTo(_buffer);
            _offset = 0;
        }

        int space = _buffer.Length - _count;
        while (space > 0)
        {
            int read = _stream.Read(_buffer, _count, space);
            if (read == 0)
            {
                _eof = true;
                break;
            }
            _count += read;
            space -= read;
            if (_count >= InitialBufferSize / 2)
                break;
        }
    }

    private void CaptureSlice(ReadOnlySpan<byte> slice, int tokenBase, out int start, out int length)
    {
        if (slice.IsEmpty)
        {
            start = 0;
            length = 0;
            return;
        }
        length = slice.Length;
        start = tokenBase + (int)System.Runtime.CompilerServices.Unsafe.ByteOffset(ref _buffer[tokenBase], ref System.Runtime.InteropServices.MemoryMarshal.GetReference(slice));
    }

    private string GetLocalName() => _localLength == 0 ? string.Empty : Encoding.UTF8.GetString(_buffer.AsSpan(_localStart, _localLength));
    private string GetPrefix() => _prefixLength == 0 ? string.Empty : Encoding.UTF8.GetString(_buffer.AsSpan(_prefixStart, _prefixLength));

    private string GetString()
    {
        if (_valueLength == 0)
            return string.Empty;
        ReadOnlySpan<byte> raw = _buffer.AsSpan(_valueStart, _valueLength);
        if (!_valueIsEscaped)
            return Encoding.UTF8.GetString(raw);

        byte[]? rented = null;
        try
        {
            Span<byte> dest = raw.Length <= 256 ? stackalloc byte[256] : (rented = ArrayPool<byte>.Shared.Rent(raw.Length));
            while (true)
            {
                try
                {
                    if (Utf8XmlReader.TryUnescapeUtf8(raw, _tokenType, _readerOptions.Version, dest, out int written))
                        return Encoding.UTF8.GetString(dest[..written]);
                }
                catch (FormatException ex)
                {
                    throw new KmlException(KmlFailureKind.InvalidXml, ex.Message, innerException: ex);
                }
                byte[] grown = ArrayPool<byte>.Shared.Rent(checked(dest.Length * 2));
                if (rented is not null)
                    ArrayPool<byte>.Shared.Return(rented);
                rented = grown;
                dest = grown;
            }
        }
        finally
        {
            if (rented is not null)
                ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private string? FindPendingAttr(string localName)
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
