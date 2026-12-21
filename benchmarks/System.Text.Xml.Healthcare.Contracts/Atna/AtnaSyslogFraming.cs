using System.Buffers;
using System.Buffers.Text;
using System.Globalization;
using System.Text;
using System.Text.Xml.Serialization;

namespace System.Text.Xml.Healthcare.Contracts.Atna;

/// <summary>RFC 5424 syslog header metadata for IHE ITI-20 (ATNA) audit messages.</summary>
public readonly record struct AtnaSyslogHeader(
    int Facility = 10,
    int Severity = 5,
    string TimestampUtc = "2026-04-01T12:00:00.000Z",
    string Hostname = "gateway.example.invalid",
    string AppName = "stx-ihe-gw",
    string ProcId = "1001",
    string MsgId = AtnaNamespaces.Rfc5424MsgId,
    string StructuredData = "-")
{
    public static AtnaSyslogHeader Default { get; } = new(
        Facility: 10,
        Severity: 5,
        TimestampUtc: "2026-04-01T12:00:00.000Z",
        Hostname: "gateway.example.invalid",
        AppName: "stx-ihe-gw",
        ProcId: "1001",
        MsgId: AtnaNamespaces.Rfc5424MsgId,
        StructuredData: "-");

    public int Priority => (Facility * 8) + Severity;

    public void Validate()
    {
        if (Facility is < 0 or > 23)
            throw new ArgumentOutOfRangeException(nameof(Facility), Facility, "RFC 5424 facility must be 0..23.");
        if (Severity is < 0 or > 7)
            throw new ArgumentOutOfRangeException(nameof(Severity), Severity, "RFC 5424 severity must be 0..7.");

        ValidateToken(TimestampUtc, nameof(TimestampUtc), allowSpaces: false);
        ValidateToken(Hostname, nameof(Hostname), allowSpaces: false);
        ValidateToken(AppName, nameof(AppName), allowSpaces: false);
        ValidateToken(ProcId, nameof(ProcId), allowSpaces: false);
        ValidateToken(MsgId, nameof(MsgId), allowSpaces: false);
        if (string.IsNullOrEmpty(StructuredData))
            throw new ArgumentException("RFC 5424 header field must not be null or empty.", nameof(StructuredData));
        ValidateToken(StructuredData, nameof(StructuredData), allowSpaces: StructuredData.StartsWith('['));
    }

    private static void ValidateToken(string value, string paramName, bool allowSpaces)
    {
        if (string.IsNullOrEmpty(value))
            throw new ArgumentException("RFC 5424 header field must not be null or empty.", paramName);

        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c is '\0' or '\r' or '\n' || (!allowSpaces && c == ' ') || c > 0x7E || c < 0x20)
                throw new ArgumentException($"RFC 5424 header field '{paramName}' contains invalid character.", paramName);
        }
    }
}

/// <summary>Parsed RFC 5424 + UTF-8 BOM frame extracted from an RFC 6587 octet-counted stream.</summary>
public readonly record struct AtnaParsedSyslogFrame(
    int Priority,
    int Facility,
    int Severity,
    string Timestamp,
    string Hostname,
    string AppName,
    string ProcId,
    string MsgId,
    string StructuredData,
    bool HasUtf8Bom,
    ReadOnlyMemory<byte> XmlPayload);

/// <summary>
/// Zero-copy <see cref="IBufferWriter{T}"/> RFC 5424 + UTF-8 BOM + RFC 6587 octet-counting writer
/// and strict bounded deframer for IHE ITI-20 (ATNA) audit records.
/// </summary>
public static class AtnaSyslogFraming
{
    public const int DefaultMaxFrameBytes = 1024 * 1024;
    private const int MaxOctetLengthDigits = 10;

    private static ReadOnlySpan<byte> Utf8Bom => [0xEF, 0xBB, 0xBF];

    [ThreadStatic]
    private static ClearingBufferWriter? t_scratch;

    public static void WriteOctetCountedFrame(
        IBufferWriter<byte> destination,
        AtnaAuditMessage message,
        AtnaSyslogHeader header = default,
        XmlSerializerContext? context = null,
        XmlSerializerOptions? options = null,
        int maxFrameBytes = DefaultMaxFrameBytes)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(message);
        if (header == default)
            header = AtnaSyslogHeader.Default;

        ClearingBufferWriter scratch = AcquireScratch();
        try
        {
            WriteHeaderAndBom(scratch, header);
            if (options is not null)
                XmlSerializer.Serialize(scratch, message, options);
            else
                XmlSerializer.Serialize(scratch, message, context ?? AtnaXmlContext.Default);
            FlushFramed(destination, scratch.WrittenSpan, maxFrameBytes);
        }
        finally
        {
            scratch.ClearAndTrim();
        }
    }

    public static void WriteOctetCountedFrame(
        IBufferWriter<byte> destination,
        AtnaRfc3881AuditMessage message,
        AtnaSyslogHeader header = default,
        XmlSerializerContext? context = null,
        XmlSerializerOptions? options = null,
        int maxFrameBytes = DefaultMaxFrameBytes)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(message);
        if (header == default)
            header = AtnaSyslogHeader.Default;

        ClearingBufferWriter scratch = AcquireScratch();
        try
        {
            WriteHeaderAndBom(scratch, header);
            if (options is not null)
                XmlSerializer.Serialize(scratch, message, options);
            else
                XmlSerializer.Serialize(scratch, message, context ?? AtnaXmlContext.Default);
            FlushFramed(destination, scratch.WrittenSpan, maxFrameBytes);
        }
        finally
        {
            scratch.ClearAndTrim();
        }
    }

    public static void WriteOctetCountedFrame(
        IBufferWriter<byte> destination,
        ReadOnlySpan<byte> xmlUtf8,
        AtnaSyslogHeader header = default,
        bool includeUtf8Bom = true,
        int maxFrameBytes = DefaultMaxFrameBytes)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (header == default)
            header = AtnaSyslogHeader.Default;

        ClearingBufferWriter scratch = AcquireScratch();
        try
        {
            WriteHeaderAndBom(scratch, header, includeUtf8Bom);
            Span<byte> dst = scratch.GetSpan(xmlUtf8.Length);
            xmlUtf8.CopyTo(dst);
            scratch.Advance(xmlUtf8.Length);
            FlushFramed(destination, scratch.WrittenSpan, maxFrameBytes);
        }
        finally
        {
            scratch.ClearAndTrim();
        }
    }

    public static bool TryReadOctetCountedFrame(
        ReadOnlySpan<byte> input,
        out AtnaParsedSyslogFrame frame,
        out int bytesConsumed,
        int maxFrameBytes = DefaultMaxFrameBytes,
        bool requireUtf8Bom = true)
    {
        frame = default;
        bytesConsumed = 0;
        if (maxFrameBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxFrameBytes), maxFrameBytes, "maxFrameBytes must be positive.");

        if (input.IsEmpty)
            return false;

        long frameLen = 0;
        int digits = 0;
        int pos = 0;
        bool foundSpace = false;

        while (pos < input.Length)
        {
            byte b = input[pos++];
            if (b == (byte)' ')
            {
                if (digits == 0)
                    throw new InvalidDataException("RFC 6587 frame missing octet count before space.");
                foundSpace = true;
                break;
            }

            if (b is < (byte)'0' or > (byte)'9')
                throw new InvalidDataException("RFC 6587 octet count contains non-digit byte.");

            if (digits == 0 && b == (byte)'0')
                throw new InvalidDataException("RFC 6587 octet count must not start with '0'.");

            digits++;
            if (digits > MaxOctetLengthDigits)
                throw new InvalidDataException("RFC 6587 octet count prefix exceeds maximum length.");

            frameLen = (frameLen * 10) + (b - (byte)'0');
            if (frameLen > maxFrameBytes)
                throw new InvalidDataException("RFC 6587 octet count exceeds configured maxFrameBytes.");
        }

        if (!foundSpace)
            return false;

        if (frameLen <= 0)
            throw new InvalidDataException("RFC 6587 octet count must be positive.");

        if (input.Length - pos < frameLen)
            return false;

        int payloadLen = (int)frameLen;
        frame = ParseRfc5424Frame(input.Slice(pos, payloadLen), requireUtf8Bom);
        bytesConsumed = pos + payloadLen;
        return true;
    }

    public static bool TryReadOctetCountedFrame(
        ref ReadOnlySequence<byte> buffer,
        out AtnaParsedSyslogFrame frame,
        int maxFrameBytes = DefaultMaxFrameBytes,
        bool requireUtf8Bom = true)
    {
        frame = default;
        if (maxFrameBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxFrameBytes), maxFrameBytes, "maxFrameBytes must be positive.");

        if (buffer.IsEmpty)
            return false;

        var reader = new SequenceReader<byte>(buffer);
        long frameLen = 0;
        int digits = 0;
        bool foundSpace = false;

        while (reader.TryRead(out byte b))
        {
            if (b == (byte)' ')
            {
                if (digits == 0)
                    throw new InvalidDataException("RFC 6587 frame missing octet count before space.");
                foundSpace = true;
                break;
            }

            if (b is < (byte)'0' or > (byte)'9')
                throw new InvalidDataException("RFC 6587 octet count contains non-digit byte.");

            if (digits == 0 && b == (byte)'0')
                throw new InvalidDataException("RFC 6587 octet count must not start with '0'.");

            digits++;
            if (digits > MaxOctetLengthDigits)
                throw new InvalidDataException("RFC 6587 octet count prefix exceeds maximum length.");

            frameLen = (frameLen * 10) + (b - (byte)'0');
            if (frameLen > maxFrameBytes)
                throw new InvalidDataException("RFC 6587 octet count exceeds configured maxFrameBytes.");
        }

        if (!foundSpace)
            return false;

        if (frameLen <= 0)
            throw new InvalidDataException("RFC 6587 octet count must be positive.");

        if (reader.Remaining < frameLen)
            return false;

        int payloadLen = (int)frameLen;
        byte[] rented = ArrayPool<byte>.Shared.Rent(payloadLen);
        try
        {
            ReadOnlySequence<byte> frameSeq = buffer.Slice(reader.Position, payloadLen);
            frameSeq.CopyTo(rented);
            frame = ParseRfc5424Frame(rented.AsSpan(0, payloadLen), requireUtf8Bom);
            buffer = buffer.Slice(frameSeq.End);
            return true;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented, clearArray: true);
        }
    }

    private static AtnaParsedSyslogFrame ParseRfc5424Frame(ReadOnlySpan<byte> frameBytes, bool requireUtf8Bom)
    {
        if (frameBytes.Length < 6 || frameBytes[0] != (byte)'<')
            throw new InvalidDataException("RFC 5424 frame missing leading '<PRI>'.");

        int gt = frameBytes.IndexOf((byte)'>');
        if (gt is < 2 or > 4)
            throw new InvalidDataException("RFC 5424 PRI field is malformed.");

        ReadOnlySpan<byte> priSpan = frameBytes.Slice(1, gt - 1);
        if (priSpan.IsEmpty || (priSpan.Length > 1 && priSpan[0] == (byte)'0'))
            throw new InvalidDataException("RFC 5424 PRI value must not have leading zeros.");

        int pri = 0;
        for (int i = 0; i < priSpan.Length; i++)
        {
            byte b = priSpan[i];
            if (b is < (byte)'0' or > (byte)'9')
                throw new InvalidDataException("RFC 5424 PRI value must contain ASCII digits only.");
            pri = (pri * 10) + (b - (byte)'0');
        }

        if (pri is < 0 or > 191)
            throw new InvalidDataException("RFC 5424 PRI value must be in 0..191.");

        int pos = gt + 1;
        if (pos + 2 > frameBytes.Length || frameBytes[pos] != (byte)'1' || frameBytes[pos + 1] != (byte)' ')
            throw new InvalidDataException("RFC 5424 version must be '1' followed by SP.");
        pos += 2;

        string timestamp = ReadSpToken(frameBytes, ref pos, "TIMESTAMP");
        string hostname = ReadSpToken(frameBytes, ref pos, "HOSTNAME");
        string appName = ReadSpToken(frameBytes, ref pos, "APP-NAME");
        string procId = ReadSpToken(frameBytes, ref pos, "PROCID");
        string msgId = ReadSpToken(frameBytes, ref pos, "MSGID");
        string sd = ReadStructuredData(frameBytes, ref pos);

        ReadOnlySpan<byte> body = frameBytes[pos..];
        bool hasBom = body.Length >= 3 && body.StartsWith(Utf8Bom);
        if (requireUtf8Bom && !hasBom)
            throw new InvalidDataException("RFC 5424 ATNA XML message is missing the required UTF-8 BOM (EF BB BF).");

        ReadOnlySpan<byte> xmlSpan = hasBom ? body[3..] : body;
        byte[] xmlCopy = xmlSpan.ToArray();

        return new AtnaParsedSyslogFrame(
            pri,
            pri / 8,
            pri % 8,
            timestamp,
            hostname,
            appName,
            procId,
            msgId,
            sd,
            hasBom,
            xmlCopy);
    }

    private static string ReadSpToken(ReadOnlySpan<byte> data, ref int pos, string fieldName)
    {
        int relSpace = data[pos..].IndexOf((byte)' ');
        if (relSpace <= 0)
            throw new InvalidDataException($"RFC 5424 header missing '{fieldName}' token.");

        ReadOnlySpan<byte> token = data.Slice(pos, relSpace);
        for (int i = 0; i < token.Length; i++)
        {
            if (token[i] is < 0x21 or > 0x7E)
                throw new InvalidDataException($"RFC 5424 header '{fieldName}' token contains non-printable ASCII byte.");
        }

        string value = Encoding.ASCII.GetString(token);
        pos += relSpace + 1;
        return value;
    }

    private static string ReadStructuredData(ReadOnlySpan<byte> data, ref int pos)
    {
        if (pos >= data.Length)
            throw new InvalidDataException("RFC 5424 header missing STRUCTURED-DATA.");

        if (data[pos] == (byte)'-')
        {
            if (pos + 1 >= data.Length || data[pos + 1] != (byte)' ')
                throw new InvalidDataException("RFC 5424 NILVALUE STRUCTURED-DATA must be followed by SP.");
            pos += 2;
            return "-";
        }

        if (data[pos] != (byte)'[')
            throw new InvalidDataException("RFC 5424 STRUCTURED-DATA must start with '-' or '['.");

        int start = pos;
        bool inQuotes = false;
        bool escaped = false;
        int depth = 0;

        while (pos < data.Length)
        {
            byte b = data[pos++];
            if (inQuotes)
            {
                if (escaped) escaped = false;
                else if (b == (byte)'\\') escaped = true;
                else if (b == (byte)'"') inQuotes = false;
            }
            else if (b == (byte)'"')
            {
                inQuotes = true;
            }
            else if (b == (byte)'[')
            {
                if (depth != 0)
                    throw new InvalidDataException("RFC 5424 STRUCTURED-DATA must not nest '[' outside quotes.");
                depth++;
            }
            else if (b == (byte)']')
            {
                depth--;
                if (depth == 0)
                {
                    if (pos >= data.Length)
                        throw new InvalidDataException("RFC 5424 STRUCTURED-DATA must be followed by SP.");
                    if (data[pos] == (byte)' ')
                    {
                        string sd = Encoding.UTF8.GetString(data[start..pos]);
                        pos++;
                        return sd;
                    }
                    if (data[pos] != (byte)'[')
                        throw new InvalidDataException("RFC 5424 STRUCTURED-DATA element delimiter invalid.");
                }
            }
        }

        throw new InvalidDataException("RFC 5424 STRUCTURED-DATA is truncated.");
    }

    private static ClearingBufferWriter AcquireScratch()
    {
        ClearingBufferWriter? writer = t_scratch;
        if (writer is null)
        {
            writer = new ClearingBufferWriter();
            t_scratch = writer;
        }
        return writer;
    }

    private sealed class ClearingBufferWriter : IBufferWriter<byte>
    {
        private const int MaxRetainedBytes = 64 * 1024;
        private byte[]? _buffer;
        private int _written;

        public ReadOnlySpan<byte> WrittenSpan => _buffer.AsSpan(0, _written);

        public void Advance(int count)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(count);
            if (_buffer is null || count > _buffer.Length - _written)
                throw new InvalidOperationException("Advance exceeds allocated buffer capacity.");
            _written += count;
        }

        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            EnsureCapacity(sizeHint);
            return _buffer.AsMemory(_written);
        }

        public Span<byte> GetSpan(int sizeHint = 0)
        {
            EnsureCapacity(sizeHint);
            return _buffer.AsSpan(_written);
        }

        public void ClearAndTrim()
        {
            if (_buffer is not null)
            {
                if (_buffer.Length > MaxRetainedBytes)
                {
                    ArrayPool<byte>.Shared.Return(_buffer, clearArray: true);
                    _buffer = null;
                }
                else if (_written > 0)
                {
                    Array.Clear(_buffer, 0, _written);
                }
            }
            _written = 0;
        }

        private void EnsureCapacity(int sizeHint)
        {
            int needed = Math.Max(sizeHint, 1);
            if (_buffer is null)
            {
                _buffer = ArrayPool<byte>.Shared.Rent(Math.Max(4096, needed));
                return;
            }
            if (_buffer.Length - _written >= needed)
                return;

            int newSize = Math.Max(_buffer.Length * 2, _written + needed);
            byte[] next = ArrayPool<byte>.Shared.Rent(newSize);
            _buffer.AsSpan(0, _written).CopyTo(next);
            ArrayPool<byte>.Shared.Return(_buffer, clearArray: true);
            _buffer = next;
        }
    }

    private static void WriteHeaderAndBom(ClearingBufferWriter writer, AtnaSyslogHeader header, bool includeUtf8Bom = true)
    {
        header.Validate();
        Span<byte> hdr = writer.GetSpan(
            24 + header.TimestampUtc.Length + header.Hostname.Length + header.AppName.Length +
            header.ProcId.Length + header.MsgId.Length + header.StructuredData.Length + (includeUtf8Bom ? 3 : 0));

        int w = 0;
        hdr[w++] = (byte)'<';
        if (!Utf8Formatter.TryFormat(header.Priority, hdr[w..], out int written))
            throw new InvalidOperationException("Failed to format RFC 5424 PRI.");
        w += written;
        hdr[w++] = (byte)'>';
        hdr[w++] = (byte)'1';
        hdr[w++] = (byte)' ';
        w += Encoding.ASCII.GetBytes(header.TimestampUtc, hdr[w..]);
        hdr[w++] = (byte)' ';
        w += Encoding.ASCII.GetBytes(header.Hostname, hdr[w..]);
        hdr[w++] = (byte)' ';
        w += Encoding.ASCII.GetBytes(header.AppName, hdr[w..]);
        hdr[w++] = (byte)' ';
        w += Encoding.ASCII.GetBytes(header.ProcId, hdr[w..]);
        hdr[w++] = (byte)' ';
        w += Encoding.ASCII.GetBytes(header.MsgId, hdr[w..]);
        hdr[w++] = (byte)' ';
        w += Encoding.UTF8.GetBytes(header.StructuredData, hdr[w..]);
        hdr[w++] = (byte)' ';
        if (includeUtf8Bom)
        {
            Utf8Bom.CopyTo(hdr[w..]);
            w += 3;
        }
        writer.Advance(w);
    }

    private static void FlushFramed(IBufferWriter<byte> destination, ReadOnlySpan<byte> frameBytes, int maxFrameBytes)
    {
        if (maxFrameBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxFrameBytes), maxFrameBytes, "maxFrameBytes must be positive.");
        if (frameBytes.Length > maxFrameBytes)
            throw new InvalidDataException($"RFC 5424/6587 frame length ({frameBytes.Length.ToString(CultureInfo.InvariantCulture)}) exceeds maxFrameBytes ({maxFrameBytes.ToString(CultureInfo.InvariantCulture)}).");

        Span<byte> prefix = stackalloc byte[16];
        if (!Utf8Formatter.TryFormat(frameBytes.Length, prefix, out int digits))
            throw new InvalidOperationException("Failed to format RFC 6587 octet count.");
        prefix[digits++] = (byte)' ';

        Span<byte> destSpan = destination.GetSpan(digits + frameBytes.Length);
        prefix[..digits].CopyTo(destSpan);
        frameBytes.CopyTo(destSpan[digits..]);
        destination.Advance(digits + frameBytes.Length);
    }
}
