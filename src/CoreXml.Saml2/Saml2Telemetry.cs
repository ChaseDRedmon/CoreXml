using System.Diagnostics;
using CoreXml.Cryptography;

namespace CoreXml.Saml2;

internal static class Saml2Telemetry
{
    internal static Activity? StartActivity(string operation) =>
        XmlSecurityTelemetry.StartActivity("saml2", operation);

    internal static void RecordSuccess(
        Activity? activity,
        string operation,
        string? profileName,
        string? algorithmUri,
        XmlAlgorithmSecurityTier? securityTier,
        string? signerThumbprintSha256,
        string? replayKeyHashSha256,
        long startTimestamp,
        Saml2VerificationOptions options)
    {
        Action<XmlSecurityAuditEvent>? callback = options.AuditCallback;
        if (activity is null && callback is null && !XmlSecurityTelemetry.IsMetricsEnabled)
            return;

        XmlSecurityTelemetry.RecordSuccess(
            activity,
            "saml2",
            operation,
            profileName,
            algorithmUri,
            securityTier,
            signerThumbprintSha256,
            replayKeyHashSha256,
            startTimestamp,
            callback,
            callback is not null ? options.TimeProvider.GetUtcNow() : null);
    }

    internal static void RecordFailure(
        Activity? activity,
        string operation,
        Saml2Exception ex,
        long startTimestamp,
        Saml2VerificationOptions options)
    {
        Action<XmlSecurityAuditEvent>? callback = options.AuditCallback;
        if (activity is null && callback is null && !XmlSecurityTelemetry.IsMetricsEnabled)
            return;

        string stage = ex.FailureKind == Saml2FailureKind.ReplayDetected ? "replay" : "verify";
        XmlSecurityFailureKind mappedKind = ex.FailureKind switch
        {
            Saml2FailureKind.ReplayDetected or Saml2FailureKind.AuthenticationFailed or Saml2FailureKind.ConditionFailed or Saml2FailureKind.ValidityWindowFailed => XmlSecurityFailureKind.AuthenticationFailed,
            Saml2FailureKind.UntrustedSigner => XmlSecurityFailureKind.UntrustedSigner,
            Saml2FailureKind.LimitExceeded => XmlSecurityFailureKind.LimitExceeded,
            Saml2FailureKind.UnsupportedAlgorithm => XmlSecurityFailureKind.UnsupportedAlgorithm,
            Saml2FailureKind.SecurityViolation => XmlSecurityFailureKind.ProfileMismatch,
            Saml2FailureKind.AmbiguousTarget => XmlSecurityFailureKind.AmbiguousTarget,
            Saml2FailureKind.TargetNotFound => XmlSecurityFailureKind.TargetNotFound,
            _ => XmlSecurityFailureKind.InvalidInput,
        };

        XmlSecurityTelemetry.RecordFailure(
            activity,
            "saml2",
            operation,
            stage,
            mappedKind,
            ex.FailureCode,
            options.SignatureProfile.Name,
            startTimestamp,
            callback,
            callback is not null ? options.TimeProvider.GetUtcNow() : null);
    }
}
