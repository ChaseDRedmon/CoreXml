using System.Diagnostics.CodeAnalysis;
using CoreXml.Catalogs;
using System.Text;

namespace CoreXml.DtdInfoset;

/// <summary>
/// Wraps an optional <see cref="IXmlExternalResourceResolver"/> to supply a bounded,
/// in-memory allowlist of named character entities via numeric character references with zero external I/O.
/// Existing external DTD declarations always take precedence via XML 1.0 first-declaration-wins.
/// </summary>
internal sealed class NamedEntityAugmentingResolver(
    IXmlExternalResourceResolver? inner,
    DtdNamedEntityTable table,
    bool isStandaloneYes,
    string documentBaseUri,
    ExternalDoctypeInfo? wrappedExternalDoctype) : IXmlExternalResourceResolver
{
    internal const string VirtualSubsetUri = "urn:stx:dtd-infoset:named-entities";
    internal const string WrappedRootSubsetUri = "urn:stx:dtd-infoset:wrapped-external-subset";

    private static readonly Encoding s_strictUtf8NoBom = XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf8);
    private static readonly Encoding s_strictUtf16LeNoBom = XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf16LittleEndian);
    private static readonly Encoding s_strictUtf16BeNoBom = XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf16BigEndian);
    private static readonly UTF32Encoding s_strictUtf32LeNoBom = new(bigEndian: false, byteOrderMark: false, throwOnInvalidCharacters: true);
    private static readonly UTF32Encoding s_strictUtf32BeNoBom = new(bigEndian: true, byteOrderMark: false, throwOnInvalidCharacters: true);
    private static readonly Encoding s_strictAscii = Encoding.GetEncoding(20127, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);

    // Per-instance unguessable NCName suffixes prevent internal-subset shadowing / hijacking.
    private readonly string _wrappedPeName = "__stx_orig_" + Guid.NewGuid().ToString("N");
    private readonly string _neRefPeName = "__stx_ne_" + Guid.NewGuid().ToString("N");
    private int _augmented;

    internal string NeRefPeName => _neRefPeName;
    internal string WrappedPeName => _wrappedPeName;

    public XmlExternalResource? Resolve(XmlExternalResourceRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (TryHandleVirtualRequest(request, out XmlExternalResource? virtualResource))
        {
            return virtualResource;
        }

        if (IsWrappedOriginalRequest(request, out XmlExternalResourceRequest? unwrappedRequest))
        {
            return inner?.Resolve(unwrappedRequest);
        }

        if (inner is null)
        {
            return null;
        }

        if (ShouldAppendToCatalogSubset(request) && TryResolveCatalogDirect(inner, request, out XmlExternalResource? appended))
        {
            return appended;
        }

        return inner.Resolve(request);
    }

    public ValueTask<XmlExternalResource?> ResolveAsync(
        XmlExternalResourceRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        if (TryHandleVirtualRequest(request, out XmlExternalResource? virtualResource))
        {
            return new ValueTask<XmlExternalResource?>(virtualResource);
        }

        if (IsWrappedOriginalRequest(request, out XmlExternalResourceRequest? unwrappedRequest))
        {
            return inner is null
                ? new ValueTask<XmlExternalResource?>((XmlExternalResource?)null)
                : inner.ResolveAsync(unwrappedRequest, cancellationToken);
        }

        if (inner is null)
        {
            return new ValueTask<XmlExternalResource?>((XmlExternalResource?)null);
        }

        if (ShouldAppendToCatalogSubset(request) && TryResolveCatalogDirect(inner, request, out XmlExternalResource? appended))
        {
            return new ValueTask<XmlExternalResource?>(appended);
        }

        return inner.ResolveAsync(request, cancellationToken);
    }

    private bool TryResolveCatalogDirect(
        IXmlExternalResourceResolver resolver,
        XmlExternalResourceRequest request,
        out XmlExternalResource? resource)
    {
        if (resolver is CatalogJailedDtdResolver jailed)
        {
            resource = jailed.ResolveWithTrailingEntities(request, table, _neRefPeName);
            return true;
        }

        if (resolver is CatalogExternalResourceResolver catalogResolver)
        {
            if (CatalogJailedDtdResolver.ResolveCatalogBytes(catalogResolver, request, out ReadOnlyMemory<byte> bytes, out string? resolvedUri) == CatalogResolutionStatus.Resolved)
            {
                resource = XmlExternalResource.FromStream(
                    CreateAppendedStream(bytes, table, _neRefPeName),
                    resolvedUri!,
                    leaveOpen: false);
                return true;
            }

            resource = null;
            return true;
        }

        resource = null;
        return false;
    }

    private bool ShouldAppendToCatalogSubset(XmlExternalResourceRequest request) =>
        request.Kind == XmlExternalResourceKind.ExternalDtdSubset &&
        !isStandaloneYes &&
        table.Count > 0 &&
        Interlocked.Exchange(ref _augmented, 1) == 0;

    private bool TryHandleVirtualRequest(XmlExternalResourceRequest request, out XmlExternalResource? resource)
    {
        if (request.Kind == XmlExternalResourceKind.ExternalDtdSubset &&
            string.Equals(request.SystemId, VirtualSubsetUri, StringComparison.Ordinal))
        {
            resource = isStandaloneYes || table.Count == 0
                ? null
                : XmlExternalResource.FromBytes(table.ExternalSubsetUtf8Bytes, VirtualSubsetUri);
            return true;
        }

        if (request.Kind == XmlExternalResourceKind.ExternalParameterEntity &&
            string.Equals(request.EntityName, _neRefPeName, StringComparison.Ordinal) &&
            string.Equals(request.SystemId, VirtualSubsetUri, StringComparison.Ordinal))
        {
            resource = isStandaloneYes || table.Count == 0
                ? null
                : XmlExternalResource.FromBytes(table.ExternalSubsetUtf8Bytes, VirtualSubsetUri);
            return true;
        }

        if (request.Kind == XmlExternalResourceKind.ExternalDtdSubset &&
            string.Equals(request.SystemId, WrappedRootSubsetUri, StringComparison.Ordinal))
        {
            if (wrappedExternalDoctype is null || inner is null || isStandaloneYes || table.Count == 0)
            {
                resource = null;
                return true;
            }

            var sb = new StringBuilder();
            sb.Append("<!ENTITY % ");
            sb.Append(_wrappedPeName);
            sb.Append(' ');
            if (wrappedExternalDoctype.PublicId is not null)
            {
                sb.Append("PUBLIC ");
                AppendQuotedLiteral(sb, wrappedExternalDoctype.PublicId, wrappedExternalDoctype.PublicQuote);
                sb.Append(' ');
            }
            else
            {
                sb.Append("SYSTEM ");
            }

            AppendQuotedLiteral(sb, wrappedExternalDoctype.SystemId, wrappedExternalDoctype.SystemQuote);
            sb.Append(">\n%");
            sb.Append(_wrappedPeName);
            sb.Append(";\n");
            sb.Append(table.ExternalSubsetText);

            resource = XmlExternalResource.FromBytes(GetStrictBytes(s_strictUtf8NoBom, sb.ToString()), WrappedRootSubsetUri);
            return true;
        }

        resource = null;
        return false;
    }

    private bool IsWrappedOriginalRequest(
        XmlExternalResourceRequest request,
        [NotNullWhen(true)] out XmlExternalResourceRequest? unwrappedRequest)
    {
        if (wrappedExternalDoctype is not null &&
            request.Kind == XmlExternalResourceKind.ExternalParameterEntity &&
            string.Equals(request.EntityName, _wrappedPeName, StringComparison.Ordinal) &&
            string.Equals(request.BaseUri, WrappedRootSubsetUri, StringComparison.Ordinal))
        {
            unwrappedRequest = new XmlExternalResourceRequest(
                XmlExternalResourceKind.ExternalDtdSubset,
                entityName: null,
                publicId: wrappedExternalDoctype.PublicId,
                systemId: wrappedExternalDoctype.SystemId,
                baseUri: documentBaseUri);
            return true;
        }

        unwrappedRequest = null;
        return false;
    }

    private static void AppendQuotedLiteral(StringBuilder sb, string value, char quote)
    {
        sb.Append(quote);
        sb.Append(value);
        sb.Append(quote);
    }

    internal static Stream CreateAppendedStream(ReadOnlyMemory<byte> prefix, DtdNamedEntityTable table, string neRefPeName) =>
        new TrailerAppendingStream(inner: null, prefix, table, neRefPeName);

    internal static Stream CreateAppendedStream(Stream inner, DtdNamedEntityTable table, string neRefPeName) =>
        new TrailerAppendingStream(inner, ReadOnlyMemory<byte>.Empty, table, neRefPeName);

    private static byte[] EncodeTrailer(ReadOnlySpan<byte> headerBytes, DtdNamedEntityTable table, string neRefPeName)
    {
        string trailerText = "\n" + table.ExternalSubsetText;

        // EBCDIC "<?xml" signature (0x4C 0x6F 0xA7 0x94): fail loudly instead of silently dropping entities.
        if (headerBytes.Length >= 4 &&
            headerBytes[0] == 0x4C && headerBytes[1] == 0x6F && headerBytes[2] == 0xA7 && headerBytes[3] == 0x94)
        {
            throw new XmlProcessingException("DtdNamedEntityTable cannot be combined with an EBCDIC external DTD subset.");
        }

        // UTF-32BE BOM or "<"
        if (headerBytes.Length >= 4 &&
            ((headerBytes[0] == 0x00 && headerBytes[1] == 0x00 && headerBytes[2] == 0xFE && headerBytes[3] == 0xFF) ||
             (headerBytes[0] == 0x00 && headerBytes[1] == 0x00 && headerBytes[2] == 0x00 && headerBytes[3] == 0x3C)))
        {
            return GetStrictBytes(s_strictUtf32BeNoBom, trailerText);
        }

        // UTF-32LE BOM or "<"
        if (headerBytes.Length >= 4 &&
            ((headerBytes[0] == 0xFF && headerBytes[1] == 0xFE && headerBytes[2] == 0x00 && headerBytes[3] == 0x00) ||
             (headerBytes[0] == 0x3C && headerBytes[1] == 0x00 && headerBytes[2] == 0x00 && headerBytes[3] == 0x00)))
        {
            return GetStrictBytes(s_strictUtf32LeNoBom, trailerText);
        }

        // UTF-16BE BOM or "<"
        if (headerBytes.Length >= 2 &&
            ((headerBytes[0] == 0xFE && headerBytes[1] == 0xFF) ||
             (headerBytes[0] == 0x00 && headerBytes[1] == 0x3C)))
        {
            return GetStrictBytes(s_strictUtf16BeNoBom, trailerText);
        }

        // UTF-16LE BOM or "<"
        if (headerBytes.Length >= 2 &&
            ((headerBytes[0] == 0xFF && headerBytes[1] == 0xFE) ||
             (headerBytes[0] == 0x3C && headerBytes[1] == 0x00)))
        {
            return GetStrictBytes(s_strictUtf16LeNoBom, trailerText);
        }

        // ASCII-compatible stream (UTF-8 / US-ASCII / ISO-8859-1 / Windows-1252).
        if (!table.IsAsciiOnly && HasNonUtf8TextDeclEncoding(headerBytes))
        {
            string peTrailer = "\n<!ENTITY % " + neRefPeName + " SYSTEM \"" + VirtualSubsetUri + "\">%" + neRefPeName + ";\n";
            return GetStrictBytes(s_strictAscii, peTrailer);
        }

        return GetStrictBytes(s_strictUtf8NoBom, trailerText);
    }

    private static byte[] GetStrictBytes(Encoding encoding, string text)
    {
        try
        {
            return encoding.GetBytes(text);
        }
        catch (EncoderFallbackException ex)
        {
            throw new FormatException("Invalid character sequence while encoding DTD subset.", ex);
        }
    }

    private static bool HasNonUtf8TextDeclEncoding(ReadOnlySpan<byte> header)
    {
        ReadOnlySpan<byte> data = header;
        if (data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF)
        {
            return false;
        }

        if (data.Length < 6 ||
            !(data[0] == (byte)'<' && data[1] == (byte)'?' && data[2] == (byte)'x' &&
              data[3] == (byte)'m' && data[4] == (byte)'l' && data[5] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n'))
        {
            return false;
        }

        int end = data.IndexOf("?>"u8);
        if (end < 0)
        {
            return true;
        }

        string decl;
        try
        {
            decl = s_strictAscii.GetString(data[..end]);
        }
        catch (DecoderFallbackException ex)
        {
            throw new FormatException("Invalid non-ASCII byte sequence in external DTD text declaration.", ex);
        }

        return !decl.Contains("utf-8", StringComparison.OrdinalIgnoreCase);
    }

    private sealed class TrailerAppendingStream : Stream
    {
        private Stream? _inner;
        private readonly ReadOnlyMemory<byte> _memoryPrefix;
        private readonly DtdNamedEntityTable _table;
        private readonly string _neRefPeName;
        private int _memoryOffset;
        private byte[]? _sniffer;
        private int _snifferLength;
        private int _snifferOffset;
        private bool _innerEof;
        private byte[]? _trailer;
        private int _trailerOffset;

        public TrailerAppendingStream(Stream? inner, ReadOnlyMemory<byte> memoryPrefix, DtdNamedEntityTable table, string neRefPeName)
        {
            _inner = inner;
            _memoryPrefix = memoryPrefix;
            _table = table;
            _neRefPeName = neRefPeName;
            if (inner is null)
            {
                _innerEof = true;
                _trailer = EncodeTrailer(memoryPrefix.Span, table, neRefPeName);
            }
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (buffer.IsEmpty)
            {
                return 0;
            }

            if (_inner is null)
            {
                if (_memoryOffset < _memoryPrefix.Length)
                {
                    int copy = Math.Min(buffer.Length, _memoryPrefix.Length - _memoryOffset);
                    _memoryPrefix.Span.Slice(_memoryOffset, copy).CopyTo(buffer);
                    _memoryOffset += copy;
                    return copy;
                }

                return ReadTrailer(buffer);
            }

            if (_sniffer is null)
            {
                int headerCap = _table.IsAsciiOnly ? 4 : 256;
                byte[] sniffer = new byte[headerCap];
                int filled = 0;
                bool eof = false;
                while (filled < sniffer.Length)
                {
                    int r = _inner.Read(sniffer, filled, sniffer.Length - filled);
                    if (r == 0)
                    {
                        eof = true;
                        break;
                    }

                    filled += r;
                }

                byte[] trailer = EncodeTrailer(sniffer.AsSpan(0, filled), _table, _neRefPeName);
                _sniffer = sniffer;
                _snifferLength = filled;
                _innerEof = eof;
                _trailer = trailer;
            }

            if (_snifferOffset < _snifferLength)
            {
                int copy = Math.Min(buffer.Length, _snifferLength - _snifferOffset);
                _sniffer.AsSpan(_snifferOffset, copy).CopyTo(buffer);
                _snifferOffset += copy;
                return copy;
            }

            if (!_innerEof)
            {
                int read = _inner.Read(buffer);
                if (read > 0)
                {
                    return read;
                }

                _innerEof = true;
            }

            return ReadTrailer(buffer);
        }

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            await ReadAsync(buffer.AsMemory(offset, count), cancellationToken).ConfigureAwait(false);

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (buffer.IsEmpty)
            {
                return 0;
            }

            if (_inner is null)
            {
                return Read(buffer.Span);
            }

            if (_sniffer is null)
            {
                int headerCap = _table.IsAsciiOnly ? 4 : 256;
                byte[] sniffer = new byte[headerCap];
                int filled = 0;
                bool eof = false;
                while (filled < sniffer.Length)
                {
                    int r = await _inner.ReadAsync(sniffer.AsMemory(filled, sniffer.Length - filled), cancellationToken).ConfigureAwait(false);
                    if (r == 0)
                    {
                        eof = true;
                        break;
                    }

                    filled += r;
                }

                byte[] trailer = EncodeTrailer(sniffer.AsSpan(0, filled), _table, _neRefPeName);
                _sniffer = sniffer;
                _snifferLength = filled;
                _innerEof = eof;
                _trailer = trailer;
            }

            if (_snifferOffset < _snifferLength)
            {
                int copy = Math.Min(buffer.Length, _snifferLength - _snifferOffset);
                _sniffer.AsMemory(_snifferOffset, copy).CopyTo(buffer);
                _snifferOffset += copy;
                return copy;
            }

            if (!_innerEof)
            {
                int read = await _inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (read > 0)
                {
                    return read;
                }

                _innerEof = true;
            }

            return ReadTrailer(buffer.Span);
        }

        private int ReadTrailer(Span<byte> buffer)
        {
            if (_trailer is null || _trailerOffset >= _trailer.Length)
            {
                return 0;
            }

            int copy = Math.Min(buffer.Length, _trailer.Length - _trailerOffset);
            _trailer.AsSpan(_trailerOffset, copy).CopyTo(buffer);
            _trailerOffset += copy;
            return copy;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Stream? inner = _inner;
                _inner = null;
                inner?.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}

internal sealed record ExternalDoctypeInfo(
    string? PublicId,
    char PublicQuote,
    string SystemId,
    char SystemQuote);
