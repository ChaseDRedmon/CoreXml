namespace XmlConformance;

// No underlying stream/buffer is exposed. All inherited read helpers route through capped Read.
// Zero-length requests return zero; positive requests return zero only at real EOF.
internal sealed class ShortReadStream(byte[] bytes, int maxReadSize) : Stream
{
    private int _position;
    internal long BytesDelivered { get; private set; }
    internal long ReadCalls { get; private set; }
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    public override int Read(Span<byte> buffer)
    {
        ReadCalls++;
        int count = Math.Min(Math.Min(buffer.Length, maxReadSize), bytes.Length - _position);
        bytes.AsSpan(_position, count).CopyTo(buffer);
        _position += count;
        BytesDelivered += count;
        return count;
    }
    public override int ReadByte()
    {
        Span<byte> one = stackalloc byte[1];
        return Read(one) == 0 ? -1 : one[0];
    }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
