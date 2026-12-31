namespace CoreXml.Internal.Reader;

// Borrowed marker for explicit HTTP UTF-8. The content may still begin with
// an authoritative UTF-16 BOM. A declaration alone cannot change its codec.
// Only internal async serializer entry points hold a lease. Clear the stream
// before retaining at most one idle adapter. No response bytes are cached.
internal sealed class XmlUtf8TransportStream : Stream
{
    private static XmlUtf8TransportStream? s_spare;
    private readonly bool _poolOnDispose;
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "Borrowed transport stream owned by caller; cleared on dispose without closing.")]
    private Stream? _input;

    private XmlUtf8TransportStream(bool poolOnDispose) => _poolOnDispose = poolOnDispose;

    internal XmlUtf8TransportStream(Stream input)
    {
        _poolOnDispose = false;
        _input = input;
    }

    internal static XmlUtf8TransportStream Borrow(Stream input)
    {
        var adapter = Interlocked.Exchange(ref s_spare, null) ?? new XmlUtf8TransportStream(poolOnDispose: true);
        adapter._input = input;
        return adapter;
    }

    internal Stream Input => _input ?? throw new ObjectDisposedException(nameof(XmlUtf8TransportStream));

    public override bool CanRead => _input?.CanRead == true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count) => Input.Read(buffer, offset, count);
    public override int Read(Span<byte> buffer) => Input.Read(buffer);
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        Input.ReadAsync(buffer, offset, count, cancellationToken);
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        Input.ReadAsync(buffer, cancellationToken);
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && _input is not null)
        {
            _input = null;
            if (_poolOnDispose)
                Interlocked.CompareExchange(ref s_spare, this, null);
        }
    }
}
