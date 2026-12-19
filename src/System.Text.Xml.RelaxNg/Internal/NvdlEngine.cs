using System.Buffers;
using System.Globalization;
using System.IO.Pipelines;
using System.Text.Xml.Dom;
using System.Text.Xml.RelaxNg.Nvdl;
using System.Text.Xml.Schema;
using System.Text.Xml.Schematron;

namespace System.Text.Xml.RelaxNg.Internal;

internal static class NvdlEngine
{
    private const int DefaultBufferSize = 16 * 1024;

    internal static NvdlValidationResult ValidateSpan(
        CompiledNvdlSchema schema,
        ReadOnlySpan<byte> utf8Xml,
        NvdlValidationOptions options)
    {
        if (utf8Xml.Length > options.MaxDocumentBytes)
            return LimitResult("stx-limit-max-document-bytes", string.Create(CultureInfo.InvariantCulture, $"XML document exceeded MaxDocumentBytes ({options.MaxDocumentBytes})."));
        if (options.CancellationToken.IsCancellationRequested)
            return CancelledResult();

        XmlDocument doc;
        try
        {
            int maxBytes = (int)Math.Min(options.MaxDocumentBytes, int.MaxValue);
            var readerOpts = new Utf8XmlReaderOptions
            {
                Edition = options.ReaderOptions.Edition,
                Version = options.ReaderOptions.Version,
                MaxDepth = Math.Min(options.MaxDepth, options.ReaderOptions.MaxDepth),
                MaxNameLength = options.ReaderOptions.MaxNameLength,
                MaxAttributes = options.ReaderOptions.MaxAttributes,
                MaxNamespaceDeclarations = options.ReaderOptions.MaxNamespaceDeclarations,
            };
            doc = XmlDocument.Parse(utf8Xml, new XmlDocumentOptions { MaxDocumentBytes = maxBytes, ReaderOptions = readerOpts });
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException or InvalidOperationException)
        {
            string code = ex is XmlProcessingException xpe && xpe.FailureKind == XmlProcessingFailureKind.MaxDepthExceeded
                ? "stx-limit-max-depth"
                : "xml-well-formed";
            return new NvdlValidationResult([
                new NvdlDiagnostic(RelaxNgSeverity.Error, NvdlValidatorKind.Builtin, string.Empty, code, ex.Message, 0, 0, 0, "/"),
            ], sectionsValidated: 0, truncated: true);
        }

        using (doc)
        {
            var state = new DispatchState(schema, options);
            state.ProcessElementTrigger(doc.RootElement, schema.StartMode, "/" + doc.RootElement.LocalName + "[1]", parentRelativePath: null, depth: 1);
            return state.BuildResult();
        }
    }

    internal static NvdlValidationResult ValidateStream(
        CompiledNvdlSchema schema,
        Stream utf8Xml,
        NvdlValidationOptions options)
    {
        if (options.CancellationToken.IsCancellationRequested)
            return CancelledResult();

        byte[] buffer = ArrayPool<byte>.Shared.Rent(DefaultBufferSize);
        int length = 0;
        try
        {
            while (true)
            {
                if (options.CancellationToken.IsCancellationRequested)
                    return CancelledResult();
                if (length == buffer.Length)
                {
                    if (buffer.Length >= options.MaxDocumentBytes)
                        return LimitResult("stx-limit-max-document-bytes", string.Create(CultureInfo.InvariantCulture, $"XML document exceeded MaxDocumentBytes ({options.MaxDocumentBytes})."));
                    int next = (int)Math.Min(options.MaxDocumentBytes, (long)buffer.Length * 2);
                    byte[] grown = ArrayPool<byte>.Shared.Rent(next);
                    buffer.AsSpan(0, length).CopyTo(grown);
                    ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
                    buffer = grown;
                }
                int read = utf8Xml.Read(buffer, length, buffer.Length - length);
                if (read == 0)
                    break;
                length += read;
                if (length > options.MaxDocumentBytes)
                    return LimitResult("stx-limit-max-document-bytes", string.Create(CultureInfo.InvariantCulture, $"XML document exceeded MaxDocumentBytes ({options.MaxDocumentBytes})."));
            }

            return ValidateSpan(schema, buffer.AsSpan(0, length), options);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    internal static async ValueTask<NvdlValidationResult> ValidateStreamAsync(
        CompiledNvdlSchema schema,
        Stream utf8Xml,
        NvdlValidationOptions options,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        options.CancellationToken.ThrowIfCancellationRequested();

        using var linked = cancellationToken.CanBeCanceled && options.CancellationToken.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, options.CancellationToken)
            : null;
        CancellationToken ct = linked?.Token ?? (cancellationToken.CanBeCanceled ? cancellationToken : options.CancellationToken);

        byte[] buffer = ArrayPool<byte>.Shared.Rent(DefaultBufferSize);
        int length = 0;
        try
        {
            while (true)
            {
                if (length == buffer.Length)
                {
                    if (buffer.Length >= options.MaxDocumentBytes)
                        return LimitResult("stx-limit-max-document-bytes", string.Create(CultureInfo.InvariantCulture, $"XML document exceeded MaxDocumentBytes ({options.MaxDocumentBytes})."));
                    int next = (int)Math.Min(options.MaxDocumentBytes, (long)buffer.Length * 2);
                    byte[] grown = ArrayPool<byte>.Shared.Rent(next);
                    buffer.AsSpan(0, length).CopyTo(grown);
                    ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
                    buffer = grown;
                }
                int read = await utf8Xml.ReadAsync(buffer.AsMemory(length, buffer.Length - length), ct).ConfigureAwait(false);
                if (read == 0)
                    break;
                length += read;
                if (length > options.MaxDocumentBytes)
                    return LimitResult("stx-limit-max-document-bytes", string.Create(CultureInfo.InvariantCulture, $"XML document exceeded MaxDocumentBytes ({options.MaxDocumentBytes})."));
            }

            return ValidateSpan(schema, buffer.AsSpan(0, length), options);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    internal static async ValueTask<NvdlValidationResult> ValidatePipeReaderAsync(
        CompiledNvdlSchema schema,
        PipeReader utf8Xml,
        NvdlValidationOptions options,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        options.CancellationToken.ThrowIfCancellationRequested();

        using var linked = cancellationToken.CanBeCanceled && options.CancellationToken.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, options.CancellationToken)
            : null;
        CancellationToken ct = linked?.Token ?? (cancellationToken.CanBeCanceled ? cancellationToken : options.CancellationToken);

        using var ms = new MemoryStream();
        while (true)
        {
            ReadResult result = await utf8Xml.ReadAsync(ct).ConfigureAwait(false);
            ReadOnlySequence<byte> buffer = result.Buffer;
            if (ms.Length + buffer.Length > options.MaxDocumentBytes)
            {
                utf8Xml.AdvanceTo(buffer.End);
                return LimitResult("stx-limit-max-document-bytes", string.Create(CultureInfo.InvariantCulture, $"XML document exceeded MaxDocumentBytes ({options.MaxDocumentBytes})."));
            }
            foreach (ReadOnlyMemory<byte> seg in buffer)
                ms.Write(seg.Span);
            utf8Xml.AdvanceTo(buffer.End);
            if (result.IsCompleted)
                break;
        }

        return ValidateSpan(schema, ms.GetBuffer().AsSpan(0, checked((int)ms.Length)), options);
    }

    private sealed class DispatchState(CompiledNvdlSchema schema, NvdlValidationOptions options)
    {
        private readonly CompiledNvdlSchema _schema = schema;
        private readonly NvdlValidationOptions _options = options;
        private readonly List<NvdlDiagnostic> _diagnostics = [];
        private int _sectionsValidated;
        private bool _truncated;

        internal void ProcessElementTrigger(XmlElementView sectionRoot, string modeName, string docPath, string? parentRelativePath, int depth)
        {
            if (_truncated)
                return;
            if (_options.CancellationToken.IsCancellationRequested)
            {
                Emit(RelaxNgSeverity.Error, NvdlValidatorKind.Builtin, sectionRoot.NamespaceUri, "nvdl-cancelled", "NVDL validation was cancelled.", docPath);
                _truncated = true;
                return;
            }
            if (depth > _options.MaxDepth)
            {
                Emit(RelaxNgSeverity.Error, NvdlValidatorKind.Builtin, sectionRoot.NamespaceUri, "stx-limit-max-depth", string.Create(CultureInfo.InvariantCulture, $"NVDL depth exceeded MaxDepth ({_options.MaxDepth})."), docPath);
                _truncated = true;
                return;
            }
            if (!CountSection(sectionRoot.NamespaceUri, docPath))
                return;

            CompiledNvdlRule? rule = FindRule(modeName, sectionRoot.NamespaceUri, isAttribute: false);
            if (rule is null)
            {
                // Default NVDL semantics when no rule matches: allow and recurse into child triggers
                ProcessChildrenOfSection(sectionRoot, sectionRoot.NamespaceUri, modeName, docPath, depth, suppressedNs: null);
                return;
            }

            bool dispatchedChildren = false;
            foreach (CompiledNvdlAction action in rule.Actions)
            {
                if (_truncated)
                    break;

                string nextMode = ResolveNextMode(action, parentRelativePath, modeName);

                switch (action.Kind)
                {
                    case NvdlActionKind.Reject:
                        Emit(
                            RelaxNgSeverity.Error,
                            NvdlValidatorKind.Builtin,
                            sectionRoot.NamespaceUri,
                            "nvdl-reject",
                            action.Message ?? $"Namespace '{sectionRoot.NamespaceUri}' is rejected at '{docPath}'.",
                            docPath);
                        break;

                    case NvdlActionKind.Validate:
                        ValidateElementSection(sectionRoot, nextMode, action.ContextOverrides, docPath, action.Validator!, depth, dispatchChildren: !dispatchedChildren);
                        dispatchedChildren = true;
                        break;

                    case NvdlActionKind.Allow:
                    case NvdlActionKind.Attach:
                    case NvdlActionKind.Unwrap:
                    case NvdlActionKind.AttachPlaceholder:
                        break;
                }

                // Recurse into foreign child triggers and attribute sections once for non-Validate actions.
                if (action.Kind != NvdlActionKind.Reject && !dispatchedChildren)
                {
                    ProcessChildrenOfSection(sectionRoot, sectionRoot.NamespaceUri, nextMode, docPath, depth, suppressedNs: null);
                    dispatchedChildren = true;
                }
            }
        }

        private void ValidateElementSection(
            XmlElementView sectionRoot,
            string childMode,
            NvdlContextOverride[] contextOverrides,
            string docPath,
            CompiledNvdlValidator validator,
            int depth,
            bool dispatchChildren)
        {
            var writerBuf = new ArrayBufferWriter<byte>(512);
            using (var writer = new Utf8XmlWriter(writerBuf, new XmlWriterOptions { MaxDepth = Math.Max(64, _options.MaxDepth), NamespaceMode = true, MaxNamespaceDeclarations = Math.Max(128, _options.ReaderOptions.MaxNamespaceDeclarations ?? 128) }))
            {
                WriteProjectedElement(writer, sectionRoot, sectionRoot.NamespaceUri, childMode, contextOverrides, docPath, relativePath: sectionRoot.LocalName, isSectionRoot: true, depth, dispatchChildren);
                writer.Complete();
            }

            RunValidator(validator, writerBuf.WrittenSpan, sectionRoot.NamespaceUri, docPath);
        }

        private void ProcessChildrenOfSection(
            XmlElementView el,
            string sectionNs,
            string modeName,
            string docPath,
            int depth,
            string? suppressedNs)
        {
            if (_truncated)
                return;

            DispatchAttributeSections(el, modeName, docPath);

            Dictionary<string, int>? counts = null;
            foreach (XmlElementView child in el.EnumerateElements())
            {
                if (_truncated)
                    return;

                counts ??= new Dictionary<string, int>(StringComparer.Ordinal);
                counts.TryGetValue(child.LocalName, out int prev);
                int idx = prev + 1;
                counts[child.LocalName] = idx;
                string childPath = string.Create(CultureInfo.InvariantCulture, $"{docPath}/{child.LocalName}[{idx}]");

                if (string.Equals(child.NamespaceUri, sectionNs, StringComparison.Ordinal))
                {
                    ProcessChildrenOfSection(child, sectionNs, modeName, childPath, depth + 1, suppressedNs);
                }
                else if (suppressedNs is not null && string.Equals(child.NamespaceUri, suppressedNs, StringComparison.Ordinal))
                {
                    // Child was already unwrapped into the enclosing parent section of suppressedNs; only inspect its foreign descendants.
                    ProcessChildrenOfSection(child, suppressedNs, modeName, childPath, depth + 1, suppressedNs: null);
                }
                else
                {
                    ProcessElementTrigger(child, modeName, childPath, el.LocalName, depth + 1);
                }
            }
        }

        private void WriteProjectedElement(
            Utf8XmlWriter writer,
            XmlElementView el,
            string sectionNs,
            string modeName,
            NvdlContextOverride[] contextOverrides,
            string docPath,
            string relativePath,
            bool isSectionRoot,
            int depth,
            bool dispatchChildren)
        {
            string effectiveMode = ResolveContextMode(contextOverrides, relativePath, modeName);
            string qname = el.Prefix.Length > 0 ? $"{el.Prefix}:{el.LocalName}" : el.LocalName;
            writer.StartElement(qname);

            if (isSectionRoot)
            {
                bool sawDefault = false;
                foreach (XmlNamespaceView nsView in el.EnumerateNamespaces())
                {
                    if (string.Equals(nsView.Prefix, "xml", StringComparison.Ordinal))
                        continue;
                    if (nsView.Prefix.Length == 0)
                    {
                        sawDefault = true;
                        writer.Attribute("xmlns", nsView.NamespaceUri);
                    }
                    else
                    {
                        writer.Attribute($"xmlns:{nsView.Prefix}", nsView.NamespaceUri);
                    }
                }
                if (!sawDefault && el.Prefix.Length == 0 && el.NamespaceUri.Length > 0)
                    writer.Attribute("xmlns", el.NamespaceUri);
            }
            else if (el.Prefix.Length == 0)
            {
                string parentNs = el.Parent?.NamespaceUri ?? string.Empty;
                if (!string.Equals(parentNs, el.NamespaceUri, StringComparison.Ordinal))
                    writer.Attribute("xmlns", el.NamespaceUri);
            }
            else
            {
                bool sameBinding = false;
                if (el.Parent is { } parent)
                {
                    foreach (XmlNamespaceView nsView in parent.EnumerateNamespaces())
                    {
                        if (string.Equals(nsView.Prefix, el.Prefix, StringComparison.Ordinal) &&
                            string.Equals(nsView.NamespaceUri, el.NamespaceUri, StringComparison.Ordinal))
                        {
                            sameBinding = true;
                            break;
                        }
                    }
                }
                if (!sameBinding)
                    writer.Attribute($"xmlns:{el.Prefix}", el.NamespaceUri);
            }

            // Determine which foreign attributes are attached into this section vs validated separately
            Dictionary<string, List<XmlAttributeView>>? foreignAttrs = null;
            foreach (XmlAttributeView attr in el.EnumerateAttributes())
            {
                if (attr.NamespaceUri.Length == 0 ||
                    string.Equals(attr.NamespaceUri, RelaxNgConstants.XmlNamespace, StringComparison.Ordinal))
                {
                    string aq = attr.Prefix.Length > 0 ? $"{attr.Prefix}:{attr.LocalName}" : attr.LocalName;
                    writer.Attribute(aq, attr.Value);
                }
                else
                {
                    foreignAttrs ??= new Dictionary<string, List<XmlAttributeView>>(StringComparer.Ordinal);
                    if (!foreignAttrs.TryGetValue(attr.NamespaceUri, out List<XmlAttributeView>? bucket))
                    {
                        bucket = [];
                        foreignAttrs[attr.NamespaceUri] = bucket;
                    }
                    bucket.Add(attr);
                }
            }

            if (foreignAttrs is not null)
            {
                foreach ((string attrNs, List<XmlAttributeView> attrs) in foreignAttrs)
                {
                    CompiledNvdlRule? attrRule = FindRule(effectiveMode, attrNs, isAttribute: true);
                    bool attach = false;
                    if (attrRule is not null)
                    {
                        foreach (CompiledNvdlAction a in attrRule.Actions)
                        {
                            if (a.Kind == NvdlActionKind.Attach)
                                attach = true;
                        }
                    }

                    if (attach)
                    {
                        foreach (XmlAttributeView attr in attrs)
                        {
                            string aq = attr.Prefix.Length > 0 ? $"{attr.Prefix}:{attr.LocalName}" : attr.LocalName;
                            writer.Attribute(aq, attr.Value);
                        }
                    }

                    if (dispatchChildren)
                        DispatchSingleAttributeGroup(attrNs, attrs, attrRule, effectiveMode, docPath);
                }
            }

            Dictionary<string, int>? childCounts = null;
            foreach (XmlNodeView node in el.EnumerateNodes())
            {
                switch (node.Kind)
                {
                    case XmlDomNodeKind.Text:
                    case XmlDomNodeKind.Whitespace:
                        writer.Text(node.Value);
                        break;
                    case XmlDomNodeKind.CData:
                        writer.CDataSections(node.Value);
                        break;
                    case XmlDomNodeKind.Element:
                    {
                        XmlElementView child = node.AsElement();
                        childCounts ??= new Dictionary<string, int>(StringComparer.Ordinal);
                        childCounts.TryGetValue(child.LocalName, out int prev);
                        int idx = prev + 1;
                        childCounts[child.LocalName] = idx;
                        string childPath = string.Create(CultureInfo.InvariantCulture, $"{docPath}/{child.LocalName}[{idx}]");
                        string childRel = $"{relativePath}/{child.LocalName}";

                        if (string.Equals(child.NamespaceUri, sectionNs, StringComparison.Ordinal))
                        {
                            WriteProjectedElement(writer, child, sectionNs, effectiveMode, contextOverrides, childPath, childRel, isSectionRoot: false, depth + 1, dispatchChildren);
                        }
                        else
                        {
                            HandleForeignChildInProjection(writer, child, sectionNs, effectiveMode, contextOverrides, childPath, childRel, depth + 1, dispatchChildren);
                        }
                        break;
                    }
                }
            }

            writer.EndElement();
        }

        private void HandleForeignChildInProjection(
            Utf8XmlWriter writer,
            XmlElementView child,
            string parentSectionNs,
            string modeName,
            NvdlContextOverride[] contextOverrides,
            string childPath,
            string childRel,
            int depth,
            bool dispatchChildren)
        {
            CompiledNvdlRule? rule = FindRule(modeName, child.NamespaceUri, isAttribute: false);
            bool attach = false;
            bool unwrap = false;
            bool placeholder = false;

            if (rule is not null)
            {
                foreach (CompiledNvdlAction action in rule.Actions)
                {
                    switch (action.Kind)
                    {
                        case NvdlActionKind.Attach: attach = true; break;
                        case NvdlActionKind.Unwrap: unwrap = true; break;
                        case NvdlActionKind.AttachPlaceholder: placeholder = true; break;
                    }
                }
            }

            if (attach)
            {
                WriteProjectedElement(writer, child, child.NamespaceUri, modeName, [], childPath, childRel, isSectionRoot: false, depth, dispatchChildren: false);
            }
            else if (placeholder)
            {
                writer.StartElement("nvdl:placeholder");
                writer.Attribute("xmlns:nvdl", RelaxNgConstants.NvdlInstanceNamespace);
                writer.Attribute("ns", child.NamespaceUri);
                writer.Attribute("localName", child.LocalName);
                writer.EndElement();
            }
            else if (unwrap)
            {
                foreach (XmlNodeView node in child.EnumerateNodes())
                {
                    if (node.Kind == XmlDomNodeKind.Element)
                    {
                        XmlElementView grandChild = node.AsElement();
                        if (string.Equals(grandChild.NamespaceUri, parentSectionNs, StringComparison.Ordinal))
                            WriteProjectedElement(writer, grandChild, parentSectionNs, modeName, contextOverrides, childPath + "/" + grandChild.LocalName + "[1]", childRel + "/" + grandChild.LocalName, isSectionRoot: false, depth + 1, dispatchChildren: false);
                        else
                            HandleForeignChildInProjection(writer, grandChild, parentSectionNs, modeName, contextOverrides, childPath + "/" + grandChild.LocalName + "[1]", childRel + "/" + grandChild.LocalName, depth + 1, dispatchChildren: false);
                    }
                    else if (node.Kind is XmlDomNodeKind.Text or XmlDomNodeKind.Whitespace)
                    {
                        writer.Text(node.Value);
                    }
                    else if (node.Kind == XmlDomNodeKind.CData)
                    {
                        writer.CDataSections(node.Value);
                    }
                }
            }

            if (dispatchChildren)
            {
                if (unwrap && rule is not null && rule.Actions.Length == 1 && rule.Actions[0].Kind == NvdlActionKind.Unwrap)
                {
                    if (CountSection(child.NamespaceUri, childPath))
                        ProcessChildrenOfSection(child, child.NamespaceUri, ResolveNextMode(rule.Actions[0], childRel, modeName), childPath, depth, suppressedNs: parentSectionNs);
                }
                else
                {
                    ProcessElementTrigger(child, modeName, childPath, childRel, depth);
                }
            }
        }

        private void DispatchAttributeSections(XmlElementView el, string modeName, string docPath)
        {
            Dictionary<string, List<XmlAttributeView>>? foreignAttrs = null;
            foreach (XmlAttributeView attr in el.EnumerateAttributes())
            {
                if (attr.NamespaceUri.Length == 0 ||
                    string.Equals(attr.NamespaceUri, RelaxNgConstants.XmlNamespace, StringComparison.Ordinal))
                {
                    continue;
                }
                foreignAttrs ??= new Dictionary<string, List<XmlAttributeView>>(StringComparer.Ordinal);
                if (!foreignAttrs.TryGetValue(attr.NamespaceUri, out List<XmlAttributeView>? bucket))
                {
                    bucket = [];
                    foreignAttrs[attr.NamespaceUri] = bucket;
                }
                bucket.Add(attr);
            }

            if (foreignAttrs is null)
                return;

            foreach ((string attrNs, List<XmlAttributeView> attrs) in foreignAttrs)
            {
                CompiledNvdlRule? attrRule = FindRule(modeName, attrNs, isAttribute: true);
                DispatchSingleAttributeGroup(attrNs, attrs, attrRule, modeName, docPath);
            }
        }

        private void DispatchSingleAttributeGroup(
            string attrNs,
            List<XmlAttributeView> attrs,
            CompiledNvdlRule? attrRule,
            string modeName,
            string docPath)
        {
            if (attrRule is null || _truncated)
                return;

            foreach (CompiledNvdlAction action in attrRule.Actions)
            {
                if (_truncated)
                    return;

                _ = modeName;
                if (action.Kind == NvdlActionKind.Reject)
                {
                    if (!CountSection(attrNs, docPath))
                        return;
                    Emit(
                        RelaxNgSeverity.Error,
                        NvdlValidatorKind.Builtin,
                        attrNs,
                        "nvdl-reject-attribute",
                        action.Message ?? $"Attributes in namespace '{attrNs}' are rejected at '{docPath}'.",
                        docPath);
                }
                else if (action.Kind == NvdlActionKind.Validate)
                {
                    if (!CountSection(attrNs, docPath))
                        return;
                    var buf = new ArrayBufferWriter<byte>(256);
                    using (var writer = new Utf8XmlWriter(buf, new XmlWriterOptions { MaxDepth = 64, NamespaceMode = true, MaxNamespaceDeclarations = Math.Max(128, _options.ReaderOptions.MaxNamespaceDeclarations ?? 128) }))
                    {
                        writer.StartElement("nvdl:attributes");
                        writer.Attribute("xmlns:nvdl", RelaxNgConstants.NvdlInstanceNamespace);
                        var declared = new HashSet<string>(StringComparer.Ordinal);
                        for (int i = 0; i < attrs.Count; i++)
                        {
                            XmlAttributeView a = attrs[i];
                            if (a.Prefix.Length > 0 && declared.Add(a.Prefix))
                                writer.Attribute($"xmlns:{a.Prefix}", a.NamespaceUri);
                        }
                        for (int i = 0; i < attrs.Count; i++)
                        {
                            XmlAttributeView a = attrs[i];
                            string aq = a.Prefix.Length > 0 ? $"{a.Prefix}:{a.LocalName}" : a.LocalName;
                            writer.Attribute(aq, a.Value);
                        }
                        writer.EndElement();
                        writer.Complete();
                    }
                    RunValidator(action.Validator!, buf.WrittenSpan, attrNs, docPath);
                }
            }
        }

        private void RunValidator(CompiledNvdlValidator validator, ReadOnlySpan<byte> sectionUtf8, string namespaceUri, string sectionPath)
        {
            switch (validator.Kind)
            {
                case NvdlValidatorKind.RelaxNgXml:
                case NvdlValidatorKind.RelaxNgCompact:
                {
                    RelaxNgValidationResult res = validator.RelaxNg!.Validate(sectionUtf8, new RelaxNgValidationOptions
                    {
                        MaxDepth = _options.MaxDepth,
                        MaxDocumentBytes = _options.MaxDocumentBytes,
                        MaxDiagnostics = Math.Max(1, _options.MaxDiagnostics - _diagnostics.Count),
                        CollectLineInfo = _options.CollectLineInfo,
                        ReaderOptions = _options.ReaderOptions,
                        CancellationToken = _options.CancellationToken,
                    });
                    for (int i = 0; i < res.Diagnostics.Count && !_truncated; i++)
                    {
                        RelaxNgDiagnostic d = res.Diagnostics[i];
                        Emit(d.Severity, validator.Kind, namespaceUri, d.ErrorCode.ToString(), d.Message, CombinePaths(sectionPath, d.Path), d.Line, d.Column, d.ByteOffset);
                    }
                    if (res.Truncated && _diagnostics.Count >= _options.MaxDiagnostics)
                        _truncated = true;
                    break;
                }

                case NvdlValidatorKind.XmlSchema:
                {
                    XmlSchemaValidationResult res = validator.XmlSchema!.Validate(sectionUtf8, new XmlSchemaValidationOptions
                    {
                        MaxDepth = _options.MaxDepth,
                        MaxDocumentBytes = _options.MaxDocumentBytes,
                        MaxDiagnostics = Math.Max(1, _options.MaxDiagnostics - _diagnostics.Count),
                        CollectLineInfo = _options.CollectLineInfo,
                        ReaderOptions = _options.ReaderOptions,
                    });
                    for (int i = 0; i < res.Diagnostics.Count && !_truncated; i++)
                    {
                        XmlSchemaValidationDiagnostic d = res.Diagnostics[i];
                        RelaxNgSeverity sev = d.Severity == XmlSchemaSeverity.Warning ? RelaxNgSeverity.Warning : RelaxNgSeverity.Error;
                        Emit(sev, NvdlValidatorKind.XmlSchema, namespaceUri, d.ErrorCode.ToString(), d.Message, CombinePaths(sectionPath, d.Path), d.Line, d.Column, d.ByteOffset);
                    }
                    if (res.Truncated && _diagnostics.Count >= _options.MaxDiagnostics)
                        _truncated = true;
                    break;
                }

                case NvdlValidatorKind.Schematron:
                {
                    SchematronReport report = validator.Schematron!.Validate(sectionUtf8, new SchematronValidationOptions
                    {
                        MaxFindings = Math.Max(1, _options.MaxDiagnostics - _diagnostics.Count),
                        CancellationToken = _options.CancellationToken,
                    });
                    for (int i = 0; i < report.Findings.Count && !_truncated; i++)
                    {
                        SchematronFinding f = report.Findings[i];
                        RelaxNgSeverity sev = f.Severity == SchematronSeverity.Error ? RelaxNgSeverity.Error : RelaxNgSeverity.Warning;
                        Emit(sev, NvdlValidatorKind.Schematron, namespaceUri, f.AssertionId ?? "schematron", f.Message, CombinePaths(sectionPath, f.Location), 0, 0, f.ByteOffset ?? 0);
                    }
                    if (report.Truncated && _diagnostics.Count >= _options.MaxDiagnostics)
                        _truncated = true;
                    break;
                }
            }
        }

        private CompiledNvdlRule? FindRule(string modeName, string namespaceUri, bool isAttribute)
        {
            var visited = new HashSet<string>(StringComparer.Ordinal);
            return FindRuleCore(modeName, namespaceUri, isAttribute, visited);
        }

        private CompiledNvdlRule? FindRuleCore(string modeName, string namespaceUri, bool isAttribute, HashSet<string> visited)
        {
            if (!visited.Add(modeName) || !_schema.Modes.TryGetValue(modeName, out CompiledNvdlMode? mode))
                return null;

            CompiledNvdlRule? anyMatch = null;
            for (int i = 0; i < mode.Rules.Length; i++)
            {
                CompiledNvdlRule r = mode.Rules[i];
                if (isAttribute ? !r.MatchAttributes : !r.MatchElements)
                    continue;
                if (r.IsAnyNamespace)
                    anyMatch ??= r;
                else if (string.Equals(r.NamespaceUri, namespaceUri, StringComparison.Ordinal))
                    return r;
            }

            for (int i = 0; i < mode.IncludedModes.Length; i++)
            {
                CompiledNvdlRule? incMatch = FindRuleCore(mode.IncludedModes[i], namespaceUri, isAttribute, visited);
                if (incMatch is not null && !incMatch.IsAnyNamespace)
                    return incMatch;
                anyMatch ??= incMatch;
            }

            return anyMatch;
        }

        private static string ResolveContextMode(NvdlContextOverride[] overrides, string relativePath, string currentMode)
        {
            for (int i = 0; i < overrides.Length; i++)
            {
                NvdlContextOverride ctx = overrides[i];
                if (string.Equals(ctx.Path, relativePath, StringComparison.Ordinal) ||
                    relativePath.EndsWith("/" + ctx.Path, StringComparison.Ordinal))
                {
                    return ctx.UseMode;
                }
            }
            return currentMode;
        }

        private static string ResolveNextMode(CompiledNvdlAction action, string? parentRelativePath, string currentMode)
        {
            if (parentRelativePath is not null && action.ContextOverrides.Length > 0)
            {
                for (int i = 0; i < action.ContextOverrides.Length; i++)
                {
                    NvdlContextOverride ctx = action.ContextOverrides[i];
                    if (string.Equals(ctx.Path, parentRelativePath, StringComparison.Ordinal) ||
                        parentRelativePath.EndsWith("/" + ctx.Path, StringComparison.Ordinal))
                    {
                        return ctx.UseMode;
                    }
                }
            }
            return action.UseMode ?? currentMode;
        }

        private bool CountSection(string namespaceUri, string path)
        {
            _sectionsValidated++;
            if (_sectionsValidated > _options.MaxSections)
            {
                Emit(
                    RelaxNgSeverity.Error,
                    NvdlValidatorKind.Builtin,
                    namespaceUri,
                    "stx-limit-max-sections",
                    string.Create(CultureInfo.InvariantCulture, $"NVDL section count exceeded MaxSections ({_options.MaxSections})."),
                    path);
                _truncated = true;
                return false;
            }
            return true;
        }

        private void Emit(
            RelaxNgSeverity severity,
            NvdlValidatorKind kind,
            string namespaceUri,
            string code,
            string message,
            string path,
            int line = 0,
            int column = 0,
            long byteOffset = 0)
        {
            _diagnostics.Add(new NvdlDiagnostic(severity, kind, namespaceUri, code, message, line, column, byteOffset, path));
            if (_diagnostics.Count >= _options.MaxDiagnostics)
                _truncated = true;
        }

        private static string CombinePaths(string sectionPath, string localPath)
        {
            if (string.IsNullOrEmpty(localPath) || string.Equals(localPath, "/", StringComparison.Ordinal))
                return sectionPath;
            return $"{sectionPath} :: {localPath}";
        }

        internal NvdlValidationResult BuildResult()
        {
            if (_diagnostics.Count == 0 && !_truncated)
                return new NvdlValidationResult([], _sectionsValidated, truncated: false);
            return new NvdlValidationResult(_diagnostics, _sectionsValidated, _truncated);
        }
    }

    private static NvdlValidationResult LimitResult(string code, string message) =>
        new([
            new NvdlDiagnostic(RelaxNgSeverity.Error, NvdlValidatorKind.Builtin, string.Empty, code, message, 0, 0, 0, "/"),
        ], sectionsValidated: 0, truncated: true);

    private static NvdlValidationResult CancelledResult() =>
        new([
            new NvdlDiagnostic(RelaxNgSeverity.Error, NvdlValidatorKind.Builtin, string.Empty, "nvdl-cancelled", "NVDL validation was cancelled.", 0, 0, 0, "/"),
        ], sectionsValidated: 0, truncated: true);
}
