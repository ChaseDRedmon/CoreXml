using System.Collections.Immutable;
using System.Security.Cryptography;

namespace System.Text.Xml.Cryptography.Legacy;

/// <summary>
/// Legacy XMLDSig <c>SHA-1</c> digest provider backed exclusively by BCL <see cref="SHA1"/> and <see cref="IncrementalHash"/>.
/// Quarantined inside <c>System.Text.Xml.Cryptography.Legacy</c>; tagged <see cref="XmlAlgorithmSecurityTier.LegacyCompat"/>.
/// </summary>
[XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Evicted, XmlAlgorithmSecurityTier.LegacyCompat, Reason = "Evicted legacy SHA-1 digest provider quarantined for explicit partner interoperability.")]
public sealed class XmlLegacySha1DigestProvider : IXmlDigestAlgorithmProvider
{
    private const int Sha1DigestBytes = 20;

    private readonly ImmutableArray<XmlAlgorithmUri> _supported =
        [new XmlAlgorithmUri(XmlLegacyAlgorithmUris.Sha1, XmlAlgorithmSecurityTier.LegacyCompat, XmlCryptoLifecycleStage.Evicted)];

    /// <summary>Gets the singleton <c>SHA-1</c> digest provider.</summary>
    public static XmlLegacySha1DigestProvider Instance { get; } = new();

    private XmlLegacySha1DigestProvider()
    {
    }

    /// <inheritdoc/>
    public IReadOnlyList<XmlAlgorithmUri> SupportedAlgorithms => _supported;

    /// <inheritdoc/>
    public bool Supports(string algorithmUri) =>
        string.Equals(algorithmUri, XmlLegacyAlgorithmUris.Sha1, StringComparison.Ordinal);

    /// <inheritdoc/>
    public int GetDigestByteLength(string algorithmUri) =>
        Supports(algorithmUri)
            ? Sha1DigestBytes
            : throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_DIGEST_ALG", "Unsupported digest algorithm URI.");

    /// <inheritdoc/>
    public IncrementalHash CreateIncrementalHash(string algorithmUri) =>
        Supports(algorithmUri)
            ? IncrementalHash.CreateHash(HashAlgorithmName.SHA1)
            : throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_DIGEST_ALG", "Unsupported digest algorithm URI.");

    /// <inheritdoc/>
    public bool TryComputeHash(string algorithmUri, ReadOnlySpan<byte> data, Span<byte> destination, out int bytesWritten)
    {
        if (!Supports(algorithmUri) || destination.Length < Sha1DigestBytes)
        {
            bytesWritten = 0;
            return false;
        }
#pragma warning disable CA5350 // Quarantined, explicitly opt-in legacy SHA-1 digest provider for Carequality/TEFCA interop.
        return SHA1.TryHashData(data, destination, out bytesWritten);
#pragma warning restore CA5350
    }
}
