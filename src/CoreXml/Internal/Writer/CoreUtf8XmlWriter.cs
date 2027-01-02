using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;

namespace CoreXml.Internal.Writer;

/// <summary>Owned writer engine with namespace auto-binding. The sink is borrowed; failures are terminal.
/// The settings-null direct constructor retains the original bounded opt-in profile.</summary>
internal sealed partial class CoreUtf8XmlWriter : CoreXmlWriter
{
    private const string XmlNamespace = "http://www.w3.org/XML/1998/namespace";
    private static readonly UTF8Encoding s_utf8 = new(false, true);
    private static readonly CoreXmlWriterSettings s_fifthSyncUtf8 = CreateSettings(s_utf8, Xml10Edition.Fifth, async: false, omitXmlDeclaration: true);
    private static readonly CoreXmlWriterSettings s_fifthSyncUtf8Decl = CreateSettings(s_utf8, Xml10Edition.Fifth, async: false, omitXmlDeclaration: false);
    private static readonly CoreXmlWriterSettings s_fourthSyncUtf8 = CreateSettings(s_utf8, Xml10Edition.Fourth, async: false, omitXmlDeclaration: true);
    private static readonly CoreXmlWriterSettings s_fourthSyncUtf8Decl = CreateSettings(s_utf8, Xml10Edition.Fourth, async: false, omitXmlDeclaration: false);
    private static readonly CoreXmlWriterSettings s_xml11SyncUtf8 = CreateSettings(s_utf8, Xml10Edition.Fifth, async: false, xmlVersion: XmlVersion.Xml11, omitXmlDeclaration: false);
    private static readonly CoreXmlWriterSettings s_xml11SyncUtf8Omit = CreateSettings(s_utf8, Xml10Edition.Fifth, async: false, xmlVersion: XmlVersion.Xml11, omitXmlDeclaration: true);
    private static readonly CoreXmlWriterSettings s_fifthAsyncUtf8 = CreateSettings(s_utf8, Xml10Edition.Fifth, async: true, omitXmlDeclaration: true);
    private static readonly CoreXmlWriterSettings s_fifthAsyncUtf8Decl = CreateSettings(s_utf8, Xml10Edition.Fifth, async: true, omitXmlDeclaration: false);
    private static readonly CoreXmlWriterSettings s_fourthAsyncUtf8 = CreateSettings(s_utf8, Xml10Edition.Fourth, async: true, omitXmlDeclaration: true);
    private static readonly CoreXmlWriterSettings s_fourthAsyncUtf8Decl = CreateSettings(s_utf8, Xml10Edition.Fourth, async: true, omitXmlDeclaration: false);
    private static readonly CoreXmlWriterSettings s_xml11AsyncUtf8 = CreateSettings(s_utf8, Xml10Edition.Fifth, async: true, xmlVersion: XmlVersion.Xml11, omitXmlDeclaration: false);
    private static readonly CoreXmlWriterSettings s_xml11AsyncUtf8Omit = CreateSettings(s_utf8, Xml10Edition.Fifth, async: true, xmlVersion: XmlVersion.Xml11, omitXmlDeclaration: true);
    private readonly Utf8XmlWriter _writer;
    private readonly bool _fourthEdition;
    private readonly bool _xml11;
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
    private struct ScopeFrame
    {
        public int Start;
        public Dictionary<string, string>? WideMap;
    }

    private const int WideScopeThreshold = 8;
    // Flat depth-indexed scope stack; wide tags (> 8 bindings) lazily promote a per-frame map discarded on pop.
    private List<ScopeFrame>? _scopeFrames;
    private List<(string Prefix, string Uri)>? _scopeEntries;
    private bool _namespacesActive;
    // One snapshot per active element; inherited strings are shared, not copied.
    private List<(string Lang, CoreXmlSpace Space)>? _contexts;
    private bool _contextsActive;
    private readonly int _maxNameLength, _maxAttributes;
    private readonly long _maxDocumentBytes;
    private readonly long _maxStagedCharacters, _maxNamespaceUriLength, _maxNamespaceWork;
    private readonly bool _asyncStage;
    private readonly BorrowedSink? _borrowedSink;
    private HashSet<string>? _attributes;
    private StringBuilder? _value;
    private string? _attributeValue;
    private string? _attribute;
    private long _stagedCharacters;
    private int _depth;
    private int _minElementDepth;
    private long _uriWorkCharacters;
    private bool _startOpen, _busy, _closed, _failed, _completed;
    private CoreXmlWriteState _state = CoreXmlWriteState.Start;

    public CoreUtf8XmlWriter(IBufferWriter<byte> sink, int maxDepth = 64,
        int maxNameLength = 256, int maxAttributes = 64, int maxDocumentBytes = 1048576,
        bool namespaceAware = false, bool autoAttributePrefixes = false, bool documentOperations = false,
        bool scalarRawText = false, bool explicitNamespaceDeclarations = false,
        bool qualifiedNameContent = false, bool base64Content = false, bool binHexContent = false,
        bool nmTokenContent = false, bool nameContent = false, bool characterReferenceContent = false,
        bool predefinedEntityReferenceContent = false, bool splitCDataSections = false)
        : this(sink, maxDepth, maxNameLength, maxAttributes, maxDocumentBytes,
            namespaceAware, autoAttributePrefixes, documentOperations, scalarRawText,
            explicitNamespaceDeclarations, qualifiedNameContent, base64Content, binHexContent,
            nmTokenContent, nameContent, characterReferenceContent, predefinedEntityReferenceContent,
            splitCDataSections, null, false)
    {
    }

    private CoreUtf8XmlWriter(IBufferWriter<byte> sink, int maxDepth,
        int maxNameLength, int maxAttributes, long maxDocumentBytes,
        bool namespaceAware, bool autoAttributePrefixes, bool documentOperations,
        bool scalarRawText, bool explicitNamespaceDeclarations,
        bool qualifiedNameContent, bool base64Content, bool binHexContent,
        bool nmTokenContent, bool nameContent, bool characterReferenceContent,
        bool predefinedEntityReferenceContent, bool splitCDataSections,
        BorrowedSink? borrowedSink, bool spaceBeforeEmptyClose, bool literalLayout = false,
        CoreXmlWriterSettings? settings = null, bool fourthEdition = false, bool xml11 = false)
    {
        _maxStagedCharacters = _maxNamespaceUriLength = _maxNamespaceWork = maxDocumentBytes;
        _fourthEdition = fourthEdition;
        _xml11 = xml11;
        _borrowedSink = borrowedSink;
        _splitCDataSections = splitCDataSections;
        _predefinedEntityReferenceContent = predefinedEntityReferenceContent;
        _characterReferenceContent = characterReferenceContent;
        _nameContent = nameContent;
        _nmTokenContent = nmTokenContent;
        _binHexContent = binHexContent;
        _base64Content = base64Content;
        if (qualifiedNameContent && !namespaceAware)
            ThrowHelper.ThrowArgumentException("Qualified-name content requires namespace-aware mode.", nameof(qualifiedNameContent));
        _qualifiedNameContent = qualifiedNameContent;
        if (explicitNamespaceDeclarations && !namespaceAware)
            ThrowHelper.ThrowArgumentException("Explicit namespace declarations require namespace-aware mode.", nameof(explicitNamespaceDeclarations));
        _explicitNamespaceDeclarations = explicitNamespaceDeclarations;
        if (scalarRawText && !documentOperations)
            ThrowHelper.ThrowArgumentException("Scalar raw text requires document operations.", nameof(scalarRawText));
        _scalarRawText = scalarRawText;
        if (autoAttributePrefixes && !namespaceAware)
            ThrowHelper.ThrowArgumentException("Automatic attribute prefixes require namespace-aware mode.", nameof(autoAttributePrefixes));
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
            deferAutomaticDeclarations: settings is not null, fourthEdition: fourthEdition, xml11: xml11);
        _namespaceAware = namespaceAware;
        _maxNameLength = maxNameLength;
        _maxAttributes = maxAttributes;
        _maxDocumentBytes = maxDocumentBytes;
    }

    internal void Reset()
    {
        if (_busy)
            ThrowHelper.ThrowInvalidOperationException("Reentrant writer operation.");
        ObjectDisposedException.ThrowIf(_closed, this);
        if (_borrowedSink is not null)
            ThrowHelper.ThrowNotSupportedException("Reset is only supported for IBufferWriter-backed writers.");
        _writer.Reset();
        _nativeSpecialAttribute = false;
        _rootStarted = false;
        _namespaceHistory?.Clear();
        _namespaceScopeStarts?.Clear();
        _base64CarryCount = 0;
        _base64Active = false;
        _generatedDeclarations?.Clear();
        _declarationPrefix = null;
        _generatedPrefixNumber = 0;
        _scopeFrames?.Clear();
        _scopeEntries?.Clear();
        _namespacesActive = false;
        _contexts?.Clear();
        _contextsActive = false;
        _attributes?.Clear();
        _value?.Clear();
        _attributeValue = null;
        _attribute = null;
        _stagedCharacters = 0;
        _depth = 0;
        _minElementDepth = 0;
        _uriWorkCharacters = 0;
        _startOpen = false;
        _failed = false;
        _completed = false;
        _state = CoreXmlWriteState.Start;
    }

    // Finite synchronous candidate transport; public owned-output selection is in XmlSerializer.
    internal static CoreUtf8XmlWriter Create(Stream output, XmlSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(options);
        if (!options.IsReadOnly) ThrowHelper.ThrowInvalidOperationException("Writer qualification requires frozen options.");
        return Create(new BorrowedSink(output, null), options.MaxDepth,
            SelectSettings(options, async: false),
            options.FourthEdition, options.IsXml11);
    }

    internal static CoreUtf8XmlWriter Create(TextWriter output, XmlSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(options);
        if (!options.IsReadOnly) ThrowHelper.ThrowInvalidOperationException("Writer qualification requires frozen options.");
        // TextWriter owns encoding; expose its actual encoding, not the stream UTF-8 policy.
        return Create(new BorrowedSink(null, output), options.MaxDepth,
            CreateSettings(output.Encoding, options.XmlEdition, xmlVersion: options.XmlVersion, omitXmlDeclaration: options.OmitXmlDeclaration), options.FourthEdition, options.IsXml11);
    }

    // Owned in-memory output uses the same synchronous profile without an intermediate stream.
    internal static CoreUtf8XmlWriter Create(IBufferWriter<byte> output, XmlSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (!options.IsReadOnly) ThrowHelper.ThrowInvalidOperationException("Writer qualification requires frozen options.");
        return Create(output, options.MaxDepth,
            SelectSettings(options, async: false),
            options.FourthEdition, borrowedSink: null, xml11: options.IsXml11);
    }

    // Encoding only: the caller owns the fixed stage and all awaited transport.
    internal static CoreUtf8XmlWriter CreateAsyncStage(IBufferWriter<byte> sink, XmlSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(sink);
        ArgumentNullException.ThrowIfNull(options);
        if (!options.IsReadOnly) ThrowHelper.ThrowInvalidOperationException("Writer qualification requires frozen options.");
        return Create(sink, options.MaxDepth,
            SelectSettings(options, async: true),
            options.FourthEdition, borrowedSink: null, xml11: options.IsXml11);
    }

    private static CoreXmlWriterSettings SelectSettings(XmlSerializerOptions options, bool async)
    {
        bool omit = options.OmitXmlDeclaration;
        if (options.IsXml11)
            return async ? (omit ? s_xml11AsyncUtf8Omit : s_xml11AsyncUtf8) : (omit ? s_xml11SyncUtf8Omit : s_xml11SyncUtf8);
        if (options.FourthEdition)
            return async ? (omit ? s_fourthAsyncUtf8 : s_fourthAsyncUtf8Decl) : (omit ? s_fourthSyncUtf8 : s_fourthSyncUtf8Decl);
        return async ? (omit ? s_fifthAsyncUtf8 : s_fifthAsyncUtf8Decl) : (omit ? s_fifthSyncUtf8 : s_fifthSyncUtf8Decl);
    }

    private static CoreXmlWriterSettings CreateSettings(Encoding encoding, Xml10Edition xmlEdition, bool async = false, XmlVersion xmlVersion = XmlVersion.Xml10, bool? omitXmlDeclaration = null) =>
        new(encoding, xmlEdition, omitXmlDeclaration: omitXmlDeclaration ?? (xmlVersion != XmlVersion.Xml11),
            indent: false, // The serializer owns layout only within known element-only content.
            checkCharacters: true, closeOutput: false,
            newLineHandling: CoreXmlNewLineHandling.Entitize,
            conformanceLevel: CoreXmlConformanceLevel.Document, async: async, xmlVersion: xmlVersion);

    public override CoreXmlWriterSettings? Settings => _settings;

    private static CoreUtf8XmlWriter Create(BorrowedSink sink, int maxDepth, CoreXmlWriterSettings settings,
        bool fourthEdition, bool xml11 = false) => Create(sink, maxDepth, settings, fourthEdition, sink, xml11);

    private static CoreUtf8XmlWriter Create(IBufferWriter<byte> sink, int maxDepth, CoreXmlWriterSettings settings,
        bool fourthEdition, BorrowedSink? borrowedSink, bool xml11 = false) =>
        new(sink, maxDepth, settings.Async ? AsyncMaxNameLength : int.MaxValue,
            settings.Async ? AsyncMaxAttributes : int.MaxValue, long.MaxValue,
            namespaceAware: true, autoAttributePrefixes: true, documentOperations: true,
            scalarRawText: false, explicitNamespaceDeclarations: true,
            // Finite QName content; only ordinary attribute values may synthesize bindings.
            qualifiedNameContent: true, base64Content: true, binHexContent: true,
            nmTokenContent: true, nameContent: true, characterReferenceContent: true,
            predefinedEntityReferenceContent: true, splitCDataSections: true,
            borrowedSink: borrowedSink, spaceBeforeEmptyClose: true, literalLayout: true, settings: settings,
            fourthEdition: fourthEdition, xml11: xml11);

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
            byte[] old = _buffer;
            if (_written > 0) old.AsSpan(0, _written).CopyTo(next);
            _buffer = next;
            ZeroingArrayPool.Return(old);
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
                    WriteUtf8ToTextSmall(text!, written);
                }
                else
                {
                    char[] rented = ArrayPool<char>.Shared.Rent(maxChars);
                    try
                    {
                        int charCount = s_utf8.GetChars(written, rented);
                        text!.Write(rented.AsSpan(0, charCount));
                    }
                    finally
                    {
                        ZeroingArrayPool.Return(rented);
                    }
                }
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void WriteUtf8ToTextSmall(TextWriter text, ReadOnlySpan<byte> written)
        {
            StackBuffer1024<char> charsStorage = default;
            Span<char> chars = charsStorage.AsSpan(written.Length);
            int charCount = s_utf8.GetChars(written, chars);
            text.Write(chars[..charCount]);
        }

        public void Flush()
        {
            FlushBuffer();
            if (stream is not null) stream.Flush();
            else text!.Flush();
        }

        public void ReleaseBuffer()
        {
            byte[]? buffer = _buffer;
            _buffer = null;
            _written = 0;
            if (buffer is not null)
                ZeroingArrayPool.Return(buffer);
        }
    }

    public override CoreXmlWriteState WriteState => _closed ? CoreXmlWriteState.Closed : _failed ? CoreXmlWriteState.Error : _state;
    internal int Depth => _depth;
    internal int MinElementDepth
    {
        get => _minElementDepth;
        set => _minElementDepth = value;
    }
    public override string XmlLang => !_closed && !_failed && _contextsActive && _contexts!.Count != 0
        ? _contexts[^1].Lang : string.Empty;
    public override CoreXmlSpace XmlSpace => !_closed && !_failed && _contextsActive && _contexts!.Count != 0
        ? _contexts[^1].Space : CoreXmlSpace.None;

    private TResult Run<TState, TResult>(TState state, Func<CoreUtf8XmlWriter, TState, TResult> action,
        bool allowCompleted = false, bool allowBase64 = false)
    {
        if (_busy) _failed = true;
        if (_closed || _failed)
            ThrowHelper.ThrowWriterClosedOrFaulted();
        _busy = true;
        try
        {
            if (_completed && !allowCompleted)
                ThrowHelper.ThrowDocumentComplete();
            if (_base64Active && !allowBase64)
            {
                if (_settings is not null) SettleBase64();
                else
                    ThrowHelper.ThrowBase64ContentRestricted();
            }
            TResult result = action(this, state);
            if (_failed) ThrowHelper.ThrowSinkReentered();
            return result;
        }
        catch { _failed = true; ClearAttribute(); _contexts?.Clear(); _contextsActive = false; throw; }
        finally { _busy = false; }
    }

    // Keep a single lifecycle/failure fence; hot operations carry their arguments as values
    // rather than allocating a capturing delegate for each writer event.
    private void Run<TState>(TState state, Action<CoreUtf8XmlWriter, TState> action,
        bool allowCompleted = false, bool allowBase64 = false)
    {
        if (_busy) _failed = true;
        if (_closed || _failed)
            ThrowHelper.ThrowWriterClosedOrFaulted();
        _busy = true;
        try
        {
            if (_completed && !allowCompleted)
                ThrowHelper.ThrowDocumentComplete();
            if (_base64Active && !allowBase64)
            {
                // Settle before the next mutating operation, including its argument checks.
                // Observations and contiguous slices opt out; the direct-constructor profile stays modal.
                if (_settings is not null) SettleBase64();
                else
                    ThrowHelper.ThrowBase64ContentRestricted();
            }
            action(this, state);
            if (_failed) ThrowHelper.ThrowSinkReentered();
        }
        catch { _failed = true; ClearAttribute(); _contexts?.Clear(); _contextsActive = false; throw; }
        finally { _busy = false; }
    }

    private void CheckSink()
    {
        if (_failed || _closed)
            ThrowHelper.ThrowSinkReentered();
    }

    // Check on both sides: a callback may catch a nested operation's rejection.
    // Already completed advances remain visible, but no later sink call is allowed.
    private sealed class FencedSink(CoreUtf8XmlWriter owner, IBufferWriter<byte> sink) : IBufferWriter<byte>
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
        if (_attribute is not null) ThrowHelper.ThrowInvalidOperationException("An attribute is still open.");
    }

    public override void WriteStartElement(string? prefix, string localName, string? ns) =>
        Run((prefix, localName, ns), static (writer, args) => writer.StartElementCore(args.prefix, args.localName, args.ns));

    private void StartElementCore(string? prefix, string localName, string? ns)
    {
        NoAttribute();
        if (_settings is not null)
        {
            prefix ??= ns is null ? string.Empty : LookupPrefixCore(ns, chargeVisits: true) ?? string.Empty;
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
                _scopeFrames!.Add(new ScopeFrame { Start = _scopeEntries!.Count });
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
        if (_depth <= _minElementDepth)
            ThrowHelper.ThrowInvalidOperationException("Converter cannot close an ancestor element.");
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
                var retired = _scopeFrames![^1];
                _scopeFrames.RemoveAt(_scopeFrames.Count - 1);
                _scopeEntries!.RemoveRange(retired.Start, _scopeEntries.Count - retired.Start);
            }
            if (_contextsActive) _contexts!.RemoveAt(_contexts.Count - 1);
        }
        _startOpen = false;
        _state = CoreXmlWriteState.Content;
    }
    public override void WriteEndElement() => End(false);
    public override void WriteFullEndElement() => End(true);

    public override void WriteStartAttribute(string? prefix, string localName, string? ns) =>
        Run((prefix, localName, ns), static (writer, args) => writer.StartAttributeCore(args.prefix, args.localName, args.ns));

    private void StartAttributeCore(string? prefix, string localName, string? ns)
    {
        NoAttribute();
        if (_settings is not null)
        {
            prefix ??= ns is null || (string.Equals(localName, "xmlns", StringComparison.Ordinal) && string.Equals(ns, XmlnsNamespace, StringComparison.Ordinal))
                    ? string.Empty : LookupPrefixCore(ns, chargeVisits: true) ?? string.Empty;
            ns ??= prefix.Length == 0
                    ? string.Empty
                    : LookupNamespaceCore(prefix)
                        ?? throw new ArgumentException($"The prefix '{prefix}' is not defined.", nameof(prefix));
            // Capture the native branch before empty-prefix namespace inference below.
            // A null prefix can already resolve to xml; an explicit empty prefix cannot.
            _nativeSpecialAttribute = string.Equals(prefix, "xml", StringComparison.Ordinal) && localName is ("lang" or "space");
            CheckUri(ns);
            if (!string.Equals(prefix, "xmlns", StringComparison.Ordinal) && !string.Equals(prefix, "xml", StringComparison.Ordinal) && !(prefix.Length == 0 && string.Equals(localName, "xmlns", StringComparison.Ordinal)))
            {
                if (prefix.Length != 0) NcName(prefix);
                if (ns.Length == 0) prefix = string.Empty;
                else if (prefix.Length != 0 && _namespacesActive && _scopeFrames!.Count != 0 &&
                    TryGetScopeBinding(_scopeFrames.Count - 1, prefix, out string? used) && !SameUri(used!, ns))
                    prefix = GenerateNativePrefix();
            }
        }
        bool declaration = DeclarationName(prefix, localName, ns);
        if (!declaration) Name(prefix, localName, ns, true);
        if (!_startOpen) ThrowHelper.ThrowInvalidOperationException("Attributes require an open start tag.");
        if (!declaration && _autoAttributePrefixes && string.IsNullOrEmpty(prefix) && !string.IsNullOrEmpty(ns))
        {
            prefix = AttributePrefix(ns);
            Name(prefix, localName, ns, true); // Enforce the complete inferred QName quota too.
        }
        if (_asyncStage) Reserve(QNameLength(prefix, localName));
        string name = QName(prefix, localName);
        var attrs = _attributes ??= [with(StringComparer.Ordinal)];
        if (attrs.Count == _maxAttributes || !attrs.Add(name))
            ThrowHelper.ThrowArgumentException("Duplicate attribute or attribute quota exceeded.", nameof(localName));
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
            ThrowHelper.ThrowInvalidOperationException("Attribute staging quota exceeded.");
    }

    public override void WriteEndAttribute() => Run(this, static (_, writer) => writer.EndAttributeCore());

    private void EndAttributeCore()
    {
        if (_attribute is null) ThrowHelper.ThrowInvalidOperationException("No attribute is open.");
        string value = _value is { Length: > 0 } ? _value.ToString() : _attributeValue ?? string.Empty;
        if (_asyncStage && _declarationPrefix is not null) ChargeUriWork(value.Length);
        if (_declarationPrefix is not null)
        {
            EndDeclaration(value);
            ClearAttribute();
            _state = CoreXmlWriteState.Element;
            return;
        }
        bool language = _namespaceAware && string.Equals(_attribute, "xml:lang", StringComparison.Ordinal);
        bool space = _namespaceAware && string.Equals(_attribute, "xml:space", StringComparison.Ordinal);
        CoreXmlSpace acceptedSpace = CoreXmlSpace.None;
        if (space)
        {
            var token = value.AsSpan().Trim(" \t\r\n".AsSpan());
            if (token is "default")
            {
                value = "default";
                acceptedSpace = CoreXmlSpace.Default;
            }
            else if (token is "preserve")
            {
                value = "preserve";
                acceptedSpace = CoreXmlSpace.Preserve;
            }
            else
            {
                ThrowHelper.ThrowArgumentException("xml:space must be 'default' or 'preserve'.");
            }
        }
        _writer.Attribute(_attribute, value);
        // Publish only after Core accepts the complete value and its pending-tag budget.
        if ((language || space)
            && (_settings is null || _nativeSpecialAttribute)
            )
        {
            MaterializeContexts(_depth);
            var (Lang, Space) = _contexts![^1];
            _contexts[^1] = (language ? value : Lang, space ? acceptedSpace : Space);
        }
        ClearAttribute();
        _state = CoreXmlWriteState.Element;
    }

    public override void Flush() => Run(this, static (writer, _) => writer._borrowedSink?.Flush(), allowCompleted: true, allowBase64: true);
    public override void Close()
    {
        if (_closed) return;
        if (_busy)
        {
            _failed = true;
            ThrowHelper.ThrowInvalidOperationException("Cannot close during a sink callback.");
        }
        if (_failed)
        {
            ClearAttribute();
            _contexts?.Clear();
            _contextsActive = false;
            _writer.Dispose();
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
            _writer.Dispose();
            _borrowedSink?.ReleaseBuffer();
            _closed = true;
        }
    }

    /// <summary>Releases owned pooled writer buffers without finishing or flushing an aborted document.</summary>
    internal void AbortAndDispose()
    {
        if (_closed) return;
        _failed = true;
        ClearAttribute();
        _contexts?.Clear();
        _contextsActive = false;
        _writer.Dispose();
        _borrowedSink?.ReleaseBuffer();
        _closed = true;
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

    private void Unsupported() => Run(this, static (_, _) => ThrowHelper.ThrowNotSupportedException("Operation is outside the experimental writer contract."));

    internal void WriteXml10StartDocument(string version, bool? standalone = null) => Run((version, standalone), static (writer, args) =>
    {
        if (!writer._documentOperations)
            ThrowHelper.ThrowNotSupportedException("Document operations are not enabled.");
        if (writer._settings is not null && writer._state != CoreXmlWriteState.Start)
            ThrowHelper.ThrowInvalidOperationException("The declaration must be the first operation.");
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
                    ThrowHelper.ThrowInvalidOperationException("The document must start before any content.");
                // Consume the declaration transition, but emit no encoding/standalone bytes.
                writer._state = CoreXmlWriteState.Prolog;
            });
            return;
        }
        if (_xml11)
        {
            Run(standalone, static (writer, sd) =>
            {
                if (!writer._documentOperations)
                    ThrowHelper.ThrowNotSupportedException("Document operations are not enabled.");
                if (writer._settings is not null && writer._state != CoreXmlWriteState.Start)
                    ThrowHelper.ThrowInvalidOperationException("The declaration must be the first operation.");
                writer._writer.XmlDeclaration(includeEncoding: false, sd);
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
            ThrowHelper.ThrowNotSupportedException("Document operations are not enabled.");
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
}
