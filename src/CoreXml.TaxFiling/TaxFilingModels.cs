namespace CoreXml.TaxFiling;

/// <summary>Supported streaming tax-filing XML formats.</summary>
public enum TaxFilingFormat
{
    /// <summary>OECD Common Reporting Standard v3.0.</summary>
    Crs30 = 0,

    /// <summary>IRS FATCA XML Schema v2.0.1.</summary>
    Fatca201 = 1,

    /// <summary>OECD Country-by-Country Reporting v2.0.</summary>
    Cbc20 = 2,

    /// <summary>OECD Standard Audit File for Tax v2.00.</summary>
    Saft20 = 3,

    /// <summary>IRS Modernized e-File (MeF) submission manifest and ZIP package.</summary>
    IrsMef = 4,
}

/// <summary>Severity level for a tax-filing validation diagnostic.</summary>
public enum TaxDiagnosticSeverity
{
    /// <summary>Blocking validation failure.</summary>
    Error = 0,

    /// <summary>Non-blocking warning.</summary>
    Warning = 1,

    /// <summary>Informational diagnostic.</summary>
    Information = 2,
}

/// <summary>Well-known namespaces for supported tax-filing XML formats.</summary>
public static class TaxFilingConstants
{
    /// <summary>OECD CRS v3.0 namespace URI.</summary>
    public const string CrsV3Namespace = "urn:oecd:ties:crs:v3";

    /// <summary>Legacy OECD CRS v2.0 namespace URI (explicitly rejected by <see cref="CrsV3Validator"/>).</summary>
    public const string CrsV2Namespace = "urn:oecd:ties:crs:v2";

    /// <summary>Legacy OECD CRS v1.0 namespace URI (explicitly rejected by <see cref="CrsV3Validator"/>).</summary>
    public const string CrsV1Namespace = "urn:oecd:ties:crs:v1";

    /// <summary>IRS FATCA v2.0 / v2.0.1 namespace URI.</summary>
    public const string FatcaV2Namespace = "urn:oecd:ties:fatca:v2";

    /// <summary>OECD CbC v2.0 namespace URI.</summary>
    public const string CbcV2Namespace = "urn:oecd:ties:cbc:v2";

    /// <summary>Legacy OECD CbC v1.0 namespace URI (explicitly rejected by <see cref="CbcV2Validator"/>).</summary>
    public const string CbcV1Namespace = "urn:oecd:ties:cbc:v1";

    /// <summary>OECD SAF-T v2.00 namespace URI.</summary>
    public const string SaftV2Namespace = "urn:OECD:StandardAuditFile-Tax:2.00";

    /// <summary>IRS MeF e-file namespace URI.</summary>
    public const string IrsMefNamespace = "http://www.irs.gov/efile";
}

/// <summary>A single structured diagnostic emitted by a streaming tax-filing validator.</summary>
/// <param name="Code">Machine-readable diagnostic code.</param>
/// <param name="Severity">Diagnostic severity.</param>
/// <param name="ByteOffset">Approximate UTF-8 byte offset within the stream.</param>
/// <param name="Depth">Element nesting depth at which the diagnostic occurred.</param>
/// <param name="Path">Logical element path.</param>
/// <param name="Message">Diagnostic description.</param>
public sealed record TaxFilingDiagnostic(
    string Code,
    TaxDiagnosticSeverity Severity,
    long ByteOffset,
    int Depth,
    string Path,
    string Message);

/// <summary>Quotas and safety options for streaming tax-filing validators.</summary>
public sealed class TaxFilingValidationOptions
{
    private int _maxDepth = 64;

    /// <summary>Gets or sets the maximum UTF-8 document size in bytes.</summary>
    public long MaxDocumentBytes { get; set; } = 2L * 1024 * 1024 * 1024;

    /// <summary>Gets or sets the maximum element nesting depth (1..1024). Defaults to 64.</summary>
    public int MaxDepth
    {
        get => _maxDepth;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 1024);
            _maxDepth = value;
        }
    }

    /// <summary>Gets or sets the maximum attributes permitted per start tag.</summary>
    public int MaxAttributes { get; set; } = 128;

    /// <summary>Gets or sets the maximum UTF-8 XML name length in bytes.</summary>
    public int MaxNameLength { get; set; } = 4096;

    /// <summary>Gets or sets the maximum accumulated leaf text buffer length in bytes.</summary>
    public int MaxTextBytes { get; set; } = 65_536;

    /// <summary>Gets or sets the maximum retained diagnostic entries before truncation.</summary>
    public int MaxDiagnostics { get; set; } = 256;

    /// <summary>Gets or sets the sliding stream read buffer size in bytes.</summary>
    public int BufferSize { get; set; } = 65_536;

    /// <summary>Gets or sets the maximum number of entries permitted in an IRS MeF ZIP submission.</summary>
    public int MaxZipEntries { get; set; } = 256;

    /// <summary>Gets or sets the maximum uncompressed byte length per IRS MeF ZIP entry.</summary>
    public long MaxZipEntryBytes { get; set; } = 64L * 1024 * 1024;

    /// <summary>Gets or sets the maximum total uncompressed byte length across an IRS MeF ZIP submission.</summary>
    public long MaxZipTotalBytes { get; set; } = 256L * 1024 * 1024;

    /// <summary>Gets or sets the maximum decompression ratio permitted for IRS MeF ZIP entries.</summary>
    public double MaxZipCompressionRatio { get; set; } = 100.0;

    /// <summary>Gets or sets a cancellation token checked during streaming validation.</summary>
    public CancellationToken CancellationToken { get; set; }

    internal void Validate()
    {
        if (MaxDocumentBytes <= 0) throw new InvalidOperationException("MaxDocumentBytes must be positive.");
        if (MaxDepth is <= 0 or > 1024) throw new InvalidOperationException("MaxDepth must be between 1 and 1024.");
        if (MaxAttributes <= 0) throw new InvalidOperationException("MaxAttributes must be positive.");
        if (MaxNameLength <= 0) throw new InvalidOperationException("MaxNameLength must be positive.");
        if (MaxTextBytes <= 0) throw new InvalidOperationException("MaxTextBytes must be positive.");
        if (MaxDiagnostics <= 0) throw new InvalidOperationException("MaxDiagnostics must be positive.");
        if (BufferSize < 4096) throw new InvalidOperationException("BufferSize must be at least 4096 bytes.");
        if (MaxZipEntries <= 0) throw new InvalidOperationException("MaxZipEntries must be positive.");
        if (MaxZipEntryBytes <= 0) throw new InvalidOperationException("MaxZipEntryBytes must be positive.");
        if (MaxZipTotalBytes <= 0) throw new InvalidOperationException("MaxZipTotalBytes must be positive.");
        if (MaxZipCompressionRatio <= 0) throw new InvalidOperationException("MaxZipCompressionRatio must be positive.");
    }
}

/// <summary>Result produced by a streaming tax-filing validator.</summary>
public sealed class TaxFilingValidationResult
{
    /// <summary>Initializes a new <see cref="TaxFilingValidationResult"/>.</summary>
    public TaxFilingValidationResult(
        TaxFilingFormat format,
        string? schemaVersion,
        IReadOnlyList<TaxFilingDiagnostic> diagnostics,
        long bytesProcessed,
        long elementsProcessed,
        long recordCount,
        int maxDepthObserved,
        bool truncated = false,
        decimal? controlTotal = null,
        decimal? debitTotal = null,
        decimal? creditTotal = null,
        string? submissionId = null,
        int zipEntryCount = 0)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        Format = format;
        SchemaVersion = schemaVersion;
        Diagnostics = diagnostics;
        BytesProcessed = bytesProcessed;
        ElementsProcessed = elementsProcessed;
        RecordCount = recordCount;
        MaxDepthObserved = maxDepthObserved;
        Truncated = truncated;
        ControlTotal = controlTotal;
        DebitTotal = debitTotal;
        CreditTotal = creditTotal;
        SubmissionId = submissionId;
        ZipEntryCount = zipEntryCount;

        bool valid = !truncated;
        if (valid)
        {
            for (int i = 0; i < diagnostics.Count; i++)
            {
                if (diagnostics[i].Severity == TaxDiagnosticSeverity.Error)
                {
                    valid = false;
                    break;
                }
            }
        }

        IsValid = valid;
    }

    /// <summary>Gets the tax-filing format.</summary>
    public TaxFilingFormat Format { get; }

    /// <summary>Gets the observed schema/file version attribute or element value, if any.</summary>
    public string? SchemaVersion { get; }

    /// <summary>Gets a value indicating whether validation completed with zero errors and no truncation.</summary>
    public bool IsValid { get; }

    /// <summary>Gets the structured diagnostics collected during streaming.</summary>
    public IReadOnlyList<TaxFilingDiagnostic> Diagnostics { get; }

    /// <summary>Gets the total UTF-8 bytes consumed.</summary>
    public long BytesProcessed { get; }

    /// <summary>Gets the total XML elements scanned.</summary>
    public long ElementsProcessed { get; }

    /// <summary>Gets the count of primary records observed (accounts, reports, transactions, or manifest submissions).</summary>
    public long RecordCount { get; }

    /// <summary>Gets the maximum element nesting depth observed.</summary>
    public int MaxDepthObserved { get; }

    /// <summary>Gets a value indicating whether diagnostics exceeded <see cref="TaxFilingValidationOptions.MaxDiagnostics"/>.</summary>
    public bool Truncated { get; }

    /// <summary>Gets the accumulated exact decimal control total (for example CRS/FATCA account balances).</summary>
    public decimal? ControlTotal { get; }

    /// <summary>Gets the accumulated exact decimal debit total (SAF-T 2.0).</summary>
    public decimal? DebitTotal { get; }

    /// <summary>Gets the accumulated exact decimal credit total (SAF-T 2.0).</summary>
    public decimal? CreditTotal { get; }

    /// <summary>Gets the observed IRS MeF submission identifier, if present.</summary>
    public string? SubmissionId { get; }

    /// <summary>Gets the number of entries inspected inside an IRS MeF ZIP submission.</summary>
    public int ZipEntryCount { get; }
}
