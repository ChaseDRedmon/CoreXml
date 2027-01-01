using System.Buffers;
using System.Globalization;
using System.Text;

namespace CoreXml.Geospatial.Kml;

/// <summary>
/// Streaming KML 2.2/2.3 (+ <c>gx:</c> extensions) writer backed by <see cref="Utf8XmlWriter"/>.
/// </summary>
public sealed class KmlWriter : IDisposable
{
    private readonly IBufferWriter<byte> _sink;
    private readonly XmlStreamBufferWriter? _streamBuffer;
    private readonly KmlOptions _options;
    private readonly Utf8XmlWriter _writer;
    private bool _rootStarted;
    private bool _completed;
    private bool _faulted;
    private bool _disposed;

    /// <summary>Creates a KML writer over an <see cref="IBufferWriter{T}"/> sink.</summary>
    public KmlWriter(IBufferWriter<byte> destination, KmlOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(destination);
        _sink = destination;
        _options = options ?? KmlOptions.Default;
        _options.Validate();
        _writer = new Utf8XmlWriter(_sink, _options.MaxDepth, 1024, _options.MaxAttributes, _options.MaxDocumentBytes, namespaceMode: true, lexicalMode: true);
    }

    /// <summary>Creates a KML writer over a writable <see cref="Stream"/>.</summary>
    public KmlWriter(Stream destination, KmlOptions? options = null, bool leaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (!destination.CanWrite)
            throw new ArgumentException("Stream must be writable.", nameof(destination));
        _options = options ?? KmlOptions.Default;
        _options.Validate();
        _streamBuffer = new XmlStreamBufferWriter(destination, leaveOpen: leaveOpen, zeroBuffersOnDispose: true);
        _sink = _streamBuffer;
        try
        {
            _writer = new Utf8XmlWriter(_sink, _options.MaxDepth, 1024, _options.MaxAttributes, _options.MaxDocumentBytes, namespaceMode: true, lexicalMode: true);
        }
        catch
        {
            _streamBuffer.Abort();
            _streamBuffer.Dispose();
            throw;
        }
    }

    /// <summary>Serializes a <see cref="KmlDocument"/> to UTF-8 bytes.</summary>
    public static byte[] WriteToUtf8Bytes(KmlDocument document, KmlOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        using var pooled = new XmlPooledBufferWriter(4096, zeroBuffersOnDispose: true);
        using (var writer = new KmlWriter(pooled, options))
        {
            writer.WriteDocument(document);
        }
        return pooled.ToArray();
    }

    /// <summary>Serializes a <see cref="KmlDocument"/> to a writable stream.</summary>
    public static void Write(Stream destination, KmlDocument document, KmlOptions? options = null, bool leaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(document);
        using var writer = new KmlWriter(destination, options, leaveOpen);
        writer.WriteDocument(document);
    }

    /// <summary>Writes a complete <see cref="KmlDocument"/>.</summary>
    public void WriteDocument(KmlDocument document)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(document);
        if (_faulted)
            throw new InvalidOperationException("KML writer is faulted and cannot be reused.");
        if (_rootStarted)
            throw new InvalidOperationException("KML document has already been started.");

        try
        {
            if (document.Feature is not null)
                ValidateFeature(document.Feature);

            _writer.XmlDeclaration(includeEncoding: true, standalone: null);
            _writer.StartElement("kml");
            _writer.Attribute("xmlns", KmlConstants.Kml22NamespaceUri);
            _writer.Attribute("xmlns:gx", KmlConstants.GxNamespaceUri);
            if (!string.IsNullOrEmpty(document.Hint))
                _writer.Attribute("hint", document.Hint);
            _rootStarted = true;

            if (document.Feature is not null)
                WriteFeature(document.Feature);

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
            {
                _writer.EndElement();
                _writer.Complete();
                _streamBuffer?.Flush();
                _completed = true;
            }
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

    private static void ValidateFeature(KmlFeature feature)
    {
        switch (feature)
        {
            case KmlContainer container:
                foreach (KmlFeature child in container.Features)
                    ValidateFeature(child);
                break;
            case KmlPlacemark placemark:
                if (placemark.Geometry is not null)
                    ValidateGeometry(placemark.Geometry);
                break;
            case KmlNetworkLink netLink:
                if (netLink.RefreshInterval is double interval && !double.IsFinite(interval))
                    throw new KmlException(KmlFailureKind.InvalidCoordinate, "KML NetworkLink refreshInterval must be a finite number.");
                break;
        }
    }

    private static void ValidateGeometry(KmlGeometry geometry)
    {
        switch (geometry)
        {
            case KmlPoint pt:
                pt.Coordinate.Validate();
                break;
            case KmlLineString line:
                for (int i = 0; i < line.Coordinates.Count; i++)
                    line.Coordinates[i].Validate();
                break;
            case KmlLinearRing ring:
                for (int i = 0; i < ring.Coordinates.Count; i++)
                    ring.Coordinates[i].Validate();
                break;
            case KmlPolygon poly:
                if (poly.OuterBoundary is not null)
                    ValidateGeometry(poly.OuterBoundary);
                foreach (KmlLinearRing inner in poly.InnerBoundaries)
                    ValidateGeometry(inner);
                break;
            case KmlMultiGeometry multi:
                foreach (KmlGeometry child in multi.Geometries)
                    ValidateGeometry(child);
                break;
            case KmlGxTrack track:
                foreach (KmlCoordinate c in track.Coordinates)
                    c.Validate();
                break;
        }
    }

    private void WriteFeature(KmlFeature feature)
    {
        switch (feature)
        {
            case KmlContainer container:
                _writer.StartElement(container.IsDocument ? "Document" : "Folder");
                WriteCommonFeatureFields(container);
                foreach (KmlFeature child in container.Features)
                    WriteFeature(child);
                _writer.EndElement();
                break;
            case KmlPlacemark placemark:
                _writer.StartElement("Placemark");
                WriteCommonFeatureFields(placemark);
                if (placemark.Geometry is not null)
                    WriteGeometry(placemark.Geometry);
                _writer.EndElement();
                break;
            case KmlNetworkLink netLink:
                _writer.StartElement("NetworkLink");
                WriteCommonFeatureFields(netLink);
                if (!string.IsNullOrEmpty(netLink.Href) || netLink.RefreshMode is not null || netLink.RefreshInterval is not null)
                {
                    _writer.StartElement("Link");
                    WriteOptionalText("href", netLink.Href);
                    WriteOptionalText("refreshMode", netLink.RefreshMode);
                    if (netLink.RefreshInterval is double interval)
                        WriteText("refreshInterval", interval.ToString("R", CultureInfo.InvariantCulture));
                    _writer.EndElement();
                }
                _writer.EndElement();
                break;
        }
    }

    private void WriteCommonFeatureFields(KmlFeature feature)
    {
        if (!string.IsNullOrEmpty(feature.Id))
            _writer.Attribute("id", feature.Id);
        WriteOptionalText("name", feature.Name);
        if (feature.Visibility is bool vis)
            WriteText("visibility", vis ? "1" : "0");
        WriteOptionalText("description", feature.Description);
        WriteOptionalText("styleUrl", feature.StyleUrl);
        if (feature.ExtendedData.Count > 0)
        {
            _writer.StartElement("ExtendedData");
            foreach (KmlDataItem item in feature.ExtendedData)
            {
                _writer.StartElement("Data");
                _writer.Attribute("name", item.Name);
                WriteOptionalText("displayName", item.DisplayName);
                WriteOptionalText("value", item.Value);
                _writer.EndElement();
            }
            _writer.EndElement();
        }
    }

    private void WriteGeometry(KmlGeometry geometry)
    {
        switch (geometry)
        {
            case KmlPoint pt:
                pt.Coordinate.Validate();
                _writer.StartElement("Point");
                WriteAltitudeMode(pt);
                WriteText("coordinates", FormatCoordinate(pt.Coordinate));
                _writer.EndElement();
                break;
            case KmlLineString line:
                _writer.StartElement("LineString");
                if (line.Tessellate is bool t)
                    WriteText("tessellate", t ? "1" : "0");
                WriteAltitudeMode(line);
                WriteCoordinatesElement(line.Coordinates);
                _writer.EndElement();
                break;
            case KmlLinearRing ring:
                WriteLinearRing(ring);
                break;
            case KmlPolygon poly:
                _writer.StartElement("Polygon");
                WriteAltitudeMode(poly);
                if (poly.OuterBoundary is not null)
                {
                    _writer.StartElement("outerBoundaryIs");
                    WriteLinearRing(poly.OuterBoundary);
                    _writer.EndElement();
                }
                foreach (KmlLinearRing inner in poly.InnerBoundaries)
                {
                    _writer.StartElement("innerBoundaryIs");
                    WriteLinearRing(inner);
                    _writer.EndElement();
                }
                _writer.EndElement();
                break;
            case KmlMultiGeometry multi:
                _writer.StartElement("MultiGeometry");
                foreach (KmlGeometry child in multi.Geometries)
                    WriteGeometry(child);
                _writer.EndElement();
                break;
            case KmlGxTrack track:
                _writer.StartElement("gx:Track");
                WriteAltitudeMode(track);
                foreach (string w in track.When)
                    WriteText("when", w);
                foreach (KmlCoordinate c in track.Coordinates)
                {
                    c.Validate();
                    string text = c.Altitude is double alt
                        ? string.Create(CultureInfo.InvariantCulture, $"{c.Longitude:R} {c.Latitude:R} {alt:R}")
                        : string.Create(CultureInfo.InvariantCulture, $"{c.Longitude:R} {c.Latitude:R}");
                    WriteText("gx:coord", text);
                }
                _writer.EndElement();
                break;
        }
    }

    private void WriteLinearRing(KmlLinearRing ring)
    {
        _writer.StartElement("LinearRing");
        WriteAltitudeMode(ring);
        WriteCoordinatesElement(ring.Coordinates);
        _writer.EndElement();
    }

    private void WriteAltitudeMode(KmlGeometry geometry)
    {
        if (!string.IsNullOrEmpty(geometry.AltitudeMode))
            WriteText(geometry.IsGxAltitudeMode ? "gx:altitudeMode" : "altitudeMode", geometry.AltitudeMode);
    }

    private void WriteCoordinatesElement(IList<KmlCoordinate> coordinates)
    {
        if (coordinates.Count == 0)
            return;
        var sb = new StringBuilder(coordinates.Count * 24);
        for (int i = 0; i < coordinates.Count; i++)
        {
            if (i > 0)
                sb.Append(' ');
            KmlCoordinate c = coordinates[i];
            c.Validate();
            sb.Append(FormatCoordinate(c));
        }
        WriteText("coordinates", sb.ToString());
    }

    private void WriteOptionalText(string name, string? value)
    {
        if (value is not null)
            WriteText(name, value);
    }

    private void WriteText(string name, string value)
    {
        _writer.StartElement(name);
        _writer.Text(value);
        _writer.EndElement();
    }

    private static string FormatCoordinate(KmlCoordinate c) =>
        c.Altitude is double alt
            ? string.Create(CultureInfo.InvariantCulture, $"{c.Longitude:R},{c.Latitude:R},{alt:R}")
            : string.Create(CultureInfo.InvariantCulture, $"{c.Longitude:R},{c.Latitude:R}");
}
