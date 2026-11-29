using System.Xml;
using System.Net;
using System.Runtime.ExceptionServices;

namespace System.Text.Xml;

/// <summary>Checks all consumed nodes, including skipped subtrees and converter reads.</summary>
internal sealed partial class DepthLimitedXmlReader(XmlReader inner, int maxDepth, BomObservingStream? transport = null, bool trustedDtdSubset = false, bool factoryNativeReader = false) : XmlReader, IXmlLineInfo, IXmlNamespaceResolver
{
    private ExceptionDispatchInfo? _failure;
    private readonly bool _factoryCandidateReader;
    private readonly bool _normalizeParserFailures;
    private readonly XmlReaderSettings? _candidateSettings;

    // Only this typed seam proves candidate provenance; factories pass the same frozen
    // options used to construct the parser. Injected readers keep prior behavior.
    internal DepthLimitedXmlReader(Internal.Reader.CandidateXmlReader candidate, XmlSerializerOptions options, bool normalizeParserFailures = false)
        : this(candidate, options.MaxDepth, trustedDtdSubset: options.AllowDtd)
    {
        _factoryCandidateReader = true;
        _normalizeParserFailures = normalizeParserFailures;
        _candidateSettings = new XmlReaderSettings
        {
            Async = true,
            DtdProcessing = options.AllowDtd ? DtdProcessing.Parse : DtdProcessing.Prohibit,
            MaxCharactersInDocument = options.MaxCharactersInDocument,
            MaxCharactersFromEntities = options.MaxCharactersFromEntities,
            ConformanceLevel = ConformanceLevel.Document,
            CheckCharacters = true,
            CloseInput = false
        };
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
            ((Internal.Reader.CandidateXmlReader)inner).PrimeDecodedInput(allowDtd: trustedDtdSubset);
            ThrowIfFailed();
        }
        catch (Exception error)
        {
            ThrowIfFailed();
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
        if (!_factoryCandidateReader || !_normalizeParserFailures || !trustedDtdSubset || !EventObservation)
            throw new InvalidOperationException("Internal-DTD validation requires the public candidate event facade.");
        var candidate = (Internal.Reader.CandidateXmlReader)inner;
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
            if (NodeType == XmlNodeType.DocumentType)
            {
                documentTypeName = Name;
                var model = candidate.Dtd!; // Published together with the actual DOCTYPE event.
                content = new(model, documentTypeName, candidate.Standalone == true);
                attributes = new(model, candidate.Standalone == true, fourthEdition: candidate.Input.FourthEdition);
            }
            else if (NodeType == XmlNodeType.EntityReference)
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
                    case XmlNodeType.Element:
                        content.ObserveElement(Name, IsEmptyElement, location);
                        // Empty starts close themselves in the content helper. Attributes
                        // use actual event navigation/default flags, never GetAttribute/Value.
                        attributes.ObserveElement(this);
                        break;
                    case XmlNodeType.EndElement:
                        content.ObserveEndElement(Name, location);
                        break;
                    case XmlNodeType.Text:
                    case XmlNodeType.Whitespace:
                    case XmlNodeType.SignificantWhitespace:
                    case XmlNodeType.CDATA:
                    case XmlNodeType.Comment:
                    case XmlNodeType.ProcessingInstruction:
                        content.ObserveContent(NodeType, Value, location);
                        break;
                }
            }
            RetainDiagnostics();
            // A helper can stop on its own evidence/work ceiling before navigating
            // attributes. Still inspect actual missing-reference events, even after
            // unknown content; never flatten a value or infer a replacement.
            if (NodeType == XmlNodeType.Element &&
                (!contentAvailable || attributes is not { IsComplete: true }))
            {
                try
                {
                    for (int i = 0; i < AttributeCount; i++)
                    {
                        MoveToAttribute(i);
                        while (ReadAttributeValue())
                        {
                            if (NodeType != XmlNodeType.EntityReference) continue;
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
        bool eof = EOF && ReadState == ReadState.EndOfFile;
        if (eof && contentAvailable)
        {
            content?.Finish();
            attributes?.Finish();
        }
        RetainDiagnostics();
        bool complete = eof && documentTypeName is not null && contentAvailable && attributeValuesAvailable &&
            !candidate.ChildrenContentEvidenceIncomplete && content is { IsComplete: true } &&
            attributes is { IsComplete: true };
        return new XmlDtdValidationResult(eof, complete, documentTypeName, candidate.Standalone, first);

        void RetainDiagnostics()
        {
            // Deterministic observation order: declarations/ordinary content, attributes,
            // then parser-site E15. This is not a source-position sort across entities.
            first ??= content?.FirstDiagnostic;
            if (first is null && attributes?.FirstDiagnostic is { } attribute)
                first = (attribute.Rule.Replace(" ", "", StringComparison.Ordinal), attribute.Message, attribute.Location);
            if (candidate.FirstChildrenContentViolation is { } violation)
                first ??= ("ElementValid", "A children content model contains character data from a reference, non-whitespace text or CDATA.", violation.Location);
        }
    }

    // Observation only: each mutable snapshot is detached from parser policy and other callers.
    // Native/injected wrappers retain XmlReader's inherited null Settings, not inner.Settings.
    public override XmlReaderSettings? Settings => _candidateSettings?.Clone() ?? base.Settings;

    internal bool IsFactoryCandidateReader => _factoryCandidateReader;
    private bool FactoryReader => factoryNativeReader || _factoryCandidateReader;
    // DTD chunking remains excluded. Candidate chunks copy already materialized values.
    private bool FactoryValueChunks => FactoryReader && !trustedDtdSubset;
    private bool _factoryOperationPending;
    private bool _published;

    private void CheckFactoryOperationPending()
    {
        if (!_factoryOperationPending) return;
        var error = new InvalidOperationException(_factoryCandidateReader
            ? "Nested reads are not supported while a candidate reader operation is pending."
            : "Nested reads are not supported while a native reader operation is pending.");
        _failure ??= ExceptionDispatchInfo.Capture(error);
        _failure.Throw();
    }

    public override bool CanReadValueChunk => FactoryValueChunks;

    // Only the proven candidate has fully materialized values: these operations do no I/O.
    public override Task<string> GetValueAsync() => _factoryCandidateReader
        ? Task.FromResult(Value) : base.GetValueAsync();

    public override Task<int> ReadValueChunkAsync(char[] buffer, int index, int count) => _factoryCandidateReader
        ? Task.FromResult(ReadValueChunk(buffer, index, count)) : base.ReadValueChunkAsync(buffer, index, count);

    public override int ReadValueChunk(char[] buffer, int index, int count)
    {
        CheckFactoryOperationPending();
        if (!FactoryValueChunks) return base.ReadValueChunk(buffer, index, count);
        ThrowIfFailed();
        if (!_published || inner.ReadState != ReadState.Interactive)
            throw new InvalidOperationException("A successfully published node is required to read a value chunk.");
        if (!inner.HasValue) throw new InvalidOperationException("The current node has no value to read in chunks.");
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
            _failure ??= CaptureFailure(error);
            if (_normalizeParserFailures && error is Internal.Reader.ParserFailure) _failure.Throw();
            throw;
        }
        finally
        {
            _factoryOperationPending = false;
        }
    }
    private bool _checkDtdNamespaces;
    private Dictionary<string, string>? _namespaceOverrides;
    private List<(int Depth, string Prefix, string? Previous)>? _namespaceChanges;
    private int _scopeExitDepth = -1;
    private readonly long _namespaceWorkLimit = inner.Settings is { MaxCharactersInDocument: > 0 } settings ? settings.MaxCharactersInDocument : 1024 * 1024;
    private long _namespaceWork;
    private bool _namespaceWorkExceeded;
    private bool _namespaceWorkRequired;

    private void ChargeNamespaceWork(long units)
    {
        // Saturate while corrections are absent: ordinary native documents have no new limit.
        if (units > _namespaceWorkLimit - _namespaceWork) _namespaceWorkExceeded = true;
        else _namespaceWork += units;
        CheckNamespaceWork();
    }

    private void CheckNamespaceWork()
    {
        if (_namespaceWorkRequired && _namespaceWorkExceeded)
            throw new XmlException("XML namespace comparison resource limit exceeded.", null, LineNumber, LinePosition);
    }

    private bool NamespaceEquals(string? left, string? right)
    {
        if (ReferenceEquals(left, right)) return true;
        if (left is null || right is null || left.Length != right.Length) return false;
        ChargeNamespaceWork((long)left.Length + right.Length);
        return string.Equals(left, right, StringComparison.Ordinal);
    }

    private sealed class NamespaceComparer(DepthLimitedXmlReader owner) : IEqualityComparer<string>
    {
        public bool Equals(string? left, string? right) => owner.NamespaceEquals(left, right);
        public int GetHashCode(string value)
        {
            owner.ChargeNamespaceWork(value.Length);
            return StringComparer.Ordinal.GetHashCode(value);
        }
    }

    internal void ThrowIfFailed() => _failure?.Throw();

    private ExceptionDispatchInfo CaptureFailure(Exception error) => ExceptionDispatchInfo.Capture(
        _normalizeParserFailures && error is Internal.Reader.ParserFailure failure
            ? new XmlProcessingException(failure.RawMessage, failure, failure.LineNumber, failure.LinePosition)
            : error);

    private void CheckCandidateNavigation()
    {
        // Normalize resolver-fence failures even when caller code catches them inside its callback.
        // Passive observations remain available; private/injected candidates retain their old path.
        if (!_normalizeParserFailures) return;
        try { ((Internal.Reader.CandidateXmlReader)inner).CheckTypedContentConversion(); }
        catch (Internal.Reader.ParserFailure error)
        {
            _failure ??= CaptureFailure(error);
            _failure.Throw();
            throw;
        }
    }

    // Native/injected framework readers retain their compatibility error contract
    // until that route is removed. Owned candidate guards use the owned exception.
    private Exception GuardError(string message, int lineNumber = 0, int linePosition = 0) =>
        _factoryCandidateReader ? new XmlProcessingException(message, null, lineNumber, linePosition)
            : new XmlException(message, null, lineNumber, linePosition);

    private bool EventObservation => _factoryCandidateReader && ((Internal.Reader.CandidateXmlReader)inner).EventObservation;

    private void CheckEventValueOperation()
    {
        if (!EventObservation) return;
        CheckFactoryOperationPending();
        ThrowIfFailed();
        CheckCandidateNavigation();
        throw new NotSupportedException("Composite value operations are unsupported by the event reader; use Read and ReadAttributeValue.");
    }

    // Framework collectors may stop at an unresolvable reference and return a prefix.
    // Refuse them before navigation; a subtree wrapper would reintroduce those collectors.
    public override object ReadContentAsObject()
    {
        CheckEventValueOperation();
        if (!_normalizeParserFailures) return base.ReadContentAsObject();
        return ReadDirectContentValue<object>(nameof(ReadContentAsObject), "Object");
    }

    public override object ReadElementContentAsObject()
    {
        CheckEventValueOperation();
        if (!_normalizeParserFailures) return base.ReadElementContentAsObject();
        return ReadDirectElementValue<object>(nameof(ReadElementContentAsObject), nameof(ReadContentAsObject), "Object");
    }

    public override object ReadElementContentAsObject(string localName, string namespaceURI)
    {
        CheckEventValueOperation();
        if (!_normalizeParserFailures) return base.ReadElementContentAsObject(localName, namespaceURI);
        CheckDirectElementName(localName, namespaceURI);
        return ReadElementContentAsObject();
    }

    public override bool ReadContentAsBoolean()
    {
        CheckEventValueOperation();
        if (!_normalizeParserFailures) return base.ReadContentAsBoolean();
        return ReadDirectContentValue<bool>(nameof(ReadContentAsBoolean), "Boolean");
    }

    public override bool ReadElementContentAsBoolean()
    {
        CheckEventValueOperation();
        if (!_normalizeParserFailures) return base.ReadElementContentAsBoolean();
        return ReadDirectElementValue<bool>(nameof(ReadElementContentAsBoolean), nameof(ReadContentAsBoolean), "Boolean");
    }

    public override bool ReadElementContentAsBoolean(string localName, string namespaceURI)
    {
        CheckEventValueOperation();
        if (!_normalizeParserFailures) return base.ReadElementContentAsBoolean(localName, namespaceURI);
        CheckDirectElementName(localName, namespaceURI);
        return ReadElementContentAsBoolean();
    }

    public override DateTime ReadContentAsDateTime()
    {
        CheckEventValueOperation();
        if (!_normalizeParserFailures) return base.ReadContentAsDateTime();
        return ReadDirectContentValue<DateTime>(nameof(ReadContentAsDateTime), "DateTime");
    }

    public override DateTime ReadElementContentAsDateTime()
    {
        CheckEventValueOperation();
        if (!_normalizeParserFailures) return base.ReadElementContentAsDateTime();
        return ReadDirectElementValue<DateTime>(nameof(ReadElementContentAsDateTime), nameof(ReadContentAsDateTime), "DateTime");
    }

    public override DateTime ReadElementContentAsDateTime(string localName, string namespaceURI)
    {
        CheckEventValueOperation();
        if (!_normalizeParserFailures) return base.ReadElementContentAsDateTime(localName, namespaceURI);
        CheckDirectElementName(localName, namespaceURI);
        return ReadElementContentAsDateTime();
    }

    public override DateTimeOffset ReadContentAsDateTimeOffset()
    {
        CheckEventValueOperation();
        if (!_normalizeParserFailures) return base.ReadContentAsDateTimeOffset();
        return ReadDirectContentValue<DateTimeOffset>(nameof(ReadContentAsDateTimeOffset), "DateTimeOffset");
    }

    public override double ReadContentAsDouble()
    {
        CheckEventValueOperation();
        if (!_normalizeParserFailures) return base.ReadContentAsDouble();
        return ReadDirectContentValue<double>(nameof(ReadContentAsDouble), "Double");
    }

    public override double ReadElementContentAsDouble()
    {
        CheckEventValueOperation();
        if (!_normalizeParserFailures) return base.ReadElementContentAsDouble();
        return ReadDirectElementValue<double>(nameof(ReadElementContentAsDouble), nameof(ReadContentAsDouble), "Double");
    }

    public override double ReadElementContentAsDouble(string localName, string namespaceURI)
    {
        CheckEventValueOperation();
        if (!_normalizeParserFailures) return base.ReadElementContentAsDouble(localName, namespaceURI);
        CheckDirectElementName(localName, namespaceURI);
        return ReadElementContentAsDouble();
    }

    public override float ReadContentAsFloat()
    {
        CheckEventValueOperation();
        if (!_normalizeParserFailures) return base.ReadContentAsFloat();
        return ReadDirectContentValue<float>(nameof(ReadContentAsFloat), "Float");
    }

    public override float ReadElementContentAsFloat()
    {
        CheckEventValueOperation();
        if (!_normalizeParserFailures) return base.ReadElementContentAsFloat();
        return ReadDirectElementValue<float>(nameof(ReadElementContentAsFloat), nameof(ReadContentAsFloat), "Float");
    }

    public override float ReadElementContentAsFloat(string localName, string namespaceURI)
    {
        CheckEventValueOperation();
        if (!_normalizeParserFailures) return base.ReadElementContentAsFloat(localName, namespaceURI);
        CheckDirectElementName(localName, namespaceURI);
        return ReadElementContentAsFloat();
    }

    public override decimal ReadContentAsDecimal()
    {
        CheckEventValueOperation();
        if (!_normalizeParserFailures) return base.ReadContentAsDecimal();
        return ReadDirectContentValue<decimal>(nameof(ReadContentAsDecimal), "Decimal");
    }

    public override decimal ReadElementContentAsDecimal()
    {
        CheckEventValueOperation();
        if (!_normalizeParserFailures) return base.ReadElementContentAsDecimal();
        return ReadDirectElementValue<decimal>(nameof(ReadElementContentAsDecimal), nameof(ReadContentAsDecimal), "Decimal");
    }

    public override decimal ReadElementContentAsDecimal(string localName, string namespaceURI)
    {
        CheckEventValueOperation();
        if (!_normalizeParserFailures) return base.ReadElementContentAsDecimal(localName, namespaceURI);
        CheckDirectElementName(localName, namespaceURI);
        return ReadElementContentAsDecimal();
    }

    public override int ReadContentAsInt()
    {
        CheckEventValueOperation();
        if (!_normalizeParserFailures) return base.ReadContentAsInt();
        return ReadDirectContentValue<int>(nameof(ReadContentAsInt), "Int");
    }

    public override int ReadElementContentAsInt()
    {
        CheckEventValueOperation();
        if (!_normalizeParserFailures) return base.ReadElementContentAsInt();
        return ReadDirectElementValue<int>(nameof(ReadElementContentAsInt), nameof(ReadContentAsInt), "Int");
    }

    public override int ReadElementContentAsInt(string localName, string namespaceURI)
    {
        CheckEventValueOperation();
        if (!_normalizeParserFailures) return base.ReadElementContentAsInt(localName, namespaceURI);
        CheckDirectElementName(localName, namespaceURI);
        return ReadElementContentAsInt();
    }

    public override long ReadContentAsLong()
    {
        CheckEventValueOperation();
        if (!_normalizeParserFailures) return base.ReadContentAsLong();
        return ReadDirectContentValue<long>(nameof(ReadContentAsLong), "Long");
    }

    public override long ReadElementContentAsLong()
    {
        CheckEventValueOperation();
        if (!_normalizeParserFailures) return base.ReadElementContentAsLong();
        return ReadDirectElementValue<long>(nameof(ReadElementContentAsLong), nameof(ReadContentAsLong), "Long");
    }

    public override long ReadElementContentAsLong(string localName, string namespaceURI)
    {
        CheckEventValueOperation();
        if (!_normalizeParserFailures) return base.ReadElementContentAsLong(localName, namespaceURI);
        CheckDirectElementName(localName, namespaceURI);
        return ReadElementContentAsLong();
    }

    public override string ReadContentAsString()
    {
        CheckEventValueOperation();
        if (!_normalizeParserFailures) return base.ReadContentAsString();
        return ReadDirectContentValue<string>(nameof(ReadContentAsString), "String");
    }

    public override string ReadElementContentAsString()
    {
        CheckEventValueOperation();
        if (!_normalizeParserFailures) return base.ReadElementContentAsString();
        return ReadDirectElementValue<string>(nameof(ReadElementContentAsString), nameof(ReadContentAsString), "String");
    }

    public override string ReadElementContentAsString(string localName, string namespaceURI)
    {
        CheckEventValueOperation();
        if (!_normalizeParserFailures) return base.ReadElementContentAsString(localName, namespaceURI);
        CheckDirectElementName(localName, namespaceURI);
        return ReadElementContentAsString();
    }

    // Compatibility collection ordering adapted from .NET runtime v10.0.8 XmlReader.cs (MIT).
    // See experiments/System.Text.Xml.Reader/DOTNET-LICENSE.txt.
    private T ReadDirectContentValue<T>(string methodName, string typeLabel)
    {
        // Collect outside the lexical catch: caller and transport failures are not conversions.
        string content = ReadDirectContentString(methodName);
        try
        {
            return ParseDirectScalar<T>(content);
        }
        catch (FormatException error)
        {
            throw new XmlProcessingException($"Content cannot be converted to the type {typeLabel}.",
                error, LineNumber, LinePosition, BaseURI);
        }
    }

    private static T ParseDirectScalar<T>(string content) =>
        (T)Scalar.Parse(content, typeof(T) == typeof(object) ? typeof(string) : typeof(T));

    private T ReadDirectElementValue<T>(string methodName, string contentMethodName, string typeLabel)
    {
        if (!StartDirectElementContent(methodName))
            // Empty elements advance before conversion and retain the raw lexical exception.
            return ParseDirectScalar<T>(string.Empty);

        T content = ReadDirectContentValue<T>(contentMethodName, typeLabel);
        FinishDirectElementContent();
        return content;
    }

    private string ReadDirectContentString(string methodName)
    {
        CheckStringCollectorOperation();
        if (NodeType is not (XmlNodeType.Attribute or XmlNodeType.Text or XmlNodeType.CDATA or
            XmlNodeType.EntityReference or XmlNodeType.ProcessingInstruction or XmlNodeType.Comment or
            XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace or XmlNodeType.EndElement or XmlNodeType.EndEntity))
            throw StringCollectorNodeError(methodName, elementContent: false);

        if (NodeType == XmlNodeType.Attribute) return Value;
        string? first = null;
        StringBuilder? combined = null;
        while (true)
        {
            XmlNodeType kind = NodeType;
            if (kind is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace)
            {
                // Value observes only the remainder after a partial value-chunk read.
                string part = Value;
                if (first is null) first = part;
                else (combined ??= new StringBuilder(first)).Append(part);
            }
            else if (kind == XmlNodeType.EntityReference && CanResolveEntity)
                ResolveEntity();
            else if (kind is not (XmlNodeType.Comment or XmlNodeType.ProcessingInstruction or XmlNodeType.EndEntity))
                break;

            // Attribute-value text must stay on its attribute, not advance the document.
            if (AttributeCount == 0)
            {
                if (!Read()) break;
            }
            else if (!ReadAttributeValue()) break;
        }
        return combined?.ToString() ?? first ?? string.Empty;
    }

    private bool StartDirectElementContent(string methodName)
    {
        CheckStringCollectorOperation();
        if (NodeType != XmlNodeType.Element)
            throw StringCollectorNodeError(methodName, elementContent: true);

        bool empty = IsEmptyElement;
        Read();
        if (empty) return false;
        if (NodeType == XmlNodeType.EndElement)
        {
            Read();
            return false;
        }
        if (NodeType == XmlNodeType.Element)
            throw new XmlProcessingException("ReadElementContentAs() methods cannot be called on an element that has child elements.",
                null, LineNumber, LinePosition, BaseURI);
        return true;
    }

    private void FinishDirectElementContent()
    {
        if (NodeType != XmlNodeType.EndElement)
            // The prior finishing diagnostic carries no source location.
            throw new XmlProcessingException($"'{NodeType}' is an invalid XmlNodeType.");
        Read();
    }

    private void CheckDirectElementName(string localName, string namespaceURI)
    {
        ArgumentException.ThrowIfNullOrEmpty(localName);
        ArgumentNullException.ThrowIfNull(namespaceURI);
        CheckStringCollectorOperation();
        if (NodeType != XmlNodeType.Element)
            throw new XmlProcessingException($"'{NodeType}' is an invalid XmlNodeType.",
                null, LineNumber, LinePosition, BaseURI);
        if (LocalName != localName || NamespaceURI != namespaceURI)
            throw new XmlProcessingException($"Element '{localName}' with namespace name '{namespaceURI}' was not found.",
                null, LineNumber, LinePosition, BaseURI);
    }

    private void CheckStringCollectorOperation()
    {
        CheckFactoryOperationPending();
        // Intentionally prefer the first captured failure to a later wrong-node error,
        // even when the inherited collector would have rejected the node before reading.
        ThrowIfFailed();
        CheckCandidateNavigation();
    }

    private InvalidOperationException StringCollectorNodeError(string methodName, bool elementContent)
    {
        string message = $"The {methodName} method is not supported on node type {NodeType}.";
        if (!elementContent) message += " If you want to read typed content of an element, use the ReadElementContentAs method.";
        return new InvalidOperationException(message + FormattableString.Invariant($" Line {LineNumber}, position {LinePosition}."));
    }
    public override object ReadElementContentAs(Type returnType, IXmlNamespaceResolver namespaceResolver)
    {
        CheckEventValueOperation();
        if (!_normalizeParserFailures || IsFrameworkContentTarget(returnType))
            return base.ReadElementContentAs(returnType, namespaceResolver);

        if (!StartDirectElementContent(nameof(ReadElementContentAs)))
            return ParseDirectContent(string.Empty, returnType, namespaceResolver, emptyElement: true);

        object content = ReadContentAs(returnType, namespaceResolver);
        FinishDirectElementContent();
        return content;
    }

    public override object ReadElementContentAs(Type returnType, IXmlNamespaceResolver namespaceResolver, string localName, string namespaceURI)
    {
        if (!_normalizeParserFailures)
            return base.ReadElementContentAs(returnType, namespaceResolver, localName, namespaceURI);
        CheckEventValueOperation();
        CheckDirectElementName(localName, namespaceURI);
        return ReadElementContentAs(returnType, namespaceResolver);
    }

    // Transitional framework XML value representations only, not an unsupported-BCL
    // fallback. Runtime array metadata also preserves the prior non-vector rank behavior.
    // Do not probe arbitrary caller-supplied Type wrappers before content collection.
    private static bool IsFrameworkContentTarget(Type? returnType)
    {
        if (returnType is null || returnType.GetType() != typeof(string).GetType()) return false;
        if (returnType == typeof(global::System.Xml.Schema.XmlAtomicValue) ||
            returnType == typeof(global::System.Xml.XPath.XPathItem) ||
            returnType == typeof(global::System.Xml.XPath.XPathNavigator)) return true;
        if (!returnType.IsArray) return false;
        Type? itemType = returnType.GetElementType();
        return itemType == typeof(global::System.Xml.Schema.XmlAtomicValue) ||
            itemType == typeof(global::System.Xml.XPath.XPathItem) ||
            itemType == typeof(global::System.Xml.XPath.XPathNavigator) ||
            (itemType == typeof(XmlQualifiedName) && returnType != typeof(XmlQualifiedName[]));
    }

    private object ReadDirectContent(Type returnType, IXmlNamespaceResolver? namespaceResolver)
    {
        // Collection failures retain their original identity and sticky reader state.
        string content = ReadDirectContentString(nameof(ReadContentAs));
        try
        {
            return ParseDirectContent(content, returnType, namespaceResolver);
        }
        catch (Exception error) when (error is FormatException or InvalidCastException)
        {
            throw new XmlProcessingException($"Content cannot be converted to the type {returnType.ToString()}.",
                error, LineNumber, LinePosition);
        }
    }

    private object ParseDirectContent(string content, Type returnType, IXmlNamespaceResolver? namespaceResolver, bool emptyElement = false)
    {
        if (returnType == typeof(XmlQualifiedName) || returnType == typeof(XmlQualifiedName[]))
            return ((Internal.Reader.CandidateXmlReader)inner).ParseQNameContent(content, returnType,
                ReferenceEquals(namespaceResolver, this) ? (Internal.Reader.CandidateXmlReader)inner : namespaceResolver,
                emptyElement);
        return ReaderContentConversion.ChangeType(content, returnType);
    }
    public override XmlReader ReadSubtree() { CheckEventValueOperation(); return base.ReadSubtree(); }
    public override Task<object> ReadContentAsObjectAsync() { CheckEventValueOperation(); return base.ReadContentAsObjectAsync(); }
    public override Task<string> ReadContentAsStringAsync() { CheckEventValueOperation(); return base.ReadContentAsStringAsync(); }
    public override Task<object> ReadContentAsAsync(Type returnType, IXmlNamespaceResolver? namespaceResolver)
    { CheckEventValueOperation(); return base.ReadContentAsAsync(returnType, namespaceResolver); }
    public override Task<object> ReadElementContentAsObjectAsync() { CheckEventValueOperation(); return base.ReadElementContentAsObjectAsync(); }
    public override Task<string> ReadElementContentAsStringAsync() { CheckEventValueOperation(); return base.ReadElementContentAsStringAsync(); }
    public override Task<object> ReadElementContentAsAsync(Type returnType, IXmlNamespaceResolver namespaceResolver)
    { CheckEventValueOperation(); return base.ReadElementContentAsAsync(returnType, namespaceResolver); }
    public override Task<string> ReadInnerXmlAsync() { CheckEventValueOperation(); return base.ReadInnerXmlAsync(); }
    public override Task<string> ReadOuterXmlAsync() { CheckEventValueOperation(); return base.ReadOuterXmlAsync(); }

    public override object ReadContentAs(Type returnType, IXmlNamespaceResolver? namespaceResolver)
    {
        CheckEventValueOperation();
        if (inner is not Internal.Reader.CandidateXmlReader candidate)
            return base.ReadContentAs(returnType, namespaceResolver);

        CheckFactoryOperationPending();
        ThrowIfFailed();
        try
        {
            candidate.CheckTypedContentConversion();
            object result = _normalizeParserFailures && !IsFrameworkContentTarget(returnType)
                ? ReadDirectContent(returnType, namespaceResolver)
                : returnType == typeof(XmlQualifiedName) || returnType == typeof(XmlQualifiedName[])
                    ? candidate.ReadQNameContentAs(returnType,
                        ReferenceEquals(namespaceResolver, this) ? candidate : namespaceResolver,
                        contentType => base.ReadContentAs(contentType, namespaceResolver))
                    : base.ReadContentAs(returnType, namespaceResolver);
            ThrowIfFailed();
            return result;
        }
        catch (Exception error)
        {
            // Collection may wrap a source error; preserve the first guarded failure.
            ThrowIfFailed();
            // Lexical/conversion errors are nonterminal. Resolver-navigation failures
            // fault the candidate even when the callback swallowed the initial error.
            if (candidate.ReadState == ReadState.Error)
            {
                _failure = CaptureFailure(error);
                if (_normalizeParserFailures && error is Internal.Reader.ParserFailure) _failure.Throw();
            }
            throw;
        }
    }

    // False mode has no pending awaits; Complete rejects suspension rather than blocking.
    public override bool Read() => Internal.Reader.ParserInput.Complete(ReadCoreAsync(false, default));

    public override Task<bool> ReadAsync() => _factoryCandidateReader
        ? ReadAsync(CancellationToken.None).AsTask() : base.ReadAsync();

    internal ValueTask<bool> ReadAsync(CancellationToken cancellationToken)
    {
        if (!_factoryCandidateReader)
            throw new NotSupportedException("Token-bearing reads require the proven candidate factory reader.");
        cancellationToken.ThrowIfCancellationRequested();
        return ReadCoreAsync(true, cancellationToken);
    }

    private async ValueTask<bool> ReadCoreAsync(bool asynchronous, CancellationToken cancellationToken)
    {
        CheckFactoryOperationPending();
        if (_failure is not null) return false;
        if (FactoryReader) _factoryOperationPending = true;
        if (FactoryValueChunks) _published = false;
        try
        {
            if (_checkDtdNamespaces) RestoreNamespaceOverrides();
            bool result = asynchronous
                ? await ((Internal.Reader.CandidateXmlReader)inner).ReadAsync(cancellationToken).ConfigureAwait(false)
                : inner.Read();
            if (FactoryReader) ThrowIfFailed();
            if (asynchronous) cancellationToken.ThrowIfCancellationRequested();
            if (!result) return false;
            RejectEntityReference();
            // Observe the document, not Settings: injected readers need not expose settings.
            // The proven candidate validates its own declarations and DTD namespace bindings.
            // Native/injected readers retain the existing correction and name-guard path.
            if (!_factoryCandidateReader && inner.NodeType == XmlNodeType.DocumentType)
            {
                if (trustedDtdSubset && NativeDtdNameGuard.GetNameError(inner.Value.AsSpan()) is string dtdError)
                    throw new XmlException(dtdError, null, LineNumber, LinePosition);
                _checkDtdNamespaces = true;
            }
            if (inner.NodeType == XmlNodeType.Element)
            {
                if (inner.Depth >= maxDepth)
                    throw GuardError($"XML depth exceeds the limit of {maxDepth}.");
                // Namespaces 1.0 §3: xmlns declares bindings; it cannot prefix an element.
                if (inner.Prefix == "xmlns")
                    throw GuardError("Element names must not have the reserved 'xmlns' prefix.", LineNumber, LinePosition);
                // Value/GetAttribute can flatten incomplete values; inspect their events before exposing the element.
                if (!EventObservation && inner.MoveToFirstAttribute())
                {
                    do
                    {
                        while (inner.ReadAttributeValue()) RejectEntityReference();
                    } while (inner.MoveToNextAttribute());
                    inner.MoveToElement();
                }
                if (_checkDtdNamespaces)
                {
                    CheckExpandedAttributeNames();
                    if (inner.IsEmptyElement) _scopeExitDepth = inner.Depth;
                }
            }
            else if (!_factoryCandidateReader && inner.NodeType == XmlNodeType.XmlDeclaration && DeclarationError(inner, transport: transport) is string error)
                throw new XmlException(error, null, LineNumber, LinePosition);
            if (_checkDtdNamespaces && inner.NodeType == XmlNodeType.EndElement) _scopeExitDepth = inner.Depth;
            if (FactoryReader) ThrowIfFailed();
            if (FactoryValueChunks) _published = true;
            return true;
        }
        catch (Exception error)
        {
            if (FactoryReader) ThrowIfFailed();
            _failure ??= CaptureFailure(error);
            if (_normalizeParserFailures && error is Internal.Reader.ParserFailure) _failure.Throw();
            throw;
        }
        finally
        {
            if (FactoryReader) _factoryOperationPending = false;
        }
    }
    public override string ReadInnerXml()
    {
        CheckEventValueOperation();
        if (!_normalizeParserFailures || !_factoryCandidateReader ||
            ReadState != ReadState.Interactive || NodeType != XmlNodeType.Element)
            return base.ReadInnerXml();

        using var output = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        using (var writer = new CandidateFragmentWriter(output, ((Internal.Reader.CandidateXmlReader)inner).Input.FourthEdition))
        {
            // Match XmlReader's private inner-element loop, including quote selection
            // and the final read past the enclosing end tag. All reads use this facade.
            int depth = Depth;
            while (Read() && depth < Depth)
            {
                switch (NodeType)
                {
                    case XmlNodeType.Element:
                        writer.WriteStartElement(Prefix, LocalName, NamespaceURI);
                        writer.QuoteChar = QuoteChar;
                        writer.WriteAttributes(this, false);
                        if (IsEmptyElement) writer.WriteEndElement();
                        break;
                    case XmlNodeType.Text:
                        writer.WriteString(Value);
                        break;
                    case XmlNodeType.Whitespace:
                    case XmlNodeType.SignificantWhitespace:
                        writer.WriteWhitespace(Value);
                        break;
                    case XmlNodeType.CDATA:
                        writer.WriteCData(Value);
                        break;
                    case XmlNodeType.EntityReference:
                        writer.WriteEntityRef(Name);
                        break;
                    case XmlNodeType.XmlDeclaration:
                    case XmlNodeType.ProcessingInstruction:
                        writer.WriteProcessingInstruction(Name, Value);
                        break;
                    case XmlNodeType.DocumentType:
                        writer.WriteDocType(Name, GetAttribute("PUBLIC"), GetAttribute("SYSTEM"), Value);
                        break;
                    case XmlNodeType.Comment:
                        writer.WriteComment(Value);
                        break;
                    case XmlNodeType.EndElement:
                        writer.WriteFullEndElement();
                        break;
                }
            }
            if (depth == Depth && NodeType == XmlNodeType.EndElement) Read();
        }
        return output.ToString();
    }

    public override string ReadOuterXml()
    {
        CheckEventValueOperation();
        if (!_normalizeParserFailures || !_factoryCandidateReader ||
            ReadState != ReadState.Interactive || NodeType != XmlNodeType.Element)
            return base.ReadOuterXml();

        using var output = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        using (var writer = new CandidateFragmentWriter(output, ((Internal.Reader.CandidateXmlReader)inner).Input.FourthEdition))
            writer.WriteNode(this, false);
        return output.ToString();
    }

    // Keep the legacy fragment writer's namespace, quote, empty-element and name
    // behavior. This private typed PI hook is the only generated-markup projection.
    private sealed class CandidateFragmentWriter(TextWriter output, bool fourthEdition) : XmlTextWriter(output)
    {
        public override void WriteProcessingInstruction(string name, string? text)
        {
            bool legacyName;
            // Candidate PI targets are NCNames. Select before writer effects; never
            // retry a native write that may already have emitted part of a PI.
            try { Internal.XmlNameValidation.VerifyFourthEditionNCName(name); legacyName = true; }
            catch (XmlProcessingException) { legacyName = false; }
            if (legacyName)
            {
                base.WriteProcessingInstruction(name, text);
                return;
            }

            var bytes = new System.Buffers.ArrayBufferWriter<byte>();
            var pi = new Utf8XmlWriter(bytes, fourthEdition ? Xml10Edition.Fourth : Xml10Edition.Fifth,
                maxDepth: 1, maxNameLength: int.MaxValue,
                maxAttributes: 0, maxDocumentBytes: long.MaxValue, lexicalMode: true);
            pi.ProcessingInstruction(name, text ?? string.Empty);
            string validated = Encoding.UTF8.GetString(bytes.WrittenSpan);
            // Native always emits the separator, even for empty data. Only insert
            // that fixed separator into a fully validated, generated PI token.
            if (string.IsNullOrEmpty(text)) validated = validated.Insert(validated.Length - 2, " ");
            // RawData closes a pending native start tag and enters content state.
            // Formatting remains None; no arbitrary caller/source markup reaches it.
            base.WriteRaw(validated);
        }
    }

    private void RestoreNamespaceOverrides()
    {
        if (_scopeExitDepth < 0) return;
        while (_namespaceChanges is { Count: > 0 } changes && changes[^1].Depth >= _scopeExitDepth)
        {
            var change = changes[^1];
            if (change.Previous is null) _namespaceOverrides!.Remove(change.Prefix);
            else _namespaceOverrides![change.Prefix] = change.Previous;
            changes.RemoveAt(changes.Count - 1);
        }
        _scopeExitDepth = -1;
    }

    private void CheckExpandedAttributeNames()
    {
        if (inner.MoveToFirstAttribute())
        {
            do
            {
                bool prefixed = inner.Prefix == "xmlns";
                if (!prefixed && !(inner.Prefix.Length == 0 && inner.LocalName == "xmlns")) continue;
                string prefix = prefixed ? inner.LocalName : string.Empty;
                string uri = inner.Value;
                // Namespaces 1.0 §3 applies to the actual normalized value, even
                // when native binding checks used a different, pre-DTD value.
                // Constant comparisons are length-gated ordinal checks, bounded
                // by the reserved names/URIs; no arbitrary URI scan is added.
                if (Utf8XmlNamespaceScope.InvalidBinding(prefix, uri))
                    throw new XmlException("Invalid namespace declaration.", null, LineNumber, LinePosition);
                // Default bindings do not qualify attributes and need no override.
                if (!prefixed) continue;
                string? previous = null;
                _namespaceOverrides?.TryGetValue(prefix, out previous);
                // Value is already normalized by the native DTD-aware reader. Do not
                // trim or expand it again, or use it to project the reader's DOM/URI APIs.
                string? corrected = NamespaceEquals(uri, inner.LookupNamespace(prefix))
                    ? null : uri;
                if (corrected is not null)
                {
                    _namespaceWorkRequired = true;
                    CheckNamespaceWork();
                }
                if (NamespaceEquals(previous, corrected)) continue;
                _namespaceOverrides ??= new(StringComparer.Ordinal);
                _namespaceChanges ??= new();
                _namespaceChanges.Add((inner.Depth - 1, prefix, previous));
                if (corrected is null) _namespaceOverrides.Remove(prefix);
                else _namespaceOverrides[prefix] = corrected;
            } while (inner.MoveToNextAttribute());
            inner.MoveToElement();
        }
        // Native duplicate checking remains sufficient unless a binding differs.
        if (_namespaceOverrides is not { Count: > 0 }) return;
        Dictionary<string, string>? firstNamespaces = null;
        HashSet<(string LocalName, int NamespaceId)>? names = null;
        Dictionary<string, int>? namespaceIds = null;
        Dictionary<string, int>? namespaceReferences = null;

        int NamespaceId(string uri)
        {
            namespaceReferences ??= new(ReferenceEqualityComparer.Instance);
            if (namespaceReferences.TryGetValue(uri, out int id)) return id;
            namespaceIds ??= new(new NamespaceComparer(this));
            if (!namespaceIds.TryGetValue(uri, out id))
            {
                id = namespaceIds.Count;
                namespaceIds.Add(uri, id);
            }
            namespaceReferences.Add(uri, id);
            return id;
        }

        // Reference hits stay cheap. Content hashes and comparisons (including
        // collision probes) are cumulatively charged before ordinal work. Caches
        // expire per tag; sibling rehashing spends the same document-wide budget.
        // This bounds URI-content work, not all dictionary/name/native-reader work.
        if (inner.MoveToFirstAttribute())
        {
            do
            {
                if (inner.Prefix == "xmlns" || (inner.Prefix.Length == 0 && inner.LocalName == "xmlns")) continue;
                string ns = inner.Prefix.Length == 0 ? string.Empty
                    : _namespaceOverrides.TryGetValue(inner.Prefix, out var corrected) ? corrected : inner.NamespaceURI;
                firstNamespaces ??= new(StringComparer.Ordinal);
                string localName = inner.LocalName;
                if (firstNamespaces.TryAdd(localName, ns)) continue;
                names ??= new();
                names.Add((localName, NamespaceId(firstNamespaces[localName])));
                if (!names.Add((localName, NamespaceId(ns))))
                    throw new XmlException("Duplicate expanded XML attribute name.", null, LineNumber, LinePosition);
            } while (inner.MoveToNextAttribute());
            inner.MoveToElement();
        }
    }

    internal static string? DeclarationError(XmlReader reader, bool hasUtf8Bom = false, BomObservingStream? transport = null)
    {
        ReadOnlySpan<char> version = reader.GetAttribute("version").AsSpan();
        if (version.Length < 3 || !version.StartsWith("1.") || version[2..].ContainsAnyExceptInRange('0', '9'))
            return "An XML version must match '1.' followed by ASCII digits.";
        // XML 1.0 [81] also applies when a TextReader has already decoded the input.
        if (reader.GetAttribute("encoding") is string name)
        {
            if (name.Length == 0 || !char.IsAsciiLetter(name[0])) return "Invalid XML encoding name.";
            foreach (char ch in name.AsSpan(1))
                if (!char.IsAsciiLetterOrDigit(ch) && ch is not ('.' or '_' or '-')) return "Invalid XML encoding name.";
            if ((hasUtf8Bom || transport?.HasUtf8Bom == true) && BomObservingStream.ConflictsWithUtf8(name))
                return "The XML encoding declaration conflicts with the UTF-8 byte order mark.";
            if (transport is not null && transport.ConflictsWithDeclaration(name, out bool isSignature))
                return isSignature
                    ? "The XML encoding declaration conflicts with the initial byte signature."
                    : "The XML encoding declaration conflicts with the byte order mark.";
        }
        return null;
    }

    private void RejectEntityReference()
    {
        if (!EventObservation && inner.NodeType == XmlNodeType.EntityReference)
            throw GuardError("Unexpanded XML entity references cannot be consumed as complete values.", LineNumber, LinePosition);
    }

    private XmlReader NodeCursor
    {
        get
        {
            CheckFactoryOperationPending();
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
    public override XmlNameTable NameTable => inner.NameTable;
    public override XmlNodeType NodeType => NodeCursor.NodeType;
    public override string Prefix => NodeCursor.Prefix;
    public override ReadState ReadState => inner.ReadState == ReadState.Closed ? ReadState.Closed : _failure is not null ? ReadState.Error : inner.ReadState;
    public override string Value
    {
        get
        {
            CheckFactoryOperationPending();
            if (!FactoryReader) return inner.Value;
            if (EventObservation)
            {
                ThrowIfFailed();
                CheckCandidateNavigation();
                ((Internal.Reader.CandidateXmlReader)inner).CheckCompleteAttributeValue();
            }
            // Native Value can finish partial text; both factories retain operation exclusion.
            ThrowIfFailed();
            _factoryOperationPending = true;
            try
            {
                string value = inner.Value;
                ThrowIfFailed();
                return value;
            }
            catch (Exception error)
            {
                ThrowIfFailed();
                _failure ??= CaptureFailure(error);
                if (_normalizeParserFailures && error is Internal.Reader.ParserFailure) _failure.Throw();
                throw;
            }
            finally
            {
                _factoryOperationPending = false;
            }
        }
    }
    public override string Name => NodeCursor.Name;
    public override char QuoteChar => NodeCursor.QuoteChar;
    public override string XmlLang => NodeCursor.XmlLang;
    public override XmlSpace XmlSpace => NodeCursor.XmlSpace;
    public override string? GetAttribute(string name)
    {
        CheckFactoryOperationPending();
        return inner.GetAttribute(name);
    }
    public override string? GetAttribute(string name, string? namespaceURI)
    {
        CheckFactoryOperationPending();
        return inner.GetAttribute(name, namespaceURI);
    }
    public override string GetAttribute(int i)
    {
        CheckFactoryOperationPending();
        return inner.GetAttribute(i);
    }
    public override string? LookupNamespace(string prefix)
    {
        CheckFactoryOperationPending();
        return inner.LookupNamespace(prefix);
    }
    private IXmlNamespaceResolver NamespaceResolver
    {
        get
        {
            CheckFactoryOperationPending();
            return inner as IXmlNamespaceResolver
                ?? throw new NotSupportedException("The underlying reader does not expose namespace scope information.");
        }
    }
    IDictionary<string, string> IXmlNamespaceResolver.GetNamespacesInScope(XmlNamespaceScope scope) => NamespaceResolver.GetNamespacesInScope(scope);
    string? IXmlNamespaceResolver.LookupPrefix(string namespaceName) => NamespaceResolver.LookupPrefix(namespaceName);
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
        if (FactoryReader) inner.MoveToAttribute(i);
        else base.MoveToAttribute(i);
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
    public bool HasLineInfo() => inner is IXmlLineInfo info && info.HasLineInfo();
    public int LineNumber => (inner as IXmlLineInfo)?.LineNumber ?? 0;
    public int LinePosition => (inner as IXmlLineInfo)?.LinePosition ?? 0;
}

/// <summary>DTD parsing may expand internal entities, but external resolution always fails without I/O.</summary>
internal sealed class RejectingXmlResolver : XmlResolver
{
    internal static RejectingXmlResolver Instance { get; } = new();
    public override ICredentials? Credentials { set { } }
    public override object GetEntity(Uri absoluteUri, string? role, Type? ofObjectToReturn) =>
        throw new XmlException("External XML entities and DTDs are not permitted.");
}
