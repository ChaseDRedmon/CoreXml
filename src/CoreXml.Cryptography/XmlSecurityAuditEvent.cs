using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace CoreXml.Cryptography;

/// <summary>
/// Privacy-safe structured security audit record emitted for XML cryptography, SAML 2.0,
/// AS4, and XAdES verification and decryption decisions.
/// Contains strictly non-PHI operational metadata (component, operation, outcome, stage,
/// constant failure code, profile/algorithm identifiers, security tier, SHA-256 hashes,
/// trace correlation ID, and timing). Raw assertions, tokens, claims, keys, signatures,
/// and patient/clinical payload fragments are never included.
/// </summary>
public sealed class XmlSecurityAuditEvent
{
    /// <summary>Gets the constant component label (for example, <c>xmldsig</c>, <c>xmlenc</c>, <c>saml2</c>, <c>as4</c>, or <c>xades</c>).</summary>
    public string Component { get; }

    /// <summary>Gets the constant operation label (for example, <c>verify-enveloped</c>, <c>decrypt</c>, or <c>validate</c>).</summary>
    public string Operation { get; }

    /// <summary>Gets whether the security operation succeeded.</summary>
    public bool Succeeded { get; }

    /// <summary>Gets the constant stage label (for example, <c>accepted</c>, <c>verify</c>, <c>decrypt</c>, <c>replay</c>, or <c>validate</c>).</summary>
    public string Stage { get; }

    /// <summary>Gets the failure category when <see cref="Succeeded"/> is <see langword="false"/>.</summary>
    public XmlSecurityFailureKind? FailureKind { get; }

    /// <summary>Gets the constant diagnostic failure code, or <see langword="null"/> on success.</summary>
    public string? FailureCode { get; }

    /// <summary>Gets the immutable security profile name applied to the operation, if applicable.</summary>
    public string? ProfileName { get; }

    /// <summary>Gets the verified cryptographic algorithm URI, if reached.</summary>
    public string? AlgorithmUri { get; }

    /// <summary>Gets the security tier classification of the verified algorithm, if reached.</summary>
    public XmlAlgorithmSecurityTier? SecurityTier { get; }

    /// <summary>Gets the uppercase hex SHA-256 thumbprint of the verified signer certificate, or <see langword="null"/> if authentication did not succeed.</summary>
    public string? SignerThumbprintSha256 { get; }

    /// <summary>Gets the SHA-256 hex digest of the replay cache key, or <see langword="null"/> if replay checking was not performed.</summary>
    public string? ReplayKeyHashSha256 { get; }

    /// <summary>Gets the active distributed trace identifier, if present.</summary>
    public string? TraceId { get; }

    /// <summary>Gets the elapsed operation duration in microseconds.</summary>
    public double ElapsedMicroseconds { get; }

    /// <summary>Gets the UTC timestamp when the audit event was emitted.</summary>
    public DateTimeOffset TimestampUtc { get; }

    /// <summary>Initializes a new <see cref="XmlSecurityAuditEvent"/>.</summary>
    public XmlSecurityAuditEvent(
        string component,
        string operation,
        bool succeeded,
        string stage,
        XmlSecurityFailureKind? failureKind,
        string? failureCode,
        string? profileName,
        string? algorithmUri,
        XmlAlgorithmSecurityTier? securityTier,
        string? signerThumbprintSha256,
        string? replayKeyHashSha256,
        string? traceId,
        double elapsedMicroseconds,
        DateTimeOffset timestampUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(component);
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        ArgumentException.ThrowIfNullOrWhiteSpace(stage);

        Component = component;
        Operation = operation;
        Succeeded = succeeded;
        Stage = stage;
        FailureKind = failureKind;
        FailureCode = failureCode;
        ProfileName = profileName;
        AlgorithmUri = algorithmUri;
        SecurityTier = securityTier;
        SignerThumbprintSha256 = signerThumbprintSha256;
        ReplayKeyHashSha256 = replayKeyHashSha256;
        TraceId = traceId;
        ElapsedMicroseconds = elapsedMicroseconds;
        TimestampUtc = timestampUtc;
    }
}

/// <summary>
/// Shared BCL <see cref="ActivitySource"/> and <see cref="Meter"/> constants for privacy-safe,
/// low-cardinality telemetry across <c>CoreXml.Cryptography</c>, <c>CoreXml.Saml2</c>,
/// <c>CoreXml.As4</c>, <c>CoreXml.Cryptography.XAdES</c>, and <c>CoreXml.CoreWCF.Security</c>.
/// </summary>
public static class XmlSecurityTelemetry
{
    /// <summary>Gets the <see cref="ActivitySource"/> name emitted by CoreXml security components.</summary>
    public const string ActivitySourceName = "CoreXml.Security";

    /// <summary>Gets the <see cref="Meter"/> name emitted by CoreXml security components.</summary>
    public const string MeterName = "CoreXml.Security";

    private static readonly ActivitySource s_activitySource = new(ActivitySourceName);
    private static readonly Meter s_meter = new(MeterName);
    private static readonly Counter<long> s_decisions = s_meter.CreateCounter<long>(
        "corexml.security.decisions",
        "{decision}",
        "Count of CoreXml security verification and decryption decisions.");
    private static readonly Histogram<double> s_durationMs = s_meter.CreateHistogram<double>(
        "corexml.security.duration",
        "ms",
        "Duration of CoreXml security operations in milliseconds.");

    internal static Activity? StartActivity(string component, string operation) =>
        s_activitySource.HasListeners()
            ? s_activitySource.StartActivity($"{component}.{operation}", ActivityKind.Internal)
            : null;

    internal static string? GetCurrentTraceId()
    {
        Activity? current = Activity.Current;
        if (current is null || current.TraceId == default)
            return null;

        string traceId = current.TraceId.ToString();
        return string.IsNullOrWhiteSpace(traceId) ? null : traceId;
    }

    internal static void Record(
        Activity? activity,
        XmlSecurityAuditEvent auditEvent,
        Action<XmlSecurityAuditEvent>? callback)
    {
        // Strictly low-cardinality, non-PHI constant tags only; never include thumbprints,
        // replay hashes, subjects, assertion IDs, claims, or payload fragments in metrics or spans.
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

    internal static void RecordFailure(
        Activity? activity,
        string component,
        string operation,
        string stage,
        XmlSecurityFailureKind failureKind,
        string failureCode,
        string? profileName,
        long startTimestamp,
        Action<XmlSecurityAuditEvent>? callback,
        DateTimeOffset? timestampUtc = null)
    {
        if (activity is null && callback is null && !s_decisions.Enabled && !s_durationMs.Enabled)
            return;

        var auditEvent = new XmlSecurityAuditEvent(
            component,
            operation,
            succeeded: false,
            stage,
            failureKind,
            failureCode,
            profileName,
            algorithmUri: null,
            securityTier: null,
            signerThumbprintSha256: null,
            replayKeyHashSha256: null,
            GetCurrentTraceId(),
            Stopwatch.GetElapsedTime(startTimestamp).TotalMicroseconds,
            timestampUtc ?? DateTimeOffset.UtcNow);
        Record(activity, auditEvent, callback);
    }

    internal static void RecordSuccess(
        Activity? activity,
        string component,
        string operation,
        string? profileName,
        string? algorithmUri,
        XmlAlgorithmSecurityTier? securityTier,
        string? signerThumbprintSha256,
        string? replayKeyHashSha256,
        long startTimestamp,
        Action<XmlSecurityAuditEvent>? callback,
        DateTimeOffset? timestampUtc = null)
    {
        if (activity is null && callback is null && !s_decisions.Enabled && !s_durationMs.Enabled)
            return;

        var auditEvent = new XmlSecurityAuditEvent(
            component,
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
            timestampUtc ?? DateTimeOffset.UtcNow);
        Record(activity, auditEvent, callback);
    }
}
