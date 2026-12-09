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
    private static readonly UTF8Encoding s_utf8 = new(false, true);
    private static readonly CoreXmlWriterSettings s_fifthSyncUtf8 = CreateSettings(s_utf8, Xml10Edition.Fifth, async: false);
    private static readonly CoreXmlWriterSettings s_fourthSyncUtf8 = CreateSettings(s_utf8, Xml10Edition.Fourth, async: false);
    private static readonly CoreXmlWriterSettings s_fifthAsyncUtf8 = CreateSettings(s_utf8, Xml10Edition.Fifth, async: true);
    private static readonly CoreXmlWriterSettings s_fourthAsyncUtf8 = CreateSettings(s_utf8, Xml10Edition.Fourth, async: true);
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
    private List<(string Prefix, string Uri)>? _namespaceHistory;
    private List<int>? _namespaceScopeStarts;
    private readonly bool _explicitNamespaceDeclarations, _qualifiedNameContent, _base64Content, _binHexContent, _nmTokenContent, _nameContent, _characterReferenceContent, _predefinedEntityReferenceContent, _splitCDataSections;
    private byte[]? _base64Carry;
    private int _base64CarryCount;
    private bool _base64Active;
    private const string XmlnsNamespace = "http://www.w3.org/2000/xmlns/";
    private HashSet<string>? _generatedDeclarations;
    private string? _declarationPrefix;
    private int _generatedPrefixNumber;
    // Only active depth and the current tag are retained, plus at most two small empty spares.
    private List<Dictionary<string, string>>? _scopes;
    private Dictionary<string, string>? _spareScope, _secondSpareScope;
    private bool _namespacesActive;
    // One snapshot per active element; inherited strings are shared, not copied.
    private List<(string Lang, CoreXmlSpace Space)>? _contexts;
    private bool _contextsActive;
    private readonly int _maxNameLength, _maxAttributes;
    private readonly long _maxDocumentBytes;
    private readonly long _maxStagedCharacters, _maxNamespaceUriLength, _maxNamespaceWork;
    private readonly bool _asyncStage = false;
    private readonly BorrowedSink? _borrowedSink;
    private HashSet<string>? _attributes;
    private StringBuilder? _value;
    private string? _attributeValue;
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
        BorrowedSink? borrowedSink, bool spaceBeforeEmptyClose, bool literalLayout = false,
        CoreXmlWriterSettings? settings = null, bool fourthEdition = false)
    {
        _maxStagedCharacters = _maxNamespaceUriLength = _maxNamespaceWork = maxDocumentBytes;
        _fourthEdition = fourthEdition;
        _borrowedSink = borrowedSink;
        _splitCDataSections = splitCDataSections;
        _predefinedEntityReferenceContent = predefinedEntityReferenceContent;
        _characterReferenceContent = characterReferenceContent;
        _nameContent = nameContent;
        _nmTokenContent = nmTokenContent;
        _binHexContent = binHexContent;
        _base64Content = base64Content;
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
            options.FourthEdition ? s_fourthSyncUtf8 : s_fifthSyncUtf8, options.FourthEdition);
    }

    internal static FifthEditionXmlWriter Create(TextWriter output, XmlSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(options);
        if (!options.IsReadOnly) throw new InvalidOperationException("Writer qualification requires frozen options.");
        // TextWriter owns encoding; expose its actual encoding, not the stream UTF-8 policy.
        return Create(new BorrowedSink(null, output), options.MaxDepth,
            CreateSettings(output.Encoding, options.XmlEdition), options.FourthEdition);
    }

    // Owned in-memory output uses the same synchronous profile without an intermediate stream.
    internal static FifthEditionXmlWriter Create(IBufferWriter<byte> output, XmlSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (!options.IsReadOnly) throw new InvalidOperationException("Writer qualification requires frozen options.");
        return Create(output, options.MaxDepth,
            options.FourthEdition ? s_fourthSyncUtf8 : s_fifthSyncUtf8, options.FourthEdition, borrowedSink: null);
    }

    // Encoding only: the caller owns the fixed stage and all awaited transport.
    internal static FifthEditionXmlWriter CreateAsyncStage(IBufferWriter<byte> sink, XmlSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(sink);
        ArgumentNullException.ThrowIfNull(options);
        if (!options.IsReadOnly) throw new InvalidOperationException("Writer qualification requires frozen options.");
        return Create(sink, options.MaxDepth,
            options.FourthEdition ? s_fourthAsyncUtf8 : s_fifthAsyncUtf8, options.FourthEdition, borrowedSink: null);
    }

    private static CoreXmlWriterSettings CreateSettings(Encoding encoding, Xml10Edition xmlEdition, bool async = false) =>
        new(encoding, xmlEdition, omitXmlDeclaration: true,
            indent: false, // The serializer owns layout only within known element-only content.
            checkCharacters: true, closeOutput: false,
            newLineHandling: CoreXmlNewLineHandling.Entitize,
            conformanceLevel: CoreXmlConformanceLevel.Document, async: async);

    public override CoreXmlWriterSettings? Settings => _settings;

    private static FifthEditionXmlWriter Create(BorrowedSink sink, int maxDepth, CoreXmlWriterSettings settings,
        bool fourthEdition) => Create(sink, maxDepth, settings, fourthEdition, sink);

    private static FifthEditionXmlWriter Create(IBufferWriter<byte> sink, int maxDepth, CoreXmlWriterSettings settings,
        bool fourthEdition, BorrowedSink? borrowedSink) =>
        new(sink, maxDepth, settings.Async ? AsyncMaxNameLength : int.MaxValue,
            settings.Async ? AsyncMaxAttributes : int.MaxValue, long.MaxValue,
            namespaceAware: true, autoAttributePrefixes: true, documentOperations: true,
            scalarRawText: false, explicitNamespaceDeclarations: true,
            // Finite QName content; only ordinary attribute values may synthesize bindings.
            qualifiedNameContent: true, base64Content: true, binHexContent: true,
            nmTokenContent: true, nameContent: true, characterReferenceContent: true,
            predefinedEntityReferenceContent: true, splitCDataSections: true,
            borrowedSink: borrowedSink, spaceBeforeEmptyClose: true, literalLayout: true, settings: settings,
            fourthEdition: fourthEdition);

    private sealed class BorrowedSink(Stream? stream, TextWriter? text) : IBufferWriter<byte>
    {
        private byte[]? _buffer;
        private int _written;

        public Span<byte> GetSpan(int sizeHint = 0)
        {
            int needed = Math.Max(sizeHint, 1);
            EnsureCapacity(needed);
            return _buffer.AsSpan(_written);
        }

        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            int needed = Math.Max(sizeHint, 1);
            EnsureCapacity(needed);
            return _buffer.AsMemory(_written);
        }

        private void EnsureCapacity(int needed)
        {
            if (_buffer is null)
            {
                _buffer = ArrayPool<byte>.Shared.Rent(Math.Max(256, needed));
                return;
            }
            if (_buffer.Length - _written >= needed) return;
            int required = checked(_written + needed);
            byte[] next = ArrayPool<byte>.Shared.Rent(required);
            if (_written > 0) _buffer.AsSpan(0, _written).CopyTo(next);
            ArrayPool<byte>.Shared.Return(_buffer);
            _buffer = next;
        }

        public void Advance(int count)
        {
            _written += count;
            FlushBuffer();
        }

        private void FlushBuffer()
        {
            if (_written == 0 || _buffer is null) return;
            // Core commits complete UTF-8 scalar runs, never partial decoder input.
            ReadOnlySpan<byte> written = _buffer.AsSpan(0, _written);
            _written = 0;
            if (stream is not null)
            {
                stream.Write(written);
            }
            else if (text is StringWriter && text.GetType() != typeof(StringWriter))
            {
                text.Write(s_utf8.GetString(written));
            }
            else
            {
                int maxChars = written.Length;
                if (maxChars <= 1024)
                {
                    Span<char> chars = stackalloc char[maxChars];
                    int charCount = s_utf8.GetChars(written, chars);
                    text!.Write(chars[..charCount]);
                }
                else
                {
                    char[] rented = ArrayPool<char>.Shared.Rent(maxChars);
                    try
                    {
                        int charCount = s_utf8.GetChars(written, rented);
                        text!.Write(rented.AsSpan(0, charCount));
                    }
                    finally { ArrayPool<char>.Shared.Return(rented); }
                }
            }
        }

        public void Flush()
        {
            FlushBuffer();
            if (stream is not null) stream.Flush();
            else text!.Flush();
        }

        public void ReleaseBuffer()
        {
            if (_buffer is not null)
            {
                ArrayPool<byte>.Shared.Return(_buffer);
                _buffer = null;
                _written = 0;
            }
        }
    }

    public override CoreXmlWriteState WriteState => _closed ? CoreXmlWriteState.Closed : _failed ? CoreXmlWriteState.Error : _state;
    public override string XmlLang => !_closed && !_failed && _contextsActive && _contexts!.Count != 0
        ? _contexts[^1].Lang : string.Empty;
    public override CoreXmlSpace XmlSpace => !_closed && !_failed && _contextsActive && _contexts!.Count != 0
        ? _contexts[^1].Space : CoreXmlSpace.None;

    private TResult Run<TState, TResult>(TState state, Func<FifthEditionXmlWriter, TState, TResult> action,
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
                if (_settings is not null) SettleBase64();
                else
                    throw new InvalidOperationException("Only base64 slices or the element end are allowed during base64 content.");
            }
            TResult result = action(this, state);
            if (_failed) throw new InvalidOperationException("A sink callback attempted to reenter the writer.");
            return result;
        }
        catch { _failed = true; ClearAttribute(); _contexts?.Clear(); _contextsActive = false; throw; }
        finally { _busy = false; }
    }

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
        catch { _failed = true; ClearAttribute(); _contexts?.Clear(); _contextsActive = false; throw; }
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
        _attributeValue = null;
        if (_value is not null)
        {
            if (_value.Capacity > 4096) _value = null;
            else _value.Clear();
        }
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

    private void ChargeUriWork(long count)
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

    private void MaterializeNamespaces(int existingDepth)
    {
        if (_namespacesActive) return;
        _namespacesActive = true;
        _scopes ??= new List<Dictionary<string, string>>();
        if (_settings is not null)
        {
            _namespaceHistory ??= new List<(string Prefix, string Uri)>();
            _namespaceScopeStarts ??= new List<int>();
        }
        for (int i = 0; i < existingDepth; i++)
        {
            var scope = new Dictionary<string, string>(StringComparer.Ordinal) { [string.Empty] = string.Empty };
            _scopes.Add(scope);
            if (_settings is not null)
            {
                _namespaceScopeStarts!.Add(_namespaceHistory!.Count);
                _namespaceHistory.Add((string.Empty, string.Empty));
            }
        }
    }

    private void MaterializeContexts(int existingDepth)
    {
        if (_contextsActive) return;
        _contextsActive = true;
        _contexts ??= new List<(string Lang, CoreXmlSpace Space)>();
        for (int i = 0; i < existingDepth; i++)
            _contexts.Add((string.Empty, CoreXmlSpace.None));
    }

    private void Bind(string prefix, string uri)
    {
        MaterializeNamespaces(_depth);
        var current = _scopes![^1];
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
        if (_settings is not null) _namespaceHistory!.Add((prefix, uri));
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
        if (_explicitNamespaceDeclarations) (_generatedDeclarations ??= new HashSet<string>(StringComparer.Ordinal)).Add(prefix);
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
        MaterializeNamespaces(_depth);
        var current = _scopes![^1];
        if (_asyncStage) ChargeUriWork(checked(prefix.Length + 1));
        if (current.TryGetValue(prefix, out string? used) && !SameUri(used, uri))
            throw new ArgumentException("Conflicting prefix use on one start tag.");
        // An automatic declaration is already pending in Core. An inherited use is not:
        // explicit redundant declarations must still be preserved on this tag.
        if (_generatedDeclarations is null || !_generatedDeclarations.Contains(prefix)) _writer.Attribute(_attribute!, uri);
        else if (_settings is not null) _writer.MakeNamespaceDeclarationExplicit(_attribute!);
        if (_settings is not null && !current.ContainsKey(prefix)) _namespaceHistory!.Add((prefix, uri));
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
        if (_namespaceAware && string.IsNullOrEmpty(prefix))
            _writer.StartElementValidated(localName);
        else
            _writer.StartElement(QName(prefix, localName));
        _rootStarted = true;
        _depth++;
        _attributes?.Clear();
        if (_explicitNamespaceDeclarations) _generatedDeclarations?.Clear();
        if (!_asyncStage) _stagedCharacters = 0;
        if (_namespaceAware)
        {
            if (!_namespacesActive && !_asyncStage && string.IsNullOrEmpty(prefix) && string.IsNullOrEmpty(ns))
            {
                if (_contextsActive)
                    _contexts!.Add(_contexts.Count == 0 ? (string.Empty, CoreXmlSpace.None) : _contexts[^1]);
            }
            else
            {
                if (!_namespacesActive) MaterializeNamespaces(_depth - 1);
                _scopes!.Add(_spareScope ?? new Dictionary<string, string>(StringComparer.Ordinal));
                _spareScope = _secondSpareScope;
                _secondSpareScope = null;
                if (_settings is not null) _namespaceScopeStarts!.Add(_namespaceHistory!.Count);
                Bind(prefix ?? string.Empty, ns ?? string.Empty);
                if (_contextsActive)
                    _contexts!.Add(_contexts.Count == 0 ? (string.Empty, CoreXmlSpace.None) : _contexts[^1]);
            }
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
            if (_namespacesActive)
            {
                if (_settings is not null)
                {
                    int start = _namespaceScopeStarts![^1];
                    _namespaceHistory!.RemoveRange(start, _namespaceHistory.Count - start);
                    _namespaceScopeStarts.RemoveAt(_namespaceScopeStarts.Count - 1);
                }
                var retired = _scopes![^1];
                _scopes.RemoveAt(_scopes.Count - 1);
                // Retain at most two small dictionaries; wide namespace tags do not enlarge either spare.
                if (_secondSpareScope is null && retired.Count <= 8)
                {
                    retired.Clear();
                    _secondSpareScope = _spareScope;
                    _spareScope = retired;
                }
            }
            if (_contextsActive) _contexts!.RemoveAt(_contexts.Count - 1);
        }
        _startOpen = false;
        _state = CoreXmlWriteState.Content;
    }
    public override void WriteEndElement() => End(false);
    public override void WriteFullEndElement() => End(true);

    private string? LookupNamespaceCore(string prefix)
    {
        if (prefix.Length != 0) NcName(prefix);
        if (!_namespacesActive)
        {
            if (prefix.Length == 0)
            {
                if (_depth > 0) ChargeUriWork(1);
                return string.Empty;
            }
            if (_depth > 0) ChargeUriWork((long)_depth * (1L + prefix.Length));
            return prefix == "xml" ? XmlNamespace : prefix == "xmlns" ? XmlnsNamespace : null;
        }
        for (int i = _scopes!.Count - 1; i >= 0; i--)
        {
            ChargeUriWork(1);
            ChargeUriWork(prefix.Length);
            if (_scopes[i].TryGetValue(prefix, out string? uri)) return uri;
        }
        return prefix == "xml" ? XmlNamespace : prefix == "xmlns" ? XmlnsNamespace : prefix.Length == 0 ? string.Empty : null;
    }

    private string GenerateNativePrefix()
    {
        MaterializeNamespaces(_depth);
        var active = new HashSet<string>(StringComparer.Ordinal);
        foreach (var binding in _namespaceHistory!)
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
        MaterializeNamespaces(_depth);
        var active = new HashSet<string>(StringComparer.Ordinal) { "xml" };
        // Charge every scope/mapping visit, even identical-reference URI matches and
        // shadowed bindings. The shared document work bound also limits failed probes.
        for (int i = _scopes!.Count - 1; i >= 0; i--)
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
            if (ns is null)
                ns = prefix.Length == 0
                    ? string.Empty
                    : LookupNamespaceCore(prefix)
                        ?? throw new ArgumentException($"The prefix '{prefix}' is not defined.", nameof(prefix));
            // Capture the native branch before empty-prefix namespace inference below.
            // A null prefix can already resolve to xml; an explicit empty prefix cannot.
            _nativeSpecialAttribute = prefix == "xml" && localName is ("lang" or "space");
            CheckUri(ns);
            if (prefix != "xmlns" && prefix != "xml" && !(prefix.Length == 0 && localName == "xmlns"))
            {
                if (prefix.Length != 0) NcName(prefix);
                if (ns.Length == 0) prefix = string.Empty;
                else if (prefix.Length != 0 && _namespacesActive && _scopes!.Count != 0 &&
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
        var attrs = _attributes ??= new HashSet<string>(StringComparer.Ordinal);
        if (attrs.Count == _maxAttributes || !attrs.Add(name))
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
        _attributeValue = null;
        _value?.Clear();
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
        string value = _value is { Length: > 0 } ? _value.ToString() : _attributeValue ?? string.Empty;
        if (_asyncStage && _declarationPrefix is not null) ChargeUriWork(value.Length);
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
            MaterializeContexts(_depth);
            var context = _contexts![^1];
            _contexts[^1] = (language ? value : context.Lang, space ? acceptedSpace : context.Space);
        }
        ClearAttribute();
        _state = CoreXmlWriteState.Element;
    }

    internal void WriteValidatedAscii(ReadOnlySpan<byte> ascii)
    {
        if (_busy) _failed = true;
        if (_closed || _failed)
            throw new InvalidOperationException("The writer is closed, faulted or active in a sink callback.");
        _busy = true;
        try
        {
            if (_completed) throw new InvalidOperationException("The document is complete.");
            if (_base64Active)
            {
                if (_settings is not null) SettleBase64();
                else throw new InvalidOperationException("Only base64 slices or the element end are allowed during base64 content.");
            }
            if (_attribute is not null) throw new InvalidOperationException("Unexpected validated ASCII write during an open attribute.");
            _writer.TextValidatedAscii(ascii);
            _startOpen = false;
            _state = CoreXmlWriteState.Content;
            if (_failed) throw new InvalidOperationException("A sink callback attempted to reenter the writer.");
        }
        catch { _failed = true; ClearAttribute(); _contexts?.Clear(); _contextsActive = false; throw; }
        finally { _busy = false; }
    }

    private void Text(string? text)
    {
        text ??= string.Empty;
        if (_attribute is not null)
        {
            Reserve(text.Length);
            if (_asyncStage && _declarationPrefix is not null) ChargeUriWork(text.Length);
            if (_value is { Length: > 0 })
                _value.Append(text);
            else if (_attributeValue is null || _attributeValue.Length == 0)
                _attributeValue = text;
            else if (text.Length != 0)
            {
                (_value ??= new StringBuilder()).Append(_attributeValue).Append(text);
                _attributeValue = null;
            }
        }
        else
        {
            _writer.Text(text);
            _startOpen = false;
            _state = CoreXmlWriteState.Content;
        }
    }

    private void TextSpan(ReadOnlySpan<char> text)
    {
        if (_attribute is not null)
        {
            Reserve(text.Length);
            if (_asyncStage && _declarationPrefix is not null) ChargeUriWork(text.Length);
            if (text.IsEmpty)
            {
                if (_attributeValue is null && (_value is null || _value.Length == 0))
                    _attributeValue = string.Empty;
                return;
            }
            if (_value is { Length: > 0 })
                _value.Append(text);
            else if (_attributeValue is { Length: > 0 })
            {
                (_value ??= new StringBuilder()).Append(_attributeValue).Append(text);
                _attributeValue = null;
            }
            else
            {
                _attributeValue = null;
                (_value ??= new StringBuilder()).Append(text);
            }
        }
        else
        {
            _writer.Text(text);
            _startOpen = false;
            _state = CoreXmlWriteState.Content;
        }
    }

    public override void WriteString(string? text) => Run(text, static (writer, value) => writer.Text(value));
    public override void WriteChars(char[] buffer, int index, int count) => Run((buffer, index, count), static (writer, args) =>
    {
        ArgumentNullException.ThrowIfNull(args.buffer);
        ArgumentOutOfRangeException.ThrowIfNegative(args.index);
        ArgumentOutOfRangeException.ThrowIfNegative(args.count);
        if (args.index > args.buffer.Length - args.count) throw new ArgumentOutOfRangeException(nameof(args.count));
        if (args.count > writer._maxDocumentBytes || (writer._attribute is not null && args.count > writer._maxStagedCharacters - writer._stagedCharacters))
            throw new InvalidOperationException("Character buffer exceeds the document or staging quota.");
        writer.TextSpan(args.buffer.AsSpan(args.index, args.count));
    });
    public override void WriteWhitespace(string? ws) => Run(ws, static (writer, value) =>
    {
        value ??= string.Empty;
        if (writer._documentOperations && writer._depth == 0 && writer._attribute is null)
        {
            // Native ordinary whitespace accepts null/empty without emitting bytes.
            // Keep the experimental constructor's nonempty document-whitespace contract.
            if (writer._settings is null || value.Length != 0)
                writer._writer.DocumentWhitespace(value);
            writer.AfterLexical();
            return;
        }
        if (writer._asyncStage && writer._attribute is not null) writer.CheckStaging(value.Length);
        foreach (char c in value)
            if (c is not (' ' or '\t' or '\r' or '\n')) throw new ArgumentException("XML whitespace required.", nameof(ws));
        writer.Text(value);
    });

    private void AfterLexical()
    {
        _startOpen = false;
        // A balanced private root leaves Content; epilog events must not return to Prolog.
        if (_settings is not null && _state == CoreXmlWriteState.Content) return;
        _state = _depth == 0 ? CoreXmlWriteState.Prolog : CoreXmlWriteState.Content;
    }

    private void Lexical<TState>(TState state, Action<FifthEditionXmlWriter, TState> action) =>
        Run((state, action), static (writer, args) =>
        {
            writer.NoAttribute();
            args.action(writer, args.state);
            writer.AfterLexical();
        });

    public override void WriteComment(string? text) => Lexical(text, static (writer, value) =>
    {
        if (writer._settings is not null) writer._writer.Comment(value ?? string.Empty, allowCarriageReturn: true);
        else writer._writer.Comment(value ?? string.Empty);
    });

    public override void WriteCData(string? text) => Lexical(text, static (writer, value) =>
    {
        bool allowCr = writer._settings is not null;
        if (writer._splitCDataSections)
        {
            if (allowCr) writer._writer.CDataSections(value ?? string.Empty, allowCarriageReturn: true);
            else writer._writer.CDataSections(value ?? string.Empty);
        }
        else
        {
            if (allowCr) writer._writer.CData(value ?? string.Empty, allowCarriageReturn: true);
            else writer._writer.CData(value ?? string.Empty);
        }
    });

    public override void WriteProcessingInstruction(string name, string? text) => Lexical((name, text), static (writer, args) =>
    {
        if (writer._settings is not null)
        {
            if (string.Equals(args.name, "xml", StringComparison.Ordinal))
            {
                writer.WriteXmlDeclarationProcessingInstruction(args.text);
                return;
            }
            writer.Name(null, args.name, null, false);
            writer._writer.ProcessingInstruction(args.name, args.text ?? string.Empty, allowCarriageReturn: true, allowLeadingWhitespace: true);
        }
        else
        {
            writer.Name(null, args.name, null, false);
            writer._writer.ProcessingInstruction(args.name, args.text ?? string.Empty);
        }
    });

    private void WriteXmlDeclarationProcessingInstruction(string? text)
    {
        if (_state != CoreXmlWriteState.Start)
            throw new ArgumentException("Cannot write XML declaration. WriteStartDocument method has already written it.");
        if (text is null)
            throw new ArgumentException("Invalid XML declaration.", nameof(text));
        ReadOnlySpan<char> span = text.AsSpan();
        Utf8XmlWriter.ValidateCharacters(span);
        static bool IsSpace(char c) => c is ' ' or '\t' or '\r' or '\n';
        static ReadOnlySpan<char> SkipSpace(ReadOnlySpan<char> s)
        {
            int i = 0;
            while (i < s.Length && IsSpace(s[i])) i++;
            return s[i..];
        }
        static ReadOnlySpan<char> ReadField(ref ReadOnlySpan<char> s, string fieldName)
        {
            if (!s.StartsWith(fieldName.AsSpan(), StringComparison.Ordinal))
                throw new ArgumentException("Invalid XML declaration field.", nameof(text));
            s = SkipSpace(s[fieldName.Length..]);
            if (s.IsEmpty || s[0] != '=')
                throw new ArgumentException("Expected '=' in XML declaration.", nameof(text));
            s = SkipSpace(s[1..]);
            if (s.IsEmpty || (s[0] != '\'' && s[0] != '"'))
                throw new ArgumentException("Expected quoted value in XML declaration.", nameof(text));
            char quote = s[0];
            s = s[1..];
            int close = s.IndexOf(quote);
            if (close < 0)
                throw new ArgumentException("Unterminated XML declaration value.", nameof(text));
            ReadOnlySpan<char> value = s[..close];
            s = s[(close + 1)..];
            return value;
        }
        span = SkipSpace(span);
        ReadOnlySpan<char> version = ReadField(ref span, "version");
        if (_fourthEdition ? !version.SequenceEqual("1.0") :
            version.Length < 3 || version[0] != '1' || version[1] != '.' ||
            version[2..].ContainsAnyExceptInRange('0', '9'))
            throw new ArgumentException("Invalid XML declaration version.", nameof(text));
        bool hasEncoding = false;
        bool? standalone = null;
        if (!span.IsEmpty)
        {
            if (!IsSpace(span[0]))
                throw new ArgumentException("Expected whitespace in XML declaration.", nameof(text));
            span = SkipSpace(span);
            if (!span.IsEmpty && span[0] == 'e')
            {
                ReadOnlySpan<char> encoding = ReadField(ref span, "encoding");
                if (encoding.Length == 0 || !char.IsAsciiLetter(encoding[0]))
                    throw new ArgumentException("Invalid XML declaration encoding.", nameof(text));
                foreach (char ch in encoding)
                    if (!char.IsAsciiLetterOrDigit(ch) && ch is not ('.' or '_' or '-'))
                        throw new ArgumentException("Invalid XML declaration encoding.", nameof(text));
                hasEncoding = true;
                if (!span.IsEmpty)
                {
                    if (!IsSpace(span[0]))
                        throw new ArgumentException("Expected whitespace in XML declaration.", nameof(text));
                    span = SkipSpace(span);
                }
            }
            if (!span.IsEmpty && span[0] == 's')
            {
                ReadOnlySpan<char> sd = ReadField(ref span, "standalone");
                if (sd.SequenceEqual("yes")) standalone = true;
                else if (sd.SequenceEqual("no")) standalone = false;
                else throw new ArgumentException("Invalid XML declaration standalone value.", nameof(text));
                span = SkipSpace(span);
            }
            if (!span.IsEmpty)
                throw new ArgumentException("Unexpected XML declaration content.", nameof(text));
        }
        if (!_settings!.OmitXmlDeclaration)
            _writer.Xml10Declaration(new string(version), hasEncoding, standalone);
    }

    public override void Flush() => Run(this, static (writer, _) => writer._borrowedSink?.Flush(), allowCompleted: true, allowBase64: true);
    public override void Close()
    {
        if (_closed) return;
        if (_busy)
        {
            _failed = true;
            throw new InvalidOperationException("Cannot close during a sink callback.");
        }
        if (_failed)
        {
            ClearAttribute();
            _contexts?.Clear();
            _contextsActive = false;
            _borrowedSink?.ReleaseBuffer();
            _closed = true;
            return;
        }
        try
        {
            Run(this, static (writer, _) =>
            {
                if (writer._settings is not null) writer.FinishDocumentCore(requireRoot: false);
                else
                {
                    writer.NoAttribute();
                    if (!writer._completed) writer._writer.Complete();
                }
                writer._borrowedSink?.Flush();
            }, allowCompleted: true);
        }
        finally
        {
            ClearAttribute();
            _contexts?.Clear();
            _contextsActive = false;
            _borrowedSink?.ReleaseBuffer();
            _closed = true;
        }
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

    private void Unsupported() => Run(this, static (_, _) => throw new NotSupportedException("Operation is outside the experimental writer contract."));
    public override string? LookupPrefix(string ns) =>
        Run(ns, static (writer, value) => writer.LookupPrefixCore(value, chargeVisits: false), allowBase64: true);
    private string? LookupPrefixCore(string ns, bool chargeVisits)
    {
        if (!_namespaceAware) throw new NotSupportedException("Namespace lookup is not supported.");
        ArgumentNullException.ThrowIfNull(ns);
        CheckUri(ns);
        chargeVisits |= _asyncStage; // Async queries must not bypass cumulative scan accounting.
        if (!_namespacesActive)
        {
            if (_settings is not null)
            {
                if (ns.Length == 0)
                {
                    if (chargeVisits && _depth > 0) ChargeUriWork(1);
                    return string.Empty;
                }
                if (_depth > 0) ChargeUriWork((long)_depth * ((chargeVisits ? 1L : 0L) + ns.Length));
                return ns == XmlNamespace ? "xml" : ns == XmlnsNamespace ? "xmlns" : null;
            }
            if (ns == XmlNamespace) return "xml";
            if (ns.Length == 0)
            {
                if (chargeVisits && _depth > 0) ChargeUriWork(2);
                return string.Empty;
            }
            if (_depth > 0) ChargeUriWork((chargeVisits ? 2L * _depth : 0L) + ns.Length);
            return null;
        }
        if (_settings is not null)
        {
            // An empty history or newest-binding match cannot have a shadowed alias.
            // Allocate only when a missed binding requires tracking for older entries.
            HashSet<string>? shadowed = null;
            for (int i = _namespaceHistory!.Count - 1; i >= 0; i--)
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
        for (int i = _scopes!.Count - 1; i >= 0; i--)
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

    internal void WriteXml10StartDocument(string version, bool? standalone = null) => Run((version, standalone), static (writer, args) =>
    {
        if (!writer._documentOperations)
            throw new NotSupportedException("Document operations are not enabled.");
        if (writer._settings is not null && writer._state != CoreXmlWriteState.Start)
            throw new InvalidOperationException("The declaration must be the first operation.");
        writer._writer.Xml10Declaration(args.version, true, args.standalone);
        writer._state = CoreXmlWriteState.Prolog;
    });
    private void StartDocument(bool? standalone)
    {
        if (_settings?.OmitXmlDeclaration == true)
        {
            Run(this, static (writer, _) =>
            {
                writer.NoAttribute();
                if (writer._state != CoreXmlWriteState.Start)
                    throw new InvalidOperationException("The document must start before any content.");
                // Consume the declaration transition, but emit no encoding/standalone bytes.
                writer._state = CoreXmlWriteState.Prolog;
            });
            return;
        }
        WriteXml10StartDocument("1.0", standalone);
    }
    public override void WriteStartDocument() => StartDocument(null);
    public override void WriteStartDocument(bool standalone) => StartDocument(standalone);
    public override void WriteEndDocument() => Run(this, static (writer, _) =>
    {
        if (!writer._documentOperations)
            throw new NotSupportedException("Document operations are not enabled.");
        if (writer._settings is not null)
        {
            writer.FinishDocumentCore(requireRoot: true);
            return;
        }
        writer.NoAttribute();
        writer._writer.Complete(); // Experimental instances require an explicitly balanced root.
        writer._completed = true;
        writer._state = CoreXmlWriteState.Content;
    });
    public override void WriteDocType(string name, string? pubid, string? sysid, string? subset) => Unsupported();
    public override void WriteEntityRef(string name) => Run(name, static (writer, entityName) =>
    {
        if (!writer._predefinedEntityReferenceContent)
            throw new NotSupportedException("Predefined-entity-reference content is not enabled.");
        writer.RequireNameContentContext("Predefined-entity-reference");
        if (writer._settings is not null && writer._attribute is not null)
        {
            ArgumentNullException.ThrowIfNull(entityName);
            // The same five bare names admitted by Core's literal content operation.
            string value = entityName.Length switch
            {
                2 when entityName == "lt" => "<",
                2 when entityName == "gt" => ">",
                3 when entityName == "amp" => "&",
                4 when entityName == "apos" => "'",
                4 when entityName == "quot" => "\"",
                _ => throw new ArgumentException("An XML predefined bare entity name is required.", nameof(name))
            };
            writer.Text(value); // Logical attribute value, escaped normally on attribute completion.
            return;
        }
        // Core validates the exact predefined bare name before committing a pending tag.
        writer._writer.PredefinedEntityReference(entityName);
        writer._startOpen = false;
        writer._state = CoreXmlWriteState.Content;
    });
    public override void WriteCharEntity(char ch) => Run(ch, static (writer, ch) =>
    {
        if (!writer._characterReferenceContent)
            throw new NotSupportedException("Character-reference content is not enabled.");
        writer.RequireNameContentContext("Character-reference");
        if (writer._settings is not null && writer._attribute is not null)
        {
            string value = ch.ToString();
            Utf8XmlWriter.ValidateCharacters(value.AsSpan());
            writer.Text(value);
            return;
        }
        writer._writer.CharacterReference(ch); // Core validates XML legality, including lone surrogates.
        writer._startOpen = false;
        writer._state = CoreXmlWriteState.Content;
    });
    public override void WriteSurrogateCharEntity(char lowChar, char highChar) => Run((lowChar, highChar), static (writer, args) =>
    {
        if (!writer._characterReferenceContent)
            throw new NotSupportedException("Character-reference content is not enabled.");
        writer.RequireNameContentContext("Character-reference");
        // XmlWriter takes low first; validate both operands before Core can commit the tag.
        if (!char.IsHighSurrogate(args.highChar))
            throw new ArgumentException("A high surrogate is required.", nameof(highChar));
        if (!char.IsLowSurrogate(args.lowChar))
            throw new ArgumentException("A low surrogate is required.", nameof(lowChar));
        if (writer._settings is not null && writer._attribute is not null)
        {
            // Every well-formed surrogate pair denotes a legal XML 1.0 scalar.
            writer.Text(char.ConvertFromUtf32(char.ConvertToUtf32(args.highChar, args.lowChar)));
            return;
        }
        writer._writer.CharacterReference(char.ConvertToUtf32(args.highChar, args.lowChar));
        writer._startOpen = false;
        writer._state = CoreXmlWriteState.Content;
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
        if (_literalLayout) Run(data, static (writer, value) => writer.WriteLayoutWhitespaceCore(value));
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

    public override void WriteRaw(string data) => Run(data, static (writer, value) =>
    {
        if (writer._literalLayout)
        {
            writer.WriteRawContentCore(value);
            return;
        }
        writer.RequireScalarTextContext();
        writer.WriteScalarToken(value);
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
    public override void WriteRaw(char[] buffer, int index, int count) => Run((buffer, index, count), static (writer, args) =>
    {
        if (writer._literalLayout)
        {
            writer.NoAttribute();
            ArgumentNullException.ThrowIfNull(args.buffer);
            ArgumentOutOfRangeException.ThrowIfNegative(args.index);
            ArgumentOutOfRangeException.ThrowIfNegative(args.count);
            if (args.index > args.buffer.Length - args.count) throw new ArgumentOutOfRangeException(nameof(index));
            if (args.count > RawXmlFragmentValidator.MaxContentLength)
                throw new ArgumentOutOfRangeException(nameof(count));
            writer.WriteRawContentCore(new string(args.buffer.AsSpan(args.index, args.count)));
            return;
        }
        writer.RequireScalarTextContext();
        ArgumentNullException.ThrowIfNull(args.buffer);
        ArgumentOutOfRangeException.ThrowIfNegative(args.index);
        ArgumentOutOfRangeException.ThrowIfNegative(args.count);
        if (args.index > args.buffer.Length - args.count) throw new ArgumentOutOfRangeException(nameof(index));
        if (args.count > MaxScalarTokenLength) throw new ArgumentOutOfRangeException(nameof(count));
        writer.WriteScalarToken(new string(args.buffer, args.index, args.count));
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

    public override void WriteBase64(byte[] buffer, int index, int count) => Run((buffer, index, count), static (writer, args) =>
    {
        if (!writer._base64Content)
            throw new NotSupportedException("Base64 content is not enabled.");
        ArgumentNullException.ThrowIfNull(args.buffer);
        ArgumentOutOfRangeException.ThrowIfNegative(args.index);
        ArgumentOutOfRangeException.ThrowIfNegative(args.count);
        if (args.index > args.buffer.Length - args.count) throw new ArgumentOutOfRangeException(nameof(count));
        if (writer._settings is null || writer._declarationPrefix is not null)
            writer.NoAttribute();
        if (writer._depth == 0)
            throw new InvalidOperationException("Base64 content requires an active element.");

        int idx = args.index;
        int cnt = args.count;
        // Empty content commits the tag; ordinary attribute slices retain Attribute state.
        writer.Text(string.Empty);
        writer._base64Active = true;
        if (writer._base64CarryCount != 0)
        {
            var carry = writer._base64Carry!;
            while (writer._base64CarryCount < 3 && cnt != 0)
            {
                carry[writer._base64CarryCount++] = args.buffer[idx++];
                cnt--;
            }
            if (writer._base64CarryCount == 3)
            {
                writer.WriteBase64Value(carry);
                writer._base64CarryCount = 0;
            }
        }
        // Fixed multiples of three produce no intermediate padding or input-sized copies.
        int aligned = cnt - cnt % 3;
        if (aligned != 0)
        {
            writer.WriteBase64Value(args.buffer.AsSpan(idx, aligned));
            idx += aligned;
            cnt -= aligned;
        }
        if (cnt > 0)
        {
            var carry = writer._base64Carry ??= new byte[3];
            while (cnt-- > 0) carry[writer._base64CarryCount++] = args.buffer[idx++];
        }
    }, allowBase64: true);
    public override void WriteBinHex(byte[] buffer, int index, int count) => Run((buffer, index, count), static (writer, args) =>
    {
        if (!writer._binHexContent)
            throw new NotSupportedException("BinHex content is not enabled.");
        ArgumentNullException.ThrowIfNull(args.buffer);
        ArgumentOutOfRangeException.ThrowIfNegative(args.index);
        ArgumentOutOfRangeException.ThrowIfNegative(args.count);
        if (args.index > args.buffer.Length - args.count) throw new ArgumentOutOfRangeException(nameof(count));
        if (writer._settings is null || writer._declarationPrefix is not null)
            writer.NoAttribute();
        if (writer._depth == 0)
            throw new InvalidOperationException("BinHex content requires an active element.");

        int idx = args.index;
        int cnt = args.count;
        if (writer._settings is not null && writer._attribute is not null)
        {
            if (writer._asyncStage) writer.CheckStaging(2L * cnt);
            // Bounded temporary strings feed the existing shared attribute staging budget.
            while (cnt != 0)
            {
                int length = Math.Min(cnt, 512);
                writer.Text(Convert.ToHexString(args.buffer.AsSpan(idx, length)));
                idx += length;
                cnt -= length;
            }
            return; // Empty attribute input leaves its value and state unchanged.
        }
        if (writer._settings is not null && cnt == 0)
        {
            // Native empty BinHex enters Content but can still abbreviate an empty element.
            // Seal adapter attributes without publishing Core's pending tag.
            writer._startOpen = false;
            writer._state = CoreXmlWriteState.Content;
            return;
        }
        // Seal attributes even for empty experimental input; payload callbacks observe Content.
        writer._writer.Text(string.Empty);
        writer._startOpen = false;
        writer._state = CoreXmlWriteState.Content;
        if (cnt != 0) writer._writer.BinHex(args.buffer.AsSpan(idx, cnt));
    });
    private void RequireNameContentContext(string kind)
    {
        // Only private factories admit ordinary attribute text, never declaration values.
        if (_settings is null || _declarationPrefix is not null)
            NoAttribute();
        if (_depth == 0)
            throw new InvalidOperationException(kind + " content requires an active element.");
    }

    public override void WriteName(string name) => Run(name, static (writer, value) =>
    {
        if (!writer._nameContent)
            throw new NotSupportedException("Name content is not enabled.");
        writer.RequireNameContentContext("Name");
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length == 0 || value.Length > writer._maxNameLength)
            throw new ArgumentException("A bounded lexical QName is required.", nameof(name));
        int colon = value.IndexOf(':');
        if (colon < 0) writer.NcName(value);
        else
        {
            writer.NcName(value.AsSpan(0, colon));
            writer.NcName(value.AsSpan(colon + 1)); // Also rejects any additional colon.
        }
        writer.Text(value); // Validate the complete lexical QName before committing any output.
    });
    public override void WriteNmToken(string nmToken) => Run(nmToken, static (writer, value) =>
    {
        if (!writer._nmTokenContent)
            throw new NotSupportedException("NMTOKEN content is not enabled.");
        writer.RequireNameContentContext("NMTOKEN");
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length == 0 || value.Length > writer._maxNameLength)
            throw new ArgumentException("A bounded, nonempty NMTOKEN is required.", nameof(nmToken));
        for (int i = 0; i < value.Length; i++)
        {
            int scalar = char.ConvertToUtf32(value, i);
            if (!XmlNameCharacters.IsCharacter(scalar, writer._fourthEdition) && scalar != ':')
                throw new ArgumentException("Invalid XML NMTOKEN.", nameof(nmToken));
            if (scalar > char.MaxValue) i++;
        }
        writer.Text(value); // Validate the entire NameChar+ value before committing any output.
    });
    public override void WriteQualifiedName(string localName, string? ns) => Run((localName, ns), static (writer, args) =>
    {
        if (!writer._qualifiedNameContent)
            throw new NotSupportedException("Qualified-name content is not enabled.");
        writer.RequireNameContentContext("Qualified-name");
        writer.NcName(args.localName);
        string uri = args.ns ?? string.Empty;
        writer.CheckUri(uri);
        if (uri == XmlnsNamespace)
            throw new ArgumentException("The namespace-declaration URI cannot qualify content.", nameof(ns));
        string? prefix =
            // Native no-namespace calls emit the local name, even under a nonempty default.
            writer._settings is not null && uri.Length == 0 ? string.Empty :
            writer.LookupPrefixCore(uri, chargeVisits: true);
        int declarationCharacters = 0;
        if (prefix is null && writer._settings is not null && writer._attribute is not null && uri.Length != 0)
        {
            prefix = writer.GenerateNativePrefix();
            if (QNameLength("xmlns", prefix) > writer._maxNameLength)
                throw new ArgumentException("Namespace declaration name exceeds the name quota.");
            declarationCharacters = checked(uri.Length + (writer._asyncStage ? 6 + prefix.Length : 0));
        }
        if (prefix is null)
            throw new ArgumentException("No visible namespace binding qualifies the value.", nameof(ns));
        if (prefix.Length != 0) writer.NcName(prefix);
        long length = QNameLength(prefix, args.localName);
        if (length > writer._maxNameLength || length > writer._maxDocumentBytes)
            throw new ArgumentException("Qualified-name content exceeds the name or document quota.");
        // Check the complete value and any synthesized URI before mutating pending scope.
        if (writer._attribute is not null && length + declarationCharacters > writer._maxStagedCharacters - writer._stagedCharacters)
            throw new InvalidOperationException("Attribute staging quota exceeded.");
        // Attribute content does not commit the tag: retain its binding against later rebinding.
        if (writer._attribute is not null && uri.Length != 0) writer.Bind(prefix, uri);
        writer.Text(QName(prefix, args.localName));
    });
}
