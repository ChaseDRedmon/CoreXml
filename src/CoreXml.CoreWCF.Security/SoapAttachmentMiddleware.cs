using System.Buffers;
using System.Buffers.Text;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using CoreXml.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using CoreXml.Internal;

namespace CoreXml.CoreWCF.Security;

/// <summary>
/// ASP.NET Core pre-dispatch middleware that parses, decrypts (when configured), and verifies
/// multipart SOAP 1.2 SwA and MTOM/XOP attachment packages before CoreWCF reads or dispatches the message.
/// Must be registered BEFORE <c>app.UseServiceModel(...)</c>.
/// </summary>
public sealed class SoapAttachmentMiddleware
{
    private static ReadOnlySpan<byte> Soap12NamespaceUtf8 => "http://www.w3.org/2003/05/soap-envelope"u8;
    private static ReadOnlySpan<byte> XopNamespaceUtf8 => "http://www.w3.org/2004/08/xop/include"u8;
    private readonly RequestDelegate _next;
    private readonly SoapAttachmentValidationOptions _options;

    /// <summary>Initializes a new <see cref="SoapAttachmentMiddleware"/>.</summary>
    public SoapAttachmentMiddleware(RequestDelegate next, SoapAttachmentValidationOptions options)
    {
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.Profile, nameof(options));
        ArgumentNullException.ThrowIfNull(options.SignerTrustPolicy, nameof(options));
        ArgumentNullException.ThrowIfNull(options.ReplayCache, nameof(options));
        ArgumentNullException.ThrowIfNull(options.TimeProvider, nameof(options));
        ArgumentNullException.ThrowIfNull(options.Limits, nameof(options));
        options.Limits.Validate(nameof(options));
        if (options.Profile.ProtectionMode == WsSecurityProtectionMode.SignThenEncrypt && options.DecryptionKeyResolver is null)
            throw new ArgumentException("DecryptionKeyResolver is required when ProtectionMode is SignThenEncrypt.", nameof(options));
        if (options.ClockSkew < TimeSpan.Zero || options.ClockSkew > TimeSpan.FromMinutes(15))
            throw new ArgumentOutOfRangeException(nameof(options), "ClockSkew must be between 0 and 15 minutes.");

        _next = next;
        _options = options;
    }

    /// <summary>Validates multipart SOAP 1.2 attachment requests before dispatching downstream to CoreWCF.</summary>
    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!MatchesProtectedPath(context.Request.Path))
        {
            await _next(context).ConfigureAwait(ConfigureAwaitOptions.None);
            return;
        }

        if (!HttpMethods.IsPost(context.Request.Method))
        {
            context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
            return;
        }

        long startTs = Stopwatch.GetTimestamp();
        using Activity? activity = SoapSecurityTelemetry.StartActivity("soap-attachments", "validate");

        ValidatedSoapAttachmentPackage pkg;
        try
        {
            if (string.IsNullOrWhiteSpace(context.Request.ContentType))
                throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_ATT_NOT_MULTIPART_RELATED");

            (pkg, _, _) = await SoapAttachmentProcessor.ValidateMultipartWithStageAsync(
                context.Request.Body,
                context.Request.ContentType,
                _options,
                context.RequestAborted).ConfigureAwait(false);
        }
        catch (WsSecurityStageException stageEx)
        {
            EmitAudit(
                context,
                activity,
                false,
                stageEx.Stage,
                stageEx.InnerSecurityException.FailureKind,
                stageEx.InnerSecurityException.FailureCode,
                stageEx.ReplayKeyHash,
                null,
                null,
                null,
                startTs);
            await Soap12FaultWriter.WriteSecurityFaultAsync(
                context.Response,
                stageEx.InnerSecurityException.FailureKind,
                SecurityFailures.GetFaultOverride(stageEx.InnerSecurityException.FailureCode),
                context.RequestAborted).ConfigureAwait(false);
            return;
        }
        catch (XmlSecurityException ex)
        {
            EmitAudit(context, activity, false, "multipart-parse", ex.FailureKind, ex.FailureCode, null, null, null, null, startTs);
            await Soap12FaultWriter.WriteSecurityFaultAsync(
                context.Response,
                ex.FailureKind,
                SecurityFailures.GetFaultOverride(ex.FailureCode),
                context.RequestAborted).ConfigureAwait(false);
            return;
        }

        using (pkg)
        {
            AuthenticatedWsSecurityContext auth = pkg.SoapContext;
            byte[]? dispatchBytes = pkg.CreateDispatchEnvelopeUtf8(_options.StripVerifiedSecurityHeader, context.RequestAborted);
            XmlPooledBufferWriter? rehydratedBuffer = null;
            Stream originalBody = context.Request.Body;
            long? originalLength = context.Request.ContentLength;
            string? originalContentType = context.Request.ContentType;

            try
            {
                if (_options.ReconstructXopForTextCoreWcf && _options.Profile.Model == SoapAttachmentSecurityModel.MtomXopBinaryOptimized)
                {
                    try
                    {
                        rehydratedBuffer = await ReconstructVerifiedXopIncludesToPooledBufferAsync(
                            dispatchBytes,
                            pkg,
                            _options.Limits,
                            context.RequestAborted).ConfigureAwait(false);
                    }
                    catch (XmlSecurityException ex)
                    {
                        EmitAudit(
                            context,
                            activity,
                            false,
                            "xop-rehydration",
                            ex.FailureKind,
                            ex.FailureCode,
                            auth.ReplayKeyHashSha256,
                            auth.Signer.ThumbprintSha256,
                            auth.VerifiedSignatureAlgorithmUri,
                            auth.VerifiedSecurityTier,
                            startTs);
                        await Soap12FaultWriter.WriteSecurityFaultAsync(
                            context.Response,
                            ex.FailureKind,
                            context.RequestAborted).ConfigureAwait(false);
                        return;
                    }

                    if (rehydratedBuffer is not null)
                    {
                        CryptographicOperations.ZeroMemory(dispatchBytes);
                        dispatchBytes = null;
                    }
                }

                EmitAudit(
                    context,
                    activity,
                    true,
                    "accepted",
                    null,
                    null,
                    auth.ReplayKeyHashSha256,
                    auth.Signer.ThumbprintSha256,
                    auth.VerifiedSignatureAlgorithmUri,
                    auth.VerifiedSecurityTier,
                    startTs);

                string safeAction = auth.VerifiedAction ?? string.Empty;
                bool hasSafeAction = safeAction.Length > 0 && !ContainsHeaderInjectionChar(safeAction);

                using Stream replayStream = rehydratedBuffer is not null
                    ? rehydratedBuffer.AsReadStream(leaveOpen: true)
                    : new MemoryStream(dispatchBytes!, 0, dispatchBytes!.Length, writable: false);
                context.Request.Body = replayStream;
                context.Request.ContentLength = rehydratedBuffer is not null ? rehydratedBuffer.WrittenCount : dispatchBytes!.Length;
                context.Request.ContentType = hasSafeAction
                    ? $"application/soap+xml; charset=utf-8; action=\"{safeAction}\""
                    : "application/soap+xml; charset=utf-8";
                context.User = auth.Principal;
                context.Features.Set(auth);
                context.Features.Set(new AuthenticatedSoapAttachmentsContext(pkg));

                await _next(context).ConfigureAwait(ConfigureAwaitOptions.None);
            }
            finally
            {
                context.Request.Body = originalBody;
                context.Request.ContentLength = originalLength;
                context.Request.ContentType = originalContentType;
                rehydratedBuffer?.Dispose();
                if (dispatchBytes is not null)
                    CryptographicOperations.ZeroMemory(dispatchBytes);
            }
        }
    }

    internal static byte[] ReconstructVerifiedXopIncludesForCoreWcf(
        ReadOnlySpan<byte> soapUtf8,
        ValidatedSoapAttachmentPackage pkg,
        SoapAttachmentLimits limits)
    {
        using XmlPooledBufferWriter? pooled = ReconstructVerifiedXopIncludesToPooledBuffer(soapUtf8, pkg, limits);
        return pooled is null ? soapUtf8.ToArray() : pooled.ToArray();
    }

    internal static XmlPooledBufferWriter? ReconstructVerifiedXopIncludesToPooledBuffer(
        ReadOnlySpan<byte> soapUtf8,
        ValidatedSoapAttachmentPackage pkg,
        SoapAttachmentLimits limits)
    {
        List<(int Start, int End, string Cid)> replacements = FindXopIncludeReplacements(soapUtf8, pkg, limits);
        if (replacements.Count == 0)
            return null;

        (int initialCapacity, int maxRehydratedInt) = PreSizeRehydratedBuffer(soapUtf8.Length, replacements, pkg, limits);
        var output = new XmlPooledBufferWriter(initialCapacity, zeroBuffersOnDispose: true, maxBytes: maxRehydratedInt);

        byte[]? inBuf = null;
        try
        {
            int pos = 0;
            for (int i = 0; i < replacements.Count; i++)
            {
                (int start, int end, string cid) = replacements[i];
                if (start < pos)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_ATT_INVALID_XOP_INCLUDE");
                if (start > pos)
                    AppendBounded(output, soapUtf8[pos..start]);

                if (pkg.TryGetAttachmentByContentId(cid, out VerifiedSoapAttachment? att) && att is not null)
                {
                    using Stream attStream = att.OpenReadStream();
                    inBuf ??= ArrayPool<byte>.Shared.Rent(12 * 1024);
                    while (true)
                    {
                        int total = attStream.ReadAtLeast(inBuf.AsSpan(0, 12 * 1024), 12 * 1024, throwOnEndOfStream: false);
                        if (total == 0) break;
                        int maxB64Len = Base64.GetMaxEncodedToUtf8Length(total);
                        if (maxB64Len > output.MaxBytes - output.WrittenCount)
                            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_ATT_LIMIT_AGGREGATE_BYTES");
                        Base64.EncodeToUtf8(inBuf.AsSpan(0, total), output.GetSpan(maxB64Len), out _, out int written, isFinalBlock: total < 12 * 1024);
                        output.Advance(written);
                    }
                }
                pos = end;
            }
            if (pos < soapUtf8.Length)
                AppendBounded(output, soapUtf8[pos..]);
            return output;
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded)
        {
            output.Dispose();
            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_ATT_LIMIT_AGGREGATE_BYTES", ex);
        }
        catch
        {
            output.Dispose();
            throw;
        }
        finally
        {
            if (inBuf is not null)
                ZeroingArrayPool.Return(inBuf);
        }
    }

    internal static async ValueTask<XmlPooledBufferWriter?> ReconstructVerifiedXopIncludesToPooledBufferAsync(
        ReadOnlyMemory<byte> soapUtf8,
        ValidatedSoapAttachmentPackage pkg,
        SoapAttachmentLimits limits,
        CancellationToken cancellationToken)
    {
        List<(int Start, int End, string Cid)> replacements = FindXopIncludeReplacements(soapUtf8.Span, pkg, limits);
        if (replacements.Count == 0)
            return null;

        (int initialCapacity, int maxRehydratedInt) = PreSizeRehydratedBuffer(soapUtf8.Length, replacements, pkg, limits);
        var output = new XmlPooledBufferWriter(initialCapacity, zeroBuffersOnDispose: true, maxBytes: maxRehydratedInt);

        byte[]? inBuf = null;
        try
        {
            int pos = 0;
            for (int i = 0; i < replacements.Count; i++)
            {
                (int start, int end, string cid) = replacements[i];
                if (start < pos)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_ATT_INVALID_XOP_INCLUDE");
                if (start > pos)
                    AppendBounded(output, soapUtf8.Span[pos..start]);

                if (pkg.TryGetAttachmentByContentId(cid, out VerifiedSoapAttachment? att) && att is not null)
                {
                    Stream attStream = att.OpenReadStream();
                    await using (attStream.ConfigureAwait(false))
                    {
                        inBuf ??= ArrayPool<byte>.Shared.Rent(12 * 1024);
                        while (true)
                        {
                            int total = await attStream.ReadAtLeastAsync(
                                inBuf.AsMemory(0, 12 * 1024),
                                12 * 1024,
                                throwOnEndOfStream: false,
                                cancellationToken).ConfigureAwait(false);
                            if (total == 0) break;
                            int maxB64Len = Base64.GetMaxEncodedToUtf8Length(total);
                            if (maxB64Len > output.MaxBytes - output.WrittenCount)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_ATT_LIMIT_AGGREGATE_BYTES");
                            Base64.EncodeToUtf8(inBuf.AsSpan(0, total), output.GetSpan(maxB64Len), out _, out int written, isFinalBlock: total < 12 * 1024);
                            output.Advance(written);
                        }
                    }
                }
                pos = end;
            }
            if (pos < soapUtf8.Length)
                AppendBounded(output, soapUtf8.Span[pos..]);
            return output;
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded)
        {
            output.Dispose();
            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_ATT_LIMIT_AGGREGATE_BYTES", ex);
        }
        catch
        {
            output.Dispose();
            throw;
        }
        finally
        {
            if (inBuf is not null)
                ZeroingArrayPool.Return(inBuf);
        }
    }

    private static (int InitialCapacity, int MaxRehydratedBytes) PreSizeRehydratedBuffer(
        int soapUtf8Length,
        List<(int Start, int End, string Cid)> replacements,
        ValidatedSoapAttachmentPackage pkg,
        SoapAttachmentLimits limits)
    {
        long maxExpandedAttachments = Math.Min(limits.MaxAggregateDecodedBytes, int.MaxValue / 2L);
        long maxRehydratedBytes = Math.Min(
            Array.MaxLength,
            limits.XmlLimits.MaxInputBytes + (((maxExpandedAttachments + 2L) / 3L) * 4L) + 4096L);
        int maxRehydratedInt = (int)Math.Min(maxRehydratedBytes, int.MaxValue);

        long estimatedBytes = soapUtf8Length;
        int pos = 0;
        for (int i = 0; i < replacements.Count; i++)
        {
            (int start, int end, string cid) = replacements[i];
            if (start < pos)
                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_ATT_INVALID_XOP_INCLUDE");

            estimatedBytes -= end - start;
            long remaining = maxRehydratedBytes - estimatedBytes;
            if (remaining < 0)
                throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_ATT_LIMIT_AGGREGATE_BYTES");

            if (pkg.TryGetAttachmentByContentId(cid, out VerifiedSoapAttachment? att) && att is not null)
            {
                long attLen = att.Length;
                if (attLen > (remaining / 4L) * 3L)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_ATT_LIMIT_AGGREGATE_BYTES");
                long b64Len = attLen <= 0 ? 0L : (((attLen - 1L) / 3L) + 1L) * 4L;
                estimatedBytes += b64Len;
            }
            pos = end;
        }

        if (estimatedBytes > maxRehydratedBytes)
            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_ATT_LIMIT_AGGREGATE_BYTES");

        int initialCapacity = (int)Math.Clamp(estimatedBytes, Math.Min(256L, maxRehydratedInt), maxRehydratedInt);
        return (initialCapacity, maxRehydratedInt);
    }

    private static List<(int Start, int End, string Cid)> FindXopIncludeReplacements(
        ReadOnlySpan<byte> soapUtf8,
        ValidatedSoapAttachmentPackage pkg,
        SoapAttachmentLimits limits)
    {
        XmlSecurityLimits xmlLimits = limits.XmlLimits;
        var replacements = new List<(int Start, int End, string Cid)>(pkg.Attachments.Count);
        using var tag = new Utf8XmlStartTag(256, 8, zeroBuffersOnDispose: true);
        using var nsResolver = new Utf8XmlNamespaceResolver(xmlLimits.MaxNamespaceBindings);

        try
        {
            var reader = new Utf8XmlReader(soapUtf8, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
            {
                MaxDepth = xmlLimits.MaxDepth,
                MaxAttributes = xmlLimits.MaxAttributesPerElement,
                MaxNamespaceDeclarations = xmlLimits.MaxNamespaceBindings,
                SkipComments = false,
                SkipProcessingInstructions = false,
                SkipWhitespace = false,
            }));

            int depth = 0;
            bool inEnvelope = false;
            bool inBody = false;
            int xopIncludeDepth = -1;
            int xopIncludeStart = -1;
            string? xopIncludeCid = null;

            bool more = reader.Read();
            while (more)
            {
                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    int start = checked((int)reader.TokenStartIndex);
                    if (!tag.TryReadStartTag(ref reader, nsResolver, stageNamespaceDeclarations: false))
                        break;

                    depth++;
                    if (depth == 1)
                    {
                        inEnvelope = tag.ElementLocalNameUtf8.SequenceEqual("Envelope"u8) &&
                            tag.ElementNamespaceUriUtf8.SequenceEqual(Soap12NamespaceUtf8);
                    }
                    else if (depth == 2)
                    {
                        inBody = inEnvelope &&
                            tag.ElementLocalNameUtf8.SequenceEqual("Body"u8) &&
                            tag.ElementNamespaceUriUtf8.SequenceEqual(Soap12NamespaceUtf8);
                    }
                    else if (depth >= 3 && inBody && xopIncludeDepth < 0)
                    {
                        if (tag.ElementLocalNameUtf8.SequenceEqual("Include"u8) &&
                            tag.ElementNamespaceUriUtf8.SequenceEqual(XopNamespaceUtf8) &&
                            tag.TryGetAttributeValue([], "href"u8, out ReadOnlySpan<byte> hrefUtf8))
                        {
                            xopIncludeDepth = depth;
                            xopIncludeStart = start;
                            xopIncludeCid = SoapAttachmentProcessor.NormalizeContentIdToken(Encoding.UTF8.GetString(hrefUtf8));
                        }
                    }

                    continue;
                }

                if (reader.TokenType == XmlTokenType.EndElement)
                {
                    if (depth == xopIncludeDepth)
                    {
                        int end = checked((int)reader.BytesConsumed);
                        replacements.Add((xopIncludeStart, end, xopIncludeCid!));
                        xopIncludeDepth = -1;
                        xopIncludeCid = null;
                    }
                    if (depth == 2)
                        inBody = false;
                    else if (depth == 1)
                        inEnvelope = false;

                    if (depth > 0)
                    {
                        depth--;
                        nsResolver.PopScope();
                    }
                }

                more = reader.Read();
            }
        }
        catch (XmlSecurityException) { throw; }
        catch (NotSupportedException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex); }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded && nsResolver.BindingCount >= xmlLimits.MaxNamespaceBindings)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_NAMESPACES", ex);
        }
        catch (XmlProcessingException ex) { throw SecurityFailures.FromProcessingException(ex); }
        catch (FormatException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex); }

        return replacements;
    }

    private static void AppendBounded(XmlPooledBufferWriter output, ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
            return;
        if (data.Length > output.MaxBytes - output.WrittenCount)
            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_ATT_LIMIT_AGGREGATE_BYTES");
        data.CopyTo(output.GetSpan(data.Length));
        output.Advance(data.Length);
    }

    private static bool ContainsHeaderInjectionChar(string value) =>
        WsSecurityXmlHelpers.ContainsMimeControlOrQuote(value);

    private bool MatchesProtectedPath(PathString requestPath)
    {
        if (_options.ProtectedPathPrefixes.Count == 0)
            return true;

        for (int i = 0; i < _options.ProtectedPathPrefixes.Count; i++)
        {
            if (requestPath.StartsWithSegments(_options.ProtectedPathPrefixes[i], StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private void EmitAudit(
        HttpContext context,
        Activity? activity,
        bool succeeded,
        string stage,
        XmlSecurityFailureKind? failureKind,
        string? failureCode,
        string? replayKeyHash,
        string? signerThumbprint,
        string? algorithmUri,
        XmlAlgorithmSecurityTier? securityTier,
        long startTimestamp)
    {
        Action<SoapSecurityAuditEvent>? callback = _options.AuditCallback;
        if (!SoapSecurityTelemetry.IsEnabled(activity, callback))
            return;

        double elapsedUs = Stopwatch.GetElapsedTime(startTimestamp).TotalMicroseconds;
        if (callback is null)
        {
            SoapSecurityTelemetry.RecordMetricsAndActivity(
                activity,
                "soap-attachments",
                "validate",
                succeeded,
                stage,
                failureCode,
                algorithmUri,
                securityTier,
                elapsedUs);
            return;
        }

        string endpointPath = context.Request.Path.Value ?? "/";
        string? traceId = SoapSecurityTelemetry.GetTraceId(context);
        var auditEvent = new SoapSecurityAuditEvent(
            succeeded,
            stage,
            failureKind,
            failureCode,
            endpointPath,
            replayKeyHash,
            signerThumbprint,
            elapsedUs,
            _options.TimeProvider.GetUtcNow(),
            algorithmUri,
            securityTier,
            traceId);
        SoapSecurityTelemetry.Record(activity, "soap-attachments", "validate", auditEvent, callback);
    }
}

public static partial class CoreXmlCoreWcfSecurityExtensions
{
    /// <summary>
    /// Registers pre-dispatch multipart SOAP 1.2 SwA and MTOM/XOP attachment security validation.
    /// Must be called BEFORE <c>app.UseServiceModel(...)</c>.
    /// </summary>
    public static IApplicationBuilder UseCoreXmlSoapAttachments(
        this IApplicationBuilder app,
        SoapAttachmentValidationOptions options)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(options);
        return app.UseMiddleware<SoapAttachmentMiddleware>(options);
    }
}
