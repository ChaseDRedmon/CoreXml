namespace System.Text.Xml.Epub;

/// <summary>Categorizes EPUB container, validation, security, and font de-obfuscation failures.</summary>
public enum EpubFailureKind
{
    /// <summary>Unspecified EPUB failure.</summary>
    Unspecified = 0,

    /// <summary>The OCF <c>mimetype</c> entry is missing, compressed, displaced, or has the wrong media type.</summary>
    InvalidMimetype = 1,

    /// <summary>The <c>META-INF/container.xml</c> file is missing, malformed, or violates OCF rules.</summary>
    InvalidContainer = 2,

    /// <summary>An entry or reference path is unsafe, malformed, or escapes the package root.</summary>
    InvalidPath = 3,

    /// <summary>An OPF package document is missing, malformed, or violates structural rules.</summary>
    InvalidPackageDocument = 4,

    /// <summary>A duplicate manifest ID, spine IDREF, rootfile, or XML policy element was encountered.</summary>
    DuplicateId = 5,

    /// <summary>Multiple manifest items resolve to the same container path (exact or ASCII case-insensitive).</summary>
    DuplicateHref = 6,

    /// <summary>A manifest fallback chain contains a cycle or exceeds the configured depth cap.</summary>
    FallbackCycle = 7,

    /// <summary>A legacy or weak DRM/signature algorithm (such as AES-CBC, SHA-1, or RSA-PKCS1-v1.5) was rejected fail-closed.</summary>
    UnsupportedLegacyDrm = 8,

    /// <summary>An encryption descriptor targeted a forbidden OCF entry (<c>mimetype</c>, <c>META-INF/container.xml</c>, or <c>META-INF/encryption.xml</c>).</summary>
    ForbiddenEncryptedEntry = 9,

    /// <summary>A security policy check failed (such as DTD prohibition, SSRF blocking, or untrusted signature).</summary>
    SecurityViolation = 10,

    /// <summary>A configured resource or expansion limit was exceeded.</summary>
    LimitExceeded = 11,

    /// <summary>Invalid input was supplied to <see cref="EpubFontDeobfuscator"/>.</summary>
    InvalidFontDeobfuscationInput = 12,
}

/// <summary>Represents a structured EPUB container, parsing, or security failure.</summary>
public sealed class EpubException : Exception
{
    /// <summary>Initializes a new instance of <see cref="EpubException"/>.</summary>
    public EpubException(EpubFailureKind failureKind, string message, string? entryPath = null, Exception? innerException = null)
        : base(message, innerException)
    {
        FailureKind = failureKind;
        EntryPath = entryPath;
    }

    /// <summary>Gets the failure category.</summary>
    public EpubFailureKind FailureKind { get; }

    /// <summary>Gets the optional container entry path associated with the failure.</summary>
    public string? EntryPath { get; }
}

/// <summary>Severity level for EPUB validation diagnostics.</summary>
public enum EpubSeverity
{
    /// <summary>Validation or security error causing <see cref="EpubValidationResult.IsValid"/> to be <see langword="false"/>.</summary>
    Error = 0,

    /// <summary>Non-fatal issue or stripped unsafe SVG content.</summary>
    Warning = 1,

    /// <summary>Informational notice such as CSP/sanitization guidance or non-cryptographic font obfuscation detection.</summary>
    Information = 2,
}

/// <summary>A single diagnostic produced by <see cref="EpubValidator"/>.</summary>
public sealed record EpubDiagnostic(EpubSeverity Severity, string Code, string Message, string? EntryPath = null)
{
    /// <inheritdoc />
    public override string ToString() =>
        EntryPath is null
            ? $"[{Severity}] {Code}: {Message}"
            : $"[{Severity}] {Code} ({EntryPath}): {Message}";
}
