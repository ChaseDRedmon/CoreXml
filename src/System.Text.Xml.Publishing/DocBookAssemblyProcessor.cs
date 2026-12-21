using System.Text.Xml.Catalogs;
using System.Text.Xml.Dom;
using System.Text.Xml.RelaxNg;
using System.Text.Xml.RelaxNg.Nvdl;
using System.Text.Xml.XInclude;

namespace System.Text.Xml.Publishing;

/// <summary>Options controlling offline DocBook 5.1 / 5.2 XInclude expansion and RELAX NG / NVDL validation.</summary>
public sealed class DocBookProcessOptions
{
    /// <summary>Gets or sets the base URI passed to <see cref="XmlIncludeProcessor"/>. Defaults to <c>"docbook.xml"</c>.</summary>
    public string BaseUri { get; set; } = "docbook.xml";

    /// <summary>Gets or sets the maximum XInclude nesting depth. Defaults to <c>16</c>.</summary>
    public int MaxIncludeDepth { get; set; } = 16;

    /// <summary>Gets or sets the maximum number of included documents. Defaults to <c>256</c>.</summary>
    public int MaxIncludedDocuments { get; set; } = 256;

    /// <summary>Gets or sets the maximum output bytes after XInclude expansion. Defaults to 16 MiB.</summary>
    public long MaxOutputBytes { get; set; } = 16 * 1024 * 1024;

    /// <summary>Gets or sets an optional caller-supplied RELAX NG schema (defaults to built-in minimal clean-room DocBook 5.1/5.2 core schema).</summary>
    public RelaxNgSchema? RelaxNgSchema { get; set; }

    /// <summary>Gets or sets an optional caller-supplied NVDL schema to run alongside or instead of RELAX NG.</summary>
    public NvdlSchema? NvdlSchema { get; set; }

    /// <summary>Gets or sets whether DocBook <c>assembly</c> <c>resourceref</c> integrity and cycles are validated. Defaults to <see langword="true"/>.</summary>
    public bool ValidateAssemblyReferences { get; set; } = true;
}

/// <summary>Result produced by <see cref="DocBookAssemblyProcessor"/>.</summary>
public sealed class DocBookProcessResult
{
    /// <summary>Initializes a new <see cref="DocBookProcessResult"/>.</summary>
    public DocBookProcessResult(
        byte[] expandedUtf8Bytes,
        RelaxNgValidationResult? relaxNgResult,
        NvdlValidationResult? nvdlResult,
        IReadOnlyList<PublishingDiagnostic> diagnostics)
    {
        ExpandedUtf8Bytes = expandedUtf8Bytes;
        RelaxNgResult = relaxNgResult;
        NvdlResult = nvdlResult;
        Diagnostics = diagnostics;

        bool hasError = false;
        for (int i = 0; i < diagnostics.Count; i++)
        {
            if (diagnostics[i].Severity == PublishingDiagnosticSeverity.Error)
            {
                hasError = true;
                break;
            }
        }

        IsValid = !hasError
            && (relaxNgResult is null || relaxNgResult.IsValid)
            && (nvdlResult is null || nvdlResult.IsValid);
    }

    /// <summary>Gets a value indicating whether expansion, assembly checks, and RELAX NG / NVDL validation all passed.</summary>
    public bool IsValid { get; }

    /// <summary>Gets the UTF-8 XML bytes produced after offline XInclude expansion.</summary>
    public byte[] ExpandedUtf8Bytes { get; }

    /// <summary>Gets the RELAX NG validation result, if executed.</summary>
    public RelaxNgValidationResult? RelaxNgResult { get; }

    /// <summary>Gets the NVDL validation result, if executed.</summary>
    public NvdlValidationResult? NvdlResult { get; }

    /// <summary>Gets all diagnostics emitted during assembly resolution and validation.</summary>
    public IReadOnlyList<PublishingDiagnostic> Diagnostics { get; }
}

/// <summary>
/// Offline DocBook 5.1 / 5.2 processor combining catalog-jailed XInclude expansion
/// (<see cref="CatalogIncludeResolver"/> + <see cref="XmlIncludeProcessor"/>),
/// assembly <c>&lt;resources&gt;</c>/<c>&lt;module&gt;</c> validation, and RELAX NG / NVDL validation
/// via <see cref="System.Text.Xml.RelaxNg"/>.
/// </summary>
public static class DocBookAssemblyProcessor
{
    /// <summary>DocBook 5.x XML namespace URI.</summary>
    public const string DocBookNamespace = "http://docbook.org/ns/docbook";

    /// <summary>Minimal clean-room synthetic RELAX NG Compact schema covering core DocBook 5.1/5.2 elements and assemblies.</summary>
    public const string MinimalDocBookCompactSchema = """
        default namespace = "http://docbook.org/ns/docbook"
        namespace xml = "http://www.w3.org/XML/1998/namespace"
        namespace xlink = "http://www.w3.org/1999/xlink"

        start = book | article | chapter | section | assembly

        commonAttrs =
          attribute xml:id { text }?,
          attribute xml:lang { text }?,
          attribute xml:base { text }?,
          attribute version { text }?,
          attribute role { text }?

        book = element book { commonAttrs, info?, title?, (chapter | section | para)* }
        article = element article { commonAttrs, info?, title?, (section | para)* }
        chapter = element chapter { commonAttrs, info?, title?, (section | para)* }
        section = element section { commonAttrs, info?, title?, (section | para)* }
        info = element info { commonAttrs, (title | element author { text } | element subtitle { text } | element pubdate { text })* }
        title = element title { commonAttrs, text }
        para = element para { commonAttrs, (text | element emphasis { text } | element link { attribute xlink:href { text }, text })* }

        assembly = element assembly { commonAttrs, resources*, structure+ }
        resources = element resources {
          commonAttrs,
          element resource {
            commonAttrs,
            attribute fileref { text }?,
            attribute description { text }?,
            text
          }*
        }
        structure = element structure {
          commonAttrs,
          attribute resourceref { text }?,
          module+
        }
        module = element module {
          commonAttrs,
          attribute resourceref { text }?,
          attribute renderas { text }?,
          module*
        }
        """;

    private static readonly Lazy<RelaxNgSchema> s_defaultSchema = new(
        static () => RelaxNgSchema.CompileCompact(MinimalDocBookCompactSchema),
        LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>Gets the compiled minimal clean-room DocBook 5.1/5.2 RELAX NG schema.</summary>
    public static RelaxNgSchema DefaultRelaxNgSchema => s_defaultSchema.Value;

    /// <summary>
    /// Expands XInclude directives strictly offline through <paramref name="includeResolver"/>,
    /// checks DocBook assembly reference integrity (when root is <c>assembly</c>), and validates with
    /// RELAX NG and/or NVDL.
    /// </summary>
    public static DocBookProcessResult Process(
        ReadOnlySpan<byte> utf8Xml,
        CatalogIncludeResolver includeResolver,
        DocBookProcessOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(includeResolver);
        DocBookProcessOptions opts = options ?? new DocBookProcessOptions();
        var diagnostics = new List<PublishingDiagnostic>();

        var includeOptions = new XmlIncludeOptions
        {
            BaseUri = opts.BaseUri,
            Resolver = includeResolver,
            MaxIncludeDepth = opts.MaxIncludeDepth,
            MaxIncludedDocuments = opts.MaxIncludedDocuments,
            MaxOutputBytes = opts.MaxOutputBytes,
            FixupBaseUris = true,
            FixupLanguage = true,
        };

        byte[] expanded;
        try
        {
            expanded = XmlIncludeProcessor.ProcessToUtf8Bytes(utf8Xml, includeOptions);
        }
        catch (XmlProcessingException ex)
        {
            PublishingFailureKind fk = ex.Message.Contains("DTD", StringComparison.OrdinalIgnoreCase)
                || ex.Message.Contains("DOCTYPE", StringComparison.OrdinalIgnoreCase)
                ? PublishingFailureKind.DtdProhibited
                : PublishingFailureKind.InvalidXml;
            throw new PublishingException(fk, $"DocBook XInclude processing failed: {ex.Message}", opts.BaseUri, ex);
        }
        catch (FormatException ex)
        {
            PublishingFailureKind fk = ex.Message.Contains("DTD", StringComparison.OrdinalIgnoreCase)
                || ex.Message.Contains("DOCTYPE", StringComparison.OrdinalIgnoreCase)
                ? PublishingFailureKind.DtdProhibited
                : PublishingFailureKind.InvalidXml;
            throw new PublishingException(fk, $"DocBook XInclude processing failed: {ex.Message}", opts.BaseUri, ex);
        }
        catch (InvalidOperationException ex)
        {
            throw new PublishingException(PublishingFailureKind.UnresolvedReference, $"DocBook XInclude processing rejected input: {ex.Message}", opts.BaseUri, ex);
        }
        catch (XmlCatalogException ex)
        {
            PublishingFailureKind fk = ex.FailureKind switch
            {
                XmlCatalogFailureKind.NetworkSchemeProhibited => PublishingFailureKind.NetworkSchemeProhibited,
                XmlCatalogFailureKind.PathTraversal or XmlCatalogFailureKind.SymlinkEscape or XmlCatalogFailureKind.UncPathProhibited => PublishingFailureKind.PathTraversal,
                XmlCatalogFailureKind.DtdProhibited => PublishingFailureKind.DtdProhibited,
                _ => PublishingFailureKind.UnresolvedReference,
            };
            throw new PublishingException(fk, ex.Message, opts.BaseUri, ex);
        }

        if (opts.ValidateAssemblyReferences)
        {
            using XmlDocument doc = XmlDocument.Parse(expanded, new Utf8XmlReaderOptions(), (int)Math.Min(opts.MaxOutputBytes, int.MaxValue));
            if (doc.RootElement.NamespaceUriEquals(DocBookNamespace) && doc.RootElement.LocalNameEquals("assembly"u8))
            {
                ValidateAssembly(doc.RootElement, opts.BaseUri, includeResolver.Resolver, diagnostics);
            }
        }

        RelaxNgValidationResult? rngResult = null;
        if (opts.RelaxNgSchema is not null || opts.NvdlSchema is null)
        {
            RelaxNgSchema rngSchema = opts.RelaxNgSchema ?? DefaultRelaxNgSchema;
            rngResult = rngSchema.Validate(expanded);
            for (int i = 0; i < rngResult.Diagnostics.Count; i++)
            {
                RelaxNgDiagnostic d = rngResult.Diagnostics[i];
                diagnostics.Add(new PublishingDiagnostic(
                    d.Severity == RelaxNgSeverity.Error ? PublishingDiagnosticSeverity.Error : PublishingDiagnosticSeverity.Warning,
                    $"DOCBOOK_RNG_{d.ErrorCode}",
                    d.Message,
                    d.Path));
            }
        }

        NvdlValidationResult? nvdlResult = null;
        if (opts.NvdlSchema is not null)
        {
            nvdlResult = opts.NvdlSchema.Validate(expanded);
            for (int i = 0; i < nvdlResult.Diagnostics.Count; i++)
            {
                NvdlDiagnostic d = nvdlResult.Diagnostics[i];
                diagnostics.Add(new PublishingDiagnostic(
                    d.Severity == RelaxNgSeverity.Error ? PublishingDiagnosticSeverity.Error : PublishingDiagnosticSeverity.Warning,
                    $"DOCBOOK_NVDL_{d.Code}",
                    d.Message,
                    d.Path));
            }
        }

        return new DocBookProcessResult(expanded, rngResult, nvdlResult, diagnostics);
    }

    private static void ValidateAssembly(
        XmlElementView assemblyRoot,
        string baseUri,
        CatalogRestrictedResolver resolver,
        List<PublishingDiagnostic> diagnostics)
    {
        var resourceIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (XmlElementView resourcesEl in assemblyRoot.EnumerateElements("resources", DocBookNamespace))
        {
            foreach (XmlElementView res in resourcesEl.EnumerateElements("resource", DocBookNamespace))
            {
                string? id = res.GetAttribute("id", "http://www.w3.org/XML/1998/namespace");
                if (string.IsNullOrWhiteSpace(id))
                {
                    diagnostics.Add(new PublishingDiagnostic(PublishingDiagnosticSeverity.Error, "DOCBOOK_ASSEMBLY_MISSING_ID", "Assembly <resource> is missing xml:id."));
                    continue;
                }

                if (!resourceIds.Add(id))
                {
                    diagnostics.Add(new PublishingDiagnostic(PublishingDiagnosticSeverity.Error, "DOCBOOK_ASSEMBLY_DUPLICATE_ID", $"Duplicate assembly resource xml:id '{id}'.", id));
                }

                string? fileref = res.GetAttribute("fileref");
                if (!string.IsNullOrWhiteSpace(fileref))
                {
                    if (!PublishingPathGuard.TryResolveVirtualReference(baseUri, fileref, 1024, out string? norm, out _, out string? err, out PublishingFailureKind fk))
                    {
                        diagnostics.Add(new PublishingDiagnostic(PublishingDiagnosticSeverity.Error, $"DOCBOOK_ASSEMBLY_{fk}", $"Invalid resource fileref '{fileref}': {err}", id));
                        continue;
                    }

                    try
                    {
                        if (resolver.ResolveUriOrSystemBytes(norm, out _, out _) != CatalogResolutionStatus.Resolved)
                        {
                            diagnostics.Add(new PublishingDiagnostic(PublishingDiagnosticSeverity.Error, "DOCBOOK_ASSEMBLY_MISSING_RESOURCE", $"Assembly resource '{id}' fileref '{fileref}' could not be resolved offline.", id));
                        }
                    }
                    catch (XmlCatalogException ex)
                    {
                        PublishingFailureKind catFk = ex.FailureKind switch
                        {
                            XmlCatalogFailureKind.NetworkSchemeProhibited => PublishingFailureKind.NetworkSchemeProhibited,
                            XmlCatalogFailureKind.PathTraversal or XmlCatalogFailureKind.SymlinkEscape or XmlCatalogFailureKind.UncPathProhibited => PublishingFailureKind.PathTraversal,
                            XmlCatalogFailureKind.DtdProhibited => PublishingFailureKind.DtdProhibited,
                            _ => PublishingFailureKind.UnresolvedReference,
                        };
                        diagnostics.Add(new PublishingDiagnostic(PublishingDiagnosticSeverity.Error, $"DOCBOOK_ASSEMBLY_{catFk}", $"Assembly resource '{id}' fileref '{fileref}' rejected: {ex.Message}", id));
                    }
                }
            }
        }

        foreach (XmlElementView structure in assemblyRoot.EnumerateElements("structure", DocBookNamespace))
        {
            ValidateModuleRefs(structure, resourceIds, activeStack: new HashSet<string>(StringComparer.Ordinal), depth: 0, diagnostics);
        }
    }

    private static void ValidateModuleRefs(
        XmlElementView parent,
        HashSet<string> resourceIds,
        HashSet<string> activeStack,
        int depth,
        List<PublishingDiagnostic> diagnostics)
    {
        if (depth > 64)
        {
            diagnostics.Add(new PublishingDiagnostic(PublishingDiagnosticSeverity.Error, "DOCBOOK_ASSEMBLY_DEPTH", "Assembly <module> nesting exceeded depth 64."));
            return;
        }

        string? resRef = parent.GetAttribute("resourceref");
        bool pushed = false;
        if (!string.IsNullOrWhiteSpace(resRef))
        {
            if (!resourceIds.Contains(resRef))
            {
                diagnostics.Add(new PublishingDiagnostic(PublishingDiagnosticSeverity.Error, "DOCBOOK_ASSEMBLY_UNKNOWN_REF", $"Assembly resourceref '{resRef}' does not match any declared <resource xml:id>.", resRef));
            }
            else if (!activeStack.Add(resRef))
            {
                diagnostics.Add(new PublishingDiagnostic(PublishingDiagnosticSeverity.Error, "DOCBOOK_ASSEMBLY_CYCLE", $"Cyclic assembly resourceref involving '{resRef}'.", resRef));
                return;
            }
            else
            {
                pushed = true;
            }
        }

        try
        {
            foreach (XmlElementView module in parent.EnumerateElements("module", DocBookNamespace))
            {
                ValidateModuleRefs(module, resourceIds, activeStack, depth + 1, diagnostics);
            }
        }
        finally
        {
            if (pushed)
                activeStack.Remove(resRef!);
        }
    }
}
