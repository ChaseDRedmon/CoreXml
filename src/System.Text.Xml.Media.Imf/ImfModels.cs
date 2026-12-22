using System.Text.Xml.Cryptography;

namespace System.Text.Xml.Media.Imf;

/// <summary>Cryptographic hash algorithms supported for IMF asset fixity verification.</summary>
public enum ImfHashAlgorithm
{
    /// <summary>SHA-256 (recommended default).</summary>
    Sha256 = 0,

    /// <summary>SHA-384.</summary>
    Sha384 = 1,

    /// <summary>SHA-512.</summary>
    Sha512 = 2,
}

/// <summary>Configuration and resource limits for IMF package reading and fixity verification.</summary>
public sealed record ImfOptions
{
    /// <summary>Shared default IMF options.</summary>
    public static ImfOptions Default { get; } = new();

    /// <summary>Maximum UTF-8 XML size for VOLINDEX/ASSETMAP/PKL/CPL/OPL documents. Defaults to 16 MiB.</summary>
    public int MaxXmlBytes { get; init; } = 16 * 1024 * 1024;

    /// <summary>Maximum XML nesting depth. Defaults to 64.</summary>
    public int MaxDepth { get; init; } = 64;

    /// <summary>Maximum assets per ASSETMAP or PKL. Defaults to 10,000.</summary>
    public int MaxAssets { get; init; } = 10_000;

    /// <summary>Maximum pooled streaming buffer size in bytes for fixity hashing (O(1) heap). Defaults to 1 MiB.</summary>
    public int HashBufferBytes { get; init; } = 1024 * 1024;

    /// <summary>
    /// Opt-in flag enabling legacy non-cryptographic SHA-1 bit-rot checking ONLY in <see cref="ImfIntegrityVerifier"/>.
    /// Defaults to <see langword="false"/>. Never grants signature trust or bypasses XMLDSig SHA-1 rejection.
    /// </summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Evicted, XmlAlgorithmSecurityTier.LegacyCompat, Reason = "Non-cryptographic SHA-1 bit-rot checksum compatibility only; never use for cryptographic authenticity.")]
    public bool AllowLegacySha1BitRotCheck { get; init; }
}

/// <summary>Exception thrown when an IMF package document, path, digest, or signature violates policy.</summary>
public sealed class ImfException : FormatException
{
    /// <summary>Gets the stable machine-readable error code.</summary>
    public string ErrorCode { get; }

    /// <summary>Initializes a new <see cref="ImfException"/>.</summary>
    public ImfException(string errorCode, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(errorCode);
        ErrorCode = errorCode;
    }
}

/// <summary>IMF <c>VOLINDEX</c> document.</summary>
public sealed record ImfVolumeIndex(int Index, string RootPath);

/// <summary>Single chunk location within an IMF <c>ASSETMAP</c> asset entry.</summary>
public sealed record ImfChunk(string Path, int VolumeIndex = 1, long? Offset = null, long? Length = null);

/// <summary>Single asset entry within an IMF <c>ASSETMAP</c>.</summary>
public sealed record ImfAssetEntry(string Id, bool IsPackingList, IReadOnlyList<ImfChunk> Chunks);

/// <summary>IMF <c>ASSETMAP</c> document.</summary>
public sealed record ImfAssetMap(
    string Id,
    string? AnnotationText,
    string Creator,
    int VolumeCount,
    DateTimeOffset? IssueDate,
    string Issuer,
    IReadOnlyList<ImfAssetEntry> Assets);

/// <summary>Single asset entry within an IMF Packing List (<c>PKL</c>).</summary>
public sealed record ImfPackingListAsset(
    string Id,
    string? AnnotationText,
    string HashBase64,
    string HashAlgorithmUri,
    long Size,
    string MimeType,
    string? OriginalFileName);

/// <summary>IMF Packing List (<c>PKL</c>) document.</summary>
public sealed record ImfPackingList(
    string Id,
    string? AnnotationText,
    DateTimeOffset? IssueDate,
    string Issuer,
    string Creator,
    IReadOnlyList<ImfPackingListAsset> Assets,
    bool HasXmlSignature);

/// <summary>Resource reference inside an IMF Composition Playlist (<c>CPL</c>) sequence.</summary>
public sealed record ImfResource(
    string Id,
    string? TrackFileId,
    long IntrinsicDuration,
    long EntryPoint,
    long SourceDuration,
    string? EditRate);

/// <summary>Track sequence inside a <see cref="ImfSegment"/>.</summary>
public sealed record ImfSequence(string TrackId, string Kind, IReadOnlyList<ImfResource> Resources);

/// <summary>Segment inside an IMF Composition Playlist (<c>CPL</c>).</summary>
public sealed record ImfSegment(string Id, IReadOnlyList<ImfSequence> Sequences);

/// <summary>IMF Composition Playlist (<c>CPL</c>) document.</summary>
public sealed record ImfCompositionPlaylist(
    string Id,
    string? AnnotationText,
    DateTimeOffset? IssueDate,
    string Issuer,
    string Creator,
    string ContentTitle,
    string? ContentOriginator,
    string EditRate,
    IReadOnlyList<ImfSegment> Segments,
    bool HasXmlSignature);

/// <summary>Single macro inside an IMF Output Profile List (<c>OPL</c>).</summary>
public sealed record ImfOplMacro(string Name, string Kind, IReadOnlyDictionary<string, string> Parameters);

/// <summary>IMF Output Profile List (<c>OPL</c>) document.</summary>
public sealed record ImfOutputProfileList(
    string Id,
    string? AnnotationText,
    string CompositionPlaylistId,
    DateTimeOffset? IssueDate,
    string Issuer,
    string Creator,
    IReadOnlyList<ImfOplMacro> Macros);

/// <summary>Parsed Interoperable Master Package (IMP) loaded from disk under strict path confinement.</summary>
public sealed class ImfPackage
{
    /// <summary>Gets the canonical IMP root directory.</summary>
    public string RootDirectory { get; }

    /// <summary>Gets the parsed <c>VOLINDEX</c>.</summary>
    public ImfVolumeIndex VolumeIndex { get; }

    /// <summary>Gets the parsed <c>ASSETMAP</c>.</summary>
    public ImfAssetMap AssetMap { get; }

    /// <summary>Gets the parsed Packing Lists (<c>PKL</c>).</summary>
    public IReadOnlyList<ImfPackingList> PackingLists { get; }

    /// <summary>Gets the parsed Composition Playlists (<c>CPL</c>).</summary>
    public IReadOnlyList<ImfCompositionPlaylist> CompositionPlaylists { get; }

    /// <summary>Gets the parsed Output Profile Lists (<c>OPL</c>).</summary>
    public IReadOnlyList<ImfOutputProfileList> OutputProfileLists { get; }

    /// <summary>Initializes a new <see cref="ImfPackage"/>.</summary>
    public ImfPackage(
        string rootDirectory,
        ImfVolumeIndex volumeIndex,
        ImfAssetMap assetMap,
        IReadOnlyList<ImfPackingList> packingLists,
        IReadOnlyList<ImfCompositionPlaylist> compositionPlaylists,
        IReadOnlyList<ImfOutputProfileList> outputProfileLists)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        ArgumentNullException.ThrowIfNull(volumeIndex);
        ArgumentNullException.ThrowIfNull(assetMap);
        ArgumentNullException.ThrowIfNull(packingLists);
        ArgumentNullException.ThrowIfNull(compositionPlaylists);
        ArgumentNullException.ThrowIfNull(outputProfileLists);
        RootDirectory = rootDirectory;
        VolumeIndex = volumeIndex;
        AssetMap = assetMap;
        PackingLists = packingLists;
        CompositionPlaylists = compositionPlaylists;
        OutputProfileLists = outputProfileLists;
    }
}

/// <summary>Result of streaming asset fixity hashing.</summary>
public sealed record ImfDigestResult(
    ImfHashAlgorithm Algorithm,
    ReadOnlyMemory<byte> Digest,
    string Base64Digest,
    long BytesHashed);

/// <summary>Verification outcome for a single PKL asset entry.</summary>
public sealed record ImfAssetVerificationResult(
    string AssetId,
    bool IsValid,
    bool IsLegacyNonCryptographicCheck,
    string? FailureReason,
    long BytesHashed,
    string ExpectedBase64,
    string? ActualBase64);

/// <summary>Aggregate verification report for all assets in a Packing List.</summary>
public sealed class ImfPackageVerificationReport
{
    /// <summary>Gets the Packing List identifier.</summary>
    public string PackingListId { get; }

    /// <summary>Gets individual asset verification results.</summary>
    public IReadOnlyList<ImfAssetVerificationResult> Results { get; }

    /// <summary>Gets whether all verified assets succeeded.</summary>
    public bool AllValid { get; }

    /// <summary>Gets whether any asset used the legacy non-cryptographic SHA-1 bit-rot check.</summary>
    public bool UsedLegacyNonCryptographicHash { get; }

    /// <summary>Initializes a new <see cref="ImfPackageVerificationReport"/>.</summary>
    public ImfPackageVerificationReport(string packingListId, IReadOnlyList<ImfAssetVerificationResult> results)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packingListId);
        ArgumentNullException.ThrowIfNull(results);
        PackingListId = packingListId;
        Results = results;
        bool allValid = true;
        bool usedLegacy = false;
        for (int i = 0; i < results.Count; i++)
        {
            if (!results[i].IsValid) allValid = false;
            if (results[i].IsLegacyNonCryptographicCheck) usedLegacy = true;
        }
        AllValid = allValid;
        UsedLegacyNonCryptographicHash = usedLegacy;
    }
}

/// <summary>Disposable container pairing a parsed IMF document with its verified XMLDSig selection.</summary>
public sealed class ImfVerifiedDocument<T> : IDisposable
{
    /// <summary>Gets the parsed document derived exclusively from the verified XML payload.</summary>
    public T Document { get; }

    /// <summary>Gets the underlying <see cref="VerifiedXmlSelection"/>.</summary>
    public VerifiedXmlSelection Selection { get; }

    /// <summary>Initializes a new <see cref="ImfVerifiedDocument{T}"/>.</summary>
    public ImfVerifiedDocument(T document, VerifiedXmlSelection selection)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(selection);
        Document = document;
        Selection = selection;
    }

    /// <inheritdoc/>
    public void Dispose() => Selection.Dispose();
}
