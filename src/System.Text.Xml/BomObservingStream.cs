namespace System.Text.Xml;

// Observes only bytes delivered by native reader requests, from the caller's current position.
// Only recognized marks or exact standard wide XML signatures constrain declarations.
internal class BomObservingStream(Stream input) : Stream
{
    protected Stream Input => input;
    private int prefixLength;
    private uint prefix;
    internal bool HasUtf8Bom => prefixLength >= 3 && (prefixLength == 3 ? prefix : prefix >> 8) == 0xEFBBBF;

    // Wait for four delivered bytes: FF FE can still be UTF-32LE, and
    // FE FF 00 00 / 00 00 FF FE are unsupported UCS-4 orders, not UTF-16.
    private ByteOrderMark Mark => HasUtf8Bom ? ByteOrderMark.Utf8 : prefixLength < 4 ? ByteOrderMark.None : prefix switch
    {
        0xFFFE0000 => ByteOrderMark.Utf32LE,
        0x0000FEFF => ByteOrderMark.Utf32BE,
        0xFEFF0000 or 0x0000FFFE => ByteOrderMark.None,
        _ when prefix >> 16 == 0xFFFE => ByteOrderMark.Utf16LE,
        _ when prefix >> 16 == 0xFEFF => ByteOrderMark.Utf16BE,
        _ => ByteOrderMark.None
    };

    private enum ByteOrderMark { None, Utf8, Utf16LE, Utf16BE, Utf32LE, Utf32BE }

    internal bool ConflictsWithDeclaration(string name) => ConflictsWithDeclaration(name, out _);

    internal bool ConflictsWithDeclaration(string name, out bool isSignature)
    {
        var mark = Mark;
        isSignature = false;
        if (mark == ByteOrderMark.None && prefixLength == 4)
        {
            // XML Appendix F standard no-BOM layouts only; absence of a mark is not evidence.
            mark = prefix switch
            {
                0x003C003F => ByteOrderMark.Utf16BE,
                0x3C003F00 => ByteOrderMark.Utf16LE,
                0x0000003C => ByteOrderMark.Utf32BE,
                0x3C000000 => ByteOrderMark.Utf32LE,
                _ => ByteOrderMark.None
            };
            isSignature = mark != ByteOrderMark.None;
        }
        // DeclarationError already applies the historical UTF-8 policy before this wide-only check.
        if (mark is ByteOrderMark.None or ByteOrderMark.Utf8) return false;

        // Longest admitted wide-policy alias; do not allocate a folded copy of unbounded names.
        if (name.Length > "iso_8859-1:1987".Length) return false;
        // Only finite, unambiguous aliases; unknown/provider-defined names stay native.
        // unicode/unicodeFFFE remain native until their decoder-switch semantics are qualified.
        if (name.Equals("utf-16", StringComparison.OrdinalIgnoreCase))
            return mark is not (ByteOrderMark.Utf16LE or ByteOrderMark.Utf16BE);
        if (name.Equals("utf-32", StringComparison.OrdinalIgnoreCase))
            return mark is not (ByteOrderMark.Utf32LE or ByteOrderMark.Utf32BE);
        string normalized = name.ToLowerInvariant();
        var declared = normalized switch
        {
            "utf-8" => ByteOrderMark.Utf8,
            "utf-16le" => ByteOrderMark.Utf16LE,
            "utf-16be" => ByteOrderMark.Utf16BE,
            "utf-32le" => ByteOrderMark.Utf32LE,
            "utf-32be" => ByteOrderMark.Utf32BE,
            _ => ByteOrderMark.None
        };
        if (declared != ByteOrderMark.None) return declared != mark;
        return normalized is "iso-8859-1" or "iso_8859-1" or "iso_8859-1:1987"
            or "latin1" or "l1" or "ibm819" or "cp819" or "csisolatin1"
            or "us-ascii" or "ascii" or "iso-8859-2" or "windows-1252" or "utf-7";
    }

    protected void Observe(ReadOnlySpan<byte> bytes)
    {
        foreach (byte value in bytes[..Math.Min(bytes.Length, 4 - prefixLength)])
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

    // Exact legal EncNames shared with the UTF-8 token declaration policy.
    internal static bool IsAsciiOrLatin1Encoding(ReadOnlySpan<char> name) =>
        name.Equals("US-ASCII", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("ASCII", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("ISO-8859-1", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("ISO_8859-1", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("latin1", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("l1", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("IBM819", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("CP819", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("csISOLatin1", StringComparison.OrdinalIgnoreCase);

    internal static bool ConflictsWithUtf8(string name)
    {
        // Deliberately finite: do not resolve untrusted names through encoding providers.
        // Unknown names and UTF-8 aliases retain native compatibility.
        if (IsAsciiOrLatin1Encoding(name.AsSpan())) return true;
        foreach (string conflict in ConflictingNames)
            if (name.Equals(conflict, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static readonly string[] ConflictingNames =
    [
        "iso_8859-1:1987",
        "utf-16", "utf-16le", "utf-16be", "unicode", "unicodeFFFE", "ucs-2", "iso-10646-ucs-2",
        "utf-32", "utf-32le", "utf-32be", "ucs-4", "iso-10646-ucs-4",
        "iso-8859-2", "windows-1252", "utf-7"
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
