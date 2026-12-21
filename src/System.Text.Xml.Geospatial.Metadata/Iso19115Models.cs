using System.Globalization;
using System.Text.Xml.Catalogs;
using System.Text.Xml.Schema;
using System.Text.Xml.Schematron;

namespace System.Text.Xml.Geospatial.Metadata;

/// <summary>Categorizes failures raised while parsing or validating ISO 19115-3 / ISO 19139 metadata.</summary>
public enum Iso19115FailureKind
{
    /// <summary>Malformed XML or DTD/XXE construct rejected fail-closed.</summary>
    InvalidXml = 1,

    /// <summary>Unsupported root element or namespace profile.</summary>
    UnsupportedProfile = 2,

    /// <summary>Invalid geographic bounding box or numeric value.</summary>
    InvalidBoundingBox = 3,

    /// <summary>Offline XSD schema compilation or validation error.</summary>
    SchemaError = 4,

    /// <summary>Schematron compilation or evaluation error.</summary>
    SchematronError = 5,
}

/// <summary>Exception raised when ISO 19115-3 / ISO 19139 metadata parsing fails.</summary>
public sealed class Iso19115Exception : Exception
{
    /// <summary>Initializes a new instance of <see cref="Iso19115Exception"/>.</summary>
    public Iso19115Exception(Iso19115FailureKind failureKind, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        FailureKind = failureKind;
    }

    /// <summary>Gets the failure category.</summary>
    public Iso19115FailureKind FailureKind { get; }
}

/// <summary>Represents an ISO 19115/19139 geographic bounding box in WGS 84 decimal degrees.</summary>
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
public readonly record struct Iso19115GeographicBoundingBox(double West, double East, double South, double North)
{
    /// <summary>Returns <see langword="true"/> when all coordinates are finite, within WGS 84 bounds, and <see cref="South"/> &lt;= <see cref="North"/>.</summary>
    public bool IsValid =>
        double.IsFinite(West) && West is >= -180.0 and <= 180.0
        && double.IsFinite(East) && East is >= -180.0 and <= 180.0
        && double.IsFinite(South) && South is >= -90.0 and <= 90.0
        && double.IsFinite(North) && North is >= -90.0 and <= 90.0
        && South <= North;

    /// <summary>Formats a concise diagnostic representation.</summary>
    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"[{West}, {South}, {East}, {North}]");
}

/// <summary>Normalized representation of an ISO 19115-3 (2023 or legacy) or ISO 19139 (<c>gmd</c>) metadata record.</summary>
public sealed class Iso19115MetadataRecord
{
    /// <summary>Gets or sets the detected namespace profile.</summary>
    public Iso19115Profile Profile { get; set; }

    /// <summary>Gets or sets the metadata file/record identifier.</summary>
    public string? FileIdentifier { get; set; }

    /// <summary>Gets or sets the metadata language code.</summary>
    public string? Language { get; set; }

    /// <summary>Gets or sets the hierarchy / scope level code.</summary>
    public string? HierarchyLevel { get; set; }

    /// <summary>Gets or sets the metadata date stamp.</summary>
    public string? DateStamp { get; set; }

    /// <summary>Gets or sets the primary contact organisation or individual name.</summary>
    public string? ContactName { get; set; }

    /// <summary>Gets or sets the dataset/resource title.</summary>
    public string? Title { get; set; }

    /// <summary>Gets or sets the dataset/resource abstract.</summary>
    public string? Abstract { get; set; }

    /// <summary>Gets the extracted keywords.</summary>
    public IList<string> Keywords { get; } = [];

    /// <summary>Gets or sets the primary geographic bounding box.</summary>
    public Iso19115GeographicBoundingBox? BoundingBox { get; set; }

    /// <summary>Gets or sets the reference system identifier code (for example <c>EPSG:4326</c>).</summary>
    public string? ReferenceSystemCode { get; set; }

    /// <summary>Gets or sets the lineage statement text.</summary>
    public string? LineageStatement { get; set; }
}

/// <summary>Represents a single structural validation issue reported by <see cref="Iso19115MetadataValidator"/>.</summary>
public sealed record Iso19115ValidationIssue(string Code, string Message, bool IsError = true);

/// <summary>Options controlling ISO 19115-3 / ISO 19139 validation, offline catalog XSD resolution, and INSPIRE Schematron <c>xpath2</c>.</summary>
public sealed class Iso19115ValidationOptions
{
    /// <summary>Gets the default options (built-in INSPIRE-aligned Schematron <c>xpath2</c> rules enabled, offline-only).</summary>
    public static Iso19115ValidationOptions Default { get; } = new();

    /// <summary>Gets or sets an optional pre-compiled offline XSD schema.</summary>
    public XmlCompiledSchema? CompiledSchema { get; set; }

    /// <summary>Gets or sets an optional offline OASIS catalog resolver used with <see cref="RootSchemaXml"/> or <see cref="RootSchemaTargetNamespace"/>.</summary>
    public CatalogSchemaResolver? CatalogSchemaResolver { get; set; }

    /// <summary>Gets or sets optional root XSD XML text to compile offline via <see cref="CatalogSchemaResolver"/>.</summary>
    public string? RootSchemaXml { get; set; }

    /// <summary>Gets or sets optional root XSD target namespace.</summary>
    public string? RootSchemaTargetNamespace { get; set; }

    /// <summary>Gets or sets an optional custom compiled INSPIRE/ISO Schematron schema (compiled with <c>.UseXPath2()</c>).</summary>
    public SchematronSchema? CustomSchematron { get; set; }

    /// <summary>Gets or sets whether built-in INSPIRE-aligned Schematron <c>xpath2</c> rules run when <see cref="CustomSchematron"/> is null. Defaults to <see langword="true"/>.</summary>
    public bool RunInspireSchematron { get; set; } = true;

    /// <summary>Gets or sets whether <see cref="Iso19115MetadataRecord.ReferenceSystemCode"/> is required. Defaults to <see langword="false"/>.</summary>
    public bool RequireReferenceSystem { get; set; }
}

/// <summary>Combined result returned by <see cref="Iso19115MetadataValidator"/>.</summary>
public sealed class Iso19115ValidationResult
{
    /// <summary>Initializes a new <see cref="Iso19115ValidationResult"/>.</summary>
    public Iso19115ValidationResult(
        Iso19115MetadataRecord record,
        IReadOnlyList<Iso19115ValidationIssue> issues,
        XmlSchemaValidationResult? schemaResult,
        SchematronReport? schematronReport)
    {
        Record = record;
        Issues = issues;
        SchemaResult = schemaResult;
        SchematronReport = schematronReport;
        bool hasError = false;
        for (int i = 0; i < issues.Count; i++)
        {
            if (issues[i].IsError)
            {
                hasError = true;
                break;
            }
        }

        IsValid = !hasError
            && (schemaResult is null || schemaResult.IsValid)
            && (schematronReport is null || schematronReport.IsValid);
    }

    /// <summary>Gets a value indicating whether structural, optional offline XSD, and Schematron <c>xpath2</c> checks all passed.</summary>
    public bool IsValid { get; }

    /// <summary>Gets the parsed metadata record.</summary>
    public Iso19115MetadataRecord Record { get; }

    /// <summary>Gets the detected profile.</summary>
    public Iso19115Profile Profile => Record.Profile;

    /// <summary>Gets the structural validation issues.</summary>
    public IReadOnlyList<Iso19115ValidationIssue> Issues { get; }

    /// <summary>Gets the optional offline XSD validation result.</summary>
    public XmlSchemaValidationResult? SchemaResult { get; }

    /// <summary>Gets the optional Schematron <c>xpath2</c> validation report.</summary>
    public SchematronReport? SchematronReport { get; }
}
