using System.IO.Compression;
using System.Security.Cryptography;

namespace CoreXml.Compression;

/// <summary>A private copy of a raw HTTP dictionary or a trained service dictionary.</summary>
/// <remarks>
/// Never train or distribute across trust boundaries. The two formats use different protocols.
/// <b>BREACH / CRIME warning:</b> Do not compress attacker-controlled text together with secrets,
/// session tokens, authentication cookies, or sensitive ePHI in the same TLS response or encrypted frame.
/// </remarks>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1711",
    Justification = "Dictionary is the RFC 8878 term for compression data and matches System.IO.Compression.ZstandardDictionary.")]
public sealed class ZstdXmlDictionary
{
    private readonly byte[] _bytes;
    private readonly byte[]? _header;

    private ZstdXmlDictionary(byte[] bytes, string? id)
    {
        _bytes = bytes;
        Id = id;
        if (id is not null) return;
        // RFC 9842 section 5, a single skippable frame before the entire stream.
        _header = new byte[40];
        ReadOnlySpan<byte> magic = [0x5e, 0x2a, 0x4d, 0x18, 0x20, 0, 0, 0];
        magic.CopyTo(_header);
        SHA256.HashData(bytes, _header.AsSpan(8));
        AvailableDictionary = ":" + Convert.ToBase64String(_header.AsSpan(8)) + ":";
    }

    /// <summary>Gets the out-of-band service identifier, or null for a raw HTTP dictionary.</summary>
    public string? Id { get; }

    /// <summary>Gets the RFC 9842 Available-Dictionary field value, or null for a trained service dictionary.</summary>
    public string? AvailableDictionary { get; }

    /// <summary>Gets the size in bytes of the uncompressed dictionary.</summary>
    public int Length => _bytes.Length;

    /// <summary>Returns a copy for a peer that has been authorized to use this dictionary.</summary>
    public byte[] Export() => (byte[])_bytes.Clone();

    /// <summary>Creates a raw dictionary for HTTP dcz, from 8 bytes to 4 MiB inclusive.</summary>
    public static ZstdXmlDictionary ForHttp(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length is < 8 or > DirectoryFrame.Limit)
            throw new ArgumentOutOfRangeException(nameof(bytes));
        // Native auto-detection must never interpret a raw body as a trained dictionary.
        ReadOnlySpan<byte> trainedMagic = [0x37, 0xa4, 0x30, 0xec];
        if (bytes.StartsWith(trainedMagic))
            throw new ArgumentException("A formatted Zstandard dictionary cannot be used as a raw HTTP dictionary.", nameof(bytes));
        return new(bytes.ToArray(), null);
    }

    /// <summary>Trains a 32–64 KiB dictionary from concatenated entry samples for a private service protocol.</summary>
    /// <remarks>The returned dictionary may be smaller than the specified capacity.</remarks>
    public static ZstdXmlDictionary Train(string id, ReadOnlySpan<byte> samples, ReadOnlySpan<int> sampleSizes,
        int capacity = 32 * 1024)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (capacity is < 32768 or > 65536) throw new ArgumentOutOfRangeException(nameof(capacity));
        long length = 0;
        foreach (int size in sampleSizes)
        {
            if (size <= 0) throw new ArgumentOutOfRangeException(nameof(sampleSizes));
            length += size;
        }
        if (sampleSizes.IsEmpty || length != samples.Length)
            throw new ArgumentException("Provide one positive length per sample with the exact total size.", nameof(sampleSizes));
        return new(ZstandardDictionary.Train(samples, sampleSizes, capacity), id);
    }

    internal ReadOnlyMemory<byte> Header => _header;
    internal ZstandardDictionary Create() => ZstandardDictionary.Create(_bytes);
}
