using System.Globalization;
using System.Text.Xml.Dom;

namespace System.Text.Xml.Geospatial.Gml;

/// <summary>Namespace URI constants for GML, XLink, CityGML, and OWS bindings.</summary>
public static class GmlConstants
{
    /// <summary>GML 3.2 namespace URI.</summary>
    public const string Gml32NamespaceUri = "http://www.opengis.net/gml/3.2";

    /// <summary>GML 3.1.1 namespace URI.</summary>
    public const string Gml31NamespaceUri = "http://www.opengis.net/gml";

    /// <summary>GML 3.3 compact encoding namespace URI.</summary>
    public const string Gml33NamespaceUri = "http://www.opengis.net/gml/3.3/ce";

    /// <summary>W3C XLink namespace URI.</summary>
    public const string XLinkNamespaceUri = "http://www.w3.org/1999/xlink";

    /// <summary>CityGML 2.0 core namespace URI.</summary>
    public const string CityGml20NamespaceUri = "http://www.opengis.net/citygml/2.0";

    /// <summary>CityGML 3.0 core namespace URI.</summary>
    public const string CityGml30NamespaceUri = "http://www.opengis.net/citygml/3.0";

    /// <summary>OWS 1.1 namespace URI.</summary>
    public const string Ows11NamespaceUri = "http://www.opengis.net/ows/1.1";

    /// <summary>OWS 2.0 namespace URI.</summary>
    public const string Ows20NamespaceUri = "http://www.opengis.net/ows/2.0";

    /// <summary>Returns <see langword="true"/> when <paramref name="namespaceUri"/> is a supported GML 3.1/3.2/3.3 namespace.</summary>
    public static bool IsGmlNamespace(string? namespaceUri) =>
        string.Equals(namespaceUri, Gml32NamespaceUri, StringComparison.Ordinal)
        || string.Equals(namespaceUri, Gml31NamespaceUri, StringComparison.Ordinal)
        || string.Equals(namespaceUri, Gml33NamespaceUri, StringComparison.Ordinal);
}

/// <summary>Spatial reference system metadata extracted from a GML geometry or <c>&lt;gml:posList&gt;</c> element.</summary>
public sealed record GmlSrsMetadata(
    string? SrsName,
    int SrsDimension,
    IReadOnlyList<string> AxisLabels,
    IReadOnlyList<string> UomLabels,
    long? Count = null)
{
    /// <summary>Default 2D SRS metadata with <c>srsDimension = 2</c>.</summary>
    public static GmlSrsMetadata Default2D { get; } = new(null, 2, [], []);

    /// <summary>Extracts SRS metadata from an <see cref="XmlElementView"/>, validating positive <c>srsDimension</c> and non-negative <c>count</c>.</summary>
    public static GmlSrsMetadata FromElement(XmlElementView element, int defaultSrsDimension = 2)
    {
        if (defaultSrsDimension < 1)
            throw new ArgumentOutOfRangeException(nameof(defaultSrsDimension), "defaultSrsDimension must be positive.");

        string? srsName = element.GetAttribute("srsName");
        int srsDimension = defaultSrsDimension;
        if (element.TryGetAttribute("srsDimension", out string? dimRaw) && !string.IsNullOrWhiteSpace(dimRaw))
        {
            if (!int.TryParse(dimRaw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out srsDimension) || srsDimension < 1)
                throw new GmlException(GmlFailureKind.InvalidCoordinate, $"Invalid srsDimension '{dimRaw}'.", element.LocalName);
        }

        long? count = null;
        if (element.TryGetAttribute("count", out string? countRaw) && !string.IsNullOrWhiteSpace(countRaw))
        {
            if (!long.TryParse(countRaw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsedCount) || parsedCount < 0)
                throw new GmlException(GmlFailureKind.InvalidCoordinate, $"Invalid posList count '{countRaw}'.", element.LocalName);
            count = parsedCount;
        }

        string[] axisLabels = SplitTokens(element.GetAttribute("axisLabels"));
        string[] uomLabels = SplitTokens(element.GetAttribute("uomLabels"));
        if (axisLabels.Length > 0 && axisLabels.Length != srsDimension)
            throw new GmlException(GmlFailureKind.InvalidCoordinate, string.Create(CultureInfo.InvariantCulture, $"axisLabels count ({axisLabels.Length}) does not match srsDimension ({srsDimension})."), element.LocalName);
        if (uomLabels.Length > 0 && uomLabels.Length != srsDimension)
            throw new GmlException(GmlFailureKind.InvalidCoordinate, string.Create(CultureInfo.InvariantCulture, $"uomLabels count ({uomLabels.Length}) does not match srsDimension ({srsDimension})."), element.LocalName);

        return new GmlSrsMetadata(srsName, srsDimension, axisLabels, uomLabels, count);
    }

    private static string[] SplitTokens(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return [];
        return raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }
}
