using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;

namespace CoreXml;

/// <summary>Checks all consumed candidate nodes, including skipped subtrees and converter reads.</summary>
internal sealed partial class DepthLimitedXmlReader : CoreXmlReader
{
    private readonly Internal.Reader.StandardXmlReader inner;
    private readonly int maxDepth;
    internal int ConfiguredMaxDepth => maxDepth;
    private readonly bool trustedDtdSubset;
    private readonly bool _normalizeParserFailures;
    private readonly CoreXmlReaderSettings _candidateSettings;
    private ExceptionDispatchInfo? _failure;
    private int _failureLineNumber, _failureLinePosition;
    private XmlDtdMetadata? _dtdMetadata;
    private List<XmlDtdProcessingInstruction>? _dtdInstructions;

    // Factories pass the same frozen policy used to construct the candidate parser.
    internal DepthLimitedXmlReader(Internal.Reader.StandardXmlReader candidate, XmlSerializerOptions options, bool normalizeParserFailures = false)
    {
        inner = candidate;
        maxDepth = options.MaxDepth;
        trustedDtdSubset = options.AllowDtd;
        _normalizeParserFailures = normalizeParserFailures;
        if (trustedDtdSubset)
            candidate.ObserveDtdProcessingInstructions((target, data, location) =>
                (_dtdInstructions ??= new()).Add(new(target, data, location.BaseUri, location.Line, location.Column)));
        _candidateSettings = new CoreXmlReaderSettings(options.XmlEdition, options.AllowDtd,
            options.MaxDepth, options.MaxCharactersInDocument, options.MaxCharactersFromEntities,
            maxEntityDepth: 64, maxContentModelDepth: 64, eventObservation: candidate.EventObservation,
            xmlVersion: options.XmlVersion);
    }

    // Called only before the actual public byte/decoded factory publishes this facade.
    // Keep physical admission inside the same callback/failure boundary as later reads.
    internal void PrimeDecodedInput()
    {
        CheckFactoryOperationPending();
        ThrowIfFailed();
        if (!_normalizeParserFailures)
            throw new InvalidOperationException("Initial fill requires the public decoded reader facade.");
        _factoryOperationPending = true;
        try
        {
            inner.PrimeDecodedInput(allowDtd: trustedDtdSubset, allowXml11: inner.Input.Xml11);
            ThrowIfFailed();
        }
        catch (Exception error)
        {
            ThrowIfFailed();
            CaptureFailureLocation(error);
            _failure ??= CaptureFailure(error);
            _failure.Throw();
            throw;
        }
        finally { _factoryOperationPending = false; }
    }

    // A private whole-document consumer, not a new reader mode or serializer path.
    // Every parse step goes through this same public event facade and its failure boundary.
    internal XmlDtdValidationResult ValidateInternalDtd()
    {
        if (!_normalizeParserFailures || !trustedDtdSubset || !EventObservation)
            throw new InvalidOperationException("Internal-DTD validation requires the public candidate event facade.");
        var candidate = inner;
        candidate.EnableDtdValidationObservation();
        PrimeDecodedInput();
        Internal.Reader.DtdContentValidator? content = null;
        Internal.Reader.DtdAttributeValidator? attributes = null;
        (string Rule, string Message, Internal.Reader.SourceLocation Location)? first = null;
        string? documentTypeName = null;
        bool contentAvailable = true;
        bool attributeValuesAvailable = true;
        while (Read())
        {
            var location = candidate.ValidationLocation;
            if (NodeType == CoreXmlNodeType.DocumentType)
            {
                documentTypeName = Name;
                var model = candidate.Dtd!; // Published together with the actual DOCTYPE event.
                content = new(model, documentTypeName, candidate.Standalone == true);
                attributes = new(model, candidate.Standalone == true, candidate.StandaloneEntityOriginChecks,
                    fourthEdition: candidate.Input.FourthEdition);
            }
            else if (NodeType == CoreXmlNodeType.EntityReference)
            {
                // An actual missing-declaration event, never inferred replacement text.
                // Unknown replacement content could satisfy a later child sequence or IDREF.
                // Stop those observations/reconciliation, but keep parsing to true EOF.
                if (candidate.UnresolvedReference is { } reference &&
                    candidate.Dtd is { } model && !model.Entities.ContainsKey((reference.Name, false)))
                    first ??= ("EntityDeclared", "Content contains an undeclared entity reference.", reference.Location);
                contentAvailable = false;
            }
            else if (contentAvailable && content is not null && attributes is not null)
            {
                switch (NodeType)
                {
                    case CoreXmlNodeType.Element:
                        content.ObserveElement(Name, IsEmptyElement, location);
                        // Empty starts close themselves in the content helper. Attributes
                        // use actual event navigation/default flags, never GetAttribute/Value.
                        attributes.ObserveElement(this, candidate);
                        break;
                    case CoreXmlNodeType.EndElement:
                        content.ObserveEndElement(Name, location);
                        break;
                    case CoreXmlNodeType.Text:
                    case CoreXmlNodeType.Whitespace:
                    case CoreXmlNodeType.SignificantWhitespace:
                    case CoreXmlNodeType.CDATA:
                    case CoreXmlNodeType.Comment:
                    case CoreXmlNodeType.ProcessingInstruction:
                        content.ObserveContent(NodeType, Value, location, XmlSpace,
                            candidate.FirstChildrenContentViolation is null && !candidate.ChildrenContentEvidenceIncomplete);
                        break;
                }
            }
            RetainDiagnostics();
            // A helper can stop on its own evidence/work ceiling before navigating
            // attributes. Still inspect actual missing-reference events, even after
            // unknown content; never flatten a value or infer a replacement.
            if (NodeType == CoreXmlNodeType.Element &&
                (!contentAvailable || attributes is not { IsComplete: true }))
            {
                try
                {
                    for (int i = 0; i < AttributeCount; i++)
                    {
                        MoveToAttribute(i);
                        while (ReadAttributeValue())
                        {
                            if (NodeType != CoreXmlNodeType.EntityReference) continue;
                            attributeValuesAvailable = false;
                            if (candidate.UnresolvedReference is { } reference &&
                                candidate.Dtd is { } model && !model.Entities.ContainsKey((reference.Name, false)))
                                first ??= ("EntityDeclared", "An attribute contains an undeclared entity reference.", reference.Location);
                        }
                    }
                }
                finally { MoveToElement(); }
            }
        }
        // Read=false is not itself EOF (a faulted facade also returns false).
        ThrowIfFailed();
        bool eof = EOF && ReadState == CoreXmlReadState.EndOfFile;
        if (eof && contentAvailable)
        {
            content?.Finish();
            attributes?.Finish();
        }
        RetainDiagnostics();
        bool complete = eof && documentTypeName is not null && contentAvailable && attributeValuesAvailable &&
            !candidate.ChildrenContentEvidenceIncomplete && content is { IsComplete: true } &&
            attributes is { IsComplete: true };
        return new XmlDtdValidationResult(eof, complete, documentTypeName, candidate.Standalone, first,
            DtdMetadata, attributes?.EntityUses ?? Array.Empty<XmlDtdEntityUse>(),
            complete && first is null && attributes is { IsEntityUseComplete: true },
            content?.ElementContentWhitespace ?? Array.Empty<XmlDtdWhitespace>(),
            complete && first is null && content is { IsWhitespaceComplete: true });

        void RetainDiagnostics()
        {
            // Deterministic observation order: declarations/ordinary content, attributes,
            // then parser-site E15. This is not a source-position sort across entities.
            if (first is null && candidate.FirstEmptyElementReferenceViolation is { } emptyViolation)
                first = ("ElementValid", "An EMPTY element cannot contain entity references.", emptyViolation);
            first ??= content?.FirstDiagnostic;
            if (first is null && attributes?.FirstDiagnostic is { } attribute)
                first = (attribute.Rule.Replace(" ", "", StringComparison.Ordinal), attribute.Message, attribute.Location);
            if (candidate.FirstChildrenContentViolation is { } violation)
                first ??= ("ElementValid", "A children content model contains character data from a reference, non-whitespace text or CDATA.", violation.Location);
        }
    }

    public override CoreXmlReaderSettings Settings => _candidateSettings;

    public override XmlDtdMetadata? DtdMetadata
    {
        get
        {
            CheckFactoryObservationPending();
            ThrowIfFailed();
            if (ReadState == CoreXmlReadState.Closed || inner.Dtd is not { } model) return null;
            // Only after successful DOCTYPE publication. No later subset dispatch can
            // mutate this list; the parser's existing character budgets bound retention.
            return _dtdMetadata ??= new XmlDtdMetadata(model,
                _dtdInstructions is { } instructions ? instructions.AsReadOnly() : Array.Empty<XmlDtdProcessingInstruction>());
        }
    }

    // DTD chunking remains excluded. Candidate chunks copy already materialized values.
    private bool FactoryValueChunks => !trustedDtdSubset;
    private bool _factoryOperationPending;
    private bool _published;

    private void CheckFactoryOperationPending()
    {
        if (!_factoryOperationPending) return;
        // A QName callback's consuming reentry must reach the candidate fence first.
        CheckCandidateNavigation();
        var error = new InvalidOperationException("Nested reads are not supported while a candidate reader operation is pending.");
        _failure ??= ExceptionDispatchInfo.Capture(error);
        _failure.Throw();
    }

    public override bool CanReadValueChunk => FactoryValueChunks;

    // Candidate values are fully materialized: this operation does no I/O.
    public override Task<int> ReadValueChunkAsync(char[] buffer, int index, int count) =>
        Task.FromResult(ReadValueChunk(buffer, index, count));

    public override int ReadValueChunk(char[] buffer, int index, int count)
    {
        CheckFactoryOperationPending();
        if (!FactoryValueChunks) return base.ReadValueChunk(buffer, index, count);
        ThrowIfFailed();
        if (!_published || inner.ReadState != CoreXmlReadState.Interactive)
            ThrowHelper.ThrowInvalidOperationException("A successfully published node is required to read a value chunk.");
        if (!inner.HasValue) ThrowHelper.ThrowInvalidOperationException("The current node has no value to read in chunks.");
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, buffer.Length - index);
        _factoryOperationPending = true;
        try
        {
            int result = inner.ReadValueChunk(buffer, index, count);
            // Borrowed input can swallow a rejected reentrant call. Never publish success.
            ThrowIfFailed();
            return result;
        }
        catch (Exception error)
        {
            ThrowIfFailed();
            CaptureFailureLocation(error);
            _failure ??= CaptureFailure(error);
            if (_normalizeParserFailures && error is Internal.Reader.ParserFailure) _failure.Throw();
            throw;
        }
        finally
        {
            _factoryOperationPending = false;
        }
    }
    internal void ThrowIfFailed() => _failure?.Throw();

    private ExceptionDispatchInfo CaptureFailure(Exception error) => ExceptionDispatchInfo.Capture(
        _normalizeParserFailures && error is Internal.Reader.ParserFailure failure
            ? new XmlProcessingException(failure.RawMessage, failure.FailureKind, failure, failure.LineNumber, failure.LinePosition)
            : error);

    private void CaptureFailureLocation(Exception error)
    {
        if (_failure is not null) return;
        if (inner.HasLineInfo())
        {
            _failureLineNumber = inner.LineNumber;
            _failureLinePosition = inner.LinePosition;
        }
        else if (error is XmlProcessingException processing && processing.LineNumber > 0)
        {
            _failureLineNumber = processing.LineNumber;
            _failureLinePosition = processing.LinePosition;
        }
    }

    private void CheckCandidateNavigation()
    {
        // Normalize resolver-fence failures even when caller code catches them inside its callback.
        // Passive observations remain available; raw candidates retain their own fence.
        if (!_normalizeParserFailures) return;
        try { inner.CheckTypedContentConversion(); }
        catch (Internal.Reader.ParserFailure error)
        {
            _failure ??= CaptureFailure(error);
            _failure.Throw();
            throw;
        }
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowGuardError(string message, int lineNumber = 0, int linePosition = 0) =>
        throw new XmlProcessingException(message, null, lineNumber, linePosition);

    private bool EventObservation => inner.EventObservation;

    protected override void CheckReaderOperation()
    {
        CheckFactoryOperationPending();
        ThrowIfFailed();
        CheckCandidateNavigation();
    }

    protected override void ThrowIfReaderFailed() => ThrowIfFailed();

    // Non-event named helpers validate arguments before checking the cursor/failure.
    // Event readers refuse composites before either argument or shape validation.
    protected override void CheckCompositeOperation()
    {
        if (!EventObservation) return;
        CheckReaderOperation();
        ThrowHelper.ThrowNotSupportedException("Composite value operations are unsupported by the event reader; use Read and ReadAttributeValue.");
    }

    protected override object ConvertGenericContent(string value, Type returnType,
        ICoreXmlNamespaceResolver? namespaceResolver, bool emptyElement)
    {
        ThrowIfFailed();
        try
        {
            inner.CheckTypedContentConversion();
            object result = returnType == typeof(XmlExpandedName) || returnType == typeof(XmlExpandedName[])
                ? inner.ParseQNameContent(value, returnType,
                    ReferenceEquals(namespaceResolver, this) ? inner : namespaceResolver, emptyElement)
                : base.ConvertGenericContent(value, returnType, namespaceResolver, emptyElement);
            ThrowIfFailed();
            return result;
        }
        catch (Exception error)
        {
            // Conversion errors are nonterminal; resolver navigation faults are sticky.
            ThrowIfFailed();
            if (inner.ReadState == CoreXmlReadState.Error)
            {
                _failure ??= CaptureFailure(error);
                if (_normalizeParserFailures && error is Internal.Reader.ParserFailure) _failure.Throw();
            }
            throw;
        }
    }

    // False mode has no pending awaits; Complete rejects suspension rather than blocking.
    public override bool Read() => Internal.Reader.ParserInput.Complete(ReadCoreAsync(false, default));

    public override Task<bool> ReadAsync() => ReadAsync(CancellationToken.None).AsTask();

    public override ValueTask<bool> ReadAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ReadCoreAsync(true, cancellationToken);
    }

    private async ValueTask<bool> ReadCoreAsync(bool asynchronous, CancellationToken cancellationToken, bool compoundOperation = false)
    {
        if (!compoundOperation) CheckFactoryOperationPending();
        if (_failure is not null) return false;
        if (!compoundOperation) _factoryOperationPending = true;
        if (FactoryValueChunks) _published = false;
        try
        {
            bool result = asynchronous
                ? await inner.ReadAsync(cancellationToken).ConfigureAwait(false)
                : inner.Read();
            ThrowIfFailed();
            if (asynchronous) cancellationToken.ThrowIfCancellationRequested();
            if (!result) return false;
            RejectEntityReference();
            if (inner.NodeType == CoreXmlNodeType.Element)
            {
                if (inner.Depth >= maxDepth)
                    ThrowGuardError(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {maxDepth}."), LineNumber, LinePosition);
                // Namespaces 1.0 §3: xmlns declares bindings; it cannot prefix an element.
                if (string.Equals(inner.Prefix, "xmlns", StringComparison.Ordinal))
                    ThrowGuardError("Element names must not have the reserved 'xmlns' prefix.", LineNumber, LinePosition);
                // Value/GetAttribute can flatten incomplete values; inspect their events before exposing the element.
                if (!EventObservation && inner.MoveToFirstAttribute())
                {
                    do
                    {
                        if (inner.CurrentAttributeHasValueParts)
                            while (inner.ReadAttributeValue()) RejectEntityReference();
                    } while (inner.MoveToNextAttribute());
                    inner.MoveToElement();
                }
            }
            ThrowIfFailed();
            if (FactoryValueChunks) _published = true;
            return true;
        }
        catch (Exception error)
        {
            ThrowIfFailed();
            CaptureFailureLocation(error);
            inner.Fault();
            _failure ??= CaptureFailure(error);
            if (_normalizeParserFailures && error is Internal.Reader.ParserFailure) _failure.Throw();
            throw;
        }
        finally
        {
            if (!compoundOperation) _factoryOperationPending = false;
        }
    }
    private void RejectEntityReference()
    {
        if (!EventObservation && inner.NodeType == CoreXmlNodeType.EntityReference)
            ThrowGuardError("Unexpanded XML entity references cannot be consumed as complete values.", LineNumber, LinePosition);
    }

    private Internal.Reader.StandardXmlReader NodeCursor
    {
        get
        {
            CheckFactoryObservationPending();
            return inner;
        }
    }

    public override int AttributeCount => NodeCursor.AttributeCount;
    public override string BaseURI => NodeCursor.BaseURI;
    public override int Depth => NodeCursor.Depth;
    public override bool EOF => inner.EOF;
    public override bool HasValue => NodeCursor.HasValue;
    public override bool IsEmptyElement => NodeCursor.IsEmptyElement;
    public override bool IsDefault => NodeCursor.IsDefault;
    public override string LocalName => NodeCursor.LocalName;
    public override string NamespaceURI => NodeCursor.NamespaceURI;
    public override CoreXmlNameTable NameTable => inner.NameTable;
    public override CoreXmlNodeType NodeType => NodeCursor.NodeType;
    public override string Prefix => NodeCursor.Prefix;
    public override CoreXmlReadState ReadState => inner.ReadState == CoreXmlReadState.Closed ? CoreXmlReadState.Closed : _failure is not null ? CoreXmlReadState.Error : inner.ReadState;
    public override string Value
    {
        get
        {
            CheckFactoryObservationPending();
            if (EventObservation)
            {
                ThrowIfFailed();
                CheckCandidateNavigation();
                inner.CheckCompleteAttributeValue();
            }
            // Materialized candidate values retain operation exclusion.
            ThrowIfFailed();
            if (_compoundQNameObservation) return ReadGuardedValueCore();
            _factoryOperationPending = true;
            try { return ReadGuardedValueCore(); }
            finally { _factoryOperationPending = false; }
        }
    }

    // The caller owns operation exclusion. Candidate values are already materialized.
    private string ReadGuardedValueCore()
    {
        ThrowIfFailed();
        try
        {
            string value = inner.Value;
            ThrowIfFailed();
            return value;
        }
        catch (Exception error)
        {
            ThrowIfFailed();
            CaptureFailureLocation(error);
            _failure ??= CaptureFailure(error);
            if (_normalizeParserFailures && error is Internal.Reader.ParserFailure) _failure.Throw();
            throw;
        }
    }
    public override string Name => NodeCursor.Name;
    public override char QuoteChar => NodeCursor.QuoteChar;
    public override string XmlLang => NodeCursor.XmlLang;
    public override CoreXmlSpace XmlSpace => NodeCursor.XmlSpace;
    public override string? GetAttribute(string name)
    {
        CheckFactoryObservationPending();
        return inner.GetAttribute(name);
    }
    public override string? GetAttribute(string name, string? namespaceURI)
    {
        CheckFactoryObservationPending();
        return inner.GetAttribute(name, namespaceURI);
    }
    public override string GetAttribute(int i)
    {
        CheckFactoryObservationPending();
        return inner.GetAttribute(i);
    }
    public override string? LookupNamespace(string prefix)
    {
        CheckFactoryObservationPending();
        return inner.LookupNamespace(prefix);
    }
    internal override string? LookupNamespace(ReadOnlySpan<char> prefix)
    {
        CheckFactoryObservationPending();
        return inner.LookupNamespace(prefix);
    }
    public override IDictionary<string, string> GetNamespacesInScope(CoreXmlNamespaceScope scope)
    {
        CheckFactoryObservationPending();
        return inner.GetNamespacesInScope(scope);
    }

    public override string? LookupPrefix(string namespaceName)
    {
        CheckFactoryObservationPending();
        return inner.LookupPrefix(namespaceName);
    }

    public override bool MoveToAttribute(string name)
    {
        CheckFactoryOperationPending();
        CheckCandidateNavigation();
        return inner.MoveToAttribute(name);
    }
    public override bool MoveToAttribute(string name, string? ns)
    {
        CheckFactoryOperationPending();
        CheckCandidateNavigation();
        return inner.MoveToAttribute(name, ns);
    }
    public override void MoveToAttribute(int i)
    {
        CheckFactoryOperationPending();
        CheckCandidateNavigation();
        inner.MoveToAttribute(i);
    }
    public override bool MoveToElement()
    {
        CheckFactoryOperationPending();
        CheckCandidateNavigation();
        return inner.MoveToElement();
    }
    public override bool MoveToFirstAttribute()
    {
        CheckFactoryOperationPending();
        CheckCandidateNavigation();
        return inner.MoveToFirstAttribute();
    }
    public override bool MoveToNextAttribute()
    {
        CheckFactoryOperationPending();
        CheckCandidateNavigation();
        return inner.MoveToNextAttribute();
    }
    public override bool ReadAttributeValue()
    {
        CheckFactoryOperationPending();
        CheckCandidateNavigation();
        return inner.ReadAttributeValue();
    }
    public override bool CanResolveEntity => inner.CanResolveEntity;
    public override void ResolveEntity()
    {
        CheckFactoryOperationPending();
        CheckCandidateNavigation();
        inner.ResolveEntity();
    }
    public override void Close()
    {
        CheckFactoryOperationPending();
        CheckCandidateNavigation();
        inner.Close();
    }
    public override bool HasLineInfo() => _failure is not null
        ? ReadState != CoreXmlReadState.Closed && _failureLineNumber > 0
        : inner.HasLineInfo();
    public override int LineNumber => _failure is not null
        ? (ReadState == CoreXmlReadState.Closed ? 0 : _failureLineNumber)
        : inner.LineNumber;
    public override int LinePosition => _failure is not null
        ? (ReadState == CoreXmlReadState.Closed ? 0 : _failureLinePosition)
        : inner.LinePosition;
}
