using System.Globalization;
using System.Text;
using CoreXml.Dom;
using CoreXml.Schematron.Internal;
using CoreXml.XPath;

namespace CoreXml.Schematron;

/// <summary>Kind of finding produced during ISO Schematron validation.</summary>
public enum SchematronFindingKind
{
    /// <summary>An <c>&lt;assert&gt;</c> test evaluated to <see langword="false"/>.</summary>
    FailedAssert = 0,

    /// <summary>A <c>&lt;report&gt;</c> test evaluated to <see langword="true"/>.</summary>
    SuccessfulReport = 1,
}

/// <summary>Severity derived from an assertion's <c>@role</c> or <c>@flag</c> attribute.</summary>
public enum SchematronSeverity
{
    /// <summary>Conformance error causing <see cref="SchematronReport.IsValid"/> to be <see langword="false"/>.</summary>
    Error = 0,

    /// <summary>Conformance warning (does not fail <see cref="SchematronReport.IsValid"/>).</summary>
    Warning = 1,

    /// <summary>Informational finding (default for <c>&lt;report&gt;</c> without an error role).</summary>
    Information = 2,
}

/// <summary>Structured SVRL-aligned finding emitted by <see cref="SchematronSchema.Validate(XmlDocument, SchematronValidationOptions?)"/>.</summary>
public sealed class SchematronFinding
{
    /// <summary>Initializes a new <see cref="SchematronFinding"/>.</summary>
    public SchematronFinding(
        SchematronFindingKind kind,
        SchematronSeverity severity,
        string phase,
        string? patternId,
        string? ruleId,
        string ruleContext,
        string? assertionId,
        string? role,
        string? flag,
        string test,
        string location,
        string message,
        IReadOnlyList<string> diagnosticIds,
        int? byteOffset)
    {
        ArgumentNullException.ThrowIfNull(phase);
        ArgumentNullException.ThrowIfNull(ruleContext);
        ArgumentNullException.ThrowIfNull(test);
        ArgumentNullException.ThrowIfNull(location);
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(diagnosticIds);

        Kind = kind;
        Severity = severity;
        Phase = phase;
        PatternId = patternId;
        RuleId = ruleId;
        RuleContext = ruleContext;
        AssertionId = assertionId;
        Role = role;
        Flag = flag;
        Test = test;
        Location = location;
        Message = message;
        DiagnosticIds = diagnosticIds;
        ByteOffset = byteOffset;
    }

    /// <summary>Gets whether this finding is a failed assert or a successful report.</summary>
    public SchematronFindingKind Kind { get; }

    /// <summary>Gets the resolved severity.</summary>
    public SchematronSeverity Severity { get; }

    /// <summary>Gets the active phase ID under which the finding was produced.</summary>
    public string Phase { get; }

    /// <summary>Gets the enclosing pattern's <c>@id</c>, if declared.</summary>
    public string? PatternId { get; }

    /// <summary>Gets the enclosing rule's <c>@id</c>, if declared.</summary>
    public string? RuleId { get; }

    /// <summary>Gets the matched rule's <c>@context</c> pattern.</summary>
    public string RuleContext { get; }

    /// <summary>Gets the assertion/report's <c>@id</c>, if declared.</summary>
    public string? AssertionId { get; }

    /// <summary>Gets the raw <c>@role</c> attribute, if declared.</summary>
    public string? Role { get; }

    /// <summary>Gets the raw <c>@flag</c> attribute, if declared.</summary>
    public string? Flag { get; }

    /// <summary>Gets the assertion/report XPath <c>@test</c> expression.</summary>
    public string Test { get; }

    /// <summary>Gets the SVRL-style XPath location of the matched context node.</summary>
    public string Location { get; }

    /// <summary>Gets the rendered human-readable message (including <c>&lt;name&gt;</c>, <c>&lt;value-of&gt;</c>, and <c>&lt;diagnostic&gt;</c> text).</summary>
    public string Message { get; }

    /// <summary>Gets any referenced <c>@diagnostics</c> IDs.</summary>
    public IReadOnlyList<string> DiagnosticIds { get; }

    /// <summary>Gets the 0-based UTF-8 byte offset of the matched node in the source document, if available.</summary>
    public int? ByteOffset { get; }

    /// <inheritdoc/>
    public override string ToString() =>
        $"[{Severity} {Kind}] {Location} ({AssertionId ?? PatternId ?? "rule"}): {Message}";
}

/// <summary>Validation report produced by evaluating a <see cref="SchematronSchema"/> against an XML document.</summary>
public sealed class SchematronReport
{
    /// <summary>Initializes a new <see cref="SchematronReport"/>.</summary>
    public SchematronReport(
        string phase,
        string? title,
        IReadOnlyList<SchematronFinding> findings,
        long rulesEvaluated,
        long assertionsEvaluated,
        long xpathStepsEvaluated,
        bool truncated)
    {
        ArgumentNullException.ThrowIfNull(phase);
        ArgumentNullException.ThrowIfNull(findings);

        Phase = phase;
        Title = title;
        Findings = findings;
        RulesEvaluated = rulesEvaluated;
        AssertionsEvaluated = assertionsEvaluated;
        XPathStepsEvaluated = xpathStepsEvaluated;
        Truncated = truncated;

        bool valid = !truncated;
        for (int i = 0; i < findings.Count; i++)
        {
            if (findings[i].Severity == SchematronSeverity.Error)
            {
                valid = false;
                break;
            }
        }
        IsValid = valid;
    }

    /// <summary>Gets a value indicating whether zero <see cref="SchematronSeverity.Error"/> findings occurred and evaluation was not truncated.</summary>
    public bool IsValid { get; }

    /// <summary>Gets the resolved phase ID evaluated (for example <c>"#ALL"</c> or a named phase).</summary>
    public string Phase { get; }

    /// <summary>Gets the schema's <c>&lt;title&gt;</c>, if declared.</summary>
    public string? Title { get; }

    /// <summary>Gets all emitted findings in evaluation order.</summary>
    public IReadOnlyList<SchematronFinding> Findings { get; }

    /// <summary>Gets the number of rule firings evaluated.</summary>
    public long RulesEvaluated { get; }

    /// <summary>Gets the number of assert/report expressions evaluated.</summary>
    public long AssertionsEvaluated { get; }

    /// <summary>Gets the total XPath 1.0 evaluation steps charged against the shared budget.</summary>
    public long XPathStepsEvaluated { get; }

    /// <summary>Gets a value indicating whether evaluation stopped early due to a finding/rule/assertion limit.</summary>
    public bool Truncated { get; }
}

/// <summary>Exception thrown when an ISO Schematron schema fails to compile or hits a hard execution failure.</summary>
public sealed class SchematronException : Exception
{
    /// <summary>Initializes a new <see cref="SchematronException"/>.</summary>
    public SchematronException(string failureCode, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        ArgumentException.ThrowIfNullOrEmpty(failureCode);
        FailureCode = failureCode;
    }

    /// <summary>Gets the stable machine-readable failure code (for example <c>CXML_SCH_UNSUPPORTED_QUERY_BINDING</c>).</summary>
    public string FailureCode { get; }
}

/// <summary>
/// Explicit caller-supplied resolver for ISO Schematron <c>&lt;include href="..."/&gt;</c> elements.
/// Zero filesystem or network I/O is performed unless explicitly supplied by the caller.
/// </summary>
public interface ISchematronIncludeResolver
{
    /// <summary>Resolves an included Schematron fragment by <paramref name="href"/>, returning UTF-8 XML bytes or <see langword="null"/> if absent.</summary>
    ReadOnlyMemory<byte>? ResolveInclude(string href);
}

/// <summary>In-memory dictionary-backed <see cref="ISchematronIncludeResolver"/> with zero filesystem or network I/O.</summary>
public sealed class DictionarySchematronIncludeResolver : ISchematronIncludeResolver
{
    private readonly Dictionary<string, ReadOnlyMemory<byte>> _entries = [with(StringComparer.Ordinal)];

    /// <summary>Registers an included Schematron fragment as UTF-8 bytes.</summary>
    public DictionarySchematronIncludeResolver Add(string href, ReadOnlyMemory<byte> utf8Xml)
    {
        ArgumentException.ThrowIfNullOrEmpty(href);
        _entries[href] = utf8Xml;
        return this;
    }

    /// <summary>Registers an included Schematron fragment as an XML string.</summary>
    public DictionarySchematronIncludeResolver Add(string href, string xml)
    {
        ArgumentException.ThrowIfNullOrEmpty(href);
        ArgumentNullException.ThrowIfNull(xml);
        if (xml.Length > 0 && xml[0] == '\uFEFF')
            throw new FormatException("Leading U+FEFF (BOM) is not permitted in Schematron XML include.");
        try
        {
            _entries[href] = XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf8).GetBytes(xml);
        }
        catch (EncoderFallbackException ex)
        {
            throw new FormatException("Invalid UTF-16 surrogate in Schematron XML include.", ex);
        }

        return this;
    }

    /// <inheritdoc/>
    public ReadOnlyMemory<byte>? ResolveInclude(string href)
    {
        if (_entries.TryGetValue(href, out ReadOnlyMemory<byte> bytes))
            return bytes;
        return null;
    }
}

/// <summary>Options controlling secure-by-default ISO Schematron compilation and DoS limits.</summary>
public sealed class SchematronCompilationOptions
{
    /// <summary>Gets or sets the optional explicit resolver for <c>&lt;include&gt;</c>. Defaults to <see langword="null"/> (fail-closed).</summary>
    public ISchematronIncludeResolver? IncludeResolver { get; set; }

    /// <summary>Gets or sets the maximum nesting depth of <c>&lt;include&gt;</c> directives. Default: <c>8</c>.</summary>
    public int MaxIncludeDepth { get; set; } = 8;

    /// <summary>Gets or sets the maximum number of patterns permitted in a schema. Default: <c>2,048</c>.</summary>
    public int MaxPatterns { get; set; } = 2_048;

    /// <summary>Gets or sets the maximum number of rules permitted across all patterns. Default: <c>16,384</c>.</summary>
    public int MaxRules { get; set; } = 16_384;

    /// <summary>Gets or sets the maximum number of assert/report checks permitted across all rules. Default: <c>65,536</c>.</summary>
    public int MaxAssertions { get; set; } = 65_536;

    /// <summary>Gets or sets the maximum nesting depth for abstract rule <c>&lt;extends&gt;</c> chains. Default: <c>16</c>.</summary>
    public int MaxAbstractExpansionDepth { get; set; } = 16;

    /// <summary>Gets or sets the maximum cumulative UTF-8 byte size permitted across the root schema and all included Schematron documents. Default: <c>64 MiB</c>.</summary>
    public long MaxTotalSchemaBytes { get; set; } = 64L * 1024 * 1024;

    /// <summary>Gets or sets the XPath 1.0 compilation options applied to all Schematron expressions.</summary>
    public XmlXPathOptions XPathOptions { get; set; } = XmlXPathOptions.Default;

    /// <summary>Gets or sets an optional query-binding provider for non-XPath-1.0 schemas (such as <c>xpath2</c> or <c>xpath3</c>). Defaults to <see langword="null"/>.</summary>
    public ISchematronQueryBinding? QueryBinding { get; set; }

    internal SchematronCompilationOptions ValidateAndClone()
    {
        if (MaxIncludeDepth < 0) throw new InvalidOperationException("MaxIncludeDepth cannot be negative.");
        if (MaxPatterns < 1) throw new InvalidOperationException("MaxPatterns must be at least 1.");
        if (MaxRules < 1) throw new InvalidOperationException("MaxRules must be at least 1.");
        if (MaxAssertions < 1) throw new InvalidOperationException("MaxAssertions must be at least 1.");
        if (MaxAbstractExpansionDepth < 1) throw new InvalidOperationException("MaxAbstractExpansionDepth must be at least 1.");
        if (MaxTotalSchemaBytes < 1) throw new InvalidOperationException("MaxTotalSchemaBytes must be at least 1.");

        return new SchematronCompilationOptions
        {
            IncludeResolver = IncludeResolver,
            MaxIncludeDepth = MaxIncludeDepth,
            MaxPatterns = MaxPatterns,
            MaxRules = MaxRules,
            MaxAssertions = MaxAssertions,
            MaxAbstractExpansionDepth = MaxAbstractExpansionDepth,
            MaxTotalSchemaBytes = MaxTotalSchemaBytes,
            XPathOptions = XPathOptions ?? XmlXPathOptions.Default,
            QueryBinding = QueryBinding,
        };
    }
}

/// <summary>Options controlling bounded ISO Schematron validation execution.</summary>
public sealed class SchematronValidationOptions
{
    private readonly int? _maxDepth;
    private readonly long? _maxDocumentBytes;

    /// <summary>Gets or sets the phase ID to execute (<see langword="null"/> or <c>"#DEFAULT"</c> uses schema default or <c>"#ALL"</c>).</summary>
    public string? Phase { get; set; }

    /// <summary>Gets or sets the maximum number of findings collected before truncating. Default: <c>256</c>.</summary>
    public int MaxFindings { get; set; } = 256;

    /// <summary>Gets or sets the maximum number of matched rule firings evaluated before truncating. Default: <c>100,000</c>.</summary>
    public long MaxEvaluatedRules { get; set; } = 100_000;

    /// <summary>Gets or sets the maximum number of assert/report checks evaluated before truncating. Default: <c>500,000</c>.</summary>
    public long MaxEvaluatedAssertions { get; set; } = 500_000;

    /// <summary>Gets or sets the total shared XPath 1.0 step budget across the entire Schematron validation run. Default: <c>5,000,000</c>.</summary>
    public long MaxXPathSteps { get; set; } = 5_000_000;

    /// <summary>Gets or sets the cancellation token checked during rule and XPath evaluation.</summary>
    public CancellationToken CancellationToken { get; set; }

    /// <summary>Gets or sets the XPath 1.0 evaluation options.</summary>
    public XmlXPathOptions XPathOptions { get; set; } = XmlXPathOptions.Default;

    /// <summary>
    /// Gets the optional maximum element nesting depth applied when parsing XML inputs via
    /// <see cref="SchematronSchema.Validate(ReadOnlySpan{byte}, SchematronValidationOptions?)"/> or
    /// <see cref="SchematronSchema.Validate(string, SchematronValidationOptions?)"/>.
    /// Overrides <see cref="Utf8XmlReaderOptions.MaxDepth"/> on <see cref="DocumentOptions"/> when specified.
    /// </summary>
    public int? MaxDepth
    {
        get => _maxDepth;
        init
        {
            if (value is <= 0)
                throw new ArgumentOutOfRangeException(nameof(value), value, "MaxDepth must be greater than 0.");
            if (value > 4096)
                throw new ArgumentOutOfRangeException(nameof(value), value, "MaxDepth cannot exceed 4096.");
            _maxDepth = value;
        }
    }

    /// <summary>
    /// Gets the optional maximum UTF-8 document byte size applied when parsing XML inputs via
    /// <see cref="SchematronSchema.Validate(ReadOnlySpan{byte}, SchematronValidationOptions?)"/> or
    /// <see cref="SchematronSchema.Validate(string, SchematronValidationOptions?)"/>.
    /// Overrides <see cref="XmlDocumentOptions.MaxDocumentBytes"/> on <see cref="DocumentOptions"/> when specified.
    /// </summary>
    public long? MaxDocumentBytes
    {
        get => _maxDocumentBytes;
        init
        {
            if (value is <= 0)
                throw new ArgumentOutOfRangeException(nameof(value), value, "MaxDocumentBytes must be greater than 0.");
            if (value > int.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(value), value, $"MaxDocumentBytes cannot exceed {int.MaxValue}.");
            _maxDocumentBytes = value;
        }
    }

    /// <summary>
    /// Gets the optional base <see cref="XmlDocumentOptions"/> applied when parsing XML inputs via
    /// <see cref="SchematronSchema.Validate(ReadOnlySpan{byte}, SchematronValidationOptions?)"/> or
    /// <see cref="SchematronSchema.Validate(string, SchematronValidationOptions?)"/>.
    /// The caller-supplied instance is never mutated.
    /// </summary>
    public XmlDocumentOptions? DocumentOptions { get; init; }

    internal XmlDocumentOptions BuildEffectiveDocumentOptions(XmlDocumentOptions defaultOptions)
    {
        if (DocumentOptions is null && MaxDepth is null && MaxDocumentBytes is null)
            return defaultOptions;

        XmlDocumentOptions? source = DocumentOptions;
        Utf8XmlReaderOptions readerOptions = source?.ReaderOptions ?? default;
        if (MaxDepth is int maxDepth)
            readerOptions = readerOptions with { MaxDepth = maxDepth };

        return new XmlDocumentOptions
        {
            ReaderOptions = readerOptions,
            MaxDocumentBytes = MaxDocumentBytes is long maxBytes
                ? (int)maxBytes
                : source?.MaxDocumentBytes ?? defaultOptions.MaxDocumentBytes,
            BaseUri = source?.BaseUri ?? string.Empty,
            XmlIdMode = source?.XmlIdMode ?? XmlIdProcessingMode.None,
        };
    }

    internal SchematronValidationOptions ValidateAndClone()
    {
        if (MaxFindings < 1) throw new InvalidOperationException("MaxFindings must be at least 1.");
        if (MaxEvaluatedRules < 1) throw new InvalidOperationException("MaxEvaluatedRules must be at least 1.");
        if (MaxEvaluatedAssertions < 1) throw new InvalidOperationException("MaxEvaluatedAssertions must be at least 1.");
        if (MaxXPathSteps < 1) throw new InvalidOperationException("MaxXPathSteps must be at least 1.");

        return new SchematronValidationOptions
        {
            Phase = Phase,
            MaxFindings = MaxFindings,
            MaxEvaluatedRules = MaxEvaluatedRules,
            MaxEvaluatedAssertions = MaxEvaluatedAssertions,
            MaxXPathSteps = MaxXPathSteps,
            CancellationToken = CancellationToken,
            XPathOptions = XPathOptions ?? XmlXPathOptions.Default,
            MaxDepth = MaxDepth,
            MaxDocumentBytes = MaxDocumentBytes,
            DocumentOptions = DocumentOptions,
        };
    }
}

/// <summary>
/// Immutable, thread-safe compiled ISO Schematron schema supporting in-process validation over
/// <see cref="XmlDocument"/> using <see cref="CoreXml.XPath"/> with zero XSLT or dynamic code generation.
/// </summary>
public sealed class SchematronSchema
{
    private static readonly SchematronValidationOptions DefaultValidationOptions = new();
    private static readonly XmlDocumentOptions DefaultInstanceDocumentOptions = new();
    private readonly CompiledSchematronSchema _compiled;

    internal SchematronSchema(CompiledSchematronSchema compiled) => _compiled = compiled;

    /// <summary>Gets the schema's <c>&lt;title&gt;</c>, if declared.</summary>
    public string? Title => _compiled.Title;

    /// <summary>Gets the schema's <c>@defaultPhase</c>, if declared.</summary>
    public string? DefaultPhase => _compiled.DefaultPhase;

    /// <summary>Gets the declared phase IDs in this schema.</summary>
    public IReadOnlyList<string> Phases => _compiled.PhaseNames;

    /// <summary>Gets the number of concrete compiled patterns in this schema.</summary>
    public int PatternCount => _compiled.Patterns.Length;

    /// <summary>Compiles an ISO Schematron schema from an XML string.</summary>
    public static SchematronSchema Compile(string schematronXml, SchematronCompilationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(schematronXml);
        SchematronCompilationOptions opts = options is null ? new SchematronCompilationOptions() : options.ValidateAndClone();
        long initialBytes = Encoding.UTF8.GetByteCount(schematronXml);
        if (initialBytes > opts.MaxTotalSchemaBytes)
        {
            throw new SchematronException(
                "CXML_SCH_LIMIT_SCHEMA_BYTES",
                string.Create(CultureInfo.InvariantCulture, $"Total Schematron schema bytes exceeded MaxTotalSchemaBytes ({opts.MaxTotalSchemaBytes})."));
        }
        using XmlDocument doc = ParseSchemaXml(schematronXml, opts.MaxTotalSchemaBytes);
        CompiledSchematronSchema compiled = SchematronCompiler.Compile(doc, opts, initialBytes);
        return new SchematronSchema(compiled);
    }

    /// <summary>Compiles an ISO Schematron schema from UTF-8 XML bytes.</summary>
    public static SchematronSchema Compile(ReadOnlySpan<byte> utf8Schematron, SchematronCompilationOptions? options = null)
    {
        SchematronCompilationOptions opts = options is null ? new SchematronCompilationOptions() : options.ValidateAndClone();
        if (utf8Schematron.Length > opts.MaxTotalSchemaBytes)
        {
            throw new SchematronException(
                "CXML_SCH_LIMIT_SCHEMA_BYTES",
                string.Create(CultureInfo.InvariantCulture, $"Total Schematron schema bytes exceeded MaxTotalSchemaBytes ({opts.MaxTotalSchemaBytes})."));
        }
        using XmlDocument doc = ParseSchemaXml(utf8Schematron, opts.MaxTotalSchemaBytes);
        CompiledSchematronSchema compiled = SchematronCompiler.Compile(doc, opts, utf8Schematron.Length);
        return new SchematronSchema(compiled);
    }

    /// <summary>Compiles an ISO Schematron schema from an already-parsed <see cref="XmlDocument"/>.</summary>
    public static SchematronSchema Compile(XmlDocument schematronDoc, SchematronCompilationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(schematronDoc);
        SchematronCompilationOptions opts = options is null ? new SchematronCompilationOptions() : options.ValidateAndClone();
        CompiledSchematronSchema compiled = SchematronCompiler.Compile(schematronDoc, opts, initialSchemaBytes: 0);
        return new SchematronSchema(compiled);
    }

    /// <summary>Validates an <see cref="XmlDocument"/> against this compiled ISO Schematron schema.</summary>
    public SchematronReport Validate(XmlDocument document, SchematronValidationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        SchematronValidationOptions opts = options is null ? DefaultValidationOptions : options.ValidateAndClone();
        return SchematronEvaluator.Evaluate(_compiled, document, opts);
    }

    /// <summary>Parses and validates UTF-8 XML bytes against this compiled ISO Schematron schema.</summary>
    public SchematronReport Validate(ReadOnlySpan<byte> utf8Xml, SchematronValidationOptions? options = null)
    {
        XmlDocumentOptions docOpts = options is null ? DefaultInstanceDocumentOptions : options.BuildEffectiveDocumentOptions(DefaultInstanceDocumentOptions);
        using XmlDocument doc = ParseInstanceXml(utf8Xml, docOpts);
        return Validate(doc, options);
    }

    /// <summary>Parses and validates an XML string against this compiled ISO Schematron schema.</summary>
    public SchematronReport Validate(string xml, SchematronValidationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(xml);
        XmlDocumentOptions docOpts = options is null ? DefaultInstanceDocumentOptions : options.BuildEffectiveDocumentOptions(DefaultInstanceDocumentOptions);
        using XmlDocument doc = ParseInstanceXml(xml, docOpts);
        return Validate(doc, options);
    }

    private static XmlDocument ParseSchemaXml(string xml, long maxBytes)
    {
        int cappedMax = (int)Math.Min(maxBytes, int.MaxValue);
        try
        {
            return XmlDocument.Parse(xml, new XmlDocumentOptions { MaxDocumentBytes = cappedMax });
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException or NotSupportedException or InvalidOperationException)
        {
            throw new SchematronException("CXML_SCH_XML_SYNTAX", "Malformed Schematron XML schema.", ex);
        }
    }

    private static XmlDocument ParseSchemaXml(ReadOnlySpan<byte> utf8Xml, long maxBytes)
    {
        int cappedMax = (int)Math.Min(maxBytes, int.MaxValue);
        try
        {
            return XmlDocument.Parse(utf8Xml, new XmlDocumentOptions { MaxDocumentBytes = cappedMax });
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException or NotSupportedException or InvalidOperationException)
        {
            throw new SchematronException("CXML_SCH_XML_SYNTAX", "Malformed Schematron XML schema.", ex);
        }
    }

    private static XmlDocument ParseInstanceXml(ReadOnlySpan<byte> utf8Xml, XmlDocumentOptions documentOptions)
    {
        try
        {
            return XmlDocument.Parse(utf8Xml, documentOptions);
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException or NotSupportedException or InvalidOperationException)
        {
            throw new SchematronException("CXML_SCH_XML_SYNTAX", "Malformed XML document for Schematron validation.", ex);
        }
    }

    private static XmlDocument ParseInstanceXml(string xml, XmlDocumentOptions documentOptions)
    {
        try
        {
            return XmlDocument.Parse(xml, documentOptions);
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException or NotSupportedException or InvalidOperationException)
        {
            throw new SchematronException("CXML_SCH_XML_SYNTAX", "Malformed XML document for Schematron validation.", ex);
        }
    }
}
