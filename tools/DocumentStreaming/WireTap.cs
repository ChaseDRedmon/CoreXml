namespace DocumentStreaming;

// Records only the document-bearing entity, during the separate wire preflight.
internal sealed class WireTap(Stream inner, FileStream capture) : Stream
{
    internal static async Task CaptureAsync(Case spec, HttpContext context, RequestDelegate next)
    {
        Stream transport = spec.Upload ? context.Request.Body : context.Response.Body;
        await using var file = new FileStream(Path.Combine(spec.Directory, "entity.bin"), FileMode.CreateNew, FileAccess.Write);
        var tap = new WireTap(transport, file);
        if (spec.Upload) context.Request.Body = tap;
        else context.Response.Body = tap;
        try
        {
            await next(context);
            string? media = spec.Upload ? context.Request.ContentType : context.Response.ContentType;
            File.WriteAllText(Path.Combine(spec.Directory, "media.txt"), media ?? "");
        }
        finally
        {
            if (spec.Upload) context.Request.Body = transport;
            else context.Response.Body = transport;
        }
    }

    private void Record(ReadOnlySpan<byte> bytes)
    {
        if (capture.Length + bytes.Length > Case.Limit) throw new InvalidDataException("Capture too large.");
        capture.Write(bytes);
    }

    public override bool CanRead => inner.CanRead;
    public override bool CanSeek => false;
    public override bool CanWrite => inner.CanWrite;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Flush() => inner.Flush();
    public override Task FlushAsync(CancellationToken token) => inner.FlushAsync(token);
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        int count = inner.Read(buffer);
        Record(buffer[..count]);
        return count;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token) =>
        ReadAsync(buffer.AsMemory(offset, count), token).AsTask();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
    {
        int count = await inner.ReadAsync(buffer, token);
        Record(buffer.Span[..count]);
        return count;
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        inner.Write(buffer);
        Record(buffer);
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken token) =>
        WriteAsync(buffer.AsMemory(offset, count), token).AsTask();

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default)
    {
        await inner.WriteAsync(buffer, token);
        Record(buffer.Span);
    }
}
