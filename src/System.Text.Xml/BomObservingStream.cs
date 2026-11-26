namespace System.Text.Xml;

// Observes only bytes delivered by native reader requests, from the caller's current position.
// No BOM (including an incomplete prefix) establishes no encoding constraint.
internal class BomObservingStream(Stream input) : Stream
{
    protected Stream Input => input;
    private int prefixLength;
    private int prefix;
    internal bool HasUtf8Bom => prefixLength == 3 && prefix == 0xEFBBBF;

    protected void Observe(ReadOnlySpan<byte> bytes)
    {
        foreach (byte value in bytes[..Math.Min(bytes.Length, 3 - prefixLength)])
        {
            prefix = (prefix << 8) | value;
            prefixLength++;
        }
    }

    protected static void ValidateReadCount(int read, int requested)
    {
        if (read < 0 || read > requested)
            throw new IOException("The input stream returned an invalid read count.");
    }

    internal static bool ConflictsWithUtf8(string name)
    {
        // Deliberately finite: do not resolve untrusted names through encoding providers.
        // Unknown names and UTF-8 aliases retain native compatibility.
        foreach (string conflict in ConflictingNames)
            if (name.Equals(conflict, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static readonly string[] ConflictingNames =
    [
        "iso-8859-1", "iso_8859-1", "iso_8859-1:1987", "latin1", "l1", "ibm819", "cp819", "csisolatin1",
        "utf-16", "utf-16le", "utf-16be", "unicode", "unicodeFFFE", "ucs-2", "iso-10646-ucs-2",
        "utf-32", "utf-32le", "utf-32be", "ucs-4", "iso-10646-ucs-4",
        "us-ascii", "ascii", "iso-8859-2", "windows-1252", "utf-7"
    ];

    public override bool CanRead => input.CanRead;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count)
    {
        int read = input.Read(buffer, offset, count);
        ValidateReadCount(read, count);
        Observe(buffer.AsSpan(offset, read));
        return read;
    }
    public override int Read(Span<byte> buffer)
    {
        int read = input.Read(buffer);
        ValidateReadCount(read, buffer.Length);
        Observe(buffer[..read]);
        return read;
    }
    public override void Flush() => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    protected override void Dispose(bool disposing) { } // The caller owns input.
}
