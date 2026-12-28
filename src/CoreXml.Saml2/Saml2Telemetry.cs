using System.Diagnostics;
using System.Diagnostics.Metrics;
using CoreXml.Cryptography;

namespace CoreXml.Saml2;

internal static class Saml2Telemetry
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
            ? s_activitySource.StartActivity($"saml2.{operation}", ActivityKind.Internal)
            : null;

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
        if (activity is null && callback is null && !s_decisions.Enabled && !s_durationMs.Enabled)
            return;

        var auditEvent = new XmlSecurityAuditEvent(
            "saml2",
            operation,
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
        string operation,
        Saml2Exception ex,
        long startTimestamp,
        Saml2VerificationOptions options)
    {
        Action<XmlSecurityAuditEvent>? callback = options.AuditCallback;
        if (activity is null && callback is null && !s_decisions.Enabled && !s_durationMs.Enabled)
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
        var auditEvent = new XmlSecurityAuditEvent(
            "saml2",
            operation,
            succeeded: false,
            stage,
            mappedKind,
            ex.FailureCode,
            options.SignatureProfile.Name,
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
