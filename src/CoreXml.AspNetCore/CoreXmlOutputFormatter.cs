using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using CoreXml.Serialization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Formatters;
using System.Text;

namespace CoreXml.AspNetCore;

/// <summary>
/// Writes a model to an XML response body using the library's asynchronous streaming serializer.
/// </summary>
/// <remarks>
/// UTF-8 responses write directly to <see cref="HttpResponse.BodyWriter"/> (<see cref="System.IO.Pipelines.PipeWriter"/>),
/// using zero-allocation bounded fast paths for small/medium payloads and incremental flush-threshold streaming
/// with async backpressure for large responses. Non-UTF-8 responses (such as UTF-16) transcode asynchronously
/// without synchronous I/O. Unsupported types are declined during content negotiation via <see cref="CanWriteType"/>.
/// </remarks>
public sealed class CoreXmlOutputFormatter : TextOutputFormatter
{
    private readonly XmlSerializerOptions _options;
    private readonly XmlSerializerContext? _context;

    /// <summary>
    /// Creates a formatter. When no options are supplied, fresh library defaults are used.
    /// </summary>
    [RequiresUnreferencedCode("Asynchronous XML serialization may require types that cannot be statically analyzed.")]
    [RequiresDynamicCode("Asynchronous XML serialization may require runtime code generation.")]
    public CoreXmlOutputFormatter(CoreXmlOptions? options = null)
    {
        CoreXmlOptions resolved = options ?? new CoreXmlOptions();
        _options = resolved.SerializerOptions;
        _context = CoreXmlValidation.ResolveContext(options, _options);
        ConfigureDefaults();
    }

    /// <summary>
    /// Creates a trim- and AOT-compatible formatter bound to a source-generated <see cref="XmlSerializerContext"/>.
    /// </summary>
    public CoreXmlOutputFormatter(XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _options = context.Options;
        _context = context;
        ConfigureDefaults();
    }

    private void ConfigureDefaults()
    {
        SupportedEncodings.Add(Encoding.UTF8);
        SupportedEncodings.Add(XmlFormatterEncoding.Generic);
        SupportedEncodings.Add(XmlFormatterEncoding.Little);
        SupportedEncodings.Add(XmlFormatterEncoding.Big);
        SupportedMediaTypes.Add("application/xml");
        SupportedMediaTypes.Add("text/xml");
        SupportedMediaTypes.Add("application/*+xml");
        SupportedMediaTypes.Add("text/*+xml");
    }

    /// <inheritdoc />
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The formatter constructor is annotated with RequiresUnreferencedCode.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "The formatter constructor is annotated with RequiresDynamicCode.")]
    public override bool CanWriteResult(OutputFormatterCanWriteContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (ProblemXml.CanWrite(context)) return true;
        if (context.Object is not null && context.ObjectType is not null && context.Object.GetType() != context.ObjectType
            && !(_context is not null
                ? XmlSerializer.CanSerialize(context.ObjectType, context.Object.GetType(), _context)
                : XmlSerializer.CanSerialize(context.ObjectType, context.Object.GetType(), _options)))
        {
            return false;
        }

        return base.CanWriteResult(context);
    }

    /// <inheritdoc />
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The formatter constructor is annotated with RequiresUnreferencedCode.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "The formatter constructor is annotated with RequiresDynamicCode.")]
    protected override bool CanWriteType(Type? type) =>
        _context is not null
            ? XmlSerializer.CanSerialize(type, _context)
            : XmlSerializer.CanSerialize(type, _options);

    /// <inheritdoc />
    public override async Task WriteResponseBodyAsync(OutputFormatterWriteContext context, Encoding selectedEncoding)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(selectedEncoding);

        if (context.Object is null)
        {
            return;
        }

        HttpContext httpContext = context.HttpContext;
        using Activity? activity = CoreXmlAspNetCoreTelemetry.StartWrite();
        long startTimestamp = CoreXmlAspNetCoreTelemetry.GetStartTimestamp(activity);
        try
        {
            Type objectType = context.ObjectType ?? context.Object.GetType();
            if (!CoreXmlValidation.IsValidRootType(objectType))
            {
                throw new NotSupportedException($"'{objectType}' cannot be used as an XML metadata root.");
            }

            bool problem = ProblemXml.CanWrite(context);
            CancellationToken token = httpContext.RequestAborted;
            if (selectedEncoding.CodePage == Encoding.UTF8.CodePage)
            {
                try
                {
                    if (problem)
                        await ProblemXml.WriteAsync(httpContext.Response.Body, context.Object, _options, token).ConfigureAwait(ConfigureAwaitOptions.None);
                    else
                        await SerializeToPipeUnconditionalAsync(
                            httpContext.Response.BodyWriter, context.Object, objectType, token).ConfigureAwait(ConfigureAwaitOptions.None);
                }
                catch
                {
                    if (httpContext.Response.HasStarted)
                        httpContext.Abort();
                    throw;
                }
                CoreXmlAspNetCoreTelemetry.Record(activity, startTimestamp, "write", "success");
                return;
            }

            bool utf16 = selectedEncoding.CodePage is 1200 or 1201;
            bool explicitEndian = selectedEncoding is XmlFormatterEncoding ||
                XmlFormatterEncoding.IsExplicit(context.ContentType.Value ?? httpContext.Response.ContentType);
            Encoding target = selectedEncoding.CodePage switch
            {
                1200 => XmlFormatterEncoding.Generic,
                1201 => XmlFormatterEncoding.GenericBig,
                _ => selectedEncoding
            };
            using var staged = new StagingResponseStream(httpContext.Response.Body);
            try
            {
                using var output = XmlEncoding.CreateTranscodingWriteStream(staged, target, emitPreamble: utf16 && !explicitEndian,
                    synchronous: false, token);
                if (problem)
                    await ProblemXml.WriteAsync(output, context.Object, _options, token).ConfigureAwait(ConfigureAwaitOptions.None);
                else
                    await SerializeToStreamUnconditionalAsync(output, context.Object, objectType, token).ConfigureAwait(ConfigureAwaitOptions.None);
                await output.FinishAsync(token).ConfigureAwait(false);
                await staged.CommitFinalAsync(token).ConfigureAwait(false);
                await httpContext.Response.Body.FlushAsync(token).ConfigureAwait(ConfigureAwaitOptions.None);
            }
            catch
            {
                if (staged.HasCommitted || httpContext.Response.HasStarted)
                    httpContext.Abort();
                throw;
            }
            CoreXmlAspNetCoreTelemetry.Record(activity, startTimestamp, "write", "success");
        }
        catch (OperationCanceledException) when (httpContext.RequestAborted.IsCancellationRequested)
        {
            CoreXmlAspNetCoreTelemetry.Record(activity, startTimestamp, "write", "canceled");
            throw;
        }
        catch (Exception ex)
        {
            CoreXmlAspNetCoreTelemetry.Record(
                activity,
                startTimestamp,
                "write",
                "failure",
                CoreXmlAspNetCoreTelemetry.FailureKindTag(ex));
            throw;
        }
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The formatter constructor is annotated with RequiresUnreferencedCode.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "The formatter constructor is annotated with RequiresDynamicCode.")]
    private Task SerializeToPipeUnconditionalAsync(
        System.IO.Pipelines.PipeWriter bodyWriter,
        object value,
        Type objectType,
        CancellationToken cancellationToken)
    {
        if (_context is not null)
        {
            return XmlSerializer.SerializeAsync(bodyWriter, value, objectType, _context, cancellationToken);
        }

        return XmlSerializer.SerializeAsync(bodyWriter, value, objectType, _options, cancellationToken);
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The formatter constructor is annotated with RequiresUnreferencedCode.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "The formatter constructor is annotated with RequiresDynamicCode.")]
    private Task SerializeToStreamUnconditionalAsync(
        Stream stream,
        object value,
        Type objectType,
        CancellationToken cancellationToken)
    {
        if (_context is not null)
        {
            return XmlSerializer.SerializeAsync(stream, value, objectType, _context, cancellationToken);
        }

        return XmlSerializer.SerializeAsync(stream, value, objectType, _options, cancellationToken);
    }

    /// <summary>
    /// Stages initial non-UTF-8 response output (including BOM) in a zeroing pooled buffer up to
    /// 64 KiB before touching <see cref="HttpResponse.Body"/>, then transitions to direct async
    /// streaming once the threshold is exceeded.
    /// </summary>
    private sealed class StagingResponseStream : Stream
    {
        private const int StagingThresholdBytes = 64 * 1024;
        private const int InitialCapacity = 4096;

        [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "Caller-owned HTTP response body stream is never disposed by StagingResponseStream.")]
        private readonly Stream _destination;
        private XmlPooledBufferWriter? _stage;
        private bool _disposed;

        internal StagingResponseStream(Stream destination)
        {
            _destination = destination;
            _stage = new XmlPooledBufferWriter(InitialCapacity, zeroBuffersOnDispose: true);
        }

        internal bool HasCommitted { get; private set; }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => !_disposed;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (HasCommitted)
                _destination.Flush();
        }

        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return HasCommitted
                ? _destination.FlushAsync(cancellationToken)
                : cancellationToken.IsCancellationRequested
                    ? Task.FromCanceled(cancellationToken)
                    : Task.CompletedTask;
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            ValidateBufferArguments(buffer, offset, count);
            Write(buffer.AsSpan(offset, count));
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (buffer.IsEmpty)
                return;

            if (!HasCommitted && _stage is { } stage)
            {
                if ((long)stage.WrittenCount + buffer.Length <= StagingThresholdBytes)
                {
                    buffer.CopyTo(stage.GetSpan(buffer.Length));
                    stage.Advance(buffer.Length);
                    return;
                }

                HasCommitted = true;
                _stage = null;
                try
                {
                    if (stage.WrittenCount > 0)
                        _destination.Write(stage.WrittenSpan);
                }
                finally
                {
                    stage.Dispose();
                }
            }

            _destination.Write(buffer);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            ValidateBufferArguments(buffer, offset, count);
            return WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (cancellationToken.IsCancellationRequested)
                return ValueTask.FromCanceled(cancellationToken);
            if (buffer.IsEmpty)
                return ValueTask.CompletedTask;

            if (!HasCommitted && _stage is { } stage)
            {
                if ((long)stage.WrittenCount + buffer.Length <= StagingThresholdBytes)
                {
                    buffer.Span.CopyTo(stage.GetSpan(buffer.Length));
                    stage.Advance(buffer.Length);
                    return ValueTask.CompletedTask;
                }

                return SpillAndWriteAsync(stage, buffer, cancellationToken);
            }

            return _destination.WriteAsync(buffer, cancellationToken);
        }

        private async ValueTask SpillAndWriteAsync(XmlPooledBufferWriter stage, ReadOnlyMemory<byte> next, CancellationToken cancellationToken)
        {
            _stage = null;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                HasCommitted = true;
                if (stage.WrittenCount > 0)
                    await stage.WriteToAsync(_destination, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                stage.Dispose();
            }

            await _destination.WriteAsync(next, cancellationToken).ConfigureAwait(false);
        }

        internal async ValueTask CommitFinalAsync(CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (HasCommitted || _stage is not { } stage)
                return;

            _stage = null;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (stage.WrittenCount > 0)
                {
                    HasCommitted = true;
                    await stage.WriteToAsync(_destination, cancellationToken).ConfigureAwait(false);
                }
            }
            finally
            {
                stage.Dispose();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_disposed)
            {
                _disposed = true;
                _stage?.Dispose();
                _stage = null;
            }
            base.Dispose(disposing);
        }

        public override ValueTask DisposeAsync()
        {
            if (!_disposed)
            {
                _disposed = true;
                _stage?.Dispose();
                _stage = null;
            }
            return base.DisposeAsync();
        }
    }
}
