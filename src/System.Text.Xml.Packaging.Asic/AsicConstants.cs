namespace System.Text.Xml.Packaging.Asic;

/// <summary>
/// Well-known ETSI EN 319 162-1 V1.1.1 ASiC and OASIS ODF 1.2 manifest constants.
/// </summary>
public static class AsicConstants
{
    /// <summary>ASCII media type stored in <c>mimetype</c> for ASiC-S containers.</summary>
    public const string AsicSMediaType = "application/vnd.etsi.asic-s+zip";

    /// <summary>ASCII media type stored in <c>mimetype</c> for ASiC-E containers.</summary>
    public const string AsicEMediaType = "application/vnd.etsi.asic-e+zip";

    /// <summary>ETSI ASiC v1.2.1 XML namespace URI.</summary>
    public const string AsicNamespace = "http://uri.etsi.org/02918/v1.2.1#";

    /// <summary>OASIS OpenDocument v1.2 manifest XML namespace URI.</summary>
    public const string OdfManifestNamespace = "urn:oasis:names:tc:opendocument:xmlns:manifest:1.0";

    /// <summary>W3C XMLDSig namespace URI.</summary>
    public const string XmlDsigNamespace = "http://www.w3.org/2000/09/xmldsig#";

    /// <summary>Required stored-first entry path for container media type identification.</summary>
    public const string MimetypeEntryPath = "mimetype";

    /// <summary>Required manifest entry path for ASiC-E containers.</summary>
    public const string ManifestEntryPath = "META-INF/manifest.xml";

    /// <summary>Default XAdES signatures container entry path.</summary>
    public const string DefaultSignaturesEntryPath = "META-INF/signatures.xml";

    /// <summary>Prefix for ASiC container metadata entries.</summary>
    internal const string MetaInfPrefix = "META-INF/";
}
