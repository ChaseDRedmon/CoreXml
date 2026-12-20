namespace System.Text.Xml.Geospatial.Metadata;

/// <summary>Identifies the ISO 19115 / 19139 metadata namespace family detected on a document root.</summary>
public enum Iso19115Profile
{
    /// <summary>Unrecognized or unsupported metadata namespace.</summary>
    Unknown = 0,

    /// <summary>ISO 19115-3 using 2023 <c>https://schemas.isotc211.org/19115/-3/...</c> namespace URIs.</summary>
    Iso19115Part3Edition2023 = 1,

    /// <summary>ISO 19115-3 using legacy <c>http://standards.iso.org/iso/19115/-3/...</c> namespace URIs.</summary>
    Iso19115Part3Legacy = 2,

    /// <summary>Legacy ISO 19139 using <c>http://www.isotc211.org/2005/gmd</c> namespace URI.</summary>
    Iso19139Gmd = 3,
}

/// <summary>Namespace URI constants for ISO 19115-3 (2023 and legacy) and ISO 19139 (<c>gmd</c>).</summary>
public static class Iso19115Namespaces
{
    // ISO 19115-3 (2023 schemas.isotc211.org)
    /// <summary>ISO 19115-3 2023 <c>mdb</c> namespace URI.</summary>
    public const string Mdb2023 = "https://schemas.isotc211.org/19115/-3/mdb/1.0";
    /// <summary>ISO 19115-3 2023 <c>mri</c> namespace URI.</summary>
    public const string Mri2023 = "https://schemas.isotc211.org/19115/-3/mri/1.0";
    /// <summary>ISO 19115-3 2023 <c>cit</c> namespace URI.</summary>
    public const string Cit2023 = "https://schemas.isotc211.org/19115/-3/cit/2.0";
    /// <summary>ISO 19115-3 2023 <c>gco</c> namespace URI.</summary>
    public const string Gco2023 = "https://schemas.isotc211.org/19115/-3/gco/1.0";
    /// <summary>ISO 19115-3 2023 <c>mcc</c> namespace URI.</summary>
    public const string Mcc2023 = "https://schemas.isotc211.org/19115/-3/mcc/1.0";
    /// <summary>ISO 19115-3 2023 <c>gex</c> namespace URI.</summary>
    public const string Gex2023 = "https://schemas.isotc211.org/19115/-3/gex/1.0";
    /// <summary>ISO 19115-3 2023 <c>mrs</c> namespace URI.</summary>
    public const string Mrs2023 = "https://schemas.isotc211.org/19115/-3/mrs/1.0";
    /// <summary>ISO 19115-3 2023 <c>mrd</c> namespace URI.</summary>
    public const string Mrd2023 = "https://schemas.isotc211.org/19115/-3/mrd/1.0";
    /// <summary>ISO 19115-3 2023 <c>mrl</c> namespace URI.</summary>
    public const string Mrl2023 = "https://schemas.isotc211.org/19115/-3/mrl/1.0";

    // ISO 19115-3 (legacy standards.iso.org)
    /// <summary>ISO 19115-3 legacy <c>mdb/2.0</c> namespace URI.</summary>
    public const string MdbLegacy20 = "http://standards.iso.org/iso/19115/-3/mdb/2.0";
    /// <summary>ISO 19115-3 legacy <c>mdb/1.0</c> namespace URI.</summary>
    public const string MdbLegacy10 = "http://standards.iso.org/iso/19115/-3/mdb/1.0";
    /// <summary>ISO 19115-3 legacy <c>mri/1.0</c> namespace URI.</summary>
    public const string MriLegacy = "http://standards.iso.org/iso/19115/-3/mri/1.0";
    /// <summary>ISO 19115-3 legacy <c>cit/2.0</c> namespace URI.</summary>
    public const string CitLegacy = "http://standards.iso.org/iso/19115/-3/cit/2.0";
    /// <summary>ISO 19115-3 legacy <c>gco/1.0</c> namespace URI.</summary>
    public const string GcoLegacy = "http://standards.iso.org/iso/19115/-3/gco/1.0";
    /// <summary>ISO 19115-3 legacy <c>mcc/1.0</c> namespace URI.</summary>
    public const string MccLegacy = "http://standards.iso.org/iso/19115/-3/mcc/1.0";
    /// <summary>ISO 19115-3 legacy <c>gex/1.0</c> namespace URI.</summary>
    public const string GexLegacy = "http://standards.iso.org/iso/19115/-3/gex/1.0";
    /// <summary>ISO 19115-3 legacy <c>mrs/1.0</c> namespace URI.</summary>
    public const string MrsLegacy = "http://standards.iso.org/iso/19115/-3/mrs/1.0";
    /// <summary>ISO 19115-3 legacy <c>mrd/1.0</c> namespace URI.</summary>
    public const string MrdLegacy = "http://standards.iso.org/iso/19115/-3/mrd/1.0";
    /// <summary>ISO 19115-3 legacy <c>mrl/1.0</c> namespace URI.</summary>
    public const string MrlLegacy = "http://standards.iso.org/iso/19115/-3/mrl/1.0";

    // ISO 19139 legacy gmd
    /// <summary>Legacy ISO 19139 <c>gmd</c> namespace URI.</summary>
    public const string Gmd = "http://www.isotc211.org/2005/gmd";
    /// <summary>Legacy ISO 19139 <c>gco</c> namespace URI.</summary>
    public const string Gco19139 = "http://www.isotc211.org/2005/gco";
    /// <summary>Legacy ISO 19139 <c>gmx</c> namespace URI.</summary>
    public const string Gmx = "http://www.isotc211.org/2005/gmx";
    /// <summary>Legacy ISO 19139 <c>srv</c> namespace URI.</summary>
    public const string Srv = "http://www.isotc211.org/2005/srv";

    /// <summary>Detects the ISO 19115/19139 profile from a root element namespace URI.</summary>
    public static Iso19115Profile DetectProfile(string? rootNamespaceUri)
    {
        if (string.IsNullOrEmpty(rootNamespaceUri))
            return Iso19115Profile.Unknown;

        if (rootNamespaceUri.StartsWith("https://schemas.isotc211.org/19115/-3/", StringComparison.Ordinal)
            || rootNamespaceUri.StartsWith("http://schemas.isotc211.org/19115/-3/", StringComparison.Ordinal))
        {
            return Iso19115Profile.Iso19115Part3Edition2023;
        }

        if (rootNamespaceUri.StartsWith("http://standards.iso.org/iso/19115/-3/", StringComparison.Ordinal)
            || rootNamespaceUri.StartsWith("https://standards.iso.org/iso/19115/-3/", StringComparison.Ordinal))
        {
            return Iso19115Profile.Iso19115Part3Legacy;
        }

        if (string.Equals(rootNamespaceUri, Gmd, StringComparison.Ordinal))
            return Iso19115Profile.Iso19139Gmd;

        return Iso19115Profile.Unknown;
    }
}
