using System.Globalization;
using System.Text.Xml.Nodes;

namespace System.Text.Xml.Geospatial.Gpx;

/// <summary>Constants for GPX 1.1 namespaces and coordinate bounds.</summary>
public static class GpxConstants
{
    /// <summary>The GPX 1.1 XML namespace URI.</summary>
    public const string NamespaceUri = "http://www.topografix.com/GPX/1/1";

    /// <summary>The default GPX version attribute value.</summary>
    public const string Version11 = "1.1";

    /// <summary>Minimum valid WGS 84 latitude in degrees.</summary>
    public const double MinLatitude = -90.0;

    /// <summary>Maximum valid WGS 84 latitude in degrees.</summary>
    public const double MaxLatitude = 90.0;

    /// <summary>Minimum valid WGS 84 longitude in degrees.</summary>
    public const double MinLongitude = -180.0;

    /// <summary>Maximum valid WGS 84 longitude in degrees.</summary>
    public const double MaxLongitude = 180.0;
}

/// <summary>Bounded parsing and validation options for GPX 1.1 readers and writers.</summary>
public sealed class GpxOptions
{
    /// <summary>Gets the default GPX 1.1 options.</summary>
    public static GpxOptions Default { get; } = new();

    /// <summary>Gets or sets the minimum permitted finite elevation in meters. Null allows any finite value.</summary>
    public double? MinElevation { get; set; }

    /// <summary>Gets or sets the maximum permitted finite elevation in meters. Null allows any finite value.</summary>
    public double? MaxElevation { get; set; }

    /// <summary>Gets or sets whether <c>&lt;gpx&gt;</c> must declare the GPX 1.1 namespace URI. Defaults to <see langword="true"/>.</summary>
    public bool RequireGpx11Namespace { get; set; } = true;

    /// <summary>Gets or sets whether <c>&lt;gpx version="1.1"&gt;</c> is strictly required. Defaults to <see langword="true"/>.</summary>
    public bool RequireVersion11 { get; set; } = true;

    /// <summary>Gets or sets whether <c>&lt;extensions&gt;</c> elements are preserved as <see cref="XmlElementNode"/> values. Defaults to <see langword="true"/>.</summary>
    public bool PreserveExtensions { get; set; } = true;

    /// <summary>Gets or sets the maximum element nesting depth permitted while reading or writing. Defaults to 64.</summary>
    public int MaxDepth { get; set; } = 64;

    /// <summary>Gets or sets the maximum number of attributes permitted per element. Defaults to 64.</summary>
    public int MaxAttributes { get; set; } = 64;

    /// <summary>Gets or sets the maximum total number of points (waypoints, route points, track points) permitted. Defaults to 10,000,000.</summary>
    public long MaxPoints { get; set; } = 10_000_000;

    /// <summary>Gets or sets the maximum UTF-8 bytes allowed inside a single captured <c>&lt;extensions&gt;</c> element. Defaults to 1 MiB.</summary>
    public int MaxExtensionBytes { get; set; } = 1024 * 1024;

    /// <summary>Gets or sets the maximum document size in bytes for writing. Defaults to 256 MiB.</summary>
    public long MaxDocumentBytes { get; set; } = 256L * 1024 * 1024;

    /// <summary>Gets or sets the underlying <see cref="Utf8XmlReaderOptions"/> base limits.</summary>
    public Utf8XmlReaderOptions ReaderOptions { get; set; }

    internal void Validate()
    {
        if (MaxDepth < 1)
            throw new InvalidOperationException("MaxDepth must be positive.");
        if (MaxAttributes < 1)
            throw new InvalidOperationException("MaxAttributes must be positive.");
        if (MaxPoints < 1)
            throw new InvalidOperationException("MaxPoints must be positive.");
        if (MaxExtensionBytes < 1)
            throw new InvalidOperationException("MaxExtensionBytes must be positive.");
        if (MaxDocumentBytes < 1)
            throw new InvalidOperationException("MaxDocumentBytes must be positive.");
        if (MinElevation is double min && !double.IsFinite(min))
            throw new InvalidOperationException("MinElevation must be finite.");
        if (MaxElevation is double max && !double.IsFinite(max))
            throw new InvalidOperationException("MaxElevation must be finite.");
        if (MinElevation is double lo && MaxElevation is double hi && lo > hi)
            throw new InvalidOperationException("MinElevation cannot exceed MaxElevation.");
    }
}

/// <summary>Validates GPX 1.1 WGS 84 coordinate and elevation bounds.</summary>
public static class GpxCoordinateValidator
{
    /// <summary>Validates latitude (<c>[-90, 90]</c>), longitude (<c>[-180, 180]</c>), and optional finite elevation.</summary>
    public static void Validate(double latitude, double longitude, double? elevation = null, GpxOptions? options = null)
    {
        if (!double.IsFinite(latitude) || latitude is < GpxConstants.MinLatitude or > GpxConstants.MaxLatitude)
        {
            throw new GpxException(
                GpxFailureKind.InvalidCoordinate,
                string.Create(CultureInfo.InvariantCulture, $"Latitude {latitude} is out of bounds [{GpxConstants.MinLatitude}, {GpxConstants.MaxLatitude}]."));
        }

        if (!double.IsFinite(longitude) || longitude is < GpxConstants.MinLongitude or > GpxConstants.MaxLongitude)
        {
            throw new GpxException(
                GpxFailureKind.InvalidCoordinate,
                string.Create(CultureInfo.InvariantCulture, $"Longitude {longitude} is out of bounds [{GpxConstants.MinLongitude}, {GpxConstants.MaxLongitude}]."));
        }

        if (elevation is double ele)
        {
            if (!double.IsFinite(ele))
            {
                throw new GpxException(
                    GpxFailureKind.InvalidCoordinate,
                    string.Create(CultureInfo.InvariantCulture, $"Elevation {ele} must be finite."));
            }

            if (options?.MinElevation is double min && ele < min)
            {
                throw new GpxException(
                    GpxFailureKind.InvalidCoordinate,
                    string.Create(CultureInfo.InvariantCulture, $"Elevation {ele} is below minimum bound {min}."));
            }

            if (options?.MaxElevation is double max && ele > max)
            {
                throw new GpxException(
                    GpxFailureKind.InvalidCoordinate,
                    string.Create(CultureInfo.InvariantCulture, $"Elevation {ele} exceeds maximum bound {max}."));
            }
        }
    }
}

/// <summary>Represents a GPX 1.1 <c>linkType</c> element.</summary>
public sealed class GpxLink
{
    /// <summary>Gets or sets the link URI.</summary>
    public required string Href { get; set; }

    /// <summary>Gets or sets optional link display text.</summary>
    public string? Text { get; set; }

    /// <summary>Gets or sets optional link MIME type.</summary>
    public string? MimeType { get; set; }
}

/// <summary>Represents a GPX 1.1 <c>boundsType</c> element.</summary>
public sealed class GpxBounds
{
    /// <summary>Gets or sets minimum latitude in degrees.</summary>
    public double MinLatitude { get; set; }

    /// <summary>Gets or sets minimum longitude in degrees.</summary>
    public double MinLongitude { get; set; }

    /// <summary>Gets or sets maximum latitude in degrees.</summary>
    public double MaxLatitude { get; set; }

    /// <summary>Gets or sets maximum longitude in degrees.</summary>
    public double MaxLongitude { get; set; }
}

/// <summary>Represents a GPX 1.1 <c>metadataType</c> element.</summary>
public sealed class GpxMetadata
{
    /// <summary>Gets or sets the metadata name.</summary>
    public string? Name { get; set; }

    /// <summary>Gets or sets the metadata description.</summary>
    public string? Description { get; set; }

    /// <summary>Gets or sets the author name.</summary>
    public string? AuthorName { get; set; }

    /// <summary>Gets or sets the creation timestamp.</summary>
    public DateTimeOffset? Time { get; set; }

    /// <summary>Gets or sets keywords.</summary>
    public string? Keywords { get; set; }

    /// <summary>Gets or sets optional geographic bounds.</summary>
    public GpxBounds? Bounds { get; set; }

    /// <summary>Gets the metadata links.</summary>
    public IList<GpxLink> Links { get; } = [];

    /// <summary>Gets or sets preserved <c>&lt;extensions&gt;</c> XML.</summary>
    public XmlElementNode? Extensions { get; set; }
}

/// <summary>Represents a GPX 1.1 waypoint, route point, or track point (<c>wptType</c>).</summary>
public sealed class GpxPoint
{
    /// <summary>Gets or sets latitude in degrees (<c>[-90, 90]</c>).</summary>
    public double Latitude { get; set; }

    /// <summary>Gets or sets longitude in degrees (<c>[-180, 180]</c>).</summary>
    public double Longitude { get; set; }

    /// <summary>Gets or sets optional finite elevation in meters.</summary>
    public double? Elevation { get; set; }

    /// <summary>Gets or sets optional UTC timestamp.</summary>
    public DateTimeOffset? Time { get; set; }

    /// <summary>Gets or sets optional point name.</summary>
    public string? Name { get; set; }

    /// <summary>Gets or sets optional GPS comment.</summary>
    public string? Comment { get; set; }

    /// <summary>Gets or sets optional description.</summary>
    public string? Description { get; set; }

    /// <summary>Gets or sets optional source of data.</summary>
    public string? Source { get; set; }

    /// <summary>Gets or sets optional symbol name.</summary>
    public string? Symbol { get; set; }

    /// <summary>Gets or sets optional point classification type.</summary>
    public string? Type { get; set; }

    /// <summary>Gets or sets optional GPS fix type (<c>none</c>, <c>2d</c>, <c>3d</c>, <c>dgps</c>, <c>pps</c>).</summary>
    public string? Fix { get; set; }

    /// <summary>Gets or sets optional satellite count.</summary>
    public int? Satellites { get; set; }

    /// <summary>Gets or sets optional horizontal dilution of precision.</summary>
    public double? Hdop { get; set; }

    /// <summary>Gets or sets optional vertical dilution of precision.</summary>
    public double? Vdop { get; set; }

    /// <summary>Gets or sets optional position dilution of precision.</summary>
    public double? Pdop { get; set; }

    /// <summary>Gets the point links.</summary>
    public IList<GpxLink> Links { get; } = [];

    /// <summary>Gets or sets preserved <c>&lt;extensions&gt;</c> XML.</summary>
    public XmlElementNode? Extensions { get; set; }
}

/// <summary>Represents a GPX 1.1 route (<c>rteType</c>).</summary>
public sealed class GpxRoute
{
    /// <summary>Gets or sets optional route name.</summary>
    public string? Name { get; set; }

    /// <summary>Gets or sets optional route comment.</summary>
    public string? Comment { get; set; }

    /// <summary>Gets or sets optional route description.</summary>
    public string? Description { get; set; }

    /// <summary>Gets or sets optional route source.</summary>
    public string? Source { get; set; }

    /// <summary>Gets or sets optional route number.</summary>
    public int? Number { get; set; }

    /// <summary>Gets or sets optional route type.</summary>
    public string? Type { get; set; }

    /// <summary>Gets the route links.</summary>
    public IList<GpxLink> Links { get; } = [];

    /// <summary>Gets the ordered route points.</summary>
    public IList<GpxPoint> Points { get; } = [];

    /// <summary>Gets or sets preserved <c>&lt;extensions&gt;</c> XML.</summary>
    public XmlElementNode? Extensions { get; set; }
}

/// <summary>Represents a GPX 1.1 track segment (<c>trksegType</c>).</summary>
public sealed class GpxTrackSegment
{
    /// <summary>Gets the ordered track points.</summary>
    public IList<GpxPoint> Points { get; } = [];

    /// <summary>Gets or sets preserved <c>&lt;extensions&gt;</c> XML.</summary>
    public XmlElementNode? Extensions { get; set; }
}

/// <summary>Represents a GPX 1.1 track (<c>trkType</c>).</summary>
public sealed class GpxTrack
{
    /// <summary>Gets or sets optional track name.</summary>
    public string? Name { get; set; }

    /// <summary>Gets or sets optional track comment.</summary>
    public string? Comment { get; set; }

    /// <summary>Gets or sets optional track description.</summary>
    public string? Description { get; set; }

    /// <summary>Gets or sets optional track source.</summary>
    public string? Source { get; set; }

    /// <summary>Gets or sets optional track number.</summary>
    public int? Number { get; set; }

    /// <summary>Gets or sets optional track type.</summary>
    public string? Type { get; set; }

    /// <summary>Gets the track links.</summary>
    public IList<GpxLink> Links { get; } = [];

    /// <summary>Gets the track segments.</summary>
    public IList<GpxTrackSegment> Segments { get; } = [];

    /// <summary>Gets or sets preserved <c>&lt;extensions&gt;</c> XML.</summary>
    public XmlElementNode? Extensions { get; set; }
}

/// <summary>Represents a GPX 1.1 root document.</summary>
public sealed class GpxDocument
{
    /// <summary>Gets or sets the GPX version (defaults to <c>1.1</c>).</summary>
    public string Version { get; set; } = GpxConstants.Version11;

    /// <summary>Gets or sets the required creator identifier.</summary>
    public string Creator { get; set; } = "System.Text.Xml.Geospatial.Gpx";

    /// <summary>Gets or sets optional document metadata.</summary>
    public GpxMetadata? Metadata { get; set; }

    /// <summary>Gets the waypoints (<c>&lt;wpt&gt;</c>).</summary>
    public IList<GpxPoint> Waypoints { get; } = [];

    /// <summary>Gets the routes (<c>&lt;rte&gt;</c>).</summary>
    public IList<GpxRoute> Routes { get; } = [];

    /// <summary>Gets the tracks (<c>&lt;trk&gt;</c>).</summary>
    public IList<GpxTrack> Tracks { get; } = [];

    /// <summary>Gets or sets preserved root <c>&lt;extensions&gt;</c> XML.</summary>
    public XmlElementNode? Extensions { get; set; }
}
