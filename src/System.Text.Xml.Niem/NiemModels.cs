namespace System.Text.Xml.Niem;

/// <summary>Supported NIEM specification versions.</summary>
public enum NiemVersion
{
    /// <summary>Version could not be determined.</summary>
    Unknown = 0,

    /// <summary>NIEM 5.2 (NDR 5.0 / CTAS 3.0).</summary>
    Niem52 = 1,

    /// <summary>NIEMOpen 6.0 (NDR 6.0 / CTAS 6.0).</summary>
    Niem60 = 2,
}

/// <summary>Severity level for NIEM conformance diagnostics.</summary>
public enum NiemDiagnosticSeverity
{
    /// <summary>Blocking conformance failure.</summary>
    Error = 0,

    /// <summary>Non-blocking warning.</summary>
    Warning = 1,

    /// <summary>Informational diagnostic.</summary>
    Information = 2,
}

/// <summary>Well-known NIEM 5.2 and 6.0 namespace and conformance target URIs.</summary>
public static class NiemConstants
{
    /// <summary>NIEM CTAS 3.0 attribute namespace URI (NIEM 5.2).</summary>
    public const string Ctas30Namespace = "http://release.niem.gov/niem/conformanceTargets/3.0/";

    /// <summary>NIEMOpen CTAS 6.0 attribute namespace URI (NIEM 6.0).</summary>
    public const string Ctas60Namespace = "https://docs.oasis-open.org/niemopen/ns/specification/conformanceTargets/6.0/";

    /// <summary>NIEM 5.0/5.2 core namespace URI.</summary>
    public const string Niem52CoreNamespace = "http://release.niem.gov/niem/niem-core/5.0/";

    /// <summary>NIEMOpen 6.0 core namespace URI.</summary>
    public const string Niem60CoreNamespace = "https://docs.oasis-open.org/niemopen/ns/model/niem-core/6.0/";

    /// <summary>NIEM 5.0/5.2 structures namespace URI.</summary>
    public const string Niem52StructuresNamespace = "http://release.niem.gov/niem/structures/5.0/";

    /// <summary>NIEMOpen 6.0 structures namespace URI.</summary>
    public const string Niem60StructuresNamespace = "https://docs.oasis-open.org/niemopen/ns/model/structures/6.0/";

    /// <summary>NIEM 5.2 NDR Reference Schema Document target URI.</summary>
    public const string CtasTargetRef52 = "http://reference.niem.gov/niem/specification/naming-and-design-rules/5.0/#ReferenceSchemaDocument";

    /// <summary>NIEM 5.2 NDR Extension Schema Document target URI.</summary>
    public const string CtasTargetExt52 = "http://reference.niem.gov/niem/specification/naming-and-design-rules/5.0/#ExtensionSchemaDocument";

    /// <summary>NIEM 5.2 NDR Subset Schema Document target URI.</summary>
    public const string CtasTargetSubset52 = "http://reference.niem.gov/niem/specification/naming-and-design-rules/5.0/#SubsetSchemaDocument";

    /// <summary>NIEM 6.0 NDR Reference Schema Document target URI.</summary>
    public const string CtasTargetRef60 = "https://docs.oasis-open.org/niemopen/ns/specification/NDR/6.0/#ReferenceSchemaDocument";

    /// <summary>NIEM 6.0 NDR Extension Schema Document target URI.</summary>
    public const string CtasTargetExt60 = "https://docs.oasis-open.org/niemopen/ns/specification/NDR/6.0/#ExtensionSchemaDocument";

    /// <summary>NIEM 6.0 NDR Subset Schema Document target URI.</summary>
    public const string CtasTargetSubset60 = "https://docs.oasis-open.org/niemopen/ns/specification/NDR/6.0/#SubsetSchemaDocument";

    /// <summary>XML Schema namespace URI.</summary>
    public const string XsdNamespace = "http://www.w3.org/2001/XMLSchema";
}

/// <summary>A structured diagnostic produced by NIEM IEPD or CTAS validation.</summary>
/// <param name="Code">Machine-readable rule or failure code.</param>
/// <param name="Severity">Diagnostic severity.</param>
/// <param name="Location">Schema path or logical element location.</param>
/// <param name="Message">Diagnostic description.</param>
public sealed record NiemDiagnostic(
    string Code,
    NiemDiagnosticSeverity Severity,
    string Location,
    string Message);

/// <summary>Result returned by <see cref="NiemConformanceTargetValidator"/> and <see cref="NiemIepdPackage.ValidateAllSchemas"/>.</summary>
public sealed class NiemValidationResult
{
    /// <summary>Initializes a new <see cref="NiemValidationResult"/>.</summary>
    public NiemValidationResult(
        NiemVersion version,
        IReadOnlyList<string> conformanceTargets,
        IReadOnlyList<NiemDiagnostic> diagnostics,
        int schemasChecked = 1)
    {
        ArgumentNullException.ThrowIfNull(conformanceTargets);
        ArgumentNullException.ThrowIfNull(diagnostics);
        Version = version;
        ConformanceTargets = conformanceTargets;
        Diagnostics = diagnostics;
        SchemasChecked = schemasChecked;
        bool valid = true;
        for (int i = 0; i < diagnostics.Count; i++)
        {
            if (diagnostics[i].Severity == NiemDiagnosticSeverity.Error)
            {
                valid = false;
                break;
            }
        }

        IsValid = valid;
    }

    /// <summary>Gets a value indicating whether validation succeeded with zero error diagnostics.</summary>
    public bool IsValid { get; }

    /// <summary>Gets the detected or validated NIEM version.</summary>
    public NiemVersion Version { get; }

    /// <summary>Gets the CTAS conformance target URIs observed.</summary>
    public IReadOnlyList<string> ConformanceTargets { get; }

    /// <summary>Gets collected diagnostics.</summary>
    public IReadOnlyList<NiemDiagnostic> Diagnostics { get; }

    /// <summary>Gets the number of schema documents checked.</summary>
    public int SchemasChecked { get; }
}

/// <summary>Security quotas and loading options for offline NIEM IEPD packages.</summary>
public sealed class NiemIepdOptions
{
    /// <summary>Gets or sets the maximum catalog XML size in bytes.</summary>
    public int MaxCatalogBytes { get; set; } = 4 * 1024 * 1024;

    /// <summary>Gets or sets the maximum single schema/resource entry size in bytes.</summary>
    public long MaxSchemaBytes { get; set; } = 16L * 1024 * 1024;

    /// <summary>Gets or sets the maximum aggregate uncompressed package size in bytes.</summary>
    public long MaxTotalBytes { get; set; } = 64L * 1024 * 1024;

    /// <summary>Gets or sets the maximum number of entries in an IEPD package.</summary>
    public int MaxEntries { get; set; } = 256;

    /// <summary>Gets or sets the maximum decompression ratio for IEPD ZIP entries.</summary>
    public double MaxCompressionRatio { get; set; } = 100.0;

    /// <summary>Gets or sets the maximum XML element nesting depth.</summary>
    public int MaxDepth { get; set; } = 64;

    /// <summary>Gets or sets an explicit relative catalog file path (defaults to <c>xml-catalog.xml</c>, falling back to <c>catalog.xml</c>).</summary>
    public string? CatalogRelativePath { get; set; }

    internal void Validate()
    {
        if (MaxCatalogBytes <= 0) throw new InvalidOperationException("MaxCatalogBytes must be positive.");
        if (MaxSchemaBytes <= 0) throw new InvalidOperationException("MaxSchemaBytes must be positive.");
        if (MaxTotalBytes <= 0) throw new InvalidOperationException("MaxTotalBytes must be positive.");
        if (MaxEntries <= 0) throw new InvalidOperationException("MaxEntries must be positive.");
        if (MaxCompressionRatio <= 0) throw new InvalidOperationException("MaxCompressionRatio must be positive.");
        if (MaxDepth <= 0) throw new InvalidOperationException("MaxDepth must be positive.");
    }
}
