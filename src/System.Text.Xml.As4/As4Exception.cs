namespace System.Text.Xml.As4;

/// <summary>Categorizes fail-closed ebMS 3.0 / AS4 protocol, MIME, compression, and security failures.</summary>
public enum As4FailureKind
{
    /// <summary>The ebMS 3.0 XML header, SOAP envelope, or MIME package is malformed or uses a prohibited construct.</summary>
    InvalidMessage = 1,

    /// <summary>A cardinality-1 header element or unique XML identifier (<c>wsu:Id</c>) was duplicated.</summary>
    DuplicateElement = 2,

    /// <summary>A MIME <c>Content-ID</c> or <c>cid:</c> part reference was duplicated.</summary>
    DuplicateContentId = 3,

    /// <summary>A MIME header contained CRLF, NUL, or forbidden control characters.</summary>
    MimeInjection = 4,

    /// <summary>A referenced <c>cid:</c> attachment part was missing from the MIME package.</summary>
    MissingAttachment = 5,

    /// <summary>An unexpected or unreferenced MIME attachment part was present in the package.</summary>
    UnreferencedAttachment = 6,

    /// <summary>Decompression exceeded <see cref="As4Limits.MaxUncompressedBytes"/>.</summary>
    CompressionLimitExceeded = 7,

    /// <summary>Decompression exceeded <see cref="As4Limits.MaxCompressionRatio"/>.</summary>
    CompressionRatioExceeded = 8,

    /// <summary>A GZip payload was malformed, truncated, corrupted, multi-member, or had trailing bytes.</summary>
    InvalidGzip = 9,

    /// <summary>The message omitted required signature, encryption, or timestamp protection demanded by the P-Mode.</summary>
    SecurityDowngrade = 10,

    /// <summary>The message specified a banned or non-allowlisted cryptographic algorithm or transform.</summary>
    AlgorithmNotAllowed = 11,

    /// <summary>The requested algorithm (such as Ed25519 or X25519) requires an opt-in custom provider not supplied by the caller.</summary>
    UnsupportedProvider = 12,

    /// <summary>The <c>wsu:Timestamp</c> was missing, malformed, expired, not yet valid, or exceeded allowed age/skew.</summary>
    TimestampInvalid = 13,

    /// <summary>The message identifier was rejected as a replay or the replay cache was saturated.</summary>
    ReplayDetected = 14,

    /// <summary>Signature verification or signer trust evaluation failed.</summary>
    SignatureFailed = 15,

    /// <summary>Authenticated attachment decryption failed.</summary>
    DecryptionFailed = 16,

    /// <summary>An NRR receipt did not match the verified user message identifier or reference digests.</summary>
    ReceiptMismatch = 17,

    /// <summary>A configured structural, MIME, or byte-size limit was exceeded.</summary>
    LimitExceeded = 18,

    /// <summary>The message metadata did not match the expected P-Mode bindings.</summary>
    PModeMismatch = 19,
}

/// <summary>Represents a fail-closed AS4 protocol or security exception with a privacy-safe message and constant diagnostic code.</summary>
public sealed class As4Exception : Exception
{
    /// <summary>Gets the failure category.</summary>
    public As4FailureKind FailureKind { get; }

    /// <summary>Gets a constant, bounded diagnostic code suitable for telemetry without disclosing payloads or keys.</summary>
    public string FailureCode { get; }

    /// <summary>Initializes a new <see cref="As4Exception"/>.</summary>
    public As4Exception(As4FailureKind failureKind, string failureCode, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        if (!Enum.IsDefined(failureKind))
            throw new ArgumentOutOfRangeException(nameof(failureKind));
        ArgumentException.ThrowIfNullOrWhiteSpace(failureCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        FailureKind = failureKind;
        FailureCode = failureCode;
    }

    internal static As4Exception Create(As4FailureKind kind, string code, Exception? inner = null) =>
        new(kind, code, GetSafeMessage(kind), inner);

    internal static string GetSafeMessage(As4FailureKind kind) => kind switch
    {
        As4FailureKind.InvalidMessage => "The ebMS 3.0 / AS4 message is invalid or uses a prohibited construct.",
        As4FailureKind.DuplicateElement => "The AS4 message contains a duplicate element or identifier.",
        As4FailureKind.DuplicateContentId => "The AS4 message contains a duplicate Content-ID attachment reference.",
        As4FailureKind.MimeInjection => "The AS4 MIME header contains forbidden control or line-break characters.",
        As4FailureKind.MissingAttachment => "A referenced AS4 attachment part is missing from the MIME package.",
        As4FailureKind.UnreferencedAttachment => "The AS4 MIME package contains an unreferenced attachment part.",
        As4FailureKind.CompressionLimitExceeded => "AS4 GZip decompression exceeded the maximum uncompressed byte limit.",
        As4FailureKind.CompressionRatioExceeded => "AS4 GZip decompression exceeded the maximum compression ratio.",
        As4FailureKind.InvalidGzip => "The AS4 GZip attachment payload is invalid or contains unsupported trailing/multi-member data.",
        As4FailureKind.SecurityDowngrade => "The AS4 message does not satisfy the security protection required by the P-Mode.",
        As4FailureKind.AlgorithmNotAllowed => "The AS4 message specifies a cryptographic algorithm or transform not allowed by the security profile.",
        As4FailureKind.UnsupportedProvider => "The requested AS4 cryptographic algorithm requires an opt-in custom provider.",
        As4FailureKind.TimestampInvalid => "The AS4 message timestamp is missing, malformed, or outside the accepted validity window.",
        As4FailureKind.ReplayDetected => "The AS4 message identifier was rejected by replay protection.",
        As4FailureKind.SignatureFailed => "AS4 message signature verification or trust evaluation failed.",
        As4FailureKind.DecryptionFailed => "AS4 attachment decryption failed.",
        As4FailureKind.ReceiptMismatch => "The AS4 non-repudiation receipt does not match the verified message digests.",
        As4FailureKind.LimitExceeded => "The AS4 message exceeded a configured resource limit.",
        As4FailureKind.PModeMismatch => "The AS4 message metadata does not match the configured P-Mode.",
        _ => "AS4 message processing failed.",
    };
}
