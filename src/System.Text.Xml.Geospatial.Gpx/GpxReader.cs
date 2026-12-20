using System.Buffers;
using System.Globalization;
using System.Text.Xml.Nodes;

namespace System.Text.Xml.Geospatial.Gpx;

/// <summary>Identifies the top-level item kind yielded by streaming <see cref="GpxReader.TryReadNext"/>.</summary>
public enum GpxItemKind
{
    /// <summary>End of document.</summary>
    None = 0,

    /// <summary>Document <c>&lt;metadata&gt;</c> element.</summary>
    Metadata = 1,

    /// <summary>Top-level <c>&lt;wpt&gt;</c> waypoint element.</summary>
    Waypoint = 2,

    /// <summary>Top-level <c>&lt;rte&gt;</c> route element.</summary>
    Route = 3,

    /// <summary>Top-level <c>&lt;trk&gt;</c> track element.</summary>
    Track = 4,

    /// <summary>Top-level <c>&lt;extensions&gt;</c> element.</summary>
    Extensions = 5,
}

/// <summary>Represents a single top-level item read by <see cref="GpxReader.TryReadNext"/>.</summary>
public readonly struct GpxItem
{
    /// <summary>Initializes a new <see cref="GpxItem"/>.</summary>
    public GpxItem(GpxItemKind kind, GpxMetadata? metadata = null, GpxPoint? waypoint = null, GpxRoute? route = null, GpxTrack? track = null, XmlElementNode? extensions = null)
    {
        Kind = kind;
        Metadata = metadata;
        Waypoint = waypoint;
        Route = route;
        Track = track;
        Extensions = extensions;
    }

    /// <summary>Gets the kind of item.</summary>
    public GpxItemKind Kind { get; }

    /// <summary>Gets the metadata item when <see cref="Kind"/> is <see cref="GpxItemKind.Metadata"/>.</summary>
    public GpxMetadata? Metadata { get; }

    /// <summary>Gets the waypoint item when <see cref="Kind"/> is <see cref="GpxItemKind.Waypoint"/>.</summary>
    public GpxPoint? Waypoint { get; }

    /// <summary>Gets the route item when <see cref="Kind"/> is <see cref="GpxItemKind.Route"/>.</summary>
    public GpxRoute? Route { get; }

    /// <summary>Gets the track item when <see cref="Kind"/> is <see cref="GpxItemKind.Track"/>.</summary>
    public GpxTrack? Track { get; }

    /// <summary>Gets the extensions node when <see cref="Kind"/> is <see cref="GpxItemKind.Extensions"/>.</summary>
    public XmlElementNode? Extensions { get; }
}

/// <summary>
/// Streaming, DTD-rejecting GPX 1.1 reader backed by <see cref="Utf8XmlReader"/> and pooled buffers.
/// Enforces strict latitude, longitude, and finite elevation bounds plus <c>&lt;extensions&gt;</c> preservation.
/// </summary>
public sealed class GpxReader : IDisposable
{
    private const int InitialBufferSize = 65536;

    private readonly Stream? _stream;
    private readonly bool _leaveOpen;
    private readonly GpxOptions _options;
    private readonly Utf8XmlReaderOptions _readerOptions;
    private readonly Utf8XmlNamespaceResolver _namespaces;

    private byte[] _buffer;
    private bool _ownsBuffer;
    private int _offset;
    private int _count;
    private bool _eof;
    private Utf8XmlReaderState _state;

    private XmlTokenType _tokenType;
    private int _nameStart;
    private int _nameLength;
    private int _localStart;
    private int _localLength;
    private int _prefixStart;
    private int _prefixLength;
    private int _valueStart;
    private int _valueLength;
    private bool _valueIsEscaped;
    private int _currentDepth;

    private readonly List<PendingAttr> _pendingAttrs = new(8);
    private bool _headerRead;
    private bool _finished;
    private bool _disposed;
    private long _pointCount;

    private string _version = GpxConstants.Version11;
    private string _creator = string.Empty;
    private string _rootNamespace = string.Empty;

    private readonly struct PendingAttr(string prefix, string localName, string value)
    {
        public readonly string Prefix = prefix;
        public readonly string LocalName = localName;
        public readonly string Value = value;
    }

    /// <summary>Creates a streaming GPX 1.1 reader over a UTF-8 stream.</summary>
    public GpxReader(Stream utf8Xml, GpxOptions? options = null, bool leaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        if (!utf8Xml.CanRead)
            throw new ArgumentException("Stream must be readable.", nameof(utf8Xml));

        _stream = utf8Xml;
        _leaveOpen = leaveOpen;
        _options = options ?? GpxOptions.Default;
        _options.Validate();
        _readerOptions = CreateReaderOptions(_options);
        _namespaces = new Utf8XmlNamespaceResolver(maxBindings: 128);
        _buffer = ArrayPool<byte>.Shared.Rent(InitialBufferSize);
        _ownsBuffer = true;
        _state = new Utf8XmlReaderState(_readerOptions);
    }

    /// <summary>Creates a GPX 1.1 reader over a contiguous UTF-8 byte buffer.</summary>
    public GpxReader(ReadOnlyMemory<byte> utf8Xml, GpxOptions? options = null)
    {
        _options = options ?? GpxOptions.Default;
        _options.Validate();
        _readerOptions = CreateReaderOptions(_options);
        _namespaces = new Utf8XmlNamespaceResolver(maxBindings: 128);
        _buffer = ArrayPool<byte>.Shared.Rent(Math.Max(1, Math.Min(utf8Xml.Length, InitialBufferSize)));
        _ownsBuffer = true;
        _stream = new ReadOnlyMemorySliceStream(utf8Xml);
        _leaveOpen = false;
        _state = new Utf8XmlReaderState(_readerOptions);
    }

    private sealed class ReadOnlyMemorySliceStream(ReadOnlyMemory<byte> memory) : Stream
    {
        private int _pos;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => memory.Length;
        public override long Position { get => _pos; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            int remaining = memory.Length - _pos;
            if (remaining <= 0)
                return 0;
            int toCopy = Math.Min(remaining, buffer.Length);
            memory.Span.Slice(_pos, toCopy).CopyTo(buffer);
            _pos += toCopy;
            return toCopy;
        }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>Gets the GPX document version attribute after reading the header.</summary>
    public string Version
    {
        get
        {
            EnsureHeaderRead();
            return _version;
        }
    }

    /// <summary>Gets the GPX document creator attribute after reading the header.</summary>
    public string Creator
    {
        get
        {
            EnsureHeaderRead();
            return _creator;
        }
    }

    /// <summary>Gets the total number of points (waypoints, route points, track points) read so far.</summary>
    public long PointCount => _pointCount;

    /// <summary>Reads a complete GPX 1.1 document from UTF-8 bytes.</summary>
    public static GpxDocument Read(ReadOnlySpan<byte> utf8Xml, GpxOptions? options = null)
    {
        byte[] copy = utf8Xml.ToArray();
        using var reader = new GpxReader(copy.AsMemory(), options);
        return reader.ReadDocument();
    }

    /// <summary>Reads a complete GPX 1.1 document from a UTF-8 stream.</summary>
    public static GpxDocument Read(Stream utf8Xml, GpxOptions? options = null, bool leaveOpen = false)
    {
        using var reader = new GpxReader(utf8Xml, options, leaveOpen);
        return reader.ReadDocument();
    }

    /// <summary>Reads a complete GPX 1.1 document from a string.</summary>
    public static GpxDocument Read(string xml, GpxOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(xml);
        byte[] utf8 = Encoding.UTF8.GetBytes(xml);
        using var reader = new GpxReader(utf8.AsMemory(), options);
        return reader.ReadDocument();
    }

    /// <summary>Reads the next top-level GPX item in streaming fashion.</summary>
    public bool TryReadNext(out GpxItem item)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        EnsureHeaderRead();

        while (!_finished)
        {
            if (!ReadToken())
                throw new GpxException(GpxFailureKind.InvalidXml, "Unexpected end of GPX document before closing </gpx>.");

            if (_tokenType == XmlTokenType.EndElement && _currentDepth == 0)
            {
                _namespaces.PopScope();
                _finished = true;
                while (ReadToken())
                {
                    if (_tokenType is XmlTokenType.StartElement or XmlTokenType.Text or XmlTokenType.CData)
                        throw new GpxException(GpxFailureKind.InvalidXml, "Unexpected trailing content after </gpx>.");
                }
                item = default;
                return false;
            }

            if (_tokenType != XmlTokenType.StartElement)
                continue;

            string localName = GetLocalName();
            string prefix = GetPrefix();
            ReadAttributesAndPushScope();
            string ns = _namespaces.LookupNamespace(prefix.AsSpan());
            if (_options.RequireGpx11Namespace && !string.Equals(ns, GpxConstants.NamespaceUri, StringComparison.Ordinal))
                throw new GpxException(GpxFailureKind.InvalidStructure, $"Unexpected element namespace '{ns}' for '{localName}'.");

            switch (localName)
            {
                case "metadata":
                    item = new GpxItem(GpxItemKind.Metadata, metadata: ReadMetadata());
                    return true;
                case "wpt":
                    item = new GpxItem(GpxItemKind.Waypoint, waypoint: ReadPoint());
                    return true;
                case "rte":
                    item = new GpxItem(GpxItemKind.Route, route: ReadRoute());
                    return true;
                case "trk":
                    item = new GpxItem(GpxItemKind.Track, track: ReadTrack());
                    return true;
                case "extensions":
                    XmlElementNode? ext = _options.PreserveExtensions ? ReadExtensionsNode(localName, prefix, ns) : SkipSubtreeAndReturnNull();
                    if (ext is not null)
                    {
                        item = new GpxItem(GpxItemKind.Extensions, extensions: ext);
                        return true;
                    }
                    break;
                default:
                    SkipCurrentElement();
                    break;
            }
        }

        item = default;
        return false;
    }

    /// <summary>Reads all remaining top-level items into a <see cref="GpxDocument"/>.</summary>
    public GpxDocument ReadDocument()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        EnsureHeaderRead();
        var doc = new GpxDocument
        {
            Version = _version,
            Creator = _creator,
        };

        while (TryReadNext(out GpxItem item))
        {
            switch (item.Kind)
            {
                case GpxItemKind.Metadata:
                    doc.Metadata = item.Metadata;
                    break;
                case GpxItemKind.Waypoint:
                    doc.Waypoints.Add(item.Waypoint!);
                    break;
                case GpxItemKind.Route:
                    doc.Routes.Add(item.Route!);
                    break;
                case GpxItemKind.Track:
                    doc.Tracks.Add(item.Track!);
                    break;
                case GpxItemKind.Extensions:
                    doc.Extensions = item.Extensions;
                    break;
            }
        }

        return doc;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _namespaces.Dispose();
        if (_ownsBuffer)
        {
            ArrayPool<byte>.Shared.Return(_buffer);
            _ownsBuffer = false;
        }
        if (!_leaveOpen)
            _stream?.Dispose();
    }

    private static Utf8XmlReaderOptions CreateReaderOptions(GpxOptions options)
    {
        Utf8XmlReaderOptions baseOpts = options.ReaderOptions;
        return new Utf8XmlReaderOptions
        {
            Edition = baseOpts.Edition,
            Version = baseOpts.Version,
            MaxDepth = Math.Min(options.MaxDepth, baseOpts.MaxDepth == 0 ? options.MaxDepth : baseOpts.MaxDepth),
            MaxAttributes = Math.Min(options.MaxAttributes, baseOpts.MaxAttributes == 0 ? options.MaxAttributes : baseOpts.MaxAttributes),
            MaxNameLength = baseOpts.MaxNameLength,
            SkipComments = true,
            SkipProcessingInstructions = true,
            SkipWhitespace = true,
        };
    }

    private void EnsureHeaderRead()
    {
        if (_headerRead)
            return;

        while (ReadToken())
        {
            if (_tokenType == XmlTokenType.StartElement)
            {
                string local = GetLocalName();
                string prefix = GetPrefix();
                ReadAttributesAndPushScope();
                _rootNamespace = _namespaces.LookupNamespace(prefix.AsSpan());
                if (!string.Equals(local, "gpx", StringComparison.Ordinal))
                    throw new GpxException(GpxFailureKind.InvalidStructure, $"Expected root element <gpx>, found <{local}>.");

                if (_options.RequireGpx11Namespace && !string.Equals(_rootNamespace, GpxConstants.NamespaceUri, StringComparison.Ordinal))
                    throw new GpxException(GpxFailureKind.InvalidStructure, $"Expected GPX 1.1 namespace '{GpxConstants.NamespaceUri}', found '{_rootNamespace}'.");

                string? version = FindPendingAttr("version");
                string? creator = FindPendingAttr("creator");
                if (version is null)
                    throw new GpxException(GpxFailureKind.InvalidStructure, "Root <gpx> element is missing required 'version' attribute.");
                if (_options.RequireVersion11 && !string.Equals(version, GpxConstants.Version11, StringComparison.Ordinal))
                    throw new GpxException(GpxFailureKind.InvalidStructure, $"Unsupported GPX version '{version}'; expected '1.1'.");
                if (string.IsNullOrEmpty(creator))
                    throw new GpxException(GpxFailureKind.InvalidStructure, "Root <gpx> element is missing required 'creator' attribute.");

                _version = version;
                _creator = creator;
                _headerRead = true;
                return;
            }
        }

        throw new GpxException(GpxFailureKind.InvalidXml, "GPX document contains no root element.");
    }

    private GpxMetadata ReadMetadata()
    {
        var metadata = new GpxMetadata();
        int targetDepth = _currentDepth - 1;
        while (ReadToken())
        {
            if (_tokenType == XmlTokenType.EndElement && _currentDepth == targetDepth)
            {
                _namespaces.PopScope();
                return metadata;
            }
            if (_tokenType != XmlTokenType.StartElement)
                continue;

            string local = GetLocalName();
            string prefix = GetPrefix();
            ReadAttributesAndPushScope();
            string ns = _namespaces.LookupNamespace(prefix.AsSpan());
            switch (local)
            {
                case "name":
                    metadata.Name = ReadElementText();
                    break;
                case "desc":
                    metadata.Description = ReadElementText();
                    break;
                case "keywords":
                    metadata.Keywords = ReadElementText();
                    break;
                case "time":
                    metadata.Time = ParseTimestamp(ReadElementText());
                    break;
                case "author":
                    metadata.AuthorName = ReadAuthorName();
                    break;
                case "bounds":
                    metadata.Bounds = ReadBounds();
                    break;
                case "link":
                    metadata.Links.Add(ReadLink());
                    break;
                case "extensions":
                    metadata.Extensions = _options.PreserveExtensions ? ReadExtensionsNode(local, prefix, ns) : SkipSubtreeAndReturnNull();
                    break;
                default:
                    SkipCurrentElement();
                    break;
            }
        }
        throw new GpxException(GpxFailureKind.InvalidXml, "Unexpected end of GPX inside <metadata>.");
    }

    private string? ReadAuthorName()
    {
        string? name = null;
        int targetDepth = _currentDepth - 1;
        while (ReadToken())
        {
            if (_tokenType == XmlTokenType.EndElement && _currentDepth == targetDepth)
            {
                _namespaces.PopScope();
                return name;
            }
            if (_tokenType != XmlTokenType.StartElement)
                continue;

            string local = GetLocalName();
            ReadAttributesAndPushScope();
            if (string.Equals(local, "name", StringComparison.Ordinal))
                name = ReadElementText();
            else
                SkipCurrentElement();
        }
        throw new GpxException(GpxFailureKind.InvalidXml, "Unexpected end of GPX inside <author>.");
    }

    private GpxBounds ReadBounds()
    {
        double minLat = ParseRequiredDoubleAttr("minlat");
        double minLon = ParseRequiredDoubleAttr("minlon");
        double maxLat = ParseRequiredDoubleAttr("maxlat");
        double maxLon = ParseRequiredDoubleAttr("maxlon");
        GpxCoordinateValidator.Validate(minLat, minLon, null, _options);
        GpxCoordinateValidator.Validate(maxLat, maxLon, null, _options);
        if (minLat > maxLat)
            throw new GpxException(GpxFailureKind.InvalidCoordinate, "Bounds minlat cannot exceed maxlat.");
        SkipCurrentElement();
        return new GpxBounds
        {
            MinLatitude = minLat,
            MinLongitude = minLon,
            MaxLatitude = maxLat,
            MaxLongitude = maxLon,
        };
    }

    private GpxLink ReadLink()
    {
        string href = FindPendingAttr("href")
            ?? throw new GpxException(GpxFailureKind.InvalidStructure, "<link> element is missing required 'href' attribute.");
        var link = new GpxLink { Href = href };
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
            ReadAttributesAndPushScope();
            switch (local)
            {
                case "text":
                    link.Text = ReadElementText();
                    break;
                case "type":
                    link.MimeType = ReadElementText();
                    break;
                default:
                    SkipCurrentElement();
                    break;
            }
        }
        throw new GpxException(GpxFailureKind.InvalidXml, "Unexpected end of GPX inside <link>.");
    }

    private GpxPoint ReadPoint()
    {
        if (++_pointCount > _options.MaxPoints)
            throw new GpxException(GpxFailureKind.LimitExceeded, string.Create(CultureInfo.InvariantCulture, $"GPX point count exceeded MaxPoints ({_options.MaxPoints})."));

        double lat = ParseRequiredDoubleAttr("lat");
        double lon = ParseRequiredDoubleAttr("lon");
        GpxCoordinateValidator.Validate(lat, lon, null, _options);

        var point = new GpxPoint { Latitude = lat, Longitude = lon };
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
            switch (local)
            {
                case "ele":
                    double ele = ParseFiniteDouble(ReadElementText(), "ele");
                    GpxCoordinateValidator.Validate(lat, lon, ele, _options);
                    point.Elevation = ele;
                    break;
                case "time":
                    point.Time = ParseTimestamp(ReadElementText());
                    break;
                case "name":
                    point.Name = ReadElementText();
                    break;
                case "cmt":
                    point.Comment = ReadElementText();
                    break;
                case "desc":
                    point.Description = ReadElementText();
                    break;
                case "src":
                    point.Source = ReadElementText();
                    break;
                case "sym":
                    point.Symbol = ReadElementText();
                    break;
                case "type":
                    point.Type = ReadElementText();
                    break;
                case "fix":
                    point.Fix = ReadElementText();
                    break;
                case "sat":
                    point.Satellites = ParseInt32(ReadElementText(), "sat");
                    break;
                case "hdop":
                    point.Hdop = ParseFiniteDouble(ReadElementText(), "hdop");
                    break;
                case "vdop":
                    point.Vdop = ParseFiniteDouble(ReadElementText(), "vdop");
                    break;
                case "pdop":
                    point.Pdop = ParseFiniteDouble(ReadElementText(), "pdop");
                    break;
                case "link":
                    point.Links.Add(ReadLink());
                    break;
                case "extensions":
                    point.Extensions = _options.PreserveExtensions ? ReadExtensionsNode(local, prefix, ns) : SkipSubtreeAndReturnNull();
                    break;
                default:
                    SkipCurrentElement();
                    break;
            }
        }
        throw new GpxException(GpxFailureKind.InvalidXml, "Unexpected end of GPX inside point element.");
    }

    private GpxRoute ReadRoute()
    {
        var route = new GpxRoute();
        int targetDepth = _currentDepth - 1;
        while (ReadToken())
        {
            if (_tokenType == XmlTokenType.EndElement && _currentDepth == targetDepth)
            {
                _namespaces.PopScope();
                return route;
            }
            if (_tokenType != XmlTokenType.StartElement)
                continue;

            string local = GetLocalName();
            string prefix = GetPrefix();
            ReadAttributesAndPushScope();
            string ns = _namespaces.LookupNamespace(prefix.AsSpan());
            switch (local)
            {
                case "name":
                    route.Name = ReadElementText();
                    break;
                case "cmt":
                    route.Comment = ReadElementText();
                    break;
                case "desc":
                    route.Description = ReadElementText();
                    break;
                case "src":
                    route.Source = ReadElementText();
                    break;
                case "number":
                    route.Number = ParseInt32(ReadElementText(), "number");
                    break;
                case "type":
                    route.Type = ReadElementText();
                    break;
                case "link":
                    route.Links.Add(ReadLink());
                    break;
                case "rtept":
                    route.Points.Add(ReadPoint());
                    break;
                case "extensions":
                    route.Extensions = _options.PreserveExtensions ? ReadExtensionsNode(local, prefix, ns) : SkipSubtreeAndReturnNull();
                    break;
                default:
                    SkipCurrentElement();
                    break;
            }
        }
        throw new GpxException(GpxFailureKind.InvalidXml, "Unexpected end of GPX inside <rte>.");
    }

    private GpxTrack ReadTrack()
    {
        var track = new GpxTrack();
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
            switch (local)
            {
                case "name":
                    track.Name = ReadElementText();
                    break;
                case "cmt":
                    track.Comment = ReadElementText();
                    break;
                case "desc":
                    track.Description = ReadElementText();
                    break;
                case "src":
                    track.Source = ReadElementText();
                    break;
                case "number":
                    track.Number = ParseInt32(ReadElementText(), "number");
                    break;
                case "type":
                    track.Type = ReadElementText();
                    break;
                case "link":
                    track.Links.Add(ReadLink());
                    break;
                case "trkseg":
                    track.Segments.Add(ReadTrackSegment());
                    break;
                case "extensions":
                    track.Extensions = _options.PreserveExtensions ? ReadExtensionsNode(local, prefix, ns) : SkipSubtreeAndReturnNull();
                    break;
                default:
                    SkipCurrentElement();
                    break;
            }
        }
        throw new GpxException(GpxFailureKind.InvalidXml, "Unexpected end of GPX inside <trk>.");
    }

    private GpxTrackSegment ReadTrackSegment()
    {
        var seg = new GpxTrackSegment();
        int targetDepth = _currentDepth - 1;
        while (ReadToken())
        {
            if (_tokenType == XmlTokenType.EndElement && _currentDepth == targetDepth)
            {
                _namespaces.PopScope();
                return seg;
            }
            if (_tokenType != XmlTokenType.StartElement)
                continue;

            string local = GetLocalName();
            string prefix = GetPrefix();
            ReadAttributesAndPushScope();
            string ns = _namespaces.LookupNamespace(prefix.AsSpan());
            switch (local)
            {
                case "trkpt":
                    seg.Points.Add(ReadPoint());
                    break;
                case "extensions":
                    seg.Extensions = _options.PreserveExtensions ? ReadExtensionsNode(local, prefix, ns) : SkipSubtreeAndReturnNull();
                    break;
                default:
                    SkipCurrentElement();
                    break;
            }
        }
        throw new GpxException(GpxFailureKind.InvalidXml, "Unexpected end of GPX inside <trkseg>.");
    }

    private XmlElementNode? SkipSubtreeAndReturnNull()
    {
        SkipCurrentElement();
        return null;
    }

    private XmlElementNode ReadExtensionsNode(string rootLocal, string rootPrefix, string rootNs)
    {
        long bytesUsed = 0;
        var root = CreateElementWithPendingAttrs(rootLocal, rootPrefix, rootNs, ref bytesUsed);
        var stack = new Stack<(XmlElementNode Node, int Depth)>();
        stack.Push((root, _currentDepth));

        while (stack.Count > 0)
        {
            if (!ReadToken())
                throw new GpxException(GpxFailureKind.InvalidXml, "Unexpected end of GPX inside <extensions>.");

            switch (_tokenType)
            {
                case XmlTokenType.StartElement:
                {
                    string local = GetLocalName();
                    string prefix = GetPrefix();
                    ReadAttributesAndPushScope();
                    string ns = _namespaces.LookupNamespace(prefix.AsSpan());
                    XmlElementNode child = CreateElementWithPendingAttrs(local, prefix, ns, ref bytesUsed);
                    stack.Peek().Node.AppendChild(child);
                    stack.Push((child, _currentDepth));
                    break;
                }
                case XmlTokenType.Text:
                case XmlTokenType.CData:
                {
                    string text = GetString();
                    bytesUsed += Encoding.UTF8.GetByteCount(text);
                    if (bytesUsed > _options.MaxExtensionBytes)
                        throw new GpxException(GpxFailureKind.LimitExceeded, string.Create(CultureInfo.InvariantCulture, $"<extensions> exceeded MaxExtensionBytes ({_options.MaxExtensionBytes})."));
                    stack.Peek().Node.AppendChild(new XmlTextNode(text));
                    break;
                }
                case XmlTokenType.EndElement:
                {
                    _namespaces.PopScope();
                    stack.Pop();
                    break;
                }
            }
        }

        return root;
    }

    private XmlElementNode CreateElementWithPendingAttrs(string local, string prefix, string ns, ref long bytesUsed)
    {
        bytesUsed += Encoding.UTF8.GetByteCount(local) + Encoding.UTF8.GetByteCount(ns) + 4;
        if (bytesUsed > _options.MaxExtensionBytes)
            throw new GpxException(GpxFailureKind.LimitExceeded, string.Create(CultureInfo.InvariantCulture, $"<extensions> exceeded MaxExtensionBytes ({_options.MaxExtensionBytes})."));

        var node = new XmlElementNode(local, ns, prefix);
        for (int i = 0; i < _pendingAttrs.Count; i++)
        {
            PendingAttr attr = _pendingAttrs[i];
            if (IsNamespaceDeclaration(attr.Prefix, attr.LocalName))
                continue;
            string attrNs = string.IsNullOrEmpty(attr.Prefix) ? string.Empty : _namespaces.LookupNamespace(attr.Prefix.AsSpan(), isAttribute: true);
            bytesUsed += Encoding.UTF8.GetByteCount(attr.LocalName) + Encoding.UTF8.GetByteCount(attr.Value) + Encoding.UTF8.GetByteCount(attrNs) + 4;
            if (bytesUsed > _options.MaxExtensionBytes)
                throw new GpxException(GpxFailureKind.LimitExceeded, string.Create(CultureInfo.InvariantCulture, $"<extensions> exceeded MaxExtensionBytes ({_options.MaxExtensionBytes})."));
            node.SetAttribute(new XmlAttributeNode(attr.LocalName, attr.Value, attrNs, attr.Prefix));
        }
        return node;
    }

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
        throw new GpxException(GpxFailureKind.InvalidXml, "Unexpected end of GPX while skipping element.");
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
                throw new GpxException(GpxFailureKind.InvalidStructure, "Unexpected child element where scalar text was expected.");
            }
        }
        throw new GpxException(GpxFailureKind.InvalidXml, "Unexpected end of GPX while reading element text.");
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
            if (IsNamespaceDeclaration(prefix, local))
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
                throw new GpxException(GpxFailureKind.InvalidXml, ex.Message, ex);
            }
            catch (FormatException ex)
            {
                throw new GpxException(GpxFailureKind.InvalidXml, ex.Message, ex);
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
                    CaptureSlice(reader.NameSpan, tokenBase, out _nameStart, out _nameLength);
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
                throw new GpxException(GpxFailureKind.InvalidXml, ex.Message, ex);
            }
            catch (FormatException ex)
            {
                throw new GpxException(GpxFailureKind.InvalidXml, ex.Message, ex);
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
        if (_stream is null)
        {
            _eof = true;
            return;
        }

        if (forceGrow)
        {
            int maxGrow = 16 * 1024 * 1024;
            if (_buffer.Length >= maxGrow)
                throw new GpxException(GpxFailureKind.LimitExceeded, "Single XML token exceeded maximum buffer size (16 MiB).");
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
                    throw new GpxException(GpxFailureKind.InvalidXml, ex.Message, ex);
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

    private double ParseRequiredDoubleAttr(string name)
    {
        string? raw = FindPendingAttr(name)
            ?? throw new GpxException(GpxFailureKind.InvalidStructure, $"Missing required attribute '{name}'.");
        return ParseFiniteDouble(raw, name);
    }

    private static double ParseFiniteDouble(string text, string fieldName)
    {
        if (!double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || !double.IsFinite(value))
            throw new GpxException(GpxFailureKind.InvalidCoordinate, $"Invalid finite numeric value '{text}' for '{fieldName}'.");
        return value;
    }

    private static int ParseInt32(string text, string fieldName)
    {
        if (!int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
            throw new GpxException(GpxFailureKind.InvalidValue, $"Invalid integer value '{text}' for '{fieldName}'.");
        return value;
    }

    private static DateTimeOffset ParseTimestamp(string text)
    {
        if (!DateTimeOffset.TryParse(text.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset dto))
            throw new GpxException(GpxFailureKind.InvalidValue, $"Invalid ISO-8601 timestamp '{text}'.");
        return dto;
    }

    private static bool IsNamespaceDeclaration(string prefix, string localName) =>
        (string.IsNullOrEmpty(prefix) && string.Equals(localName, "xmlns", StringComparison.Ordinal))
        || string.Equals(prefix, "xmlns", StringComparison.Ordinal);
}
