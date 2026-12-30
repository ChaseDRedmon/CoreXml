using System.Diagnostics;
using CoreXml.Cryptography;

namespace CoreXml.As4;

internal static class As4Telemetry
{
    internal static Activity? StartActivity(string operation) =>
        XmlSecurityTelemetry.StartActivity("as4", operation);

    internal static void RecordSuccess(
        Activity? activity,
        string? profileName,
        string? algorithmUri,
        XmlAlgorithmSecurityTier? securityTier,
        string? signerThumbprintSha256,
        string? replayKeyHashSha256,
        long startTimestamp,
        As4ValidationOptions options)
    {
        Action<XmlSecurityAuditEvent>? callback = options.AuditCallback;
        if (activity is null && callback is null && !XmlSecurityTelemetry.IsMetricsEnabled)
            return;

        XmlSecurityTelemetry.RecordSuccess(
            activity,
            "as4",
            "validate",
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
        As4Exception ex,
        long startTimestamp,
        As4ValidationOptions options)
    {
        Action<XmlSecurityAuditEvent>? callback = options.AuditCallback;
        if (activity is null && callback is null && !XmlSecurityTelemetry.IsMetricsEnabled)
            return;

        string stage = ex.FailureKind == As4FailureKind.ReplayDetected ? "replay" : "validate";
        XmlSecurityFailureKind mappedKind = ex.FailureKind switch
        {
            As4FailureKind.ReplayDetected or As4FailureKind.SignatureFailed or As4FailureKind.DecryptionFailed or As4FailureKind.TimestampInvalid => XmlSecurityFailureKind.AuthenticationFailed,
            As4FailureKind.AlgorithmNotAllowed => XmlSecurityFailureKind.UnsupportedAlgorithm,
            As4FailureKind.UnsupportedProvider => XmlSecurityFailureKind.UnsupportedProvider,
            As4FailureKind.CompressionLimitExceeded or As4FailureKind.CompressionRatioExceeded or As4FailureKind.LimitExceeded => XmlSecurityFailureKind.LimitExceeded,
            As4FailureKind.DuplicateElement or As4FailureKind.DuplicateContentId => XmlSecurityFailureKind.AmbiguousTarget,
            As4FailureKind.SecurityDowngrade or As4FailureKind.PModeMismatch or As4FailureKind.ReceiptMismatch => XmlSecurityFailureKind.ProfileMismatch,
            _ => XmlSecurityFailureKind.InvalidInput,
        };

        XmlSecurityTelemetry.RecordFailure(
            activity,
            "as4",
            "validate",
            stage,
            mappedKind,
            ex.FailureCode,
            options.PMode.SecurityProfile.Name,
            startTimestamp,
            callback,
            callback is not null ? options.TimeProvider.GetUtcNow() : null);
    }
}
