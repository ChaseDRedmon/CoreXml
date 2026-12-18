using System.Buffers;
using System.Buffers.Text;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Xml.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace System.Text.Xml.CoreWCF.Security;

/// <summary>
/// ASP.NET Core pre-dispatch middleware that parses, decrypts (when configured), and verifies
/// multipart SOAP 1.2 SwA and MTOM/XOP attachment packages before CoreWCF reads or dispatches the message.
/// Must be registered BEFORE <c>app.UseServiceModel(...)</c>.
/// </summary>
public sealed class SoapAttachmentMiddleware
{
    private const string XopNamespace = "http://www.w3.org/2004/08/xop/include";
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
        string endpointPath = context.Request.Path.Value ?? "/";

        ValidatedSoapAttachmentPackage pkg;
        try
        {
            if (string.IsNullOrWhiteSpace(context.Request.ContentType))
                throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_ATT_NOT_MULTIPART_RELATED");

            (pkg, _, _) = await SoapAttachmentProcessor.ValidateMultipartWithStageAsync(
                context.Request.Body,
                context.Request.ContentType,
                _options,
                context.RequestAborted).ConfigureAwait(false);
        }
        catch (WsSecurityStageException stageEx)
        {
            EmitAudit(
                false,
                stageEx.Stage,
                stageEx.InnerSecurityException.FailureKind,
                stageEx.InnerSecurityException.FailureCode,
                endpointPath,
                stageEx.ReplayKeyHash,
                null,
                startTs);
            await Soap12FaultWriter.WriteSecurityFaultAsync(
                context.Response,
                stageEx.InnerSecurityException.FailureKind,
                context.RequestAborted).ConfigureAwait(false);
            return;
        }
        catch (XmlSecurityException ex)
        {
            EmitAudit(false, "multipart-parse", ex.FailureKind, ex.FailureCode, endpointPath, null, null, startTs);
            await Soap12FaultWriter.WriteSecurityFaultAsync(
                context.Response,
                ex.FailureKind,
                context.RequestAborted).ConfigureAwait(false);
            return;
        }

        using (pkg)
        {
            AuthenticatedWsSecurityContext auth = pkg.SoapContext;
            EmitAudit(
                true,
                "accepted",
                null,
                null,
                endpointPath,
                auth.ReplayKeyHashSha256,
                auth.Signer.ThumbprintSha256,
                startTs);

            byte[] dispatchBytes = pkg.CreateDispatchEnvelopeUtf8(_options.StripVerifiedSecurityHeader);
            Stream originalBody = context.Request.Body;
            long? originalLength = context.Request.ContentLength;
            string? originalContentType = context.Request.ContentType;

            try
            {
                if (_options.ReconstructXopForTextCoreWcf && _options.Profile.Model == SoapAttachmentSecurityModel.MtomXopBinaryOptimized)
                {
                    byte[] reconstructed = ReconstructVerifiedXopIncludesForCoreWcf(dispatchBytes, pkg, _options.Limits);
                    CryptographicOperations.ZeroMemory(dispatchBytes);
                    dispatchBytes = reconstructed;
                }

                string safeAction = auth.VerifiedAction ?? string.Empty;
                bool hasSafeAction = safeAction.Length > 0 && !ContainsHeaderInjectionChar(safeAction);

                using var replayStream = new MemoryStream(dispatchBytes, 0, dispatchBytes.Length, writable: false);
                context.Request.Body = replayStream;
                context.Request.ContentLength = dispatchBytes.Length;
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
                CryptographicOperations.ZeroMemory(dispatchBytes);
            }
        }
    }

    internal static byte[] ReconstructVerifiedXopIncludesForCoreWcf(
        ReadOnlySpan<byte> soapUtf8,
        ValidatedSoapAttachmentPackage pkg,
        SoapAttachmentLimits limits)
    {
        XmlSecurityLimits xmlLimits = limits.XmlLimits;
        var replacements = new List<(int Start, int End, string Cid)>(pkg.Attachments.Count);
        try
        {
            using var doc = System.Text.Xml.Dom.XmlDocument.Parse(
                soapUtf8,
                new Utf8XmlReaderOptions
                {
                    MaxDepth = xmlLimits.MaxDepth,
                    MaxAttributes = xmlLimits.MaxAttributesPerElement,
                },
                maxDocumentBytes: Math.Max(xmlLimits.MaxInputBytes, soapUtf8.Length));

            System.Text.Xml.Dom.XmlElementView root = doc.RootElement;
            if (root.LocalNameEquals("Envelope"u8) && root.NamespaceUriEquals("http://www.w3.org/2003/05/soap-envelope"u8))
            {
                foreach (System.Text.Xml.Dom.XmlElementView child in root.EnumerateElements())
                {
                    if (child.LocalNameEquals("Body"u8) && child.NamespaceUriEquals("http://www.w3.org/2003/05/soap-envelope"u8))
                        CollectXopIncludeReplacements(child, replacements);
                }
            }
        }
        catch (XmlSecurityException) { throw; }
        catch (NotSupportedException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML", ex); }
        catch (XmlProcessingException ex) { throw SecurityFailures.FromProcessingException(ex); }
        catch (FormatException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML", ex); }

        if (replacements.Count == 0)
            return soapUtf8.ToArray();

        long maxExpandedAttachments = Math.Min(limits.MaxAggregateDecodedBytes, int.MaxValue / 2L);
        long maxRehydratedBytes = Math.Min(
            Array.MaxLength,
            (long)xmlLimits.MaxInputBytes + (((maxExpandedAttachments + 2L) / 3L) * 4L) + 4096L);

        using var output = new XmlPooledBufferWriter(
            (int)Math.Min((long)soapUtf8.Length + 4096L, Math.Min(maxRehydratedBytes, 64 * 1024)),
            zeroBuffersOnDispose: true);

        int pos = 0;
        for (int i = 0; i < replacements.Count; i++)
        {
            (int start, int end, string cid) = replacements[i];
            if (start < pos)
                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_ATT_INVALID_XOP_INCLUDE");
            if (start > pos)
                AppendBounded(output, soapUtf8.Slice(pos, start - pos), maxRehydratedBytes);

            if (pkg.TryGetAttachmentByContentId(cid, out VerifiedSoapAttachment? att) && att is not null)
            {
                using Stream attStream = att.OpenReadStream();
                byte[] inBuf = ArrayPool<byte>.Shared.Rent(12 * 1024);
                try
                {
                    while (true)
                    {
                        int total = 0;
                        while (total < 12 * 1024)
                        {
                            int n = attStream.Read(inBuf, total, (12 * 1024) - total);
                            if (n == 0) break;
                            total += n;
                        }
                        if (total == 0) break;
                        int maxB64Len = Base64.GetMaxEncodedToUtf8Length(total);
                        if (maxB64Len > maxRehydratedBytes - output.WrittenCount)
                            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_ATT_LIMIT_AGGREGATE_BYTES");
                        Base64.EncodeToUtf8(inBuf.AsSpan(0, total), output.GetSpan(maxB64Len), out _, out int written, isFinalBlock: total < 12 * 1024);
                        output.Advance(written);
                    }
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(inBuf.AsSpan(0, 12 * 1024));
                    ArrayPool<byte>.Shared.Return(inBuf);
                }
            }
            pos = end;
        }
        if (pos < soapUtf8.Length)
            AppendBounded(output, soapUtf8[pos..], maxRehydratedBytes);
        return output.ToArray();
    }

    private static void AppendBounded(XmlPooledBufferWriter output, ReadOnlySpan<byte> data, long maxBytes)
    {
        if (data.Length > maxBytes - output.WrittenCount)
            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_ATT_LIMIT_AGGREGATE_BYTES");
        if (data.IsEmpty)
            return;
        data.CopyTo(output.GetSpan(data.Length));
        output.Advance(data.Length);
    }

    private static bool ContainsHeaderInjectionChar(string value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c is '\r' or '\n' or '"' || c < 0x20 || c == 0x7F)
                return true;
        }
        return false;
    }

    private static void CollectXopIncludeReplacements(
        System.Text.Xml.Dom.XmlElementView body,
        List<(int Start, int End, string Cid)> replacements)
    {
        // Iterative pre-order traversal preserves document order without recursion depth risk.
        var stack = new Stack<System.Text.Xml.Dom.XmlElementView.ElementEnumerator>();
        stack.Push(body.EnumerateElements());
        while (stack.Count > 0)
        {
            var iter = stack.Pop();
            if (!iter.MoveNext())
                continue;

            System.Text.Xml.Dom.XmlElementView elem = iter.Current;
            stack.Push(iter);

            if (elem.LocalNameEquals("Include"u8) && elem.NamespaceUriEquals("http://www.w3.org/2004/08/xop/include"u8))
            {
                if (elem.TryGetAttribute("href", out string? href))
                {
                    int start = elem.RawUtf8StartOffset;
                    replacements.Add((start, start + elem.RawUtf8Length, SoapAttachmentProcessor.NormalizeContentIdToken(href)));
                }
                continue;
            }

            stack.Push(elem.EnumerateElements());
        }
    }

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
        bool succeeded,
        string stage,
        XmlSecurityFailureKind? failureKind,
        string? failureCode,
        string endpointPath,
        string? replayKeyHash,
        string? signerThumbprint,
        long startTimestamp)
    {
        Action<SoapSecurityAuditEvent>? callback = _options.AuditCallback;
        if (callback is null)
            return;

        double elapsedUs = Stopwatch.GetElapsedTime(startTimestamp).TotalMicroseconds;
        callback(new SoapSecurityAuditEvent(
            succeeded,
            stage,
            failureKind,
            failureCode,
            endpointPath,
            replayKeyHash,
            signerThumbprint,
            elapsedUs,
            _options.TimeProvider.GetUtcNow()));
    }
}

public static partial class SystemTextXmlCoreWcfSecurityExtensions
{
    /// <summary>
    /// Registers pre-dispatch multipart SOAP 1.2 SwA and MTOM/XOP attachment security validation.
    /// Must be called BEFORE <c>app.UseServiceModel(...)</c>.
    /// </summary>
    public static IApplicationBuilder UseSystemTextXmlSoapAttachments(
        this IApplicationBuilder app,
        SoapAttachmentValidationOptions options)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(options);
        return app.UseMiddleware<SoapAttachmentMiddleware>(options);
    }
}
