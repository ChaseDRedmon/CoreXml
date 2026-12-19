namespace System.Text.Xml.Svg.Sanitizer;

/// <summary>
/// Categorizes a fail-closed <see cref="SvgSanitizationException"/> reported by <see cref="SvgSanitizer"/>.
/// </summary>
public enum SvgSanitizationFailureKind
{
    /// <summary>An unspecified sanitization failure.</summary>
    Unspecified = 0,

    /// <summary>A Document Type Definition (<c>&lt;!DOCTYPE&gt;</c>) declaration was encountered.</summary>
    DtdProhibited = 1,

    /// <summary>The input was not well-formed XML 1.0.</summary>
    MalformedXml = 2,

    /// <summary>The input contained invalid UTF-8, an unsupported BOM, or a non-UTF-8 encoding declaration.</summary>
    InvalidEncoding = 3,

    /// <summary>The document root element was not an SVG <c>svg</c> element.</summary>
    NonSvgRoot = 4,

    /// <summary>An input byte, depth, attribute, name-length, or output byte quota was exceeded.</summary>
    QuotaExceeded = 5,

    /// <summary>The <c>&lt;use&gt;</c> reference graph exceeded <see cref="SvgSanitizerOptions.MaxUseDepth"/> or <see cref="SvgSanitizerOptions.MaxExpandedUseInstances"/>.</summary>
    UseExpansionLimitExceeded = 6,

    /// <summary>A cycle was detected in the <c>&lt;use&gt;</c> reference graph.</summary>
    UseCycleDetected = 7,

    /// <summary>Duplicate element <c>id</c> values were encountered in the document.</summary>
    DuplicateId = 8,
}

/// <summary>
/// Exception thrown when <see cref="SvgSanitizer"/> rejects an SVG document fail-closed.
/// </summary>
public sealed class SvgSanitizationException : Exception
{
    /// <summary>
    /// Initializes a new instance of <see cref="SvgSanitizationException"/> with the specified failure category and message.
    /// </summary>
    /// <param name="failureKind">The machine-readable failure category.</param>
    /// <param name="message">A description of the sanitization failure.</param>
    /// <param name="innerException">The optional underlying exception.</param>
    public SvgSanitizationException(SvgSanitizationFailureKind failureKind, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        FailureKind = failureKind;
    }

    /// <summary>Gets the machine-readable category of this sanitization failure.</summary>
    public SvgSanitizationFailureKind FailureKind { get; }
}
