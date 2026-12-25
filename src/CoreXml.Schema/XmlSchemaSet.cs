using System.Buffers;
using System.Globalization;
using System.Text;
using CoreXml.Schema.Model;

namespace CoreXml.Schema;

/// <summary>
/// Mutable builder for collecting one or more W3C XSD 1.0 schema documents and compiling them
/// into an immutable, thread-safe <see cref="XmlCompiledSchema"/>.
/// </summary>
public sealed class XmlSchemaSet
{
    private const long DefaultMaxSchemaBytes = 16L * 1024 * 1024;
    private readonly List<(string? TargetNamespace, ReadOnlyMemory<byte> Utf8Schema, string? Location)> _schemas = [];
    private long _maxSchemaBytes = DefaultMaxSchemaBytes;

    /// <summary>Gets the number of schema documents currently added to this set.</summary>
    public int Count => _schemas.Count;

    /// <summary>
    /// Gets or sets the default maximum UTF-8 byte count permitted when ingesting a schema from a <see cref="Stream"/>
    /// via <see cref="Add(string?, Stream, string?)"/>. Defaults to <c>16 MiB</c>.
    /// </summary>
    public long MaxSchemaBytes
    {
        get => _maxSchemaBytes;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxSchemaBytes = value;
        }
    }

    /// <summary>Adds an XSD 1.0 schema document from UTF-8 bytes.</summary>
    public XmlSchemaSet Add(string? targetNamespace, ReadOnlySpan<byte> utf8Schema, string? schemaLocation = null)
    {
        _schemas.Add((targetNamespace, utf8Schema.ToArray(), schemaLocation));
        return this;
    }

    /// <summary>Adds an XSD 1.0 schema document from UTF-8 memory without copying.</summary>
    public XmlSchemaSet Add(string? targetNamespace, ReadOnlyMemory<byte> utf8Schema, string? schemaLocation = null)
    {
        _schemas.Add((targetNamespace, utf8Schema, schemaLocation));
        return this;
    }

    /// <summary>Adds an XSD 1.0 schema document from an XML string.</summary>
    public XmlSchemaSet Add(string? targetNamespace, string xsdXml, string? schemaLocation = null)
    {
        ArgumentNullException.ThrowIfNull(xsdXml);
        if (xsdXml.Length > 0 && xsdXml[0] == '\uFEFF')
        {
            throw new XmlSchemaException(
                "Malformed XSD schema XML: Leading U+FEFF (BOM) is not permitted in a string XML input.",
                XmlSchemaErrorCode.XmlSyntaxError,
                schemaLocation);
        }
        byte[] utf8;
        try
        {
            utf8 = XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf8).GetBytes(xsdXml);
        }
        catch (EncoderFallbackException ex)
        {
            throw new XmlSchemaException(
                $"Malformed XSD schema XML: {ex.Message}",
                XmlSchemaErrorCode.XmlSyntaxError,
                schemaLocation,
                innerException: ex);
        }

        _schemas.Add((targetNamespace, utf8, schemaLocation));
        return this;
    }

    /// <summary>
    /// Adds an XSD 1.0 schema document from a UTF-8 stream (the caller retains ownership of <paramref name="utf8Schema"/>),
    /// failing closed if the stream exceeds <see cref="MaxSchemaBytes"/> without buffering unbounded input.
    /// </summary>
    public XmlSchemaSet Add(string? targetNamespace, Stream utf8Schema, string? schemaLocation = null) =>
        Add(targetNamespace, utf8Schema, schemaLocation, _maxSchemaBytes);

    /// <summary>
    /// Adds an XSD 1.0 schema document from a UTF-8 stream (the caller retains ownership of <paramref name="utf8Schema"/>),
    /// failing closed with <see cref="XmlSchemaException"/> (<see cref="XmlSchemaErrorCode.LimitExceeded"/>) if the stream
    /// exceeds <paramref name="maxBytes"/> without buffering unbounded input.
    /// </summary>
    public XmlSchemaSet Add(string? targetNamespace, Stream utf8Schema, string? schemaLocation, long maxBytes)
    {
        ArgumentNullException.ThrowIfNull(utf8Schema);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        byte[] bytes = ReadBoundedStream(utf8Schema, maxBytes, schemaLocation);
        _schemas.Add((targetNamespace, bytes, schemaLocation));
        return this;
    }

    /// <summary>
    /// Compiles all added schema documents (and any <c>xs:import</c>/<c>xs:include</c> resolved via
    /// <see cref="XmlSchemaCompilationOptions.Resolver"/>) into an immutable, thread-safe <see cref="XmlCompiledSchema"/>.
    /// </summary>
    public XmlCompiledSchema Compile(XmlSchemaCompilationOptions? options = null)
    {
        if (_schemas.Count == 0)
            throw new XmlSchemaException("At least one XSD 1.0 schema document must be added before compiling.");

        XmlSchemaCompilationOptions validated = options is null ? new XmlSchemaCompilationOptions() : options.ValidateAndClone();
        CompiledSchemaIndex index = XsdSchemaCompiler.Compile(_schemas, validated);
        return new XmlCompiledSchema(index);
    }

    private static byte[] ReadBoundedStream(Stream utf8Schema, long maxBytes, string? schemaLocation)
    {
        int effectiveMax = (int)Math.Min(maxBytes, Array.MaxLength);
        int initialCap = 4096;

        if (utf8Schema.CanSeek)
        {
            long remaining = utf8Schema.Length - utf8Schema.Position;
            if (remaining > effectiveMax)
                throw CreateLimitException(maxBytes, schemaLocation);
            if (remaining == 0)
            {
                // Still probe 1 byte in case a seekable stream reports stale Length or grows.
                byte probeByte = 0;
                Span<byte> probe = new Span<byte>(ref probeByte);
                int extra = utf8Schema.Read(probe);
                if (extra == 0)
                    return [];
                return ReadRemainingPooled(utf8Schema, probe[0], effectiveMax, maxBytes, schemaLocation);
            }
            if (remaining > 0)
            {
                // Single-copy fast path for seekable streams with known bounded length.
                int expected = (int)remaining;
                byte[] exact = new byte[expected];
                int totalRead = 0;
                while (totalRead < expected)
                {
                    int n = utf8Schema.Read(exact, totalRead, expected - totalRead);
                    if (n == 0)
                        return totalRead == 0 ? [] : exact.AsSpan(0, totalRead).ToArray();
                    totalRead += n;
                }

                // Check for any bytes beyond the originally reported Length.
                byte tailProbeByte = 0;
                Span<byte> tailProbe = new Span<byte>(ref tailProbeByte);
                if (utf8Schema.Read(tailProbe) == 0)
                    return exact;
                if (totalRead >= effectiveMax)
                    throw CreateLimitException(maxBytes, schemaLocation);

                return ReadContinuationPooled(utf8Schema, exact, tailProbe[0], effectiveMax, maxBytes, schemaLocation);
            }
        }

        byte[] rented = ArrayPool<byte>.Shared.Rent(Math.Min(initialCap, effectiveMax));
        int total = 0;
        byte eofProbeByte = 0;
        Span<byte> eofProbe = new Span<byte>(ref eofProbeByte);
        try
        {
            while (true)
            {
                if (total == effectiveMax)
                {
                    if (utf8Schema.Read(eofProbe) > 0)
                        throw CreateLimitException(maxBytes, schemaLocation);
                    break;
                }

                if (total == rented.Length)
                {
                    int nextSize = (int)Math.Min((long)effectiveMax, Math.Max((long)rented.Length * 2, 4096L));
                    byte[] grown = ArrayPool<byte>.Shared.Rent(nextSize);
                    rented.AsSpan(0, total).CopyTo(grown);
                    ArrayPool<byte>.Shared.Return(rented, clearArray: true);
                    rented = grown;
                }

                int maxRead = Math.Min(rented.Length - total, effectiveMax - total);
                int read = utf8Schema.Read(rented, total, maxRead);
                if (read == 0)
                    break;
                total += read;
            }

            return total == 0 ? [] : rented.AsSpan(0, total).ToArray();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented, clearArray: true);
        }
    }

    private static byte[] ReadRemainingPooled(Stream stream, byte firstByte, int effectiveMax, long maxBytes, string? schemaLocation)
    {
        if (effectiveMax < 1)
            throw CreateLimitException(maxBytes, schemaLocation);
        byte[] prefix = [firstByte];
        return ReadContinuationPooled(stream, prefix, extraByte: null, effectiveMax, maxBytes, schemaLocation);
    }

    private static byte[] ReadContinuationPooled(Stream stream, byte[] alreadyRead, byte? extraByte, int effectiveMax, long maxBytes, string? schemaLocation)
    {
        int startLen = alreadyRead.Length + (extraByte.HasValue ? 1 : 0);
        if (startLen > effectiveMax)
            throw CreateLimitException(maxBytes, schemaLocation);

        int initCap = (int)Math.Min((long)effectiveMax, Math.Max((long)startLen * 2, 4096L));
        byte[] rented = ArrayPool<byte>.Shared.Rent(initCap);
        int total = alreadyRead.Length;
        byte eofProbeByte = 0;
        Span<byte> eofProbe = new Span<byte>(ref eofProbeByte);
        try
        {
            alreadyRead.AsSpan().CopyTo(rented);
            if (extraByte.HasValue)
                rented[total++] = extraByte.Value;

            while (true)
            {
                if (total == effectiveMax)
                {
                    if (stream.Read(eofProbe) > 0)
                        throw CreateLimitException(maxBytes, schemaLocation);
                    break;
                }

                if (total == rented.Length)
                {
                    int nextSize = (int)Math.Min((long)effectiveMax, Math.Max((long)rented.Length * 2, 4096L));
                    byte[] grown = ArrayPool<byte>.Shared.Rent(nextSize);
                    rented.AsSpan(0, total).CopyTo(grown);
                    ArrayPool<byte>.Shared.Return(rented, clearArray: true);
                    rented = grown;
                }

                int maxRead = Math.Min(rented.Length - total, effectiveMax - total);
                int read = stream.Read(rented, total, maxRead);
                if (read == 0)
                    break;
                total += read;
            }

            return rented.AsSpan(0, total).ToArray();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented, clearArray: true);
        }
    }

    private static XmlSchemaException CreateLimitException(long maxBytes, string? schemaLocation) =>
        new(
            string.Create(CultureInfo.InvariantCulture, $"Schema stream size exceeded MaxSchemaBytes ({maxBytes})."),
            XmlSchemaErrorCode.LimitExceeded,
            schemaLocation);
}
