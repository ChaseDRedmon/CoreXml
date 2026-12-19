namespace System.Text.Xml.Packaging.Zip;

/// <summary>
/// Streaming UTF-8 XML part writer wrapping <see cref="Utf8XmlStreamWriter"/> and writing UTF-8 bytes
/// directly into a ZIP entry deflate (or stored) stream with zero full-part buffering.
/// </summary>
public sealed class XmlZipXmlPartWriter : IDisposable, IAsyncDisposable
{
    private readonly Stream _entryStream;
    private readonly Utf8XmlStreamWriter _writer;
    private bool _completed;
    private bool _disposed;

    internal XmlZipXmlPartWriter(Stream entryStream, XmlWriterOptions options, int stagingBudget = 65536)
    {
        _entryStream = entryStream;
        _writer = new Utf8XmlStreamWriter(entryStream, options, stagingBudget);
    }

    /// <summary>Gets the underlying <see cref="Utf8XmlStreamWriter"/> instance.</summary>
    public Utf8XmlStreamWriter UnderlyingWriter => _writer;

    /// <summary>Gets the number of UTF-8 bytes staged by the underlying writer.</summary>
    public long BytesWritten => _writer.BytesWritten;

    /// <summary>Writes an XML declaration (<c>&lt;?xml version="1.0" encoding="utf-8"?&gt;</c>).</summary>
    public void XmlDeclaration(bool includeEncoding = true, bool? standalone = null) =>
        EnsureSync(_writer.XmlDeclarationAsync(includeEncoding, standalone));

    /// <summary>Asynchronously writes an XML declaration.</summary>
    public ValueTask XmlDeclarationAsync(bool includeEncoding = true, bool? standalone = null, CancellationToken cancellationToken = default) =>
        _writer.XmlDeclarationAsync(includeEncoding, standalone, cancellationToken);

    /// <summary>Writes a start element tag.</summary>
    public void StartElement(string name) => EnsureSync(_writer.StartElementAsync(name));

    /// <summary>Writes a start element tag using pre-encoded text.</summary>
    public void StartElement(XmlEncodedText name) => EnsureSync(_writer.StartElementAsync(name));

    /// <summary>Asynchronously writes a start element tag.</summary>
    public ValueTask StartElementAsync(string name, CancellationToken cancellationToken = default) =>
        _writer.StartElementAsync(name, cancellationToken);

    /// <summary>Asynchronously writes a start element tag using pre-encoded text.</summary>
    public ValueTask StartElementAsync(XmlEncodedText name, CancellationToken cancellationToken = default) =>
        _writer.StartElementAsync(name, cancellationToken);

    /// <summary>Writes an attribute on the current start element.</summary>
    public void Attribute(string name, string value) => EnsureSync(_writer.AttributeAsync(name, value));

    /// <summary>Writes an attribute using pre-encoded name text.</summary>
    public void Attribute(XmlEncodedText name, string value) => EnsureSync(_writer.AttributeAsync(name, value));

    /// <summary>Writes an attribute using pre-encoded name and value text.</summary>
    public void Attribute(XmlEncodedText name, XmlEncodedText value) => EnsureSync(_writer.AttributeAsync(name, value));

    /// <summary>Asynchronously writes an attribute on the current start element.</summary>
    public ValueTask AttributeAsync(string name, string value, CancellationToken cancellationToken = default) =>
        _writer.AttributeAsync(name, value, cancellationToken);

    /// <summary>Asynchronously writes an attribute using pre-encoded name text.</summary>
    public ValueTask AttributeAsync(XmlEncodedText name, string value, CancellationToken cancellationToken = default) =>
        _writer.AttributeAsync(name, value, cancellationToken);

    /// <summary>Asynchronously writes an attribute using pre-encoded name and value text.</summary>
    public ValueTask AttributeAsync(XmlEncodedText name, XmlEncodedText value, CancellationToken cancellationToken = default) =>
        _writer.AttributeAsync(name, value, cancellationToken);

    /// <summary>Writes escaped text content.</summary>
    public void Text(string value) => EnsureSync(_writer.TextAsync(value));

    /// <summary>Writes escaped text content using pre-encoded text.</summary>
    public void Text(XmlEncodedText value) => EnsureSync(_writer.TextAsync(value));

    /// <summary>Asynchronously writes escaped text content.</summary>
    public ValueTask TextAsync(string value, CancellationToken cancellationToken = default) =>
        _writer.TextAsync(value, cancellationToken);

    /// <summary>Asynchronously writes escaped text content using pre-encoded text.</summary>
    public ValueTask TextAsync(XmlEncodedText value, CancellationToken cancellationToken = default) =>
        _writer.TextAsync(value, cancellationToken);

    /// <summary>Asynchronously writes strict UTF-8 bytes as escaped element text.</summary>
    public ValueTask TextUtf8Async(ReadOnlyMemory<byte> value, CancellationToken cancellationToken = default) =>
        _writer.TextUtf8Async(value, cancellationToken);

    /// <summary>Asynchronously writes strict UTF-8 bytes as an attribute value.</summary>
    public ValueTask AttributeUtf8Async(string name, ReadOnlyMemory<byte> value, CancellationToken cancellationToken = default) =>
        _writer.AttributeUtf8Async(name, value, cancellationToken);

    /// <summary>Writes a comment node (requires lexical mode).</summary>
    public void Comment(string value) => EnsureSync(_writer.CommentAsync(value));

    /// <summary>Asynchronously writes a comment node (requires lexical mode).</summary>
    public ValueTask CommentAsync(string value, CancellationToken cancellationToken = default) =>
        _writer.CommentAsync(value, cancellationToken);

    /// <summary>Writes a processing instruction node (requires lexical mode).</summary>
    public void ProcessingInstruction(string target, string value) => EnsureSync(_writer.ProcessingInstructionAsync(target, value));

    /// <summary>Asynchronously writes a processing instruction node (requires lexical mode).</summary>
    public ValueTask ProcessingInstructionAsync(string target, string value, CancellationToken cancellationToken = default) =>
        _writer.ProcessingInstructionAsync(target, value, cancellationToken);

    /// <summary>Closes the current element (self-closing when empty).</summary>
    public void EndElement() => EnsureSync(_writer.EndElementAsync());

    /// <summary>Closes the current element with an explicit end tag.</summary>
    public void FullEndElement() => EnsureSync(_writer.FullEndElementAsync());

    /// <summary>Asynchronously closes the current element (self-closing when empty).</summary>
    public ValueTask EndElementAsync(CancellationToken cancellationToken = default) =>
        _writer.EndElementAsync(cancellationToken);

    /// <summary>Asynchronously closes the current element with an explicit end tag.</summary>
    public ValueTask FullEndElementAsync(CancellationToken cancellationToken = default) =>
        _writer.FullEndElementAsync(cancellationToken);

    /// <summary>Flushes buffered output to the underlying ZIP entry stream.</summary>
    public void Flush() => EnsureSync(_writer.FlushAsync());

    /// <summary>Asynchronously flushes buffered output to the underlying ZIP entry stream.</summary>
    public ValueTask FlushAsync(CancellationToken cancellationToken = default) =>
        _writer.FlushAsync(cancellationToken);

    /// <summary>Validates well-formedness completion and flushes the underlying entry stream.</summary>
    public void Complete()
    {
        if (_completed)
            return;
        EnsureSync(_writer.CompleteAsync());
        _entryStream.Flush();
        _completed = true;
    }

    /// <summary>Asynchronously validates well-formedness completion and flushes the underlying entry stream.</summary>
    public async ValueTask CompleteAsync(CancellationToken cancellationToken = default)
    {
        if (_completed)
            return;
        await _writer.CompleteAsync(cancellationToken).ConfigureAwait(false);
        await _entryStream.FlushAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.None);
        _completed = true;
    }

    /// <summary>Completes (if needed), disposes the XML writer, and finalizes the ZIP entry stream.</summary>
    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            try
            {
                if (!_completed)
                {
                    EnsureSync(_writer.CompleteAsync());
                    _completed = true;
                }
            }
            finally
            {
                _writer.Dispose();
                _entryStream.Dispose();
            }
        }
    }

    /// <summary>Asynchronously completes (if needed), disposes the XML writer, and finalizes the ZIP entry stream.</summary>
    public async ValueTask DisposeAsync()
    {
        if (!_disposed)
        {
            _disposed = true;
            try
            {
                if (!_completed)
                {
                    await _writer.CompleteAsync().ConfigureAwait(false);
                    _completed = true;
                }
            }
            finally
            {
                await _writer.DisposeAsync().ConfigureAwait(false);
                await _entryStream.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private static void EnsureSync(ValueTask task)
    {
        if (!task.IsCompletedSuccessfully)
            task.GetAwaiter().GetResult();
    }
}
