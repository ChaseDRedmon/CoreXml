using System.Globalization;
using CoreXml.Dom;

namespace CoreXml.Geospatial.Metadata;

/// <summary>
/// Reads ISO 19115-3 (2023 <c>schemas.isotc211.org</c> and legacy <c>standards.iso.org</c>) and
/// ISO 19139 (<c>gmd</c>) metadata documents over <see cref="XmlDocument"/> with DTD/XXE rejection.
/// </summary>
public static class Iso19115MetadataReader
{
    /// <summary>Reads a metadata record from UTF-8 bytes.</summary>
    public static Iso19115MetadataRecord Read(ReadOnlySpan<byte> utf8Xml)
    {
        try
        {
            using XmlDocument doc = XmlDocument.Parse(utf8Xml);
            return Read(doc);
        }
        catch (XmlProcessingException)
        {
            throw new Iso19115Exception(Iso19115FailureKind.InvalidXml, "Malformed ISO 19115/19139 XML document.");
        }
        catch (FormatException)
        {
            throw new Iso19115Exception(Iso19115FailureKind.InvalidXml, "Malformed ISO 19115/19139 XML document.");
        }
    }

    /// <summary>Reads a metadata record from a UTF-8 stream.</summary>
    public static Iso19115MetadataRecord Read(Stream utf8Xml)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        try
        {
            using XmlDocument doc = XmlDocument.Parse(utf8Xml);
            return Read(doc);
        }
        catch (XmlProcessingException)
        {
            throw new Iso19115Exception(Iso19115FailureKind.InvalidXml, "Malformed ISO 19115/19139 XML document.");
        }
        catch (FormatException)
        {
            throw new Iso19115Exception(Iso19115FailureKind.InvalidXml, "Malformed ISO 19115/19139 XML document.");
        }
    }

    /// <summary>Reads a metadata record from an XML string.</summary>
    public static Iso19115MetadataRecord Read(string xml)
    {
        ArgumentNullException.ThrowIfNull(xml);
        try
        {
            using XmlDocument doc = XmlDocument.Parse(xml);
            return Read(doc);
        }
        catch (XmlProcessingException)
        {
            throw new Iso19115Exception(Iso19115FailureKind.InvalidXml, "Malformed ISO 19115/19139 XML document.");
        }
        catch (FormatException)
        {
            throw new Iso19115Exception(Iso19115FailureKind.InvalidXml, "Malformed ISO 19115/19139 XML document.");
        }
    }

    /// <summary>Reads a metadata record from an already-parsed <see cref="XmlDocument"/>.</summary>
    public static Iso19115MetadataRecord Read(XmlDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        XmlElementView root = document.RootElement;
        if (!string.Equals(root.LocalName, "MD_Metadata", StringComparison.Ordinal))
            throw new Iso19115Exception(Iso19115FailureKind.UnsupportedProfile, "Expected root <MD_Metadata> element.");

        Iso19115Profile profile = Iso19115Namespaces.DetectProfile(root.NamespaceUri);
        if (profile == Iso19115Profile.Unknown)
            throw new Iso19115Exception(Iso19115FailureKind.UnsupportedProfile, "Unsupported ISO 19115/19139 root namespace.");

        var record = new Iso19115MetadataRecord { Profile = profile };

        if (profile == Iso19115Profile.Iso19139Gmd)
            ReadLegacyGmd(root, record);
        else
            ReadIso19115_3(root, record);

        return record;
    }

    private static void ReadIso19115_3(XmlElementView root, Iso19115MetadataRecord record)
    {
        foreach (XmlElementView child in root.EnumerateElements())
        {
            switch (child.LocalName)
            {
                case "metadataIdentifier":
                    record.FileIdentifier ??= FindFirstText(child, "code");
                    break;
                case "defaultLocale":
                    record.Language ??= FindFirstCodeListOrText(child, "language");
                    break;
                case "metadataScope":
                    record.HierarchyLevel ??= FindFirstCodeListOrText(child, "resourceScope");
                    break;
                case "dateInfo":
                    record.DateStamp ??= FindFirstText(child, "date");
                    break;
                case "contact":
                    record.ContactName ??= FindFirstText(child, "name") ?? FindFirstText(child, "organisationName");
                    break;
                case "identificationInfo":
                    ReadIdentificationInfo(child, record);
                    break;
                case "referenceSystemInfo":
                    record.ReferenceSystemCode ??= FindFirstText(child, "code");
                    break;
                case "resourceLineage":
                    record.LineageStatement ??= FindFirstText(child, "statement");
                    break;
            }
        }
    }

    private static void ReadLegacyGmd(XmlElementView root, Iso19115MetadataRecord record)
    {
        foreach (XmlElementView child in root.EnumerateElements())
        {
            switch (child.LocalName)
            {
                case "fileIdentifier":
                    record.FileIdentifier ??= ReadCharacterString(child);
                    break;
                case "language":
                    record.Language ??= FindCodeListOrCharacterString(child);
                    break;
                case "hierarchyLevel":
                    record.HierarchyLevel ??= FindCodeListOrCharacterString(child);
                    break;
                case "dateStamp":
                    record.DateStamp ??= FindFirstText(child, "DateTime") ?? FindFirstText(child, "Date");
                    break;
                case "contact":
                    record.ContactName ??= FindFirstText(child, "organisationName") ?? FindFirstText(child, "individualName");
                    break;
                case "identificationInfo":
                    ReadIdentificationInfo(child, record);
                    break;
                case "referenceSystemInfo":
                    record.ReferenceSystemCode ??= FindFirstText(child, "code");
                    break;
                case "dataQualityInfo":
                    record.LineageStatement ??= FindFirstText(child, "statement");
                    break;
            }
        }
    }

    private static void ReadIdentificationInfo(XmlElementView idInfo, Iso19115MetadataRecord record)
    {
        foreach (XmlElementView desc in idInfo.EnumerateDescendants())
        {
            switch (desc.LocalName)
            {
                case "title" when record.Title is null:
                    record.Title = ReadCharacterString(desc);
                    break;
                case "abstract" when record.Abstract is null:
                    record.Abstract = ReadCharacterString(desc);
                    break;
                case "keyword":
                    string? kw = ReadCharacterString(desc);
                    if (!string.IsNullOrWhiteSpace(kw))
                        record.Keywords.Add(kw);
                    break;
                case "EX_GeographicBoundingBox" when record.BoundingBox is null:
                    record.BoundingBox = ReadBoundingBox(desc);
                    break;
            }
        }
    }

    private static Iso19115GeographicBoundingBox? ReadBoundingBox(XmlElementView bbox)
    {
        double? west = null;
        double? east = null;
        double? south = null;
        double? north = null;

        foreach (XmlElementView child in bbox.EnumerateElements())
        {
            switch (child.LocalName)
            {
                case "westBoundLongitude":
                    west = ParseDecimalOrDouble(child);
                    break;
                case "eastBoundLongitude":
                    east = ParseDecimalOrDouble(child);
                    break;
                case "southBoundLatitude":
                    south = ParseDecimalOrDouble(child);
                    break;
                case "northBoundLatitude":
                    north = ParseDecimalOrDouble(child);
                    break;
            }
        }

        if (west is double w && east is double e && south is double s && north is double n)
            return new Iso19115GeographicBoundingBox(w, e, s, n);

        return null;
    }

    private static double ParseDecimalOrDouble(XmlElementView element)
    {
        string text = (FindFirstText(element, "Decimal") ?? element.GetInnerText()).Trim();
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
            throw new Iso19115Exception(Iso19115FailureKind.InvalidBoundingBox, "Invalid geographic bounding box coordinate.");
        return value;
    }

    private static string? ReadCharacterString(XmlElementView element)
    {
        string? inner = FindFirstText(element, "CharacterString") ?? element.GetInnerText();
        return string.IsNullOrWhiteSpace(inner) ? null : inner.Trim();
    }

    private static string? FindFirstText(XmlElementView root, string localName)
    {
        foreach (XmlElementView d in root.EnumerateDescendants(includeSelf: false))
        {
            if (string.Equals(d.LocalName, localName, StringComparison.Ordinal))
            {
                string text = d.GetInnerText().Trim();
                if (text.Length > 0)
                    return text;
            }
        }
        return null;
    }

    private static string? FindFirstCodeListOrText(XmlElementView root, string localName)
    {
        foreach (XmlElementView d in root.EnumerateDescendants(includeSelf: false))
        {
            if (string.Equals(d.LocalName, localName, StringComparison.Ordinal))
                return FindCodeListOrCharacterString(d);
        }
        return null;
    }

    private static string? FindCodeListOrCharacterString(XmlElementView element)
    {
        foreach (XmlElementView d in element.EnumerateDescendants(includeSelf: false))
        {
            if (d.TryGetAttribute("codeListValue", out string? codeVal) && !string.IsNullOrWhiteSpace(codeVal))
                return codeVal.Trim();
            if (string.Equals(d.LocalName, "CharacterString", StringComparison.Ordinal))
            {
                string text = d.GetInnerText().Trim();
                if (text.Length > 0)
                    return text;
            }
        }

        string fallback = element.GetInnerText().Trim();
        return fallback.Length > 0 ? fallback : null;
    }
}
