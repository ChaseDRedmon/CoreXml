using System.Buffers;
using System.Globalization;

namespace CoreXml.Geospatial.Gpx;

/// <summary>
/// Streaming GPX 1.1 writer backed by <see cref="Utf8XmlWriter"/> with strict coordinate bounds validation
/// and <c>&lt;extensions&gt;</c> preservation.
/// </summary>
public sealed class GpxWriter : IDisposable
{
    private readonly IBufferWriter<byte> _sink;
    private readonly XmlStreamBufferWriter? _streamBuffer;
    private readonly GpxOptions _options;
    private readonly Utf8XmlWriter _writer;
    private bool _rootStarted;
    private bool _completed;
    private bool _faulted;
    private bool _disposed;

    /// <summary>Creates a streaming GPX 1.1 writer over an <see cref="IBufferWriter{T}"/> sink.</summary>
    public GpxWriter(IBufferWriter<byte> destination, GpxOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(destination);
        _sink = destination;
        _options = options ?? GpxOptions.Default;
        _options.Validate();
        _writer = new Utf8XmlWriter(_sink, _options.MaxDepth, maxNameLength: 1024, _options.MaxAttributes, _options.MaxDocumentBytes, namespaceMode: true, lexicalMode: true);
    }

    /// <summary>Creates a streaming GPX 1.1 writer over a writable <see cref="Stream"/>.</summary>
    public GpxWriter(Stream destination, GpxOptions? options = null, bool leaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (!destination.CanWrite)
            throw new ArgumentException("Stream must be writable.", nameof(destination));
        _options = options ?? GpxOptions.Default;
        _options.Validate();
        _streamBuffer = new XmlStreamBufferWriter(destination, leaveOpen: leaveOpen, zeroBuffersOnDispose: true);
        _sink = _streamBuffer;
        try
        {
            _writer = new Utf8XmlWriter(_sink, _options.MaxDepth, maxNameLength: 1024, _options.MaxAttributes, _options.MaxDocumentBytes, namespaceMode: true, lexicalMode: true);
        }
        catch
        {
            _streamBuffer.Abort();
            _streamBuffer.Dispose();
            throw;
        }
    }

    /// <summary>Serializes a complete <see cref="GpxDocument"/> to UTF-8 bytes.</summary>
    public static byte[] WriteToUtf8Bytes(GpxDocument document, GpxOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        using var pooled = new XmlPooledBufferWriter(initialCapacity: 4096, zeroBuffersOnDispose: true);
        using (var writer = new GpxWriter(pooled, options))
        {
            writer.WriteDocument(document);
        }
        return pooled.ToArray();
    }

    /// <summary>Serializes a complete <see cref="GpxDocument"/> to a writable UTF-8 stream.</summary>
    public static void Write(Stream destination, GpxDocument document, GpxOptions? options = null, bool leaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(document);
        using var writer = new GpxWriter(destination, options, leaveOpen);
        writer.WriteDocument(document);
    }

    /// <summary>Writes the XML declaration and opening <c>&lt;gpx&gt;</c> element.</summary>
    public void WriteStartDocument(string version = GpxConstants.Version11, string creator = "CoreXml.Geospatial.Gpx")
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_faulted)
            throw new InvalidOperationException("GPX writer is faulted and cannot be reused.");
        if (_rootStarted)
            throw new InvalidOperationException("GPX document root has already been written.");
        if (string.IsNullOrEmpty(creator))
            throw new GpxException(GpxFailureKind.InvalidStructure, "GPX creator must not be empty.");
        if (_options.RequireVersion11 && !string.Equals(version, GpxConstants.Version11, StringComparison.Ordinal))
            throw new GpxException(GpxFailureKind.InvalidStructure, "Unsupported GPX version; expected '1.1'.");

        try
        {
            _writer.XmlDeclaration(includeEncoding: true, standalone: null);
            _writer.StartElement("gpx");
            _writer.Attribute("version", version);
            _writer.Attribute("creator", creator);
            _writer.Attribute("xmlns", GpxConstants.NamespaceUri);
            _rootStarted = true;
        }
        catch
        {
            _faulted = true;
            throw;
        }
    }

    /// <summary>Writes a complete <see cref="GpxDocument"/>.</summary>
    public void WriteDocument(GpxDocument document)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_faulted)
            throw new InvalidOperationException("GPX writer is faulted and cannot be reused.");
        ArgumentNullException.ThrowIfNull(document);
        try
        {
            WriteStartDocument(document.Version, document.Creator);
            if (document.Metadata is not null)
                WriteMetadata(document.Metadata);
            foreach (GpxPoint wpt in document.Waypoints)
                WritePoint("wpt", wpt);
            foreach (GpxRoute rte in document.Routes)
                WriteRoute(rte);
            foreach (GpxTrack trk in document.Tracks)
                WriteTrack(trk);
            document.Extensions?.WriteTo(_writer);
            Complete();
        }
        catch
        {
            _faulted = true;
            throw;
        }
    }

    /// <summary>Writes a <c>&lt;metadata&gt;</c> element.</summary>
    public void WriteMetadata(GpxMetadata metadata)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_faulted)
            throw new InvalidOperationException("GPX writer is faulted and cannot be reused.");
        ArgumentNullException.ThrowIfNull(metadata);
        EnsureRootStarted();
        try
        {
            if (metadata.Bounds is GpxBounds preBounds)
            {
                if (preBounds.MinLatitude > preBounds.MaxLatitude)
                    throw new GpxException(GpxFailureKind.InvalidCoordinate, "Bounds minlat cannot exceed maxlat.");
                GpxCoordinateValidator.Validate(preBounds.MinLatitude, preBounds.MinLongitude, null, _options);
                GpxCoordinateValidator.Validate(preBounds.MaxLatitude, preBounds.MaxLongitude, null, _options);
            }

            _writer.StartElement("metadata");
            WriteOptionalTextElement("name", metadata.Name);
            WriteOptionalTextElement("desc", metadata.Description);
            if (!string.IsNullOrEmpty(metadata.AuthorName))
            {
                _writer.StartElement("author");
                WriteOptionalTextElement("name", metadata.AuthorName);
                _writer.EndElement();
            }
            WriteLinks(metadata.Links);
            if (metadata.Time is DateTimeOffset time)
                WriteTextElement("time", time.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            WriteOptionalTextElement("keywords", metadata.Keywords);
            if (metadata.Bounds is GpxBounds b)
            {
                _writer.StartElement("bounds");
                _writer.Attribute("minlat", FormatDouble(b.MinLatitude));
                _writer.Attribute("minlon", FormatDouble(b.MinLongitude));
                _writer.Attribute("maxlat", FormatDouble(b.MaxLatitude));
                _writer.Attribute("maxlon", FormatDouble(b.MaxLongitude));
                _writer.EndElement();
            }
            metadata.Extensions?.WriteTo(_writer);
            _writer.EndElement();
        }
        catch
        {
            _faulted = true;
            throw;
        }
    }

    /// <summary>Writes a waypoint (<c>&lt;wpt&gt;</c>).</summary>
    public void WriteWaypoint(GpxPoint waypoint)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_faulted)
            throw new InvalidOperationException("GPX writer is faulted and cannot be reused.");
        WritePoint("wpt", waypoint);
    }

    /// <summary>Writes a route (<c>&lt;rte&gt;</c>).</summary>
    public void WriteRoute(GpxRoute route)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_faulted)
            throw new InvalidOperationException("GPX writer is faulted and cannot be reused.");
        ArgumentNullException.ThrowIfNull(route);
        EnsureRootStarted();
        try
        {
            _writer.StartElement("rte");
            WriteOptionalTextElement("name", route.Name);
            WriteOptionalTextElement("cmt", route.Comment);
            WriteOptionalTextElement("desc", route.Description);
            WriteOptionalTextElement("src", route.Source);
            WriteLinks(route.Links);
            if (route.Number is int number)
                WriteIntElement("number", number);
            WriteOptionalTextElement("type", route.Type);
            route.Extensions?.WriteTo(_writer);
            foreach (GpxPoint pt in route.Points)
                WritePoint("rtept", pt);
            _writer.EndElement();
        }
        catch
        {
            _faulted = true;
            throw;
        }
    }

    /// <summary>Writes a track (<c>&lt;trk&gt;</c>).</summary>
    public void WriteTrack(GpxTrack track)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_faulted)
            throw new InvalidOperationException("GPX writer is faulted and cannot be reused.");
        ArgumentNullException.ThrowIfNull(track);
        EnsureRootStarted();
        try
        {
            _writer.StartElement("trk");
            WriteOptionalTextElement("name", track.Name);
            WriteOptionalTextElement("cmt", track.Comment);
            WriteOptionalTextElement("desc", track.Description);
            WriteOptionalTextElement("src", track.Source);
            WriteLinks(track.Links);
            if (track.Number is int number)
                WriteIntElement("number", number);
            WriteOptionalTextElement("type", track.Type);
            track.Extensions?.WriteTo(_writer);
            foreach (GpxTrackSegment seg in track.Segments)
            {
                _writer.StartElement("trkseg");
                foreach (GpxPoint pt in seg.Points)
                    WritePoint("trkpt", pt);
                seg.Extensions?.WriteTo(_writer);
                _writer.EndElement();
            }
            _writer.EndElement();
        }
        catch
        {
            _faulted = true;
            throw;
        }
    }

    /// <summary>Closes the root <c>&lt;gpx&gt;</c> element and flushes buffered output.</summary>
    public void Complete()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_faulted)
            throw new InvalidOperationException("GPX writer is faulted and cannot be completed.");
        if (_completed)
            return;
        try
        {
            EnsureRootStarted();
            _writer.EndElement();
            _writer.Complete();
            _streamBuffer?.Flush();
            _completed = true;
        }
        catch
        {
            _faulted = true;
            throw;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;
        try
        {
            if (_rootStarted && !_completed && !_faulted)
                Complete();
        }
        catch
        {
            _faulted = true;
            throw;
        }
        finally
        {
            _disposed = true;
            if (_faulted)
                _streamBuffer?.Abort();
            try
            {
                _writer.Dispose();
            }
            finally
            {
                _streamBuffer?.Dispose();
            }
        }
    }

    private void WritePoint(string elementName, GpxPoint point)
    {
        ArgumentNullException.ThrowIfNull(point);
        EnsureRootStarted();
        try
        {
            GpxCoordinateValidator.Validate(point.Latitude, point.Longitude, point.Elevation, _options);
            string? hdopStr = point.Hdop is double hdop ? FormatFinite(hdop, "hdop") : null;
            string? vdopStr = point.Vdop is double vdop ? FormatFinite(vdop, "vdop") : null;
            string? pdopStr = point.Pdop is double pdop ? FormatFinite(pdop, "pdop") : null;

            _writer.StartElement(elementName);
            _writer.Attribute("lat", FormatDouble(point.Latitude));
            _writer.Attribute("lon", FormatDouble(point.Longitude));
            if (point.Elevation is double ele)
                WriteTextElement("ele", FormatDouble(ele));
            if (point.Time is DateTimeOffset time)
                WriteTextElement("time", time.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            WriteOptionalTextElement("name", point.Name);
            WriteOptionalTextElement("cmt", point.Comment);
            WriteOptionalTextElement("desc", point.Description);
            WriteOptionalTextElement("src", point.Source);
            WriteLinks(point.Links);
            WriteOptionalTextElement("sym", point.Symbol);
            WriteOptionalTextElement("type", point.Type);
            WriteOptionalTextElement("fix", point.Fix);
            if (point.Satellites is int sat)
                WriteIntElement("sat", sat);
            if (hdopStr is not null)
                WriteTextElement("hdop", hdopStr);
            if (vdopStr is not null)
                WriteTextElement("vdop", vdopStr);
            if (pdopStr is not null)
                WriteTextElement("pdop", pdopStr);
            point.Extensions?.WriteTo(_writer);
            _writer.EndElement();
        }
        catch
        {
            _faulted = true;
            throw;
        }
    }

    private void WriteLinks(IList<GpxLink> links)
    {
        for (int i = 0; i < links.Count; i++)
        {
            GpxLink link = links[i];
            _writer.StartElement("link");
            _writer.Attribute("href", link.Href);
            WriteOptionalTextElement("text", link.Text);
            WriteOptionalTextElement("type", link.MimeType);
            _writer.EndElement();
        }
    }

    private void WriteOptionalTextElement(string name, string? value)
    {
        if (value is not null)
            WriteTextElement(name, value);
    }

    private void WriteTextElement(string name, string value)
    {
        _writer.StartElement(name);
        _writer.Text(value);
        _writer.EndElement();
    }

    private void WriteIntElement(string name, int value)
    {
        _writer.StartElement(name);
        _writer.TextValue(value);
        _writer.EndElement();
    }

    private void EnsureRootStarted()
    {
        if (!_rootStarted)
            WriteStartDocument();
        if (_completed)
            throw new InvalidOperationException("GPX document has already been completed.");
    }

    private static string FormatDouble(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    private string FormatFinite(double value, string field)
    {
        if (!double.IsFinite(value))
        {
            _faulted = true;
            throw new GpxException(GpxFailureKind.InvalidCoordinate, $"Value for '{field}' must be finite.");
        }
        return FormatDouble(value);
    }
}
