using CoreXml.Cryptography;

namespace CoreXml.Saml2;

/// <summary>Categorizes fail-closed SAML 2.0 protocol, metadata, binding, and security failures.</summary>
public enum Saml2FailureKind
{
    /// <summary>The SAML XML, query string, Base64, or DEFLATE payload is malformed or invalid.</summary>
    InvalidInput = 1,

    /// <summary>The payload exceeded a configured byte, depth, entity, assertion, or compression-ratio limit.</summary>
    LimitExceeded = 2,

    /// <summary>The message structure, binding order, or element placement violated SAML 2.0 security rules.</summary>
    SecurityViolation = 3,

    /// <summary>Duplicate ID attributes or multiple candidate assertions/signatures made the target ambiguous.</summary>
    AmbiguousTarget = 4,

    /// <summary>A required SAML element or attribute was not found.</summary>
    TargetNotFound = 5,

    /// <summary>The message requested a disallowed, weak, or unsupported cryptographic algorithm.</summary>
    UnsupportedAlgorithm = 6,

    /// <summary>The signer failed the configured trust policy or key lookup.</summary>
    UntrustedSigner = 7,

    /// <summary>Signature verification or authenticated decryption failed.</summary>
    AuthenticationFailed = 8,

    /// <summary>The metadata or assertion validity window is expired or not yet valid.</summary>
    ValidityWindowFailed = 9,

    /// <summary>An assertion condition (audience, recipient, or InResponseTo) did not match expectations.</summary>
    ConditionFailed = 10,

    /// <summary>The assertion identifier was already observed or could not be recorded safely in the replay cache.</summary>
    ReplayDetected = 11,
}

/// <summary>Represents a fail-closed SAML 2.0 failure with a privacy-safe message and constant diagnostic code.</summary>
public sealed class Saml2Exception : Exception
{
    /// <summary>Gets the failure category.</summary>
    public Saml2FailureKind FailureKind { get; }

    /// <summary>Gets the constant diagnostic code identifying the failure reason.</summary>
    public string FailureCode { get; }

    /// <summary>Initializes a new <see cref="Saml2Exception"/>.</summary>
    public Saml2Exception(Saml2FailureKind failureKind, string failureCode, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        if (!Enum.IsDefined(failureKind))
            throw new ArgumentOutOfRangeException(nameof(failureKind));
        ArgumentException.ThrowIfNullOrWhiteSpace(failureCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        FailureKind = failureKind;
        FailureCode = failureCode;
    }

    internal static Saml2Exception Create(Saml2FailureKind kind, string code, Exception? inner = null) =>
        new(kind, code, GetSafeMessage(kind), inner);

    internal static Saml2Exception FromXmlSecurity(XmlSecurityException ex)
    {
        Saml2FailureKind kind = ex.FailureKind switch
        {
            XmlSecurityFailureKind.InvalidInput => Saml2FailureKind.InvalidInput,
            XmlSecurityFailureKind.LimitExceeded or XmlSecurityFailureKind.ConcurrencyLimitExceeded => Saml2FailureKind.LimitExceeded,
            XmlSecurityFailureKind.ProfileMismatch => Saml2FailureKind.SecurityViolation,
            XmlSecurityFailureKind.AmbiguousTarget => Saml2FailureKind.AmbiguousTarget,
            XmlSecurityFailureKind.TargetNotFound => Saml2FailureKind.TargetNotFound,
            XmlSecurityFailureKind.UnsupportedAlgorithm or XmlSecurityFailureKind.UnsupportedProvider => Saml2FailureKind.UnsupportedAlgorithm,
            XmlSecurityFailureKind.UntrustedSigner => Saml2FailureKind.UntrustedSigner,
            XmlSecurityFailureKind.AuthenticationFailed => Saml2FailureKind.AuthenticationFailed,
            _ => Saml2FailureKind.SecurityViolation,
        };
        return new Saml2Exception(kind, ex.FailureCode, GetSafeMessage(kind), ex);
    }

    internal static Saml2Exception FromXmlProcessing(XmlProcessingException ex)
    {
        Saml2FailureKind kind = ex.FailureKind switch
        {
            XmlProcessingFailureKind.MaxDepthExceeded or
            XmlProcessingFailureKind.MaxAttributesExceeded or
            XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded or
            XmlProcessingFailureKind.MaxNameLengthExceeded or
            XmlProcessingFailureKind.MaxSizeExceeded => Saml2FailureKind.LimitExceeded,
            XmlProcessingFailureKind.DtdProhibited => Saml2FailureKind.SecurityViolation,
            _ => Saml2FailureKind.InvalidInput,
        };
        string code = ex.FailureKind == XmlProcessingFailureKind.DtdProhibited
            ? "CXML_SAML2_DTD_PROHIBITED"
            : "CXML_SAML2_MALFORMED_XML";
        return new Saml2Exception(kind, code, GetSafeMessage(kind), ex);
    }

    private static string GetSafeMessage(Saml2FailureKind kind) => kind switch
    {
        Saml2FailureKind.InvalidInput => "The SAML 2.0 input is malformed or invalid.",
        Saml2FailureKind.LimitExceeded => "The SAML 2.0 input exceeded a configured resource limit.",
        Saml2FailureKind.SecurityViolation => "The SAML 2.0 message violated a security invariant.",
        Saml2FailureKind.AmbiguousTarget => "The SAML 2.0 target or identifier is ambiguous.",
        Saml2FailureKind.TargetNotFound => "A required SAML 2.0 element or attribute was not found.",
        Saml2FailureKind.UnsupportedAlgorithm => "The SAML 2.0 message specifies a disallowed or unsupported algorithm.",
        Saml2FailureKind.UntrustedSigner => "The SAML 2.0 signer did not satisfy the trust policy.",
        Saml2FailureKind.AuthenticationFailed => "SAML 2.0 cryptographic authentication failed.",
        Saml2FailureKind.ValidityWindowFailed => "The SAML 2.0 metadata or assertion validity check failed.",
        Saml2FailureKind.ConditionFailed => "A SAML 2.0 assertion condition check failed.",
        Saml2FailureKind.ReplayDetected => "The SAML 2.0 assertion was rejected as a replay.",
        _ => "SAML 2.0 processing failed.",
    };
}
