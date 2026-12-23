using System.Security.Cryptography;
using CoreXml.Cryptography;
using CoreXml.Internal;

namespace CoreXml.Iso20022;

/// <summary>
/// ISO 20022 Local Authentication (LAU) helper backed by <see cref="XmlHmacLauAuthenticator"/>.
/// Defaults to HMAC-SHA256 (with opt-in HMAC-SHA384/512), enforces strict UTF-8 without BOM,
/// minimum key length equal to the digest size, and constant-time tag comparison.
/// Legacy algorithms (SHA-1, HMAC-SHA1, MD5) are permanently rejected fail-closed.
/// </summary>
public static class Iso20022LauAuthenticator
{
    /// <summary>Returns the required tag length and minimum key length in bytes for <paramref name="algorithm"/>.</summary>
    public static int GetTagByteLength(XmlHmacAlgorithm algorithm = XmlHmacAlgorithm.HmacSha256) =>
        XmlHmacLauAuthenticator.GetTagByteLength(algorithm);

    /// <summary>Computes an HMAC-SHA256/384/512 LAU tag over exact UTF-8 envelope bytes (rejecting BOM and non-UTF-8 declarations).</summary>
    public static byte[] ComputeExactMac(
        ReadOnlySpan<byte> utf8Envelope,
        ReadOnlySpan<byte> key,
        XmlHmacAlgorithm algorithm = XmlHmacAlgorithm.HmacSha256)
    {
        Iso20022Utf8Guard.EnsureValidPreamble(utf8Envelope);
        return XmlHmacLauAuthenticator.ComputeMac(utf8Envelope, key, algorithm);
    }

    /// <summary>Computes a Base64-encoded HMAC-SHA256/384/512 LAU tag over exact UTF-8 envelope bytes.</summary>
    public static string ComputeExactMacBase64(
        ReadOnlySpan<byte> utf8Envelope,
        ReadOnlySpan<byte> key,
        XmlHmacAlgorithm algorithm = XmlHmacAlgorithm.HmacSha256) =>
        Convert.ToBase64String(ComputeExactMac(utf8Envelope, key, algorithm));

    /// <summary>Verifies an HMAC-SHA256/384/512 LAU tag over exact UTF-8 envelope bytes in constant time.</summary>
    public static bool VerifyExactMac(
        ReadOnlySpan<byte> utf8Envelope,
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> expectedMac,
        XmlHmacAlgorithm algorithm = XmlHmacAlgorithm.HmacSha256)
    {
        Iso20022Utf8Guard.EnsureValidPreamble(utf8Envelope);
        return XmlHmacLauAuthenticator.VerifyMac(utf8Envelope, key, expectedMac, algorithm);
    }

    /// <summary>Verifies an HMAC LAU tag over exact UTF-8 envelope bytes using an allowlisted W3C algorithm URI (rejecting SHA-1/MD5 fail-closed).</summary>
    public static bool VerifyExactMac(
        ReadOnlySpan<byte> utf8Envelope,
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> expectedMac,
        string algorithmUri)
    {
        ArgumentNullException.ThrowIfNull(algorithmUri);
        Iso20022Utf8Guard.EnsureValidPreamble(utf8Envelope);
        if (!XmlSecurityAlgorithmUris.TryParseHmacAlgorithm(algorithmUri, out XmlHmacAlgorithm algorithm))
        {
            throw new Iso20022ValidationException(
                Iso20022ErrorCode.WeakAlgorithmRejected,
                "HMAC LAU algorithm URI is not in the secure allowlist (SHA-1, HMAC-SHA1, and MD5 are permanently rejected).");
        }
        return XmlHmacLauAuthenticator.VerifyMac(utf8Envelope, key, expectedMac, algorithm);
    }

    /// <summary>Verifies a Base64-encoded HMAC-SHA256/384/512 LAU tag over exact UTF-8 envelope bytes in constant time.</summary>
    public static bool VerifyExactMacBase64(
        ReadOnlySpan<byte> utf8Envelope,
        ReadOnlySpan<byte> key,
        ReadOnlySpan<char> expectedMacBase64,
        XmlHmacAlgorithm algorithm = XmlHmacAlgorithm.HmacSha256)
    {
        Iso20022Utf8Guard.EnsureValidPreamble(utf8Envelope);
        StackBuffer64<byte> decodedStorage = default;
        Span<byte> decoded = decodedStorage.AsSpan();
        try
        {
            if (!Convert.TryFromBase64Chars(expectedMacBase64, decoded, out int bytesWritten))
                return false;
            return XmlHmacLauAuthenticator.VerifyMac(utf8Envelope, key, decoded[..bytesWritten], algorithm);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(decoded);
        }
    }

    /// <summary>Computes an HMAC-SHA256/384/512 LAU tag over canonicalized UTF-8 envelope bytes.</summary>
    public static byte[] ComputeCanonicalMac(
        ReadOnlySpan<byte> utf8Envelope,
        ReadOnlySpan<byte> key,
        XmlHmacAlgorithm algorithm = XmlHmacAlgorithm.HmacSha256,
        XmlCanonicalizationAlgorithm canonicalizationAlgorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
        CancellationToken cancellationToken = default)
    {
        Iso20022Utf8Guard.EnsureValidPreamble(utf8Envelope);
        var options = new XmlCanonicalizationOptions { Algorithm = canonicalizationAlgorithm };
        return XmlHmacLauAuthenticator.ComputeCanonicalMac(utf8Envelope, key, algorithm, options, cancellationToken);
    }

    /// <summary>Computes a Base64-encoded HMAC-SHA256/384/512 LAU tag over canonicalized UTF-8 envelope bytes.</summary>
    public static string ComputeCanonicalMacBase64(
        ReadOnlySpan<byte> utf8Envelope,
        ReadOnlySpan<byte> key,
        XmlHmacAlgorithm algorithm = XmlHmacAlgorithm.HmacSha256,
        XmlCanonicalizationAlgorithm canonicalizationAlgorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
        CancellationToken cancellationToken = default) =>
        Convert.ToBase64String(ComputeCanonicalMac(utf8Envelope, key, algorithm, canonicalizationAlgorithm, cancellationToken));

    /// <summary>Verifies an HMAC-SHA256/384/512 LAU tag over canonicalized UTF-8 envelope bytes in constant time.</summary>
    public static bool VerifyCanonicalMac(
        ReadOnlySpan<byte> utf8Envelope,
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> expectedMac,
        XmlHmacAlgorithm algorithm = XmlHmacAlgorithm.HmacSha256,
        XmlCanonicalizationAlgorithm canonicalizationAlgorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
        CancellationToken cancellationToken = default)
    {
        Iso20022Utf8Guard.EnsureValidPreamble(utf8Envelope);
        var options = new XmlCanonicalizationOptions { Algorithm = canonicalizationAlgorithm };
        return XmlHmacLauAuthenticator.VerifyCanonicalMac(utf8Envelope, key, expectedMac, algorithm, options, cancellationToken);
    }

    /// <summary>Verifies an HMAC LAU tag over canonicalized UTF-8 envelope bytes using an allowlisted W3C algorithm URI (rejecting SHA-1/MD5 fail-closed).</summary>
    public static bool VerifyCanonicalMac(
        ReadOnlySpan<byte> utf8Envelope,
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> expectedMac,
        string algorithmUri,
        XmlCanonicalizationAlgorithm canonicalizationAlgorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(algorithmUri);
        Iso20022Utf8Guard.EnsureValidPreamble(utf8Envelope);
        if (!XmlSecurityAlgorithmUris.TryParseHmacAlgorithm(algorithmUri, out XmlHmacAlgorithm algorithm))
        {
            throw new Iso20022ValidationException(
                Iso20022ErrorCode.WeakAlgorithmRejected,
                "HMAC LAU algorithm URI is not in the secure allowlist (SHA-1, HMAC-SHA1, and MD5 are permanently rejected).");
        }
        var options = new XmlCanonicalizationOptions { Algorithm = canonicalizationAlgorithm };
        return XmlHmacLauAuthenticator.VerifyCanonicalMac(utf8Envelope, key, expectedMac, algorithm, options, cancellationToken);
    }

    /// <summary>Verifies a Base64-encoded HMAC-SHA256/384/512 LAU tag over canonicalized UTF-8 envelope bytes in constant time.</summary>
    public static bool VerifyCanonicalMacBase64(
        ReadOnlySpan<byte> utf8Envelope,
        ReadOnlySpan<byte> key,
        ReadOnlySpan<char> expectedMacBase64,
        XmlHmacAlgorithm algorithm = XmlHmacAlgorithm.HmacSha256,
        XmlCanonicalizationAlgorithm canonicalizationAlgorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
        CancellationToken cancellationToken = default)
    {
        Iso20022Utf8Guard.EnsureValidPreamble(utf8Envelope);
        StackBuffer64<byte> decodedStorage = default;
        Span<byte> decoded = decodedStorage.AsSpan();
        try
        {
            if (!Convert.TryFromBase64Chars(expectedMacBase64, decoded, out int bytesWritten))
                return false;
            var options = new XmlCanonicalizationOptions { Algorithm = canonicalizationAlgorithm };
            return XmlHmacLauAuthenticator.VerifyCanonicalMac(utf8Envelope, key, decoded[..bytesWritten], algorithm, options, cancellationToken);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(decoded);
        }
    }
}
