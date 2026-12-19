using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;

namespace System.Text.Xml.Cryptography;

/// <summary>
/// Opt-in HMAC-SHA256/384/512 Local Authentication (LAU) helper for raw bytes and canonicalized UTF-8 XML.
/// Enforces minimum key length equal to the hash output length and constant-time tag verification.
/// </summary>
public static class XmlHmacLauAuthenticator
{
    /// <summary>Returns the exact MAC tag and minimum key length in bytes for <paramref name="algorithm"/>.</summary>
    public static int GetTagByteLength(XmlHmacAlgorithm algorithm) => algorithm switch
    {
        XmlHmacAlgorithm.HmacSha256 => SHA256.HashSizeInBytes,
        XmlHmacAlgorithm.HmacSha384 => SHA384.HashSizeInBytes,
        XmlHmacAlgorithm.HmacSha512 => SHA512.HashSizeInBytes,
        _ => throw new ArgumentOutOfRangeException(nameof(algorithm)),
    };

    /// <summary>Computes an HMAC-SHA256/384/512 authentication tag over <paramref name="data"/>.</summary>
    public static byte[] ComputeMac(
        ReadOnlySpan<byte> data,
        ReadOnlySpan<byte> key,
        XmlHmacAlgorithm algorithm = XmlHmacAlgorithm.HmacSha256)
    {
        int tagLen = ValidateKeyAndGetLength(key, algorithm);
        byte[] tag = new byte[tagLen];
        ComputeRawMacCore(data, key, algorithm, tag);
        return tag;
    }

    /// <summary>Attempts to compute an HMAC-SHA256/384/512 tag over <paramref name="data"/> directly into <paramref name="destination"/>.</summary>
    public static bool TryComputeMac(
        ReadOnlySpan<byte> data,
        ReadOnlySpan<byte> key,
        Span<byte> destination,
        out int bytesWritten,
        XmlHmacAlgorithm algorithm = XmlHmacAlgorithm.HmacSha256)
    {
        int tagLen = ValidateKeyAndGetLength(key, algorithm);
        if (destination.Length < tagLen)
        {
            bytesWritten = 0;
            return false;
        }

        ComputeRawMacCore(data, key, algorithm, destination);
        bytesWritten = tagLen;
        return true;
    }

    /// <summary>Verifies an HMAC-SHA256/384/512 tag over <paramref name="data"/> in constant time, rejecting truncated, extended, or mismatched tags.</summary>
    public static bool VerifyMac(
        ReadOnlySpan<byte> data,
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> expectedMac,
        XmlHmacAlgorithm algorithm = XmlHmacAlgorithm.HmacSha256)
    {
        int tagLen = ValidateKeyAndGetLength(key, algorithm);
        if (expectedMac.Length != tagLen)
            return false;

        Span<byte> computed = stackalloc byte[64];
        Span<byte> tagSlice = computed[..tagLen];
        try
        {
            ComputeRawMacCore(data, key, algorithm, tagSlice);
            return CryptographicOperations.FixedTimeEquals(tagSlice, expectedMac);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(computed);
        }
    }

    /// <summary>Verifies an HMAC tag using an allowlisted W3C HMAC algorithm URI (rejects SHA-1 and MD5 fail-closed).</summary>
    public static bool VerifyMac(
        ReadOnlySpan<byte> data,
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> expectedMac,
        string algorithmUri)
    {
        if (!XmlSecurityAlgorithmUris.TryParseHmacAlgorithm(algorithmUri, out XmlHmacAlgorithm algorithm))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_HMAC_ALG");

        return VerifyMac(data, key, expectedMac, algorithm);
    }

    /// <summary>
    /// Streams canonicalized UTF-8 XML directly into an HMAC-SHA256/384/512 authenticator (zero complete canonical buffer)
    /// and returns the authentication tag.
    /// </summary>
    public static byte[] ComputeCanonicalMac(
        ReadOnlySpan<byte> utf8Xml,
        ReadOnlySpan<byte> key,
        XmlHmacAlgorithm algorithm = XmlHmacAlgorithm.HmacSha256,
        XmlCanonicalizationOptions? canonicalizationOptions = null,
        CancellationToken cancellationToken = default)
    {
        int tagLen = ValidateKeyAndGetLength(key, algorithm);
        byte[] tag = new byte[tagLen];
        ComputeCanonicalMacCore(utf8Xml, key, algorithm, canonicalizationOptions, tag, cancellationToken);
        return tag;
    }

    /// <summary>Verifies an HMAC-SHA256/384/512 tag over canonicalized UTF-8 XML in constant time.</summary>
    public static bool VerifyCanonicalMac(
        ReadOnlySpan<byte> utf8Xml,
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> expectedMac,
        XmlHmacAlgorithm algorithm = XmlHmacAlgorithm.HmacSha256,
        XmlCanonicalizationOptions? canonicalizationOptions = null,
        CancellationToken cancellationToken = default)
    {
        int tagLen = ValidateKeyAndGetLength(key, algorithm);
        if (expectedMac.Length != tagLen)
            return false;

        Span<byte> computed = stackalloc byte[64];
        Span<byte> tagSlice = computed[..tagLen];
        try
        {
            ComputeCanonicalMacCore(utf8Xml, key, algorithm, canonicalizationOptions, tagSlice, cancellationToken);
            return CryptographicOperations.FixedTimeEquals(tagSlice, expectedMac);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(computed);
        }
    }

    /// <summary>Verifies an HMAC tag over canonicalized UTF-8 XML using an allowlisted W3C HMAC algorithm URI (rejects SHA-1 and MD5 fail-closed).</summary>
    public static bool VerifyCanonicalMac(
        ReadOnlySpan<byte> utf8Xml,
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> expectedMac,
        string algorithmUri,
        XmlCanonicalizationOptions? canonicalizationOptions = null,
        CancellationToken cancellationToken = default)
    {
        if (!XmlSecurityAlgorithmUris.TryParseHmacAlgorithm(algorithmUri, out XmlHmacAlgorithm algorithm))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_HMAC_ALG");

        return VerifyCanonicalMac(utf8Xml, key, expectedMac, algorithm, canonicalizationOptions, cancellationToken);
    }

    private static int ValidateKeyAndGetLength(ReadOnlySpan<byte> key, XmlHmacAlgorithm algorithm)
    {
        int minBytes = GetTagByteLength(algorithm);
        if (key.IsEmpty)
            throw new ArgumentException("HMAC key cannot be empty.", nameof(key));
        if (key.Length < minBytes)
            throw new ArgumentException(string.Create(CultureInfo.InvariantCulture, $"HMAC key must be at least {minBytes} bytes for {algorithm}."), nameof(key));
        return minBytes;
    }

    private static HashAlgorithmName GetHashAlgorithmName(XmlHmacAlgorithm algorithm) => algorithm switch
    {
        XmlHmacAlgorithm.HmacSha256 => HashAlgorithmName.SHA256,
        XmlHmacAlgorithm.HmacSha384 => HashAlgorithmName.SHA384,
        XmlHmacAlgorithm.HmacSha512 => HashAlgorithmName.SHA512,
        _ => throw new ArgumentOutOfRangeException(nameof(algorithm)),
    };

    private static void ComputeRawMacCore(ReadOnlySpan<byte> data, ReadOnlySpan<byte> key, XmlHmacAlgorithm algorithm, Span<byte> destination)
    {
        _ = algorithm switch
        {
            XmlHmacAlgorithm.HmacSha256 => HMACSHA256.HashData(key, data, destination),
            XmlHmacAlgorithm.HmacSha384 => HMACSHA384.HashData(key, data, destination),
            XmlHmacAlgorithm.HmacSha512 => HMACSHA512.HashData(key, data, destination),
            _ => throw new ArgumentOutOfRangeException(nameof(algorithm)),
        };
    }

    private static void ComputeCanonicalMacCore(
        ReadOnlySpan<byte> utf8Xml,
        ReadOnlySpan<byte> key,
        XmlHmacAlgorithm algorithm,
        XmlCanonicalizationOptions? canonicalizationOptions,
        Span<byte> destination,
        CancellationToken cancellationToken)
    {
        HashAlgorithmName hashName = GetHashAlgorithmName(algorithm);
        using IncrementalHash hmac = IncrementalHash.CreateHMAC(hashName, key);
        var sink = new IncrementalHashBufferWriter(hmac);
        try
        {
            _ = Utf8Canonicalizer.Canonicalize(utf8Xml, sink, canonicalizationOptions, cancellationToken);
            _ = hmac.GetHashAndReset(destination);
        }
        finally
        {
            sink.Clear();
        }
    }

    private sealed class IncrementalHashBufferWriter(IncrementalHash hash) : IBufferWriter<byte>
    {
        private byte[]? _scratch = ArrayPool<byte>.Shared.Rent(4096);

        public void Advance(int count)
        {
            if (count > 0)
                hash.AppendData(_scratch.AsSpan(0, count));
        }

        public Memory<byte> GetMemory(int sizeHint = 0) => EnsureCapacity(sizeHint);

        public Span<byte> GetSpan(int sizeHint = 0) => EnsureCapacity(sizeHint);

        private byte[] EnsureCapacity(int sizeHint)
        {
            byte[]? current = _scratch;
            if (current is null || sizeHint > current.Length)
            {
                _scratch = null;
                if (current is not null)
                {
                    CryptographicOperations.ZeroMemory(current);
                    ArrayPool<byte>.Shared.Return(current);
                }
                current = ArrayPool<byte>.Shared.Rent(sizeHint);
                _scratch = current;
            }
            return current;
        }

        public void Clear()
        {
            byte[]? current = _scratch;
            _scratch = null;
            if (current is not null)
            {
                CryptographicOperations.ZeroMemory(current);
                ArrayPool<byte>.Shared.Return(current);
            }
        }
    }
}
