// Portions adapted from .NET runtime. Licensed under the MIT license.
// See DOTNET-LICENSE.txt and PROVENANCE.md in this directory.

namespace System.Text.Xml.Internal.Reader;

// Shared candidate document reader; the Core decoded public selection is staged in XmlSerializerOptions.
internal sealed partial class CandidateXmlReader
{
    private const string XmlUri = "http://www.w3.org/XML/1998/namespace";
    private const string XmlnsUri = "http://www.w3.org/2000/xmlns/";
    private sealed record Node(CoreXmlNodeType Type = CoreXmlNodeType.None, string Name = "", string LocalName = "",
        string Prefix = "", string NamespaceUri = "", string Value = "", int Depth = 0,
        bool Empty = false, SourceLocation Location = default)
    {
        // These setters belong only to the per-reader transient text/end cursor.
        // Retained start/reference/attribute-value nodes and the shared EmptyNode are never mutated.
        public CoreXmlNodeType Type { get; set; } = Type;
        public string Name { get; set; } = Name;
        public string LocalName { get; set; } = LocalName;
        public string Prefix { get; set; } = Prefix;
        public string NamespaceUri { get; set; } = NamespaceUri;
        public string Value { get; set; } = Value;
        public int Depth { get; set; } = Depth;
        public SourceLocation Location { get; set; } = Location;
        // Only attribute-bearing nodes own mutable lists. Empty nodes share a zero-length array.
        internal IList<AttributeNode> Attributes { get; init; } = Array.Empty<AttributeNode>();
        internal UnresolvedEntityReference? Reference { get; init; }
    }
    private sealed record AttributeNode(string Name, string LocalName, string Prefix, string NamespaceUri,
        string Value, bool Default, char Quote, SourceLocation Location)
    {
        internal IReadOnlyList<AttributeValuePart>? ValueParts { get; init; }
        internal bool? TokenizedNormalizationChanged { get; init; }
    }
    private sealed record ElementFrame(Node Start, long EntityId, string Lang, CoreXmlSpace Space);

    internal enum ChildrenContentViolationKind { NonWhitespaceLiteral, ReferenceCharacterData, CData }
    internal sealed record ChildrenContentViolation(string ParentName, SourceLocation ParentLocation,
        SourceLocation Location, ChildrenContentViolationKind Kind);
    private bool _observeChildrenContent;
    internal ChildrenContentViolation? FirstChildrenContentViolation { get; private set; }
    internal bool ChildrenContentEvidenceIncomplete { get; private set; }

    // Raw local evidence only: a consumer must first qualify successful EOF, never infer validity.
    internal void EnableChildrenContentObservation()
    {
        if (_reading || _state != CoreXmlReadState.Initial)
            throw new InvalidOperationException("Children-content observation must be enabled before the first Read.");
        if (!_allowDtd || _input.Xml11)
            throw new InvalidOperationException("Children-content observation requires XML 1.0 with allowDtd enabled.");
        _observeChildrenContent = true;
    }

    private bool _observeDtdValidation;
    internal SourceLocation? FirstEmptyElementReferenceViolation { get; private set; }
    internal SourceLocation ValidationLocation => CurrentLocation;
    // Read while the validator has selected the explicit attribute, before its value events.
    internal bool? CurrentAttributeTokenizedNormalizationChanged =>
        _attributeIndex >= 0 && !_attributeValue ? CurrentAttribute.TokenizedNormalizationChanged : null;
    // The same scanner enforces this before subset defaults and later document references.
    internal bool StandaloneEntityOriginChecks => _lexer.EnforceStandaloneEntityOrigins;

    // Whole-document validator only; does not alter expansion or event-reader policy.
    internal void EnableDtdValidationObservation()
    {
        EnableChildrenContentObservation();
        if (!EventObservation)
            throw new InvalidOperationException("DTD validation requires event observation.");
        _lexer.EnableDeclarationEvidence();
        _observeDtdValidation = true;
    }

    private void ObserveEmptyElementReference(SourceLocation location)
    {
        if (FirstEmptyElementReferenceViolation is not null || _elements.Count == 0 || Dtd is null) return;
        var parent = _elements.Peek().Start;
        if (Dtd.Elements.TryGetValue(parent.Name, out var declaration) && declaration.ContentKind == DtdContentKind.Empty)
            FirstEmptyElementReferenceViolation = location;
    }

    private void ObserveChildrenContent(ChildrenContentViolationKind kind, SourceLocation location)
    {
        if (FirstChildrenContentViolation is not null || _elements.Count == 0 || Dtd is null) return;
        var parent = _elements.Peek().Start;
        if (Dtd.Elements.TryGetValue(parent.Name, out var declaration) && declaration.ContentKind == DtdContentKind.Children)
            FirstChildrenContentViolation = new(parent.Name, parent.Location, location, kind);
    }

    private readonly ParserInput _input;
    private readonly XmlStreamTextReader? _streamInput;
    private readonly InternalSubsetReader _lexer;
    private readonly Action<string, SourceLocation> _publishComment;
    private readonly Action<string, string, SourceLocation> _publishProcessingInstruction;
    private Action<string, string>? _internalSubsetProcessingInstruction;
    private readonly ReaderAtomTable _nameTable = new();
    private ReaderNamespaceContext _namespaces;
    private readonly Stack<ElementFrame> _elements = new();
    private readonly Stack<(long Id, int Depth)> _entityBoundaries = new();
    private readonly bool _allowDtd;
    private readonly bool _historicalExperimentalSemantics;
    internal bool EventObservation { get; }
    private readonly bool _xml11ElementDeclarations, _xml11TextEntities;
    private readonly int _elementDepthLimit;
    private static readonly Node EmptyNode = new();
    private Node _node = EmptyNode;
    private Node? _transientNode, _pendingReference;
    private UnresolvedEntityReference? _faultUnresolvedReference;
    private bool ReuseTransientNode => !EventObservation && !_input.Xml11 && !_observeChildrenContent;
    private bool BufferedQNameContinuation => !EventObservation && !_input.Xml11 && !_allowDtd && !_observeChildrenContent;
    private StringBuilder? _textScratch;
    private CoreXmlReadState _state;
    private int _attributeIndex = -1;
    private bool _attributeValue, _reading, _pendingPop, _rootSeen, _doctypeSeen, _atStart = true;
    private ILookup<string, DtdAttributeDefinition>? _defaults;

    internal CandidateXmlReader(Stream source, bool allowDtd = false,
        long documentLimit = 16 * 1024 * 1024, long entityLimit = 1024 * 1024,
        int elementDepthLimit = 64, int entityDepthLimit = 64, int bufferSize = 4096,
        string baseUri = "", int contentModelDepthLimit = 64, bool xml11 = false,
        bool xml11ElementDeclarations = false, bool xml11SimpleAttributes = false, bool xml11ContentModels = false, bool xml11TextEntities = false,
        bool strictUtf8Utf16 = false, bool eventObservation = false, bool fourthEdition = false,
        bool historicalExperimentalSemantics = false, bool allowLatin1AndWindows1252 = false, int byteBufferSize = 4096)
        : this(new XmlStreamTextReader(source, strictUtf8Utf16, historicalExperimentalSemantics, allowLatin1AndWindows1252, byteBufferSize), allowDtd, documentLimit, entityLimit,
            elementDepthLimit, entityDepthLimit, bufferSize, baseUri, contentModelDepthLimit, xml11,
            xml11ElementDeclarations, xml11SimpleAttributes, xml11ContentModels, xml11TextEntities, eventObservation, fourthEdition,
            historicalExperimentalSemantics) { }

    internal CandidateXmlReader(TextReader source, bool allowDtd = false,
        long documentLimit = 16 * 1024 * 1024, long entityLimit = 1024 * 1024,
        int elementDepthLimit = 64, int entityDepthLimit = 64, int bufferSize = 4096,
        string baseUri = "", int contentModelDepthLimit = 64, bool xml11 = false,
        bool xml11ElementDeclarations = false, bool xml11SimpleAttributes = false, bool xml11ContentModels = false, bool xml11TextEntities = false,
        bool eventObservation = false, bool fourthEdition = false, bool historicalExperimentalSemantics = false)
    {
        if (xml11 && fourthEdition)
            throw new ArgumentException("XML 1.1 cannot select XML 1.0 Fourth Edition.", nameof(fourthEdition));
        if (xml11TextEntities && (!xml11 || !xml11ElementDeclarations || allowDtd))
            throw new ArgumentException("XML 1.1 text entities require xml11:true, xml11ElementDeclarations:true and allowDtd:false.", nameof(xml11TextEntities));
        if (xml11ContentModels && (!xml11 || !xml11ElementDeclarations || allowDtd))
            throw new ArgumentException("XML 1.1 content models require xml11:true, xml11ElementDeclarations:true and allowDtd:false.", nameof(xml11ContentModels));
        if (xml11SimpleAttributes && (!xml11 || !xml11ElementDeclarations || allowDtd))
            throw new ArgumentException("XML 1.1 simple attributes require xml11:true, xml11ElementDeclarations:true and allowDtd:false.", nameof(xml11SimpleAttributes));
        if (xml11ElementDeclarations && (!xml11 || allowDtd))
            throw new ArgumentException("XML 1.1 element declarations require xml11:true and allowDtd:false.", nameof(xml11ElementDeclarations));
        if (allowDtd && xml11) throw new ArgumentException("The experimental XML 1.1 profile prohibits DTDs.", nameof(allowDtd));
        if (elementDepthLimit is < 1 or > 1024) throw new ArgumentOutOfRangeException(nameof(elementDepthLimit));
        _input = new ParserInput(source, documentLimit, entityLimit, entityDepthLimit, bufferSize, baseUri, xml11, fourthEdition);
        _streamInput = source as XmlStreamTextReader;
        _streamInput?.Attach(_input);
        _namespaces = new ReaderNamespaceContext(_nameTable);
        _allowDtd = allowDtd;
        // Internal direct-reader controls only; public factories retain the default Core profile.
        _historicalExperimentalSemantics = historicalExperimentalSemantics;
        EventObservation = eventObservation;
        _xml11TextEntities = xml11TextEntities;
        _xml11ElementDeclarations = xml11ElementDeclarations;
        _elementDepthLimit = elementDepthLimit;
        _publishComment = PublishComment;
        _publishProcessingInstruction = PublishProcessingInstruction;
        _lexer = new InternalSubsetReader(_input,
            onComment: null, onProcessingInstruction: null,
            contentModelDepthLimit, xml11ElementDeclarations, xml11SimpleAttributes, xml11ContentModels, xml11TextEntities);
    }

    private void PublishComment(string value, SourceLocation location) =>
        _node = ValueNode(CoreXmlNodeType.Comment, value, location);

    private void PublishProcessingInstruction(string target, string value, SourceLocation location) =>
        _node = new Node(CoreXmlNodeType.ProcessingInstruction,
            Atom(target), Atom(target), Value: value, Depth: _elements.Count, Location: location);

    // Opt-in canonical capture only; subset PIs are not XmlReader nodes.
    // Registration is snapshotted at PI dispatch; changes during a PI apply to the next PI.
    internal Action<string, string>? InternalSubsetProcessingInstruction
    {
        get => _internalSubsetProcessingInstruction;
        set
        {
            _internalSubsetProcessingInstruction = value;
            _lexer.ProcessingInstructionObserver = value is null ? null
                : (target, data, _) => value(target, data);
        }
    }

    // The owned public facade supplies an inert collector before reading begins.
    // Preserve the distinct raw canonical observer contract.
    internal void ObserveDtdProcessingInstructions(Action<string, string, SourceLocation> observer) =>
        _lexer.ProcessingInstructionObserver = observer;

    internal ParserInput Input => _input;
    internal string? EncodingName => _streamInput?.EncodingName;
    // Physical declaration and encoding commit, retained even after a later reader failure.
    internal bool Xml11VersionEstablished => _input.Xml11 && _input.Xml11DeclarationComplete;
    internal DtdModel? Dtd { get; private set; }
    internal bool? Standalone { get; private set; }
    // Header fact, available even when a subset fails before Dtd can be published.
    internal bool? HasExternalSubset { get; private set; } = false;
    internal UnresolvedEntityReference? UnresolvedReference => _faultUnresolvedReference ?? (_attributeValueNode ?? _node).Reference;

    // Public factory admission only. XML 1.0 Peek is a nonconsuming physical fill:
    // byte input selects a signature/strict decoder but parses no grammar, including DTDs.
    // No normalization, location change or node publication; async factories never call this.
    // The public facade explicitly admits DTD-enabled priming; raw/default admission is unchanged.
    internal void PrimeDecodedInput(bool allowDtd = false)
    {
        GuardNavigation();
        if (_state != CoreXmlReadState.Initial || (_allowDtd && !allowDtd) || _input.Xml11)
            throw new InvalidOperationException("Initial fill requires an XML 1.0 DTD-prohibited reader.");
        _reading = true;
        try { _input.Peek(); }
        catch
        {
            FaultReader();
            throw;
        }
        finally { _reading = false; }
    }

    public override bool Read() => ParserInput.Complete(ReadCoreAsync(false, default));

    public override Task<bool> ReadAsync() => ReadAsync(CancellationToken.None).AsTask();

    internal ValueTask<bool> ReadAsync(CancellationToken cancellationToken)
    {
        // Admission is effect-free, including for a terminal reader.
        cancellationToken.ThrowIfCancellationRequested();
        return ReadCoreAsync(true, cancellationToken);
    }

    private async ValueTask<bool> ReadCoreAsync(bool asynchronous, CancellationToken cancellationToken)
    {
        GuardNavigation();
        if (ReadState is CoreXmlReadState.Error or CoreXmlReadState.Closed or CoreXmlReadState.EndOfFile) return false;
        _reading = true;
        try
        {
            ResetNode();
            if (_pendingPop)
            {
                _elements.Pop();
                _namespaces.PopScope();
                _pendingPop = false;
            }
            if (_pendingReference is { } pending)
            {
                _pendingReference = null;
                _node = pending;
                _state = CoreXmlReadState.Interactive;
                return true;
            }
            while (true)
            {
                if (!await EnsureContentAsync(asynchronous, cancellationToken).ConfigureAwait(false))
                {
                    if (!_rootSeen || _elements.Count != 0) Error("Document requires one complete root element.");
                    _state = CoreXmlReadState.EndOfFile;
                    return false;
                }
                var origin = _input.Location;
                int ch = await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false);
                if (ch != '<')
                {
                    if (_atStart) _streamInput?.CompleteEncoding(null);
                    await ReadTextAsync(origin, asynchronous, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
                    int next = await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false);
                    if (_atStart && next != '?') _streamInput?.CompleteEncoding(null);
                    switch (next)
                    {
                        case '/': await ReadEndElementAsync(origin, asynchronous, cancellationToken).ConfigureAwait(false); break;
                        case '?': await ReadInstructionAsync(origin, asynchronous, cancellationToken).ConfigureAwait(false); break;
                        case '!':
                            await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
                            if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) == '-')
                            {
                                if (asynchronous) await _lexer.ReadCommentAsync(origin, _publishComment, cancellationToken).ConfigureAwait(false);
                                else _lexer.ReadComment(origin, _publishComment);
                            }
                            else if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) == '[') await ReadCDataAsync(origin, asynchronous, cancellationToken).ConfigureAwait(false);
                            else await ReadDoctypeAsync(origin, asynchronous, cancellationToken).ConfigureAwait(false);
                            break;
                        default: await ReadStartElementAsync(origin, asynchronous, cancellationToken).ConfigureAwait(false); break;
                    }
                }
                if (_node.Type == CoreXmlNodeType.None) continue;
                if (_atStart && _input.Xml11 && _node.Type != CoreXmlNodeType.XmlDeclaration)
                    _input.Throw(ParserErrorCode.UnsupportedXml11Profile,
                        "The selected XML 1.1 profile requires an explicit version=1.1 declaration.");
                _atStart = false;
                _state = CoreXmlReadState.Interactive;
                return true;
            }
        }
        catch
        {
            FaultReader();
            throw;
        }
        finally { _reading = false; }
    }

    public override void Close()
    {
        GuardNavigation();
        _input.Dispose();
        _streamInput?.Dispose();
        _faultUnresolvedReference = null;
        ClearContext();
        _state = CoreXmlReadState.Closed;
    }

    internal void Fault()
    {
        var unresolved = (_attributeValueNode ?? _node).Reference;
        FaultReader();
        _faultUnresolvedReference = unresolved;
    }

    private void FaultReader()
    {
        _faultUnresolvedReference = null;
        _input.Fault();
        _streamInput?.Fault();
        _state = CoreXmlReadState.Error;
        ClearContext();
    }

    private bool _namespaceLookupPending;
    private ParserFailure? _namespaceLookupFailure;

    private void GuardNavigation()
    {
        if (_namespaceLookupPending)
        {
            _namespaceLookupFailure ??= new ParserFailure(ParserErrorCode.ReentrantOperation,
                "Reentrant QName namespace-resolver operation.", CurrentLocation);
            FaultReader();
            throw _namespaceLookupFailure;
        }
        if (_reading) _input.Throw(ParserErrorCode.ReentrantOperation, "Reentrant document-reader operation.");
    }

    private void ResetNode()
    {
        var previous = _node;
        _node = EmptyNode;
        if (ReferenceEquals(previous, _transientNode))
        {
            previous.Name = previous.LocalName = previous.Prefix = previous.NamespaceUri = previous.Value = "";
            previous.Location = default;
        }
        _attributeIndex = -1;
        _attributeValue = false;
        _attributeValueNode = null;
        _chunkedRemainder = null;
        _attributePartIndex = -1;
        _valueOffset = 0;
    }

    private void ClearContext()
    {
        ResetNode();
        _elements.Clear();
        _entityBoundaries.Clear();
        _pendingReference = null;
        _namespaces = new ReaderNamespaceContext(_nameTable);
        _pendingPop = false;
    }

    private async ValueTask<bool> EnsureContentAsync(bool asynchronous, CancellationToken cancellationToken)
    {
        while (true)
        {
            if (_xml11TextEntities && _input.InEntity && !_input.InValidatedXml11TextEntity)
                _input.Throw(ParserErrorCode.UnsupportedDtdProfile, "Unvalidated replacement frame in XML 1.1 text-entity mode.");
            if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) >= 0) return true;
            if (!_input.InEntity) return false;
            if (_entityBoundaries.Count == 0 || _entityBoundaries.Peek().Id != _input.Location.EntityId)
                Error("Entity replacement text must contain properly nested complete markup.");
            if (_entityBoundaries.Peek().Depth != _elements.Count)
                _input.Throw(ParserErrorCode.EntityBoundaryMismatch,
                    "Entity replacement text must contain properly nested complete markup.",
                    entityBoundaryReason: EntityBoundaryFailureReason.ReplacementEndsWithUnclosedElement);
            _entityBoundaries.Pop();
            _input.PopEntity();
        }
    }

    private async ValueTask ReadTextAsync(SourceLocation origin, bool asynchronous, CancellationToken cancellationToken)
    {
        var value = _textScratch ?? new StringBuilder();
        _textScratch = null; // The active operation exclusively owns this builder until it settles.
        value.Clear();
        try
        {
            int brackets = 0;
            bool bufferedText = !asynchronous && !EventObservation && !_observeChildrenContent && !_observeDtdValidation && _elements.Count != 0;
            while (true)
            {
                if (bufferedText && _input.TryAppendBufferedPrintableText(value))
                {
                    brackets = 0;
                    continue;
                }
                long entityId = _input.Location.EntityId;
                if (!await EnsureContentAsync(asynchronous, cancellationToken).ConfigureAwait(false) || await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) == '<') break;
                if (_input.Location.EntityId != entityId) brackets = 0;
                int ch = await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false);
                if (ch == '&')
                {
                    if (_elements.Count == 0) Error("References are not allowed outside the document element.");
                    long previousId = _input.Location.EntityId;
                    var referenceLocation = _observeChildrenContent ? _input.Location : default;
                    int previousLength = _observeChildrenContent ? value.Length : 0;
                    if ((asynchronous ? await _lexer.ReadValueReferenceAsync(value, EntityReferenceContext.Content, cancellationToken).ConfigureAwait(false) : _lexer.ReadValueReference(value, EntityReferenceContext.Content)) is { } reference)
                    {
                        if (_observeChildrenContent) ChildrenContentEvidenceIncomplete = true;
                        var node = ReferenceNode(reference, _elements.Count);
                        if (value.Length == 0) { _node = node; return; }
                        _pendingReference = node;
                        break;
                    }
                    if (_input.Location.EntityId != previousId)
                    {
                        _entityBoundaries.Push((_input.Location.EntityId, _elements.Count));
                        if (_observeDtdValidation) ObserveEmptyElementReference(referenceLocation);
                    }
                    else if (_observeChildrenContent && value.Length > previousLength)
                        ObserveChildrenContent(ChildrenContentViolationKind.ReferenceCharacterData, referenceLocation);
                    brackets = 0;
                    continue;
                }
                if (ch == '>' && brackets >= 2) Error("']]>' is forbidden in character data.");
                brackets = ch == ']' ? Math.Min(brackets + 1, 2) : 0;
                if (_observeChildrenContent && FirstChildrenContentViolation is null && ch is not (' ' or '\t' or '\r' or '\n'))
                {
                    var location = _input.Location;
                    await _lexer.ReadXmlCharacterAsync(value, asynchronous, cancellationToken).ConfigureAwait(false);
                    ObserveChildrenContent(ChildrenContentViolationKind.NonWhitespaceLiteral, location);
                }
                else await _lexer.ReadXmlCharacterAsync(value, asynchronous, cancellationToken).ConfigureAwait(false);
            }
            if (value.Length == 0) return;
            bool whitespace = IsXmlWhitespace(value);
            if (_elements.Count == 0 && !whitespace) Error("Only whitespace is allowed outside the document element.");
            CoreXmlNodeType kind = !whitespace ? CoreXmlNodeType.Text
                : XmlSpace == CoreXmlSpace.Preserve ? CoreXmlNodeType.SignificantWhitespace : CoreXmlNodeType.Whitespace;
            string text = value.ToString();
            if (ReuseTransientNode) PublishTransientNode(kind, text, origin);
            else _node = ValueNode(kind, text, origin);
        }
        finally
        {
            // Retain only modest scratch capacity; large values never make the reader a large-buffer cache.
            if (value.Capacity <= 1024) _textScratch = value;
        }
    }

    private static bool IsXmlWhitespace(StringBuilder value)
    {
        ReadOnlySpan<char> xmlWhitespace = [' ', '\t', '\r', '\n'];
        foreach (var chunk in value.GetChunks())
            if (chunk.Span.IndexOfAnyExcept(xmlWhitespace) >= 0) return false;
        return true;
    }

    private async ValueTask ReadStartElementAsync(SourceLocation origin, bool asynchronous, CancellationToken cancellationToken)
    {
        if (_elements.Count == 0 && _rootSeen) Error("Multiple document elements.");
        if (_elements.Count >= _elementDepthLimit)
            _input.Throw(ParserErrorCode.ElementNestingLimit, "XML element nesting limit exceeded.");
        string name = (asynchronous ? await _lexer.ReadQNameAsync(cancellationToken).ConfigureAwait(false) : _lexer.ReadQName(BufferedQNameContinuation));
        List<AttributeNode>? attributes = null;
        HashSet<string>? lexicalNames = null;
        bool empty;
        while (true)
        {
            bool separated = await SkipSpaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            int ch = await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            if (ch is '/' or '>')
            {
                empty = ch == '/';
                if (empty) await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
                await ExpectAsync('>', asynchronous, cancellationToken).ConfigureAwait(false);
                break;
            }
            if (!separated) Error("Whitespace required between attributes.");
            var location = _input.Location;
            string attributeName = (asynchronous ? await _lexer.ReadQNameAsync(cancellationToken).ConfigureAwait(false) : _lexer.ReadQName(BufferedQNameContinuation));
            if (!(lexicalNames ??= new(StringComparer.Ordinal)).Add(attributeName)) Error("Duplicate attribute name.");
            await SkipSpaceAsync(asynchronous, cancellationToken).ConfigureAwait(false); await ExpectAsync('=', asynchronous, cancellationToken).ConfigureAwait(false); await SkipSpaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            char quote = (char)await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            bool tokenized = Dtd is not null && Dtd.Attributes.TryGetValue((name, attributeName), out var declaration) &&
                declaration.Type != DtdAttributeType.CData;
            string value;
            IReadOnlyList<AttributeValuePart>? parts;
            bool? normalizationChanged;
            if (asynchronous)
                (value, parts, normalizationChanged) = await _lexer.ReadAttributeLiteralAsync(tokenized, EntityReferenceContext.AttributeValue, cancellationToken: cancellationToken).ConfigureAwait(false);
            else value = _lexer.ReadAttributeLiteral(tokenized, EntityReferenceContext.AttributeValue, out parts, out normalizationChanged);
            (attributes ??= []).Add(Attribute(attributeName, value, false, quote, location) with
                { ValueParts = parts, TokenizedNormalizationChanged = normalizationChanged });
        }
        if (_defaults is not null)
            foreach (var declaration in _defaults[name])
                if (declaration.DefaultValue is not null && (lexicalNames ??= new(StringComparer.Ordinal)).Add(declaration.Name))
                {
                    long cost = 1L + declaration.Name.Length + declaration.DefaultValue.Length;
                    if (!_input.Budget.TryCharge(cost, entity: true, out var limitError))
                        _input.Throw(limitError,
                            limitError == ParserErrorCode.DocumentLimit
                                ? "XML document character limit exceeded."
                                : "XML expanded entity character limit exceeded.");
                    (attributes ??= []).Add(Attribute(declaration.Name, declaration.DefaultValue, true, '\0', declaration.Origin.Location)
                        with { ValueParts = declaration.ValueParts });
                }

        IList<AttributeNode> visibleAttributes = attributes is null ? Array.Empty<AttributeNode>() : attributes;
        for (int i = 0; i < visibleAttributes.Count; i++)
        {
            var attribute = visibleAttributes[i];
            if (attribute.ValueParts is not null && (string.Equals(attribute.Name, "xmlns", StringComparison.Ordinal) || string.Equals(attribute.Prefix, "xmlns", StringComparison.Ordinal) ||
string.Equals(attribute.Prefix, "xml", StringComparison.Ordinal) && (attribute.LocalName is "space" or "lang")))
                _input.Throw(ParserErrorCode.UnsupportedDtdProfile,
                    "Unresolved references in namespace or XML context attributes are unsupported.", attribute.Location);
        }
        _namespaces.PushScope();
        for (int i = 0; i < visibleAttributes.Count; i++)
        {
            var attribute = visibleAttributes[i];
            if (string.Equals(attribute.Name, "xmlns", StringComparison.Ordinal)) AddNamespace("", attribute.Value);
            else if (string.Equals(attribute.Prefix, "xmlns", StringComparison.Ordinal)) AddNamespace(attribute.LocalName, attribute.Value);
        }
        HashSet<(string, string)>? expandedNames = null;
        string lang = XmlLang;
        CoreXmlSpace space = XmlSpace;
        for (int i = 0; i < visibleAttributes.Count; i++)
        {
            var attribute = visibleAttributes[i];
            string uri = string.Equals(attribute.Name, "xmlns", StringComparison.Ordinal) || string.Equals(attribute.Prefix, "xmlns", StringComparison.Ordinal) ? XmlnsUri
                : attribute.Prefix.Length == 0 ? "" : ResolvePrefix(attribute.Prefix);
            attribute = attribute with { NamespaceUri = Atom(uri) };
            visibleAttributes[i] = attribute;
            if (!(expandedNames ??= new()).Add((attribute.LocalName, uri))) Error("Duplicate expanded attribute name.");
            if (string.Equals(uri, XmlUri, StringComparison.Ordinal) && string.Equals(attribute.LocalName, "lang", StringComparison.Ordinal)) lang = attribute.Value;
            if (string.Equals(uri, XmlUri, StringComparison.Ordinal) && string.Equals(attribute.LocalName, "space", StringComparison.Ordinal))
                space = attribute.Value.AsSpan().Trim(" \t\r\n") switch
                {
                    "default" => CoreXmlSpace.Default, "preserve" => CoreXmlSpace.Preserve,
                    _ => throw new ParserFailure(ParserErrorCode.InvalidXmlSpace,
                        "xml:space requires 'default' or 'preserve'.", _input.Location)
                };
        }
        var (prefix, local) = SplitName(name);
        if (string.Equals(prefix, "xmlns", StringComparison.Ordinal)) Error("The xmlns prefix cannot name an element.");
        _node = new Node(CoreXmlNodeType.Element, Atom(name), Atom(local), Atom(prefix),
            Atom(ResolvePrefix(prefix)), Depth: _elements.Count, Empty: empty, Location: origin)
            { Attributes = visibleAttributes };
        _elements.Push(new ElementFrame(_node, origin.EntityId, lang, space));
        _rootSeen = true;
        _pendingPop = empty;
    }

    private async ValueTask ReadEndElementAsync(SourceLocation origin, bool asynchronous, CancellationToken cancellationToken)
    {
        await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        string name = (asynchronous ? await _lexer.ReadQNameAsync(cancellationToken).ConfigureAwait(false) : _lexer.ReadQName(BufferedQNameContinuation));
        await SkipSpaceAsync(asynchronous, cancellationToken).ConfigureAwait(false); await ExpectAsync('>', asynchronous, cancellationToken).ConfigureAwait(false);
        if (_elements.Count == 0) Error("Unexpected end element.");
        var frame = _elements.Peek();
        if (!string.Equals(frame.Start.Name, name, StringComparison.Ordinal))
            Error("End element does not match its start element/entity.");
        if (frame.EntityId != origin.EntityId)
            _input.Throw(ParserErrorCode.EntityBoundaryMismatch,
                "End element does not match its start element/entity.", origin,
                entityBoundaryReason: EntityBoundaryFailureReason.MatchingEndTagCrossesEntity);
        if (ReuseTransientNode) PublishTransientNode(CoreXmlNodeType.EndElement, "", origin, frame.Start);
        else _node = frame.Start with { Type = CoreXmlNodeType.EndElement, Empty = false, Location = origin, Attributes = Array.Empty<AttributeNode>() };
        _pendingPop = true;
    }

    private void AddNamespace(string prefix, string uri)
    {
        if (string.Equals(prefix, "xmlns", StringComparison.Ordinal) || string.Equals(uri, XmlnsUri, StringComparison.Ordinal) || (string.Equals(uri, XmlUri, StringComparison.Ordinal) && !string.Equals(prefix, "xml", StringComparison.Ordinal)) ||
            (string.Equals(prefix, "xml", StringComparison.Ordinal) && !string.Equals(uri, XmlUri, StringComparison.Ordinal)) || (!_input.Xml11 && prefix.Length != 0 && uri.Length == 0))
            Error("Invalid namespace declaration.");
        _namespaces.AddNamespace(prefix, Atom(uri));
    }

    private string ResolvePrefix(string prefix)
    {
        string? uri = _namespaces.LookupNamespace(prefix);
        if (uri is null || (prefix.Length != 0 && uri.Length == 0)) Error("Undeclared namespace prefix.");
        return uri!;
    }

    private async ValueTask ReadDoctypeAsync(SourceLocation origin, bool asynchronous, CancellationToken cancellationToken)
    {
        HasExternalSubset = null;
        await ExpectAsync("DOCTYPE", asynchronous, cancellationToken).ConfigureAwait(false);
        bool prohibited = !_allowDtd && !_xml11ElementDeclarations;
        // In XML 1.0 the keyword alone proves a placement error after the root starts.
        // Keep XML 1.1's policy-first behavior and do not peek into a prohibited header.
        if (!(_input.Xml11 && prohibited) && (_doctypeSeen || _rootSeen || _elements.Count != 0))
            Error("DOCTYPE must occur once before the root.");
        if (prohibited) _input.Throw(ParserErrorCode.DtdProhibited, "DTD processing is prohibited.");
        if (_allowDtd && await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) < 0) Truncated();
        await RequireSpaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        string name = (asynchronous ? await _lexer.ReadQNameAsync(cancellationToken).ConfigureAwait(false) : _lexer.ReadQName());
        bool separated = await SkipSpaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) is not ('[' or '>'))
        {
            if (_allowDtd && await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) < 0)
                _input.Throw(ParserErrorCode.TruncatedToken, "Truncated DOCTYPE header.");
            if (!separated) Error("Whitespace required before an external identifier.");
            string keyword = (asynchronous ? await _lexer.ReadNameAsync(cancellationToken).ConfigureAwait(false) : _lexer.ReadName());
            if (_allowDtd && await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) < 0 &&
                ("SYSTEM".StartsWith(keyword, StringComparison.Ordinal) || "PUBLIC".StartsWith(keyword, StringComparison.Ordinal)))
                _input.Throw(ParserErrorCode.TruncatedToken, "Truncated DOCTYPE external identifier keyword.");
            if (keyword is "SYSTEM" or "PUBLIC")
            {
                // Only XML 1.0 allowDtd refines the historical early policy denial.
                if (_allowDtd)
                {
                    if (asynchronous) await _lexer.ReadRequiredExternalIdentifierAsync(keyword, retain: false, cancellationToken: cancellationToken).ConfigureAwait(false);
                    else _lexer.ReadRequiredExternalIdentifier(keyword, retain: false);
                    await SkipSpaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
                    if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) < 0)
                        _input.Throw(ParserErrorCode.TruncatedToken, "Truncated DOCTYPE header.");
                    if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) is not ('[' or '>'))
                        _input.Throw(ParserErrorCode.MalformedSubset, "Expected '[' or '>' after external identifier.");
                }
                HasExternalSubset = true;
                _input.RejectExternal();
            }
            Error("Invalid DOCTYPE external identifier.");
        }
        HasExternalSubset = false;
        string subset = "";
        DtdModel? model = null;
        if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) == '[')
        {
            _lexer.AllowUnresolvedReferences = Standalone != true;
            _lexer.EnforceStandaloneEntityOrigins = Standalone == true && !_historicalExperimentalSemantics;
            await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            _input.BeginCapture();
            model = asynchronous
                ? await _lexer.ReadModelAsync(stopAtEndBracket: true, retainEntityValueReferences: Standalone == true, cancellationToken: cancellationToken).ConfigureAwait(false)
                : _lexer.ReadModel(stopAtEndBracket: true, retainEntityValueReferences: Standalone == true);
            subset = _input.EndCapture();
            await ExpectAsync(']', asynchronous, cancellationToken).ConfigureAwait(false); await SkipSpaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        }
        await ExpectAsync('>', asynchronous, cancellationToken).ConfigureAwait(false);
        // Whole-document boundary only; preloading Input is trusted test instrumentation, not this profile.
        // §2.9 includes INTERNAL PE markup declarations. The declaration-only profile
        // also permits unused PE-origin internal general bindings: the scanner checks
        // raw and actual references and forbids their expansion. PE-origin parameter or
        // external/unparsed bindings, unknown origins, PE-origin notations and the
        // other nonempty profiles retain their existing refusal.
        bool parameterDeclarationProfile = !_historicalExperimentalSemantics && Standalone == true && model?.HasParameterEntityReferences == true &&
            _lexer.HasNonemptyParameterEntityInclusion &&
            model.Entities.Values.All(e => e.Origin is { IsFromParameterEntity: false } ||
                e.Origin is { IsFromParameterEntity: true } && !e.IsParameter && !e.IsExternal && !e.IsUnparsed) &&
            model.Notations.Values.All(n => !n.Origin.IsExternalMarkupDeclaration) &&
            (model.Elements.Values.Any(e => e.Origin.IsExternalMarkupDeclaration) ||
                model.Attributes.Values.Any(a => a.Origin.IsExternalMarkupDeclaration) ||
                model.Entities.Values.Any(e => e.Origin is { IsFromParameterEntity: true }));
        if (Standalone == true && model?.HasParameterEntityReferences == true &&
            model.Entities.Values.FirstOrDefault(e => e.IsParameter && (e.IsExternal || e.Text.Length != 0 &&
                (_historicalExperimentalSemantics || _lexer.HasNonemptyParameterEntityInclusion && !parameterDeclarationProfile))) is { } binding)
        {
            string kind = binding.IsExternal ? "external" : "nonempty internal";
            string label = binding.Name.Length <= 64 ? binding.Name : binding.Name[..(char.IsHighSurrogate(binding.Name[63]) ? 63 : 64)] + "…";
            _input.Throw(ParserErrorCode.UnsupportedDtdProfile,
                $"Standalone documents with parameter entity references exclude the {kind} parameter binding '{label}'.",
                binding.Origin?.Location ?? origin);
        }
        if (Standalone == true && model is not null) _lexer.RequireDeclaredEntityValueReferences();
        // A header without '[' still supplies a complete, empty declaration set.
        // Keep ordinary readers' historical evidence-free model unchanged.
        Dtd = model ?? new DtdModel(new(), new(), new(StringComparer.Ordinal), new(StringComparer.Ordinal), false,
            _observeDtdValidation ? new DtdValidationEvidence() : null);
        _defaults = Dtd.Attributes.Values.ToLookup(d => d.ElementName, StringComparer.Ordinal);
        _doctypeSeen = true;
        _node = new Node(CoreXmlNodeType.DocumentType, Atom(name), Atom(name), Value: subset, Location: origin);
    }

    private async ValueTask ReadInstructionAsync(SourceLocation origin, bool asynchronous, CancellationToken cancellationToken)
    {
        await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        string target = (asynchronous ? await _lexer.ReadProcessingInstructionTargetAsync(cancellationToken).ConfigureAwait(false) : _lexer.ReadProcessingInstructionTarget());
        if (string.Equals(target, "xml", StringComparison.Ordinal) && _atStart) { await ReadDeclarationAsync(origin, asynchronous, cancellationToken).ConfigureAwait(false); return; }
        if (_atStart) _streamInput?.CompleteEncoding(null);
        if (asynchronous) await _lexer.ReadProcessingInstructionAsync(origin, _publishProcessingInstruction, target, cancellationToken).ConfigureAwait(false);
        else _lexer.ReadProcessingInstruction(origin, _publishProcessingInstruction, target);
    }

    private async ValueTask ReadDeclarationAsync(SourceLocation origin, bool asynchronous, CancellationToken cancellationToken)
    {
        if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) < 0) Truncated();
        await RequireSpaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) < 0) Truncated(); // Whitespace may have exhausted the input.
        _input.BeginCapture();
        var attributes = new List<AttributeNode>(3);
        await ReadFieldAsync("version").ConfigureAwait(false);
        bool separated = await SkipSpaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) == 'e')
        {
            if (!separated) Error("Whitespace required between declaration attributes.");
            await ReadFieldAsync("encoding").ConfigureAwait(false);
            separated = await SkipSpaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        }
        if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) == 's')
        {
            if (!separated) Error("Whitespace required between declaration attributes.");
            await ReadFieldAsync("standalone").ConfigureAwait(false);
            await SkipSpaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        }
        if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) < 0) Truncated(); // EndCapture requires an active input.
        string text = _input.EndCapture().TrimEnd(' ', '\t', '\r', '\n');
        await ExpectAsync('?', asynchronous, cancellationToken).ConfigureAwait(false); await ExpectAsync('>', asynchronous, cancellationToken).ConfigureAwait(false);
        string version = attributes[0].Value;
        if (!version.StartsWith("1.", StringComparison.Ordinal) || version.Length < 3 ||
            version.AsSpan(2).ContainsAnyExceptInRange('0', '9')) Error("Invalid XML version.");
        int index = 1;
        if (index < attributes.Count && string.Equals(attributes[index].Name, "encoding", StringComparison.Ordinal))
        {
            string encoding = attributes[index++].Value;
            if (encoding.Length == 0 || !char.IsAsciiLetter(encoding[0]) ||
                encoding.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch is not ('.' or '_' or '-')))
                Error("Invalid XML encoding name.");
        }
        if (index < attributes.Count && attributes[index].Value is not ("yes" or "no"))
            Error("Invalid XML standalone value.");
        if (_input.FourthEdition && !string.Equals(version, "1.0", StringComparison.Ordinal)) Error("XML 1.0 Fourth Edition requires version=1.0.");
        if (_input.Xml11 && !string.Equals(version, "1.1", StringComparison.Ordinal))
            _input.Throw(ParserErrorCode.UnsupportedXml11Profile, "The selected XML 1.1 profile requires version=1.1.");
        _streamInput?.CompleteEncoding(attributes.Count > 1 && string.Equals(attributes[1].Name, "encoding", StringComparison.Ordinal) ? attributes[1].Value : null);
        // Do not peek here: payload bytes must not be decoded before encoding selection.
        _input.Xml11DeclarationComplete = true;
        Standalone = string.Equals(attributes[^1].Name, "standalone", StringComparison.Ordinal) ? string.Equals(attributes[^1].Value, "yes", global::System.StringComparison.Ordinal) : null;
        // XML 1.0 §2.11 applies to physical separators retained in the declaration value.
        if (!_input.Xml11 && text.Contains('\r', StringComparison.Ordinal))
            text = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        _node = new Node(CoreXmlNodeType.XmlDeclaration, "xml", "xml", Value: text, Location: origin) { Attributes = attributes };

        async ValueTask ReadFieldAsync(string name)
        {
            var location = _input.Location;
            await ExpectAsync(name, asynchronous, cancellationToken).ConfigureAwait(false);
            await SkipSpaceAsync(asynchronous, cancellationToken).ConfigureAwait(false); await ExpectAsync('=', asynchronous, cancellationToken).ConfigureAwait(false); await SkipSpaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            int quote = await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            if (quote < 0) Truncated();
            if (quote is not ('\'' or '"')) Error("Quoted XML declaration value required.");
            var value = new StringBuilder();
            while (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) != quote)
            {
                int ch = await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
                if (ch < 0) Truncated();
                if (ch > 127 || ch < 0x20 || ch is '&' or '<') Error("Invalid XML declaration value.");
                value.Append((char)ch);
            }
            await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            attributes.Add(Attribute(name, value.ToString(), false, (char)quote, location));
        }
    }

    private async ValueTask ReadCDataAsync(SourceLocation origin, bool asynchronous, CancellationToken cancellationToken)
    {
        if (_elements.Count == 0) Error("CDATA requires an open document element.");
        await ExpectAsync("[CDATA[", asynchronous, cancellationToken).ConfigureAwait(false);
        var value = new StringBuilder();
        int brackets = 0;
        while (true)
        {
            int ch = await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            if (ch < 0) Truncated();
            if (ch == ']') { await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false); brackets++; continue; }
            if (ch == '>' && brackets >= 2)
            {
                await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
                value.Append(']', brackets - 2);
                break;
            }
            value.Append(']', brackets);
            brackets = 0;
            await _lexer.ReadXmlCharacterAsync(value, asynchronous, cancellationToken).ConfigureAwait(false);
        }
        if (_observeChildrenContent) ObserveChildrenContent(ChildrenContentViolationKind.CData, origin);
        _node = ValueNode(CoreXmlNodeType.CDATA, value.ToString(), origin);
    }

    private Node ReferenceNode(UnresolvedEntityReference reference, int depth) =>
        new(CoreXmlNodeType.EntityReference, Atom(reference.Name), Atom(reference.Name), Depth: depth,
            Location: reference.Location) { Reference = reference };

    // Only ordinary text/whitespace and end-element events enter this cursor. Its empty
    // attributes, absent reference and nonempty-element flag are never changed.
    private void PublishTransientNode(CoreXmlNodeType type, string value, SourceLocation location, Node? start = null)
    {
        var node = _transientNode ??= new Node();
        node.Type = type;
        node.Name = start?.Name ?? "";
        node.LocalName = start?.LocalName ?? "";
        node.Prefix = start?.Prefix ?? "";
        node.NamespaceUri = start?.NamespaceUri ?? "";
        node.Value = value;
        node.Depth = start?.Depth ?? _elements.Count;
        node.Location = location;
        _node = node;
    }

    private Node ValueNode(CoreXmlNodeType type, string value, SourceLocation location) =>
        new(type, Value: value, Depth: _elements.Count, Location: location);
    private AttributeNode Attribute(string name, string value, bool isDefault, char quote, SourceLocation location)
    {
        var (prefix, local) = SplitName(name);
        return new(Atom(name), Atom(local), Atom(prefix), "", value, isDefault, quote, location);
    }
    private static (string Prefix, string Local) SplitName(string name)
    {
        int colon = name.IndexOf(':', StringComparison.Ordinal);
        return colon < 0 ? ("", name) : (name[..colon], name[(colon + 1)..]);
    }
    private string Atom(string text) => _nameTable.Add(text);
    private async ValueTask<bool> SkipSpaceAsync(bool asynchronous, CancellationToken cancellationToken)
    {
        bool found = false;
        while (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) is ' ' or '\t' or '\r' or '\n') { await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false); found = true; }
        return found;
    }
    private async ValueTask RequireSpaceAsync(bool asynchronous, CancellationToken cancellationToken)
    {
        if (!await SkipSpaceAsync(asynchronous, cancellationToken).ConfigureAwait(false)) Error("Whitespace required.");
    }
    private async ValueTask ExpectAsync(char expected, bool asynchronous, CancellationToken cancellationToken)
    {
        int ch = await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        if (ch < 0) Truncated();
        if (ch != expected) Error($"Expected '{expected}'.");
        await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
    }
    private async ValueTask ExpectAsync(string text, bool asynchronous, CancellationToken cancellationToken)
    {
        foreach (char ch in text) await ExpectAsync(ch, asynchronous, cancellationToken).ConfigureAwait(false);
    }
    private void Truncated() => _input.Throw(ParserErrorCode.TruncatedToken, "Truncated XML document token.");
    private void Error(string message) => _input.Throw(ParserErrorCode.MalformedDocument, message);
}
