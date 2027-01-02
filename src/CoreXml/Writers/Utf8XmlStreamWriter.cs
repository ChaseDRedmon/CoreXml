using System.Buffers;
using System.Security.Cryptography;
using CoreXml.Internal;

namespace CoreXml;

/// <summary>
/// Bounded operation-at-a-time UTF-8 output to a borrowed stream. This is not an
/// arbitrary-size token writer: each operation's emitted bytes must fit the staging budget.
/// Namespace mode also caps the retained pending start tag (escaped UTF-8 and markup)
/// at that budget. A pending tag plus the next operation can exceed the stage even when
/// each fits separately. Failed staging sends no bytes from that operation, but earlier
/// output is not rolled back. Split large ordinary text only at Unicode scalar boundaries.
/// No unchecked raw writes, implicit flush, close or disposal. Complete validates only;
/// FlushAsync is explicit and remains available after successful completion.
/// Overlaps and stream callback reentry reject without poisoning the active operation.
/// Other failures, including observed cancellation, are terminal. Transport is always
/// awaited to settlement, even if it ignores cancellation; a transport fault wins over
/// cancellation observed after that await. No stream capability probes are performed.
/// Call <see cref="Reset()"/> to reuse with the same or a different destination/options, and
/// <see cref="Dispose"/> / <see cref="DisposeAsync"/> to return pooled staging memory while leaving the borrowed stream open.
/// </summary>
public sealed class Utf8XmlStreamWriter : IDisposable, IAsyncDisposable
{
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "Caller owns the destination Stream lifetime; Utf8XmlStreamWriter explicitly leaves the stream open.")]
    private Stream _destination;
    private readonly Stage _stage;
    private readonly Utf8XmlWriter _writer;
    private int _busy;
    private long _completedWriteBytes;
    private bool _faulted;
    private bool _completed;
    private bool _disposed;

    /// <summary>Creates an async streaming UTF-8 XML writer over <paramref name="destination"/>.</summary>
    /// <param name="destination">Writable output stream receiving UTF-8 XML bytes.</param>
    /// <param name="maxDepth">Maximum element nesting depth.</param>
    /// <param name="maxNameLength">Maximum name length in UTF-16 code units.</param>
    /// <param name="maxAttributes">Maximum attributes per element.</param>
    /// <param name="maxDocumentBytes">Maximum emitted UTF-8 bytes, including markup and escaping.</param>
    /// <param name="stagingBudget">Per-operation byte budget, from 1 through 1 MiB.</param>
    /// <param name="namespaceMode">Enables XML namespace validation and prefix tracking.</param>
    /// <param name="lexicalMode">Enables lexical constructs such as comments, PIs, and CDATA.</param>
    public Utf8XmlStreamWriter(Stream destination, int maxDepth, int maxNameLength,
        int maxAttributes, long maxDocumentBytes, int stagingBudget,
        bool namespaceMode = false, bool lexicalMode = false)
        : this(destination, maxDepth, maxNameLength, maxAttributes, maxDocumentBytes,
            stagingBudget, namespaceMode, lexicalMode, spaceBeforeEmptyClose: false)
    {
    }

    /// <summary>Creates an async streaming UTF-8 XML writer over <paramref name="destination"/> using the specified <paramref name="options"/>.</summary>
    public Utf8XmlStreamWriter(Stream destination, XmlWriterOptions options = default, int stagingBudget = 65536)
        : this(destination, options.MaxDepth, options.MaxNameLength, options.MaxAttributes, options.MaxDocumentBytes,
            stagingBudget, options.NamespaceMode, options.LexicalMode, spaceBeforeEmptyClose: false,
            fourthEdition: options.IsFourthEdition, xml11: options.IsXml11,
            maxNamespaceDeclarations: options.MaxNamespaceDeclarations, fragmentMode: options.FragmentMode)
    {
    }

    /// <summary>Selects an immutable XML 1.0 name and declaration repertoire.</summary>
    public Utf8XmlStreamWriter(Stream destination, Xml10Edition edition, int maxDepth, int maxNameLength,
        int maxAttributes, long maxDocumentBytes, int stagingBudget,
        bool namespaceMode = false, bool lexicalMode = false)
        : this(destination, maxDepth, maxNameLength, maxAttributes, maxDocumentBytes,
            stagingBudget, namespaceMode, lexicalMode, spaceBeforeEmptyClose: false,
            fourthEdition: XmlEditionPolicy.IsFourth(edition))
    {
    }

    internal Utf8XmlStreamWriter(Stream destination, int maxDepth, int maxNameLength,
        int maxAttributes, long maxDocumentBytes, int stagingBudget,
        bool namespaceMode, bool lexicalMode, bool spaceBeforeEmptyClose, bool fourthEdition = false, bool xml11 = false,
        int maxNamespaceDeclarations = 0, bool fragmentMode = false)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (stagingBudget is < 1 or > 1024 * 1024)
            ThrowHelper.ThrowArgumentOutOfRangeException(nameof(stagingBudget));
        _destination = destination;
        _stage = new Stage(stagingBudget);
        _writer = new Utf8XmlWriter(_stage, maxDepth, maxNameLength, maxAttributes,
            maxDocumentBytes, namespaceMode, lexicalMode, stagingBudget, spaceBeforeEmptyClose,
            fourthEdition: fourthEdition, xml11: xml11, maxNamespaceDeclarations: maxNamespaceDeclarations,
            fragmentMode: fragmentMode);
    }

    // Counts bytes staged by the model, not acknowledged transport bytes. After a fault
    // the stream may have accepted an unknown prefix; this is not a delivery receipt.
    public long BytesWritten => _writer.BytesWritten;

    /// <summary>Bytes submitted in destination writes observed to complete successfully.
    /// Excludes pending writes and unknown prefixes of failed writes. Includes a successful
    /// write even if the enclosing operation then reports cancellation. Not a durability receipt.</summary>
    public long CompletedWriteBytes => Volatile.Read(ref _completedWriteBytes);

    /// <summary>
    /// Registers an inherited in-scope XML namespace binding on a namespace-enabled writer before any content is written,
    /// so child elements and attributes can reference <paramref name="prefix"/> without emitting redundant <c>xmlns</c> declarations.
    /// </summary>
    public void AddInheritedNamespace(string prefix, string namespaceUri)
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            ThrowHelper.ThrowInvalidOperationException("An operation is already in progress.");
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_faulted || _completed)
                ThrowHelper.ThrowInvalidOperationException(_faulted ? "The writer is faulted." : "The writer is completed.");
            try
            {
                _writer.AddInheritedNamespace(prefix, namespaceUri);
            }
            catch
            {
                _faulted = true;
                _stage.Dispose();
                throw;
            }
        }
        finally { Volatile.Write(ref _busy, 0); }
    }

    /// <summary>UTF-8 span overload of <see cref="AddInheritedNamespace(string, string)"/>.</summary>
    public void AddInheritedNamespaceUtf8(ReadOnlySpan<byte> prefixUtf8, ReadOnlySpan<byte> namespaceUriUtf8)
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            ThrowHelper.ThrowInvalidOperationException("An operation is already in progress.");
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_faulted || _completed)
                ThrowHelper.ThrowInvalidOperationException(_faulted ? "The writer is faulted." : "The writer is completed.");
            try
            {
                _writer.AddInheritedNamespaceUtf8(prefixUtf8, namespaceUriUtf8);
            }
            catch
            {
                _faulted = true;
                _stage.Dispose();
                throw;
            }
        }
        finally { Volatile.Write(ref _busy, 0); }
    }

    /// <summary>Resets internal writer state for reuse with the current borrowed stream and options.</summary>
    /// <remarks>The stream is borrowed and never flushed, closed, or disposed by <see cref="Reset()"/>. Rejects calls while an async operation is in progress.</remarks>
    public void Reset()
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            ThrowHelper.ThrowInvalidOperationException("An operation is already in progress.");
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _stage.Reset();
            _writer.Reset();
            Volatile.Write(ref _completedWriteBytes, 0);
            _faulted = false;
            _completed = false;
        }
        finally { Volatile.Write(ref _busy, 0); }
    }

    /// <summary>Resets internal writer state for reuse with a new borrowed <paramref name="destination"/> stream while keeping the current options.</summary>
    public void Reset(Stream destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            ThrowHelper.ThrowInvalidOperationException("An operation is already in progress.");
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _destination = destination;
            _stage.Reset();
            _writer.Reset(_stage);
            Volatile.Write(ref _completedWriteBytes, 0);
            _faulted = false;
            _completed = false;
        }
        finally { Volatile.Write(ref _busy, 0); }
    }

    /// <summary>Resets internal writer state for reuse with a new borrowed <paramref name="destination"/> stream and new <paramref name="options"/>.</summary>
    public void Reset(Stream destination, XmlWriterOptions options)
    {
        ArgumentNullException.ThrowIfNull(destination);
        _ = options.IsFourthEdition;
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            ThrowHelper.ThrowInvalidOperationException("An operation is already in progress.");
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _writer.Reset(_stage, options with { BufferedOutput = false }, _stage.Capacity);
            _destination = destination;
            _stage.Reset();
            Volatile.Write(ref _completedWriteBytes, 0);
            _faulted = false;
            _completed = false;
        }
        finally { Volatile.Write(ref _busy, 0); }
    }

    /// <summary>Returns pooled staging memory and detaches from the borrowed stream without flushing or disposing the stream.</summary>
    public void Dispose()
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            ThrowHelper.ThrowInvalidOperationException("An operation is already in progress.");
        try
        {
            if (_disposed) return;
            _disposed = true;
            _destination = null!;
            try
            {
                _stage.Dispose();
            }
            finally
            {
                _writer.Dispose();
            }
        }
        finally { Volatile.Write(ref _busy, 0); }
    }

    /// <summary>Returns pooled staging memory and detaches from the borrowed stream without flushing or disposing the stream.</summary>
    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public ValueTask StartElementAsync(string name, CancellationToken cancellationToken = default)
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            return ValueTask.FromException(new InvalidOperationException("An operation is already in progress."));
        if (_disposed || _faulted || _completed) return FailClosed();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            _stage.Reset();
            _writer.StartElement(name);
            return CommitStagedAsync(completing: false, cancellationToken);
        }
        catch (Exception ex) { return FailFault(ex); }
    }

    public ValueTask StartElementAsync(XmlEncodedText name, CancellationToken cancellationToken = default)
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            return ValueTask.FromException(new InvalidOperationException("An operation is already in progress."));
        if (_disposed || _faulted || _completed) return FailClosed();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            _stage.Reset();
            _writer.StartElement(name);
            return CommitStagedAsync(completing: false, cancellationToken);
        }
        catch (Exception ex) { return FailFault(ex); }
    }

    public ValueTask AttributeAsync(string name, string value, CancellationToken cancellationToken = default)
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            return ValueTask.FromException(new InvalidOperationException("An operation is already in progress."));
        if (_disposed || _faulted || _completed) return FailClosed();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            _stage.Reset();
            _writer.Attribute(name, value);
            return CommitStagedAsync(completing: false, cancellationToken);
        }
        catch (Exception ex) { return FailFault(ex); }
    }

    public ValueTask AttributeAsync(XmlEncodedText name, string value, CancellationToken cancellationToken = default)
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            return ValueTask.FromException(new InvalidOperationException("An operation is already in progress."));
        if (_disposed || _faulted || _completed) return FailClosed();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            _stage.Reset();
            _writer.Attribute(name, value);
            return CommitStagedAsync(completing: false, cancellationToken);
        }
        catch (Exception ex) { return FailFault(ex); }
    }

    public ValueTask AttributeAsync(XmlEncodedText name, XmlEncodedText value, CancellationToken cancellationToken = default)
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            return ValueTask.FromException(new InvalidOperationException("An operation is already in progress."));
        if (_disposed || _faulted || _completed) return FailClosed();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            _stage.Reset();
            _writer.Attribute(name, value);
            return CommitStagedAsync(completing: false, cancellationToken);
        }
        catch (Exception ex) { return FailFault(ex); }
    }

    public ValueTask TextAsync(string value, CancellationToken cancellationToken = default)
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            return ValueTask.FromException(new InvalidOperationException("An operation is already in progress."));
        if (_disposed || _faulted || _completed) return FailClosed();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            _stage.Reset();
            _writer.Text(value);
            return CommitStagedAsync(completing: false, cancellationToken);
        }
        catch (Exception ex) { return FailFault(ex); }
    }

    public ValueTask TextAsync(XmlEncodedText value, CancellationToken cancellationToken = default)
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            return ValueTask.FromException(new InvalidOperationException("An operation is already in progress."));
        if (_disposed || _faulted || _completed) return FailClosed();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            _stage.Reset();
            _writer.Text(value);
            return CommitStagedAsync(completing: false, cancellationToken);
        }
        catch (Exception ex) { return FailFault(ex); }
    }

    private ValueTask FailClosed()
    {
        bool disposed = _disposed;
        bool faulted = _faulted;
        Volatile.Write(ref _busy, 0);
        if (disposed)
            return ValueTask.FromException(new ObjectDisposedException(nameof(Utf8XmlStreamWriter)));
        return ValueTask.FromException(new InvalidOperationException(faulted ? "The writer is faulted." : "The writer is completed."));
    }

    private ValueTask FailFault(Exception ex)
    {
        _faulted = true;
        _stage.Dispose();
        Volatile.Write(ref _busy, 0);
        return ex is OperationCanceledException oce && oce.CancellationToken.IsCancellationRequested
            ? ValueTask.FromCanceled(oce.CancellationToken)
            : ValueTask.FromException(ex);
    }

    private ValueTask CommitStagedAsync(bool completing, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_stage.Count != 0)
        {
            ValueTask writeTask = _destination.WriteAsync(_stage.WrittenMemory, cancellationToken);
            if (!writeTask.IsCompletedSuccessfully)
                return AwaitWriteAsync(writeTask, completing, cancellationToken);
            writeTask.GetAwaiter().GetResult();
            Volatile.Write(ref _completedWriteBytes, _writer.BytesWritten);
            cancellationToken.ThrowIfCancellationRequested();
        }
        if (completing)
        {
            _completed = true;
            _stage.Dispose();
        }
        Volatile.Write(ref _busy, 0);
        return ValueTask.CompletedTask;
    }
    /// <summary>Writes a selected UTF-16 range as one bounded staged text operation.</summary>
    public ValueTask TextAsync(string value, int index, int count, CancellationToken cancellationToken = default) =>
        ExecuteAsync(Operation.TextRange, value, null, false, null, cancellationToken, index: index, count: count);
    public ValueTask CharacterReferenceAsync(int scalar, CancellationToken cancellationToken = default) =>
        ExecuteAsync(Operation.CharacterReference, null, null, false, null, cancellationToken, scalar);
    public ValueTask PredefinedEntityReferenceAsync(string name, CancellationToken cancellationToken = default) =>
        ExecuteAsync(Operation.PredefinedEntityReference, name, null, false, null, cancellationToken);
    /// <summary>Writes literal XML S whitespace outside the root as one staged operation; requires lexical mode.</summary>
    public ValueTask DocumentWhitespaceAsync(string value, CancellationToken cancellationToken = default) =>
        ExecuteAsync(Operation.DocumentWhitespace, value, null, false, null, cancellationToken);
    // Serializer-owned literal XML S only; the model validates content and state.
    internal ValueTask LiteralElementWhitespaceAsync(string value, CancellationToken cancellationToken) =>
        ExecuteAsync(Operation.LiteralElementWhitespace, value, null, false, null, cancellationToken);
    public ValueTask CommentAsync(string value, CancellationToken cancellationToken = default) =>
        ExecuteAsync(Operation.Comment, value, null, false, null, cancellationToken);
    public ValueTask ProcessingInstructionAsync(string target, string value, CancellationToken cancellationToken = default) =>
        ExecuteAsync(Operation.PI, target, value, false, null, cancellationToken);
    public ValueTask CDataAsync(string value, CancellationToken cancellationToken = default) =>
        ExecuteAsync(Operation.CData, value, null, false, null, cancellationToken);
    /// <summary>Writes adjacent CDATA sections as one bounded staged operation; requires lexical mode.</summary>
    public ValueTask CDataSectionsAsync(string value, CancellationToken cancellationToken = default) =>
        ExecuteAsync(Operation.CDataSections, value, null, false, null, cancellationToken);
    /// <summary>Writes an initial physical UTF-8 BOM as one bounded staged operation; requires lexical mode.</summary>
    public ValueTask Utf8PreambleAsync(CancellationToken cancellationToken = default) =>
        ExecuteAsync(Operation.Preamble, null, null, false, null, cancellationToken);
    public ValueTask XmlDeclarationAsync(bool includeEncoding, bool? standalone, CancellationToken cancellationToken = default) =>
        ExecuteAsync(Operation.Declaration, null, null, includeEncoding, standalone, cancellationToken);
    /// <summary>Writes an XML 1.0 VersionNum (Fourth: exactly 1.0; Fifth: 1.[0-9]+) as one
    /// bounded staged operation; requires lexical mode and does not enable XML 1.1.</summary>
    public ValueTask Xml10DeclarationAsync(string version, bool includeEncoding, bool? standalone,
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(Operation.Xml10Declaration, version, null, includeEncoding, standalone, cancellationToken);
    public ValueTask EndElementAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            return ValueTask.FromException(new InvalidOperationException("An operation is already in progress."));
        if (_disposed || _faulted || _completed) return FailClosed();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            _stage.Reset();
            _writer.EndElement();
            return CommitStagedAsync(completing: false, cancellationToken);
        }
        catch (Exception ex) { return FailFault(ex); }
    }
    /// <summary>Closes the current element with an explicit end tag as one staged operation, even when empty.</summary>
    public ValueTask FullEndElementAsync(CancellationToken cancellationToken = default) =>
        ExecuteAsync(Operation.FullEnd, null, null, false, null, cancellationToken);
    public ValueTask CompleteAsync(CancellationToken cancellationToken = default) =>
        ExecuteAsync(Operation.Complete, null, null, false, null, cancellationToken);
    public ValueTask FlushAsync(CancellationToken cancellationToken = default) =>
        ExecuteAsync(Operation.Flush, null, null, false, null, cancellationToken);
    /// <summary>Writes hexadecimal element text as one bounded staged operation.</summary>
    public ValueTask BinHexAsync(ReadOnlyMemory<byte> value, CancellationToken cancellationToken = default) =>
        ExecuteAsync(Operation.BinHex, null, null, false, null, cancellationToken, binary: value);
    /// <summary>Writes one complete padded Base64 value as one bounded staged operation.</summary>
    public ValueTask Base64ValueAsync(ReadOnlyMemory<byte> value, CancellationToken cancellationToken = default) =>
        ExecuteAsync(Operation.Base64Value, null, null, false, null, cancellationToken, binary: value);
    /// <summary>Writes strict UTF-8 input as escaped element text in one bounded staged operation.</summary>
    public ValueTask TextUtf8Async(ReadOnlyMemory<byte> value, CancellationToken cancellationToken = default) =>
        ExecuteAsync(Operation.TextUtf8, null, null, false, null, cancellationToken, binary: value);
    /// <summary>Writes strict UTF-8 input as one bounded staged attribute operation.</summary>
    public ValueTask AttributeUtf8Async(string name, ReadOnlyMemory<byte> value, CancellationToken cancellationToken = default) =>
        ExecuteAsync(Operation.AttributeUtf8, name, null, false, null, cancellationToken, binary: value);

    private ValueTask ExecuteAsync(Operation operation, string? first, string? second,
        bool includeEncoding, bool? standalone, CancellationToken cancellationToken, int scalar = 0,
        int index = 0, int count = 0, ReadOnlyMemory<byte> binary = default)
    {
        // Exclusion takes precedence over fault/completion/cancellation; a rejected caller
        // cannot mutate the owner, reset its stage, or release its lease.
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            return ValueTask.FromException(new InvalidOperationException("An operation is already in progress."));
        if (_disposed || _faulted) return FailClosed();
        if (_completed && operation != Operation.Flush) return FailClosed();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            _stage.Reset();
            switch (operation)
            {
                case Operation.TextRange: _writer.Text(first!, index, count); break;
                case Operation.CharacterReference: _writer.CharacterReference(scalar); break;
                case Operation.PredefinedEntityReference: _writer.PredefinedEntityReference(first!); break;
                case Operation.DocumentWhitespace: _writer.DocumentWhitespace(first!); break;
                case Operation.LiteralElementWhitespace: _writer.LiteralElementWhitespace(first.AsSpan()); break;
                case Operation.Comment: _writer.Comment(first!); break;
                case Operation.PI: _writer.ProcessingInstruction(first!, second!); break;
                case Operation.CData: _writer.CData(first!); break;
                case Operation.CDataSections: _writer.CDataSections(first!); break;
                case Operation.Preamble: _writer.Utf8Preamble(); break;
                case Operation.Declaration: _writer.XmlDeclaration(includeEncoding, standalone); break;
                case Operation.Xml10Declaration: _writer.Xml10Declaration(first!, includeEncoding, standalone); break;
                case Operation.FullEnd: _writer.FullEndElement(); break;
                case Operation.Complete: _writer.Complete(); break;
                case Operation.BinHex:
                    if (binary.Length > _stage.Capacity / 2) ThrowHelper.ThrowStagingBudgetExceeded();
                    _writer.BinHex(binary.Span);
                    break;
                case Operation.Base64Value:
                    if (binary.Length > 3 * (_stage.Capacity / 4)) ThrowHelper.ThrowStagingBudgetExceeded();
                    _writer.Base64Value(binary.Span);
                    break;
                case Operation.TextUtf8:
                case Operation.AttributeUtf8:
                    if (binary.Length > _stage.Capacity) ThrowHelper.ThrowStagingBudgetExceeded();
                    if (operation == Operation.TextUtf8) _writer.TextUtf8(binary.Span);
                    else _writer.AttributeUtf8(first!, binary.Span);
                    break;
                case Operation.Flush:
                    Task flushTask = _destination.FlushAsync(cancellationToken);
                    if (!flushTask.IsCompletedSuccessfully)
                        return AwaitFlushAsync(flushTask, cancellationToken);
                    flushTask.GetAwaiter().GetResult();
                    cancellationToken.ThrowIfCancellationRequested();
                    Volatile.Write(ref _busy, 0);
                    return ValueTask.CompletedTask;
            }
            return CommitStagedAsync(operation == Operation.Complete, cancellationToken);
        }
        catch (Exception ex) { return FailFault(ex); }
    }

    private async ValueTask AwaitWriteAsync(ValueTask writeTask, bool completing, CancellationToken cancellationToken)
    {
        try
        {
            try
            {
                await writeTask.ConfigureAwait(false);
                Volatile.Write(ref _completedWriteBytes, _writer.BytesWritten);
                cancellationToken.ThrowIfCancellationRequested();
                if (completing)
                {
                    _completed = true;
                    _stage.Dispose();
                }
            }
            catch
            {
                _faulted = true;
                _stage.Dispose();
                throw;
            }
        }
        finally { Volatile.Write(ref _busy, 0); }
    }

    private async ValueTask AwaitFlushAsync(Task flushTask, CancellationToken cancellationToken)
    {
        try
        {
            try
            {
                await flushTask.ConfigureAwait(ConfigureAwaitOptions.None);
                cancellationToken.ThrowIfCancellationRequested();
            }
            catch
            {
                _faulted = true;
                _stage.Dispose();
                throw;
            }
        }
        finally { Volatile.Write(ref _busy, 0); }
    }

    private enum Operation { Comment, PI, CData, Declaration, Complete, Flush, CharacterReference, PredefinedEntityReference, CDataSections, DocumentWhitespace, FullEnd, Xml10Declaration, Preamble, TextRange, BinHex, Base64Value, TextUtf8, AttributeUtf8, LiteralElementWhitespace }

    // Bounded pooled staging sink: lazily rents 4 KiB up to capacity and returns via Dispose.
    // Shared only with private serializer staging; public callers cannot bypass validation.
    internal sealed class Stage : IBufferWriter<byte>, IDisposable
    {
        private readonly ArrayPool<byte> _pool;
        private byte[] _bytes;
        private readonly int _capacity;
        private bool _pooled;
        private int _highWaterMark;
        public Stage(int capacity)
            : this(capacity, null)
        {
        }

        public Stage(int capacity, ArrayPool<byte>? pool)
        {
            _capacity = capacity;
            _pool = pool ?? ArrayPool<byte>.Shared;
            _bytes = [];
        }
        public int Capacity => _capacity;
        public int Count { get; private set; }
        public ReadOnlyMemory<byte> WrittenMemory => _bytes.AsMemory(0, Count);
        public void Reset()
        {
            int clearLen = Math.Min(Math.Max(Count, _highWaterMark), _bytes.Length);
            if (clearLen > 0)
                CryptographicOperations.ZeroMemory(_bytes.AsSpan(0, clearLen));
            Count = 0;
            _highWaterMark = 0;
        }
        public void Advance(int count)
        {
            if (count < 0 || count > Math.Min(_bytes.Length, _capacity) - Count)
                ThrowHelper.ThrowStagingBudgetExceeded();
            Count += count;
            if (Count > _highWaterMark)
                _highWaterMark = Count;
        }
        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            EnsureCapacity(sizeHint);
            int maxEnd = Math.Min(_bytes.Length, _capacity);
            int available = maxEnd - Count;
            int exposeLen = sizeHint > 0 ? Math.Min(sizeHint, available) : Math.Min(256, available);
            int exposedEnd = Count + exposeLen;
            if (exposedEnd > _highWaterMark)
                _highWaterMark = exposedEnd;
            return _bytes.AsMemory(Count, exposeLen);
        }
        public Span<byte> GetSpan(int sizeHint = 0)
        {
            EnsureCapacity(sizeHint);
            int maxEnd = Math.Min(_bytes.Length, _capacity);
            int available = maxEnd - Count;
            int exposeLen = sizeHint > 0 ? Math.Min(sizeHint, available) : Math.Min(256, available);
            int exposedEnd = Count + exposeLen;
            if (exposedEnd > _highWaterMark)
                _highWaterMark = exposedEnd;
            return _bytes.AsSpan(Count, exposeLen);
        }
        private void EnsureCapacity(int sizeHint)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(sizeHint);
            int needed = Math.Max(1, sizeHint);
            if (needed > _capacity - Count)
                ThrowHelper.ThrowStagingBudgetExceeded();
            if (needed <= _bytes.Length - Count) return;
            int target = Math.Min(_capacity, Math.Max(4096, Math.Max(_bytes.Length * 2, Count + needed)));
            byte[] next = _pool.Rent(target);
            byte[] old = _bytes;
            bool wasPooled = _pooled;
            if (Count > 0) old.AsSpan(0, Count).CopyTo(next);
            _bytes = next;
            _pooled = true;
            _highWaterMark = Count;
            if (wasPooled) ZeroingArrayPool.Return(old, _pool);
        }
        public void Dispose()
        {
            if (_pooled)
            {
                byte[] bytes = _bytes;
                _bytes = [];
                _pooled = false;
                Count = 0;
                _highWaterMark = 0;
                ZeroingArrayPool.Return(bytes, _pool);
            }
        }
    }
}
