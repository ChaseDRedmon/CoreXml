namespace System.Text.Xml.DocumentBenchmarks;

// Verification only. Observe the entity bytes as CoreWCF consumes them. Keep
// network reads, segmentation and ownership with the incoming request.
internal sealed class CapturingStream(Stream source, MemoryStream capture) : Stream
{
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override void SetLength(long length) => throw new NotSupportedException();
    public override void Flush() { }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        int count = source.Read(buffer);
        Record(buffer[..count]);
        return count;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token) =>
        ReadAsync(buffer.AsMemory(offset, count), token).AsTask();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
    {
        int count = await source.ReadAsync(buffer, token);
        Record(buffer.Span[..count]);
        return count;
    }

    private void Record(ReadOnlySpan<byte> bytes)
    {
        if (capture.Length + bytes.Length > (8L << 20)) throw new InvalidDataException("Capture limit exceeded.");
        capture.Write(bytes);
    }
}
