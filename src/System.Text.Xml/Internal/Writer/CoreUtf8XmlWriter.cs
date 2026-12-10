using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Xml.Internal;

namespace System.Text.Xml.Internal.Writer;

/// <summary>Owned writer engine with namespace auto-binding. The sink is borrowed; failures are terminal.
/// The settings-null direct constructor retains the original bounded opt-in profile.</summary>
internal sealed class CoreUtf8XmlWriter : CoreXmlWriter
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
        : this(sink, maxDepth, maxNameLength, maxAttributes, (long)maxDocumentBytes,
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
    internal static CoreUtf8XmlWriter Create(Stream output, XmlSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(options);
        if (!options.IsReadOnly) throw new InvalidOperationException("Writer qualification requires frozen options.");
        return Create(new BorrowedSink(output, null), options.MaxDepth,
            options.FourthEdition ? s_fourthSyncUtf8 : s_fifthSyncUtf8, options.FourthEdition);
    }

    internal static CoreUtf8XmlWriter Create(TextWriter output, XmlSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(options);
        if (!options.IsReadOnly) throw new InvalidOperationException("Writer qualification requires frozen options.");
        // TextWriter owns encoding; expose its actual encoding, not the stream UTF-8 policy.
        return Create(new BorrowedSink(null, output), options.MaxDepth,
            CreateSettings(output.Encoding, options.XmlEdition), options.FourthEdition);
    }

    // Owned in-memory output uses the same synchronous profile without an intermediate stream.
    internal static CoreUtf8XmlWriter Create(IBufferWriter<byte> output, XmlSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (!options.IsReadOnly) throw new InvalidOperationException("Writer qualification requires frozen options.");
        return Create(output, options.MaxDepth,
            options.FourthEdition ? s_fourthSyncUtf8 : s_fifthSyncUtf8, options.FourthEdition, borrowedSink: null);
    }

    // Encoding only: the caller owns the fixed stage and all awaited transport.
    internal static CoreUtf8XmlWriter CreateAsyncStage(IBufferWriter<byte> sink, XmlSerializerOptions options)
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

    private static CoreUtf8XmlWriter Create(BorrowedSink sink, int maxDepth, CoreXmlWriterSettings settings,
        bool fourthEdition) => Create(sink, maxDepth, settings, fourthEdition, sink);

    private static CoreUtf8XmlWriter Create(IBufferWriter<byte> sink, int maxDepth, CoreXmlWriterSettings settings,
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

    private TResult Run<TState, TResult>(TState state, Func<CoreUtf8XmlWriter, TState, TResult> action,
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
    private void Run<TState>(TState state, Action<CoreUtf8XmlWriter, TState> action,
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
        if (localName.Length == 0 || localName.Length > _maxNameLength || localName.Contains(':', StringComparison.Ordinal))
            throw new ArgumentException("A bounded, unqualified NCName is required.", nameof(localName));
        if (attribute && string.Equals(localName, "xmlns", StringComparison.Ordinal)) throw new NotSupportedException("Namespace declarations are not supported.");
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
            throw new ArgumentException("QName exceeds the name quota.", nameof(localName));
        bool inferPrefix = _autoAttributePrefixes && attribute && prefix.Length == 0;
        if (string.Equals(prefix, "xmlns", StringComparison.Ordinal) || (attribute && prefix.Length == 0 && string.Equals(localName, "xmlns", StringComparison.Ordinal)) ||
string.Equals(uri, "http://www.w3.org/2000/xmlns/", StringComparison.Ordinal) ||
            (string.Equals(prefix, "xml", StringComparison.Ordinal) ? !string.Equals(uri, XmlNamespace, StringComparison.Ordinal) : string.Equals(uri, XmlNamespace, StringComparison.Ordinal) && !inferPrefix) ||
            (prefix.Length != 0 && uri.Length == 0) ||
            (attribute && prefix.Length == 0 && uri.Length != 0 && !inferPrefix))
            throw new ArgumentException("Invalid namespace binding or explicit namespace declaration.", nameof(uri));
    }

    private void NcName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        NcName(name.AsSpan());
    }

    private void NcName(ReadOnlySpan<char> name)
    {
        if (name.Length == 0 || name.Length > _maxNameLength)
            throw new ArgumentException("A bounded NCName is required.", nameof(name));
        if (!XmlNameCharacters.IsNCName(name, _fourthEdition))
            throw new ArgumentException("Invalid NCName.", nameof(name));
    }

    private void MaterializeNamespaces(int existingDepth)
    {
        if (_namespacesActive) return;
        _namespacesActive = true;
        _scopeFrames ??= new List<ScopeFrame>();
        _scopeEntries ??= new List<(string Prefix, string Uri)>();
        if (_settings is not null)
        {
            _namespaceHistory ??= new List<(string Prefix, string Uri)>();
            _namespaceScopeStarts ??= new List<int>();
        }
        for (int i = 0; i < existingDepth; i++)
        {
            _scopeFrames.Add(new ScopeFrame { Start = _scopeEntries.Count });
            _scopeEntries.Add((string.Empty, string.Empty));
            if (_settings is not null)
            {
                _namespaceScopeStarts!.Add(_namespaceHistory!.Count);
                _namespaceHistory.Add((string.Empty, string.Empty));
            }
        }
    }

    private bool TryGetScopeBinding(int frameIndex, string prefix, out string? uri)
    {
        var frame = _scopeFrames![frameIndex];
        if (frame.WideMap is not null)
            return frame.WideMap.TryGetValue(prefix, out uri);
        int end = frameIndex + 1 < _scopeFrames.Count ? _scopeFrames[frameIndex + 1].Start : _scopeEntries!.Count;
        var entries = _scopeEntries!;
        for (int j = frame.Start; j < end; j++)
        {
            if (string.Equals(entries[j].Prefix, prefix, StringComparison.Ordinal))
            {
                uri = entries[j].Uri;
                return true;
            }
        }
        uri = null;
        return false;
    }

    private void AddCurrentScopeBinding(string prefix, string uri)
    {
        int lastIdx = _scopeFrames!.Count - 1;
        var frame = _scopeFrames[lastIdx];
        var entries = _scopeEntries!;
        entries.Add((prefix, uri));
        if (frame.WideMap is not null)
        {
            frame.WideMap.Add(prefix, uri);
        }
        else if (entries.Count - frame.Start > WideScopeThreshold)
        {
            var map = new Dictionary<string, string>(entries.Count - frame.Start, StringComparer.Ordinal);
            for (int j = frame.Start; j < entries.Count; j++)
                map[entries[j].Prefix] = entries[j].Uri;
            frame.WideMap = map;
            _scopeFrames[lastIdx] = frame;
        }
    }

    private void SetCurrentScopeBinding(string prefix, string uri)
    {
        int lastIdx = _scopeFrames!.Count - 1;
        var frame = _scopeFrames[lastIdx];
        var entries = _scopeEntries!;
        if (frame.WideMap is not null)
        {
            if (frame.WideMap.ContainsKey(prefix))
            {
                frame.WideMap[prefix] = uri;
                for (int j = frame.Start; j < entries.Count; j++)
                {
                    if (string.Equals(entries[j].Prefix, prefix, StringComparison.Ordinal))
                    {
                        entries[j] = (prefix, uri);
                        return;
                    }
                }
                return;
            }
            frame.WideMap.Add(prefix, uri);
            entries.Add((prefix, uri));
            return;
        }
        for (int j = frame.Start; j < entries.Count; j++)
        {
            if (string.Equals(entries[j].Prefix, prefix, StringComparison.Ordinal))
            {
                entries[j] = (prefix, uri);
                return;
            }
        }
        AddCurrentScopeBinding(prefix, uri);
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
        int currentIdx = _scopeFrames!.Count - 1;
        if (_asyncStage) ChargeUriWork(checked(prefix.Length + 1));
        if (TryGetScopeBinding(currentIdx, prefix, out string? used))
        {
            if (!SameUri(used!, uri)) throw new ArgumentException("Conflicting prefix use on one start tag.", nameof(prefix));
            return;
        }
        string? inherited = string.Equals(prefix, "xml", StringComparison.Ordinal) ? XmlNamespace : prefix.Length == 0 ? string.Empty : null;
        for (int i = currentIdx - 1; i >= 0; i--)
        {
            if (_asyncStage) ChargeUriWork(checked(prefix.Length + 1));
            if (TryGetScopeBinding(i, prefix, out string? binding)) { inherited = binding; break; }
        }
        AddCurrentScopeBinding(prefix, uri); // Record inherited uses too: they cannot be rebound on this tag.
        if (_settings is not null) _namespaceHistory!.Add((prefix, uri));
        if (inherited is not null && SameUri(inherited, uri)) return;
        long declarationNameLength = prefix.Length == 0 ? 5L : 6L + prefix.Length;
        if (_asyncStage && declarationNameLength > _maxNameLength)
            throw new ArgumentException("Namespace declaration name exceeds the name quota.", nameof(prefix));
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
        bool defaultName = string.IsNullOrEmpty(prefix) && string.Equals(localName, "xmlns", StringComparison.Ordinal);
        bool named = string.Equals(prefix, "xmlns", StringComparison.Ordinal);
        if (!defaultName && !named && !string.Equals(ns, XmlnsNamespace, StringComparison.Ordinal)) return false;
        if ((!defaultName && !named) || (!string.IsNullOrEmpty(ns) && !string.Equals(ns, XmlnsNamespace, StringComparison.Ordinal)))
            throw new ArgumentException("Invalid namespace declaration name or namespace URI.", nameof(ns));
        NcName(localName);
        if (QNameLength(prefix, localName) > _maxNameLength)
            throw new ArgumentException("QName exceeds the name quota.", nameof(localName));
        _declarationPrefix = defaultName ? string.Empty : localName;
        return true;
    }

    private void EndDeclaration(string uri)
    {
        string prefix = _declarationPrefix!;
        CheckUri(uri);
        ChargeUriWork(uri.Length);
        if (string.Equals(prefix, "xmlns", StringComparison.Ordinal) || string.Equals(uri, XmlnsNamespace, StringComparison.Ordinal) ||
            (string.Equals(prefix, "xml", StringComparison.Ordinal) ? !string.Equals(uri, XmlNamespace, StringComparison.Ordinal) : string.Equals(uri, XmlNamespace, StringComparison.Ordinal)) ||
            (prefix.Length != 0 && uri.Length == 0))
        {
#pragma warning disable MA0015 // Reached via zero-parameter WriteEndAttribute(); preserve ParamName == null.
            throw new ArgumentException("Illegal reserved namespace binding.");
#pragma warning restore MA0015
        }
        MaterializeNamespaces(_depth);
        int currentIdx = _scopeFrames!.Count - 1;
        if (_asyncStage) ChargeUriWork(checked(prefix.Length + 1));
        bool exists = TryGetScopeBinding(currentIdx, prefix, out string? used);
        if (exists && !SameUri(used!, uri))
        {
#pragma warning disable MA0015 // Reached via zero-parameter WriteEndAttribute(); preserve ParamName == null.
            throw new ArgumentException("Conflicting prefix use on one start tag.");
#pragma warning restore MA0015
        }
        // An automatic declaration is already pending in Core. An inherited use is not:
        // explicit redundant declarations must still be preserved on this tag.
        if (_generatedDeclarations is null || !_generatedDeclarations.Contains(prefix)) _writer.Attribute(_attribute!, uri);
        else if (_settings is not null) _writer.MakeNamespaceDeclarationExplicit(_attribute!);
        if (_settings is not null && !exists) _namespaceHistory!.Add((prefix, uri));
        SetCurrentScopeBinding(prefix, uri);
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
            return string.Equals(prefix, "xml", StringComparison.Ordinal) ? XmlNamespace : string.Equals(prefix, "xmlns", StringComparison.Ordinal) ? XmlnsNamespace : null;
        }
        for (int i = _scopeFrames!.Count - 1; i >= 0; i--)
        {
            ChargeUriWork(1);
            ChargeUriWork(prefix.Length);
            if (TryGetScopeBinding(i, prefix, out string? uri)) return uri;
        }
        return string.Equals(prefix, "xml", StringComparison.Ordinal) ? XmlNamespace : string.Equals(prefix, "xmlns", StringComparison.Ordinal) ? XmlnsNamespace : prefix.Length == 0 ? string.Empty : null;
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
        if (string.Equals(uri, XmlNamespace, StringComparison.Ordinal)) return "xml";
        MaterializeNamespaces(_depth);
        var active = new HashSet<string>(StringComparer.Ordinal) { "xml" };
        // Charge every scope/mapping visit, even identical-reference URI matches and
        // shadowed bindings. The shared document work bound also limits failed probes.
        for (int i = _scopeFrames!.Count - 1; i >= 0; i--)
        {
            ChargeUriWork(1);
            int start = _scopeFrames[i].Start;
            int end = i + 1 < _scopeFrames.Count ? _scopeFrames[i + 1].Start : _scopeEntries!.Count;
            for (int j = start; j < end; j++)
            {
                var binding = _scopeEntries![j];
                ChargeUriWork(binding.Prefix.Length);
                ChargeUriWork(1);
                if (active.Add(binding.Prefix) && binding.Prefix.Length != 0 && SameUri(binding.Uri, uri))
                    return binding.Prefix;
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
                prefix = ns is null || (string.Equals(localName, "xmlns", StringComparison.Ordinal) && string.Equals(ns, XmlnsNamespace, StringComparison.Ordinal))
                    ? string.Empty : LookupPrefixCore(ns, chargeVisits: true) ?? string.Empty;
            if (ns is null)
                ns = prefix.Length == 0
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
#pragma warning disable MA0015 // EndAttributeCore has no parameters; validates accumulated xml:space attribute text.
                throw new ArgumentException("xml:space must be 'default' or 'preserve'.");
#pragma warning restore MA0015
            }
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
    internal void WriteStringSegment(string text, int index, int count) => Run((text, index, count), static (writer, args) => writer.TextSpan(args.text.AsSpan(args.index, args.count)));
    public override void WriteChars(char[] buffer, int index, int count) => Run((buffer, index, count), static (writer, args) => writer.WriteCharsCore(args.buffer, args.index, args.count));

    private void WriteCharsCore(char[] buffer, int index, int count)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, buffer.Length - index);
        if (count > _maxDocumentBytes || (_attribute is not null && count > _maxStagedCharacters - _stagedCharacters))
            throw new InvalidOperationException("Character buffer exceeds the document or staging quota.");
        TextSpan(buffer.AsSpan(index, count));
    }

    public override void WriteWhitespace(string? ws) => Run(ws, static (writer, value) => writer.WriteWhitespaceCore(value));

    private void WriteWhitespaceCore(string? ws)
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
    }

    private void AfterLexical()
    {
        _startOpen = false;
        // A balanced private root leaves Content; epilog events must not return to Prolog.
        if (_settings is not null && _state == CoreXmlWriteState.Content) return;
        _state = _depth == 0 ? CoreXmlWriteState.Prolog : CoreXmlWriteState.Content;
    }

    private void Lexical<TState>(TState state, Action<CoreUtf8XmlWriter, TState> action) =>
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
            throw new ArgumentException("Cannot write XML declaration. WriteStartDocument method has already written it.", nameof(text));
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
        static bool TryReadField(ref ReadOnlySpan<char> s, string fieldName, out ReadOnlySpan<char> value, out string? error)
        {
            value = default;
            if (!s.StartsWith(fieldName.AsSpan(), StringComparison.Ordinal))
            {
                error = "Invalid XML declaration field.";
                return false;
            }
            s = SkipSpace(s[fieldName.Length..]);
            if (s.IsEmpty || s[0] != '=')
            {
                error = "Expected '=' in XML declaration.";
                return false;
            }
            s = SkipSpace(s[1..]);
            if (s.IsEmpty || (s[0] != '\'' && s[0] != '"'))
            {
                error = "Expected quoted value in XML declaration.";
                return false;
            }
            char quote = s[0];
            s = s[1..];
            int close = s.IndexOf(quote);
            if (close < 0)
            {
                error = "Unterminated XML declaration value.";
                return false;
            }
            value = s[..close];
            s = s[(close + 1)..];
            error = null;
            return true;
        }
        span = SkipSpace(span);
        if (!TryReadField(ref span, "version", out ReadOnlySpan<char> version, out string? fieldError))
            throw new ArgumentException(fieldError, nameof(text));
        if (_fourthEdition ? !(version is "1.0") :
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
                if (!TryReadField(ref span, "encoding", out ReadOnlySpan<char> encoding, out fieldError))
                    throw new ArgumentException(fieldError, nameof(text));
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
                if (!TryReadField(ref span, "standalone", out ReadOnlySpan<char> sd, out fieldError))
                    throw new ArgumentException(fieldError, nameof(text));
                if (sd is "yes") standalone = true;
                else if (sd is "no") standalone = false;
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
                return string.Equals(ns, XmlNamespace, StringComparison.Ordinal) ? "xml" : string.Equals(ns, XmlnsNamespace, StringComparison.Ordinal) ? "xmlns" : null;
            }
            if (string.Equals(ns, XmlNamespace, StringComparison.Ordinal)) return "xml";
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
            // Track empty prefix and first non-empty prefix inline; allocate HashSet only on a 2nd distinct non-empty prefix.
            bool sawEmptyPrefix = false;
            string? firstNonEmptyPrefix = null;
            HashSet<string>? shadowed = null;
            for (int i = _namespaceHistory!.Count - 1; i >= 0; i--)
            {
                var binding = _namespaceHistory[i];
                if (chargeVisits) { ChargeUriWork(binding.Prefix.Length); ChargeUriWork(1); }
                bool visible;
                if (binding.Prefix.Length == 0)
                {
                    visible = !sawEmptyPrefix;
                    sawEmptyPrefix = true;
                }
                else if (shadowed is not null)
                {
                    visible = shadowed.Add(binding.Prefix);
                }
                else if (firstNonEmptyPrefix is null)
                {
                    visible = true;
                    firstNonEmptyPrefix = binding.Prefix;
                }
                else if (string.Equals(firstNonEmptyPrefix, binding.Prefix, StringComparison.Ordinal))
                {
                    visible = false;
                }
                else
                {
                    shadowed = new HashSet<string>(StringComparer.Ordinal) { firstNonEmptyPrefix, binding.Prefix };
                    visible = true;
                }
                // Native stops at the newest URI match, even if that alias is shadowed.
                if (SameUri(binding.Uri, ns)) return visible ? binding.Prefix : null;
            }
            if (string.Equals(ns, XmlNamespace, StringComparison.Ordinal))
                return (shadowed is not null ? shadowed.Contains("xml") : string.Equals(firstNonEmptyPrefix, "xml", StringComparison.Ordinal)) ? null : "xml";
            if (string.Equals(ns, XmlnsNamespace, StringComparison.Ordinal))
                return (shadowed is not null ? shadowed.Contains("xmlns") : string.Equals(firstNonEmptyPrefix, "xmlns", StringComparison.Ordinal)) ? null : "xmlns";
            return ns.Length == 0 && !sawEmptyPrefix ? string.Empty : null;
        }
        if (string.Equals(ns, XmlNamespace, StringComparison.Ordinal)) return "xml";
        var seen = new HashSet<string>(StringComparer.Ordinal) { "xml" };
        // Only QName emission charges visits; preserve the existing LookupPrefix work policy.
        for (int i = _scopeFrames!.Count - 1; i >= 0; i--)
        {
            if (chargeVisits) ChargeUriWork(1);
            int start = _scopeFrames[i].Start;
            int end = i + 1 < _scopeFrames.Count ? _scopeFrames[i + 1].Start : _scopeEntries!.Count;
            for (int j = start; j < end; j++)
            {
                var binding = _scopeEntries![j];
                if (chargeVisits) { ChargeUriWork(binding.Prefix.Length); ChargeUriWork(1); }
                if (seen.Add(binding.Prefix) && SameUri(binding.Uri, ns)) return binding.Prefix;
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
    public override void WriteEntityRef(string name) => Run(name, static (writer, entityName) => writer.WriteEntityRefCore(entityName));

    private void WriteEntityRefCore(string name)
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
                2 when string.Equals(name, "lt", StringComparison.Ordinal) => "<",
                2 when string.Equals(name, "gt", StringComparison.Ordinal) => ">",
                3 when string.Equals(name, "amp", StringComparison.Ordinal) => "&",
                4 when string.Equals(name, "apos", StringComparison.Ordinal) => "'",
                4 when string.Equals(name, "quot", StringComparison.Ordinal) => "\"",
                _ => throw new ArgumentException("An XML predefined bare entity name is required.", nameof(name))
            };
            Text(value); // Logical attribute value, escaped normally on attribute completion.
            return;
        }
        // Core validates the exact predefined bare name before committing a pending tag.
        _writer.PredefinedEntityReference(name);
        _startOpen = false;
        _state = CoreXmlWriteState.Content;
    }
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
    public override void WriteSurrogateCharEntity(char lowChar, char highChar) => Run((lowChar, highChar), static (writer, args) => writer.WriteSurrogateCharEntityCore(args.lowChar, args.highChar));

    private void WriteSurrogateCharEntityCore(char lowChar, char highChar)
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
    }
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
    public override void WriteRaw(char[] buffer, int index, int count) => Run((buffer, index, count), static (writer, args) => writer.WriteRawCore(args.buffer, args.index, args.count));

    private void WriteRawCore(char[] buffer, int index, int count)
    {
        if (_literalLayout)
        {
            NoAttribute();
            ArgumentNullException.ThrowIfNull(buffer);
            ArgumentOutOfRangeException.ThrowIfNegative(index);
            ArgumentOutOfRangeException.ThrowIfNegative(count);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(index, buffer.Length - count);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(count, RawXmlFragmentValidator.MaxContentLength);
            WriteRawContentCore(new string(buffer.AsSpan(index, count)));
            return;
        }
        RequireScalarTextContext();
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(index, buffer.Length - count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, MaxScalarTokenLength);
        WriteScalarToken(new string(buffer, index, count));
    }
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

    public override void WriteBase64(byte[] buffer, int index, int count) => Run((buffer, index, count), static (writer, args) => writer.WriteBase64Core(args.buffer, args.index, args.count), allowBase64: true);

    private void WriteBase64Core(byte[] buffer, int index, int count)
    {
        if (!_base64Content)
            throw new NotSupportedException("Base64 content is not enabled.");
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, buffer.Length - index);
        if (_settings is null || _declarationPrefix is not null)
            NoAttribute();
        if (_depth == 0)
            throw new InvalidOperationException("Base64 content requires an active element.");

        int idx = index;
        int cnt = count;
        // Empty content commits the tag; ordinary attribute slices retain Attribute state.
        Text(string.Empty);
        _base64Active = true;
        if (_base64CarryCount != 0)
        {
            var carry = _base64Carry!;
            while (_base64CarryCount < 3 && cnt != 0)
            {
                carry[_base64CarryCount++] = buffer[idx++];
                cnt--;
            }
            if (_base64CarryCount == 3)
            {
                WriteBase64Value(carry);
                _base64CarryCount = 0;
            }
        }
        // Fixed multiples of three produce no intermediate padding or input-sized copies.
        int aligned = cnt - cnt % 3;
        if (aligned != 0)
        {
            WriteBase64Value(buffer.AsSpan(idx, aligned));
            idx += aligned;
            cnt -= aligned;
        }
        if (cnt > 0)
        {
            var carry = _base64Carry ??= new byte[3];
            while (cnt-- > 0) carry[_base64CarryCount++] = buffer[idx++];
        }
    }

    public override void WriteBinHex(byte[] buffer, int index, int count) => Run((buffer, index, count), static (writer, args) => writer.WriteBinHexCore(args.buffer, args.index, args.count));

    private void WriteBinHexCore(byte[] buffer, int index, int count)
    {
        if (!_binHexContent)
            throw new NotSupportedException("BinHex content is not enabled.");
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, buffer.Length - index);
        if (_settings is null || _declarationPrefix is not null)
            NoAttribute();
        if (_depth == 0)
            throw new InvalidOperationException("BinHex content requires an active element.");

        int idx = index;
        int cnt = count;
        if (_settings is not null && _attribute is not null)
        {
            if (_asyncStage) CheckStaging(2L * cnt);
            // Bounded temporary strings feed the existing shared attribute staging budget.
            while (cnt != 0)
            {
                int length = Math.Min(cnt, 512);
                Text(Convert.ToHexString(buffer.AsSpan(idx, length)));
                idx += length;
                cnt -= length;
            }
            return; // Empty attribute input leaves its value and state unchanged.
        }
        if (_settings is not null && cnt == 0)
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
        if (cnt != 0) _writer.BinHex(buffer.AsSpan(idx, cnt));
    }
    private void RequireNameContentContext(string kind)
    {
        // Only private factories admit ordinary attribute text, never declaration values.
        if (_settings is null || _declarationPrefix is not null)
            NoAttribute();
        if (_depth == 0)
            throw new InvalidOperationException(kind + " content requires an active element.");
    }

    public override void WriteName(string name) => Run(name, static (writer, value) => writer.WriteNameCore(value));

    private void WriteNameCore(string name)
    {
        if (!_nameContent)
            throw new NotSupportedException("Name content is not enabled.");
        RequireNameContentContext("Name");
        ArgumentNullException.ThrowIfNull(name);
        if (name.Length == 0 || name.Length > _maxNameLength)
            throw new ArgumentException("A bounded lexical QName is required.", nameof(name));
        int colon = name.IndexOf(':', StringComparison.Ordinal);
        if (colon < 0) NcName(name);
        else
        {
            NcName(name.AsSpan(0, colon));
            NcName(name.AsSpan(colon + 1)); // Also rejects any additional colon.
        }
        Text(name); // Validate the complete lexical QName before committing any output.
    }

    public override void WriteNmToken(string nmToken) => Run(nmToken, static (writer, value) => writer.WriteNmTokenCore(value));

    private void WriteNmTokenCore(string nmToken)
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
    }

    public override void WriteQualifiedName(string localName, string? ns) => Run((localName, ns), static (writer, args) => writer.WriteQualifiedNameCore(args.localName, args.ns));

    private void WriteQualifiedNameCore(string localName, string? ns)
    {
        if (!_qualifiedNameContent)
            throw new NotSupportedException("Qualified-name content is not enabled.");
        RequireNameContentContext("Qualified-name");
        NcName(localName);
        string uri = ns ?? string.Empty;
        CheckUri(uri);
        if (string.Equals(uri, XmlnsNamespace, StringComparison.Ordinal))
            throw new ArgumentException("The namespace-declaration URI cannot qualify content.", nameof(ns));
        string? prefix =
            // Native no-namespace calls emit the local name, even under a nonempty default.
            _settings is not null && uri.Length == 0 ? string.Empty :
            LookupPrefixCore(uri, chargeVisits: true);
        int declarationCharacters = 0;
        if (prefix is null && _settings is not null && _attribute is not null && uri.Length != 0)
        {
            prefix = GenerateNativePrefix();
            if (QNameLength("xmlns", prefix) > _maxNameLength)
                throw new ArgumentException("Namespace declaration name exceeds the name quota.", nameof(ns));
            declarationCharacters = checked(uri.Length + (_asyncStage ? 6 + prefix.Length : 0));
        }
        if (prefix is null)
            throw new ArgumentException("No visible namespace binding qualifies the value.", nameof(ns));
        if (prefix.Length != 0) NcName(prefix);
        long length = QNameLength(prefix, localName);
        if (length > _maxNameLength || length > _maxDocumentBytes)
            throw new ArgumentException("Qualified-name content exceeds the name or document quota.", nameof(localName));
        // Check the complete value and any synthesized URI before mutating pending scope.
        if (_attribute is not null && length + declarationCharacters > _maxStagedCharacters - _stagedCharacters)
            throw new InvalidOperationException("Attribute staging quota exceeded.");
        // Attribute content does not commit the tag: retain its binding against later rebinding.
        if (_attribute is not null && uri.Length != 0) Bind(prefix, uri);
        Text(QName(prefix, localName));
    }
}
