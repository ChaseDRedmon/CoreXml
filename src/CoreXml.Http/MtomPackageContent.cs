using System.Net;
using CoreXml.Mtom;

namespace CoreXml.Http;

/// <summary>
/// Provides AOT-safe streaming HTTP content for custom or SOAP 1.2 / IHE ITI-39 MTOM/XOP packages
/// written directly through <see cref="XmlMtomPackageWriter"/>.
/// </summary>
public sealed class MtomPackageContent : HttpContent
{
    private readonly Func<XmlMtomPackageWriter, CancellationToken, ValueTask>? _writePackageAsync;
    private readonly Action<XmlMtomPackageWriter>? _writePackage;
    private readonly XmlXopLimits? _limits;

    /// <summary>Gets a clone of the optional MTOM/XOP resource limits configured for this content.</summary>
    public XmlXopLimits? Limits => _limits?.Clone();

    /// <summary>Gets the MIME multipart boundary matching <see cref="System.Net.Http.Headers.HttpContentHeaders.ContentType"/>.</summary>
    public string Boundary { get; }

    /// <summary>Gets the normalized Content-ID of the root XOP XML Infoset part.</summary>
    public string StartContentId { get; }

    /// <summary>Gets the <c>start-info</c> media type emitted on the root XOP XML Infoset part.</summary>
    public string StartInfo { get; }

    /// <summary>Initializes a new <see cref="MtomPackageContent"/> using an asynchronous package writer callback.</summary>
    public MtomPackageContent(
        Func<XmlMtomPackageWriter, CancellationToken, ValueTask> writePackageAsync,
        string? startInfo = "application/soap+xml",
        string? boundary = null,
        string? startContentId = null,
        XmlXopLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(writePackageAsync);

        _writePackageAsync = writePackageAsync;
        _limits = limits?.Clone();
        MtomHttpHelpers.ValidatedMtomHeader header = MtomHttpHelpers.CreateValidatedHeader(
            startInfo,
            boundary,
            startContentId,
            _limits);

        Boundary = header.Boundary;
        StartContentId = header.StartContentId;
        StartInfo = header.StartInfo;
        Headers.ContentType = header.ContentType;
    }

    /// <summary>Initializes a new <see cref="MtomPackageContent"/> using a synchronous package writer callback.</summary>
    public MtomPackageContent(
        Action<XmlMtomPackageWriter> writePackage,
        string? startInfo = "application/soap+xml",
        string? boundary = null,
        string? startContentId = null,
        XmlXopLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(writePackage);

        _writePackage = writePackage;
        _limits = limits?.Clone();
        MtomHttpHelpers.ValidatedMtomHeader header = MtomHttpHelpers.CreateValidatedHeader(
            startInfo,
            boundary,
            startContentId,
            _limits);

        Boundary = header.Boundary;
        StartContentId = header.StartContentId;
        StartInfo = header.StartInfo;
        Headers.ContentType = header.ContentType;
    }

    /// <inheritdoc />
    protected override bool TryComputeLength(out long length)
    {
        length = 0;
        return false;
    }

    /// <inheritdoc />
    protected override void SerializeToStream(Stream stream, TransportContext? context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        cancellationToken.ThrowIfCancellationRequested();

        if (_writePackage is null)
        {
            throw new NotSupportedException(
                "Synchronous serialization is not supported when MtomPackageContent is created with an asynchronous writer callback. Use asynchronous HTTP send APIs.");
        }

        using var package = new XmlMtomPackageWriter(
            stream,
            startInfo: StartInfo,
            boundary: Boundary,
            startContentId: StartContentId,
            limits: _limits,
            leaveOpen: true);

        _writePackage(package);
        package.Complete();
    }

    /// <inheritdoc />
    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
        SerializeToStreamAsync(stream, context, CancellationToken.None);

    /// <inheritdoc />
    protected override async Task SerializeToStreamAsync(
        Stream stream,
        TransportContext? context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        cancellationToken.ThrowIfCancellationRequested();

        var package = new XmlMtomPackageWriter(
            stream,
            startInfo: StartInfo,
            boundary: Boundary,
            startContentId: StartContentId,
            limits: _limits,
            leaveOpen: true);

        await using (package.ConfigureAwait(false))
        {
            if (_writePackageAsync is not null)
            {
                await _writePackageAsync(package, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                _writePackage!(package);
            }

            await package.CompleteAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
