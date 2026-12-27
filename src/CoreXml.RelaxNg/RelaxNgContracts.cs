using System.Globalization;
using System.IO.Pipelines;
using System.Text;
using CoreXml.RelaxNg.Internal;

namespace CoreXml.RelaxNg;

/// <summary>Selects the RELAX NG schema syntax parsed during compilation.</summary>
public enum RelaxNgSyntax
{
    /// <summary>Automatically detects XML (<c>.rng</c>) vs Compact (<c>.rnc</c>) syntax from leading non-whitespace content.</summary>
    Auto = 0,

    /// <summary>ISO/IEC 19757-2 RELAX NG XML syntax (<c>.rng</c>).</summary>
    Xml = 1,

    /// <summary>ISO/IEC 19757-2 Annex C RELAX NG Compact syntax (<c>.rnc</c>).</summary>
    Compact = 2,
}

/// <summary>Severity of a RELAX NG compilation or validation diagnostic.</summary>
public enum RelaxNgSeverity
{
    /// <summary>Error causing validation to fail.</summary>
    Error = 0,

    /// <summary>Advisory warning (for example compile-time ambiguity).</summary>
    Warning = 1,
}

/// <summary>Machine-readable diagnostic code for RELAX NG compilation and validation.</summary>
public enum RelaxNgErrorCode
{
    /// <summary>Unspecified error.</summary>
    None = 0,

    /// <summary>General schema compilation error.</summary>
    SchemaCompileError = 1,

    /// <summary>Malformed XML syntax in schema or instance document.</summary>
    XmlSyntaxError = 2,

    /// <summary>Malformed RELAX NG compact syntax.</summary>
    CompactSyntaxError = 3,

    /// <summary>External <c>include</c>, <c>externalRef</c>, or NVDL schema could not be resolved (fail-closed).</summary>
    UnresolvedResource = 4,

    /// <summary>Cyclic <c>include</c> or <c>externalRef</c> dependency detected.</summary>
    CyclicReference = 5,

    /// <summary>Violation of ISO/IEC 19757-2 §7 grammar restrictions (such as unguarded recursion).</summary>
    InvalidGrammarRestriction = 6,

    /// <summary>Advisory warning indicating overlapping element name classes in a content model.</summary>
    AmbiguousGrammar = 7,

    /// <summary>An element was not allowed at the current position.</summary>
    UnexpectedElement = 8,

    /// <summary>One or more required elements were missing before closing or end of document.</summary>
    MissingRequiredElement = 9,

    /// <summary>An attribute was not permitted on the current element.</summary>
    UnexpectedAttribute = 10,

    /// <summary>One or more required attributes were missing from a start tag.</summary>
    MissingRequiredAttribute = 11,

    /// <summary>Element text content failed lexical or datatype validation.</summary>
    InvalidTextContent = 12,

    /// <summary>Attribute value failed lexical or datatype validation.</summary>
    InvalidAttributeValue = 13,

    /// <summary>Value failed datatype validation.</summary>
    InvalidDatatypeValue = 14,

    /// <summary>Non-whitespace text content appeared where only element or empty content is allowed.</summary>
    ContentNotAllowed = 15,

    /// <summary>A configured compilation or validation quota limit was exceeded.</summary>
    LimitExceeded = 16,

    /// <summary>Validation was cancelled via <see cref="CancellationToken"/>.</summary>
    Cancelled = 17,
}

/// <summary>
/// Explicit caller-supplied resolver for RELAX NG <c>include</c>, <c>externalRef</c>, and NVDL <c>schema</c> references.
/// No ambient filesystem or network I/O is performed unless explicitly supplied by the caller.
/// </summary>
public interface IRelaxNgResourceResolver
{
    /// <summary>
    /// Resolves an external resource by <paramref name="href"/> and optional <paramref name="baseUri"/>,
    /// returning UTF-8 content bytes or <see langword="null"/> if absent.
    /// </summary>
    ReadOnlyMemory<byte>? ResolveResource(string href, string? baseUri);
}

/// <summary>In-memory dictionary-backed <see cref="IRelaxNgResourceResolver"/> with zero filesystem or network I/O.</summary>
public sealed class DictionaryRelaxNgResourceResolver : IRelaxNgResourceResolver
{
    private readonly Dictionary<string, ReadOnlyMemory<byte>> _entries = [with(StringComparer.Ordinal)];

    /// <summary>Registers a resource as UTF-8 bytes under the exact <paramref name="href"/> key.</summary>
    public DictionaryRelaxNgResourceResolver Add(string href, ReadOnlyMemory<byte> utf8Content)
    {
        ArgumentException.ThrowIfNullOrEmpty(href);
        _entries[href] = utf8Content;
        return this;
    }

    /// <summary>Registers a resource string encoded as UTF-8 under the exact <paramref name="href"/> key.</summary>
    public DictionaryRelaxNgResourceResolver Add(string href, string content)
    {
        ArgumentException.ThrowIfNullOrEmpty(href);
        ArgumentNullException.ThrowIfNull(content);
        if (content.Length > 0 && content[0] == '\uFEFF')
        {
            throw new RelaxNgException(
                $"Leading U+FEFF (BOM) is not permitted in RELAX NG string resource '{href}'.",
                RelaxNgErrorCode.XmlSyntaxError,
                href);
        }
        try
        {
            _entries[href] = XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf8).GetBytes(content);
        }
        catch (EncoderFallbackException ex)
        {
            throw new RelaxNgException(
                $"Invalid UTF-16 surrogate in RELAX NG resource '{href}': {ex.Message}",
                RelaxNgErrorCode.XmlSyntaxError,
                href,
                innerException: ex);
        }

        return this;
    }

    /// <inheritdoc/>
    public ReadOnlyMemory<byte>? ResolveResource(string href, string? baseUri)
    {
        if (_entries.TryGetValue(href, out ReadOnlyMemory<byte> exact))
            return exact;
        if (!string.IsNullOrEmpty(baseUri))
        {
            string resolved = RelaxNgXmlTextHelpers.ResolveEffectiveUri(href, baseUri);
            if (_entries.TryGetValue(resolved, out ReadOnlyMemory<byte> combined))
                return combined;
        }
        return null;
    }
}

/// <summary>Structured diagnostic emitted during RELAX NG compilation or validation.</summary>
public sealed class RelaxNgDiagnostic
{
    /// <summary>Initializes a new <see cref="RelaxNgDiagnostic"/>.</summary>
    public RelaxNgDiagnostic(
        RelaxNgSeverity severity,
        RelaxNgErrorCode errorCode,
        string message,
        int line,
        int column,
        long byteOffset,
        string path,
        string rule)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(rule);
        Severity = severity;
        ErrorCode = errorCode;
        Message = message;
        Line = line;
        Column = column;
        ByteOffset = byteOffset;
        Path = path;
        Rule = rule;
    }

    /// <summary>Gets the diagnostic severity.</summary>
    public RelaxNgSeverity Severity { get; }

    /// <summary>Gets the machine-readable error code.</summary>
    public RelaxNgErrorCode ErrorCode { get; }

    /// <summary>Gets the human-readable diagnostic message.</summary>
    public string Message { get; }

    /// <summary>Gets the 1-based line number, or <c>0</c> if unavailable.</summary>
    public int Line { get; }

    /// <summary>Gets the 1-based column number, or <c>0</c> if unavailable.</summary>
    public int Column { get; }

    /// <summary>Gets the 0-based UTF-8 byte offset where the diagnostic occurred.</summary>
    public long ByteOffset { get; }

    /// <summary>Gets the element/attribute path where the diagnostic occurred.</summary>
    public string Path { get; }

    /// <summary>Gets the rule identifier associated with the diagnostic.</summary>
    public string Rule { get; }

    /// <inheritdoc/>
    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"[{Severity} {ErrorCode}] ({Line}:{Column}) {Path}: {Message}");
}

/// <summary>Exception thrown when a RELAX NG or NVDL schema fails to compile or exceeds compilation limits.</summary>
public sealed class RelaxNgException : Exception
{
    /// <summary>Initializes a new <see cref="RelaxNgException"/>.</summary>
    public RelaxNgException(
        string message,
        RelaxNgErrorCode errorCode = RelaxNgErrorCode.SchemaCompileError,
        string? schemaUri = null,
        int line = 0,
        int column = 0,
        Exception? innerException = null)
        : base(message, innerException)
    {
        ErrorCode = errorCode;
        SchemaUri = schemaUri;
        Line = line;
        Column = column;
    }

    /// <summary>Gets the machine-readable error code.</summary>
    public RelaxNgErrorCode ErrorCode { get; }

    /// <summary>Gets the schema URI or identifier where compilation failed, if known.</summary>
    public string? SchemaUri { get; }

    /// <summary>Gets the 1-based line number where compilation failed, or <c>0</c> if unavailable.</summary>
    public int Line { get; }

    /// <summary>Gets the 1-based column number where compilation failed, or <c>0</c> if unavailable.</summary>
    public int Column { get; }
}

/// <summary>Represents a defaulted attribute reported via RELAX NG Compatibility <c>a:defaultValue</c> annotations.</summary>
#pragma warning disable CA1711 // Public contract explicitly names this infoset record RelaxNgDefaultAttribute.
public sealed class RelaxNgDefaultAttribute
#pragma warning restore CA1711
{
    /// <summary>Initializes a new <see cref="RelaxNgDefaultAttribute"/>.</summary>
    public RelaxNgDefaultAttribute(string path, string namespaceUri, string localName, string value)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(namespaceUri);
        ArgumentNullException.ThrowIfNull(localName);
        ArgumentNullException.ThrowIfNull(value);
        Path = path;
        NamespaceUri = namespaceUri;
        LocalName = localName;
        Value = value;
    }

    /// <summary>Gets the XPath-like path of the element receiving the defaulted attribute.</summary>
    public string Path { get; }

    /// <summary>Gets the attribute's namespace URI (empty string for unqualified attributes).</summary>
    public string NamespaceUri { get; }

    /// <summary>Gets the attribute's local name.</summary>
    public string LocalName { get; }

    /// <summary>Gets the declared <c>a:defaultValue</c> string.</summary>
    public string Value { get; }

    /// <inheritdoc/>
    public override string ToString() =>
        NamespaceUri.Length == 0 ? $"{Path}/@{LocalName}=\"{Value}\"" : $"{Path}/@{{{NamespaceUri}}}{LocalName}=\"{Value}\"";
}

/// <summary>Result of validating an XML instance against a compiled <see cref="RelaxNgSchema"/>.</summary>
public sealed class RelaxNgValidationResult
{
    /// <summary>Gets a shared singleton representing a valid document with zero diagnostics or defaulted attributes.</summary>
    public static RelaxNgValidationResult Valid { get; } = new([], truncated: false, []);

    /// <summary>Initializes a new <see cref="RelaxNgValidationResult"/>.</summary>
    public RelaxNgValidationResult(
        IReadOnlyList<RelaxNgDiagnostic> diagnostics,
        bool truncated = false,
        IReadOnlyList<RelaxNgDefaultAttribute>? defaultedAttributes = null)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        Diagnostics = diagnostics;
        Truncated = truncated;
        DefaultedAttributes = defaultedAttributes ?? [];
        bool valid = !truncated;
        if (valid)
        {
            for (int i = 0; i < diagnostics.Count; i++)
            {
                if (diagnostics[i].Severity == RelaxNgSeverity.Error)
                {
                    valid = false;
                    break;
                }
            }
        }
        IsValid = valid;
    }

    /// <summary>Gets a value indicating whether zero errors occurred and validation was not truncated.</summary>
    public bool IsValid { get; }

    /// <summary>Gets a value indicating whether validation stopped early due to a limit, cancellation, or fatal error.</summary>
    public bool Truncated { get; }

    /// <summary>Gets all emitted diagnostics in evaluation order.</summary>
    public IReadOnlyList<RelaxNgDiagnostic> Diagnostics { get; }

    /// <summary>Gets any defaulted attributes reported when <see cref="RelaxNgValidationOptions.CollectInfosetAnnotations"/> is enabled.</summary>
    public IReadOnlyList<RelaxNgDefaultAttribute> DefaultedAttributes { get; }
}

/// <summary>Options controlling secure-by-default RELAX NG compilation and DoS limits.</summary>
public sealed class RelaxNgCompilationOptions
{
    /// <summary>Gets or sets the optional allowlisted resolver for <c>include</c> and <c>externalRef</c>. Defaults to <see langword="null"/> (fail-closed).</summary>
    public IRelaxNgResourceResolver? ResourceResolver { get; set; }

    /// <summary>Gets or sets the logical base URI of the entry schema document.</summary>
    public string? BaseUri { get; set; }

    /// <summary>Gets or sets the maximum cumulative UTF-8 bytes allowed across loaded schema documents. Default: <c>16 MiB</c>.</summary>
    public long MaxSchemaBytes { get; set; } = 16L * 1024 * 1024;

    /// <summary>Gets or sets the maximum nesting depth of <c>include</c> and <c>externalRef</c> chains. Default: <c>16</c>.</summary>
    public int MaxIncludeDepth { get; set; } = 16;

    /// <summary>Gets or sets the maximum total number of loaded schema documents. Default: <c>64</c>.</summary>
    public int MaxIncludeDocuments { get; set; } = 64;

    /// <summary>Gets or sets the maximum number of parsed pattern nodes. Default: <c>32,768</c>.</summary>
    public int MaxPatterns { get; set; } = 32_768;

    /// <summary>Gets or sets the maximum recursion depth during compilation checks. Default: <c>64</c>.</summary>
    public int MaxRecursionDepth { get; set; } = 64;

    /// <summary>Gets or sets the maximum expansion steps permitted during restriction checks. Default: <c>200,000</c>.</summary>
    public int MaxPatternExpansionSteps { get; set; } = 200_000;

    /// <summary>Gets or sets the maximum length of any XSD <c>pattern</c> regular expression. Default: <c>1,024</c>.</summary>
    public int MaxRegexPatternLength { get; set; } = 1_024;

    /// <summary>Gets or sets the per-match timeout for XSD <c>pattern</c> regular expressions. Default: <c>250 ms</c>.</summary>
    public TimeSpan RegexMatchTimeout { get; set; } = TimeSpan.FromMilliseconds(250);

    /// <summary>Gets or sets whether to emit compile-time ambiguity warnings in <see cref="RelaxNgSchema.CompileDiagnostics"/>. Default: <see langword="true"/>.</summary>
    public bool DetectAmbiguity { get; set; } = true;

    internal RelaxNgCompilationOptions ValidateAndClone()
    {
        if (MaxSchemaBytes < 1) throw new InvalidOperationException("MaxSchemaBytes must be at least 1.");
        if (MaxIncludeDepth is < 0 or > 1024) throw new InvalidOperationException("MaxIncludeDepth must be between 0 and 1024.");
        if (MaxIncludeDocuments < 1) throw new InvalidOperationException("MaxIncludeDocuments must be at least 1.");
        if (MaxPatterns < 1) throw new InvalidOperationException("MaxPatterns must be at least 1.");
        if (MaxRecursionDepth is < 1 or > 1024) throw new InvalidOperationException("MaxRecursionDepth must be between 1 and 1024.");
        if (MaxPatternExpansionSteps < 1) throw new InvalidOperationException("MaxPatternExpansionSteps must be at least 1.");
        if (MaxRegexPatternLength < 1) throw new InvalidOperationException("MaxRegexPatternLength must be at least 1.");
        if (RegexMatchTimeout <= TimeSpan.Zero) throw new InvalidOperationException("RegexMatchTimeout must be positive.");

        return new RelaxNgCompilationOptions
        {
            ResourceResolver = ResourceResolver,
            BaseUri = BaseUri,
            MaxSchemaBytes = MaxSchemaBytes,
            MaxIncludeDepth = MaxIncludeDepth,
            MaxIncludeDocuments = MaxIncludeDocuments,
            MaxPatterns = MaxPatterns,
            MaxRecursionDepth = MaxRecursionDepth,
            MaxPatternExpansionSteps = MaxPatternExpansionSteps,
            MaxRegexPatternLength = MaxRegexPatternLength,
            RegexMatchTimeout = RegexMatchTimeout,
            DetectAmbiguity = DetectAmbiguity,
        };
    }
}

/// <summary>Options controlling bounded streaming RELAX NG instance validation.</summary>
public sealed class RelaxNgValidationOptions
{
    /// <summary>Gets or sets the maximum UTF-8 document size in bytes. Default: <c>64 MiB</c>.</summary>
    public long MaxDocumentBytes { get; set; } = 64L * 1024 * 1024;

    /// <summary>Gets or sets the maximum XML element nesting depth. Default: <c>256</c>.</summary>
    public int MaxDepth { get; set; } = 256;

    /// <summary>Gets or sets the maximum number of diagnostics collected before stopping early. Default: <c>64</c>.</summary>
    public int MaxDiagnostics { get; set; } = 64;

    /// <summary>Gets or sets the maximum number of distinct derived pattern states allocated per validation. Default: <c>1,024</c>.</summary>
    public int MaxActiveDerivativeStates { get; set; } = 1_024;

    /// <summary>Gets or sets the maximum number of derivative transition steps per validation. Default: <c>500,000</c>.</summary>
    public int MaxDerivativeSteps { get; set; } = 500_000;

    /// <summary>Gets or sets the maximum buffered character length for text inside a single element segment. Default: <c>4 MiB</c>.</summary>
    public int MaxElementTextChars { get; set; } = 4 * 1024 * 1024;

    /// <summary>Gets or sets whether to track 1-based line and column positions for diagnostics. Default: <see langword="true"/>.</summary>
    public bool CollectLineInfo { get; set; } = true;

    /// <summary>Gets or sets whether to report missing attributes annotated with <c>a:defaultValue</c>. Default: <see langword="false"/>.</summary>
    public bool CollectInfosetAnnotations { get; set; }

    /// <summary>Gets or sets the underlying <see cref="Utf8XmlReaderOptions"/>.</summary>
    public Utf8XmlReaderOptions ReaderOptions { get; set; } = new() { MaxDepth = 256 };

    /// <summary>Gets or sets the cancellation token checked during validation.</summary>
    public CancellationToken CancellationToken { get; set; }

    internal RelaxNgValidationOptions ValidateAndClone()
    {
        if (MaxDocumentBytes < 1) throw new InvalidOperationException("MaxDocumentBytes must be at least 1.");
        if (MaxDepth is < 1 or > 1024) throw new InvalidOperationException("MaxDepth must be between 1 and 1024.");
        if (MaxDiagnostics < 1) throw new InvalidOperationException("MaxDiagnostics must be at least 1.");
        if (MaxActiveDerivativeStates < 1) throw new InvalidOperationException("MaxActiveDerivativeStates must be at least 1.");
        if (MaxDerivativeSteps < 1) throw new InvalidOperationException("MaxDerivativeSteps must be at least 1.");
        if (MaxElementTextChars < 1) throw new InvalidOperationException("MaxElementTextChars must be at least 1.");

        return new RelaxNgValidationOptions
        {
            MaxDocumentBytes = MaxDocumentBytes,
            MaxDepth = MaxDepth,
            MaxDiagnostics = MaxDiagnostics,
            MaxActiveDerivativeStates = MaxActiveDerivativeStates,
            MaxDerivativeSteps = MaxDerivativeSteps,
            MaxElementTextChars = MaxElementTextChars,
            CollectLineInfo = CollectLineInfo,
            CollectInfosetAnnotations = CollectInfosetAnnotations,
            ReaderOptions = ReaderOptions,
            CancellationToken = CancellationToken,
        };
    }
}

/// <summary>
/// Immutable, thread-safe compiled ISO/IEC 19757-2 RELAX NG schema supporting streaming synchronous and asynchronous
/// validation over <see cref="Utf8XmlReader"/>, UTF-8 spans, <see cref="Stream"/>, and <see cref="PipeReader"/>.
/// </summary>
public sealed class RelaxNgSchema
{
    private static readonly RelaxNgValidationOptions DefaultValidationOptions = new();
    private readonly CompiledRelaxNgGrammar _grammar;

    internal RelaxNgSchema(CompiledRelaxNgGrammar grammar) => _grammar = grammar;

    /// <summary>Gets advisory diagnostics (such as ambiguity warnings) emitted during schema compilation.</summary>
    public IReadOnlyList<RelaxNgDiagnostic> CompileDiagnostics => _grammar.CompileDiagnostics;

    /// <summary>Compiles a RELAX NG schema string using automatic or explicit syntax selection.</summary>
    public static RelaxNgSchema Compile(string schema, RelaxNgSyntax syntax = RelaxNgSyntax.Auto, RelaxNgCompilationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(schema);
        RelaxNgCompilationOptions opts = options is null ? new RelaxNgCompilationOptions() : options.ValidateAndClone();
        if (schema.Length > 0 && schema[0] == '\uFEFF')
        {
            throw new RelaxNgException(
                "Leading U+FEFF (BOM) is not permitted in a string RELAX NG schema input.",
                syntax == RelaxNgSyntax.Compact ? RelaxNgErrorCode.CompactSyntaxError : RelaxNgErrorCode.XmlSyntaxError,
                opts.BaseUri);
        }
        byte[] utf8;
        try
        {
            utf8 = XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf8).GetBytes(schema);
        }
        catch (EncoderFallbackException ex)
        {
            throw new RelaxNgException(
                $"Invalid UTF-16 surrogate in RELAX NG schema: {ex.Message}",
                syntax == RelaxNgSyntax.Compact ? RelaxNgErrorCode.CompactSyntaxError : RelaxNgErrorCode.XmlSyntaxError,
                opts.BaseUri,
                innerException: ex);
        }

        return new RelaxNgSchema(RelaxNgCompiler.Compile(utf8, syntax, opts));
    }

    /// <summary>Compiles a UTF-8 RELAX NG schema span using automatic or explicit syntax selection.</summary>
    public static RelaxNgSchema Compile(ReadOnlySpan<byte> utf8Schema, RelaxNgSyntax syntax = RelaxNgSyntax.Auto, RelaxNgCompilationOptions? options = null)
    {
        RelaxNgCompilationOptions opts = options is null ? new RelaxNgCompilationOptions() : options.ValidateAndClone();
        return new RelaxNgSchema(RelaxNgCompiler.Compile(utf8Schema, syntax, opts));
    }

    /// <summary>Compiles a RELAX NG XML syntax (<c>.rng</c>) schema string.</summary>
    public static RelaxNgSchema CompileXml(string schemaXml, RelaxNgCompilationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(schemaXml);
        return Compile(schemaXml, RelaxNgSyntax.Xml, options);
    }

    /// <summary>Compiles a UTF-8 RELAX NG XML syntax (<c>.rng</c>) schema span.</summary>
    public static RelaxNgSchema CompileXml(ReadOnlySpan<byte> utf8SchemaXml, RelaxNgCompilationOptions? options = null) =>
        Compile(utf8SchemaXml, RelaxNgSyntax.Xml, options);

    /// <summary>Compiles a RELAX NG Compact syntax (<c>.rnc</c>) schema string.</summary>
    public static RelaxNgSchema CompileCompact(string schemaCompact, RelaxNgCompilationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(schemaCompact);
        return Compile(schemaCompact, RelaxNgSyntax.Compact, options);
    }

    /// <summary>Compiles a UTF-8 RELAX NG Compact syntax (<c>.rnc</c>) schema span.</summary>
    public static RelaxNgSchema CompileCompact(ReadOnlySpan<byte> utf8SchemaCompact, RelaxNgCompilationOptions? options = null) =>
        Compile(utf8SchemaCompact, RelaxNgSyntax.Compact, options);

    /// <summary>Validates a UTF-8 XML byte span against this compiled schema.</summary>
    public RelaxNgValidationResult Validate(ReadOnlySpan<byte> utf8Xml, RelaxNgValidationOptions? options = null)
    {
        RelaxNgValidationOptions opts = options is null ? DefaultValidationOptions : options.ValidateAndClone();
        return RelaxNgStreamingRunner.ValidateSpan(_grammar, utf8Xml, opts);
    }

    /// <summary>Validates a UTF-8 XML memory buffer against this compiled schema.</summary>
    public RelaxNgValidationResult Validate(ReadOnlyMemory<byte> utf8Xml, RelaxNgValidationOptions? options = null)
    {
        RelaxNgValidationOptions opts = options is null ? DefaultValidationOptions : options.ValidateAndClone();
        return RelaxNgStreamingRunner.ValidateSpan(_grammar, utf8Xml.Span, opts);
    }

    /// <summary>Validates an XML string against this compiled schema.</summary>
    public RelaxNgValidationResult Validate(string xml, RelaxNgValidationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(xml);
        RelaxNgValidationOptions opts = options is null ? DefaultValidationOptions : options.ValidateAndClone();
        if (xml.Length > opts.MaxDocumentBytes)
        {
            return new RelaxNgValidationResult([
                new RelaxNgDiagnostic(
                    RelaxNgSeverity.Error,
                    RelaxNgErrorCode.LimitExceeded,
                    string.Create(CultureInfo.InvariantCulture, $"XML document exceeded MaxDocumentBytes ({opts.MaxDocumentBytes})."),
                    line: 0,
                    column: 0,
                    byteOffset: 0,
                    path: "/",
                    rule: "stx-limit-max-document-bytes"),
            ], truncated: true);
        }

        if (opts.CancellationToken.IsCancellationRequested)
        {
            return new RelaxNgValidationResult([
                new RelaxNgDiagnostic(
                    RelaxNgSeverity.Error,
                    RelaxNgErrorCode.Cancelled,
                    "RELAX NG validation was cancelled.",
                    line: 0,
                    column: 0,
                    byteOffset: 0,
                    path: "/",
                    rule: "rng-cancelled"),
            ], truncated: true);
        }

        if (xml.Length > 0 && xml[0] == '\uFEFF')
        {
            return new RelaxNgValidationResult([
                new RelaxNgDiagnostic(
                    RelaxNgSeverity.Error,
                    RelaxNgErrorCode.XmlSyntaxError,
                    "Leading U+FEFF (BOM) is not permitted in a string XML input.",
                    line: 0,
                    column: 0,
                    byteOffset: 0,
                    path: "/",
                    rule: "xml-well-formed"),
            ], truncated: true);
        }

        byte[] utf8;
        try
        {
            utf8 = XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf8).GetBytes(xml);
        }
        catch (EncoderFallbackException)
        {
            return new RelaxNgValidationResult([
                new RelaxNgDiagnostic(
                    RelaxNgSeverity.Error,
                    RelaxNgErrorCode.XmlSyntaxError,
                    "Invalid UTF-16 surrogate in XML input.",
                    line: 0,
                    column: 0,
                    byteOffset: 0,
                    path: "/",
                    rule: "xml-well-formed"),
            ], truncated: true);
        }

        return RelaxNgStreamingRunner.ValidateSpan(_grammar, utf8, opts);
    }

    /// <summary>Streams and validates a UTF-8 XML <see cref="Stream"/> without closing it.</summary>
    public RelaxNgValidationResult Validate(Stream utf8Xml, RelaxNgValidationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        RelaxNgValidationOptions opts = options is null ? DefaultValidationOptions : options.ValidateAndClone();
        return RelaxNgStreamingRunner.ValidateStream(_grammar, utf8Xml, opts);
    }

    /// <summary>Streams and validates XML tokens from a caller-owned <see cref="Utf8XmlReader"/>.</summary>
    public RelaxNgValidationResult Validate(ref Utf8XmlReader reader, RelaxNgValidationOptions? options = null)
    {
        RelaxNgValidationOptions opts = options is null ? DefaultValidationOptions : options.ValidateAndClone();
        return RelaxNgStreamingRunner.ValidateReader(_grammar, ref reader, opts);
    }

    /// <summary>Asynchronously streams and validates a UTF-8 XML <see cref="Stream"/> without closing it. Cancelling <paramref name="cancellationToken"/> throws <see cref="OperationCanceledException"/>; cancelling <see cref="RelaxNgValidationOptions.CancellationToken"/> returns a <see cref="RelaxNgErrorCode.Cancelled"/> result.</summary>
    public ValueTask<RelaxNgValidationResult> ValidateAsync(
        Stream utf8Xml,
        RelaxNgValidationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        RelaxNgValidationOptions opts = options is null ? DefaultValidationOptions : options.ValidateAndClone();
        return RelaxNgStreamingRunner.ValidateStreamAsync(_grammar, utf8Xml, opts, cancellationToken);
    }

    /// <summary>Asynchronously streams and validates a UTF-8 XML <see cref="PipeReader"/> without completing it. Cancelling <paramref name="cancellationToken"/> throws <see cref="OperationCanceledException"/>; cancelling <see cref="RelaxNgValidationOptions.CancellationToken"/> returns a <see cref="RelaxNgErrorCode.Cancelled"/> result.</summary>
    public ValueTask<RelaxNgValidationResult> ValidateAsync(
        PipeReader utf8Xml,
        RelaxNgValidationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        RelaxNgValidationOptions opts = options is null ? DefaultValidationOptions : options.ValidateAndClone();
        return RelaxNgStreamingRunner.ValidatePipeReaderAsync(_grammar, utf8Xml, opts, cancellationToken);
    }
}
