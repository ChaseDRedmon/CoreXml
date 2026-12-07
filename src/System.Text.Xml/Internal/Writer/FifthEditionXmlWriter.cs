using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Xml.Internal;

namespace System.Text.Xml.Internal.Writer;

/// <summary>Owned writer engine with namespace auto-binding. The sink is borrowed; failures are terminal.
/// The settings-null direct constructor retains the original bounded opt-in profile.</summary>
internal sealed class FifthEditionXmlWriter : CoreXmlWriter
{
    private const string XmlNamespace = "http://www.w3.org/XML/1998/namespace";
    private readonly Utf8XmlWriter _writer;
    private readonly bool _fourthEdition;
    private readonly bool _namespaceAware, _autoAttributePrefixes, _documentOperations, _scalarRawText;
    internal const int AsyncPendingTagBudget = 1024 * 1024;
    internal const int AsyncMaxNameLength = 65536; // UTF-16 code units.
    internal const int AsyncMaxAttributes = 4096;
    internal const int AsyncNamespaceWorkBudget = 16 * 1024 * 1024;
    private readonly bool _literalLayout;
    private readonly CoreXmlWriterSettings? _settings;
    private bool _nativeSpecialAttribute, _rootStarted;
    // Native pushes even inherited uses; explicit confirmation does not move a slot.
    private readonly List<(string Prefix, string Uri)> _namespaceHistory = new();
    private readonly List<int> _namespaceScopeStarts = new();
    private readonly bool _explicitNamespaceDeclarations, _qualifiedNameContent, _base64Content, _binHexContent, _nmTokenContent, _nameContent, _characterReferenceContent, _predefinedEntityReferenceContent, _splitCDataSections;
    private readonly byte[] _base64Carry;
    private int _base64CarryCount;
    private bool _base64Active;
    private const string XmlnsNamespace = "http://www.w3.org/2000/xmlns/";
    private readonly HashSet<string> _generatedDeclarations = new(StringComparer.Ordinal);
    private string? _declarationPrefix;
    private int _generatedPrefixNumber;
    // Only active depth and the current tag are retained, plus at most two small empty spares.
    private readonly List<Dictionary<string, string>> _scopes = new();
    private Dictionary<string, string>? _spareScope, _secondSpareScope;
    // One snapshot per active element; inherited strings are shared, not copied.
    private readonly List<(string Lang, CoreXmlSpace Space)> _contexts = new();
    private readonly int _maxNameLength, _maxAttributes;
    private readonly long _maxDocumentBytes;
    private readonly long _maxStagedCharacters, _maxNamespaceUriLength, _maxNamespaceWork;
    private readonly bool _asyncStage = false;
    private readonly Action? _flush;
    private readonly HashSet<string> _attributes = new(StringComparer.Ordinal);
    private StringBuilder? _value;
    private string? _attribute;
    private long _stagedCharacters;
    private int _depth;
    private long _uriWorkCharacters;
    private bool _startOpen, _busy, _closed, _failed, _completed;
    private CoreXmlWriteState _state = CoreXmlWriteState.Start;

    public FifthEditionXmlWriter(IBufferWriter<byte> sink, int maxDepth = 64,
        int maxNameLength = 256, int maxAttributes = 64, int maxDocumentBytes = 1048576,
        bool namespaceAware = false, bool autoAttributePrefixes = false, bool documentOperations = false,
        bool scalarRawText = false, bool explicitNamespaceDeclarations = false,
        bool qualifiedNameContent = false, bool base64Content = false, bool binHexContent = false,
        bool nmTokenContent = false, bool nameContent = false, bool characterReferenceContent = false,
        bool predefinedEntityReferenceContent = false, bool splitCDataSections = false)
        : this(sink, maxDepth, maxNameLength, maxAttributes, (long)maxDocumentBytes,
            namespaceAware, autoAttributePrefixes, documentOperations, scalarRawText,
            explicitNamespaceDeclarations, qualifiedNameContent, base64Content, binHexContent,
            nmTokenContent, nameContent, characterReferenceContent, predefinedEntityReferenceContent,
            splitCDataSections, null, false)
    {
    }

    private FifthEditionXmlWriter(IBufferWriter<byte> sink, int maxDepth,
        int maxNameLength, int maxAttributes, long maxDocumentBytes,
        bool namespaceAware, bool autoAttributePrefixes, bool documentOperations,
        bool scalarRawText, bool explicitNamespaceDeclarations,
        bool qualifiedNameContent, bool base64Content, bool binHexContent,
        bool nmTokenContent, bool nameContent, bool characterReferenceContent,
        bool predefinedEntityReferenceContent, bool splitCDataSections,
        Action? flush, bool spaceBeforeEmptyClose, bool literalLayout = false,
        CoreXmlWriterSettings? settings = null, bool fourthEdition = false)
    {
        _maxStagedCharacters = _maxNamespaceUriLength = _maxNamespaceWork = maxDocumentBytes;
        _fourthEdition = fourthEdition;
        _flush = flush;
        _splitCDataSections = splitCDataSections;
        _predefinedEntityReferenceContent = predefinedEntityReferenceContent;
        _characterReferenceContent = characterReferenceContent;
        _nameContent = nameContent;
        _nmTokenContent = nmTokenContent;
        _binHexContent = binHexContent;
        _base64Content = base64Content;
        _base64Carry = base64Content ? new byte[3] : Array.Empty<byte>();
        if (qualifiedNameContent && !namespaceAware)
            throw new ArgumentException("Qualified-name content requires namespace-aware mode.", nameof(qualifiedNameContent));
        _qualifiedNameContent = qualifiedNameContent;
        if (explicitNamespaceDeclarations && !namespaceAware)
            throw new ArgumentException("Explicit namespace declarations require namespace-aware mode.", nameof(explicitNamespaceDeclarations));
        _explicitNamespaceDeclarations = explicitNamespaceDeclarations;
        if (scalarRawText && !documentOperations)
            throw new ArgumentException("Scalar raw text requires document operations.", nameof(scalarRawText));
        _scalarRawText = scalarRawText;
        if (autoAttributePrefixes && !namespaceAware)
            throw new ArgumentException("Automatic attribute prefixes require namespace-aware mode.", nameof(autoAttributePrefixes));
        _autoAttributePrefixes = autoAttributePrefixes;
        _documentOperations = documentOperations;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxAttributes);
        ArgumentNullException.ThrowIfNull(sink);
        _literalLayout = literalLayout;
        _settings = settings;
        _asyncStage = settings?.Async == true;
        if (_asyncStage)
        {
            _maxStagedCharacters = _maxNamespaceUriLength = AsyncPendingTagBudget;
            _maxNamespaceWork = AsyncNamespaceWorkBudget;
        }
        _writer = new Utf8XmlWriter(new FencedSink(this, sink), maxDepth, maxNameLength, maxAttributes,
            maxDocumentBytes, namespaceMode: namespaceAware, lexicalMode: true,
            maxPendingTagBytes: _asyncStage ? AsyncPendingTagBudget : long.MaxValue,
            spaceBeforeEmptyClose: spaceBeforeEmptyClose,
            deferAutomaticDeclarations: settings is not null, fourthEdition: fourthEdition);
        _namespaceAware = namespaceAware;
        _maxNameLength = maxNameLength;
        _maxAttributes = maxAttributes;
        _maxDocumentBytes = maxDocumentBytes;
    }

    // Finite synchronous candidate transport; public owned-output selection is in XmlSerializer.
    internal static FifthEditionXmlWriter Create(Stream output, XmlSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(options);
        if (!options.IsReadOnly) throw new InvalidOperationException("Writer qualification requires frozen options.");
        return Create(new BorrowedSink(output, null), options.MaxDepth,
            CreateSettings(new UTF8Encoding(false, true), options), options.FourthEdition);
    }

    internal static FifthEditionXmlWriter Create(TextWriter output, XmlSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(options);
        if (!options.IsReadOnly) throw new InvalidOperationException("Writer qualification requires frozen options.");
        // TextWriter owns encoding; expose its actual encoding, not the stream UTF-8 policy.
        return Create(new BorrowedSink(null, output), options.MaxDepth,
            CreateSettings(output.Encoding, options), options.FourthEdition);
    }

    // Owned in-memory output uses the same synchronous profile without an intermediate stream.
    internal static FifthEditionXmlWriter Create(IBufferWriter<byte> output, XmlSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (!options.IsReadOnly) throw new InvalidOperationException("Writer qualification requires frozen options.");
        return Create(output, options.MaxDepth,
            CreateSettings(new UTF8Encoding(false, true), options), options.FourthEdition, flush: null);
    }

    // Encoding only: the caller owns the fixed stage and all awaited transport.
    internal static FifthEditionXmlWriter CreateAsyncStage(IBufferWriter<byte> sink, XmlSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(sink);
        ArgumentNullException.ThrowIfNull(options);
        if (!options.IsReadOnly) throw new InvalidOperationException("Writer qualification requires frozen options.");
        return Create(sink, options.MaxDepth,
            CreateSettings(new UTF8Encoding(false, true), options, async: true), options.FourthEdition, flush: null);
    }

    private static CoreXmlWriterSettings CreateSettings(Encoding encoding, XmlSerializerOptions options, bool async = false) =>
        new(encoding, options.XmlEdition, omitXmlDeclaration: true,
            indent: false, // The serializer owns layout only within known element-only content.
            checkCharacters: true, closeOutput: false,
            newLineHandling: CoreXmlNewLineHandling.Entitize,
            conformanceLevel: CoreXmlConformanceLevel.Document, async: async);

    public override CoreXmlWriterSettings? Settings => _settings;

    private static FifthEditionXmlWriter Create(BorrowedSink sink, int maxDepth, CoreXmlWriterSettings settings,
        bool fourthEdition) => Create(sink, maxDepth, settings, fourthEdition, sink.Flush);

    private static FifthEditionXmlWriter Create(IBufferWriter<byte> sink, int maxDepth, CoreXmlWriterSettings settings,
        bool fourthEdition, Action? flush) =>
        new(sink, maxDepth, settings.Async ? AsyncMaxNameLength : int.MaxValue,
            settings.Async ? AsyncMaxAttributes : int.MaxValue, long.MaxValue,
            namespaceAware: true, autoAttributePrefixes: true, documentOperations: true,
            scalarRawText: false, explicitNamespaceDeclarations: true,
            // Finite QName content; only ordinary attribute values may synthesize bindings.
            qualifiedNameContent: true, base64Content: true, binHexContent: true,
            nmTokenContent: true, nameContent: true, characterReferenceContent: true,
            predefinedEntityReferenceContent: true, splitCDataSections: true,
            flush: flush, spaceBeforeEmptyClose: true, literalLayout: true, settings: settings,
            fourthEdition: fourthEdition);

    private sealed class BorrowedSink(Stream? stream, TextWriter? text) : IBufferWriter<byte>
    {
        private static readonly UTF8Encoding Utf8 = new(false, true);
        private readonly ArrayBufferWriter<byte> _buffer = new();

        public Span<byte> GetSpan(int sizeHint = 0) => _buffer.GetSpan(sizeHint);
        public Memory<byte> GetMemory(int sizeHint = 0) => _buffer.GetMemory(sizeHint);

        public void Advance(int count)
        {
            _buffer.Advance(count);
            // Core commits complete UTF-8 scalar runs, never partial decoder input.
            if (stream is not null) stream.Write(_buffer.WrittenSpan);
            else text!.Write(Utf8.GetString(_buffer.WrittenSpan));
            _buffer.Clear();
        }

        public void Flush()
        {
            if (stream is not null) stream.Flush();
            else text!.Flush();
        }
    }

    public override CoreXmlWriteState WriteState => _closed ? CoreXmlWriteState.Closed : _failed ? CoreXmlWriteState.Error : _state;
    public override string XmlLang => !_closed && !_failed && _contexts.Count != 0
        ? _contexts[^1].Lang : string.Empty;
    public override CoreXmlSpace XmlSpace => !_closed && !_failed && _contexts.Count != 0
        ? _contexts[^1].Space : CoreXmlSpace.None;

    private void Run(Action action, bool allowCompleted = false, bool allowBase64 = false) =>
        Run(action, static (_, invoke) => invoke(), allowCompleted, allowBase64);

    // Keep a single lifecycle/failure fence; hot operations carry their arguments as values
    // rather than allocating a capturing delegate for each writer event.
    private void Run<TState>(TState state, Action<FifthEditionXmlWriter, TState> action,
        bool allowCompleted = false, bool allowBase64 = false)
    {
        if (_busy) _failed = true;
        if (_closed || _failed)
            throw new InvalidOperationException("The writer is closed, faulted or active in a sink callback.");
        _busy = true;
        try
        {
            if (_completed && !allowCompleted)
                throw new InvalidOperationException("The document is complete.");
            if (_base64Active && !allowBase64)
            {
                // Settle before the next mutating operation, including its argument checks.
                // Observations and contiguous slices opt out; the direct-constructor profile stays modal.
                if (_settings is not null) SettleBase64();
                else
                    throw new InvalidOperationException("Only base64 slices or the element end are allowed during base64 content.");
            }
            action(this, state);
            if (_failed) throw new InvalidOperationException("A sink callback attempted to reenter the writer.");
        }
        catch { _failed = true; ClearAttribute(); _contexts.Clear(); throw; }
        finally { _busy = false; }
    }

    private void CheckSink()
    {
        if (_failed || _closed)
            throw new InvalidOperationException("A sink callback attempted to reenter the writer.");
    }

    // Check on both sides: a callback may catch a nested operation's rejection.
    // Already completed advances remain visible, but no later sink call is allowed.
    private sealed class FencedSink(FifthEditionXmlWriter owner, IBufferWriter<byte> sink) : IBufferWriter<byte>
    {
        public Span<byte> GetSpan(int sizeHint = 0)
        {
            owner.CheckSink();
            Span<byte> result = sink.GetSpan(sizeHint);
            owner.CheckSink();
            return result;
        }

        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            owner.CheckSink();
            Memory<byte> result = sink.GetMemory(sizeHint);
            owner.CheckSink();
            return result;
        }

        public void Advance(int count)
        {
            owner.CheckSink();
            sink.Advance(count);
            owner.CheckSink();
        }
    }

    private void ClearAttribute()
    {
        _attribute = null;
        _value = null;
        _declarationPrefix = null;
        _nativeSpecialAttribute = false;
    }
    private void NoAttribute()
    {
        if (_attribute is not null) throw new InvalidOperationException("An attribute is still open.");
    }

    private void Name(string? prefix, string localName, string? ns, bool attribute)
    {
        if (_namespaceAware)
        {
            NamespaceName(prefix ?? string.Empty, localName, ns ?? string.Empty, attribute);
            return;
        }
        if (!string.IsNullOrEmpty(prefix) || !string.IsNullOrEmpty(ns))
            throw new NotSupportedException("Namespaces are not supported.");
        ArgumentNullException.ThrowIfNull(localName);
        if (localName.Length == 0 || localName.Length > _maxNameLength || localName.Contains(':'))
            throw new ArgumentException("A bounded, unqualified NCName is required.", nameof(localName));
        if (attribute && localName == "xmlns") throw new NotSupportedException("Namespace declarations are not supported.");
        // Attribute events are buffered, so validate the name before accepting value fragments.
        if (attribute)
            for (int i = 0; i < localName.Length; i++)
            {
                bool first = i == 0;
                int scalar = char.ConvertToUtf32(localName, i);
                if (!(first ? XmlNameCharacters.IsStart(scalar, _fourthEdition) : XmlNameCharacters.IsCharacter(scalar, _fourthEdition)))
                    throw new ArgumentException("Invalid XML attribute name.", nameof(localName));
                if (scalar > char.MaxValue) i++;
            }
    }

    private static string QName(string? prefix, string localName) =>
        string.IsNullOrEmpty(prefix) ? localName : prefix + ":" + localName;

    private static long QNameLength(string? prefix, string localName) =>
        (long)localName.Length + (string.IsNullOrEmpty(prefix) ? 0L : (long)prefix.Length + 1);

    private void CheckUri(string uri)
    {
        if (uri.Length > _maxNamespaceUriLength)
            throw new ArgumentException("Namespace URI exceeds the document bound.", nameof(uri));
    }

    private bool SameUri(string inherited, string supplied)
    {
        if (ReferenceEquals(inherited, supplied)) return true;
        ChargeUriWork(supplied.Length);
        return string.Equals(inherited, supplied, StringComparison.Ordinal);
    }

    private void ChargeUriWork(int count)
    {
        // Shared cumulative UTF-16 work policy, independent of emitted-byte accounting.
        if (count > _maxNamespaceWork - _uriWorkCharacters)
            throw new InvalidOperationException("Namespace work quota exceeded.");
        _uriWorkCharacters += count;
    }

    private void NamespaceName(string prefix, string localName, string uri, bool attribute)
    {
        CheckUri(uri); // Before URI equality, scope scans or staging.
        NcName(localName);
        if (prefix.Length != 0) NcName(prefix);
        if (QNameLength(prefix, localName) > _maxNameLength)
            throw new ArgumentException("QName exceeds the name quota.");
        bool inferPrefix = _autoAttributePrefixes && attribute && prefix.Length == 0;
        if (prefix == "xmlns" || (attribute && prefix.Length == 0 && localName == "xmlns") ||
            uri == "http://www.w3.org/2000/xmlns/" ||
            (prefix == "xml" ? uri != XmlNamespace : uri == XmlNamespace && !inferPrefix) ||
            (prefix.Length != 0 && uri.Length == 0) ||
            (attribute && prefix.Length == 0 && uri.Length != 0 && !inferPrefix))
            throw new ArgumentException("Invalid namespace binding or explicit namespace declaration.");
    }

    private void NcName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        NcName(name.AsSpan());
    }

    private void NcName(ReadOnlySpan<char> name)
    {
        if (name.Length == 0 || name.Length > _maxNameLength)
            throw new ArgumentException("A bounded NCName is required.");
        if (!XmlNameCharacters.IsNCName(name, _fourthEdition))
            throw new ArgumentException("Invalid NCName.");
    }

    private void Bind(string prefix, string uri)
    {
        var current = _scopes[^1];
        if (_asyncStage) ChargeUriWork(checked(prefix.Length + 1));
        if (current.TryGetValue(prefix, out string? used))
        {
            if (!SameUri(used, uri)) throw new ArgumentException("Conflicting prefix use on one start tag.");
            return;
        }
        string? inherited = prefix == "xml" ? XmlNamespace : prefix.Length == 0 ? string.Empty : null;
        for (int i = _scopes.Count - 2; i >= 0; i--)
        {
            if (_asyncStage) ChargeUriWork(checked(prefix.Length + 1));
            if (_scopes[i].TryGetValue(prefix, out string? binding)) { inherited = binding; break; }
        }
        current.Add(prefix, uri); // Record inherited uses too: they cannot be rebound on this tag.
        if (_settings is not null) _namespaceHistory.Add((prefix, uri));
        if (inherited is not null && SameUri(inherited, uri)) return;
        long declarationNameLength = prefix.Length == 0 ? 5L : 6L + prefix.Length;
        if (_asyncStage && declarationNameLength > _maxNameLength)
            throw new ArgumentException("Namespace declaration name exceeds the name quota.");
        Reserve((long)uri.Length + (_asyncStage ? declarationNameLength : 0L));
        if (_asyncStage) ChargeUriWork(uri.Length); // Core's retained declaration hashes this URI too.
        string name = prefix.Length == 0 ? "xmlns" : "xmlns:" + prefix;
        if (_settings is not null) _writer.AutomaticNamespaceDeclaration(name, uri);
        else
            _writer.Attribute(name, uri);
        if (_explicitNamespaceDeclarations) _generatedDeclarations.Add(prefix);
    }

    private bool DeclarationName(string? prefix, string localName, string? ns)
    {
        if (!_explicitNamespaceDeclarations) return false;
        bool defaultName = string.IsNullOrEmpty(prefix) && localName == "xmlns";
        bool named = prefix == "xmlns";
        if (!defaultName && !named && ns != XmlnsNamespace) return false;
        if ((!defaultName && !named) || (!string.IsNullOrEmpty(ns) && ns != XmlnsNamespace))
            throw new ArgumentException("Invalid namespace declaration name or namespace URI.");
        NcName(localName);
        if (QNameLength(prefix, localName) > _maxNameLength)
            throw new ArgumentException("QName exceeds the name quota.");
        _declarationPrefix = defaultName ? string.Empty : localName;
        return true;
    }

    private void EndDeclaration(string uri)
    {
        string prefix = _declarationPrefix!;
        CheckUri(uri);
        ChargeUriWork(uri.Length);
        if (prefix == "xmlns" || uri == XmlnsNamespace ||
            (prefix == "xml" ? uri != XmlNamespace : uri == XmlNamespace) ||
            (prefix.Length != 0 && uri.Length == 0))
            throw new ArgumentException("Illegal reserved namespace binding.");
        var current = _scopes[^1];
        if (_asyncStage) ChargeUriWork(checked(prefix.Length + 1));
        if (current.TryGetValue(prefix, out string? used) && !SameUri(used, uri))
            throw new ArgumentException("Conflicting prefix use on one start tag.");
        // An automatic declaration is already pending in Core. An inherited use is not:
        // explicit redundant declarations must still be preserved on this tag.
        if (!_generatedDeclarations.Contains(prefix)) _writer.Attribute(_attribute!, uri);
        else if (_settings is not null) _writer.MakeNamespaceDeclarationExplicit(_attribute!);
        if (_settings is not null && !current.ContainsKey(prefix)) _namespaceHistory.Add((prefix, uri));
        current[prefix] = uri;
    }

    public override void WriteStartElement(string? prefix, string localName, string? ns) =>
        Run((prefix, localName, ns), static (writer, args) => writer.StartElementCore(args.prefix, args.localName, args.ns));

    private void StartElementCore(string? prefix, string localName, string? ns)
    {
        NoAttribute();
        if (_settings is not null)
        {
            if (prefix is null) prefix = ns is null ? string.Empty : LookupPrefixCore(ns, chargeVisits: true) ?? string.Empty;
            ns ??= LookupNamespaceCore(prefix) ?? string.Empty;
        }
        Name(prefix, localName, ns, false);
        if (_asyncStage)
        {
            _stagedCharacters = 0;
            Reserve(QNameLength(prefix, localName)); // Before allocating a prefixed name.
        }
        _writer.StartElement(QName(prefix, localName));
        _rootStarted = true;
        _depth++;
        _attributes.Clear();
        if (_explicitNamespaceDeclarations) _generatedDeclarations.Clear();
        if (!_asyncStage) _stagedCharacters = 0;
        if (_namespaceAware)
        {
            _scopes.Add(_spareScope ?? new Dictionary<string, string>(StringComparer.Ordinal));
            _spareScope = _secondSpareScope;
            _secondSpareScope = null;
            if (_settings is not null) _namespaceScopeStarts.Add(_namespaceHistory.Count);
            Bind(prefix ?? string.Empty, ns ?? string.Empty);
            _contexts.Add(_contexts.Count == 0 ? (string.Empty, CoreXmlSpace.None) : _contexts[^1]);
        }
        _startOpen = true;
        _state = CoreXmlWriteState.Element;
    }

    private void End(bool full) => Run(full, static (writer, fullEnd) =>
    {
        if (writer._settings is not null) writer.SettleBase64();
        writer.EndCore(fullEnd);
    }, allowBase64: true);

    // Called only inside Run; finalization must not reenter the public operations.
    private void EndCore(bool full)
    {
        NoAttribute();
        SettleBase64();
        if (full) _writer.FullEndElement();
        else _writer.EndElement();
        _depth--;
        if (_namespaceAware)
        {
            if (_settings is not null)
            {
                int start = _namespaceScopeStarts[^1];
                _namespaceHistory.RemoveRange(start, _namespaceHistory.Count - start);
                _namespaceScopeStarts.RemoveAt(_namespaceScopeStarts.Count - 1);
            }
            var retired = _scopes[^1];
            _scopes.RemoveAt(_scopes.Count - 1);
            _contexts.RemoveAt(_contexts.Count - 1);
            // Retain at most two small dictionaries; wide namespace tags do not enlarge either spare.
            if (_secondSpareScope is null && retired.Count <= 8)
            {
                retired.Clear();
                _secondSpareScope = _spareScope;
                _spareScope = retired;
            }
        }
        _startOpen = false;
        _state = CoreXmlWriteState.Content;
    }
    public override void WriteEndElement() => End(false);
    public override void WriteFullEndElement() => End(true);

    private string? LookupNamespaceCore(string prefix)
    {
        if (prefix.Length != 0) NcName(prefix);
        for (int i = _scopes.Count - 1; i >= 0; i--)
        {
            ChargeUriWork(1);
            ChargeUriWork(prefix.Length);
            if (_scopes[i].TryGetValue(prefix, out string? uri)) return uri;
        }
        return prefix == "xml" ? XmlNamespace : prefix == "xmlns" ? XmlnsNamespace : prefix.Length == 0 ? string.Empty : null;
    }

    private string GenerateNativePrefix()
    {
        var active = new HashSet<string>(StringComparer.Ordinal);
        foreach (var binding in _namespaceHistory)
        {
            ChargeUriWork(binding.Prefix.Length);
            ChargeUriWork(1);
            active.Add(binding.Prefix);
        }
        // Native _nsTop includes the three special/default slots (indices 0..2).
        string stem = "p" + _namespaceHistory.Count.ToString(CultureInfo.InvariantCulture);
        string prefix = stem;
        int suffix = 0;
        while (true)
        {
            ChargeUriWork(1);
            if (!active.Contains(prefix)) return prefix;
            prefix = stem + suffix.ToString(CultureInfo.InvariantCulture);
            suffix = checked(suffix + 1);
        }
    }

    private string AttributePrefix(string uri)
    {
        if (_settings is not null)
        {
            string? prefix = LookupPrefixCore(uri, chargeVisits: true);
            return string.IsNullOrEmpty(prefix) ? GenerateNativePrefix() : prefix;
        }
        if (uri == XmlNamespace) return "xml";
        var active = new HashSet<string>(StringComparer.Ordinal) { "xml" };
        // Charge every scope/mapping visit, even identical-reference URI matches and
        // shadowed bindings. The shared document work bound also limits failed probes.
        for (int i = _scopes.Count - 1; i >= 0; i--)
        {
            ChargeUriWork(1);
            foreach (var binding in _scopes[i])
            {
                ChargeUriWork(binding.Key.Length);
                ChargeUriWork(1);
                if (active.Add(binding.Key) && binding.Key.Length != 0 && SameUri(binding.Value, uri))
                    return binding.Key;
            }
        }
        // Build active names once, rather than rescan all scopes for each collision.
        while (true)
        {
            ChargeUriWork(1);
            _generatedPrefixNumber = checked(_generatedPrefixNumber + 1);
            string prefix = "p" + _generatedPrefixNumber.ToString(CultureInfo.InvariantCulture);
            if (!active.Contains(prefix)) return prefix;
        }
    }

    public override void WriteStartAttribute(string? prefix, string localName, string? ns) =>
        Run((prefix, localName, ns), static (writer, args) => writer.StartAttributeCore(args.prefix, args.localName, args.ns));

    private void StartAttributeCore(string? prefix, string localName, string? ns)
    {
        NoAttribute();
        if (_settings is not null)
        {
            if (prefix is null)
                prefix = ns is null || (localName == "xmlns" && ns == XmlnsNamespace)
                    ? string.Empty : LookupPrefixCore(ns, chargeVisits: true) ?? string.Empty;
            ns ??= prefix.Length == 0 ? string.Empty : LookupNamespaceCore(prefix) ?? string.Empty;
            // Capture the native branch before empty-prefix namespace inference below.
            // A null prefix can already resolve to xml; an explicit empty prefix cannot.
            _nativeSpecialAttribute = prefix == "xml" && localName is ("lang" or "space");
            CheckUri(ns);
            if (prefix != "xmlns" && prefix != "xml" && !(prefix.Length == 0 && localName == "xmlns"))
            {
                if (prefix.Length != 0) NcName(prefix);
                if (ns.Length == 0) prefix = string.Empty;
                else if (prefix.Length != 0 && _scopes.Count != 0 &&
                    _scopes[^1].TryGetValue(prefix, out string? used) && !SameUri(used, ns))
                    prefix = GenerateNativePrefix();
            }
        }
        bool declaration = DeclarationName(prefix, localName, ns);
        if (!declaration) Name(prefix, localName, ns, true);
        if (!_startOpen) throw new InvalidOperationException("Attributes require an open start tag.");
        if (!declaration && _autoAttributePrefixes && string.IsNullOrEmpty(prefix) && !string.IsNullOrEmpty(ns))
        {
            prefix = AttributePrefix(ns);
            Name(prefix, localName, ns, true); // Enforce the complete inferred QName quota too.
        }
        if (_asyncStage) Reserve(QNameLength(prefix, localName));
        string name = QName(prefix, localName);
        if (_attributes.Count == _maxAttributes || !_attributes.Add(name))
            throw new ArgumentException("Duplicate attribute or attribute quota exceeded.", nameof(localName));
        if (!_asyncStage) Reserve(name.Length);
        if (!declaration && _namespaceAware && !string.IsNullOrEmpty(prefix))
        {
            // Core hashes every ordinary attribute's resolved URI on tag commit,
            // including identical-reference inherited bindings that SameUri skips.
            ChargeUriWork((ns ?? string.Empty).Length);
            // Only the native special-call branch skips its implicit namespace push.
            if (_settings is null || !_nativeSpecialAttribute)
                Bind(prefix, ns ?? string.Empty);
        }
        _attribute = name;
        _value = new StringBuilder();
        _state = CoreXmlWriteState.Attribute;
    }

    private void Reserve(long count)
    {
        // One shared UTF-16 staging budget per tag, independent of emitted bytes.
        CheckStaging(count);
        _stagedCharacters += count; // The subtraction check bounds this sum.
    }

    private void CheckStaging(long count)
    {
        if (count > _maxStagedCharacters - _stagedCharacters)
            throw new InvalidOperationException("Attribute staging quota exceeded.");
    }

    public override void WriteEndAttribute() => Run(this, static (_, writer) => writer.EndAttributeCore());

    private void EndAttributeCore()
    {
        if (_attribute is null) throw new InvalidOperationException("No attribute is open.");
        if (_asyncStage && _declarationPrefix is not null) ChargeUriWork(_value!.Length);
        string value = _value!.ToString();
        if (_declarationPrefix is not null)
        {
            EndDeclaration(value);
            ClearAttribute();
            _state = CoreXmlWriteState.Element;
            return;
        }
        bool language = _namespaceAware && _attribute == "xml:lang";
        bool space = _namespaceAware && _attribute == "xml:space";
        CoreXmlSpace acceptedSpace = CoreXmlSpace.None;
        if (space)
        {
            var token = value.AsSpan().Trim(" \t\r\n".AsSpan());
            if (token.SequenceEqual("default"))
            {
                value = "default";
                acceptedSpace = CoreXmlSpace.Default;
            }
            else if (token.SequenceEqual("preserve"))
            {
                value = "preserve";
                acceptedSpace = CoreXmlSpace.Preserve;
            }
            else throw new ArgumentException("xml:space must be 'default' or 'preserve'.");
        }
        _writer.Attribute(_attribute, value);
        // Publish only after Core accepts the complete value and its pending-tag budget.
        if ((language || space)
            && (_settings is null || _nativeSpecialAttribute)
            )
        {
            var context = _contexts[^1];
            _contexts[^1] = (language ? value : context.Lang, space ? acceptedSpace : context.Space);
        }
        ClearAttribute();
        _state = CoreXmlWriteState.Element;
    }

    private void Text(string? text)
    {
        text ??= string.Empty;
        if (_attribute is not null)
        {
            Reserve(text.Length);
            if (_asyncStage && _declarationPrefix is not null) ChargeUriWork(text.Length);
            _value!.Append(text);
        }
        else
        {
            _writer.Text(text);
            _startOpen = false;
            _state = CoreXmlWriteState.Content;
        }
    }
    public override void WriteString(string? text) => Run(text, static (writer, value) => writer.Text(value));

    // Ordinary synchronous serializer element content only. Keep the same guarded
    // text path and lexical round-trip format without allocating the intermediate string.
    internal void WriteFiniteDoubleText(double value) => Run(value, static (writer, number) =>
    {
        writer.NoAttribute();
        if (number == 0 && double.IsNegative(number))
            writer._writer.TextUtf8("-0"u8);
        else
        {
            Span<byte> scratch = stackalloc byte[32];
            if (!number.TryFormat(scratch, out int written, "R", NumberFormatInfo.InvariantInfo))
            {
                writer.Text(number.ToString("R", NumberFormatInfo.InvariantInfo));
                return;
            }
            writer._writer.TextUtf8(scratch[..written]);
        }
        writer._startOpen = false;
        writer._state = CoreXmlWriteState.Content;
    });

    public override void WriteChars(char[] buffer, int index, int count) => Run(() =>
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        if (index > buffer.Length - count) throw new ArgumentOutOfRangeException(nameof(count));
        if (count > _maxDocumentBytes || (_attribute is not null && count > _maxStagedCharacters - _stagedCharacters))
            throw new InvalidOperationException("Character buffer exceeds the document or staging quota.");
        Text(new string(buffer, index, count));
    });
    public override void WriteWhitespace(string? ws) => Run(() =>
    {
        ws ??= string.Empty;
        if (_documentOperations && _depth == 0 && _attribute is null)
        {
            // Native ordinary whitespace accepts null/empty without emitting bytes.
            // Keep the experimental constructor's nonempty document-whitespace contract.
            if (_settings is null || ws.Length != 0)
                _writer.DocumentWhitespace(ws);
            AfterLexical();
            return;
        }
        if (_asyncStage && _attribute is not null) CheckStaging(ws.Length);
        foreach (char c in ws)
            if (c is not (' ' or '\t' or '\r' or '\n')) throw new ArgumentException("XML whitespace required.", nameof(ws));
        Text(ws);
    });

    private void AfterLexical()
    {
        _startOpen = false;
        // A balanced private root leaves Content; epilog events must not return to Prolog.
        if (_settings is not null && _state == CoreXmlWriteState.Content) return;
        _state = _depth == 0 ? CoreXmlWriteState.Prolog : CoreXmlWriteState.Content;
    }

    private void Lexical(Action action) => Run(() =>
    {
        NoAttribute();
        action();
        AfterLexical();
    });
    public override void WriteComment(string? text) => Lexical(() => _writer.Comment(text ?? string.Empty));
    public override void WriteCData(string? text) => Lexical(() =>
    {
        if (_splitCDataSections) _writer.CDataSections(text ?? string.Empty);
        else _writer.CData(text ?? string.Empty);
    });
    public override void WriteProcessingInstruction(string name, string? text) => Lexical(() =>
    {
        Name(null, name, null, false);
        _writer.ProcessingInstruction(name, text ?? string.Empty);
    });

    public override void Flush() => Run(() => _flush?.Invoke(), allowCompleted: true, allowBase64: true);
    public override void Close()
    {
        if (_closed) return;
        if (_busy)
        {
            _failed = true;
            throw new InvalidOperationException("Cannot close during a sink callback.");
        }
        if (_failed) { ClearAttribute(); _contexts.Clear(); _closed = true; return; }
        try
        {
            Run(() =>
            {
                if (_settings is not null) FinishDocumentCore(requireRoot: false);
                else
                {
                    NoAttribute();
                    if (!_completed) _writer.Complete();
                }
                _flush?.Invoke();
            }, allowCompleted: true);
        }
        finally { ClearAttribute(); _contexts.Clear(); _closed = true; }
    }

    private void FinishDocumentCore(bool requireRoot)
    {
        if (_completed) return;
        if (_attribute is not null) EndAttributeCore();
        while (_depth != 0) EndCore(full: false);
        // Disposal before a root (including model admission failures) may still flush.
        // Explicit WriteEndDocument must instead reject the incomplete document.
        if (_rootStarted || requireRoot)
        {
            _writer.Complete();
            _completed = true;
            _state = CoreXmlWriteState.Content;
        }
    }

    private void Unsupported() => Run(() => throw new NotSupportedException("Operation is outside the experimental writer contract."));
    public override string? LookupPrefix(string ns)
    {
        string? result = null;
        Run(() => result = LookupPrefixCore(ns, chargeVisits: false), allowBase64: true);
        return result;
    }
    private string? LookupPrefixCore(string ns, bool chargeVisits)
    {
        if (!_namespaceAware) throw new NotSupportedException("Namespace lookup is not supported.");
        ArgumentNullException.ThrowIfNull(ns);
        CheckUri(ns);
        chargeVisits |= _asyncStage; // Async queries must not bypass cumulative scan accounting.
        if (_settings is not null)
        {
            // An empty history or newest-binding match cannot have a shadowed alias.
            // Allocate only when a missed binding requires tracking for older entries.
            HashSet<string>? shadowed = null;
            for (int i = _namespaceHistory.Count - 1; i >= 0; i--)
            {
                var binding = _namespaceHistory[i];
                if (chargeVisits) { ChargeUriWork(binding.Prefix.Length); ChargeUriWork(1); }
                bool visible = shadowed?.Add(binding.Prefix) ?? true;
                // Native stops at the newest URI match, even if that alias is shadowed.
                if (SameUri(binding.Uri, ns)) return visible ? binding.Prefix : null;
                shadowed ??= new HashSet<string>(StringComparer.Ordinal) { binding.Prefix };
            }
            if (ns == XmlNamespace) return shadowed?.Contains("xml") == true ? null : "xml";
            if (ns == XmlnsNamespace) return shadowed?.Contains("xmlns") == true ? null : "xmlns";
            return ns.Length == 0 && shadowed?.Contains(string.Empty) != true ? string.Empty : null;
        }
        if (ns == XmlNamespace) return "xml";
        var seen = new HashSet<string>(StringComparer.Ordinal) { "xml" };
        // Only QName emission charges visits; preserve the existing LookupPrefix work policy.
        for (int i = _scopes.Count - 1; i >= 0; i--)
        {
            if (chargeVisits) ChargeUriWork(1);
            foreach (var binding in _scopes[i])
            {
                if (chargeVisits) { ChargeUriWork(binding.Key.Length); ChargeUriWork(1); }
                if (seen.Add(binding.Key) && SameUri(binding.Value, ns)) return binding.Key;
            }
        }
        return !seen.Contains(string.Empty) && ns.Length == 0 ? string.Empty : null;
    }

    internal void WriteXml10StartDocument(string version, bool? standalone = null) => Run(() =>
    {
        if (!_documentOperations)
            throw new NotSupportedException("Document operations are not enabled.");
        if (_settings is not null && _state != CoreXmlWriteState.Start)
            throw new InvalidOperationException("The declaration must be the first operation.");
        _writer.Xml10Declaration(version, true, standalone);
        _state = CoreXmlWriteState.Prolog;
    });
    private void StartDocument(bool? standalone)
    {
        if (_settings?.OmitXmlDeclaration == true)
        {
            Run(() =>
            {
                NoAttribute();
                if (_state != CoreXmlWriteState.Start)
                    throw new InvalidOperationException("The document must start before any content.");
                // Consume the declaration transition, but emit no encoding/standalone bytes.
                _state = CoreXmlWriteState.Prolog;
            });
            return;
        }
        WriteXml10StartDocument("1.0", standalone);
    }
    public override void WriteStartDocument() => StartDocument(null);
    public override void WriteStartDocument(bool standalone) => StartDocument(standalone);
    public override void WriteEndDocument() => Run(() =>
    {
        if (!_documentOperations)
            throw new NotSupportedException("Document operations are not enabled.");
        if (_settings is not null)
        {
            FinishDocumentCore(requireRoot: true);
            return;
        }
        NoAttribute();
        _writer.Complete(); // Experimental instances require an explicitly balanced root.
        _completed = true;
        _state = CoreXmlWriteState.Content;
    });
    public override void WriteDocType(string name, string? pubid, string? sysid, string? subset) => Unsupported();
    public override void WriteEntityRef(string name) => Run(() =>
    {
        if (!_predefinedEntityReferenceContent)
            throw new NotSupportedException("Predefined-entity-reference content is not enabled.");
        RequireNameContentContext("Predefined-entity-reference");
        if (_settings is not null && _attribute is not null)
        {
            ArgumentNullException.ThrowIfNull(name);
            // The same five bare names admitted by Core's literal content operation.
            string value = name.Length switch
            {
                2 when name == "lt" => "<",
                2 when name == "gt" => ">",
                3 when name == "amp" => "&",
                4 when name == "apos" => "'",
                4 when name == "quot" => "\"",
                _ => throw new ArgumentException("An XML predefined bare entity name is required.", nameof(name))
            };
            Text(value); // Logical attribute value, escaped normally on attribute completion.
            return;
        }
        // Core validates the exact predefined bare name before committing a pending tag.
        _writer.PredefinedEntityReference(name);
        _startOpen = false;
        _state = CoreXmlWriteState.Content;
    });
    public override void WriteCharEntity(char ch) => Run(() =>
    {
        if (!_characterReferenceContent)
            throw new NotSupportedException("Character-reference content is not enabled.");
        RequireNameContentContext("Character-reference");
        if (_settings is not null && _attribute is not null)
        {
            string value = ch.ToString();
            Utf8XmlWriter.ValidateCharacters(value.AsSpan());
            Text(value);
            return;
        }
        _writer.CharacterReference(ch); // Core validates XML legality, including lone surrogates.
        _startOpen = false;
        _state = CoreXmlWriteState.Content;
    });
    public override void WriteSurrogateCharEntity(char lowChar, char highChar) => Run(() =>
    {
        if (!_characterReferenceContent)
            throw new NotSupportedException("Character-reference content is not enabled.");
        RequireNameContentContext("Character-reference");
        // XmlWriter takes low first; validate both operands before Core can commit the tag.
        if (!char.IsHighSurrogate(highChar))
            throw new ArgumentException("A high surrogate is required.", nameof(highChar));
        if (!char.IsLowSurrogate(lowChar))
            throw new ArgumentException("A low surrogate is required.", nameof(lowChar));
        if (_settings is not null && _attribute is not null)
        {
            // Every well-formed surrogate pair denotes a legal XML 1.0 scalar.
            Text(char.ConvertFromUtf32(char.ConvertToUtf32(highChar, lowChar)));
            return;
        }
        _writer.CharacterReference(char.ConvertToUtf32(highChar, lowChar));
        _startOpen = false;
        _state = CoreXmlWriteState.Content;
    });
    private const int MaxScalarTokenLength = 64;

    private void RequireScalarTextContext()
    {
        if (!_scalarRawText)
            throw new NotSupportedException("Scalar raw text is not enabled.");
        NoAttribute();
        if (_depth == 0)
            throw new InvalidOperationException("Scalar raw text requires an active element.");
    }

    private void WriteScalarToken(string data)
    {
        if (data is null || data.Length == 0 || data.Length > MaxScalarTokenLength || !IsScalarToken(data))
            throw new ArgumentException("A bounded ASCII boolean or decimal token is required.", nameof(data));
        Text(data); // Validated, escaped Core text only; never raw XML.
    }

    internal override void WriteLayoutWhitespace(string data)
    {
        if (_literalLayout) Run(() => WriteLayoutWhitespaceCore(data));
        else base.WriteLayoutWhitespace(data);
    }

    private void WriteLayoutWhitespaceCore(string data)
    {
        NoAttribute();
        ArgumentNullException.ThrowIfNull(data);
        // Only immutable strings reach Core: char[] callers are snapshotted before callbacks.
        _writer.LiteralElementWhitespace(data.AsSpan());
        _startOpen = false;
        _state = CoreXmlWriteState.Content;
    }

    private void WriteRawContentCore(string data)
    {
        NoAttribute();
        ArgumentNullException.ThrowIfNull(data);
        _writer.ElementContentFragment(data);
        _startOpen = false;
        _state = CoreXmlWriteState.Content;
    }

    public override void WriteRaw(string data) => Run(() =>
    {
        if (_literalLayout)
        {
            WriteRawContentCore(data);
            return;
        }
        RequireScalarTextContext();
        WriteScalarToken(data);
    });

    private static bool IsScalarToken(string data)
    {
        if (data is "true" or "false") return true;
        int i = data[0] == '-' ? 1 : 0;
        int start = i;
        while (i < data.Length && data[i] is >= '0' and <= '9') i++;
        if (i == start) return false;
        if (i == data.Length) return true;
        if (data[i++] != '.') return false;
        start = i;
        while (i < data.Length && data[i] is >= '0' and <= '9') i++;
        return i > start && i == data.Length;
    }
    public override void WriteRaw(char[] buffer, int index, int count) => Run(() =>
    {
        if (_literalLayout)
        {
            NoAttribute();
            ArgumentNullException.ThrowIfNull(buffer);
            ArgumentOutOfRangeException.ThrowIfNegative(index);
            ArgumentOutOfRangeException.ThrowIfNegative(count);
            if (index > buffer.Length - count) throw new ArgumentOutOfRangeException(nameof(index));
            if (count > RawXmlFragmentValidator.MaxContentLength)
                throw new ArgumentOutOfRangeException(nameof(count));
            WriteRawContentCore(new string(buffer.AsSpan(index, count)));
            return;
        }
        RequireScalarTextContext();
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        if (index > buffer.Length - count) throw new ArgumentOutOfRangeException(nameof(index));
        if (count > MaxScalarTokenLength) throw new ArgumentOutOfRangeException(nameof(count));
        WriteScalarToken(new string(buffer, index, count));
    });
    private void SettleBase64()
    {
        if (!_base64Active) return;
        if (_base64CarryCount != 0)
            WriteBase64Value(_base64Carry.AsSpan(0, _base64CarryCount));
        _base64CarryCount = 0;
        _base64Active = false;
    }

    private void WriteBase64Value(ReadOnlySpan<byte> value)
    {
        if (_settings is not null && _attribute is not null)
        {
            if (_asyncStage) CheckStaging(((long)value.Length + 2) / 3 * 4);
            // Aligned full chunks; only the final carry may require padding.
            while (!value.IsEmpty)
            {
                int length = Math.Min(value.Length, 768);
                Text(Convert.ToBase64String(value[..length]));
                value = value[length..];
            }
            return;
        }
        _writer.Base64Value(value);
    }

    public override void WriteBase64(byte[] buffer, int index, int count) => Run(() =>
    {
        if (!_base64Content)
            throw new NotSupportedException("Base64 content is not enabled.");
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        if (index > buffer.Length - count) throw new ArgumentOutOfRangeException(nameof(count));
        if (_settings is null || _declarationPrefix is not null)
            NoAttribute();
        if (_depth == 0)
            throw new InvalidOperationException("Base64 content requires an active element.");

        // Empty content commits the tag; ordinary attribute slices retain Attribute state.
        Text(string.Empty);
        _base64Active = true;
        if (_base64CarryCount != 0)
        {
            while (_base64CarryCount < 3 && count != 0)
            {
                _base64Carry[_base64CarryCount++] = buffer[index++];
                count--;
            }
            if (_base64CarryCount == 3)
            {
                WriteBase64Value(_base64Carry);
                _base64CarryCount = 0;
            }
        }
        // Fixed multiples of three produce no intermediate padding or input-sized copies.
        int aligned = count - count % 3;
        if (aligned != 0)
        {
            WriteBase64Value(buffer.AsSpan(index, aligned));
            index += aligned;
            count -= aligned;
        }
        while (count-- > 0) _base64Carry[_base64CarryCount++] = buffer[index++];
    }, allowBase64: true);
    public override void WriteBinHex(byte[] buffer, int index, int count) => Run(() =>
    {
        if (!_binHexContent)
            throw new NotSupportedException("BinHex content is not enabled.");
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        if (index > buffer.Length - count) throw new ArgumentOutOfRangeException(nameof(count));
        if (_settings is null || _declarationPrefix is not null)
            NoAttribute();
        if (_depth == 0)
            throw new InvalidOperationException("BinHex content requires an active element.");

        if (_settings is not null && _attribute is not null)
        {
            if (_asyncStage) CheckStaging(2L * count);
            // Bounded temporary strings feed the existing shared attribute staging budget.
            while (count != 0)
            {
                int length = Math.Min(count, 512);
                Text(Convert.ToHexString(buffer.AsSpan(index, length)));
                index += length;
                count -= length;
            }
            return; // Empty attribute input leaves its value and state unchanged.
        }
        if (_settings is not null && count == 0)
        {
            // Native empty BinHex enters Content but can still abbreviate an empty element.
            // Seal adapter attributes without publishing Core's pending tag.
            _startOpen = false;
            _state = CoreXmlWriteState.Content;
            return;
        }
        // Seal attributes even for empty experimental input; payload callbacks observe Content.
        _writer.Text(string.Empty);
        _startOpen = false;
        _state = CoreXmlWriteState.Content;
        if (count != 0) _writer.BinHex(buffer.AsSpan(index, count));
    });
    private void RequireNameContentContext(string kind)
    {
        // Only private factories admit ordinary attribute text, never declaration values.
        if (_settings is null || _declarationPrefix is not null)
            NoAttribute();
        if (_depth == 0)
            throw new InvalidOperationException(kind + " content requires an active element.");
    }

    public override void WriteName(string name) => Run(() =>
    {
        if (!_nameContent)
            throw new NotSupportedException("Name content is not enabled.");
        RequireNameContentContext("Name");
        ArgumentNullException.ThrowIfNull(name);
        if (name.Length == 0 || name.Length > _maxNameLength)
            throw new ArgumentException("A bounded lexical QName is required.", nameof(name));
        int colon = name.IndexOf(':');
        if (colon < 0) NcName(name);
        else
        {
            NcName(name.AsSpan(0, colon));
            NcName(name.AsSpan(colon + 1)); // Also rejects any additional colon.
        }
        Text(name); // Validate the complete lexical QName before committing any output.
    });
    public override void WriteNmToken(string nmToken) => Run(() =>
    {
        if (!_nmTokenContent)
            throw new NotSupportedException("NMTOKEN content is not enabled.");
        RequireNameContentContext("NMTOKEN");
        ArgumentNullException.ThrowIfNull(nmToken);
        if (nmToken.Length == 0 || nmToken.Length > _maxNameLength)
            throw new ArgumentException("A bounded, nonempty NMTOKEN is required.", nameof(nmToken));
        for (int i = 0; i < nmToken.Length; i++)
        {
            int scalar = char.ConvertToUtf32(nmToken, i);
            if (!XmlNameCharacters.IsCharacter(scalar, _fourthEdition) && scalar != ':')
                throw new ArgumentException("Invalid XML NMTOKEN.", nameof(nmToken));
            if (scalar > char.MaxValue) i++;
        }
        Text(nmToken); // Validate the entire NameChar+ value before committing any output.
    });
    public override void WriteQualifiedName(string localName, string? ns) => Run(() =>
    {
        if (!_qualifiedNameContent)
            throw new NotSupportedException("Qualified-name content is not enabled.");
        RequireNameContentContext("Qualified-name");
        NcName(localName);
        ns ??= string.Empty;
        CheckUri(ns);
        if (ns == XmlnsNamespace)
            throw new ArgumentException("The namespace-declaration URI cannot qualify content.", nameof(ns));
        string? prefix =
            // Native no-namespace calls emit the local name, even under a nonempty default.
            _settings is not null && ns.Length == 0 ? string.Empty :
            LookupPrefixCore(ns, chargeVisits: true);
        int declarationCharacters = 0;
        if (prefix is null && _settings is not null && _attribute is not null && ns.Length != 0)
        {
            prefix = GenerateNativePrefix();
            if (QNameLength("xmlns", prefix) > _maxNameLength)
                throw new ArgumentException("Namespace declaration name exceeds the name quota.");
            declarationCharacters = checked(ns.Length + (_asyncStage ? 6 + prefix.Length : 0));
        }
        if (prefix is null)
            throw new ArgumentException("No visible namespace binding qualifies the value.", nameof(ns));
        if (prefix.Length != 0) NcName(prefix);
        long length = QNameLength(prefix, localName);
        if (length > _maxNameLength || length > _maxDocumentBytes)
            throw new ArgumentException("Qualified-name content exceeds the name or document quota.");
        // Check the complete value and any synthesized URI before mutating pending scope.
        if (_attribute is not null && length + declarationCharacters > _maxStagedCharacters - _stagedCharacters)
            throw new InvalidOperationException("Attribute staging quota exceeded.");
        // Attribute content does not commit the tag: retain its binding against later rebinding.
        if (_attribute is not null && ns.Length != 0) Bind(prefix, ns);
        Text(QName(prefix, localName));
    });
}
