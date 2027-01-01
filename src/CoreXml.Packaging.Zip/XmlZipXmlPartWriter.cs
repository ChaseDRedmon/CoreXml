using System.Runtime.ExceptionServices;

namespace CoreXml.Packaging.Zip;

/// <summary>
/// Streaming UTF-8 XML part writer writing UTF-8 bytes directly into a ZIP entry deflate (or stored)
/// stream with zero full-part buffering. Synchronous methods write directly through
/// <see cref="Utf8XmlWriter"/> over <see cref="XmlStreamBufferWriter"/>; asynchronous methods and
/// <see cref="UnderlyingWriter"/> lazily use <see cref="Utf8XmlStreamWriter"/>.
/// </summary>
public sealed class XmlZipXmlPartWriter : IDisposable, IAsyncDisposable
{
    private readonly Stream _entryStream;
    private readonly XmlWriterOptions _options;
    private readonly int _stagingBudget;
    private XmlStreamBufferWriter? _bufferWriter;
    private Utf8XmlWriter? _syncWriter;
    private Utf8XmlStreamWriter? _asyncWriter;
    private bool _completed;
    private bool _disposed;

    internal XmlZipXmlPartWriter(Stream entryStream, XmlWriterOptions options, int stagingBudget = 65536)
    {
        _entryStream = entryStream;
        _options = options;
        _stagingBudget = stagingBudget;
    }

    /// <summary>
    /// Gets the underlying <see cref="Utf8XmlStreamWriter"/> instance for asynchronous operations.
    /// Cannot be accessed after synchronous writes have begun on this writer.
    /// </summary>
    public Utf8XmlStreamWriter UnderlyingWriter => EnsureAsyncWriter();

    /// <summary>Gets the number of UTF-8 bytes written by the underlying XML writer.</summary>
    public long BytesWritten => _syncWriter?.BytesWritten ?? _asyncWriter?.BytesWritten ?? 0;

    /// <summary>Writes an XML declaration (<c>&lt;?xml version="1.0" encoding="utf-8"?&gt;</c>).</summary>
    public void XmlDeclaration(bool includeEncoding = true, bool? standalone = null) =>
        EnsureSyncWriter().XmlDeclaration(includeEncoding, standalone);

    /// <summary>Asynchronously writes an XML declaration.</summary>
    public ValueTask XmlDeclarationAsync(bool includeEncoding = true, bool? standalone = null, CancellationToken cancellationToken = default) =>
        EnsureAsyncWriter().XmlDeclarationAsync(includeEncoding, standalone, cancellationToken);

    /// <summary>Writes a start element tag.</summary>
    public void StartElement(string name) => EnsureSyncWriter().StartElement(name);

    /// <summary>Writes a start element tag using pre-encoded text.</summary>
    public void StartElement(XmlEncodedText name) => EnsureSyncWriter().StartElement(name);

    /// <summary>Writes a start element tag directly from a UTF-8 byte span without allocating.</summary>
    public void StartElementUtf8(ReadOnlySpan<byte> utf8Name) => EnsureSyncWriter().StartElementUtf8(utf8Name);

    /// <summary>Asynchronously writes a start element tag.</summary>
    public ValueTask StartElementAsync(string name, CancellationToken cancellationToken = default) =>
        EnsureAsyncWriter().StartElementAsync(name, cancellationToken);

    /// <summary>Asynchronously writes a start element tag using pre-encoded text.</summary>
    public ValueTask StartElementAsync(XmlEncodedText name, CancellationToken cancellationToken = default) =>
        EnsureAsyncWriter().StartElementAsync(name, cancellationToken);

    /// <summary>Writes an attribute on the current start element.</summary>
    public void Attribute(string name, string value) => EnsureSyncWriter().Attribute(name, value);

    /// <summary>Writes an attribute using pre-encoded name text.</summary>
    public void Attribute(XmlEncodedText name, string value) => EnsureSyncWriter().Attribute(name, value);

    /// <summary>Writes an attribute using pre-encoded name and value text.</summary>
    public void Attribute(XmlEncodedText name, XmlEncodedText value) => EnsureSyncWriter().Attribute(name, value);

    /// <summary>Writes an attribute using UTF-8 name and value spans directly without allocating.</summary>
    public void AttributeUtf8(ReadOnlySpan<byte> utf8Name, ReadOnlySpan<byte> utf8Value) =>
        EnsureSyncWriter().AttributeUtf8(utf8Name, utf8Value);

    /// <summary>Writes an attribute with a pre-validated, pre-encoded name and a strict UTF-8 value.</summary>
    public void AttributeUtf8(XmlEncodedText name, ReadOnlySpan<byte> utf8Value) =>
        EnsureSyncWriter().AttributeUtf8(name, utf8Value);

    /// <summary>
    /// Writes a single unqualified UTF-8 attribute and immediately closes the open start tag in a fused operation.
    /// </summary>
    /// <param name="name">The pre-encoded unqualified attribute name.</param>
    /// <param name="value">The UTF-8 attribute value to validate, escape, and write.</param>
    public void FinishStartAttributeUtf8(XmlEncodedText name, ReadOnlySpan<byte> value) =>
        EnsureSyncWriter().FinishStartAttributeUtf8(name, value);

    /// <summary>Writes an attribute with a strict UTF-8 value span without allocating.</summary>
    public void AttributeUtf8(string name, ReadOnlySpan<byte> value) =>
        EnsureSyncWriter().AttributeUtf8(name, value);

    /// <summary>Asynchronously writes an attribute on the current start element.</summary>
    public ValueTask AttributeAsync(string name, string value, CancellationToken cancellationToken = default) =>
        EnsureAsyncWriter().AttributeAsync(name, value, cancellationToken);

    /// <summary>Asynchronously writes an attribute using pre-encoded name text.</summary>
    public ValueTask AttributeAsync(XmlEncodedText name, string value, CancellationToken cancellationToken = default) =>
        EnsureAsyncWriter().AttributeAsync(name, value, cancellationToken);

    /// <summary>Asynchronously writes an attribute using pre-encoded name and value text.</summary>
    public ValueTask AttributeAsync(XmlEncodedText name, XmlEncodedText value, CancellationToken cancellationToken = default) =>
        EnsureAsyncWriter().AttributeAsync(name, value, cancellationToken);

    /// <summary>Writes escaped text content.</summary>
    public void Text(string value) => EnsureSyncWriter().Text(value);

    /// <summary>Writes escaped text content using pre-encoded text.</summary>
    public void Text(XmlEncodedText value) => EnsureSyncWriter().Text(value);

    /// <summary>Writes strict UTF-8 bytes as escaped element text without allocating.</summary>
    public void TextUtf8(ReadOnlySpan<byte> value) => EnsureSyncWriter().TextUtf8(value);

    /// <summary>Writes a formatted 32-bit signed integer directly as UTF-8 element text.</summary>
    public void TextValue(int value) => EnsureSyncWriter().TextValue(value);

    /// <summary>Writes a formatted 64-bit signed integer directly as UTF-8 element text.</summary>
    public void TextValue(long value) => EnsureSyncWriter().TextValue(value);

    /// <summary>Writes an XML Schema boolean (<see langword="true"/> or <see langword="false"/>) directly as UTF-8 element text.</summary>
    public void TextValue(bool value) => EnsureSyncWriter().TextValue(value);

    /// <summary>Writes a formatted double directly as XML Schema UTF-8 element text.</summary>
    public void TextValue(double value) => EnsureSyncWriter().TextValue(value);

    /// <summary>Writes a formatted decimal directly as XML Schema UTF-8 element text.</summary>
    public void TextValue(decimal value) => EnsureSyncWriter().TextValue(value);

    /// <summary>
    /// Writes an unprefixed scalar element with the pre-encoded start and end tags from <paramref name="element"/>
    /// and escaped UTF-8 text content <paramref name="value"/> in a single fused operation.
    /// </summary>
    /// <param name="element">The pre-encoded unprefixed element tag.</param>
    /// <param name="value">The UTF-8 text content to validate, escape, and write inside the element.</param>
    public void WriteScalarElement(XmlScalarElement element, ReadOnlySpan<byte> value) =>
        EnsureSyncWriter().WriteScalarElement(element, value);

    /// <summary>Asynchronously writes escaped text content.</summary>
    public ValueTask TextAsync(string value, CancellationToken cancellationToken = default) =>
        EnsureAsyncWriter().TextAsync(value, cancellationToken);

    /// <summary>Asynchronously writes escaped text content using pre-encoded text.</summary>
    public ValueTask TextAsync(XmlEncodedText value, CancellationToken cancellationToken = default) =>
        EnsureAsyncWriter().TextAsync(value, cancellationToken);

    /// <summary>Asynchronously writes strict UTF-8 bytes as escaped element text.</summary>
    public ValueTask TextUtf8Async(ReadOnlyMemory<byte> value, CancellationToken cancellationToken = default) =>
        EnsureAsyncWriter().TextUtf8Async(value, cancellationToken);

    /// <summary>Asynchronously writes strict UTF-8 bytes as an attribute value.</summary>
    public ValueTask AttributeUtf8Async(string name, ReadOnlyMemory<byte> value, CancellationToken cancellationToken = default) =>
        EnsureAsyncWriter().AttributeUtf8Async(name, value, cancellationToken);

    /// <summary>Writes a comment node (requires lexical mode).</summary>
    public void Comment(string value) => EnsureSyncWriter().Comment(value);

    /// <summary>Asynchronously writes a comment node (requires lexical mode).</summary>
    public ValueTask CommentAsync(string value, CancellationToken cancellationToken = default) =>
        EnsureAsyncWriter().CommentAsync(value, cancellationToken);

    /// <summary>Writes a processing instruction node (requires lexical mode).</summary>
    public void ProcessingInstruction(string target, string value) =>
        EnsureSyncWriter().ProcessingInstruction(target, value);

    /// <summary>Asynchronously writes a processing instruction node (requires lexical mode).</summary>
    public ValueTask ProcessingInstructionAsync(string target, string value, CancellationToken cancellationToken = default) =>
        EnsureAsyncWriter().ProcessingInstructionAsync(target, value, cancellationToken);

    /// <summary>Closes the current element (self-closing when empty).</summary>
    public void EndElement() => EnsureSyncWriter().EndElement();

    /// <summary>Closes the current element with an explicit end tag.</summary>
    public void FullEndElement() => EnsureSyncWriter().FullEndElement();

    /// <summary>Asynchronously closes the current element (self-closing when empty).</summary>
    public ValueTask EndElementAsync(CancellationToken cancellationToken = default) =>
        EnsureAsyncWriter().EndElementAsync(cancellationToken);

    /// <summary>Asynchronously closes the current element with an explicit end tag.</summary>
    public ValueTask FullEndElementAsync(CancellationToken cancellationToken = default) =>
        EnsureAsyncWriter().FullEndElementAsync(cancellationToken);

    /// <summary>Flushes buffered output to the underlying ZIP entry stream.</summary>
    public void Flush()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_completed)
            return;
        if (_syncWriter is not null)
        {
            _bufferWriter!.Flush();
            return;
        }

        if (_asyncWriter is not null)
            _entryStream.Flush();
    }

    /// <summary>Asynchronously flushes buffered output to the underlying ZIP entry stream.</summary>
    public async ValueTask FlushAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_completed)
            return;
        if (_syncWriter is not null)
        {
            await _bufferWriter!.FlushAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        if (_asyncWriter is not null)
            await _asyncWriter.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Validates well-formedness completion, flushes, and finalizes the underlying ZIP entry stream.</summary>
    public void Complete()
    {
        if (_completed)
            return;
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_asyncWriter is not null)
        {
            CompleteAsyncWriterSynchronously(_asyncWriter);
        }
        else
        {
            EnsureSyncWriter().Complete();
            _bufferWriter!.Flush();
        }

        _entryStream.Flush();
        _entryStream.Dispose();
        _completed = true;
    }

    /// <summary>Asynchronously validates well-formedness completion, flushes, and finalizes the underlying ZIP entry stream.</summary>
    public async ValueTask CompleteAsync(CancellationToken cancellationToken = default)
    {
        if (_completed)
            return;
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_syncWriter is not null)
        {
            _syncWriter.Complete();
            await _bufferWriter!.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await EnsureAsyncWriter().CompleteAsync(cancellationToken).ConfigureAwait(false);
        }

        await _entryStream.FlushAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.None);
        await _entryStream.DisposeAsync().ConfigureAwait(false);
        _completed = true;
    }

    /// <summary>
    /// Disposes the XML writer and underlying ZIP entry stream. Uncompleted writers are aborted without flushing
    /// or committing the ZIP entry; call <see cref="Complete"/> or <see cref="CompleteAsync"/> explicitly to commit.
    /// </summary>
    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            if (!_completed)
            {
                _bufferWriter?.Abort();
                if (_entryStream is BufferedEntryWriteStream buffered)
                    buffered.Abort();
            }

            try
            {
                try
                {
                    try
                    {
                        _syncWriter?.Dispose();
                    }
                    finally
                    {
                        _bufferWriter?.Dispose();
                    }
                }
                finally
                {
                    _asyncWriter?.Dispose();
                }
            }
            finally
            {
                _entryStream.Dispose();
            }
        }
    }

    /// <summary>
    /// Asynchronously disposes the XML writer and underlying ZIP entry stream. Uncompleted writers are aborted
    /// without flushing or committing the ZIP entry; call <see cref="CompleteAsync"/> explicitly to commit.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (!_disposed)
        {
            _disposed = true;
            if (!_completed)
            {
                _bufferWriter?.Abort();
                if (_entryStream is BufferedEntryWriteStream buffered)
                    buffered.Abort();
            }

            try
            {
                try
                {
                    try
                    {
                        _syncWriter?.Dispose();
                    }
                    finally
                    {
                        if (_bufferWriter is not null)
                            await _bufferWriter.DisposeAsync().ConfigureAwait(false);
                    }
                }
                finally
                {
                    if (_asyncWriter is not null)
                        await _asyncWriter.DisposeAsync().ConfigureAwait(false);
                }
            }
            finally
            {
                await _entryStream.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private Utf8XmlWriter EnsureSyncWriter()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Utf8XmlWriter? writer = _syncWriter;
        if (writer is not null)
            return writer;

        if (_asyncWriter is not null)
            throw new InvalidOperationException("Cannot mix synchronous and asynchronous XmlZipXmlPartWriter operations.");

        return CreateSyncWriterCore();
    }

    private Utf8XmlWriter CreateSyncWriterCore()
    {
        var bufferWriter = new XmlStreamBufferWriter(_entryStream, _stagingBudget, leaveOpen: true);
        Utf8XmlWriter writer;
        try
        {
            writer = new Utf8XmlWriter(bufferWriter, _options);
        }
        catch
        {
            bufferWriter.Dispose();
            throw;
        }

        _bufferWriter = bufferWriter;
        _syncWriter = writer;
        return writer;
    }

    private Utf8XmlStreamWriter EnsureAsyncWriter()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Utf8XmlStreamWriter? writer = _asyncWriter;
        if (writer is not null)
            return writer;

        if (_syncWriter is not null)
            throw new InvalidOperationException("Cannot mix synchronous and asynchronous XmlZipXmlPartWriter operations or access UnderlyingWriter after synchronous writes have begun.");

        return CreateAsyncWriterCore();
    }

    private Utf8XmlStreamWriter CreateAsyncWriterCore()
    {
        var writer = new Utf8XmlStreamWriter(_entryStream, _options, _stagingBudget);
        _asyncWriter = writer;
        return writer;
    }

    private static void CompleteAsyncWriterSynchronously(Utf8XmlStreamWriter asyncWriter)
    {
        // Utf8XmlStreamWriter.CompleteAsync() only validates well-formedness on its internal Utf8XmlWriter
        // without staging or writing bytes to the stream, so it always completes synchronously.
        ValueTask task = asyncWriter.CompleteAsync();
        if (task.IsCompletedSuccessfully)
            return;

        if (task.IsFaulted)
        {
            Exception? ex = task.AsTask().Exception?.InnerException;
            if (ex is not null)
                ExceptionDispatchInfo.Throw(ex);
        }

        if (task.IsCanceled)
            throw new OperationCanceledException();

        throw new InvalidOperationException(
            "Cannot synchronously complete an asynchronous XmlZipXmlPartWriter operation. Call CompleteAsync() or DisposeAsync() instead.");
    }
}
