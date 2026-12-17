namespace System.Text.Xml.Cryptography;

/// <summary>Categorizes bounded, privacy-safe XML security failures without disclosing sensitive input or oracle details.</summary>
public enum XmlSecurityFailureKind
{
    /// <summary>The XML input is malformed, truncated, or uses prohibited features such as DTDs.</summary>
    InvalidInput = 1,

    /// <summary>The XML input exceeded a configured byte, structural, cryptographic, or aggregate work limit.</summary>
    LimitExceeded = 2,

    /// <summary>The message structure, transforms, or reference form does not match the selected protection profile.</summary>
    ProfileMismatch = 3,

    /// <summary>Multiple matching elements or duplicate ID attributes make the authenticated target ambiguous.</summary>
    AmbiguousTarget = 4,

    /// <summary>The expected target element or signature was not found at the required location.</summary>
    TargetNotFound = 5,

    /// <summary>The message requested an algorithm URI or parameter set outside the immutable profile allowlist.</summary>
    UnsupportedAlgorithm = 6,

    /// <summary>The current operating system or cryptographic provider does not support the required algorithm.</summary>
    UnsupportedProvider = 7,

    /// <summary>The signer did not satisfy the caller-supplied trust policy.</summary>
    UntrustedSigner = 8,

    /// <summary>Cryptographic signature verification or authenticated decryption failed.</summary>
    AuthenticationFailed = 9,

    /// <summary>The bounded concurrent security operation gate is saturated.</summary>
    ConcurrencyLimitExceeded = 10,
}

/// <summary>Represents a fail-closed XML security failure with a privacy-safe public message and constant internal diagnostic code.</summary>
public sealed class XmlSecurityException : Exception
{
    /// <summary>Gets the privacy-safe failure category.</summary>
    public XmlSecurityFailureKind FailureKind { get; }

    /// <summary>Gets a constant, bounded diagnostic code suitable for telemetry without exposing keys or message data.</summary>
    public string FailureCode { get; }

    /// <summary>Initializes a new <see cref="XmlSecurityException"/> with a failure category, constant code, and privacy-safe message.</summary>
    public XmlSecurityException(XmlSecurityFailureKind failureKind, string failureCode, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        if (!Enum.IsDefined(failureKind))
            throw new ArgumentOutOfRangeException(nameof(failureKind));
        ArgumentException.ThrowIfNullOrWhiteSpace(failureCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        FailureKind = failureKind;
        FailureCode = failureCode;
    }

    internal static XmlSecurityException Create(XmlSecurityFailureKind kind, string code, Exception? inner = null) =>
        new(kind, code, GetSafeMessage(kind), inner);

    internal static XmlSecurityException FromProcessingException(XmlProcessingException ex) =>
        ex.FailureKind switch
        {
            XmlProcessingFailureKind.MaxDepthExceeded => Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_DEPTH", ex),
            XmlProcessingFailureKind.MaxAttributesExceeded => Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_ATTRIBUTES", ex),
            XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded => Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_NAMESPACES", ex),
            XmlProcessingFailureKind.MaxNameLengthExceeded or XmlProcessingFailureKind.MaxSizeExceeded => Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_READER", ex),
            XmlProcessingFailureKind.DtdProhibited => Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_DTD_PROHIBITED", ex),
            _ => Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML", ex),
        };

    internal static string GetSafeMessage(XmlSecurityFailureKind kind) => kind switch
    {
        XmlSecurityFailureKind.InvalidInput => "The XML security input is invalid or uses a prohibited construct.",
        XmlSecurityFailureKind.LimitExceeded => "The XML security input exceeded a configured resource limit.",
        XmlSecurityFailureKind.ProfileMismatch => "The XML message does not satisfy the required security profile.",
        XmlSecurityFailureKind.AmbiguousTarget => "The XML security target or identifier is ambiguous.",
        XmlSecurityFailureKind.TargetNotFound => "The required XML security target was not found.",
        XmlSecurityFailureKind.UnsupportedAlgorithm => "The XML message specifies an algorithm not permitted by the security profile.",
        XmlSecurityFailureKind.UnsupportedProvider => "The required cryptographic provider or algorithm is unavailable on this platform.",
        XmlSecurityFailureKind.UntrustedSigner => "The XML signer did not satisfy the configured trust policy.",
        XmlSecurityFailureKind.AuthenticationFailed => "XML cryptographic authentication failed.",
        XmlSecurityFailureKind.ConcurrencyLimitExceeded => "The configured concurrent XML security admission limit was exceeded.",
        _ => "XML security processing failed.",
    };
}
