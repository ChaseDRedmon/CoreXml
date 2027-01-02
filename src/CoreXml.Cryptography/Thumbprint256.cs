using System.Runtime.CompilerServices;
using System.Security.Cryptography;

namespace CoreXml.Cryptography;

/// <summary>
/// Allocation-free 32-byte SHA-256 certificate thumbprint cache key with randomized hash code.
/// </summary>
internal readonly struct Thumbprint256 : IEquatable<Thumbprint256>
{
    [InlineArray(SHA256.HashSizeInBytes)]
    private struct Bytes32
    {
        private byte _element0;
    }

    private readonly Bytes32 _bytes;

    private Thumbprint256(Bytes32 bytes) => _bytes = bytes;

    internal static Thumbprint256 Compute(ReadOnlySpan<byte> data)
    {
        Bytes32 storage = default;
        SHA256.HashData(data, storage);
        return new Thumbprint256(storage);
    }

    public bool Equals(Thumbprint256 other)
    {
        ReadOnlySpan<byte> self = _bytes;
        ReadOnlySpan<byte> target = other._bytes;
        return self.SequenceEqual(target);
    }

    public override bool Equals(object? obj) =>
        obj is Thumbprint256 other && Equals(other);

    public override int GetHashCode()
    {
        ReadOnlySpan<byte> self = _bytes;
        HashCode hc = default;
        hc.AddBytes(self);
        return hc.ToHashCode();
    }

    public static bool operator ==(Thumbprint256 left, Thumbprint256 right) => left.Equals(right);

    public static bool operator !=(Thumbprint256 left, Thumbprint256 right) => !left.Equals(right);
}
