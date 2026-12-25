using System.Globalization;
using System.IO.Pipelines;
using System.Text;
using CoreXml.RelaxNg.Internal;
using CoreXml.Schema;
using CoreXml.Schematron;

namespace CoreXml.RelaxNg.Nvdl;

/// <summary>Identifies the validator engine executing an NVDL validation rule or emitting a diagnostic.</summary>
public enum NvdlValidatorKind
{
    /// <summary>RELAX NG XML syntax (<c>.rng</c>).</summary>
    RelaxNgXml = 0,

    /// <summary>RELAX NG Compact syntax (<c>.rnc</c>).</summary>
    RelaxNgCompact = 1,

    /// <summary>W3C XML Schema 1.0 (<c>.xsd</c>).</summary>
    XmlSchema = 2,

    /// <summary>ISO Schematron (<c>.sch</c>).</summary>
    Schematron = 3,

    /// <summary>Built-in NVDL rule (for example <c>reject</c>, limits, or cancellation).</summary>
    Builtin = 4,
}

/// <summary>Options controlling secure-by-default ISO/IEC 19757-4 NVDL schema compilation.</summary>
public sealed class NvdlCompilationOptions
{
    /// <summary>Gets or sets the optional explicit resolver for referenced sub-schemas. Defaults to <see langword="null"/> (fail-closed).</summary>
    public IRelaxNgResourceResolver? ResourceResolver { get; set; }

    /// <summary>Gets or sets the logical base URI of the entry NVDL script.</summary>
    public string? BaseUri { get; set; }

    /// <summary>Gets or sets compilation options forwarded to RELAX NG sub-schemas.</summary>
    public RelaxNgCompilationOptions RelaxNgOptions { get; set; } = new();

    /// <summary>Gets or sets compilation options forwarded to XSD 1.0 sub-schemas.</summary>
    public XmlSchemaCompilationOptions XsdOptions { get; set; } = new();

    /// <summary>Gets or sets compilation options forwarded to ISO Schematron sub-schemas.</summary>
    public SchematronCompilationOptions SchematronOptions { get; set; } = new();

    /// <summary>Gets or sets the maximum number of <c>&lt;mode&gt;</c> elements allowed. Default: <c>128</c>.</summary>
    public int MaxModes { get; set; } = 128;

    /// <summary>Gets or sets the maximum number of namespace rules allowed across all modes. Default: <c>1,024</c>.</summary>
    public int MaxRules { get; set; } = 1_024;

    /// <summary>Gets or sets the maximum UTF-8 bytes allowed for the NVDL script or any referenced schema. Default: <c>16 MiB</c>.</summary>
    public long MaxSchemaBytes { get; set; } = 16L * 1024 * 1024;

    internal NvdlCompilationOptions ValidateAndClone()
    {
        if (MaxModes < 1) throw new InvalidOperationException("MaxModes must be at least 1.");
        if (MaxRules < 1) throw new InvalidOperationException("MaxRules must be at least 1.");
        if (MaxSchemaBytes < 1) throw new InvalidOperationException("MaxSchemaBytes must be at least 1.");

        return new NvdlCompilationOptions
        {
            ResourceResolver = ResourceResolver,
            BaseUri = BaseUri,
            RelaxNgOptions = RelaxNgOptions ?? new RelaxNgCompilationOptions(),
            XsdOptions = XsdOptions ?? new XmlSchemaCompilationOptions(),
            SchematronOptions = SchematronOptions ?? new SchematronCompilationOptions(),
            MaxModes = MaxModes,
            MaxRules = MaxRules,
            MaxSchemaBytes = MaxSchemaBytes,
        };
    }
}

/// <summary>Options controlling bounded multi-namespace NVDL validation execution.</summary>
public sealed class NvdlValidationOptions
{
    /// <summary>Gets or sets the maximum UTF-8 document byte length. Default: <c>64 MiB</c>.</summary>
    public long MaxDocumentBytes { get; set; } = 64L * 1024 * 1024;

    /// <summary>Gets or sets the maximum element nesting depth. Default: <c>256</c>.</summary>
    public int MaxDepth { get; set; } = 256;

    /// <summary>Gets or sets the maximum number of namespace sections dispatched. Default: <c>4,096</c>.</summary>
    public int MaxSections { get; set; } = 4_096;

    /// <summary>Gets or sets the maximum number of diagnostics collected before truncating. Default: <c>64</c>.</summary>
    public int MaxDiagnostics { get; set; } = 64;

    /// <summary>Gets or sets whether sub-validators compute 1-based line and column info. Default: <see langword="true"/>.</summary>
    public bool CollectLineInfo { get; set; } = true;

    /// <summary>Gets or sets the underlying <see cref="Utf8XmlReaderOptions"/>.</summary>
    public Utf8XmlReaderOptions ReaderOptions { get; set; } = new() { MaxDepth = 256 };

    /// <summary>Gets or sets the cancellation token checked between sections and during validation.</summary>
    public CancellationToken CancellationToken { get; set; }

    internal NvdlValidationOptions ValidateAndClone()
    {
        if (MaxDocumentBytes < 1) throw new InvalidOperationException("MaxDocumentBytes must be at least 1.");
        if (MaxDepth is < 1 or > 1024) throw new InvalidOperationException("MaxDepth must be between 1 and 1024.");
        if (MaxSections < 1) throw new InvalidOperationException("MaxSections must be at least 1.");
        if (MaxDiagnostics < 1) throw new InvalidOperationException("MaxDiagnostics must be at least 1.");

        return new NvdlValidationOptions
        {
            MaxDocumentBytes = MaxDocumentBytes,
            MaxDepth = MaxDepth,
            MaxSections = MaxSections,
            MaxDiagnostics = MaxDiagnostics,
            CollectLineInfo = CollectLineInfo,
            ReaderOptions = ReaderOptions,
            CancellationToken = CancellationToken,
        };
    }
}

/// <summary>Structured multi-namespace diagnostic emitted by NVDL dispatch.</summary>
public sealed class NvdlDiagnostic
{
    /// <summary>Initializes a new <see cref="NvdlDiagnostic"/>.</summary>
    public NvdlDiagnostic(
        RelaxNgSeverity severity,
        NvdlValidatorKind validatorKind,
        string namespaceUri,
        string code,
        string message,
        int line,
        int column,
        long byteOffset,
        string path)
    {
        ArgumentNullException.ThrowIfNull(namespaceUri);
        ArgumentNullException.ThrowIfNull(code);
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(path);
        Severity = severity;
        ValidatorKind = validatorKind;
        NamespaceUri = namespaceUri;
        Code = code;
        Message = message;
        Line = line;
        Column = column;
        ByteOffset = byteOffset;
        Path = path;
    }

    /// <summary>Gets the diagnostic severity.</summary>
    public RelaxNgSeverity Severity { get; }

    /// <summary>Gets the validator kind that produced this diagnostic.</summary>
    public NvdlValidatorKind ValidatorKind { get; }

    /// <summary>Gets the namespace URI of the validated section.</summary>
    public string NamespaceUri { get; }

    /// <summary>Gets the error or rule code emitted by the validator.</summary>
    public string Code { get; }

    /// <summary>Gets the human-readable diagnostic message.</summary>
    public string Message { get; }

    /// <summary>Gets the 1-based line number within the dispatched section, or <c>0</c> if unavailable.</summary>
    public int Line { get; }

    /// <summary>Gets the 1-based column number within the dispatched section, or <c>0</c> if unavailable.</summary>
    public int Column { get; }

    /// <summary>Gets the 0-based byte offset within the dispatched section, or <c>0</c> if unavailable.</summary>
    public long ByteOffset { get; }

    /// <summary>Gets the compound-document path localizing the failing section and element.</summary>
    public string Path { get; }

    /// <inheritdoc/>
    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"[{Severity} {ValidatorKind} {Code}] {{{NamespaceUri}}} {Path}: {Message}");
}

/// <summary>Result of validating a compound XML document against a compiled <see cref="NvdlSchema"/>.</summary>
public sealed class NvdlValidationResult
{
    /// <summary>Gets a shared singleton representing a valid document with zero diagnostics.</summary>
    public static NvdlValidationResult Valid { get; } = new([], sectionsValidated: 0, truncated: false);

    /// <summary>Initializes a new <see cref="NvdlValidationResult"/>.</summary>
    public NvdlValidationResult(IReadOnlyList<NvdlDiagnostic> diagnostics, int sectionsValidated, bool truncated = false)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        Diagnostics = diagnostics;
        SectionsValidated = sectionsValidated;
        Truncated = truncated;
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

    /// <summary>Gets a value indicating whether zero error diagnostics occurred and dispatch was not truncated.</summary>
    public bool IsValid { get; }

    /// <summary>Gets a value indicating whether dispatch stopped early due to a limit, cancellation, or error budget.</summary>
    public bool Truncated { get; }

    /// <summary>Gets the number of namespace sections dispatched or inspected.</summary>
    public int SectionsValidated { get; }

    /// <summary>Gets all diagnostics emitted across all validators and namespaces.</summary>
    public IReadOnlyList<NvdlDiagnostic> Diagnostics { get; }
}

/// <summary>
/// Immutable, thread-safe compiled ISO/IEC 19757-4 NVDL schema dispatching compound XML namespace sections
/// simultaneously to RELAX NG (<c>.rng</c>/<c>.rnc</c>), W3C XSD 1.0, and ISO Schematron.
/// </summary>
public sealed class NvdlSchema
{
    private static readonly NvdlValidationOptions DefaultValidationOptions = new();
    private readonly CompiledNvdlSchema _compiled;

    internal NvdlSchema(CompiledNvdlSchema compiled) => _compiled = compiled;

    /// <summary>Gets the number of compiled modes in this NVDL schema.</summary>
    public int ModeCount => _compiled.Modes.Count;

    /// <summary>Gets the name of the starting dispatch mode.</summary>
    public string StartMode => _compiled.StartMode;

    /// <summary>Compiles an NVDL XML script string.</summary>
    public static NvdlSchema Compile(string nvdlXml, NvdlCompilationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(nvdlXml);
        NvdlCompilationOptions opts = options is null ? new NvdlCompilationOptions() : options.ValidateAndClone();
        if (nvdlXml.Length > 0 && nvdlXml[0] == '\uFEFF')
        {
            throw new RelaxNgException(
                "Invalid NVDL XML schema: Leading U+FEFF (BOM) is not permitted in a string XML input.",
                RelaxNgErrorCode.XmlSyntaxError,
                opts.BaseUri);
        }
        byte[] utf8;
        try
        {
            utf8 = XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf8).GetBytes(nvdlXml);
        }
        catch (EncoderFallbackException ex)
        {
            throw new RelaxNgException(
                $"Invalid NVDL XML schema: {ex.Message}",
                RelaxNgErrorCode.XmlSyntaxError,
                opts.BaseUri,
                innerException: ex);
        }

        return new NvdlSchema(NvdlCompiler.Compile(utf8, opts));
    }

    /// <summary>Compiles a UTF-8 NVDL XML script span.</summary>
    public static NvdlSchema Compile(ReadOnlySpan<byte> utf8NvdlXml, NvdlCompilationOptions? options = null)
    {
        NvdlCompilationOptions opts = options is null ? new NvdlCompilationOptions() : options.ValidateAndClone();
        return new NvdlSchema(NvdlCompiler.Compile(utf8NvdlXml, opts));
    }

    /// <summary>Validates a UTF-8 compound XML byte span against this compiled NVDL schema.</summary>
    public NvdlValidationResult Validate(ReadOnlySpan<byte> utf8Xml, NvdlValidationOptions? options = null)
    {
        NvdlValidationOptions opts = options is null ? DefaultValidationOptions : options.ValidateAndClone();
        return NvdlEngine.ValidateSpan(_compiled, utf8Xml, opts);
    }

    /// <summary>Validates a UTF-8 compound XML memory buffer against this compiled NVDL schema.</summary>
    public NvdlValidationResult Validate(ReadOnlyMemory<byte> utf8Xml, NvdlValidationOptions? options = null)
    {
        NvdlValidationOptions opts = options is null ? DefaultValidationOptions : options.ValidateAndClone();
        return NvdlEngine.ValidateSpan(_compiled, utf8Xml.Span, opts);
    }

    /// <summary>Validates a compound XML string against this compiled NVDL schema.</summary>
    public NvdlValidationResult Validate(string xml, NvdlValidationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(xml);
        NvdlValidationOptions opts = options is null ? DefaultValidationOptions : options.ValidateAndClone();
        if (xml.Length > opts.MaxDocumentBytes)
        {
            return new NvdlValidationResult([
                new NvdlDiagnostic(
                    RelaxNgSeverity.Error,
                    NvdlValidatorKind.Builtin,
                    string.Empty,
                    "stx-limit-max-document-bytes",
                    string.Create(CultureInfo.InvariantCulture, $"XML document exceeded MaxDocumentBytes ({opts.MaxDocumentBytes})."),
                    0, 0, 0, "/"),
            ], sectionsValidated: 0, truncated: true);
        }

        if (opts.CancellationToken.IsCancellationRequested)
        {
            return new NvdlValidationResult([
                new NvdlDiagnostic(RelaxNgSeverity.Error, NvdlValidatorKind.Builtin, string.Empty, "nvdl-cancelled", "NVDL validation was cancelled.", 0, 0, 0, "/"),
            ], sectionsValidated: 0, truncated: true);
        }

        if (xml.Length > 0 && xml[0] == '\uFEFF')
        {
            return new NvdlValidationResult([
                new NvdlDiagnostic(RelaxNgSeverity.Error, NvdlValidatorKind.Builtin, string.Empty, "xml-well-formed", "Leading U+FEFF (BOM) is not permitted in a string XML input.", 0, 0, 0, "/"),
            ], sectionsValidated: 0, truncated: true);
        }

        byte[] utf8;
        try
        {
            utf8 = XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf8).GetBytes(xml);
        }
        catch (EncoderFallbackException)
        {
            return new NvdlValidationResult([
                new NvdlDiagnostic(RelaxNgSeverity.Error, NvdlValidatorKind.Builtin, string.Empty, "xml-well-formed", "Invalid UTF-16 surrogate in XML input.", 0, 0, 0, "/"),
            ], sectionsValidated: 0, truncated: true);
        }

        return NvdlEngine.ValidateSpan(_compiled, utf8, opts);
    }

    /// <summary>Validates a UTF-8 compound XML <see cref="Stream"/> without closing it.</summary>
    public NvdlValidationResult Validate(Stream utf8Xml, NvdlValidationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        NvdlValidationOptions opts = options is null ? DefaultValidationOptions : options.ValidateAndClone();
        return NvdlEngine.ValidateStream(_compiled, utf8Xml, opts);
    }

    /// <summary>Asynchronously validates a UTF-8 compound XML <see cref="Stream"/> without closing it. Cancelling <paramref name="cancellationToken"/> throws <see cref="OperationCanceledException"/>; cancelling <see cref="NvdlValidationOptions.CancellationToken"/> returns a truncated cancelled result.</summary>
    public ValueTask<NvdlValidationResult> ValidateAsync(
        Stream utf8Xml,
        NvdlValidationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        NvdlValidationOptions opts = options is null ? DefaultValidationOptions : options.ValidateAndClone();
        return NvdlEngine.ValidateStreamAsync(_compiled, utf8Xml, opts, cancellationToken);
    }

    /// <summary>Asynchronously validates a UTF-8 compound XML <see cref="PipeReader"/> without completing it. Cancelling <paramref name="cancellationToken"/> throws <see cref="OperationCanceledException"/>; cancelling <see cref="NvdlValidationOptions.CancellationToken"/> returns a truncated cancelled result.</summary>
    public ValueTask<NvdlValidationResult> ValidateAsync(
        PipeReader utf8Xml,
        NvdlValidationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        NvdlValidationOptions opts = options is null ? DefaultValidationOptions : options.ValidateAndClone();
        return NvdlEngine.ValidatePipeReaderAsync(_compiled, utf8Xml, opts, cancellationToken);
    }
}

/// <summary>Static entry points for dispatching compound XML documents against a compiled <see cref="NvdlSchema"/>.</summary>
public static class NvdlDispatcher
{
    /// <summary>Validates a UTF-8 compound XML byte span against <paramref name="schema"/>.</summary>
    public static NvdlValidationResult Validate(NvdlSchema schema, ReadOnlySpan<byte> utf8Xml, NvdlValidationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(schema);
        return schema.Validate(utf8Xml, options);
    }

    /// <summary>Validates a compound XML string against <paramref name="schema"/>.</summary>
    public static NvdlValidationResult Validate(NvdlSchema schema, string xml, NvdlValidationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(xml);
        return schema.Validate(xml, options);
    }

    /// <summary>Validates a UTF-8 compound XML <see cref="Stream"/> against <paramref name="schema"/> without closing it.</summary>
    public static NvdlValidationResult Validate(NvdlSchema schema, Stream utf8Xml, NvdlValidationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(utf8Xml);
        return schema.Validate(utf8Xml, options);
    }

    /// <summary>Asynchronously validates a UTF-8 compound XML <see cref="Stream"/> against <paramref name="schema"/> without closing it.</summary>
    public static ValueTask<NvdlValidationResult> ValidateAsync(
        NvdlSchema schema,
        Stream utf8Xml,
        NvdlValidationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(utf8Xml);
        return schema.ValidateAsync(utf8Xml, options, cancellationToken);
    }

    /// <summary>Asynchronously validates a UTF-8 compound XML <see cref="PipeReader"/> against <paramref name="schema"/> without completing it.</summary>
    public static ValueTask<NvdlValidationResult> ValidateAsync(
        NvdlSchema schema,
        PipeReader utf8Xml,
        NvdlValidationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(utf8Xml);
        return schema.ValidateAsync(utf8Xml, options, cancellationToken);
    }
}
