// Portions adapted from .NET runtime. Licensed under the MIT license.
// See DOTNET-LICENSE.txt and PROVENANCE.md in this directory.

using System.Xml;

#if XML_EXPERIMENTAL_READER
namespace System.Text.Xml.Experimental.Reader;
#else
namespace System.Text.Xml.Internal.Reader;
#endif

// Decoded synchronous experimental document reader. Not wired into production factories.
internal sealed partial class CandidateXmlReader
{
    private const string XmlUri = "http://www.w3.org/XML/1998/namespace";
    private const string XmlnsUri = "http://www.w3.org/2000/xmlns/";
    private sealed record Node(XmlNodeType Type = XmlNodeType.None, string Name = "", string LocalName = "",
        string Prefix = "", string NamespaceUri = "", string Value = "", int Depth = 0,
        bool Empty = false, SourceLocation Location = default)
    {
        internal List<AttributeNode> Attributes { get; init; } = [];
        internal UnresolvedEntityReference? Reference { get; init; }
    }
    private sealed record AttributeNode(string Name, string LocalName, string Prefix, string NamespaceUri,
        string Value, bool Default, char Quote, SourceLocation Location)
    {
        internal IReadOnlyList<AttributeValuePart>? ValueParts { get; init; }
    }
    private sealed record ElementFrame(Node Start, long EntityId, string Lang, XmlSpace Space);

    internal enum ChildrenContentViolationKind { NonWhitespaceLiteral, ReferenceCharacterData, CData }
    internal sealed record ChildrenContentViolation(string ParentName, SourceLocation ParentLocation,
        SourceLocation Location, ChildrenContentViolationKind Kind);
    private bool _observeChildrenContent;
    internal ChildrenContentViolation? FirstChildrenContentViolation { get; private set; }
    internal bool ChildrenContentEvidenceIncomplete { get; private set; }

    // Raw local evidence only: a consumer must first qualify successful EOF, never infer validity.
    internal void EnableChildrenContentObservation()
    {
        if (_reading || _state != ReadState.Initial)
            throw new InvalidOperationException("Children-content observation must be enabled before the first Read.");
        if (!_allowDtd || _input.Xml11)
            throw new InvalidOperationException("Children-content observation requires XML 1.0 with allowDtd enabled.");
        _observeChildrenContent = true;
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
    private readonly XmlNameTable _nameTable = new NameTable();
    private XmlNamespaceManager _namespaces;
    private readonly Stack<ElementFrame> _elements = new();
    private readonly Stack<(long Id, int Depth)> _entityBoundaries = new();
    private readonly bool _allowDtd;
    private readonly bool _xml11ElementDeclarations, _xml11TextEntities;
    private readonly int _elementDepthLimit;
    private Node _node = new();
    private Node? _pendingReference;
    private ReadState _state;
    private int _attributeIndex = -1;
    private bool _attributeValue, _reading, _pendingPop, _rootSeen, _doctypeSeen, _atStart = true;
    private ILookup<string, DtdAttributeDefinition>? _defaults;

    internal CandidateXmlReader(Stream source, bool allowDtd = false,
        long documentLimit = 16 * 1024 * 1024, long entityLimit = 1024 * 1024,
        int elementDepthLimit = 64, int entityDepthLimit = 64, int bufferSize = 4096,
        string baseUri = "", int contentModelDepthLimit = 64, bool xml11 = false,
        bool xml11ElementDeclarations = false, bool xml11SimpleAttributes = false, bool xml11ContentModels = false, bool xml11TextEntities = false)
        : this(new XmlStreamTextReader(source), allowDtd, documentLimit, entityLimit,
            elementDepthLimit, entityDepthLimit, bufferSize, baseUri, contentModelDepthLimit, xml11,
            xml11ElementDeclarations, xml11SimpleAttributes, xml11ContentModels, xml11TextEntities) { }

    internal CandidateXmlReader(TextReader source, bool allowDtd = false,
        long documentLimit = 16 * 1024 * 1024, long entityLimit = 1024 * 1024,
        int elementDepthLimit = 64, int entityDepthLimit = 64, int bufferSize = 4096,
        string baseUri = "", int contentModelDepthLimit = 64, bool xml11 = false,
        bool xml11ElementDeclarations = false, bool xml11SimpleAttributes = false, bool xml11ContentModels = false, bool xml11TextEntities = false)
    {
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
        _input = new ParserInput(source, documentLimit, entityLimit, entityDepthLimit, bufferSize, baseUri, xml11);
        _streamInput = source as XmlStreamTextReader;
        _streamInput?.Attach(_input);
        _namespaces = new XmlNamespaceManager(_nameTable);
        _allowDtd = allowDtd;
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
        _node = ValueNode(XmlNodeType.Comment, value, location);

    private void PublishProcessingInstruction(string target, string value, SourceLocation location) =>
        _node = new Node(XmlNodeType.ProcessingInstruction,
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

    internal ParserInput Input => _input;
    internal string? EncodingName => _streamInput?.EncodingName;
    // Physical declaration and encoding commit, retained even after a later reader failure.
    internal bool Xml11VersionEstablished => _input.Xml11 && _input.Xml11DeclarationComplete;
    internal DtdModel? Dtd { get; private set; }
    internal bool? Standalone { get; private set; }
    // Header fact, available even when a subset fails before Dtd can be published.
    internal bool? HasExternalSubset { get; private set; } = false;
    internal UnresolvedEntityReference? UnresolvedReference => (_attributeValueNode ?? _node).Reference;

    public override bool Read()
    {
        GuardNavigation();
        if (ReadState is ReadState.Error or ReadState.Closed or ReadState.EndOfFile) return false;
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
                _state = ReadState.Interactive;
                return true;
            }
            while (true)
            {
                if (!EnsureContent())
                {
                    if (!_rootSeen || _elements.Count != 0) Error("Document requires one complete root element.");
                    _state = ReadState.EndOfFile;
                    return false;
                }
                var origin = _input.Location;
                int ch = _input.Peek();
                if (ch != '<')
                {
                    if (_atStart) _streamInput?.CompleteEncoding(null);
                    ReadText(origin);
                }
                else
                {
                    _input.Read();
                    int next = _input.Peek();
                    if (_atStart && next != '?') _streamInput?.CompleteEncoding(null);
                    switch (next)
                    {
                        case '/': ReadEndElement(origin); break;
                        case '?': ReadInstruction(origin); break;
                        case '!':
                            _input.Read();
                            if (_input.Peek() == '-') _lexer.ReadComment(origin, _publishComment);
                            else if (_input.Peek() == '[') ReadCData(origin);
                            else ReadDoctype(origin);
                            break;
                        default: ReadStartElement(origin); break;
                    }
                }
                if (_node.Type == XmlNodeType.None) continue;
                if (_atStart && _input.Xml11 && _node.Type != XmlNodeType.XmlDeclaration)
                    _input.Throw(ParserErrorCode.UnsupportedXml11Profile,
                        "The selected XML 1.1 profile requires an explicit version=1.1 declaration.");
                _atStart = false;
                _state = ReadState.Interactive;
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
        ClearContext();
        _state = ReadState.Closed;
    }

    private void FaultReader()
    {
        _input.Fault();
        _streamInput?.Fault();
        _state = ReadState.Error;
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
        _node = new();
        _attributeIndex = -1;
        _attributeValue = false;
        _attributeValueNode = null;
        _attributePartIndex = -1;
        _valueOffset = 0;
    }

    private void ClearContext()
    {
        ResetNode();
        _elements.Clear();
        _entityBoundaries.Clear();
        _pendingReference = null;
        _namespaces = new XmlNamespaceManager(_nameTable);
        _pendingPop = false;
    }

    private bool EnsureContent()
    {
        while (true)
        {
            if (_xml11TextEntities && _input.InEntity && !_input.InValidatedXml11TextEntity)
                _input.Throw(ParserErrorCode.UnsupportedDtdProfile, "Unvalidated replacement frame in XML 1.1 text-entity mode.");
            if (_input.Peek() >= 0) return true;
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

    private void ReadText(SourceLocation origin)
    {
        var value = new StringBuilder();
        int brackets = 0;
        while (true)
        {
            long entityId = _input.Location.EntityId;
            if (!EnsureContent() || _input.Peek() == '<') break;
            if (_input.Location.EntityId != entityId) brackets = 0;
            int ch = _input.Peek();
            if (ch == '&')
            {
                if (_elements.Count == 0) Error("References are not allowed outside the document element.");
                long previousId = _input.Location.EntityId;
                var referenceLocation = _observeChildrenContent ? _input.Location : default;
                int previousLength = _observeChildrenContent ? value.Length : 0;
                if (_lexer.ReadValueReference(value, EntityReferenceContext.Content) is { } reference)
                {
                    if (_observeChildrenContent) ChildrenContentEvidenceIncomplete = true;
                    var node = ReferenceNode(reference, _elements.Count);
                    if (value.Length == 0) { _node = node; return; }
                    _pendingReference = node;
                    break;
                }
                if (_input.Location.EntityId != previousId)
                    _entityBoundaries.Push((_input.Location.EntityId, _elements.Count));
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
                _lexer.ReadXmlCharacter(value);
                ObserveChildrenContent(ChildrenContentViolationKind.NonWhitespaceLiteral, location);
            }
            else _lexer.ReadXmlCharacter(value);
        }
        if (value.Length == 0) return;
        ReadOnlySpan<char> xmlWhitespace = [' ', '\t', '\r', '\n'];
        bool whitespace = true;
        foreach (var chunk in value.GetChunks())
            if (chunk.Span.IndexOfAnyExcept(xmlWhitespace) >= 0)
            {
                whitespace = false;
                break;
            }
        if (_elements.Count == 0 && !whitespace) Error("Only whitespace is allowed outside the document element.");
        XmlNodeType kind = !whitespace ? XmlNodeType.Text
            : XmlSpace == XmlSpace.Preserve ? XmlNodeType.SignificantWhitespace : XmlNodeType.Whitespace;
        _node = ValueNode(kind, value.ToString(), origin);
    }

    private void ReadStartElement(SourceLocation origin)
    {
        if (_elements.Count == 0 && _rootSeen) Error("Multiple document elements.");
        if (_elements.Count >= _elementDepthLimit)
            _input.Throw(ParserErrorCode.ElementNestingLimit, "XML element nesting limit exceeded.");
        string name = _lexer.ReadQName();
        var attributes = new List<AttributeNode>();
        var lexicalNames = new HashSet<string>(StringComparer.Ordinal);
        bool empty;
        while (true)
        {
            bool separated = SkipSpace();
            int ch = _input.Peek();
            if (ch is '/' or '>')
            {
                empty = ch == '/';
                if (empty) _input.Read();
                Expect('>');
                break;
            }
            if (!separated) Error("Whitespace required between attributes.");
            var location = _input.Location;
            string attributeName = _lexer.ReadQName();
            if (!lexicalNames.Add(attributeName)) Error("Duplicate attribute name.");
            SkipSpace(); Expect('='); SkipSpace();
            char quote = (char)_input.Peek();
            bool tokenized = Dtd is not null && Dtd.Attributes.TryGetValue((name, attributeName), out var declaration) &&
                declaration.Type != DtdAttributeType.CData;
            string value = _lexer.ReadAttributeLiteral(tokenized, EntityReferenceContext.AttributeValue, out var parts);
            attributes.Add(Attribute(attributeName, value, false, quote, location) with { ValueParts = parts });
        }
        if (_defaults is not null)
            foreach (var declaration in _defaults[name])
                if (declaration.DefaultValue is not null && lexicalNames.Add(declaration.Name))
                    attributes.Add(Attribute(declaration.Name, declaration.DefaultValue, true, '\0', declaration.Origin.Location)
                        with { ValueParts = declaration.ValueParts });

        foreach (var attribute in attributes)
            if (attribute.ValueParts is not null && (attribute.Name == "xmlns" || attribute.Prefix == "xmlns" ||
                attribute.Prefix == "xml" && (attribute.LocalName is "space" or "lang")))
                _input.Throw(ParserErrorCode.UnsupportedDtdProfile,
                    "Unresolved references in namespace or XML context attributes are unsupported.", attribute.Location);
        _namespaces.PushScope();
        foreach (var attribute in attributes)
        {
            if (attribute.Name == "xmlns") AddNamespace("", attribute.Value);
            else if (attribute.Prefix == "xmlns") AddNamespace(attribute.LocalName, attribute.Value);
        }
        var expandedNames = new HashSet<(string, string)>();
        string lang = XmlLang;
        XmlSpace space = XmlSpace;
        for (int i = 0; i < attributes.Count; i++)
        {
            var attribute = attributes[i];
            string uri = attribute.Name == "xmlns" || attribute.Prefix == "xmlns" ? XmlnsUri
                : attribute.Prefix.Length == 0 ? "" : ResolvePrefix(attribute.Prefix);
            attribute = attribute with { NamespaceUri = Atom(uri) };
            attributes[i] = attribute;
            if (!expandedNames.Add((attribute.LocalName, uri))) Error("Duplicate expanded attribute name.");
            if (uri == XmlUri && attribute.LocalName == "lang") lang = attribute.Value;
            if (uri == XmlUri && attribute.LocalName == "space")
                space = attribute.Value.AsSpan().Trim(" \t\r\n") switch
                {
                    "default" => XmlSpace.Default, "preserve" => XmlSpace.Preserve,
                    _ => throw new ParserFailure(ParserErrorCode.InvalidXmlSpace,
                        "xml:space requires 'default' or 'preserve'.", _input.Location)
                };
        }
        var (prefix, local) = SplitName(name);
        if (prefix == "xmlns") Error("The xmlns prefix cannot name an element.");
        _node = new Node(XmlNodeType.Element, Atom(name), Atom(local), Atom(prefix),
            Atom(ResolvePrefix(prefix)), Depth: _elements.Count, Empty: empty, Location: origin)
            { Attributes = attributes };
        _elements.Push(new ElementFrame(_node, origin.EntityId, lang, space));
        _rootSeen = true;
        _pendingPop = empty;
    }

    private void ReadEndElement(SourceLocation origin)
    {
        _input.Read();
        string name = _lexer.ReadQName();
        SkipSpace(); Expect('>');
        if (_elements.Count == 0) Error("Unexpected end element.");
        var frame = _elements.Peek();
        if (frame.Start.Name != name)
            Error("End element does not match its start element/entity.");
        if (frame.EntityId != origin.EntityId)
            _input.Throw(ParserErrorCode.EntityBoundaryMismatch,
                "End element does not match its start element/entity.", origin,
                entityBoundaryReason: EntityBoundaryFailureReason.MatchingEndTagCrossesEntity);
        _node = frame.Start with { Type = XmlNodeType.EndElement, Empty = false, Location = origin, Attributes = [] };
        _pendingPop = true;
    }

    private void AddNamespace(string prefix, string uri)
    {
        if (prefix == "xmlns" || uri == XmlnsUri || (uri == XmlUri && prefix != "xml") ||
            (prefix == "xml" && uri != XmlUri) || (!_input.Xml11 && prefix.Length != 0 && uri.Length == 0))
            Error("Invalid namespace declaration.");
        _namespaces.AddNamespace(prefix, Atom(uri));
    }

    private string ResolvePrefix(string prefix)
    {
        string? uri = _namespaces.LookupNamespace(prefix);
        if (uri is null || (prefix.Length != 0 && uri.Length == 0)) Error("Undeclared namespace prefix.");
        return uri!;
    }

    private void ReadDoctype(SourceLocation origin)
    {
        HasExternalSubset = null;
        Expect("DOCTYPE");
        bool prohibited = !_allowDtd && !_xml11ElementDeclarations;
        // In XML 1.0 the keyword alone proves a placement error after the root starts.
        // Keep XML 1.1's policy-first behavior and do not peek into a prohibited header.
        if (!(_input.Xml11 && prohibited) && (_doctypeSeen || _rootSeen || _elements.Count != 0))
            Error("DOCTYPE must occur once before the root.");
        if (prohibited) _input.Throw(ParserErrorCode.DtdProhibited, "DTD processing is prohibited.");
        if (_allowDtd && _input.Peek() < 0) Truncated();
        RequireSpace();
        string name = _lexer.ReadQName();
        bool separated = SkipSpace();
        if (_input.Peek() is not ('[' or '>'))
        {
            if (_allowDtd && _input.Peek() < 0)
                _input.Throw(ParserErrorCode.TruncatedToken, "Truncated DOCTYPE header.");
            if (!separated) Error("Whitespace required before an external identifier.");
            string keyword = _lexer.ReadName();
            if (_allowDtd && _input.Peek() < 0 &&
                ("SYSTEM".StartsWith(keyword, StringComparison.Ordinal) || "PUBLIC".StartsWith(keyword, StringComparison.Ordinal)))
                _input.Throw(ParserErrorCode.TruncatedToken, "Truncated DOCTYPE external identifier keyword.");
            if (keyword is "SYSTEM" or "PUBLIC")
            {
                // Only XML 1.0 allowDtd refines the historical early policy denial.
                if (_allowDtd)
                {
                    _lexer.ReadRequiredExternalIdentifier(keyword, retain: false);
                    SkipSpace();
                    if (_input.Peek() < 0)
                        _input.Throw(ParserErrorCode.TruncatedToken, "Truncated DOCTYPE header.");
                    if (_input.Peek() is not ('[' or '>'))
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
        if (_input.Peek() == '[')
        {
            _lexer.AllowUnresolvedReferences = Standalone != true;
            _input.Read();
            _input.BeginCapture();
            model = _lexer.ReadModel(stopAtEndBracket: true, retainEntityValueReferences: Standalone == true);
            subset = _input.EndCapture();
            Expect(']'); SkipSpace();
        }
        Expect('>');
        // Whole-document boundary only; preloading Input is trusted test instrumentation, not this profile.
        // Empty internal first-wins bindings cannot supply PE declarations; all expansion gates still apply.
        // ponytail: unused nonempty bindings also reject; per-inclusion provenance before widening this profile.
        if (Standalone == true && model?.HasParameterEntityReferences == true &&
            model.Entities.Values.FirstOrDefault(e => e.IsParameter && (e.IsExternal || e.Text.Length != 0)) is { } binding)
        {
            string kind = binding.IsExternal ? "external" : "nonempty internal";
            string label = binding.Name.Length <= 64 ? binding.Name : binding.Name[..(char.IsHighSurrogate(binding.Name[63]) ? 63 : 64)] + "…";
            _input.Throw(ParserErrorCode.UnsupportedDtdProfile,
                $"Standalone documents with parameter entity references exclude the {kind} parameter binding '{label}'.",
                binding.Origin?.Location ?? origin);
        }
        if (Standalone == true && model is not null) _lexer.RequireDeclaredEntityValueReferences();
        Dtd = model ?? new DtdModel(new(), new(), new(), new(), false);
        _defaults = Dtd.Attributes.Values.ToLookup(d => d.ElementName, StringComparer.Ordinal);
        _doctypeSeen = true;
        _node = new Node(XmlNodeType.DocumentType, Atom(name), Atom(name), Value: subset, Location: origin);
    }

    private void ReadInstruction(SourceLocation origin)
    {
        _input.Read();
        string target = _lexer.ReadProcessingInstructionTarget();
        if (target == "xml" && _atStart) { ReadDeclaration(origin); return; }
        if (_atStart) _streamInput?.CompleteEncoding(null);
        _lexer.ReadProcessingInstruction(origin, _publishProcessingInstruction, target);
    }

    private void ReadDeclaration(SourceLocation origin)
    {
        if (_input.Peek() < 0) Truncated();
        RequireSpace();
        if (_input.Peek() < 0) Truncated(); // Whitespace may have exhausted the input.
        _input.BeginCapture();
        var attributes = new List<AttributeNode>(3);
        ReadField("version");
        bool separated = SkipSpace();
        if (_input.Peek() == 'e')
        {
            if (!separated) Error("Whitespace required between declaration attributes.");
            ReadField("encoding");
            separated = SkipSpace();
        }
        if (_input.Peek() == 's')
        {
            if (!separated) Error("Whitespace required between declaration attributes.");
            ReadField("standalone");
            SkipSpace();
        }
        if (_input.Peek() < 0) Truncated(); // EndCapture requires an active input.
        string text = _input.EndCapture().TrimEnd(' ', '\t', '\r', '\n');
        Expect('?'); Expect('>');
        string version = attributes[0].Value;
        if (!version.StartsWith("1.", StringComparison.Ordinal) || version.Length < 3 ||
            version.AsSpan(2).ContainsAnyExceptInRange('0', '9')) Error("Invalid XML version.");
        int index = 1;
        if (index < attributes.Count && attributes[index].Name == "encoding")
        {
            string encoding = attributes[index++].Value;
            if (encoding.Length == 0 || !char.IsAsciiLetter(encoding[0]) ||
                encoding.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch is not ('.' or '_' or '-')))
                Error("Invalid XML encoding name.");
        }
        if (index < attributes.Count && attributes[index].Value is not ("yes" or "no"))
            Error("Invalid XML standalone value.");
        if (_input.Xml11 && version != "1.1")
            _input.Throw(ParserErrorCode.UnsupportedXml11Profile, "The selected XML 1.1 profile requires version=1.1.");
        _streamInput?.CompleteEncoding(attributes.Count > 1 && attributes[1].Name == "encoding" ? attributes[1].Value : null);
        // Do not peek here: payload bytes must not be decoded before encoding selection.
        _input.Xml11DeclarationComplete = true;
        Standalone = attributes[^1].Name == "standalone" ? attributes[^1].Value == "yes" : null;
        // XML 1.0 §2.11 applies to physical separators retained in the declaration value.
        if (!_input.Xml11 && text.Contains('\r'))
            text = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        _node = new Node(XmlNodeType.XmlDeclaration, "xml", "xml", Value: text, Location: origin) { Attributes = attributes };

        void ReadField(string name)
        {
            var location = _input.Location;
            Expect(name);
            SkipSpace(); Expect('='); SkipSpace();
            int quote = _input.Read();
            if (quote < 0) Truncated();
            if (quote is not ('\'' or '"')) Error("Quoted XML declaration value required.");
            var value = new StringBuilder();
            while (_input.Peek() != quote)
            {
                int ch = _input.Read();
                if (ch < 0) Truncated();
                if (ch > 127 || ch < 0x20 || ch is '&' or '<') Error("Invalid XML declaration value.");
                value.Append((char)ch);
            }
            _input.Read();
            attributes.Add(Attribute(name, value.ToString(), false, (char)quote, location));
        }
    }

    private void ReadCData(SourceLocation origin)
    {
        if (_elements.Count == 0) Error("CDATA requires an open document element.");
        Expect("[CDATA[");
        var value = new StringBuilder();
        int brackets = 0;
        while (true)
        {
            int ch = _input.Peek();
            if (ch < 0) Truncated();
            if (ch == ']') { _input.Read(); brackets++; continue; }
            if (ch == '>' && brackets >= 2)
            {
                _input.Read();
                value.Append(']', brackets - 2);
                break;
            }
            value.Append(']', brackets);
            brackets = 0;
            _lexer.ReadXmlCharacter(value);
        }
        if (_observeChildrenContent) ObserveChildrenContent(ChildrenContentViolationKind.CData, origin);
        _node = ValueNode(XmlNodeType.CDATA, value.ToString(), origin);
    }

    private Node ReferenceNode(UnresolvedEntityReference reference, int depth) =>
        new(XmlNodeType.EntityReference, Atom(reference.Name), Atom(reference.Name), Depth: depth,
            Location: reference.Location) { Reference = reference };

    private Node ValueNode(XmlNodeType type, string value, SourceLocation location) =>
        new(type, Value: value, Depth: _elements.Count, Location: location);
    private AttributeNode Attribute(string name, string value, bool isDefault, char quote, SourceLocation location)
    {
        var (prefix, local) = SplitName(name);
        return new(Atom(name), Atom(local), Atom(prefix), "", value, isDefault, quote, location);
    }
    private static (string Prefix, string Local) SplitName(string name)
    {
        int colon = name.IndexOf(':');
        return colon < 0 ? ("", name) : (name[..colon], name[(colon + 1)..]);
    }
    private string Atom(string text) => _nameTable.Add(text);
    private bool SkipSpace()
    {
        bool found = false;
        while (_input.Peek() is ' ' or '\t' or '\r' or '\n') { _input.Read(); found = true; }
        return found;
    }
    private void RequireSpace() { if (!SkipSpace()) Error("Whitespace required."); }
    private void Expect(char expected)
    {
        int ch = _input.Peek();
        if (ch < 0) Truncated();
        if (ch != expected) Error($"Expected '{expected}'.");
        _input.Read();
    }
    private void Expect(string text) { foreach (char ch in text) Expect(ch); }
    private void Truncated() => _input.Throw(ParserErrorCode.TruncatedToken, "Truncated XML document token.");
    private void Error(string message) => _input.Throw(ParserErrorCode.MalformedDocument, message);
}
