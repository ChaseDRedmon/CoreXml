namespace System.Text.Xml.CodeLists;

/// <summary>Categorizes failures produced by <see cref="GenericodeReader"/>, <see cref="CvaCompiler"/>, and <see cref="CvaValidator"/>.</summary>
public enum CodeListsFailureKind
{
    /// <summary>No specific failure kind.</summary>
    None = 0,

    /// <summary>Malformed XML or invalid genericode/CVA syntax.</summary>
    SyntaxError = 1,

    /// <summary>A DTD declaration or entity expansion attempt was rejected.</summary>
    DtdProhibited = 2,

    /// <summary>A configured byte, depth, row, column, context, or diagnostic limit was exceeded.</summary>
    LimitExceeded = 3,

    /// <summary>The document structure or required attribute violated genericode or CVA rules.</summary>
    InvalidDocument = 4,

    /// <summary>CVA compilation failed (for example, missing value list, invalid XPath, or cyclic include).</summary>
    CompilationError = 5,

    /// <summary>An unsupported feature such as an XSLT query binding was requested.</summary>
    UnsupportedFeature = 6,
}

/// <summary>Exception thrown when parsing or compiling genericode or CVA documents fails.</summary>
public sealed class CodeListsException : InvalidOperationException
{
    /// <summary>Initializes a new instance of <see cref="CodeListsException"/>.</summary>
    public CodeListsException(
        string message,
        CodeListsFailureKind failureKind = CodeListsFailureKind.None,
        Exception? innerException = null)
        : base(message, innerException)
    {
        FailureKind = failureKind;
    }

    /// <summary>Gets the failure category.</summary>
    public CodeListsFailureKind FailureKind { get; }
}

/// <summary>Resource limits and diagnostic options for reading OASIS genericode 1.0 (<c>.gc</c>) documents.</summary>
public sealed class CodeListOptions
{
    /// <summary>Gets or sets the maximum permitted UTF-8 document byte size (default 64 MiB).</summary>
    public long MaxBytes { get; set; } = 64L * 1024 * 1024;

    /// <summary>Gets or sets the maximum permitted XML nesting depth (default 64).</summary>
    public int MaxDepth { get; set; } = 64;

    /// <summary>Gets or sets the maximum permitted column definitions (default 256).</summary>
    public int MaxColumns { get; set; } = 256;

    /// <summary>Gets or sets the maximum permitted rows (default 500,000).</summary>
    public int MaxRows { get; set; } = 500_000;

    /// <summary>Gets or sets the maximum permitted values per row (default 256).</summary>
    public int MaxValuesPerRow { get; set; } = 256;

    /// <summary>Gets or sets the maximum permitted string length per cell or identifier in characters (default 16,384).</summary>
    public int MaxStringLength { get; set; } = 16_384;

    /// <summary>Gets or sets whether to omit raw input values from exception diagnostics.</summary>
    public bool PrivacySafeDiagnostics { get; set; }

    internal CodeListOptions ValidateAndClone()
    {
        if (MaxBytes <= 0 || MaxDepth <= 0 || MaxColumns <= 0 || MaxRows <= 0 || MaxValuesPerRow <= 0 || MaxStringLength <= 0)
            throw new CodeListsException("CodeListOptions limits must all be positive.", CodeListsFailureKind.InvalidDocument);

        return new CodeListOptions
        {
            MaxBytes = MaxBytes,
            MaxDepth = MaxDepth,
            MaxColumns = MaxColumns,
            MaxRows = MaxRows,
            MaxValuesPerRow = MaxValuesPerRow,
            MaxStringLength = MaxStringLength,
            PrivacySafeDiagnostics = PrivacySafeDiagnostics,
        };
    }
}
