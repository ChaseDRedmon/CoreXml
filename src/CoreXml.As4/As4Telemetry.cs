using System.Diagnostics;
using System.Diagnostics.Metrics;
using CoreXml.Cryptography;

namespace CoreXml.As4;

internal static class As4Telemetry
{
    private static readonly ActivitySource s_activitySource = new(XmlSecurityTelemetry.ActivitySourceName);
    private static readonly Meter s_meter = new(XmlSecurityTelemetry.MeterName);
    private static readonly Counter<long> s_decisions = s_meter.CreateCounter<long>(
        "corexml.security.decisions",
        "{decision}",
        "Count of CoreXml security verification and decryption decisions.");
    private static readonly Histogram<double> s_durationMs = s_meter.CreateHistogram<double>(
        "corexml.security.duration",
        "ms",
        "Duration of CoreXml security operations in milliseconds.");

    internal static Activity? StartActivity(string operation) =>
        s_activitySource.HasListeners()
            ? s_activitySource.StartActivity($"as4.{operation}", ActivityKind.Internal)
            : null;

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
        if (activity is null && callback is null && !s_decisions.Enabled && !s_durationMs.Enabled)
            return;

        var auditEvent = new XmlSecurityAuditEvent(
            "as4",
            "validate",
            succeeded: true,
            stage: "accepted",
            failureKind: null,
            failureCode: null,
            profileName,
            algorithmUri,
            securityTier,
            signerThumbprintSha256,
            replayKeyHashSha256,
            GetCurrentTraceId(),
            Stopwatch.GetElapsedTime(startTimestamp).TotalMicroseconds,
            options.TimeProvider.GetUtcNow());
        Emit(activity, auditEvent, callback);
    }

    internal static void RecordFailure(
        Activity? activity,
        As4Exception ex,
        long startTimestamp,
        As4ValidationOptions options)
    {
        Action<XmlSecurityAuditEvent>? callback = options.AuditCallback;
        if (activity is null && callback is null && !s_decisions.Enabled && !s_durationMs.Enabled)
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
        var auditEvent = new XmlSecurityAuditEvent(
            "as4",
            "validate",
            succeeded: false,
            stage,
            mappedKind,
            ex.FailureCode,
            options.PMode.SecurityProfile.Name,
            algorithmUri: null,
            securityTier: null,
            signerThumbprintSha256: null,
            replayKeyHashSha256: null,
            GetCurrentTraceId(),
            Stopwatch.GetElapsedTime(startTimestamp).TotalMicroseconds,
            options.TimeProvider.GetUtcNow());
        Emit(activity, auditEvent, callback);
    }

    private static void Emit(
        Activity? activity,
        XmlSecurityAuditEvent auditEvent,
        Action<XmlSecurityAuditEvent>? callback)
    {
        var tags = new TagList
        {
            { "corexml.component", auditEvent.Component },
            { "corexml.operation", auditEvent.Operation },
            { "corexml.outcome", auditEvent.Succeeded ? "succeeded" : "failed" },
            { "corexml.stage", auditEvent.Stage },
        };
        if (auditEvent.FailureCode is not null)
            tags.Add("corexml.failure_code", auditEvent.FailureCode);
        if (auditEvent.AlgorithmUri is not null)
            tags.Add("corexml.algorithm_uri", auditEvent.AlgorithmUri);
        if (auditEvent.SecurityTier is { } tier)
            tags.Add("corexml.security_tier", tier.ToString());

        s_decisions.Add(1, tags);
        s_durationMs.Record(auditEvent.ElapsedMicroseconds / 1000.0, tags);

        if (activity is not null)
        {
            activity.SetTag("corexml.component", auditEvent.Component);
            activity.SetTag("corexml.operation", auditEvent.Operation);
            activity.SetTag("corexml.outcome", auditEvent.Succeeded ? "succeeded" : "failed");
            activity.SetTag("corexml.stage", auditEvent.Stage);
            if (auditEvent.FailureCode is not null)
                activity.SetTag("corexml.failure_code", auditEvent.FailureCode);
            if (auditEvent.AlgorithmUri is not null)
                activity.SetTag("corexml.algorithm_uri", auditEvent.AlgorithmUri);
            if (auditEvent.SecurityTier is { } activityTier)
                activity.SetTag("corexml.security_tier", activityTier.ToString());
            activity.SetStatus(
                auditEvent.Succeeded ? ActivityStatusCode.Ok : ActivityStatusCode.Error,
                auditEvent.FailureCode);
        }

        callback?.Invoke(auditEvent);
    }

    private static string? GetCurrentTraceId()
    {
        Activity? current = Activity.Current;
        return current is null || current.TraceId == default ? null : current.TraceId.ToString();
    }
}
