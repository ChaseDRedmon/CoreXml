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
        ArgumentNullException.ThrowIfNull(options.Profile);
        ArgumentNullException.ThrowIfNull(options.SignerTrustPolicy);
        ArgumentNullException.ThrowIfNull(options.ReplayCache);
        ArgumentNullException.ThrowIfNull(options.TimeProvider);
        ArgumentNullException.ThrowIfNull(options.Limits);
        options.Limits.Validate();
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
                    byte[] reconstructed = ReconstructVerifiedXopIncludesForCoreWcf(dispatchBytes, pkg, _options.Limits.XmlLimits);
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

    private static byte[] ReconstructVerifiedXopIncludesForCoreWcf(
        ReadOnlySpan<byte> soapUtf8,
        ValidatedSoapAttachmentPackage pkg,
        XmlSecurityLimits limits)
    {
        var reader = new Utf8XmlReader(soapUtf8, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
        {
            MaxDepth = limits.MaxDepth,
            MaxAttributes = limits.MaxAttributesPerElement,
            SkipComments = false,
            SkipProcessingInstructions = false,
            SkipWhitespace = false,
        }));

        var stack = new List<(string Local, string Ns, int Start, string? XopCid, bool InsideBody)>(16);
        var bindings = new List<(string Prefix, string Uri, int Depth)>(16);
        var rawAttrs = new List<(string Local, string Prefix, string Value)>(8);
        var replacements = new List<(int Start, int End, string Cid)>(pkg.Attachments.Count);

        try
        {
            bool more = reader.Read();
            while (more)
            {
            if (reader.TokenType == XmlTokenType.StartElement)
            {
                int depth = stack.Count + 1;
                int startOff = checked((int)reader.TokenStartIndex);
                string prefix = reader.GetPrefix();
                string local = reader.GetLocalName();
                rawAttrs.Clear();

                while ((more = reader.Read()) && reader.TokenType == XmlTokenType.Attribute)
                {
                    string ap = reader.GetPrefix();
                    string al = reader.GetLocalName();
                    string av = reader.GetString();
                    if (ap.Length == 0 && string.Equals(al, "xmlns", StringComparison.Ordinal))
                        bindings.Add((string.Empty, av, depth));
                    else if (string.Equals(ap, "xmlns", StringComparison.Ordinal))
                        bindings.Add((al, av, depth));
                    else
                        rawAttrs.Add((al, ap, av));
                }

                string ns = ResolveNs(prefix, bindings);
                bool insideBody = (stack.Count > 0 && stack[^1].InsideBody) ||
                    (depth == 2 &&
                     string.Equals(stack[0].Local, "Envelope", StringComparison.Ordinal) &&
                     string.Equals(stack[0].Ns, WsSecuritySoapProtector.Soap12Namespace, StringComparison.Ordinal) &&
                     string.Equals(local, "Body", StringComparison.Ordinal) &&
                     string.Equals(ns, WsSecuritySoapProtector.Soap12Namespace, StringComparison.Ordinal));

                // Strictly scope <xop:Include> reconstruction to <s:Envelope>/<s:Body> (never <s:Header>!).
                string? xopCid = null;
                if (insideBody && depth > 2 && string.Equals(local, "Include", StringComparison.Ordinal) && string.Equals(ns, XopNamespace, StringComparison.Ordinal))
                {
                    for (int i = 0; i < rawAttrs.Count; i++)
                    {
                        if (rawAttrs[i].Prefix.Length == 0 && string.Equals(rawAttrs[i].Local, "href", StringComparison.Ordinal))
                        {
                            xopCid = SoapAttachmentProcessor.NormalizeContentIdToken(rawAttrs[i].Value);
                            break;
                        }
                    }
                }

                stack.Add((local, ns, startOff, xopCid, insideBody));
                continue;
            }

            if (reader.TokenType == XmlTokenType.EndElement)
            {
                int depth = stack.Count;
                if (depth > 0)
                {
                    var top = stack[depth - 1];
                    stack.RemoveAt(depth - 1);
                    if (top.XopCid is not null)
                        replacements.Add((top.Start, checked((int)reader.BytesConsumed), top.XopCid));
                }
                while (bindings.Count > 0 && bindings[^1].Depth == depth)
                    bindings.RemoveAt(bindings.Count - 1);
            }

            more = reader.Read();
            }
        }
        catch (XmlSecurityException) { throw; }
        catch (NotSupportedException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_DTD_PROHIBITED", ex); }
        catch (XmlProcessingException ex) { throw SecurityFailures.FromProcessingException(ex); }
        catch (FormatException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML", ex); }

        if (replacements.Count == 0)
            return soapUtf8.ToArray();

        using var ms = new MemoryStream(soapUtf8.Length + 4096);
        try
        {
            int pos = 0;
            for (int i = 0; i < replacements.Count; i++)
            {
                (int start, int end, string cid) = replacements[i];
                if (start < pos)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_ATT_INVALID_XOP_INCLUDE");
                if (start > pos)
                    ms.Write(soapUtf8.Slice(pos, start - pos));

                if (pkg.TryGetAttachmentByContentId(cid, out VerifiedSoapAttachment? att) && att is not null)
                {
                    using Stream attStream = att.OpenReadStream();
                    byte[] inBuf = ArrayPool<byte>.Shared.Rent(12 * 1024);
                    byte[] outBuf = ArrayPool<byte>.Shared.Rent(16 * 1024);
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
                            Base64.EncodeToUtf8(inBuf.AsSpan(0, total), outBuf, out _, out int written, isFinalBlock: total < 12 * 1024);
                            ms.Write(outBuf, 0, written);
                        }
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(inBuf.AsSpan(0, 12 * 1024));
                        ArrayPool<byte>.Shared.Return(inBuf);
                        CryptographicOperations.ZeroMemory(outBuf);
                        ArrayPool<byte>.Shared.Return(outBuf);
                    }
                }
                pos = end;
            }
            if (pos < soapUtf8.Length)
                ms.Write(soapUtf8[pos..]);
            return ms.ToArray();
        }
        finally
        {
            if (ms.TryGetBuffer(out ArraySegment<byte> seg) && seg.Array is not null)
                CryptographicOperations.ZeroMemory(seg.AsSpan());
        }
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

    private static string ResolveNs(string prefix, List<(string Prefix, string Uri, int Depth)> bindings)
    {
        for (int i = bindings.Count - 1; i >= 0; i--)
            if (string.Equals(bindings[i].Prefix, prefix, StringComparison.Ordinal)) return bindings[i].Uri;
        return string.Empty;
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

/// <summary>ASP.NET Core middleware registration extensions for signed and encrypted SOAP attachments.</summary>
public static class SoapAttachmentMiddlewareExtensions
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
