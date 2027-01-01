using System.Globalization;
using System.Text;
using CoreXml.Dom;
using CoreXml.RelaxNg.Nvdl;
using CoreXml.Schema;
using CoreXml.Schematron;

namespace CoreXml.RelaxNg.Internal;

internal enum NvdlActionKind : byte
{
    Allow = 0,
    Reject = 1,
    Attach = 2,
    Unwrap = 3,
    AttachPlaceholder = 4,
    Validate = 5,
}

internal sealed record NvdlContextOverride(string Path, string UseMode);

internal sealed class CompiledNvdlValidator
{
    internal NvdlValidatorKind Kind { get; init; }
    internal RelaxNgSchema? RelaxNg { get; init; }
    internal XmlCompiledSchema? XmlSchema { get; init; }
    internal SchematronSchema? Schematron { get; init; }
}

internal sealed class CompiledNvdlAction
{
    internal NvdlActionKind Kind { get; init; }
    internal string? UseMode { get; init; }
    internal string? Message { get; init; }
    internal CompiledNvdlValidator? Validator { get; init; }
    internal NvdlContextOverride[] ContextOverrides { get; init; } = [];
}

internal sealed class CompiledNvdlRule
{
    internal bool IsAnyNamespace { get; init; }
    internal string NamespaceUri { get; init; } = string.Empty;
    internal bool MatchElements { get; init; }
    internal bool MatchAttributes { get; init; }
    internal CompiledNvdlAction[] Actions { get; init; } = [];
}

internal sealed class CompiledNvdlMode
{
    internal string Name { get; init; } = string.Empty;
    internal CompiledNvdlRule[] Rules { get; init; } = [];
    internal string[] IncludedModes { get; init; } = [];
}

internal sealed class CompiledNvdlSchema
{
    internal string StartMode { get; init; } = string.Empty;
    internal Dictionary<string, CompiledNvdlMode> Modes { get; init; } = [with(StringComparer.Ordinal)];
}

internal static class NvdlCompiler
{
    private const string DefaultModeName = "#default";

    internal static CompiledNvdlSchema Compile(ReadOnlySpan<byte> utf8Nvdl, NvdlCompilationOptions options)
    {
        if (utf8Nvdl.Length > options.MaxSchemaBytes)
        {
            throw new RelaxNgException(
                string.Create(CultureInfo.InvariantCulture, $"NVDL schema exceeds MaxSchemaBytes ({options.MaxSchemaBytes})."),
                RelaxNgErrorCode.LimitExceeded,
                options.BaseUri);
        }

        XmlDocument doc;
        try
        {
            int maxBytes = (int)Math.Min(options.MaxSchemaBytes, int.MaxValue);
            doc = XmlDocument.Parse(utf8Nvdl, new XmlDocumentOptions
            {
                MaxDocumentBytes = maxBytes,
                ReaderOptions = new Utf8XmlReaderOptions { MaxDepth = 256 },
            });
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException or InvalidOperationException or NotSupportedException)
        {
            throw new RelaxNgException(
                $"Invalid NVDL XML schema: {ex.Message}",
                RelaxNgErrorCode.XmlSyntaxError,
                options.BaseUri,
                innerException: ex);
        }

        using (doc)
        {
            XmlElementView root = doc.RootElement;
            if (!IsNvdl(root, "rules"))
            {
                throw new RelaxNgException(
                    $"Expected NVDL root element '{{{RelaxNgConstants.NvdlStructureNamespace}}}rules', found '{{{root.NamespaceUri}}}{root.LocalName}'.",
                    RelaxNgErrorCode.SchemaCompileError,
                    options.BaseUri);
            }

            string startMode = root.GetAttribute("startMode") ?? DefaultModeName;
            var modes = new Dictionary<string, CompiledNvdlMode>(StringComparer.Ordinal);
            var defaultRules = new List<CompiledNvdlRule>();
            int ruleCount = 0;
            long totalSchemaBytes = utf8Nvdl.Length;

            foreach (XmlElementView child in root.EnumerateElements())
            {
                if (!IsNvdl(child))
                    continue;

                if (string.Equals(child.LocalName, "mode", StringComparison.Ordinal))
                {
                    string modeName = child.GetAttribute("name") ?? DefaultModeName;
                    if (modes.Count >= options.MaxModes)
                    {
                        throw new RelaxNgException(
                            string.Create(CultureInfo.InvariantCulture, $"NVDL schema exceeded MaxModes ({options.MaxModes})."),
                            RelaxNgErrorCode.LimitExceeded,
                            options.BaseUri);
                    }
                    modes[modeName] = ParseMode(child, modeName, options, ref ruleCount, ref totalSchemaBytes);
                }
                else if (string.Equals(child.LocalName, "namespace", StringComparison.Ordinal) ||
                         string.Equals(child.LocalName, "anyNamespace", StringComparison.Ordinal))
                {
                    defaultRules.Add(ParseRule(child, options, ref ruleCount, ref totalSchemaBytes));
                }
                else if (string.Equals(child.LocalName, "trigger", StringComparison.Ordinal))
                {
                    // Trigger annotations are accepted silently
                }
                else
                {
                    throw new RelaxNgException($"Unexpected NVDL element '{child.LocalName}' inside <rules>.", RelaxNgErrorCode.SchemaCompileError, options.BaseUri);
                }
            }

            if (defaultRules.Count > 0)
            {
                if (modes.TryGetValue(DefaultModeName, out CompiledNvdlMode? existing))
                {
                    modes[DefaultModeName] = new CompiledNvdlMode
                    {
                        Name = DefaultModeName,
                        Rules = [.. existing.Rules, .. defaultRules],
                        IncludedModes = existing.IncludedModes,
                    };
                }
                else
                {
                    modes[DefaultModeName] = new CompiledNvdlMode { Name = DefaultModeName, Rules = [.. defaultRules] };
                }
            }

            if (!modes.ContainsKey(startMode))
            {
                throw new RelaxNgException(
                    $"NVDL startMode '{startMode}' is not defined.",
                    RelaxNgErrorCode.SchemaCompileError,
                    options.BaseUri);
            }

            // Validate all useMode and includedMode references
            foreach (CompiledNvdlMode mode in modes.Values)
            {
                foreach (string inc in mode.IncludedModes)
                {
                    if (!modes.ContainsKey(inc))
                        throw new RelaxNgException($"NVDL mode '{mode.Name}' references undefined included mode '{inc}'.", RelaxNgErrorCode.SchemaCompileError, options.BaseUri);
                }
                foreach (CompiledNvdlRule rule in mode.Rules)
                {
                    foreach (CompiledNvdlAction action in rule.Actions)
                    {
                        if (action.UseMode is not null && !modes.ContainsKey(action.UseMode))
                            throw new RelaxNgException($"NVDL action references undefined useMode '{action.UseMode}'.", RelaxNgErrorCode.SchemaCompileError, options.BaseUri);
                        foreach (NvdlContextOverride ctx in action.ContextOverrides)
                        {
                            if (!modes.ContainsKey(ctx.UseMode))
                                throw new RelaxNgException($"NVDL <context> references undefined useMode '{ctx.UseMode}'.", RelaxNgErrorCode.SchemaCompileError, options.BaseUri);
                        }
                    }
                }
            }

            return new CompiledNvdlSchema { StartMode = startMode, Modes = modes };
        }
    }

    private static CompiledNvdlMode ParseMode(XmlElementView el, string name, NvdlCompilationOptions options, ref int ruleCount, ref long totalSchemaBytes)
    {
        var rules = new List<CompiledNvdlRule>();
        var included = new List<string>();
        foreach (XmlElementView child in el.EnumerateElements())
        {
            if (!IsNvdl(child))
                continue;
            if (string.Equals(child.LocalName, "namespace", StringComparison.Ordinal) ||
                string.Equals(child.LocalName, "anyNamespace", StringComparison.Ordinal))
            {
                rules.Add(ParseRule(child, options, ref ruleCount, ref totalSchemaBytes));
            }
            else if (string.Equals(child.LocalName, "includedMode", StringComparison.Ordinal))
            {
                string? incName = child.GetAttribute("name");
                if (string.IsNullOrEmpty(incName))
                    throw new RelaxNgException("NVDL <includedMode> requires a 'name' attribute.", RelaxNgErrorCode.SchemaCompileError, options.BaseUri);
                included.Add(incName);
            }
            else
            {
                throw new RelaxNgException($"Unexpected NVDL element '{child.LocalName}' inside <mode>.", RelaxNgErrorCode.SchemaCompileError, options.BaseUri);
            }
        }
        return new CompiledNvdlMode { Name = name, Rules = [.. rules], IncludedModes = [.. included] };
    }

    private static CompiledNvdlRule ParseRule(XmlElementView el, NvdlCompilationOptions options, ref int ruleCount, ref long totalSchemaBytes)
    {
        ruleCount++;
        if (ruleCount > options.MaxRules)
        {
            throw new RelaxNgException(
                string.Create(CultureInfo.InvariantCulture, $"NVDL schema exceeded MaxRules ({options.MaxRules})."),
                RelaxNgErrorCode.LimitExceeded,
                options.BaseUri);
        }

        bool isAny = string.Equals(el.LocalName, "anyNamespace", StringComparison.Ordinal);
        string ns = isAny ? string.Empty : (el.GetAttribute("ns") ?? string.Empty);
        string matchAttr = el.GetAttribute("match") ?? "elements";
        bool matchElements = false;
        bool matchAttributes = false;
        foreach (string part in matchAttr.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (string.Equals(part, "elements", StringComparison.Ordinal))
                matchElements = true;
            else if (string.Equals(part, "attributes", StringComparison.Ordinal))
                matchAttributes = true;
            else
                throw new RelaxNgException($"Invalid NVDL match token '{part}'.", RelaxNgErrorCode.SchemaCompileError, options.BaseUri);
        }
        if (!matchElements && !matchAttributes)
            matchElements = true;

        var actions = new List<CompiledNvdlAction>();
        foreach (XmlElementView child in el.EnumerateElements())
        {
            if (!IsNvdl(child))
                continue;
            actions.Add(ParseAction(child, options, ref totalSchemaBytes));
        }

        return new CompiledNvdlRule
        {
            IsAnyNamespace = isAny,
            NamespaceUri = ns,
            MatchElements = matchElements,
            MatchAttributes = matchAttributes,
            Actions = [.. actions],
        };
    }

    private static CompiledNvdlAction ParseAction(XmlElementView el, NvdlCompilationOptions options, ref long totalSchemaBytes)
    {
        NvdlActionKind kind = el.LocalName switch
        {
            "allow" => NvdlActionKind.Allow,
            "reject" => NvdlActionKind.Reject,
            "attach" => NvdlActionKind.Attach,
            "unwrap" => NvdlActionKind.Unwrap,
            "attachPlaceholder" => NvdlActionKind.AttachPlaceholder,
            "validate" => NvdlActionKind.Validate,
            _ => throw new RelaxNgException($"Unknown NVDL action element '{el.LocalName}'.", RelaxNgErrorCode.SchemaCompileError, options.BaseUri),
        };

        string? useMode = el.GetAttribute("useMode");
        string? message = null;
        var contexts = new List<NvdlContextOverride>();
        XmlElementView? inlineSchema = null;

        foreach (XmlElementView child in el.EnumerateElements())
        {
            if (!IsNvdl(child))
                continue;
            switch (child.LocalName)
            {
                case "message":
                    message = child.GetInnerText();
                    break;
                case "context":
                {
                    string? path = child.GetAttribute("path");
                    string? ctxMode = child.GetAttribute("useMode");
                    if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(ctxMode))
                        throw new RelaxNgException("NVDL <context> requires both 'path' and 'useMode' attributes.", RelaxNgErrorCode.SchemaCompileError, options.BaseUri);
                    contexts.Add(new NvdlContextOverride(path, ctxMode));
                    break;
                }
                case "option":
                {
                    string? mustSupport = child.GetAttribute("mustSupport");
                    if (string.Equals(mustSupport, "true", StringComparison.OrdinalIgnoreCase))
                        throw new RelaxNgException($"Unsupported NVDL required option '{child.GetAttribute("name")}'.", RelaxNgErrorCode.SchemaCompileError, options.BaseUri);
                    break;
                }
                case "schema":
                    inlineSchema = child;
                    break;
            }
        }

        CompiledNvdlValidator? validator = null;
        if (kind == NvdlActionKind.Validate)
            validator = CompileValidator(el, inlineSchema, options, ref totalSchemaBytes);

        return new CompiledNvdlAction
        {
            Kind = kind,
            UseMode = useMode,
            Message = message,
            Validator = validator,
            ContextOverrides = [.. contexts],
        };
    }

    private static CompiledNvdlValidator CompileValidator(XmlElementView validateEl, XmlElementView? inlineSchema, NvdlCompilationOptions options, ref long totalSchemaBytes)
    {
        string? schemaHref = validateEl.GetAttribute("schema");
        string? schemaType = validateEl.GetAttribute("schemaType");

        ReadOnlyMemory<byte> schemaBytes;
        string? effectiveUri = options.BaseUri;
        string? inlineRootNs = null;

        if (inlineSchema.HasValue)
        {
            long remaining = options.MaxSchemaBytes - totalSchemaBytes;
            if (remaining <= 0)
            {
                throw new RelaxNgException(
                    string.Create(CultureInfo.InvariantCulture, $"Cumulative NVDL schema bytes exceeded MaxSchemaBytes ({options.MaxSchemaBytes})."),
                    RelaxNgErrorCode.LimitExceeded,
                    options.BaseUri);
            }

            XmlElementView? embeddedRoot = null;
            foreach (XmlElementView c in inlineSchema.Value.EnumerateElements())
            {
                embeddedRoot = c;
                break;
            }
            if (embeddedRoot.HasValue)
            {
                inlineRootNs = embeddedRoot.Value.NamespaceUri;
                schemaBytes = SerializeElementUtf8(embeddedRoot.Value, includeNamespaceDecls: true, remaining);
            }
            else
            {
                try
                {
                    string inlineText = inlineSchema.Value.GetInnerText();
                    Encoding strictUtf8 = XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf8);
                    if (inlineText.Length > remaining || strictUtf8.GetByteCount(inlineText) > remaining)
                    {
                        throw new RelaxNgException(
                            string.Create(CultureInfo.InvariantCulture, $"Cumulative NVDL schema bytes exceeded MaxSchemaBytes ({options.MaxSchemaBytes})."),
                            RelaxNgErrorCode.LimitExceeded,
                            options.BaseUri);
                    }

                    schemaBytes = strictUtf8.GetBytes(inlineText);
                }
                catch (EncoderFallbackException ex)
                {
                    throw new RelaxNgException(
                        $"Invalid UTF-16 surrogate in inline NVDL schema: {ex.Message}",
                        RelaxNgErrorCode.XmlSyntaxError,
                        options.BaseUri,
                        innerException: ex);
                }
            }

            totalSchemaBytes += schemaBytes.Length;
            if (totalSchemaBytes > options.MaxSchemaBytes)
            {
                throw new RelaxNgException(
                    string.Create(CultureInfo.InvariantCulture, $"Cumulative NVDL schema bytes exceeded MaxSchemaBytes ({options.MaxSchemaBytes})."),
                    RelaxNgErrorCode.LimitExceeded,
                    options.BaseUri);
            }
        }
        else if (!string.IsNullOrEmpty(schemaHref))
        {
            if (options.ResourceResolver is null)
            {
                throw new RelaxNgException(
                    $"Cannot resolve NVDL schema '{schemaHref}': ResourceResolver is not configured (fail-closed).",
                    RelaxNgErrorCode.UnresolvedResource,
                    options.BaseUri);
            }
            ReadOnlyMemory<byte>? resolved = options.ResourceResolver.ResolveResource(schemaHref, options.BaseUri);
            if (!resolved.HasValue)
            {
                throw new RelaxNgException(
                    $"NVDL schema '{schemaHref}' could not be resolved by ResourceResolver.",
                    RelaxNgErrorCode.UnresolvedResource,
                    options.BaseUri);
            }
            totalSchemaBytes += resolved.Value.Length;
            if (totalSchemaBytes > options.MaxSchemaBytes)
            {
                throw new RelaxNgException(
                    string.Create(CultureInfo.InvariantCulture, $"Cumulative NVDL schema bytes exceeded MaxSchemaBytes ({options.MaxSchemaBytes}) while loading '{schemaHref}'."),
                    RelaxNgErrorCode.LimitExceeded,
                    options.BaseUri);
            }
            schemaBytes = resolved.Value;
            effectiveUri = RelaxNgXmlTextHelpers.ResolveEffectiveUri(schemaHref, options.BaseUri);
        }
        else
        {
            throw new RelaxNgException("NVDL <validate> requires either a 'schema' attribute or an inline <schema> child element.", RelaxNgErrorCode.SchemaCompileError, options.BaseUri);
        }

        long remainingSchemaBudget = Math.Max(1L, options.MaxSchemaBytes - (totalSchemaBytes - schemaBytes.Length));
        NvdlValidatorKind kind = DetermineValidatorKind(schemaType, schemaHref, inlineRootNs, schemaBytes.Span, remainingSchemaBudget);
        switch (kind)
        {
            case NvdlValidatorKind.RelaxNgXml:
            case NvdlValidatorKind.RelaxNgCompact:
            {
                var rngOpts = CloneRngOptions(options.RelaxNgOptions, options.ResourceResolver, effectiveUri, remainingSchemaBudget);
                RelaxNgSchema schema = kind == NvdlValidatorKind.RelaxNgCompact
                    ? RelaxNgSchema.CompileCompact(schemaBytes.Span, rngOpts)
                    : RelaxNgSchema.CompileXml(schemaBytes.Span, rngOpts);
                return new CompiledNvdlValidator { Kind = kind, RelaxNg = schema };
            }
            case NvdlValidatorKind.XmlSchema:
            {
                var xsdOpts = CloneXsdOptions(options.XsdOptions, options.ResourceResolver, effectiveUri, remainingSchemaBudget);
                try
                {
                    XmlCompiledSchema xsd = XmlCompiledSchema.Compile(schemaBytes.Span, xsdOpts);
                    return new CompiledNvdlValidator { Kind = kind, XmlSchema = xsd };
                }
                catch (XmlSchemaException ex)
                {
                    RelaxNgErrorCode code = ex.ErrorCode == XmlSchemaErrorCode.LimitExceeded
                        ? RelaxNgErrorCode.LimitExceeded
                        : ex.ErrorCode == XmlSchemaErrorCode.XmlSyntaxError
                            ? RelaxNgErrorCode.XmlSyntaxError
                            : RelaxNgErrorCode.SchemaCompileError;
                    throw new RelaxNgException($"Failed to compile NVDL XSD validator: {ex.Message}", code, effectiveUri, innerException: ex);
                }
            }
            case NvdlValidatorKind.Schematron:
            {
                var schOpts = CloneSchematronOptions(options.SchematronOptions, options.ResourceResolver, effectiveUri, remainingSchemaBudget);
                try
                {
                    SchematronSchema sch = SchematronSchema.Compile(schemaBytes.Span, schOpts);
                    return new CompiledNvdlValidator { Kind = kind, Schematron = sch };
                }
                catch (SchematronException ex)
                {
                    RelaxNgErrorCode code = ex.FailureCode.Contains("LIMIT", StringComparison.Ordinal)
                        ? RelaxNgErrorCode.LimitExceeded
                        : ex.FailureCode.Contains("XML_SYNTAX", StringComparison.Ordinal)
                            ? RelaxNgErrorCode.XmlSyntaxError
                            : RelaxNgErrorCode.SchemaCompileError;
                    throw new RelaxNgException($"Failed to compile NVDL Schematron validator: {ex.Message}", code, effectiveUri, innerException: ex);
                }
            }
            default:
                throw new RelaxNgException($"Unsupported NVDL validator kind '{kind}'.", RelaxNgErrorCode.SchemaCompileError, options.BaseUri);
        }
    }

    private static NvdlValidatorKind DetermineValidatorKind(string? schemaType, string? href, string? inlineRootNs, ReadOnlySpan<byte> bytes, long maxSchemaBytes)
    {
        if (!string.IsNullOrWhiteSpace(schemaType))
        {
            string norm = schemaType.Trim();
            if (string.Equals(norm, "application/relax-ng-compact-syntax", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(norm, "relaxng-compact", StringComparison.OrdinalIgnoreCase))
            {
                return NvdlValidatorKind.RelaxNgCompact;
            }
            if (string.Equals(norm, RelaxNgConstants.StructureNamespace, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(norm, "application/relax-ng-xml", StringComparison.OrdinalIgnoreCase))
            {
                return NvdlValidatorKind.RelaxNgXml;
            }
            if (string.Equals(norm, RelaxNgConstants.XsdSchemaNamespace, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(norm, "application/xsd+xml", StringComparison.OrdinalIgnoreCase))
            {
                return NvdlValidatorKind.XmlSchema;
            }
            if (string.Equals(norm, RelaxNgConstants.SchematronNamespace, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(norm, "application/schematron+xml", StringComparison.OrdinalIgnoreCase))
            {
                return NvdlValidatorKind.Schematron;
            }
            if (!string.Equals(norm, "application/xml", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(norm, "text/xml", StringComparison.OrdinalIgnoreCase))
            {
                throw new RelaxNgException($"Unsupported NVDL schemaType '{schemaType}'.", RelaxNgErrorCode.SchemaCompileError);
            }
        }

        if (inlineRootNs is not null)
        {
            if (string.Equals(inlineRootNs, RelaxNgConstants.StructureNamespace, StringComparison.Ordinal))
                return NvdlValidatorKind.RelaxNgXml;
            if (string.Equals(inlineRootNs, RelaxNgConstants.XsdSchemaNamespace, StringComparison.Ordinal))
                return NvdlValidatorKind.XmlSchema;
            if (string.Equals(inlineRootNs, RelaxNgConstants.SchematronNamespace, StringComparison.Ordinal))
                return NvdlValidatorKind.Schematron;
        }

        if (!string.IsNullOrEmpty(href))
        {
            if (href.EndsWith(".rnc", StringComparison.OrdinalIgnoreCase))
                return NvdlValidatorKind.RelaxNgCompact;
            if (href.EndsWith(".rng", StringComparison.OrdinalIgnoreCase))
                return NvdlValidatorKind.RelaxNgXml;
            if (href.EndsWith(".xsd", StringComparison.OrdinalIgnoreCase))
                return NvdlValidatorKind.XmlSchema;
            if (href.EndsWith(".sch", StringComparison.OrdinalIgnoreCase))
                return NvdlValidatorKind.Schematron;
        }

        // Sniff XML vs compact or root namespace
        ReadOnlySpan<byte> trimmed = bytes;
        if (trimmed.Length >= 3 && trimmed[0] == 0xEF && trimmed[1] == 0xBB && trimmed[2] == 0xBF)
            trimmed = trimmed[3..];
        int i = 0;
        while (i < trimmed.Length && trimmed[i] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            i++;
        if (i < trimmed.Length && trimmed[i] != (byte)'<')
            return NvdlValidatorKind.RelaxNgCompact;

        try
        {
            using XmlDocument sniff = XmlDocument.Parse(bytes, new XmlDocumentOptions { MaxDocumentBytes = (int)Math.Min(maxSchemaBytes, int.MaxValue) });
            string ns = sniff.RootElement.NamespaceUri;
            if (string.Equals(ns, RelaxNgConstants.XsdSchemaNamespace, StringComparison.Ordinal))
                return NvdlValidatorKind.XmlSchema;
            if (string.Equals(ns, RelaxNgConstants.SchematronNamespace, StringComparison.Ordinal))
                return NvdlValidatorKind.Schematron;
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException or InvalidOperationException or NotSupportedException)
        {
            // Fall through to RELAX NG XML which will report the syntax error cleanly
        }

        return NvdlValidatorKind.RelaxNgXml;
    }

    internal static byte[] SerializeElementUtf8(XmlElementView el, bool includeNamespaceDecls, long maxBytes)
    {
        int cappedMax = (int)Math.Min(Math.Max(maxBytes, 1L), Array.MaxLength);
        using var writerBuf = new XmlPooledBufferWriter(
            initialCapacity: Math.Min(512, cappedMax),
            zeroBuffersOnDispose: true,
            maxBytes: cappedMax);
        try
        {
            using var writer = new Utf8XmlWriter(writerBuf, new XmlWriterOptions { MaxDepth = 512, NamespaceMode = true, MaxNamespaceDeclarations = 128 });
            WriteElement(writer, el, includeNamespaceDecls, isRoot: true);
            writer.Complete();
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded)
        {
            throw new RelaxNgException(
                string.Create(CultureInfo.InvariantCulture, $"Inline NVDL schema exceeded MaxSchemaBytes ({maxBytes})."),
                RelaxNgErrorCode.LimitExceeded,
                innerException: ex);
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException or InvalidOperationException)
        {
            throw new RelaxNgException(
                $"Failed to serialize inline NVDL schema: {ex.Message}",
                RelaxNgErrorCode.SchemaCompileError,
                innerException: ex);
        }

        if (writerBuf.WrittenCount > maxBytes)
        {
            throw new RelaxNgException(
                string.Create(CultureInfo.InvariantCulture, $"Inline NVDL schema exceeded MaxSchemaBytes ({maxBytes})."),
                RelaxNgErrorCode.LimitExceeded);
        }
        return writerBuf.WrittenSpan.ToArray();
    }

    private static void WriteElement(Utf8XmlWriter writer, XmlElementView el, bool includeNamespaceDecls, bool isRoot)
    {
        string qname = el.Prefix.Length > 0 ? $"{el.Prefix}:{el.LocalName}" : el.LocalName;
        writer.StartElement(qname);
        if (isRoot && includeNamespaceDecls)
        {
            foreach (XmlNamespaceView nsView in el.EnumerateNamespaces())
            {
                if (string.Equals(nsView.Prefix, "xml", StringComparison.Ordinal))
                    continue;
                if (nsView.Prefix.Length == 0)
                    writer.Attribute("xmlns", nsView.NamespaceUri);
                else
                    writer.Attribute($"xmlns:{nsView.Prefix}", nsView.NamespaceUri);
            }
        }
        else if (el.Parent is { } parent)
        {
            var parentMap = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (XmlNamespaceView pNs in parent.EnumerateNamespaces())
                parentMap[pNs.Prefix] = pNs.NamespaceUri;

            foreach (XmlNamespaceView nsView in el.EnumerateNamespaces())
            {
                if (string.Equals(nsView.Prefix, "xml", StringComparison.Ordinal))
                    continue;
                if (!parentMap.TryGetValue(nsView.Prefix, out string? prevUri) ||
                    !string.Equals(prevUri, nsView.NamespaceUri, StringComparison.Ordinal))
                {
                    if (nsView.Prefix.Length == 0)
                        writer.Attribute("xmlns", nsView.NamespaceUri);
                    else
                        writer.Attribute($"xmlns:{nsView.Prefix}", nsView.NamespaceUri);
                }
            }
        }

        foreach (XmlAttributeView attr in el.EnumerateAttributes())
        {
            string aq = attr.Prefix.Length > 0 ? $"{attr.Prefix}:{attr.LocalName}" : attr.LocalName;
            writer.Attribute(aq, attr.Value);
        }

        foreach (XmlNodeView node in el.EnumerateNodes())
        {
            switch (node.Kind)
            {
                case XmlDomNodeKind.Element:
                    WriteElement(writer, node.AsElement(), includeNamespaceDecls: false, isRoot: false);
                    break;
                case XmlDomNodeKind.Text:
                case XmlDomNodeKind.Whitespace:
                    writer.Text(node.Value);
                    break;
                case XmlDomNodeKind.CData:
                    writer.CDataSections(node.Value);
                    break;
            }
        }

        writer.EndElement();
    }

    private static RelaxNgCompilationOptions CloneRngOptions(
        RelaxNgCompilationOptions src,
        IRelaxNgResourceResolver? nvdlResolver,
        string? effectiveUri,
        long maxSchemaBytes) => new()
        {
            ResourceResolver = src.ResourceResolver ?? nvdlResolver,
            BaseUri = effectiveUri ?? src.BaseUri,
            MaxSchemaBytes = Math.Min(src.MaxSchemaBytes, maxSchemaBytes),
            MaxIncludeDepth = src.MaxIncludeDepth,
            MaxIncludeDocuments = src.MaxIncludeDocuments,
            MaxPatterns = src.MaxPatterns,
            MaxRecursionDepth = src.MaxRecursionDepth,
            MaxPatternExpansionSteps = src.MaxPatternExpansionSteps,
            MaxRegexPatternLength = src.MaxRegexPatternLength,
            RegexMatchTimeout = src.RegexMatchTimeout,
            DetectAmbiguity = src.DetectAmbiguity,
        };

    private static XmlSchemaCompilationOptions CloneXsdOptions(
        XmlSchemaCompilationOptions src,
        IRelaxNgResourceResolver? nvdlResolver,
        string? effectiveUri,
        long maxSchemaBytes) => new()
        {
            Resolver = src.Resolver ?? (nvdlResolver is null ? null : new XsdResolverAdapter(nvdlResolver, effectiveUri)),
            MaxSchemaDocuments = src.MaxSchemaDocuments,
            MaxSchemaBytes = Math.Min(src.MaxSchemaBytes, maxSchemaBytes),
            MaxIncludeDepth = src.MaxIncludeDepth,
            MaxComponents = src.MaxComponents,
            MaxCompilationDepth = src.MaxCompilationDepth,
            MaxParticles = src.MaxParticles,
            MaxPatternLength = src.MaxPatternLength,
            RegexMatchTimeout = src.RegexMatchTimeout,
            EnforceUniqueParticleAttribution = src.EnforceUniqueParticleAttribution,
        };

    private static SchematronCompilationOptions CloneSchematronOptions(
        SchematronCompilationOptions src,
        IRelaxNgResourceResolver? nvdlResolver,
        string? effectiveUri,
        long maxSchemaBytes) => new()
        {
            IncludeResolver = src.IncludeResolver ?? (nvdlResolver is null ? null : new SchematronResolverAdapter(nvdlResolver, effectiveUri)),
            MaxIncludeDepth = src.MaxIncludeDepth,
            MaxPatterns = src.MaxPatterns,
            MaxRules = src.MaxRules,
            MaxAssertions = src.MaxAssertions,
            MaxAbstractExpansionDepth = src.MaxAbstractExpansionDepth,
            MaxTotalSchemaBytes = Math.Min(src.MaxTotalSchemaBytes, maxSchemaBytes),
            XPathOptions = src.XPathOptions,
            QueryBinding = src.QueryBinding,
        };

    private static bool IsNvdl(XmlElementView el) =>
        string.Equals(el.NamespaceUri, RelaxNgConstants.NvdlStructureNamespace, StringComparison.Ordinal);

    private static bool IsNvdl(XmlElementView el, string localName) =>
        IsNvdl(el) && string.Equals(el.LocalName, localName, StringComparison.Ordinal);

    private sealed class XsdResolverAdapter(IRelaxNgResourceResolver inner, string? baseUri) : IXmlSchemaResolver
    {
        public ReadOnlyMemory<byte>? ResolveSchema(string? targetNamespace, string? schemaLocation) =>
            string.IsNullOrEmpty(schemaLocation) ? null : inner.ResolveResource(schemaLocation, baseUri);
    }

    private sealed class SchematronResolverAdapter(IRelaxNgResourceResolver inner, string? baseUri) : ISchematronIncludeResolver
    {
        public ReadOnlyMemory<byte>? ResolveInclude(string href) =>
            inner.ResolveResource(href, baseUri);
    }
}
