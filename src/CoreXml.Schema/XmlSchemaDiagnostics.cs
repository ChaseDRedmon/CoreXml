using System.Globalization;
using System.Text;

namespace CoreXml.Schema;

/// <summary>Severity of an XSD 1.0 schema validation diagnostic.</summary>
public enum XmlSchemaSeverity
{
    /// <summary>Schema validation error causing the document to be invalid.</summary>
    Error = 0,

    /// <summary>Non-fatal schema validation warning.</summary>
    Warning = 1,
}

/// <summary>Machine-readable error code for XSD 1.0 schema compilation and validation diagnostics.</summary>
public enum XmlSchemaErrorCode
{
    /// <summary>Unspecified schema error.</summary>
    None = 0,

    /// <summary>Schema compilation failed (invalid XSD syntax, unresolved reference, UPA violation, or cycle).</summary>
    SchemaCompileError = 1,

    /// <summary>The XML document is not well-formed.</summary>
    XmlSyntaxError = 2,

    /// <summary>No global element declaration matched the document root element.</summary>
    UnknownRootElement = 3,

    /// <summary>An unexpected child element was encountered in the current content model.</summary>
    UnexpectedElement = 4,

    /// <summary>One or more required child elements were missing before the parent element closed.</summary>
    MissingRequiredElement = 5,

    /// <summary>A child element exceeded its declared <c>maxOccurs</c> bound.</summary>
    TooManyElements = 6,

    /// <summary>A required attribute was missing.</summary>
    MissingRequiredAttribute = 7,

    /// <summary>An attribute declared <c>use="prohibited"</c> was present.</summary>
    ProhibitedAttribute = 8,

    /// <summary>An undeclared attribute was not permitted by any attribute wildcard.</summary>
    UnexpectedAttribute = 9,

    /// <summary>An attribute value failed lexical or datatype validation.</summary>
    InvalidAttributeValue = 10,

    /// <summary>Element text content failed lexical or datatype validation.</summary>
    InvalidSimpleValue = 11,

    /// <summary>A simple-type value violated a constraining facet (range, length, digits, or whitespace).</summary>
    FacetViolation = 12,

    /// <summary>A simple-type value did not match a required <c>xs:pattern</c> facet.</summary>
    PatternMismatch = 13,

    /// <summary>A simple-type value was not in the allowed <c>xs:enumeration</c> value space.</summary>
    EnumerationMismatch = 14,

    /// <summary>An element or attribute value did not match its <see langword="fixed"/> constraint.</summary>
    FixedValueMismatch = 15,

    /// <summary>An <c>xsi:nil</c> attribute was disallowed or a nilled element had non-empty content.</summary>
    NilViolation = 16,

    /// <summary>An <c>xsi:type</c> attribute referenced an unknown, blocked, or non-derived type.</summary>
    InvalidXsiType = 17,

    /// <summary>An abstract element or abstract type was instantiated directly.</summary>
    AbstractTypeOrElement = 18,

    /// <summary>Non-whitespace text content appeared inside an element-only or empty complex type.</summary>
    ContentNotAllowed = 19,

    /// <summary>An <c>xs:key</c> constraint had a missing/nilled field or duplicate key tuple.</summary>
    KeyConstraintViolation = 20,

    /// <summary>An <c>xs:unique</c> constraint encountered duplicate field tuples.</summary>
    UniqueConstraintViolation = 21,

    /// <summary>An <c>xs:keyref</c> tuple did not match any key or unique tuple in scope.</summary>
    KeyRefConstraintViolation = 22,

    /// <summary>Duplicate <c>xs:ID</c> value encountered within the document.</summary>
    DuplicateId = 23,

    /// <summary>An <c>xs:IDREF</c> or <c>xs:IDREFS</c> token did not match any <c>xs:ID</c> in the document.</summary>
    UnresolvedIdRef = 24,

    /// <summary>A configured compilation or validation quota limit was exceeded.</summary>
    LimitExceeded = 25,
}

/// <summary>Structured diagnostic emitted during streaming XSD 1.0 validation.</summary>
public sealed class XmlSchemaValidationDiagnostic
{
    /// <summary>Initializes a new <see cref="XmlSchemaValidationDiagnostic"/>.</summary>
    public XmlSchemaValidationDiagnostic(
        XmlSchemaSeverity severity,
        XmlSchemaErrorCode errorCode,
        string message,
        int line,
        int column,
        long byteOffset,
        string path,
        string schemaRule)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(schemaRule);
        Severity = severity;
        ErrorCode = errorCode;
        Message = message;
        Line = line;
        Column = column;
        ByteOffset = byteOffset;
        Path = path;
        SchemaRule = schemaRule;
    }

    /// <summary>Gets the diagnostic severity.</summary>
    public XmlSchemaSeverity Severity { get; }

    /// <summary>Gets the machine-readable schema error code.</summary>
    public XmlSchemaErrorCode ErrorCode { get; }

    /// <summary>Gets the human-readable diagnostic message.</summary>
    public string Message { get; }

    /// <summary>Gets the 1-based line number in the input XML, or <c>0</c> if line tracking was disabled.</summary>
    public int Line { get; }

    /// <summary>Gets the 1-based column number (UTF-8 byte offset within the line), or <c>0</c> if line tracking was disabled.</summary>
    public int Column { get; }

    /// <summary>Gets the 0-based UTF-8 byte offset where the diagnostic was detected.</summary>
    public long ByteOffset { get; }

    /// <summary>Gets the XPath-like element/attribute location (for example <c>/Envelope[1]/Body[1]/@id</c>).</summary>
    public string Path { get; }

    /// <summary>Gets the XSD rule or constraint identifier violated.</summary>
    public string SchemaRule { get; }

    /// <inheritdoc/>
    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"[{Severity} {ErrorCode}] ({Line}:{Column}) {Path}: {Message}");
}

/// <summary>Result of validating an XML instance against an <see cref="XmlCompiledSchema"/>.</summary>
public sealed class XmlSchemaValidationResult
{
    /// <summary>Gets a shared singleton representing a valid document with zero diagnostics.</summary>
    public static XmlSchemaValidationResult Valid { get; } = new([], truncated: false);

    /// <summary>Initializes a new <see cref="XmlSchemaValidationResult"/>.</summary>
    public XmlSchemaValidationResult(IReadOnlyList<XmlSchemaValidationDiagnostic> diagnostics, bool truncated = false)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        Diagnostics = diagnostics;
        Truncated = truncated;
        bool valid = !truncated;
        if (valid)
        {
            for (int i = 0; i < diagnostics.Count; i++)
            {
                if (diagnostics[i].Severity == XmlSchemaSeverity.Error)
                {
                    valid = false;
                    break;
                }
            }
        }
        IsValid = valid;
    }

    /// <summary>Gets a value indicating whether validation succeeded with zero errors.</summary>
    public bool IsValid { get; }

    /// <summary>Gets the ordered diagnostics emitted during validation.</summary>
    public IReadOnlyList<XmlSchemaValidationDiagnostic> Diagnostics { get; }

    /// <summary>Gets a value indicating whether diagnostic collection stopped early due to <see cref="XmlSchemaValidationOptions.MaxDiagnostics"/>.</summary>
    public bool Truncated { get; }
}

/// <summary>Exception thrown when an XSD 1.0 schema cannot be compiled or exceeds compilation limits.</summary>
public sealed class XmlSchemaException : Exception
{
    /// <summary>Initializes a new <see cref="XmlSchemaException"/>.</summary>
    public XmlSchemaException(string message, XmlSchemaErrorCode errorCode = XmlSchemaErrorCode.SchemaCompileError, string? schemaUri = null, int line = 0, int column = 0, Exception? innerException = null)
        : base(message, innerException)
    {
        ErrorCode = errorCode;
        SchemaUri = schemaUri;
        Line = line;
        Column = column;
    }

    /// <summary>Gets the schema error code.</summary>
    public XmlSchemaErrorCode ErrorCode { get; }

    /// <summary>Gets the target namespace or location of the failing schema document, if known.</summary>
    public string? SchemaUri { get; }

    /// <summary>Gets the 1-based line number where compilation failed, or <c>0</c> if unavailable.</summary>
    public int Line { get; }

    /// <summary>Gets the 1-based column number where compilation failed, or <c>0</c> if unavailable.</summary>
    public int Column { get; }
}

/// <summary>
/// Explicit caller-supplied schema catalog for resolving <c>xs:import</c> and <c>xs:include</c> references.
/// No automatic file system or network resolution is performed unless explicitly supplied by the caller.
/// </summary>
public interface IXmlSchemaResolver
{
    /// <summary>
    /// Resolves an imported or included XSD document by <paramref name="targetNamespace"/> and/or <paramref name="schemaLocation"/>,
    /// returning UTF-8 XML bytes or <see langword="null"/> if not found.
    /// </summary>
    ReadOnlyMemory<byte>? ResolveSchema(string? targetNamespace, string? schemaLocation);
}

/// <summary>In-memory dictionary-backed <see cref="IXmlSchemaResolver"/> with zero file system or network access.</summary>
public sealed class DictionaryXmlSchemaResolver : IXmlSchemaResolver
{
    private readonly Dictionary<string, ReadOnlyMemory<byte>> _byLocation = [with(StringComparer.Ordinal)];
    private readonly Dictionary<string, ReadOnlyMemory<byte>> _byNamespace = [with(StringComparer.Ordinal)];

    /// <summary>Registers a schema document by <paramref name="schemaLocation"/> and/or <paramref name="targetNamespace"/>.</summary>
    public DictionaryXmlSchemaResolver Add(string? schemaLocation, ReadOnlyMemory<byte> utf8Schema, string? targetNamespace = null)
    {
        if (string.IsNullOrEmpty(schemaLocation) && string.IsNullOrEmpty(targetNamespace))
            throw new ArgumentException("At least one of schemaLocation or targetNamespace must be non-empty.", nameof(schemaLocation));
        if (!string.IsNullOrEmpty(schemaLocation))
            _byLocation[schemaLocation] = utf8Schema;
        if (!string.IsNullOrEmpty(targetNamespace))
            _byNamespace[targetNamespace] = utf8Schema;
        return this;
    }

    /// <summary>Registers a schema document string by <paramref name="schemaLocation"/> and/or <paramref name="targetNamespace"/>.</summary>
    public DictionaryXmlSchemaResolver Add(string? schemaLocation, string xsdXml, string? targetNamespace = null)
    {
        ArgumentNullException.ThrowIfNull(xsdXml);
        if (xsdXml.Length > 0 && xsdXml[0] == '\uFEFF')
        {
            throw new XmlSchemaException(
                "Malformed XSD schema XML: Leading U+FEFF (BOM) is not permitted in a string XML input.",
                XmlSchemaErrorCode.XmlSyntaxError,
                schemaLocation);
        }
        byte[] utf8;
        try
        {
            utf8 = XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf8).GetBytes(xsdXml);
        }
        catch (EncoderFallbackException ex)
        {
            throw new XmlSchemaException(
                "Malformed XSD schema XML: invalid UTF-16 characters.",
                XmlSchemaErrorCode.XmlSyntaxError,
                schemaLocation,
                innerException: ex);
        }

        return Add(schemaLocation, utf8, targetNamespace);
    }

    /// <inheritdoc/>
    public ReadOnlyMemory<byte>? ResolveSchema(string? targetNamespace, string? schemaLocation)
    {
        if (!string.IsNullOrEmpty(schemaLocation) && _byLocation.TryGetValue(schemaLocation, out ReadOnlyMemory<byte> byLoc))
            return byLoc;
        if (!string.IsNullOrEmpty(targetNamespace) && _byNamespace.TryGetValue(targetNamespace, out ReadOnlyMemory<byte> byNs))
            return byNs;
        return null;
    }
}

/// <summary>Options controlling secure-by-default XSD 1.0 schema compilation and DoS bounds.</summary>
public sealed class XmlSchemaCompilationOptions
{
    /// <summary>Gets or sets the optional explicit resolver for <c>xs:import</c> / <c>xs:include</c>. Defaults to <see langword="null"/> (zero network or file I/O).</summary>
    public IXmlSchemaResolver? Resolver { get; set; }

    /// <summary>Gets or sets the maximum number of schema documents loaded during compilation. Default: <c>128</c>.</summary>
    public int MaxSchemaDocuments { get; set; } = 128;

    /// <summary>Gets or sets the maximum total UTF-8 bytes across all compiled schema documents. Default: <c>16 MiB</c>.</summary>
    public long MaxSchemaBytes { get; set; } = 16L * 1024 * 1024;

    /// <summary>Gets or sets the maximum nesting depth of <c>xs:include</c> / <c>xs:import</c> chains. Default: <c>16</c>.</summary>
    public int MaxIncludeDepth { get; set; } = 16;

    /// <summary>Gets or sets the maximum number of compiled types/elements/groups. Default: <c>16,384</c>.</summary>
    public int MaxComponents { get; set; } = 16_384;

    /// <summary>Gets or sets the maximum logical recursion depth permitted during schema type, group, and particle compilation. Default: <c>128</c>.</summary>
    public int MaxCompilationDepth { get; set; } = 128;

    /// <summary>Gets or sets the maximum number of compiled content-model particles. Default: <c>65,536</c>.</summary>
    public int MaxParticles { get; set; } = 65_536;

    /// <summary>Gets or sets the maximum length of any <c>xs:pattern</c> regular expression. Default: <c>4,096</c>.</summary>
    public int MaxPatternLength { get; set; } = 4_096;

    /// <summary>Gets or sets the per-match timeout for <c>xs:pattern</c> regular expressions. Default: <c>250 ms</c>.</summary>
    public TimeSpan RegexMatchTimeout { get; set; } = TimeSpan.FromMilliseconds(250);

    /// <summary>Gets or sets whether to enforce XSD 1.0 Unique Particle Attribution (UPA) at compile time. Default: <see langword="true"/>.</summary>
    public bool EnforceUniqueParticleAttribution { get; set; } = true;

    internal XmlSchemaCompilationOptions ValidateAndClone()
    {
        if (MaxSchemaDocuments < 1) throw new InvalidOperationException("MaxSchemaDocuments must be at least 1.");
        if (MaxSchemaBytes < 1) throw new InvalidOperationException("MaxSchemaBytes must be at least 1.");
        if (MaxIncludeDepth is < 0 or > 1024) throw new InvalidOperationException("MaxIncludeDepth must be between 0 and 1024.");
        if (MaxComponents < 1) throw new InvalidOperationException("MaxComponents must be at least 1.");
        if (MaxCompilationDepth is < 1 or > 1024) throw new InvalidOperationException("MaxCompilationDepth must be between 1 and 1024.");
        if (MaxParticles < 1) throw new InvalidOperationException("MaxParticles must be at least 1.");
        if (MaxPatternLength < 1) throw new InvalidOperationException("MaxPatternLength must be at least 1.");
        if (RegexMatchTimeout <= TimeSpan.Zero || RegexMatchTimeout > XmlSchemaRegex.MaxMatchTimeout)
            throw new InvalidOperationException("RegexMatchTimeout must be greater than TimeSpan.Zero and less than or equal to 10 seconds.");

        return new XmlSchemaCompilationOptions
        {
            Resolver = Resolver,
            MaxSchemaDocuments = MaxSchemaDocuments,
            MaxSchemaBytes = MaxSchemaBytes,
            MaxIncludeDepth = MaxIncludeDepth,
            MaxComponents = MaxComponents,
            MaxCompilationDepth = MaxCompilationDepth,
            MaxParticles = MaxParticles,
            MaxPatternLength = MaxPatternLength,
            RegexMatchTimeout = RegexMatchTimeout,
            EnforceUniqueParticleAttribution = EnforceUniqueParticleAttribution,
        };
    }
}

/// <summary>Options controlling streaming XSD 1.0 instance validation bounds and diagnostics.</summary>
public sealed class XmlSchemaValidationOptions
{
    /// <summary>Gets or sets the maximum number of diagnostics collected before stopping early. Default: <c>64</c>.</summary>
    public int MaxDiagnostics { get; set; } = 64;

    /// <summary>Gets or sets the maximum XML element nesting depth permitted during validation. Default: <c>128</c>.</summary>
    public int MaxDepth { get; set; } = 128;

    /// <summary>Gets or sets the maximum UTF-8 document byte length permitted during validation. Default: <c>64 MiB</c>.</summary>
    public long MaxDocumentBytes { get; set; } = 64L * 1024 * 1024;

    /// <summary>Gets or sets the maximum number of tracked identity constraint key/ID tuples across the document. Default: <c>65,536</c>.</summary>
    public int MaxIdentityKeyCount { get; set; } = 65_536;

    /// <summary>Gets or sets the maximum character length buffered for any single simple-content element value. Default: <c>1,048,576</c>.</summary>
    public int MaxElementTextChars { get; set; } = 1_048_576;

    /// <summary>Gets or sets the maximum character length permitted for any single attribute value. Default: <c>1,048,576</c>.</summary>
    public int MaxAttributeValueChars { get; set; } = 1_048_576;

    /// <summary>Gets or sets whether to enforce <c>xs:ID</c>/<c>xs:IDREF</c>/<c>xs:IDREFS</c> uniqueness and referential integrity. Default: <see langword="true"/>.</summary>
    public bool ValidateIdConstraints { get; set; } = true;

    /// <summary>Gets or sets whether to compute 1-based line and column positions for emitted diagnostics. Default: <see langword="true"/>.</summary>
    public bool CollectLineInfo { get; set; } = true;

    /// <summary>Gets or sets the underlying <see cref="Utf8XmlReaderOptions"/> used when scanning UTF-8 XML input.</summary>
    public Utf8XmlReaderOptions ReaderOptions { get; set; } = new()
    {
        MaxDepth = 128,
    };

    internal XmlSchemaValidationOptions ValidateAndClone()
    {
        if (MaxDiagnostics < 1) throw new InvalidOperationException("MaxDiagnostics must be at least 1.");
        if (MaxDepth is < 1 or > 1024) throw new InvalidOperationException("MaxDepth must be between 1 and 1024.");
        if (MaxDocumentBytes < 1) throw new InvalidOperationException("MaxDocumentBytes must be at least 1.");
        if (MaxIdentityKeyCount < 1) throw new InvalidOperationException("MaxIdentityKeyCount must be at least 1.");
        if (MaxElementTextChars < 1) throw new InvalidOperationException("MaxElementTextChars must be at least 1.");
        if (MaxAttributeValueChars < 1) throw new InvalidOperationException("MaxAttributeValueChars must be at least 1.");

        return new XmlSchemaValidationOptions
        {
            MaxDiagnostics = MaxDiagnostics,
            MaxDepth = MaxDepth,
            MaxDocumentBytes = MaxDocumentBytes,
            MaxIdentityKeyCount = MaxIdentityKeyCount,
            MaxElementTextChars = MaxElementTextChars,
            MaxAttributeValueChars = MaxAttributeValueChars,
            ValidateIdConstraints = ValidateIdConstraints,
            CollectLineInfo = CollectLineInfo,
            ReaderOptions = ReaderOptions,
        };
    }
}
