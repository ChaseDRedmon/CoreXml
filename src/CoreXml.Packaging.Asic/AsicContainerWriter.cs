using System.Buffers;
using System.Globalization;
using System.IO.Compression;
using CoreXml.Cryptography;
using CoreXml.Cryptography.XAdES;
using CoreXml.Packaging.Zip;

namespace CoreXml.Packaging.Asic;

/// <summary>
/// Writes offline-first ETSI EN 319 162-1 V1.1.1 ASiC-S and ASiC-E signed containers
/// over <see cref="XmlZipPackageWriter"/> and <see cref="XadesSigner"/>.
/// </summary>
public static class AsicContainerWriter
{
    /// <summary>
    /// Creates and signs an ASiC-S or ASiC-E ZIP container writing directly to <paramref name="destination"/>.
    /// </summary>
    public static async ValueTask CreateAndSignAsync(
        Stream destination,
        IReadOnlyList<AsicEntryInput> entries,
        XmlSigningCredentials credentials,
        AsicSigningOptions? options = null,
        bool leaveOpen = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(credentials);
        if (!destination.CanWrite)
            throw new ArgumentException("Destination stream must be writable.", nameof(destination));

        cancellationToken.ThrowIfCancellationRequested();

        AsicSigningOptions effective = options ?? new AsicSigningOptions();
        AsicLimits limits = effective.Limits;

        if (!Enum.IsDefined(effective.Kind))
            throw new ArgumentOutOfRangeException(nameof(options), "Invalid ASiC container kind.");

        if (!Enum.IsDefined(effective.CompressionLevel))
            throw new ArgumentOutOfRangeException(nameof(options), "Invalid compression level.");

        if (entries.Count == 0)
            throw new AsicException(AsicFailureKind.InvalidContainer, "CXML_ASIC_NO_ENTRIES", "At least one payload entry is required.");

        if (effective.Kind == AsicContainerKind.AsicS && entries.Count != 1)
            throw new AsicException(AsicFailureKind.InvalidContainer, "CXML_ASIC_ASICS_ENTRY_COUNT", "ASiC-S requires exactly one root-level payload entry.");

        int metadataEntries = effective.Kind == AsicContainerKind.AsicE ? 3 : 2;
        if ((long)entries.Count + metadataEntries > limits.MaxEntries)
            throw new AsicException(AsicFailureKind.LimitExceeded, "CXML_ASIC_LIMIT_ENTRIES", "Total archive entry count including ASiC metadata exceeds MaxEntries.");

        int requiredRefs = effective.Kind == AsicContainerKind.AsicE ? entries.Count + 2 : 2;
        if (requiredRefs > limits.MaxReferencesPerSignature)
            throw new AsicException(AsicFailureKind.LimitExceeded, "CXML_ASIC_LIMIT_REFERENCES", "Entry count exceeds MaxReferencesPerSignature.");

        string sigEntryPath = effective.SignaturesEntryPath;
        if (string.IsNullOrEmpty(sigEntryPath) || !AsicUriCodec.IsAllowedSignatureEntryPath(sigEntryPath, effective.Kind))
            throw new AsicException(AsicFailureKind.InvalidPath, "CXML_ASIC_INVALID_SIG_PATH", $"Signature entry path '{sigEntryPath}' is not allowed for {effective.Kind}.", sigEntryPath);

        // Validate all payload entries up front before emitting bytes.
        var caseSeen = new HashSet<string>(entries.Count, StringComparer.OrdinalIgnoreCase);
        long totalPayloadBytes = 0;
        for (int i = 0; i < entries.Count; i++)
        {
            AsicEntryInput? entry = entries[i] ?? throw new ArgumentException(string.Create(CultureInfo.InvariantCulture, $"Entry at index {i} is null."), nameof(entries));
            _ = AsicUriCodec.ValidateEntryPath(entry.Path, limits.MaxPathLength, allowSubdirectories: effective.Kind == AsicContainerKind.AsicE);
            if (AsicUriCodec.IsMetaInfPath(entry.Path))
                throw new AsicException(AsicFailureKind.InvalidPath, "CXML_ASIC_PAYLOAD_METAINF_FORBIDDEN", "Payload entries cannot reside under META-INF/.", entry.Path);
            if (string.Equals(entry.Path, AsicConstants.MimetypeEntryPath, StringComparison.OrdinalIgnoreCase))
                throw new AsicException(AsicFailureKind.InvalidPath, "CXML_ASIC_PAYLOAD_MIMETYPE_FORBIDDEN", "Payload entries cannot be named 'mimetype'.", entry.Path);
            if (!caseSeen.Add(entry.Path))
                throw new AsicException(AsicFailureKind.InvalidPath, "CXML_ASIC_DUPLICATE_ENTRY", $"Duplicate or case-colliding payload entry '{entry.Path}'.", entry.Path);

            if (entry.CompressionLevel is { } entryLevel && !Enum.IsDefined(entryLevel))
                throw new ArgumentOutOfRangeException(nameof(entries), "Invalid compression level on ASiC entry.");

            if (!limits.AllowNestedArchives && XmlZipPathValidator.HasNestedArchiveExtension(entry.Path.AsSpan()))
                throw new AsicException(AsicFailureKind.ZipPackageError, "CXML_ASIC_ZIP_NestedArchive", $"Nested archive entry '{entry.Path}' is disallowed by AsicLimits.AllowNestedArchives.", entry.Path);

            if (effective.Kind == AsicContainerKind.AsicE)
                AsicUriCodec.ValidateMediaType(entry.MediaType, entry.Path);

            if (entry.Content.Length > limits.MaxEntryBytes)
                throw new AsicException(AsicFailureKind.LimitExceeded, "CXML_ASIC_LIMIT_ENTRY_BYTES", $"Entry '{entry.Path}' exceeds MaxEntryBytes.", entry.Path);

            totalPayloadBytes += entry.Content.Length;
            if (totalPayloadBytes > limits.MaxTotalBytes)
                throw new AsicException(AsicFailureKind.LimitExceeded, "CXML_ASIC_LIMIT_TOTAL_BYTES", "Aggregate payload bytes exceed MaxTotalBytes.", entry.Path);
        }

        string mediaType = effective.Kind == AsicContainerKind.AsicS
            ? AsicConstants.AsicSMediaType
            : AsicConstants.AsicEMediaType;

        // Build manifest XML for ASiC-E and detached resource list in deterministic order.
        using XmlPooledBufferWriter? manifestBuffer = effective.Kind == AsicContainerKind.AsicE
            ? new XmlPooledBufferWriter(Math.Max(512, entries.Count * 128 + 256), zeroBuffersOnDispose: true)
            : null;
        var resources = new List<XmlDetachedResource>(effective.Kind == AsicContainerKind.AsicE ? entries.Count + 1 : 1);
        for (int i = 0; i < entries.Count; i++)
        {
            AsicEntryInput entry = entries[i];
            string uri = AsicUriCodec.EncodeEntryPathToReferenceUri(entry.Path, limits.MaxPathLength);
            resources.Add(XmlDetachedResource.FromBinary(uri, entry.Content));
        }

        if (manifestBuffer is not null)
            AsicManifestCodec.WriteManifest(manifestBuffer, entries, mediaType, limits);

        using IMemoryOwner<byte>? manifestLease = manifestBuffer?.LeaseWrittenMemory();
        if (manifestLease is not null)
        {
            string manifestUri = AsicUriCodec.EncodeEntryPathToReferenceUri(AsicConstants.ManifestEntryPath, limits.MaxPathLength);
            resources.Add(XmlDetachedResource.FromBinary(manifestUri, manifestLease.Memory));
        }

        // Compute XAdES detached signature covering all payload entries (and META-INF/manifest.xml for ASiC-E).
        var xadesOptions = new XadesSigningOptions
        {
            Level = effective.XadesLevel,
            Packaging = XadesPackaging.Detached,
            SignatureAlgorithm = effective.SignatureAlgorithm,
            SignatureAlgorithmUri = effective.SignatureAlgorithmUri,
            CryptoProviders = effective.CryptoProviders,
            DigestAlgorithm = effective.DigestAlgorithm,
            CanonicalizationAlgorithm = effective.CanonicalizationAlgorithm,
            SigningTimeUtc = effective.SigningTimeUtc,
            IncludeKeyInfoCertificate = effective.IncludeKeyInfoCertificate,
            TimestampClient = effective.TimestampClient,
            TimestampDigestAlgorithm = effective.TimestampDigestAlgorithm,
            ArchiveTimestampDigestAlgorithm = effective.ArchiveTimestampDigestAlgorithm,
            RevocationProvider = effective.RevocationProvider,
            MinimumRsaKeySizeBits = effective.MinimumRsaKeySizeBits,
            AllowedEcCurves = effective.AllowedEcCurves,
            Limits = limits.ToXadesLimits() with { MaxDetachedPayloadBytes = limits.MaxEntryBytes },
        };

        using var signatureBuffer = new XmlPooledBufferWriter(4096, zeroBuffersOnDispose: true);
        try
        {
            await XadesSigner.SignDetachedAsync(signatureBuffer, resources, credentials, xadesOptions, cancellationToken).ConfigureAwait(false);
        }
        catch (XmlSecurityException ex)
        {
            AsicFailureKind kind = ex.FailureKind == XmlSecurityFailureKind.LimitExceeded
                ? AsicFailureKind.LimitExceeded
                : AsicFailureKind.SignatureVerificationFailed;
            throw new AsicException(kind, ex.FailureCode, ex.Message, sigEntryPath, ex);
        }

        using var wrappedSignaturesBuffer = new XmlPooledBufferWriter(signatureBuffer.WrittenCount + 256, zeroBuffersOnDispose: true);
        AsicSignaturesXmlCodec.WrapSignatures(wrappedSignaturesBuffer, signatureBuffer.WrittenSpan, limits);

        // Emit container via CoreXml.Packaging.Zip.
        try
        {
            XmlZipPackageLimits zipLimits = limits.ToZipLimits();
            using XmlZipPackageWriter zipWriter = XmlZipPackageWriter.Create(destination, zipLimits, leaveOpen);
            zipWriter.WriteStoredFirstEntry(mediaType, AsicConstants.MimetypeEntryPath);

            for (int i = 0; i < entries.Count; i++)
            {
                AsicEntryInput entry = entries[i];
                CompressionLevel level = entry.CompressionLevel ?? effective.CompressionLevel;
                zipWriter.AddEntry(entry.Path, entry.Content.Span, level);
            }

            if (manifestBuffer is not null)
                zipWriter.AddEntry(AsicConstants.ManifestEntryPath, manifestBuffer.WrittenSpan, effective.CompressionLevel);

            zipWriter.AddEntry(sigEntryPath, wrappedSignaturesBuffer.WrittenSpan, effective.CompressionLevel);
            zipWriter.Finish();
        }
        catch (XmlZipPackageException ex)
        {
            AsicFailureKind kind = ex.FailureKind switch
            {
                XmlZipPackageFailureKind.MaxEntriesExceeded
                    or XmlZipPackageFailureKind.MaxEntryBytesExceeded
                    or XmlZipPackageFailureKind.MaxTotalBytesExceeded
                    or XmlZipPackageFailureKind.CompressionRatioExceeded => AsicFailureKind.LimitExceeded,
                XmlZipPackageFailureKind.InvalidPath => AsicFailureKind.InvalidPath,
                XmlZipPackageFailureKind.InvalidStoredFirstEntry => AsicFailureKind.InvalidMimetype,
                _ => AsicFailureKind.ZipPackageError,
            };
            throw new AsicException(kind, $"CXML_ASIC_ZIP_{ex.FailureKind}", ex.Message, ex.EntryPath, ex);
        }
    }
}
