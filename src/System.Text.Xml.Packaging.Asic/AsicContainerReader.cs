using System.Globalization;
using System.Text;
using System.Text.Xml.Cryptography;
using System.Text.Xml.Cryptography.XAdES;
using System.Text.Xml.Packaging.Zip;

namespace System.Text.Xml.Packaging.Asic;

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
            XmlZipPackageLimits zipLimits = effective.Limits.ToZipLimits();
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
    /// <c>asic:XAdESSignatures</c> wrappers, and every embedded XAdES signature offline.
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
                throw new AsicException(AsicFailureKind.InvalidMimetype, "STX_ASIC_DUPLICATE_MIMETYPE", "Duplicate or misplaced 'mimetype' entry.", path);

            if (AsicUriCodec.IsMetaInfPath(path))
            {
                // Enforce exact uppercase "META-INF/" prefix (reject case variants like meta-inf/).
                if (!path.StartsWith(AsicConstants.MetaInfPrefix, StringComparison.Ordinal))
                    throw new AsicException(AsicFailureKind.UnexpectedMetaInfEntry, "STX_ASIC_METAINF_CASE", $"Unexpected META-INF casing on entry '{path}'.", path);

                if (string.Equals(path, AsicConstants.ManifestEntryPath, StringComparison.Ordinal))
                {
                    if (kind == AsicContainerKind.AsicS)
                        throw new AsicException(AsicFailureKind.UnexpectedMetaInfEntry, "STX_ASIC_ASICS_MANIFEST_FORBIDDEN", "ASiC-S containers must not contain META-INF/manifest.xml.", path);
                    manifestPath = path;
                }
                else if (string.Equals(path, AsicConstants.ManifestEntryPath, StringComparison.OrdinalIgnoreCase))
                {
                    throw new AsicException(AsicFailureKind.UnexpectedMetaInfEntry, "STX_ASIC_MANIFEST_CASE", $"Unexpected manifest casing on entry '{path}'.", path);
                }
                else if (AsicUriCodec.IsAllowedSignatureEntryPath(path, kind))
                {
                    signatureFiles.Add(path);
                }
                else
                {
                    throw new AsicException(AsicFailureKind.UnexpectedMetaInfEntry, "STX_ASIC_UNEXPECTED_METAINF", $"Unexpected entry '{path}' under META-INF/.", path);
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
            throw new AsicException(AsicFailureKind.MissingEntry, "STX_ASIC_NO_PAYLOAD", "ASiC container contains no payload entries.");

        if (kind == AsicContainerKind.AsicS && payloadEntries.Count != 1)
            throw new AsicException(AsicFailureKind.ExtraEntry, "STX_ASIC_ASICS_ENTRY_COUNT", $"ASiC-S requires exactly one root-level payload entry, found {payloadEntries.Count}.");

        if (signatureFiles.Count == 0)
            throw new AsicException(AsicFailureKind.MissingSignature, "STX_ASIC_NO_SIGNATURE_FILE", "ASiC container does not contain any META-INF/signatures*.xml file.");

        if (signatureFiles.Count > limits.MaxSignatureFiles)
            throw new AsicException(AsicFailureKind.LimitExceeded, "STX_ASIC_LIMIT_SIGNATURE_FILES", "Container exceeds MaxSignatureFiles.");

        signatureFiles.Sort(StringComparer.Ordinal);

        // 4. For ASiC-E, require and validate META-INF/manifest.xml with exact 1-to-1 bijection to payload entries.
        AsicManifestDocument? manifest = null;
        if (kind == AsicContainerKind.AsicE)
        {
            if (manifestPath is null)
                throw new AsicException(AsicFailureKind.InvalidManifest, "STX_ASIC_MANIFEST_MISSING", "ASiC-E container is missing required META-INF/manifest.xml.", AsicConstants.ManifestEntryPath);

            byte[] manifestBytes = ReadBoundedEntryBytes(manifestPath, limits.MaxManifestBytes, "STX_ASIC_MANIFEST_TOO_LARGE");
            manifest = AsicManifestCodec.ParseAndValidateManifest(manifestBytes, limits);

            var payloadPathSet = new HashSet<string>(payloadEntries.Count, StringComparer.Ordinal);
            for (int i = 0; i < payloadEntries.Count; i++)
            {
                string p = payloadEntries[i].NormalizedPath;
                if (!payloadPathSet.Add(p))
                    throw new AsicException(AsicFailureKind.InvalidContainer, "STX_ASIC_DUPLICATE_ENTRY", $"Duplicate payload entry '{p}'.", p);
                if (!manifest.FileEntries.ContainsKey(p))
                    throw new AsicException(AsicFailureKind.ExtraEntry, "STX_ASIC_UNDECLARED_ENTRY", $"Payload entry '{p}' is missing from META-INF/manifest.xml.", p);
            }

            foreach (string manifestEntryPath in manifest.FileEntries.Keys)
            {
                if (!payloadPathSet.Contains(manifestEntryPath))
                    throw new AsicException(AsicFailureKind.MissingEntry, "STX_ASIC_MISSING_ENTRY", $"Manifest entry '{manifestEntryPath}' is missing from archive.", manifestEntryPath);
            }
        }

        // Build canonical expected entry metadata & URIs.
        int expectedCoveredCount = kind == AsicContainerKind.AsicE ? payloadEntries.Count + 1 : 1;
        if (expectedCoveredCount + 1 > limits.MaxReferencesPerSignature)
            throw new AsicException(AsicFailureKind.LimitExceeded, "STX_ASIC_LIMIT_REFERENCES", "Required signature reference count exceeds MaxReferencesPerSignature.");

        var verifiedEntriesList = new List<AsicVerifiedEntry>(payloadEntries.Count);
        var verifiedEntriesMap = new Dictionary<string, AsicVerifiedEntry>(payloadEntries.Count, StringComparer.Ordinal);
        long totalPayloadBytes = 0;
        for (int i = 0; i < payloadEntries.Count; i++)
        {
            XmlZipEntryInfo entry = payloadEntries[i];
            string uri = AsicUriCodec.EncodeEntryPathToReferenceUri(entry.NormalizedPath, limits.MaxPathLength);
            string? entryMediaType = manifest?.FileEntries[entry.NormalizedPath];
            var verified = new AsicVerifiedEntry(entry.NormalizedPath, uri, entryMediaType, entry.UncompressedLength);
            verifiedEntriesList.Add(verified);
            verifiedEntriesMap[entry.NormalizedPath] = verified;
            totalPayloadBytes += entry.UncompressedLength;
        }

        string? manifestUri = kind == AsicContainerKind.AsicE
            ? AsicUriCodec.EncodeEntryPathToReferenceUri(AsicConstants.ManifestEntryPath, limits.MaxPathLength)
            : null;

        // Build XAdES verification options (zero ambient network, RequireRevocationSignatures defaults to true).
        XadesVerificationOptions xadesOptions = BuildXadesVerificationOptions(limits);

        // 5. Extract and verify EVERY signature in EVERY META-INF/signatures*.xml file.
        var allSigResults = new List<XadesVerificationResult>(signatureFiles.Count);
        for (int sIdx = 0; sIdx < signatureFiles.Count; sIdx++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string sigPath = signatureFiles[sIdx];
            byte[] wrapperBytes = ReadBoundedEntryBytes(sigPath, limits.MaxSignatureFileBytes, "STX_ASIC_SIGNATURE_FILE_TOO_LARGE");
            IReadOnlyList<ReadOnlyMemory<byte>> sigFragments = AsicSignaturesXmlCodec.ExtractSignatures(wrapperBytes, sigPath, limits);

            for (int fIdx = 0; fIdx < sigFragments.Count; fIdx++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ReadOnlyMemory<byte> sigFragment = sigFragments[fIdx];

                var streamsToDispose = new List<Stream>(expectedCoveredCount);
                try
                {
                    var resources = new List<XmlDetachedResource>(expectedCoveredCount);
                    for (int pIdx = 0; pIdx < verifiedEntriesList.Count; pIdx++)
                    {
                        AsicVerifiedEntry ve = verifiedEntriesList[pIdx];
                        Stream stream = OpenZipEntryStream(ve.Path);
                        streamsToDispose.Add(stream);
                        resources.Add(XmlDetachedResource.FromBinary(ve.ReferenceUri, stream));
                    }

                    if (kind == AsicContainerKind.AsicE)
                    {
                        Stream manifestStream = OpenZipEntryStream(AsicConstants.ManifestEntryPath);
                        streamsToDispose.Add(manifestStream);
                        resources.Add(XmlDetachedResource.FromBinary(manifestUri!, manifestStream));
                    }

                    XadesVerificationResult sigResult = XadesVerifier.VerifyDetached(
                        sigFragment.Span,
                        resources,
                        trustPolicy,
                        xadesOptions,
                        cancellationToken);

                    // Defense-in-depth: confirm every required entry URI is present in VerifiedReferenceUris.
                    var covered = new HashSet<string>(sigResult.VerifiedReferenceUris, StringComparer.Ordinal);
                    for (int pIdx = 0; pIdx < verifiedEntriesList.Count; pIdx++)
                    {
                        if (!covered.Contains(verifiedEntriesList[pIdx].ReferenceUri))
                            throw new AsicException(AsicFailureKind.PartialCoverage, "STX_ASIC_PARTIAL_COVERAGE", $"Signature in '{sigPath}' does not cover entry '{verifiedEntriesList[pIdx].Path}'.", sigPath);
                    }
                    if (kind == AsicContainerKind.AsicE && !covered.Contains(manifestUri!))
                        throw new AsicException(AsicFailureKind.PartialCoverage, "STX_ASIC_MANIFEST_NOT_SIGNED", $"Signature in '{sigPath}' does not cover META-INF/manifest.xml.", sigPath);

                    allSigResults.Add(sigResult);
                }
                catch (AsicException)
                {
                    throw;
                }
                catch (XmlSecurityException ex)
                {
                    AsicFailureKind failureKind = ex.FailureCode switch
                    {
                        "STX_XADES_REFERENCE_COUNT_MISMATCH" or "STX_XADES_MISSING_TARGET_REFERENCE" => AsicFailureKind.PartialCoverage,
                        _ when ex.FailureKind == XmlSecurityFailureKind.LimitExceeded => AsicFailureKind.LimitExceeded,
                        _ => AsicFailureKind.SignatureVerificationFailed,
                    };
                    throw new AsicException(failureKind, ex.FailureCode, ex.Message, sigPath, ex);
                }
                catch (XmlZipPackageException ex)
                {
                    throw MapZipException(ex);
                }
                finally
                {
                    for (int dIdx = 0; dIdx < streamsToDispose.Count; dIdx++)
                        streamsToDispose[dIdx].Dispose();
                }
            }
        }

        if (allSigResults.Count == 0)
            throw new AsicException(AsicFailureKind.MissingSignature, "STX_ASIC_NO_SIGNATURES", "Container contains zero verifiable signatures.");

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

    private (AsicContainerKind Kind, string MediaType) ValidateMimetypeEntry()
    {
        if (_zipReader.Entries.Count == 0)
            throw new AsicException(AsicFailureKind.InvalidMimetype, "STX_ASIC_EMPTY_ARCHIVE", "Archive contains no entries.");

        XmlZipEntryInfo first = _zipReader.Entries[0];
        if (!string.Equals(first.NormalizedPath, AsicConstants.MimetypeEntryPath, StringComparison.Ordinal))
            throw new AsicException(AsicFailureKind.InvalidMimetype, "STX_ASIC_MIMETYPE_NOT_FIRST", $"First archive entry must be 'mimetype', found '{first.NormalizedPath}'.", first.NormalizedPath);

        if (first.UncompressedLength > MaxMimetypeProbeBytes || first.CompressedLength > MaxMimetypeProbeBytes)
            throw new AsicException(AsicFailureKind.InvalidMimetype, "STX_ASIC_MIMETYPE_TOO_LARGE", "Entry 'mimetype' exceeds maximum allowed length.", AsicConstants.MimetypeEntryPath);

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

            byte[] mimeBytes = ReadBoundedEntryBytes(AsicConstants.MimetypeEntryPath, MaxMimetypeProbeBytes, "STX_ASIC_MIMETYPE_TOO_LARGE");
            string detected = Encoding.ASCII.GetString(mimeBytes);
            AsicContainerKind kind;
            if (string.Equals(detected, AsicConstants.AsicSMediaType, StringComparison.Ordinal))
                kind = AsicContainerKind.AsicS;
            else if (string.Equals(detected, AsicConstants.AsicEMediaType, StringComparison.Ordinal))
                kind = AsicContainerKind.AsicE;
            else
                throw new AsicException(AsicFailureKind.InvalidMimetype, "STX_ASIC_MIMETYPE_UNKNOWN", $"Unrecognized ASiC mimetype '{detected}'.", AsicConstants.MimetypeEntryPath);

            // Now strictly enforce raw local header invariants (index 0, offset 0, stored method 0, zero extra field, no data descriptor).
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
            AllowedDigestAlgorithms = _options.AllowedDigestAlgorithms ?? defaults.AllowedDigestAlgorithms,
            AllowedCanonicalizationAlgorithms = _options.AllowedCanonicalizationAlgorithms ?? defaults.AllowedCanonicalizationAlgorithms,
            MinimumRsaKeySizeBits = _options.MinimumRsaKeySizeBits,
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
        using Stream stream = OpenZipEntryStream(path);
        using var ms = new MemoryStream(Math.Min(maxBytes, 4096));
        byte[] buffer = new byte[4096];
        int total = 0;
        while (true)
        {
            int toRead = Math.Min(buffer.Length, Math.Max(1, maxBytes - total + 1));
            int read = stream.Read(buffer, 0, toRead);
            if (read == 0)
                break;
            total += read;
            if (total > maxBytes)
                throw new AsicException(AsicFailureKind.LimitExceeded, limitCode, string.Create(CultureInfo.InvariantCulture, $"Entry '{path}' exceeds maximum allowed size ({maxBytes} bytes)."), path);
            ms.Write(buffer, 0, read);
        }
        return ms.ToArray();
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
            throw new AsicException(AsicFailureKind.MissingEntry, "STX_ASIC_ENTRY_NOT_VERIFIED", $"Entry '{path}' is not a verified payload entry.", path);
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
        return new AsicException(kind, $"STX_ASIC_ZIP_{ex.FailureKind}", ex.Message, ex.EntryPath, ex);
    }
}
