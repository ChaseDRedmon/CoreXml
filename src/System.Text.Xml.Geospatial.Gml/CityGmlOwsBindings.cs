using System.Globalization;
using System.Text.Xml.Dom;

namespace System.Text.Xml.Geospatial.Gml;

/// <summary>Represents a synthetic CityGML 2.0/3.0 <c>Building</c> feature binding.</summary>
public sealed class CityGmlBuilding
{
    /// <summary>Gets or sets the <c>gml:id</c> identifier.</summary>
    public string? GmlId { get; set; }

    /// <summary>Gets or sets optional building name.</summary>
    public string? Name { get; set; }

    /// <summary>Gets or sets optional measured height.</summary>
    public double? MeasuredHeight { get; set; }

    /// <summary>Gets or sets optional storeys above ground.</summary>
    public int? StoreysAboveGround { get; set; }

    /// <summary>Gets or sets optional SRS metadata associated with the building geometry.</summary>
    public GmlSrsMetadata? SrsMetadata { get; set; }
}

/// <summary>Represents a synthetic CityGML 2.0/3.0 <c>CityModel</c>.</summary>
public sealed class CityGmlModel
{
    /// <summary>Gets or sets the CityGML namespace URI (2.0 or 3.0).</summary>
    public string NamespaceUri { get; set; } = GmlConstants.CityGml20NamespaceUri;

    /// <summary>Gets or sets optional model name.</summary>
    public string? Name { get; set; }

    /// <summary>Gets the parsed building members.</summary>
    public IList<CityGmlBuilding> Buildings { get; } = [];
}

/// <summary>Represents an OWS 1.1/2.0 <c>ows:Exception</c> entry.</summary>
public sealed record OwsExceptionEntry(string ExceptionCode, string? Locator, IReadOnlyList<string> ExceptionTexts);

/// <summary>Represents an OWS 1.1/2.0 <c>ows:ExceptionReport</c>.</summary>
public sealed record OwsExceptionReport(string Version, IReadOnlyList<OwsExceptionEntry> Exceptions);

/// <summary>Represents an OWS 1.1/2.0 <c>ows:BoundingBox</c>.</summary>
public sealed record OwsBoundingBox(string? Crs, double[] LowerCorner, double[] UpperCorner);

/// <summary>Synthetic CityGML 2.0/3.0 and OWS 1.1/2.0 document readers over <see cref="XmlDocument"/>.</summary>
public static class CityGmlOwsBindings
{
    /// <summary>Reads a CityGML 2.0/3.0 <c>CityModel</c> from an <see cref="XmlDocument"/>.</summary>
    public static CityGmlModel ReadCityModel(XmlDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        XmlElementView root = document.RootElement;
        if (!string.Equals(root.LocalName, "CityModel", StringComparison.Ordinal))
            throw new GmlException(GmlFailureKind.InvalidStructure, $"Expected root <CityModel>, found <{root.LocalName}>.", root.LocalName);

        var model = new CityGmlModel { NamespaceUri = root.NamespaceUri };
        foreach (XmlElementView child in root.EnumerateElements())
        {
            if (string.Equals(child.LocalName, "name", StringComparison.Ordinal))
            {
                model.Name = child.GetInnerText();
            }
            else if (string.Equals(child.LocalName, "cityObjectMember", StringComparison.Ordinal))
            {
                foreach (XmlElementView member in child.EnumerateElements())
                {
                    if (string.Equals(member.LocalName, "Building", StringComparison.Ordinal))
                        model.Buildings.Add(ReadBuilding(member));
                }
            }
        }
        return model;
    }

    /// <summary>Reads an OWS 1.1/2.0 <c>ExceptionReport</c> from an <see cref="XmlDocument"/>.</summary>
    public static OwsExceptionReport ReadOwsExceptionReport(XmlDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        XmlElementView root = document.RootElement;
        if (!string.Equals(root.LocalName, "ExceptionReport", StringComparison.Ordinal))
            throw new GmlException(GmlFailureKind.InvalidStructure, $"Expected root <ExceptionReport>, found <{root.LocalName}>.", root.LocalName);

        string version = root.GetAttribute("version") ?? string.Empty;
        var entries = new List<OwsExceptionEntry>();
        foreach (XmlElementView ex in root.EnumerateElements())
        {
            if (!string.Equals(ex.LocalName, "Exception", StringComparison.Ordinal))
                continue;
            string code = ex.GetAttribute("exceptionCode") ?? string.Empty;
            string? locator = ex.GetAttribute("locator");
            var texts = new List<string>();
            foreach (XmlElementView text in ex.EnumerateElements())
            {
                if (string.Equals(text.LocalName, "ExceptionText", StringComparison.Ordinal))
                    texts.Add(text.GetInnerText());
            }
            entries.Add(new OwsExceptionEntry(code, locator, texts));
        }

        return new OwsExceptionReport(version, entries);
    }

    /// <summary>Reads an OWS 1.1/2.0 <c>BoundingBox</c> element.</summary>
    public static OwsBoundingBox ReadOwsBoundingBox(XmlElementView element)
    {
        string? crs = element.GetAttribute("crs");
        double[] lower = [];
        double[] upper = [];
        foreach (XmlElementView child in element.EnumerateElements())
        {
            if (string.Equals(child.LocalName, "LowerCorner", StringComparison.Ordinal))
                lower = ParseDoubleList(child.GetInnerText());
            else if (string.Equals(child.LocalName, "UpperCorner", StringComparison.Ordinal))
                upper = ParseDoubleList(child.GetInnerText());
        }

        if (lower.Length == 0 || lower.Length != upper.Length)
            throw new GmlException(GmlFailureKind.InvalidCoordinate, "OWS BoundingBox LowerCorner and UpperCorner must be non-empty and equal length.", element.LocalName);

        return new OwsBoundingBox(crs, lower, upper);
    }

    private static CityGmlBuilding ReadBuilding(XmlElementView element)
    {
        string? id = element.GetAttribute("id", GmlConstants.Gml32NamespaceUri)
            ?? element.GetAttribute("id", GmlConstants.Gml31NamespaceUri);

        var building = new CityGmlBuilding { GmlId = id };
        foreach (XmlElementView child in element.EnumerateElements())
        {
            switch (child.LocalName)
            {
                case "name":
                    building.Name = child.GetInnerText();
                    break;
                case "measuredHeight":
                    if (double.TryParse(child.GetInnerText().Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double h) && double.IsFinite(h))
                        building.MeasuredHeight = h;
                    break;
                case "storeysAboveGround":
                    if (int.TryParse(child.GetInnerText().Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int s))
                        building.StoreysAboveGround = s;
                    break;
                case "boundedBy":
                    if (child.TryGetElement("Envelope", out XmlElementView env, GmlConstants.Gml32NamespaceUri)
                        || child.TryGetElement("Envelope", out env, GmlConstants.Gml31NamespaceUri))
                    {
                        building.SrsMetadata = GmlSrsMetadata.FromElement(env);
                    }
                    break;
            }
        }
        return building;
    }

    private static double[] ParseDoubleList(string text)
    {
        string[] parts = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var result = new double[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out double v) || !double.IsFinite(v))
                throw new GmlException(GmlFailureKind.InvalidCoordinate, $"Invalid OWS coordinate '{parts[i]}'.");
            result[i] = v;
        }
        return result;
    }
}
