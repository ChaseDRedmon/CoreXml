using System.Globalization;

namespace System.Text.Xml.Geospatial.Kml;

/// <summary>Constants for KML 2.2/2.3 and Google Earth <c>gx:</c> extension namespaces.</summary>
public static class KmlConstants
{
    /// <summary>The OGC KML 2.2 / 2.3 XML namespace URI.</summary>
    public const string Kml22NamespaceUri = "http://www.opengis.net/kml/2.2";

    /// <summary>The Google Earth KML extension (<c>gx:</c>) namespace URI.</summary>
    public const string GxNamespaceUri = "http://www.google.com/kml/ext/2.2";

    /// <summary>The default main document entry path inside a KMZ archive.</summary>
    public const string MainKmlEntryPath = "doc.kml";

    /// <summary>Minimum valid WGS 84 latitude in degrees.</summary>
    public const double MinLatitude = -90.0;

    /// <summary>Maximum valid WGS 84 latitude in degrees.</summary>
    public const double MaxLatitude = 90.0;

    /// <summary>Minimum valid WGS 84 longitude in degrees.</summary>
    public const double MinLongitude = -180.0;

    /// <summary>Maximum valid WGS 84 longitude in degrees.</summary>
    public const double MaxLongitude = 180.0;
}

/// <summary>Bounded parsing, validation, and SSRF policy options for KML 2.2/2.3 readers and writers.</summary>
public sealed class KmlOptions
{
    /// <summary>Gets the default hardened KML options (deny-by-default <see cref="KmlLinkPolicy.DenyAll"/>).</summary>
    public static KmlOptions Default { get; } = new();

    /// <summary>Gets or sets the <see cref="KmlLinkPolicy"/> controlling <c>&lt;NetworkLink&gt;</c> targets. Defaults to <see cref="KmlLinkPolicy.DenyAll"/>.</summary>
    public KmlLinkPolicy LinkPolicy { get; set; } = KmlLinkPolicy.DenyAll;

    /// <summary>Gets or sets optional base URI used to resolve relative <c>&lt;NetworkLink&gt;</c> targets.</summary>
    public string? BaseUri { get; set; }

    /// <summary>Gets or sets whether KML 2.2 namespace URI is strictly required on <c>&lt;kml&gt;</c>. Defaults to <see langword="true"/>.</summary>
    public bool RequireKmlNamespace { get; set; } = true;

    /// <summary>Gets or sets maximum element nesting depth. Defaults to 64.</summary>
    public int MaxDepth { get; set; } = 64;

    /// <summary>Gets or sets maximum attributes per element. Defaults to 64.</summary>
    public int MaxAttributes { get; set; } = 64;

    /// <summary>Gets or sets maximum total features allowed. Defaults to 1,000,000.</summary>
    public long MaxFeatures { get; set; } = 1_000_000;

    /// <summary>Gets or sets maximum total coordinates allowed. Defaults to 10,000,000.</summary>
    public long MaxCoordinates { get; set; } = 10_000_000;

    /// <summary>Gets or sets maximum document bytes when writing. Defaults to 256 MiB.</summary>
    public long MaxDocumentBytes { get; set; } = 256L * 1024 * 1024;

    internal void Validate()
    {
        if (MaxDepth < 1)
            throw new InvalidOperationException("MaxDepth must be positive.");
        if (MaxAttributes < 1)
            throw new InvalidOperationException("MaxAttributes must be positive.");
        if (MaxFeatures < 1)
            throw new InvalidOperationException("MaxFeatures must be positive.");
        if (MaxCoordinates < 1)
            throw new InvalidOperationException("MaxCoordinates must be positive.");
        if (MaxDocumentBytes < 1)
            throw new InvalidOperationException("MaxDocumentBytes must be positive.");
    }
}

/// <summary>Represents a KML WGS 84 coordinate tuple (<c>lon,lat[,alt]</c>).</summary>
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
public readonly record struct KmlCoordinate(double Longitude, double Latitude, double? Altitude = null)
{
    /// <summary>Validates longitude (<c>[-180, 180]</c>), latitude (<c>[-90, 90]</c>), and optional finite altitude.</summary>
    public void Validate()
    {
        if (!double.IsFinite(Longitude) || Longitude is < KmlConstants.MinLongitude or > KmlConstants.MaxLongitude)
        {
            throw new KmlException(
                KmlFailureKind.InvalidCoordinate,
                string.Create(CultureInfo.InvariantCulture, $"KML longitude {Longitude} is out of bounds [-180, 180]."));
        }

        if (!double.IsFinite(Latitude) || Latitude is < KmlConstants.MinLatitude or > KmlConstants.MaxLatitude)
        {
            throw new KmlException(
                KmlFailureKind.InvalidCoordinate,
                string.Create(CultureInfo.InvariantCulture, $"KML latitude {Latitude} is out of bounds [-90, 90]."));
        }

        if (Altitude is double alt && !double.IsFinite(alt))
        {
            throw new KmlException(
                KmlFailureKind.InvalidCoordinate,
                string.Create(CultureInfo.InvariantCulture, $"KML altitude {alt} must be finite."));
        }
    }
}

/// <summary>Represents an untyped <c>&lt;ExtendedData&gt;&lt;Data name="..."&gt;&lt;value&gt;...&lt;/value&gt;&lt;/Data&gt;&lt;/ExtendedData&gt;</c> item.</summary>
public sealed class KmlDataItem
{
    /// <summary>Gets or sets the data item name attribute.</summary>
    public required string Name { get; set; }

    /// <summary>Gets or sets optional display name.</summary>
    public string? DisplayName { get; set; }

    /// <summary>Gets or sets the item value.</summary>
    public string? Value { get; set; }
}

/// <summary>Base class for KML geometries.</summary>
public abstract class KmlGeometry
{
    /// <summary>Gets or sets the optional altitude mode (including <c>gx:altitudeMode</c> values such as <c>clampToSeaFloor</c>).</summary>
    public string? AltitudeMode { get; set; }

    /// <summary>Gets or sets whether <see cref="AltitudeMode"/> came from the <c>gx:</c> extension namespace.</summary>
    public bool IsGxAltitudeMode { get; set; }
}

/// <summary>Represents a KML <c>&lt;Point&gt;</c>.</summary>
public sealed class KmlPoint : KmlGeometry
{
    /// <summary>Gets or sets the point coordinate.</summary>
    public KmlCoordinate Coordinate { get; set; }
}

/// <summary>Represents a KML <c>&lt;LineString&gt;</c>.</summary>
public sealed class KmlLineString : KmlGeometry
{
    /// <summary>Gets or sets optional tessellate flag.</summary>
    public bool? Tessellate { get; set; }

    /// <summary>Gets the ordered line coordinates.</summary>
    public IList<KmlCoordinate> Coordinates { get; } = [];
}

/// <summary>Represents a KML <c>&lt;LinearRing&gt;</c>.</summary>
public sealed class KmlLinearRing : KmlGeometry
{
    /// <summary>Gets the ordered ring coordinates.</summary>
    public IList<KmlCoordinate> Coordinates { get; } = [];
}

/// <summary>Represents a KML <c>&lt;Polygon&gt;</c>.</summary>
public sealed class KmlPolygon : KmlGeometry
{
    /// <summary>Gets or sets the outer boundary ring.</summary>
    public KmlLinearRing? OuterBoundary { get; set; }

    /// <summary>Gets optional inner boundary cutout rings.</summary>
    public IList<KmlLinearRing> InnerBoundaries { get; } = [];
}

/// <summary>Represents a KML <c>&lt;MultiGeometry&gt;</c>.</summary>
public sealed class KmlMultiGeometry : KmlGeometry
{
    /// <summary>Gets the child geometries.</summary>
    public IList<KmlGeometry> Geometries { get; } = [];
}

/// <summary>Represents a Google Earth <c>&lt;gx:Track&gt;</c> extension geometry.</summary>
public sealed class KmlGxTrack : KmlGeometry
{
    /// <summary>Gets the timestamp entries (<c>&lt;when&gt;</c>).</summary>
    public IList<string> When { get; } = [];

    /// <summary>Gets the coordinates (<c>&lt;gx:coord&gt;</c> space-separated <c>lon lat [alt]</c>).</summary>
    public IList<KmlCoordinate> Coordinates { get; } = [];
}

/// <summary>Base class for KML features.</summary>
public abstract class KmlFeature
{
    /// <summary>Gets or sets optional XML <c>id</c> attribute.</summary>
    public string? Id { get; set; }

    /// <summary>Gets or sets optional feature name.</summary>
    public string? Name { get; set; }

    /// <summary>Gets or sets optional feature description.</summary>
    public string? Description { get; set; }

    /// <summary>Gets or sets optional visibility flag.</summary>
    public bool? Visibility { get; set; }

    /// <summary>Gets or sets optional styleUrl reference.</summary>
    public string? StyleUrl { get; set; }

    /// <summary>Gets extended data entries.</summary>
    public IList<KmlDataItem> ExtendedData { get; } = [];
}

/// <summary>Represents a KML <c>&lt;Placemark&gt;</c>.</summary>
public sealed class KmlPlacemark : KmlFeature
{
    /// <summary>Gets or sets the optional geometry.</summary>
    public KmlGeometry? Geometry { get; set; }
}

/// <summary>Represents a KML <c>&lt;NetworkLink&gt;</c> referencing external or fragment KML data.</summary>
public sealed class KmlNetworkLink : KmlFeature
{
    /// <summary>Gets or sets the link <c>href</c>.</summary>
    public string? Href { get; set; }

    /// <summary>Gets or sets optional refresh mode.</summary>
    public string? RefreshMode { get; set; }

    /// <summary>Gets or sets optional refresh interval in seconds.</summary>
    public double? RefreshInterval { get; set; }
}

/// <summary>Represents a KML <c>&lt;Folder&gt;</c> or <c>&lt;Document&gt;</c> container feature.</summary>
public sealed class KmlContainer : KmlFeature
{
    /// <summary>Initializes a new <see cref="KmlContainer"/>.</summary>
    public KmlContainer(bool isDocument)
    {
        IsDocument = isDocument;
    }

    /// <summary>Gets a value indicating whether this container is a <c>&lt;Document&gt;</c> (otherwise <c>&lt;Folder&gt;</c>).</summary>
    public bool IsDocument { get; }

    /// <summary>Gets the nested child features.</summary>
    public IList<KmlFeature> Features { get; } = [];
}

/// <summary>Represents a parsed KML 2.2/2.3 document root.</summary>
public sealed class KmlDocument
{
    /// <summary>Gets or sets optional KML <c>hint</c> attribute (KML 2.3).</summary>
    public string? Hint { get; set; }

    /// <summary>Gets the top-level feature (typically a <see cref="KmlContainer"/>, <see cref="KmlPlacemark"/>, or <see cref="KmlNetworkLink"/>).</summary>
    public KmlFeature? Feature { get; set; }
}
