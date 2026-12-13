namespace System.Text.Xml;

/// <summary>Opt-in XML Schema hexBinary scalar. Ordinary byte arrays keep their Base64 representation.</summary>
/// <remarks>The constructor borrows the supplied bytes. Keep them unchanged for the lifetime of the value.
/// Deserialization owns a new buffer. The default value represents zero bytes.</remarks>
public readonly struct XmlHexBinary : IEquatable<XmlHexBinary>
{
    /// <summary>Wraps a sequence of bytes without copying it.</summary>
    public XmlHexBinary(ReadOnlyMemory<byte> bytes) => Bytes = bytes;

    /// <summary>Gets the binary value.</summary>
    public ReadOnlyMemory<byte> Bytes { get; }

    /// <summary>Formats two uppercase hexadecimal digits per byte.</summary>
    public override string ToString() => Convert.ToHexString(Bytes.Span);

    /// <inheritdoc/>
    public bool Equals(XmlHexBinary other) => Bytes.Span.SequenceEqual(other.Bytes.Span);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is XmlHexBinary other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.AddBytes(Bytes.Span);
        return hash.ToHashCode();
    }

    /// <summary>Compares the byte sequences for equality.</summary>
    public static bool operator ==(XmlHexBinary left, XmlHexBinary right) => left.Equals(right);

    /// <summary>Compares the byte sequences for inequality.</summary>
    public static bool operator !=(XmlHexBinary left, XmlHexBinary right) => !left.Equals(right);
}
