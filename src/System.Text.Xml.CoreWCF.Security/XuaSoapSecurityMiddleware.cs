using System.Buffers;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Xml.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace System.Text.Xml.CoreWCF.Security;

/// <summary>
/// ASP.NET Core middleware that validates signed IHE XUA SAML 2.0 bearer assertions on the original wire SOAP 1.2 bytes
/// before CoreWCF <c>UseServiceModel</c> dispatch. Preserves exact XML whitespace and namespace context, returns SOAP 1.2
/// faults on rejection with zero dispatch, and binds <see cref="AuthenticatedXuaContext"/> + <c>HttpContext.User</c>.
/// </summary>
public sealed class XuaSoapSecurityMiddleware
{
    private readonly RequestDelegate _next;
    private readonly XuaSamlValidationOptions _options;
    private readonly XuaSamlAssertionValidator _validator;

    /// <summary>Initializes a new <see cref="XuaSoapSecurityMiddleware"/>.</summary>
    public XuaSoapSecurityMiddleware(RequestDelegate next, XuaSamlValidationOptions options)
    {
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(options);
        _next = next;
        _options = options;
        _validator = new XuaSamlAssertionValidator(options);
    }

    /// <summary>Processes an incoming HTTP request and enforces XUA SAML 2.0 validation before CoreWCF dispatch.</summary>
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
        byte[]? buffered = null;
        int bufferedLen = 0;

        try
        {
            AuthenticatedXuaContext authenticated;
            string stage = "preflight";
            string? replayKeyHash = null;
            try
            {
                (buffered, bufferedLen) = await ReadBoundedRequestBodyAsync(
                    context.Request.Body,
                    _options.Limits.MaxInputBytes,
                    context.RequestAborted).ConfigureAwait(false);

                XuaProofOfPossession? proof = context.Connection.ClientCertificate is { } tlsClientCert
                    ? new XuaProofOfPossession { TlsClientCertificate = tlsClientCert }
                    : null;

                authenticated = _validator.ValidateCore(
                    buffered.AsSpan(0, bufferedLen),
                    proof,
                    out stage,
                    out replayKeyHash,
                    context.RequestAborted);
            }
            catch (XmlSecurityException ex)
            {
                EmitAudit(false, stage, ex.FailureKind, ex.FailureCode, endpointPath, replayKeyHash, null, startTs);
                await Soap12FaultWriter.WriteSecurityFaultAsync(context.Response, ex.FailureKind, context.RequestAborted).ConfigureAwait(false);
                return;
            }

            EmitAudit(
                true,
                "accepted",
                null,
                null,
                endpointPath,
                authenticated.ReplayKeyHashSha256,
                authenticated.Signer.ThumbprintSha256,
                startTs);

            // Rewind exact original wire bytes for CoreWCF (preserving whitespace & namespace context).
            // Downstream middleware/service exceptions intentionally propagate out of XUA without
            // emitting a spurious second XUA audit or attempting to write a fault over a started response.
            Stream originalBody = context.Request.Body;
            using var replayStream = new MemoryStream(buffered, 0, bufferedLen, writable: false);
            try
            {
                context.Request.Body = replayStream;
                context.User = authenticated.Principal;
                context.Features.Set(authenticated);
                await _next(context).ConfigureAwait(ConfigureAwaitOptions.None);
            }
            finally
            {
                context.Request.Body = originalBody;
            }
        }
        finally
        {
            if (buffered is not null)
            {
                CryptographicOperations.ZeroMemory(buffered.AsSpan(0, bufferedLen));
                ArrayPool<byte>.Shared.Return(buffered);
            }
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
        long startTs)
    {
        Action<SoapSecurityAuditEvent>? callback = _options.AuditCallback;
        if (callback is null)
            return;

        double elapsedUs = (Stopwatch.GetTimestamp() - startTs) * 1_000_000.0 / Stopwatch.Frequency;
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

    private static async ValueTask<(byte[] Buffer, int Length)> ReadBoundedRequestBodyAsync(
        Stream stream,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        int initialCap = Math.Min(maxBytes, 16 * 1024);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(initialCap);
        int totalRead = 0;
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (totalRead >= maxBytes)
                {
                    byte[] probe = ArrayPool<byte>.Shared.Rent(1);
                    try
                    {
                        if (await stream.ReadAsync(probe.AsMemory(0, 1), cancellationToken).ConfigureAwait(false) > 0)
                            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_INPUT_BYTES");
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(probe.AsSpan(0, 1));
                        ArrayPool<byte>.Shared.Return(probe);
                    }
                    break;
                }

                if (totalRead == buffer.Length)
                {
                    int nextSize = (int)Math.Min((long)buffer.Length * 2, maxBytes);
                    byte[] grown = ArrayPool<byte>.Shared.Rent(nextSize);
                    buffer.AsSpan(0, totalRead).CopyTo(grown);
                    CryptographicOperations.ZeroMemory(buffer.AsSpan(0, totalRead));
                    ArrayPool<byte>.Shared.Return(buffer);
                    buffer = grown;
                }

                int space = Math.Min(buffer.Length - totalRead, maxBytes - totalRead);
                int read = await stream.ReadAsync(buffer.AsMemory(totalRead, space), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                    break;
                totalRead += read;
            }

            return (buffer, totalRead);
        }
        catch
        {
            CryptographicOperations.ZeroMemory(buffer.AsSpan(0, totalRead));
            ArrayPool<byte>.Shared.Return(buffer);
            throw;
        }
    }
}

/// <summary>Extension methods for registering opt-in SOAP 1.2 / CoreWCF pre-dispatch security middleware.</summary>
public static partial class SystemTextXmlCoreWcfSecurityExtensions
{
    /// <summary>
    /// Registers <see cref="XuaSoapSecurityMiddleware"/> in the ASP.NET Core pipeline.
    /// Must be called <b>before</b> <c>UseServiceModel(...)</c> so raw wire SOAP bytes are verified before CoreWCF dispatch.
    /// </summary>
    public static IApplicationBuilder UseSystemTextXmlXuaSecurity(
        this IApplicationBuilder app,
        XuaSamlValidationOptions options)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(options);
        return app.UseMiddleware<XuaSoapSecurityMiddleware>(options);
    }
}
