using System.Buffers;
using System.Security.Cryptography;
using CoreXml.Cryptography;

namespace CoreXml.Media.Imf;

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
        cancellationToken.ThrowIfCancellationRequested();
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
            CoreXml.Internal.ZeroingArrayPool.Return(buffer);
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
        cancellationToken.ThrowIfCancellationRequested();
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
            CoreXml.Internal.ZeroingArrayPool.Return(buffer);
        }
    }

    /// <summary>
    /// Isolated non-cryptographic legacy SHA-1 bit-rot check. Requires BOTH <paramref name="acknowledgeNonCryptographicUse"/>
    /// and <see cref="ImfOptions.AllowLegacySha1BitRotCheck"/> set to <see langword="true"/>.
    /// NEVER use this method for signature verification, authenticity, or security trust decisions.
    /// </summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Evicted, XmlAlgorithmSecurityTier.LegacyCompat, Reason = "Non-cryptographic SHA-1 bit-rot checksum compatibility only; never use for cryptographic authenticity.")]
    public static bool VerifyLegacySha1BitRotNonCryptographic(
        Stream stream,
        string expectedBase64Sha1,
        bool acknowledgeNonCryptographicUse,
        ImfOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedBase64Sha1);
        cancellationToken.ThrowIfCancellationRequested();
        ImfOptions opts = options ?? ImfOptions.Default;

        if (!acknowledgeNonCryptographicUse || !opts.AllowLegacySha1BitRotCheck)
            throw new InvalidOperationException("Legacy SHA-1 bit-rot verification is disabled. Both acknowledgeNonCryptographicUse=true and ImfOptions.AllowLegacySha1BitRotCheck=true are required.");

        byte[] expectedBytes;
        try
        {
            expectedBytes = Convert.FromBase64String(expectedBase64Sha1.Trim());
        }
        catch (FormatException)
        {
            throw new ImfException("IMF_INVALID_HASH_BASE64", "Expected SHA-1 digest is not valid Base64.");
        }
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
            CoreXml.Internal.ZeroingArrayPool.Return(buffer);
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
        cancellationToken.ThrowIfCancellationRequested();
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

        // Confine every chunk path before opening any file (open once inside FeedChunks without File.Exists TOCTOU).
        string[] resolvedPaths = new string[entry.Chunks.Count];
        for (int c = 0; c < entry.Chunks.Count; c++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ImfChunk chunk = entry.Chunks[c];
            if (chunk.Offset < 0 || chunk.Length < 0)
                return new ImfAssetVerificationResult(pklAsset.Id, false, false, "IMF_INVALID_CHUNK_RANGE", 0, pklAsset.HashBase64, null);
            resolvedPaths[c] = ImfPathConfinement.ResolveUnderCanonicalRoot(rootWithSep, chunk.Path);
        }

        byte[] expected;
        bool isLegacySha1 = string.Equals(pklAsset.HashAlgorithmUri, Sha1Uri, StringComparison.OrdinalIgnoreCase);
        try
        {
            expected = Convert.FromBase64String(pklAsset.HashBase64.Trim());
        }
        catch (FormatException)
        {
            return new ImfAssetVerificationResult(pklAsset.Id, false, isLegacySha1, "IMF_INVALID_HASH_BASE64", 0, pklAsset.HashBase64, null);
        }

        int bufSize = Math.Clamp(opts.HashBufferBytes, 4096, 16 * 1024 * 1024);
        if (isLegacySha1)
        {
            if (!opts.AllowLegacySha1BitRotCheck)
                return new ImfAssetVerificationResult(pklAsset.Id, false, true, "IMF_SHA1_REJECTED_BY_DEFAULT", 0, pklAsset.HashBase64, null);

#pragma warning disable CA5350 // Explicitly isolated opt-in non-cryptographic SHA-1 bit-rot verification.
            using var legacyHasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
#pragma warning restore CA5350
            long legacyBytes;
            bool legacyShortRead;
            try
            {
                legacyBytes = FeedChunks(resolvedPaths, entry.Chunks, legacyHasher, bufSize, out legacyShortRead, cancellationToken);
            }
            catch (FileNotFoundException)
            {
                return new ImfAssetVerificationResult(pklAsset.Id, false, true, "IMF_ASSET_FILE_NOT_FOUND", 0, pklAsset.HashBase64, null);
            }
            catch (DirectoryNotFoundException)
            {
                return new ImfAssetVerificationResult(pklAsset.Id, false, true, "IMF_ASSET_FILE_NOT_FOUND", 0, pklAsset.HashBase64, null);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new ImfAssetVerificationResult(pklAsset.Id, false, true, "IMF_ASSET_IO_ERROR", 0, pklAsset.HashBase64, null);
            }

            if (legacyShortRead || (pklAsset.Size >= 0 && legacyBytes != pklAsset.Size))
                return new ImfAssetVerificationResult(pklAsset.Id, false, true, "IMF_SIZE_MISMATCH", legacyBytes, pklAsset.HashBase64, null);

            byte[] legacyActual = legacyHasher.GetHashAndReset();
            bool ok = CryptographicOperations.FixedTimeEquals(legacyActual, expected);
            return new ImfAssetVerificationResult(pklAsset.Id, ok, true, ok ? null : "IMF_HASH_MISMATCH", legacyBytes, pklAsset.HashBase64, Convert.ToBase64String(legacyActual));
        }

        if (!TryParseCryptoAlgorithm(pklAsset.HashAlgorithmUri, out ImfHashAlgorithm alg))
            return new ImfAssetVerificationResult(pklAsset.Id, false, false, "IMF_UNSUPPORTED_HASH_ALGORITHM", 0, pklAsset.HashBase64, null);

        using IncrementalHash hasher = IncrementalHash.CreateHash(ToHashAlgorithmName(alg));
        long totalBytes;
        bool shortRead;
        try
        {
            totalBytes = FeedChunks(resolvedPaths, entry.Chunks, hasher, bufSize, out shortRead, cancellationToken);
        }
        catch (FileNotFoundException)
        {
            return new ImfAssetVerificationResult(pklAsset.Id, false, false, "IMF_ASSET_FILE_NOT_FOUND", 0, pklAsset.HashBase64, null);
        }
        catch (DirectoryNotFoundException)
        {
            return new ImfAssetVerificationResult(pklAsset.Id, false, false, "IMF_ASSET_FILE_NOT_FOUND", 0, pklAsset.HashBase64, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ImfAssetVerificationResult(pklAsset.Id, false, false, "IMF_ASSET_IO_ERROR", 0, pklAsset.HashBase64, null);
        }

        byte[] actual = hasher.GetHashAndReset();
        string actualBase64 = Convert.ToBase64String(actual);
        if (shortRead || (pklAsset.Size >= 0 && totalBytes != pklAsset.Size))
            return new ImfAssetVerificationResult(pklAsset.Id, false, false, "IMF_SIZE_MISMATCH", totalBytes, pklAsset.HashBase64, actualBase64);

        bool match = CryptographicOperations.FixedTimeEquals(actual, expected);
        return new ImfAssetVerificationResult(pklAsset.Id, match, false, match ? null : "IMF_HASH_MISMATCH", totalBytes, pklAsset.HashBase64, actualBase64);
    }

    private static long FeedChunks(
        string[] resolvedPaths,
        IReadOnlyList<ImfChunk> chunks,
        IncrementalHash hasher,
        int bufSize,
        out bool shortRead,
        CancellationToken cancellationToken)
    {
        shortRead = false;
        long totalBytes = 0;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(bufSize);
        try
        {
            for (int c = 0; c < chunks.Count; c++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ImfChunk chunk = chunks[c];
                using FileStream fs = new(resolvedPaths[c], FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1, FileOptions.SequentialScan);
                if (chunk.Offset is { } offset)
                {
                    if (offset > fs.Length)
                    {
                        shortRead = true;
                        return totalBytes;
                    }
                    fs.Seek(offset, SeekOrigin.Begin);
                }

                long? remaining = chunk.Length;
                while (remaining is null || remaining.Value > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int toRead = remaining is null ? bufSize : (int)Math.Min(bufSize, remaining.Value);
                    int read = fs.Read(buffer, 0, toRead);
                    if (read <= 0)
                    {
                        if (remaining is { } rem && rem > 0)
                        {
                            shortRead = true;
                            return totalBytes;
                        }
                        break;
                    }
                    hasher.AppendData(buffer.AsSpan(0, read));
                    totalBytes += read;
                    if (remaining is { } remAfter)
                        remaining = remAfter - read;
                }
            }
            return totalBytes;
        }
        finally
        {
            CoreXml.Internal.ZeroingArrayPool.Return(buffer);
        }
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
        cancellationToken.ThrowIfCancellationRequested();

        var results = new List<ImfAssetVerificationResult>(pkl.Assets.Count);
        for (int i = 0; i < pkl.Assets.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            results.Add(VerifyPackingListAsset(impRootDirectory, assetMap, pkl.Assets[i], options, cancellationToken));
        }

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
