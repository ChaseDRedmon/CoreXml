using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CoreXml.Cryptography;
using CoreXml.Cryptography.XAdES;
using CoreXml.Packaging.Zip;

namespace CoreXml.Packaging.Asic;

/// <summary>
/// Hardened, offline-only ETSI EN 319 162-1 V1.1.1 ASiC-S and ASiC-E container verifier and reader
/// built strictly over <see cref="XmlZipPackageReader"/> and <see cref="XadesVerifier"/>.
/// Performs zero ambient network calls.
/// </summary>
public sealed class AsicContainerReader : IDisposable
{
    private const int MaxMimetypeProbeBytes = 64;

    private readonly XmlZipPackageReader _zipReader;
    private readonly AsicVerificationOptions _options;
    private Dictionary<string, AsicVerifiedEntry>? _verifiedPayloadEntries;
    private AsicVerificationResult? _verifiedResult;
    private bool _disposed;

    private AsicContainerReader(XmlZipPackageReader zipReader, AsicVerificationOptions options)
    {
        _zipReader = zipReader;
        _options = options;
    }

    /// <summary>
    /// Opens an ASiC container stream through <see cref="XmlZipPackageReader"/> (never <c>ZipArchive</c> directly).
    /// Call <see cref="Verify(IXmlSignerTrustPolicy, CancellationToken)"/> before reading payload entries.
    /// </summary>
    public static AsicContainerReader Open(
        Stream stream,
        AsicVerificationOptions? options = null,
        bool leaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(stream);
        AsicVerificationOptions effective = options ?? AsicVerificationOptions.Default;

        try
        {
            XmlZipPackageLimits zipLimits = effective.Limits.ToZipLimits(forReader: true);
            XmlZipPackageReader zipReader = XmlZipPackageReader.Open(stream, zipLimits, leaveOpen);
            return new AsicContainerReader(zipReader, effective);
        }
        catch (XmlZipPackageException ex)
        {
            throw MapZipException(ex);
        }
    }

    /// <summary>
    /// Opens and verifies an ASiC container stream in a single call.
    /// </summary>
    public static AsicVerificationResult Verify(
        Stream stream,
        IXmlSignerTrustPolicy trustPolicy,
        AsicVerificationOptions? options = null,
        bool leaveOpen = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(trustPolicy);
        using AsicContainerReader reader = Open(stream, options, leaveOpen);
        return reader.Verify(trustPolicy, cancellationToken);
    }

    /// <summary>
    /// Validates the ASiC stored-first <c>mimetype</c>, container structure, ODF 1.2 manifest bijection (ASiC-E),
    /// <c>asic:XAdESSignatures</c> wrappers, and every embedded XAdES signature offline in a single streaming pass per entry.
    /// </summary>
    public AsicVerificationResult Verify(
        IXmlSignerTrustPolicy trustPolicy,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(trustPolicy);
        cancellationToken.ThrowIfCancellationRequested();

        if (_verifiedResult is not null)
            return _verifiedResult;

        AsicLimits limits = _options.Limits;

        // 1. Validate stored-first mimetype entry directly via XmlZipPackageReader.ValidateStoredFirstEntry.
        (AsicContainerKind kind, string mediaType) = ValidateMimetypeEntry();

        // 2. Partition all remaining entries strictly.
        string? manifestPath = null;
        var signatureFiles = new List<string>(4);
        var payloadEntries = new List<XmlZipEntryInfo>(_zipReader.Entries.Count);

        for (int i = 1; i < _zipReader.Entries.Count; i++)
        {
            XmlZipEntryInfo entry = _zipReader.Entries[i];
            string path = entry.NormalizedPath;

            if (string.Equals(path, AsicConstants.MimetypeEntryPath, StringComparison.OrdinalIgnoreCase))
                throw new AsicException(AsicFailureKind.InvalidMimetype, "CXML_ASIC_DUPLICATE_MIMETYPE", "Duplicate or misplaced 'mimetype' entry.", path);

            if (AsicUriCodec.IsMetaInfPath(path))
            {
                if (!path.StartsWith(AsicConstants.MetaInfPrefix, StringComparison.Ordinal))
                    throw new AsicException(AsicFailureKind.UnexpectedMetaInfEntry, "CXML_ASIC_METAINF_CASE", $"Unexpected META-INF casing on entry '{path}'.", path);

                if (string.Equals(path, AsicConstants.ManifestEntryPath, StringComparison.Ordinal))
                {
                    if (kind == AsicContainerKind.AsicS)
                        throw new AsicException(AsicFailureKind.UnexpectedMetaInfEntry, "CXML_ASIC_ASICS_MANIFEST_FORBIDDEN", "ASiC-S containers must not contain META-INF/manifest.xml.", path);
                    manifestPath = path;
                }
                else if (string.Equals(path, AsicConstants.ManifestEntryPath, StringComparison.OrdinalIgnoreCase))
                {
                    throw new AsicException(AsicFailureKind.UnexpectedMetaInfEntry, "CXML_ASIC_MANIFEST_CASE", $"Unexpected manifest casing on entry '{path}'.", path);
                }
                else if (AsicUriCodec.IsAllowedSignatureEntryPath(path, kind))
                {
                    signatureFiles.Add(path);
                }
                else
                {
                    throw new AsicException(AsicFailureKind.UnexpectedMetaInfEntry, "CXML_ASIC_UNEXPECTED_METAINF", $"Unexpected entry '{path}' under META-INF/.", path);
                }
            }
            else
            {
                _ = AsicUriCodec.ValidateEntryPath(path, limits.MaxPathLength, allowSubdirectories: kind == AsicContainerKind.AsicE);
                payloadEntries.Add(entry);
            }
        }

        // 3. Enforce ASiC-S / ASiC-E structural rules.
        if (payloadEntries.Count == 0)
            throw new AsicException(AsicFailureKind.MissingEntry, "CXML_ASIC_NO_PAYLOAD", "ASiC container contains no payload entries.");

        if (kind == AsicContainerKind.AsicS && payloadEntries.Count != 1)
            throw new AsicException(AsicFailureKind.ExtraEntry, "CXML_ASIC_ASICS_ENTRY_COUNT", $"ASiC-S requires exactly one root-level payload entry, found {payloadEntries.Count}.");

        if (signatureFiles.Count == 0)
            throw new AsicException(AsicFailureKind.MissingSignature, "CXML_ASIC_NO_SIGNATURE_FILE", "ASiC container does not contain any META-INF/signatures*.xml file.");

        if (signatureFiles.Count > limits.MaxSignatureFiles)
            throw new AsicException(AsicFailureKind.LimitExceeded, "CXML_ASIC_LIMIT_SIGNATURE_FILES", "Container exceeds MaxSignatureFiles.");

        signatureFiles.Sort(StringComparer.Ordinal);

        // 4. For ASiC-E, require and validate META-INF/manifest.xml ONCE (reused across all signatures).
        AsicManifestDocument? manifest = null;
        byte[]? manifestBytes = null;
        if (kind == AsicContainerKind.AsicE)
        {
            if (manifestPath is null)
                throw new AsicException(AsicFailureKind.InvalidManifest, "CXML_ASIC_MANIFEST_MISSING", "ASiC-E container is missing required META-INF/manifest.xml.", AsicConstants.ManifestEntryPath);

            manifestBytes = ReadBoundedEntryBytes(manifestPath, limits.MaxManifestBytes, "CXML_ASIC_MANIFEST_TOO_LARGE");
            manifest = AsicManifestCodec.ParseAndValidateManifest(manifestBytes, limits);

            var payloadPathSet = new HashSet<string>(payloadEntries.Count, StringComparer.Ordinal);
            for (int i = 0; i < payloadEntries.Count; i++)
            {
                string p = payloadEntries[i].NormalizedPath;
                if (!payloadPathSet.Add(p))
                    throw new AsicException(AsicFailureKind.InvalidContainer, "CXML_ASIC_DUPLICATE_ENTRY", $"Duplicate payload entry '{p}'.", p);
                if (!manifest.FileEntries.ContainsKey(p))
                    throw new AsicException(AsicFailureKind.ExtraEntry, "CXML_ASIC_UNDECLARED_ENTRY", $"Payload entry '{p}' is missing from META-INF/manifest.xml.", p);
            }

            foreach (string manifestEntryPath in manifest.FileEntries.Keys)
            {
                if (!payloadPathSet.Contains(manifestEntryPath))
                    throw new AsicException(AsicFailureKind.MissingEntry, "CXML_ASIC_MISSING_ENTRY", $"Manifest entry '{manifestEntryPath}' is missing from archive.", manifestEntryPath);
            }
        }

        // 4b. Validate directory entries strictly against ASiC-S / ASiC-E rules.
        if (_zipReader.DirectoryEntries.Count > 0)
        {
            HashSet<string>? allowedDirs = null;
            if (kind == AsicContainerKind.AsicE && manifest is not null)
            {
                allowedDirs = [with(StringComparer.Ordinal), AsicConstants.MetaInfPrefix];
                foreach (string manifestEntryPath in manifest.FileEntries.Keys)
                {
                    ReadOnlySpan<char> pathSpan = manifestEntryPath.AsSpan();
                    int offset = 0;
                    while (true)
                    {
                        int rel = pathSpan[offset..].IndexOf('/');
                        if (rel < 0)
                            break;
                        int slash = offset + rel;
                        allowedDirs.Add(manifestEntryPath[..(slash + 1)]);
                        offset = slash + 1;
                    }
                }
            }

            for (int i = 0; i < _zipReader.DirectoryEntries.Count; i++)
            {
                string dir = _zipReader.DirectoryEntries[i];
                bool allowed = kind == AsicContainerKind.AsicS
                    ? string.Equals(dir, AsicConstants.MetaInfPrefix, StringComparison.Ordinal)
                    : allowedDirs!.Contains(dir);
                if (!allowed)
                {
                    AsicFailureKind failKind = AsicUriCodec.IsMetaInfPath(dir)
                        ? AsicFailureKind.UnexpectedMetaInfEntry
                        : AsicFailureKind.ExtraEntry;
                    throw new AsicException(
                        failKind,
                        "CXML_ASIC_UNEXPECTED_DIRECTORY",
                        $"Unexpected directory entry '{dir}' in {(kind == AsicContainerKind.AsicS ? "ASiC-S" : "ASiC-E")} container.",
                        dir);
                }
            }
        }

        // Build canonical expected URI metadata (actual lengths populated from real streaming read below).
        int expectedCoveredCount = kind == AsicContainerKind.AsicE ? payloadEntries.Count + 1 : 1;
        if (expectedCoveredCount + 1 > limits.MaxReferencesPerSignature)
            throw new AsicException(AsicFailureKind.LimitExceeded, "CXML_ASIC_LIMIT_REFERENCES", "Required signature reference count exceeds MaxReferencesPerSignature.");

        var entryUris = new string[payloadEntries.Count];
        var uriToPath = new Dictionary<string, string>(expectedCoveredCount, StringComparer.Ordinal);
        var expectedUris = new List<string>(expectedCoveredCount);
        for (int i = 0; i < payloadEntries.Count; i++)
        {
            string path = payloadEntries[i].NormalizedPath;
            string uri = AsicUriCodec.EncodeEntryPathToReferenceUri(path, limits.MaxPathLength);
            entryUris[i] = uri;
            uriToPath[uri] = path;
            expectedUris.Add(uri);
        }

        string? manifestUri = null;
        if (kind == AsicContainerKind.AsicE)
        {
            manifestUri = AsicUriCodec.EncodeEntryPathToReferenceUri(AsicConstants.ManifestEntryPath, limits.MaxPathLength);
            uriToPath[manifestUri] = AsicConstants.ManifestEntryPath;
            expectedUris.Add(manifestUri);
        }

        XadesVerificationOptions xadesOptions = BuildXadesVerificationOptions(limits);

        // 5. Read and extract all signatures up front, discovering needed digest algorithms and ATS specs.
        var extractedSigs = new List<ExtractedSignature>(signatureFiles.Count);
        var neededDigestAlgs = new HashSet<XmlDigestAlgorithm>();
        for (int sIdx = 0; sIdx < signatureFiles.Count; sIdx++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string sigPath = signatureFiles[sIdx];
            byte[] wrapperBytes = ReadBoundedEntryBytes(sigPath, limits.MaxSignatureFileBytes, "CXML_ASIC_SIGNATURE_FILE_TOO_LARGE");
            IReadOnlyList<ReadOnlyMemory<byte>> sigFragments = AsicSignaturesXmlCodec.ExtractSignatures(wrapperBytes, sigPath, limits);

            for (int fIdx = 0; fIdx < sigFragments.Count; fIdx++)
            {
                ReadOnlyMemory<byte> sigFragment = sigFragments[fIdx];
                try
                {
                    XadesDetachedBinarySignatureInfo sigInfo = XadesVerifier.InspectDetachedBinarySignature(
                        sigFragment.Span,
                        xadesOptions);

                    for (int r = 0; r < sigInfo.TargetReferences.Count; r++)
                        neededDigestAlgs.Add(sigInfo.TargetReferences[r].DigestAlgorithm);

                    bool matchesCanonicalOrder = MatchesOrder(sigInfo.TargetReferences, expectedUris);
                    extractedSigs.Add(new ExtractedSignature(sigPath, sigFragment, sigInfo.TargetReferences, sigInfo.ArchiveTimestamps, matchesCanonicalOrder));
                }
                catch (XmlSecurityException ex)
                {
                    throw MapSecurityException(ex, sigPath);
                }
            }
        }

        if (extractedSigs.Count == 0)
            throw new AsicException(AsicFailureKind.MissingSignature, "CXML_ASIC_NO_SIGNATURES", "Container contains zero verifiable signatures.");

        // 6. Single streaming pass over each payload entry (ONE open stream at a time!).
        //    Enforces actual decompressed entry size <= MaxEntryBytes and checked total <= MaxTotalBytes.
        var precomputedDigests = new List<XadesDetachedReferenceDigest>(expectedCoveredCount * Math.Max(1, neededDigestAlgs.Count));
        var actualEntryLengths = new long[payloadEntries.Count];
        long totalPayloadBytes = 0;
        var sigAtsHashers = new Dictionary<int, IncrementalHash>[extractedSigs.Count];
        var canonicalAtsTeeHashers = new List<IncrementalHash>();

        try
        {
            for (int sIdx = 0; sIdx < extractedSigs.Count; sIdx++)
            {
                ExtractedSignature sig = extractedSigs[sIdx];
                if (sig.AtsSpecs.Count == 0 || !sig.MatchesCanonicalOrder)
                    continue;

                var map = new Dictionary<int, IncrementalHash>(sig.AtsSpecs.Count);
                sigAtsHashers[sIdx] = map;
                for (int a = 0; a < sig.AtsSpecs.Count; a++)
                {
                    XadesArchiveTimestampSpec spec = sig.AtsSpecs[a];
                    IncrementalHash h = IncrementalHash.CreateHash(GetHashAlgorithmName(spec.DigestAlgorithm));
                    map[spec.ChildIndex] = h;
                    canonicalAtsTeeHashers.Add(h);
                }
            }

            XmlDigestAlgorithm[] algList = [.. neededDigestAlgs];
            for (int pIdx = 0; pIdx < payloadEntries.Count; pIdx++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string path = payloadEntries[pIdx].NormalizedPath;
                string uri = entryUris[pIdx];

                long entryBytes = HashSingleEntryStream(
                    path,
                    algList,
                    canonicalAtsTeeHashers,
                    limits,
                    ref totalPayloadBytes,
                    out byte[][] digests,
                    cancellationToken);

                actualEntryLengths[pIdx] = entryBytes;
                for (int a = 0; a < algList.Length; a++)
                    precomputedDigests.Add(new XadesDetachedReferenceDigest(uri, algList[a], digests[a]));
            }

            // Hash already-read META-INF/manifest.xml directly in memory (zero re-decompression).
            if (kind == AsicContainerKind.AsicE && manifestBytes is not null && manifestUri is not null)
            {
                for (int a = 0; a < algList.Length; a++)
                    precomputedDigests.Add(new XadesDetachedReferenceDigest(manifestUri, algList[a], ComputeHash(algList[a], manifestBytes)));

                for (int t = 0; t < canonicalAtsTeeHashers.Count; t++)
                    canonicalAtsTeeHashers[t].AppendData(manifestBytes);
            }

            // Coalesce non-canonical B-LTA signatures by their exact SignedInfo URI order so identical
            // non-canonical orderings share a single streaming pass (1 stream open at a time), bounded by MaxSignatureFiles.
            var nonCanonicalGroups = new Dictionary<string, (ExtractedSignature Representative, List<IncrementalHash> TeeHashers)>(StringComparer.Ordinal);
            for (int sIdx = 0; sIdx < extractedSigs.Count; sIdx++)
            {
                ExtractedSignature sig = extractedSigs[sIdx];
                if (sig.AtsSpecs.Count == 0 || sig.MatchesCanonicalOrder)
                    continue;

                string orderKey = BuildOrderKey(sig.TargetRefs);
                if (!nonCanonicalGroups.TryGetValue(orderKey, out (ExtractedSignature Representative, List<IncrementalHash> TeeHashers) group))
                {
                    if (nonCanonicalGroups.Count >= limits.MaxSignatureFiles)
                        throw new AsicException(AsicFailureKind.LimitExceeded, "CXML_ASIC_LIMIT_NONCANONICAL_ORDERS", "Distinct non-canonical B-LTA reference orderings exceed MaxSignatureFiles.", sig.SignatureFile);
                    group = (sig, new List<IncrementalHash>(sig.AtsSpecs.Count));
                    nonCanonicalGroups[orderKey] = group;
                }

                var map = new Dictionary<int, IncrementalHash>(sig.AtsSpecs.Count);
                sigAtsHashers[sIdx] = map;
                for (int a = 0; a < sig.AtsSpecs.Count; a++)
                {
                    XadesArchiveTimestampSpec spec = sig.AtsSpecs[a];
                    IncrementalHash h = IncrementalHash.CreateHash(GetHashAlgorithmName(spec.DigestAlgorithm));
                    map[spec.ChildIndex] = h;
                    group.TeeHashers.Add(h);
                }
            }

            foreach ((ExtractedSignature rep, List<IncrementalHash> tee) in nonCanonicalGroups.Values)
            {
                long sigPassBytes = 0;
                for (int r = 0; r < rep.TargetRefs.Count; r++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string refUri = rep.TargetRefs[r].Uri;
                    if (!uriToPath.TryGetValue(refUri, out string? path))
                        throw new AsicException(AsicFailureKind.PartialCoverage, "CXML_ASIC_PARTIAL_COVERAGE", $"Signature in '{rep.SignatureFile}' references unknown entry '{refUri}'.", rep.SignatureFile);

                    if (kind == AsicContainerKind.AsicE && string.Equals(path, AsicConstants.ManifestEntryPath, StringComparison.Ordinal))
                    {
                        for (int t = 0; t < tee.Count; t++)
                            tee[t].AppendData(manifestBytes!);
                    }
                    else
                    {
                        _ = HashSingleEntryStream(path, [], tee, limits, ref sigPassBytes, out _, cancellationToken);
                    }
                }
            }

            // 7. Verify EVERY signature against trust policy and enforce cross-file unique ds:Signature/@Id.
            var allSigResults = new List<XadesVerificationResult>(extractedSigs.Count);
            var seenSignatureIds = new HashSet<string>(extractedSigs.Count, StringComparer.Ordinal);
            for (int sIdx = 0; sIdx < extractedSigs.Count; sIdx++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ExtractedSignature sig = extractedSigs[sIdx];
                try
                {
                    XadesVerificationResult sigResult = XadesVerifier.VerifyDetachedBinaryPrehashed(
                        sig.Fragment.Span,
                        expectedUris,
                        precomputedDigests,
                        sigAtsHashers[sIdx],
                        trustPolicy,
                        xadesOptions,
                        cancellationToken);

                    if (!seenSignatureIds.Add(sigResult.SignatureId))
                        throw new AsicException(AsicFailureKind.InvalidSignatureWrapper, "CXML_ASIC_DUPLICATE_SIGNATURE_ID", $"Duplicate ds:Signature/@Id '{sigResult.SignatureId}' detected across container signature files.", sig.SignatureFile);

                    // Defense-in-depth: confirm every required entry URI is present in VerifiedReferenceUris.
                    var covered = new HashSet<string>(sigResult.VerifiedReferenceUris, StringComparer.Ordinal);
                    for (int pIdx = 0; pIdx < entryUris.Length; pIdx++)
                    {
                        if (!covered.Contains(entryUris[pIdx]))
                            throw new AsicException(AsicFailureKind.PartialCoverage, "CXML_ASIC_PARTIAL_COVERAGE", $"Signature in '{sig.SignatureFile}' does not cover entry '{payloadEntries[pIdx].NormalizedPath}'.", sig.SignatureFile);
                    }
                    if (kind == AsicContainerKind.AsicE && !covered.Contains(manifestUri!))
                        throw new AsicException(AsicFailureKind.PartialCoverage, "CXML_ASIC_MANIFEST_NOT_SIGNED", $"Signature in '{sig.SignatureFile}' does not cover META-INF/manifest.xml.", sig.SignatureFile);

                    allSigResults.Add(sigResult);
                }
                catch (AsicException)
                {
                    throw;
                }
                catch (XmlSecurityException ex)
                {
                    throw MapSecurityException(ex, sig.SignatureFile);
                }
            }

            var verifiedEntriesList = new List<AsicVerifiedEntry>(payloadEntries.Count);
            var verifiedEntriesMap = new Dictionary<string, AsicVerifiedEntry>(payloadEntries.Count, StringComparer.Ordinal);
            for (int i = 0; i < payloadEntries.Count; i++)
            {
                string path = payloadEntries[i].NormalizedPath;
                string? entryMediaType = manifest?.FileEntries[path];
                var verified = new AsicVerifiedEntry(path, entryUris[i], entryMediaType, actualEntryLengths[i]);
                verifiedEntriesList.Add(verified);
                verifiedEntriesMap[path] = verified;
            }

            _verifiedPayloadEntries = verifiedEntriesMap;
            _verifiedResult = new AsicVerificationResult(
                kind,
                mediaType,
                manifestPresent: kind == AsicContainerKind.AsicE,
                verifiedEntriesList,
                signatureFiles,
                allSigResults,
                totalPayloadBytes);
            return _verifiedResult;
        }
        finally
        {
            for (int sIdx = 0; sIdx < sigAtsHashers.Length; sIdx++)
            {
                if (sigAtsHashers[sIdx] is { } map)
                {
                    foreach (IncrementalHash h in map.Values)
                        h.Dispose();
                }
            }
        }
    }

    /// <summary>Reads the bytes of a verified payload entry. Throws if <see cref="Verify(IXmlSignerTrustPolicy, CancellationToken)"/> has not succeeded.</summary>
    public byte[] ReadVerifiedEntryBytes(string path)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        EnsureVerifiedEntry(path);
        try
        {
            return _zipReader.ReadEntryBytes(path);
        }
        catch (XmlZipPackageException ex)
        {
            throw MapZipException(ex);
        }
        catch (InvalidDataException ex)
        {
            throw new AsicException(AsicFailureKind.ZipPackageError, "CXML_ASIC_CORRUPT_ENTRY", $"Archive entry '{path}' contains corrupt compressed data.", path, ex);
        }
    }

    /// <summary>Opens a bounded stream for reading a verified payload entry. Throws if <see cref="Verify(IXmlSignerTrustPolicy, CancellationToken)"/> has not succeeded.</summary>
    public Stream OpenVerifiedEntryStream(string path)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        EnsureVerifiedEntry(path);
        return OpenZipEntryStream(path);
    }

    /// <summary>Disposes the underlying <see cref="XmlZipPackageReader"/>.</summary>
    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            _zipReader.Dispose();
        }
    }

    private long HashSingleEntryStream(
        string path,
        XmlDigestAlgorithm[] digestAlgs,
        List<IncrementalHash> teeHashers,
        AsicLimits limits,
        ref long totalPayloadBytes,
        out byte[][] digests,
        CancellationToken cancellationToken)
    {
        var hashers = new IncrementalHash[digestAlgs.Length];
        byte[] buffer = ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            for (int i = 0; i < digestAlgs.Length; i++)
                hashers[i] = IncrementalHash.CreateHash(GetHashAlgorithmName(digestAlgs[i]));

            long entryBytes = 0;
            using (Stream stream = OpenZipEntryStream(path))
            {
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int read = stream.Read(buffer, 0, buffer.Length);
                    if (read == 0)
                        break;

                    try
                    {
                        entryBytes = checked(entryBytes + read);
                        totalPayloadBytes = checked(totalPayloadBytes + read);
                    }
                    catch (OverflowException ex)
                    {
                        throw new AsicException(AsicFailureKind.LimitExceeded, "CXML_ASIC_LIMIT_TOTAL_BYTES", "Aggregate payload bytes overflowed 64-bit integer.", path, ex);
                    }

                    if (entryBytes > limits.MaxEntryBytes)
                        throw new AsicException(AsicFailureKind.LimitExceeded, "CXML_ASIC_LIMIT_ENTRY_BYTES", $"Entry '{path}' exceeds MaxEntryBytes.", path);
                    if (totalPayloadBytes > limits.MaxTotalBytes)
                        throw new AsicException(AsicFailureKind.LimitExceeded, "CXML_ASIC_LIMIT_TOTAL_BYTES", "Aggregate payload bytes exceed MaxTotalBytes.", path);

                    ReadOnlySpan<byte> slice = buffer.AsSpan(0, read);
                    for (int i = 0; i < hashers.Length; i++)
                        hashers[i].AppendData(slice);
                    for (int i = 0; i < teeHashers.Count; i++)
                        teeHashers[i].AppendData(slice);
                }
            }

            digests = new byte[hashers.Length][];
            for (int i = 0; i < hashers.Length; i++)
                digests[i] = hashers[i].GetHashAndReset();
            return entryBytes;
        }
        catch (XmlZipPackageException ex)
        {
            throw MapZipException(ex);
        }
        catch (InvalidDataException ex)
        {
            throw new AsicException(AsicFailureKind.ZipPackageError, "CXML_ASIC_CORRUPT_ENTRY", $"Archive entry '{path}' contains corrupt compressed data.", path, ex);
        }
        finally
        {
            for (int i = 0; i < hashers.Length; i++)
                hashers[i]?.Dispose();
            CoreXml.Internal.ZeroingArrayPool.Return(buffer);
        }
    }

    private (AsicContainerKind Kind, string MediaType) ValidateMimetypeEntry()
    {
        if (_zipReader.Entries.Count == 0)
            throw new AsicException(AsicFailureKind.InvalidMimetype, "CXML_ASIC_EMPTY_ARCHIVE", "Archive contains no entries.");

        XmlZipEntryInfo first = _zipReader.Entries[0];
        if (!string.Equals(first.NormalizedPath, AsicConstants.MimetypeEntryPath, StringComparison.Ordinal))
            throw new AsicException(AsicFailureKind.InvalidMimetype, "CXML_ASIC_MIMETYPE_NOT_FIRST", $"First archive entry must be 'mimetype', found '{first.NormalizedPath}'.", first.NormalizedPath);

        if (first.UncompressedLength > MaxMimetypeProbeBytes || first.CompressedLength > MaxMimetypeProbeBytes)
            throw new AsicException(AsicFailureKind.InvalidMimetype, "CXML_ASIC_MIMETYPE_TOO_LARGE", "Entry 'mimetype' exceeds maximum allowed length.", AsicConstants.MimetypeEntryPath);

        try
        {
            if (_options.ExpectedKind is { } expectedKind)
            {
                string expectedMediaType = expectedKind == AsicContainerKind.AsicS
                    ? AsicConstants.AsicSMediaType
                    : AsicConstants.AsicEMediaType;
                _zipReader.ValidateStoredFirstEntry(expectedMediaType);
                return (expectedKind, expectedMediaType);
            }

            byte[] mimeBytes = ReadBoundedEntryBytes(AsicConstants.MimetypeEntryPath, MaxMimetypeProbeBytes, "CXML_ASIC_MIMETYPE_TOO_LARGE");
            string detected = Encoding.ASCII.GetString(mimeBytes);
            AsicContainerKind kind;
            if (string.Equals(detected, AsicConstants.AsicSMediaType, StringComparison.Ordinal))
                kind = AsicContainerKind.AsicS;
            else if (string.Equals(detected, AsicConstants.AsicEMediaType, StringComparison.Ordinal))
                kind = AsicContainerKind.AsicE;
            else
                throw new AsicException(AsicFailureKind.InvalidMimetype, "CXML_ASIC_MIMETYPE_UNKNOWN", $"Unrecognized ASiC mimetype '{detected}'.", AsicConstants.MimetypeEntryPath);

            _zipReader.ValidateStoredFirstEntry(detected);
            return (kind, detected);
        }
        catch (XmlZipPackageException ex)
        {
            throw MapZipException(ex, AsicFailureKind.InvalidMimetype);
        }
    }

    private XadesVerificationOptions BuildXadesVerificationOptions(AsicLimits limits)
    {
        XadesVerificationOptions defaults = XadesVerificationOptions.Default;
        return new XadesVerificationOptions
        {
            MinimumLevel = _options.MinimumLevel,
            ExpectedPackaging = XadesPackaging.Detached,
            AllowedSignatureAlgorithms = _options.AllowedSignatureAlgorithms ?? defaults.AllowedSignatureAlgorithms,
            AllowedSignatureAlgorithmUris = _options.AllowedSignatureAlgorithmUris,
            CryptoProviders = _options.CryptoProviders,
            AllowedDigestAlgorithms = _options.AllowedDigestAlgorithms ?? defaults.AllowedDigestAlgorithms,
            AllowedCanonicalizationAlgorithms = _options.AllowedCanonicalizationAlgorithms ?? defaults.AllowedCanonicalizationAlgorithms,
            MinimumRsaKeySizeBits = _options.MinimumRsaKeySizeBits,
            AllowedEcCurves = _options.AllowedEcCurves,
            TimestampTrustPolicy = _options.TimestampTrustPolicy,
            TimestampTrustValidator = _options.TimestampTrustValidator,
            RevocationTrustPolicy = _options.RevocationTrustPolicy,
            RequireRevocationSignatures = _options.RequireRevocationSignatures,
            EvaluationTimeUtc = _options.EvaluationTimeUtc,
            Limits = limits.ToXadesLimits(),
        };
    }

    private byte[] ReadBoundedEntryBytes(string path, int maxBytes, string limitCode)
    {
        try
        {
            using Stream stream = OpenZipEntryStream(path);
            using var pooled = new XmlPooledBufferWriter(Math.Min(maxBytes, 4096), zeroBuffersOnDispose: true, maxBytes: maxBytes);
            if (!pooled.TryReadFrom(stream))
                throw new AsicException(AsicFailureKind.LimitExceeded, limitCode, string.Create(CultureInfo.InvariantCulture, $"Entry '{path}' exceeds maximum allowed size ({maxBytes} bytes)."), path);
            return pooled.ToArray();
        }
        catch (XmlZipPackageException ex)
        {
            throw MapZipException(ex);
        }
        catch (InvalidDataException ex)
        {
            throw new AsicException(AsicFailureKind.ZipPackageError, "CXML_ASIC_CORRUPT_ENTRY", $"Archive entry '{path}' contains corrupt compressed data.", path, ex);
        }
    }

    private Stream OpenZipEntryStream(string path)
    {
        try
        {
            return _zipReader.OpenEntryStream(path);
        }
        catch (XmlZipPackageException ex)
        {
            throw MapZipException(ex);
        }
    }

    private void EnsureVerifiedEntry(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (_verifiedPayloadEntries is null)
            throw new InvalidOperationException("Call Verify() successfully before reading ASiC payload entries.");
        if (!_verifiedPayloadEntries.ContainsKey(path))
            throw new AsicException(AsicFailureKind.MissingEntry, "CXML_ASIC_ENTRY_NOT_VERIFIED", $"Entry '{path}' is not a verified payload entry.", path);
    }

    private static string BuildOrderKey(IReadOnlyList<XadesDetachedTargetReference> targetRefs)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < targetRefs.Count; i++)
        {
            string uri = targetRefs[i].Uri;
            sb.Append(uri.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(uri).Append('|');
        }
        return sb.ToString();
    }

    private static bool MatchesOrder(IReadOnlyList<XadesDetachedTargetReference> targetRefs, List<string> expectedUris)
    {
        if (targetRefs.Count != expectedUris.Count)
            return false;
        for (int i = 0; i < expectedUris.Count; i++)
        {
            if (!string.Equals(targetRefs[i].Uri, expectedUris[i], StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    private static HashAlgorithmName GetHashAlgorithmName(XmlDigestAlgorithm algorithm) => algorithm switch
    {
        XmlDigestAlgorithm.Sha256 => HashAlgorithmName.SHA256,
        XmlDigestAlgorithm.Sha384 => HashAlgorithmName.SHA384,
        XmlDigestAlgorithm.Sha512 => HashAlgorithmName.SHA512,
        _ => throw new AsicException(AsicFailureKind.SignatureVerificationFailed, "CXML_ASIC_UNSUPPORTED_DIGEST", "Unsupported or disallowed digest algorithm."),
    };

    private static byte[] ComputeHash(XmlDigestAlgorithm algorithm, ReadOnlySpan<byte> data) => algorithm switch
    {
        XmlDigestAlgorithm.Sha256 => SHA256.HashData(data),
        XmlDigestAlgorithm.Sha384 => SHA384.HashData(data),
        XmlDigestAlgorithm.Sha512 => SHA512.HashData(data),
        _ => throw new AsicException(AsicFailureKind.SignatureVerificationFailed, "CXML_ASIC_UNSUPPORTED_DIGEST", "Unsupported or disallowed digest algorithm."),
    };

    private static AsicException MapSecurityException(XmlSecurityException ex, string sigPath)
    {
        AsicFailureKind failureKind = ex.FailureCode switch
        {
            "CXML_XADES_REFERENCE_COUNT_MISMATCH" or "CXML_XADES_MISSING_TARGET_REFERENCE" => AsicFailureKind.PartialCoverage,
            _ when ex.FailureKind == XmlSecurityFailureKind.LimitExceeded => AsicFailureKind.LimitExceeded,
            _ => AsicFailureKind.SignatureVerificationFailed,
        };
        return new AsicException(failureKind, ex.FailureCode, ex.Message, sigPath, ex);
    }

    private static AsicException MapZipException(XmlZipPackageException ex, AsicFailureKind? overrideKind = null)
    {
        AsicFailureKind kind = overrideKind ?? ex.FailureKind switch
        {
            XmlZipPackageFailureKind.InvalidStoredFirstEntry => AsicFailureKind.InvalidMimetype,
            XmlZipPackageFailureKind.InvalidPath or XmlZipPackageFailureKind.SymlinkEntry => AsicFailureKind.InvalidPath,
            XmlZipPackageFailureKind.MaxEntriesExceeded
                or XmlZipPackageFailureKind.MaxEntryBytesExceeded
                or XmlZipPackageFailureKind.MaxTotalBytesExceeded
                or XmlZipPackageFailureKind.CompressionRatioExceeded => AsicFailureKind.LimitExceeded,
            XmlZipPackageFailureKind.EntryNotFound => AsicFailureKind.MissingEntry,
            _ => AsicFailureKind.ZipPackageError,
        };
        return new AsicException(kind, $"CXML_ASIC_ZIP_{ex.FailureKind}", ex.Message, ex.EntryPath, ex);
    }

    private sealed record ExtractedSignature(
        string SignatureFile,
        ReadOnlyMemory<byte> Fragment,
        IReadOnlyList<XadesDetachedTargetReference> TargetRefs,
        IReadOnlyList<XadesArchiveTimestampSpec> AtsSpecs,
        bool MatchesCanonicalOrder);
}
