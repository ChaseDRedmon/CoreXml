using System.Diagnostics;

namespace CoreXml.Cryptography.XAdES;

internal static class XadesTelemetry
{
    internal static Activity? StartActivity(string operation) =>
        XmlSecurityTelemetry.StartActivity("xades", operation);

    internal static void RecordSuccess(
        Activity? activity,
        string? algorithmUri,
        XmlAlgorithmSecurityTier? securityTier,
        string? signerThumbprintSha256,
        long startTimestamp,
        XadesVerificationOptions options)
    {
        Action<XmlSecurityAuditEvent>? callback = options.AuditCallback;
        if (activity is null && callback is null && !XmlSecurityTelemetry.IsMetricsEnabled)
            return;

        XmlSecurityTelemetry.RecordSuccess(
            activity,
            "xades",
            "verify",
            profileName: null,
            algorithmUri,
            securityTier,
            signerThumbprintSha256,
            replayKeyHashSha256: null,
            startTimestamp,
            callback,
            options.EvaluationTimeUtc);
    }

    internal static void RecordFailure(
        Activity? activity,
        XmlSecurityException ex,
        long startTimestamp,
        XadesVerificationOptions options)
    {
        Action<XmlSecurityAuditEvent>? callback = options.AuditCallback;
        if (activity is null && callback is null && !XmlSecurityTelemetry.IsMetricsEnabled)
            return;

        XmlSecurityTelemetry.RecordFailure(
            activity,
            "xades",
            "verify",
            "verify",
            ex.FailureKind,
            ex.FailureCode,
            profileName: null,
            startTimestamp,
            callback,
            options.EvaluationTimeUtc);
    }
}
