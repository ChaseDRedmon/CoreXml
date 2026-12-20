using System.Buffers;
using System.Security.Cryptography;

namespace System.Text.Xml.Media.Imf;

/// <summary>
/// O(1)-heap streaming MXF / asset fixity verifier backed by <see cref="IncrementalHash"/> and pooled buffers.
/// Cryptographic defaults strictly enforce SHA-256, SHA-384, or SHA-512; optional legacy SHA-1 bit-rot checking
/// is isolated behind explicit opt-in flags and never grants XMLDSig trust.
/// </summary>
public static class ImfIntegrityVerifier
{
    private const string Sha1Uri = "http://www.w3.org/2000/09/xmldsig#sha1";
    private const string Sha256Uri = "http://www.w3.org/2001/04/xmlenc#sha256";
    private const string Sha384Uri = "http://www.w3.org/2001/04/xmldsig-more#sha384";
    private const string Sha512Uri = "http://www.w3.org/2001/04/xmlenc#sha512";

    /// <summary>Computes a streaming cryptographic fixity digest over <paramref name="stream"/> using O(1) heap memory.</summary>
    public static ImfDigestResult ComputeAssetDigest(
        Stream stream,
        ImfHashAlgorithm algorithm = ImfHashAlgorithm.Sha256,
        ImfOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ImfOptions opts = options ?? ImfOptions.Default;
        int bufSize = Math.Clamp(opts.HashBufferBytes, 4096, 16 * 1024 * 1024);

        using IncrementalHash hasher = IncrementalHash.CreateHash(ToHashAlgorithmName(algorithm));
        byte[] buffer = ArrayPool<byte>.Shared.Rent(bufSize);
        try
        {
            long totalBytes = 0;
            int read;
            while ((read = stream.Read(buffer, 0, bufSize)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                hasher.AppendData(buffer.AsSpan(0, read));
                totalBytes += read;
            }
            byte[] digest = hasher.GetHashAndReset();
            return new ImfDigestResult(algorithm, digest, Convert.ToBase64String(digest), totalBytes);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>Asynchronously computes a streaming cryptographic fixity digest over <paramref name="stream"/> using O(1) heap memory.</summary>
    public static async ValueTask<ImfDigestResult> ComputeAssetDigestAsync(
        Stream stream,
        ImfHashAlgorithm algorithm = ImfHashAlgorithm.Sha256,
        ImfOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ImfOptions opts = options ?? ImfOptions.Default;
        int bufSize = Math.Clamp(opts.HashBufferBytes, 4096, 16 * 1024 * 1024);

        using IncrementalHash hasher = IncrementalHash.CreateHash(ToHashAlgorithmName(algorithm));
        byte[] buffer = ArrayPool<byte>.Shared.Rent(bufSize);
        try
        {
            long totalBytes = 0;
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory(0, bufSize), cancellationToken).ConfigureAwait(false)) > 0)
            {
                hasher.AppendData(buffer.AsSpan(0, read));
                totalBytes += read;
            }
            byte[] digest = hasher.GetHashAndReset();
            return new ImfDigestResult(algorithm, digest, Convert.ToBase64String(digest), totalBytes);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>
    /// Isolated non-cryptographic legacy SHA-1 bit-rot check. Requires BOTH <paramref name="acknowledgeNonCryptographicUse"/>
    /// and <see cref="ImfOptions.AllowLegacySha1BitRotCheck"/> set to <see langword="true"/>.
    /// NEVER use this method for signature verification, authenticity, or security trust decisions.
    /// </summary>
    public static bool VerifyLegacySha1BitRotNonCryptographic(
        Stream stream,
        string expectedBase64Sha1,
        bool acknowledgeNonCryptographicUse,
        ImfOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedBase64Sha1);
        ImfOptions opts = options ?? ImfOptions.Default;

        if (!acknowledgeNonCryptographicUse || !opts.AllowLegacySha1BitRotCheck)
            throw new InvalidOperationException("Legacy SHA-1 bit-rot verification is disabled. Both acknowledgeNonCryptographicUse=true and ImfOptions.AllowLegacySha1BitRotCheck=true are required.");

        byte[] expectedBytes = Convert.FromBase64String(expectedBase64Sha1.Trim());
        int bufSize = Math.Clamp(opts.HashBufferBytes, 4096, 16 * 1024 * 1024);
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(bufSize);
        try
        {
            int read;
            while ((read = stream.Read(buffer, 0, bufSize)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                hasher.AppendData(buffer.AsSpan(0, read));
            }
            byte[] actual = hasher.GetHashAndReset();
            return CryptographicOperations.FixedTimeEquals(actual, expectedBytes);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>Verifies a single PKL asset under strict canonical IMP root path and symlink confinement.</summary>
    public static ImfAssetVerificationResult VerifyPackingListAsset(
        string impRootDirectory,
        ImfAssetMap assetMap,
        ImfPackingListAsset pklAsset,
        ImfOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(assetMap);
        ArgumentNullException.ThrowIfNull(pklAsset);
        ImfOptions opts = options ?? ImfOptions.Default;
        string rootWithSep = ImfPathConfinement.CanonicalizeRoot(impRootDirectory);

        ImfAssetEntry? entry = null;
        for (int i = 0; i < assetMap.Assets.Count; i++)
        {
            if (string.Equals(assetMap.Assets[i].Id, pklAsset.Id, StringComparison.Ordinal))
            {
                entry = assetMap.Assets[i];
                break;
            }
        }
        if (entry is null || entry.Chunks.Count == 0)
            return new ImfAssetVerificationResult(pklAsset.Id, false, false, "IMF_ASSET_MISSING_FROM_ASSETMAP", 0, pklAsset.HashBase64, null);

        string resolvedPath = ImfPathConfinement.ResolveUnderCanonicalRoot(rootWithSep, entry.Chunks[0].Path);
        if (!File.Exists(resolvedPath))
            return new ImfAssetVerificationResult(pklAsset.Id, false, false, "IMF_ASSET_FILE_NOT_FOUND", 0, pklAsset.HashBase64, null);

        bool isLegacySha1 = string.Equals(pklAsset.HashAlgorithmUri, Sha1Uri, StringComparison.OrdinalIgnoreCase);
        if (isLegacySha1)
        {
            if (!opts.AllowLegacySha1BitRotCheck)
                return new ImfAssetVerificationResult(pklAsset.Id, false, true, "IMF_SHA1_REJECTED_BY_DEFAULT", 0, pklAsset.HashBase64, null);

            using FileStream fsLegacy = new(resolvedPath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1, FileOptions.SequentialScan);
            bool ok = VerifyLegacySha1BitRotNonCryptographic(fsLegacy, pklAsset.HashBase64, acknowledgeNonCryptographicUse: true, opts, cancellationToken);
            return new ImfAssetVerificationResult(pklAsset.Id, ok, true, ok ? null : "IMF_HASH_MISMATCH", fsLegacy.Length, pklAsset.HashBase64, null);
        }

        if (!TryParseCryptoAlgorithm(pklAsset.HashAlgorithmUri, out ImfHashAlgorithm alg))
            return new ImfAssetVerificationResult(pklAsset.Id, false, false, "IMF_UNSUPPORTED_HASH_ALGORITHM", 0, pklAsset.HashBase64, null);

        using FileStream fs = new(resolvedPath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1, FileOptions.SequentialScan);
        ImfDigestResult digest = ComputeAssetDigest(fs, alg, opts, cancellationToken);
        if (pklAsset.Size >= 0 && digest.BytesHashed != pklAsset.Size)
            return new ImfAssetVerificationResult(pklAsset.Id, false, false, "IMF_SIZE_MISMATCH", digest.BytesHashed, pklAsset.HashBase64, digest.Base64Digest);

        byte[] expected = Convert.FromBase64String(pklAsset.HashBase64.Trim());
        bool match = CryptographicOperations.FixedTimeEquals(digest.Digest.Span, expected);
        return new ImfAssetVerificationResult(pklAsset.Id, match, false, match ? null : "IMF_HASH_MISMATCH", digest.BytesHashed, pklAsset.HashBase64, digest.Base64Digest);
    }

    /// <summary>Verifies all assets listed in a Packing List under strict canonical IMP root confinement.</summary>
    public static ImfPackageVerificationReport VerifyPackingList(
        string impRootDirectory,
        ImfAssetMap assetMap,
        ImfPackingList pkl,
        ImfOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(assetMap);
        ArgumentNullException.ThrowIfNull(pkl);

        var results = new List<ImfAssetVerificationResult>(pkl.Assets.Count);
        for (int i = 0; i < pkl.Assets.Count; i++)
            results.Add(VerifyPackingListAsset(impRootDirectory, assetMap, pkl.Assets[i], options, cancellationToken));

        return new ImfPackageVerificationReport(pkl.Id, results);
    }

    private static HashAlgorithmName ToHashAlgorithmName(ImfHashAlgorithm algorithm) => algorithm switch
    {
        ImfHashAlgorithm.Sha256 => HashAlgorithmName.SHA256,
        ImfHashAlgorithm.Sha384 => HashAlgorithmName.SHA384,
        ImfHashAlgorithm.Sha512 => HashAlgorithmName.SHA512,
        _ => throw new ArgumentOutOfRangeException(nameof(algorithm), "Unsupported IMF cryptographic hash algorithm."),
    };

    private static bool TryParseCryptoAlgorithm(string uri, out ImfHashAlgorithm algorithm)
    {
        if (string.Equals(uri, Sha256Uri, StringComparison.OrdinalIgnoreCase))
        {
            algorithm = ImfHashAlgorithm.Sha256;
            return true;
        }
        if (string.Equals(uri, Sha384Uri, StringComparison.OrdinalIgnoreCase))
        {
            algorithm = ImfHashAlgorithm.Sha384;
            return true;
        }
        if (string.Equals(uri, Sha512Uri, StringComparison.OrdinalIgnoreCase))
        {
            algorithm = ImfHashAlgorithm.Sha512;
            return true;
        }
        algorithm = default;
        return false;
    }
}
