using System.Buffers;
using System.Buffers.Text;
using System.ComponentModel;
using System.Globalization;
using System.Net;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using CoreXml.Internal.Platform;
using CoreXml.Serialization;

namespace CoreXml.Internal;

/// <summary>
/// Stack-first, pool-backed growable UTF-8 buffer for the source-generated one-pass serializer (#416).
/// Supports <see cref="Length"/> truncation so empty elements rewrite <c>&gt;</c> to <c> /&gt;</c> in place.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public ref struct FastUtf8Buffer
{
    private Span<byte> _span;
    private byte[]? _rented;
    private int _pos;
    private int _highWaterMark;
    private readonly bool _zeroInitialBuffer;
    internal bool Declined;

    public FastUtf8Buffer(Span<byte> initialBuffer)
    {
        _span = initialBuffer;
        _rented = null;
        _pos = 0;
        _highWaterMark = 0;
        _zeroInitialBuffer = false;
        Declined = false;
    }

    /// <summary>
    /// Initializes a <see cref="FastUtf8Buffer"/> over <paramref name="initialBuffer"/>, optionally zeroing
    /// the caller-provided initial scratch buffer on <see cref="Grow"/> and <see cref="Dispose"/>.
    /// Pass <see langword="false"/> when wrapping caller-owned destination output buffers whose bytes must survive disposal.
    /// </summary>
    public FastUtf8Buffer(Span<byte> initialBuffer, bool zeroInitialBufferOnDispose)
    {
        _span = initialBuffer;
        _rented = null;
        _pos = 0;
        _highWaterMark = 0;
        _zeroInitialBuffer = zeroInitialBufferOnDispose;
        Declined = false;
    }

    public int Length
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        readonly get => _pos;
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set
        {
            _pos = value;
            if (value > _highWaterMark)
                _highWaterMark = value;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Write(ReadOnlySpan<byte> utf8)
    {
        if (utf8.Length > _span.Length - _pos) Grow(utf8.Length);
        utf8.CopyTo(_span[_pos..]);
        _pos += utf8.Length;
        if (_pos > _highWaterMark) _highWaterMark = _pos;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void WriteBytes(byte[] utf8)
    {
        int len = utf8.Length;
        if (len > _span.Length - _pos) Grow(len);
        utf8.AsSpan().CopyTo(_span[_pos..]);
        _pos += len;
        if (_pos > _highWaterMark) _highWaterMark = _pos;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteByte(byte value)
    {
        if (_pos >= _span.Length) Grow(1);
        _span[_pos++] = value;
        if (_pos > _highWaterMark) _highWaterMark = _pos;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Span<byte> GetSpan(int sizeHint)
    {
        if (sizeHint > _span.Length - _pos) Grow(sizeHint);
        _highWaterMark = _span.Length;
        return _span[_pos..];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Advance(int count)
    {
        _pos += count;
        if (_pos > _highWaterMark) _highWaterMark = _pos;
    }

    [OverloadResolutionPriority(1)]
    public void WriteBase64(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty) return;
        int maxLen = Base64.GetMaxEncodedToUtf8Length(bytes.Length);
        Span<byte> dst = GetSpan(maxLen);
        OperationStatus status = Base64.EncodeToUtf8(bytes, dst, out _, out int written);
        if (status != OperationStatus.Done)
            ThrowHelper.ThrowInvalidOperationException("Failed to Base64-encode bytes.");
        _pos += written;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public void WriteBase64(ReadOnlyMemory<byte> memory)
    {
        if (memory.IsEmpty) return;
        WriteBase64(memory.Span);
        if (MemoryMarshal.TryGetMemoryManager<byte, MemoryManager<byte>>(memory, out MemoryManager<byte>? manager))
            GC.KeepAlive(manager);
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public void WriteBase64(ArraySegment<byte> segment)
    {
        if (segment.Count == 0) return;
        WriteBase64(segment.AsSpan());
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    [OverloadResolutionPriority(1)]
    public void WriteHex(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty) return;
        int hexLen = checked(bytes.Length * 2);
        Span<byte> dst = GetSpan(hexLen);
        if (!Convert.TryToHexString(bytes, dst, out int written))
            ThrowHelper.ThrowInvalidOperationException("Failed to hex-encode bytes.");
        _pos += written;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public void WriteHex(ReadOnlyMemory<byte> memory)
    {
        if (memory.IsEmpty) return;
        WriteHex(memory.Span);
        if (MemoryMarshal.TryGetMemoryManager<byte, MemoryManager<byte>>(memory, out MemoryManager<byte>? manager))
            GC.KeepAlive(manager);
    }

    public void WriteNewLine(string newLine)
    {
        if (newLine.Length == 1 && newLine[0] == '\n') WriteByte((byte)'\n');
        else if (string.Equals(newLine, "\r\n", StringComparison.Ordinal)) Write("\r\n"u8);
        else
        {
            int byteCount = Encoding.UTF8.GetByteCount(newLine);
            Span<byte> dst = GetSpan(byteCount);
            _pos += Encoding.UTF8.GetBytes(newLine, dst);
        }
    }

    public void WriteNewLineAndIndent(string newLine, char indentChar, int count)
    {
        int nlBytes = (newLine.Length == 1 && newLine[0] == '\n') ? 1 : (string.Equals(newLine, "\r\n", StringComparison.Ordinal) ? 2 : Encoding.UTF8.GetByteCount(newLine));
        int total = nlBytes + count;
        Span<byte> dst = GetSpan(total);
        if (nlBytes == 1 && newLine[0] == '\n') dst[0] = (byte)'\n';
        else if (nlBytes == 2 && string.Equals(newLine, "\r\n", StringComparison.Ordinal)) { dst[0] = (byte)'\r'; dst[1] = (byte)'\n'; }
        else Encoding.UTF8.GetBytes(newLine, dst);
        dst.Slice(nlBytes, count).Fill((byte)indentChar);
        _pos += total;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteFormat(byte value)
    {
        if (!Utf8Formatter.TryFormat(value, _span[_pos..], out int written))
        {
            Grow(8);
            Utf8Formatter.TryFormat(value, _span[_pos..], out written);
        }
        _pos += written;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteFormat(sbyte value)
    {
        if (!Utf8Formatter.TryFormat(value, _span[_pos..], out int written))
        {
            Grow(8);
            Utf8Formatter.TryFormat(value, _span[_pos..], out written);
        }
        _pos += written;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteFormat(short value)
    {
        if (!Utf8Formatter.TryFormat(value, _span[_pos..], out int written))
        {
            Grow(16);
            Utf8Formatter.TryFormat(value, _span[_pos..], out written);
        }
        _pos += written;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteFormat(ushort value)
    {
        if (!Utf8Formatter.TryFormat(value, _span[_pos..], out int written))
        {
            Grow(16);
            Utf8Formatter.TryFormat(value, _span[_pos..], out written);
        }
        _pos += written;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteFormat(int value)
    {
        if (!Utf8Formatter.TryFormat(value, _span[_pos..], out int written))
        {
            Grow(16);
            Utf8Formatter.TryFormat(value, _span[_pos..], out written);
        }
        _pos += written;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteFormat(uint value)
    {
        if (!Utf8Formatter.TryFormat(value, _span[_pos..], out int written))
        {
            Grow(16);
            Utf8Formatter.TryFormat(value, _span[_pos..], out written);
        }
        _pos += written;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteFormat(long value)
    {
        if (!Utf8Formatter.TryFormat(value, _span[_pos..], out int written))
        {
            Grow(24);
            Utf8Formatter.TryFormat(value, _span[_pos..], out written);
        }
        _pos += written;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteFormat(ulong value)
    {
        if (!Utf8Formatter.TryFormat(value, _span[_pos..], out int written))
        {
            Grow(24);
            Utf8Formatter.TryFormat(value, _span[_pos..], out written);
        }
        _pos += written;
    }

    public void WriteFormat(float value)
    {
        if (float.IsNegativeInfinity(value)) { Write("-INF"u8); return; }
        if (float.IsPositiveInfinity(value)) { Write("INF"u8); return; }
        if (value == 0 && float.IsNegative(value)) { Write("-0"u8); return; }
        int written;
        while (!value.TryFormat(_span[_pos..], out written, "R", NumberFormatInfo.InvariantInfo))
            Grow(32);
        _pos += written;
    }

    public void WriteFormat(double value)
    {
        if (double.IsNegativeInfinity(value)) { Write("-INF"u8); return; }
        if (double.IsPositiveInfinity(value)) { Write("INF"u8); return; }
        if (value == 0 && double.IsNegative(value)) { Write("-0"u8); return; }
        int written;
        while (!value.TryFormat(_span[_pos..], out written, "R", NumberFormatInfo.InvariantInfo))
            Grow(64);
        _pos += written;
    }

    public void WriteFormat(decimal value)
    {
        int written;
        while (!value.TryFormat(_span[_pos..], out written, default, NumberFormatInfo.InvariantInfo))
            Grow(32);
        _pos += written;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteFormat(Guid value)
    {
        if (!Utf8Formatter.TryFormat(value, _span[_pos..], out int written))
        {
            Grow(36);
            Utf8Formatter.TryFormat(value, _span[_pos..], out written);
        }
        _pos += written;
    }

    public void WriteFormat(DateTime value)
    {
        Span<byte> dst = GetSpan(34);
        _pos += FormatDateTime(dst, value);
    }

    public void WriteFormat(DateTimeOffset value)
    {
        Span<byte> dst = GetSpan(34);
        _pos += FormatDateTimeOffset(dst, value);
    }

    public void WriteFormat(TimeSpan value)
    {
        Span<byte> dst = GetSpan(32);
        _pos += FormatTimeSpan(dst, value);
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteFormat(char value) => WriteFormat((ushort)value);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public void WriteFormat(Half value)
    {
        if (Half.IsNegativeInfinity(value)) { Write("-INF"u8); return; }
        if (Half.IsPositiveInfinity(value)) { Write("INF"u8); return; }
        if (Half.IsNaN(value)) { Write("NaN"u8); return; }
        if (value == Half.Zero && Half.IsNegative(value)) { Write("-0"u8); return; }
        int written;
        while (!value.TryFormat(_span[_pos..], out written, "G", NumberFormatInfo.InvariantInfo))
            Grow(16);
        _pos += written;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public void WriteFormat(Int128 value)
    {
        int written;
        while (!value.TryFormat(_span[_pos..], out written, default, CultureInfo.InvariantCulture))
            Grow(48);
        _pos += written;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public void WriteFormat(UInt128 value)
    {
        int written;
        while (!value.TryFormat(_span[_pos..], out written, default, CultureInfo.InvariantCulture))
            Grow(48);
        _pos += written;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public void WriteFormat(DateOnly value)
    {
        Span<byte> dst = GetSpan(10);
        int year = value.Year;
        int month = value.Month;
        int day = value.Day;
        dst[0] = (byte)('0' + year / 1000);
        dst[1] = (byte)('0' + (year / 100) % 10);
        dst[2] = (byte)('0' + (year / 10) % 10);
        dst[3] = (byte)('0' + year % 10);
        dst[4] = (byte)'-';
        dst[5] = (byte)('0' + month / 10);
        dst[6] = (byte)('0' + month % 10);
        dst[7] = (byte)'-';
        dst[8] = (byte)('0' + day / 10);
        dst[9] = (byte)('0' + day % 10);
        _pos += 10;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public void WriteFormat(TimeOnly value)
    {
        Span<byte> dst = GetSpan(16);
        _pos += FormatTimeOnly(dst, value);
    }

    internal static int FormatTimeOnly(Span<byte> dst, TimeOnly value)
    {
        long ticks = value.Ticks;
        int totalSec = (int)(ticks / TimeSpan.TicksPerSecond);
        int fraction = (int)(ticks % TimeSpan.TicksPerSecond);
        int hour = totalSec / 3600;
        int rem = totalSec - hour * 3600;
        int minute = rem / 60;
        int second = rem - minute * 60;
        dst[0] = (byte)('0' + hour / 10);
        dst[1] = (byte)('0' + hour % 10);
        dst[2] = (byte)':';
        dst[3] = (byte)('0' + minute / 10);
        dst[4] = (byte)('0' + minute % 10);
        dst[5] = (byte)':';
        dst[6] = (byte)('0' + second / 10);
        dst[7] = (byte)('0' + second % 10);
        dst[8] = (byte)'.';
        int f = fraction;
        dst[15] = (byte)('0' + f % 10); f /= 10;
        dst[14] = (byte)('0' + f % 10); f /= 10;
        dst[13] = (byte)('0' + f % 10); f /= 10;
        dst[12] = (byte)('0' + f % 10); f /= 10;
        dst[11] = (byte)('0' + f % 10); f /= 10;
        dst[10] = (byte)('0' + f % 10); f /= 10;
        dst[9] = (byte)('0' + f);
        return 16;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public void WriteFormat(Version value)
    {
        ArgumentNullException.ThrowIfNull(value);
        int written;
        while (!value.TryFormat(_span[_pos..], out written))
            Grow(48);
        _pos += written;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public void WriteFormat(BigInteger value)
    {
        Span<byte> dst = GetSpan(64);
        if (ScalarExtended.TryFormatBigIntegerAsciiUtf8(value, dst, out int written))
        {
            _pos += written;
            return;
        }
        string formatted = ScalarExtended.FormatBigInteger(value);
        Span<byte> fullDst = GetSpan(formatted.Length);
        Ascii.FromUtf16(formatted, fullDst, out int asciiWritten);
        _pos += asciiWritten;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteFormat(Rune value) => WriteFormat(value, isAttribute: false);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public void WriteFormat(Rune value, bool isAttribute)
    {
        int scalar = value.Value;
        if (!Utf8XmlPrimitives.IsXmlChar(scalar))
            ThrowHelper.ThrowXmlProcessingException("The Rune value is not a valid XML 1.0 character.");

        switch (scalar)
        {
            case '&': Write("&amp;"u8); return;
            case '<': Write("&lt;"u8); return;
            case '>': Write("&gt;"u8); return;
            case '\r': Write("&#xD;"u8); return;
            case '"' when isAttribute: Write("&quot;"u8); return;
            case '\n' when isAttribute: Write("&#xA;"u8); return;
            case '\t' when isAttribute: Write("&#x9;"u8); return;
        }

        if (scalar < 0x80)
        {
            WriteByte((byte)scalar);
            return;
        }

        Span<byte> dst = GetSpan(4);
        _pos += value.EncodeToUtf8(dst);
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public void WriteFormat(IPAddress value)
    {
        ArgumentNullException.ThrowIfNull(value);
        int hint = ScalarExtended.MaxIPAddressLength;
        int written;
        while (!ScalarExtended.TryFormatIPAddressAsciiUtf8(value, _span[_pos..], out written))
        {
            Grow(hint);
            hint = Math.Min(hint * 2, 1024);
        }
        _pos += written;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public void WriteFormat(IPNetwork value)
    {
        int hint = ScalarExtended.MaxIPNetworkLength;
        int written;
        while (!ScalarExtended.TryFormatIPNetworkAsciiUtf8(value, _span[_pos..], out written))
        {
            Grow(hint);
            hint = Math.Min(hint * 2, 1024);
        }
        _pos += written;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public void WriteFormat(IPEndPoint value)
    {
        ArgumentNullException.ThrowIfNull(value);
        int hint = ScalarExtended.MaxIPEndPointLength;
        int written;
        while (!ScalarExtended.TryFormatIPEndPointAsciiUtf8(value, _span[_pos..], out written))
        {
            Grow(hint);
            hint = Math.Min(hint * 2, 1024);
        }
        _pos += written;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteFormat(TimeZoneInfo value) => WriteFormat(value, isAttribute: false);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public void WriteFormat(TimeZoneInfo value, bool isAttribute)
    {
        ArgumentNullException.ThrowIfNull(value);
        string id = ScalarExtended.FormatTimeZoneInfo(value);
        if (id.Length == 0) return;
        if (isAttribute) FastXmlEscape.WriteValidatedAttribute(ref this, id);
        else FastXmlEscape.WriteValidatedText(ref this, id);
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteFormat(CultureInfo value) => WriteFormat(value, isAttribute: false);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public void WriteFormat(CultureInfo value, bool isAttribute)
    {
        ArgumentNullException.ThrowIfNull(value);
        string name = ScalarExtended.FormatCultureInfo(value);
        if (name.Length == 0) return;
        if (isAttribute) FastXmlEscape.WriteValidatedAttribute(ref this, name);
        else FastXmlEscape.WriteValidatedText(ref this, name);
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public void WriteFormat(Complex value)
    {
        int hint = ScalarExtended.MaxComplexLength;
        int written;
        while (!ScalarExtended.TryFormatComplexAsciiUtf8(value, _span[_pos..], out written))
        {
            Grow(hint);
            hint = Math.Min(hint * 2, 1024);
        }
        _pos += written;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public void WriteQualifiedNameElement(
        ReadOnlySpan<byte> openPrefix,
        ReadOnlySpan<byte> nsDecl,
        ReadOnlySpan<byte> closeTag,
        ReadOnlySpan<byte> emptyTag,
        XmlQualifiedName value,
        string activeDefaultNamespace,
        XmlSerializerNamespaces? activeNamespaces = null,
        Xml10Edition edition = Xml10Edition.Fifth)
    {
        ArgumentNullException.ThrowIfNull(value);
        WriteQualifiedNameElementCore(
            openPrefix, nsDecl, closeTag, emptyTag,
            value.Name, value.Namespace, value.IsEmpty,
            activeDefaultNamespace ?? string.Empty, activeNamespaces, edition);
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public void WriteExpandedNameElement(
        ReadOnlySpan<byte> openPrefix,
        ReadOnlySpan<byte> nsDecl,
        ReadOnlySpan<byte> closeTag,
        ReadOnlySpan<byte> emptyTag,
        XmlExpandedName value,
        string activeDefaultNamespace,
        XmlSerializerNamespaces? activeNamespaces = null,
        Xml10Edition edition = Xml10Edition.Fifth)
    {
        ArgumentNullException.ThrowIfNull(value);
        WriteQualifiedNameElementCore(
            openPrefix, nsDecl, closeTag, emptyTag,
            value.Name, value.Namespace, value.IsEmpty,
            activeDefaultNamespace ?? string.Empty, activeNamespaces, edition);
    }

    internal static void ValidateQualifiedNameForWrite(string localName, string ns, Xml10Edition edition)
    {
        if (localName.Length == 0)
            ThrowHelper.ThrowArgumentException("A qualified name with a non-empty namespace must have a non-empty local name.", nameof(localName));
        if (!XmlName.IsValidNCName(localName, edition))
            ThrowHelper.ThrowArgumentException("Value is not a valid XML NCName.", nameof(localName));
        if (string.Equals(ns, ReflectionFastCommon.XmlnsNamespace, StringComparison.Ordinal))
            ThrowHelper.ThrowArgumentException("The reserved xmlns namespace URI cannot qualify an XML qualified name.", nameof(ns));
        if (ns.Length != 0)
            XmlSerializerNamespaces.ValidateXmlCharacters(ns, nameof(ns));
    }

    internal void WriteUtf8Name(string name)
    {
        if (name.Length == 0) return;
        if (Ascii.IsValid(name))
        {
            Span<byte> asciiDst = GetSpan(name.Length);
            Ascii.FromUtf16(name, asciiDst, out int written);
            _pos += written;
            return;
        }
        int byteCount = Encoding.UTF8.GetByteCount(name);
        Span<byte> dst = GetSpan(byteCount);
        _pos += Encoding.UTF8.GetBytes(name, dst);
    }

    private void WriteQualifiedNameElementCore(
        ReadOnlySpan<byte> openPrefix,
        ReadOnlySpan<byte> nsDecl,
        ReadOnlySpan<byte> closeTag,
        ReadOnlySpan<byte> emptyTag,
        string localName,
        string ns,
        bool isEmpty,
        string activeDefaultNamespace,
        XmlSerializerNamespaces? activeNamespaces,
        Xml10Edition edition)
    {
        if (isEmpty)
        {
            Write(emptyTag);
            return;
        }

        ValidateQualifiedNameForWrite(localName, ns, edition);

        string? prefix;
        string? syntheticPrefix = null;
        if (ns.Length == 0)
        {
            prefix = string.Empty;
        }
        else if (string.Equals(ns, ReflectionFastCommon.XmlNamespace, StringComparison.Ordinal))
        {
            prefix = "xml";
        }
        else
        {
            prefix = ResolvePrefixFromNamespaces(ns, activeDefaultNamespace, activeNamespaces);
            if (prefix is null)
            {
                int synIdx = 0;
                while (true)
                {
                    synIdx = checked(synIdx + 1);
                    string candidate = "q" + synIdx.ToString(CultureInfo.InvariantCulture);
                    if (activeNamespaces is not null && activeNamespaces.TryGetNamespace(candidate, out _))
                        continue;
                    prefix = candidate;
                    syntheticPrefix = candidate;
                    break;
                }
            }
        }

        Write(openPrefix);
        if (syntheticPrefix is not null)
        {
            Write(" xmlns:"u8);
            WriteUtf8Name(syntheticPrefix);
            Write("=\""u8);
            FastXmlEscape.WriteAttribute(ref this, ns);
            WriteByte((byte)'"');
        }
        if (!nsDecl.IsEmpty)
            Write(nsDecl);
        WriteByte((byte)'>');
        if (prefix.Length != 0)
        {
            WriteUtf8Name(prefix);
            WriteByte((byte)':');
        }
        WriteUtf8Name(localName);
        Write(closeTag);
    }

    private static string? ResolvePrefixFromNamespaces(
        string ns,
        string activeDefaultNamespace,
        XmlSerializerNamespaces? activeNamespaces)
    {
        if (activeNamespaces is { Count: > 0 })
        {
            ReadOnlySpan<KeyValuePair<string, string>> entries = activeNamespaces.AsSpan();
            string? declaredDefault = null;
            for (int i = entries.Length - 1; i >= 0; i--)
            {
                if (entries[i].Key.Length == 0)
                {
                    declaredDefault = entries[i].Value;
                    break;
                }
            }
            bool defaultChanged = declaredDefault is not null
                ? !string.Equals(activeDefaultNamespace, declaredDefault, StringComparison.Ordinal)
                : activeDefaultNamespace.Length != 0;
            if (defaultChanged && activeDefaultNamespace.Length != 0 &&
                string.Equals(ns, activeDefaultNamespace, StringComparison.Ordinal))
            {
                return string.Empty;
            }
            bool sawEmpty = defaultChanged;
            for (int i = entries.Length - 1; i >= 0; i--)
            {
                string pfx = entries[i].Key;
                bool visible = pfx.Length != 0 || !sawEmpty;
                if (pfx.Length == 0) sawEmpty = true;
                if (string.Equals(entries[i].Value, ns, StringComparison.Ordinal))
                    return visible ? pfx : null;
            }
            return null;
        }
        return activeDefaultNamespace.Length != 0 && string.Equals(ns, activeDefaultNamespace, StringComparison.Ordinal)
            ? string.Empty
            : null;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public void WriteExtendedNumeric<T>(T value) where T : struct
    {
        if (!NumericCompat.TryWriteUtf8(ref this, value))
            ThrowHelper.ThrowNotSupportedException($"'{typeof(T)}' is not a supported extended numeric XML scalar.");
    }

    internal static int FormatDateTime(Span<byte> dst, DateTime value)
    {
        int p = WriteCalendarTimestamp(dst, value);
        switch (value.Kind)
        {
            case DateTimeKind.Utc:
                dst[p++] = (byte)'Z';
                break;
            case DateTimeKind.Local:
                p += WriteOffset(dst[p..], TimeZoneInfo.Local.GetUtcOffset(value));
                break;
        }
        return p;
    }

    internal static int FormatDateTimeOffset(Span<byte> dst, DateTimeOffset value)
    {
        int p = WriteCalendarTimestamp(dst, value.DateTime);
        TimeSpan offset = value.Offset;
        if (offset == TimeSpan.Zero)
            dst[p++] = (byte)'Z';
        else
            p += WriteOffset(dst[p..], offset);
        return p;
    }

    internal static int FormatTimeSpan(Span<byte> dst, TimeSpan value)
    {
        int p = 0;
        long ticks = value.Ticks;
        ulong magnitude = ticks < 0 ? (ulong)(-(ticks + 1)) + 1 : (ulong)ticks;
        if (ticks < 0) dst[p++] = (byte)'-';
        dst[p++] = (byte)'P';
        ulong days = magnitude / TimeSpan.TicksPerDay;
        ulong remainder = magnitude % TimeSpan.TicksPerDay;
        if (days != 0)
        {
            Utf8Formatter.TryFormat(days, dst[p..], out int w);
            p += w;
            dst[p++] = (byte)'D';
        }
        if (remainder != 0 || magnitude == 0)
        {
            dst[p++] = (byte)'T';
            ulong hours = remainder / TimeSpan.TicksPerHour;
            remainder %= TimeSpan.TicksPerHour;
            ulong minutes = remainder / TimeSpan.TicksPerMinute;
            remainder %= TimeSpan.TicksPerMinute;
            ulong seconds = remainder / TimeSpan.TicksPerSecond;
            int fraction = (int)(remainder % TimeSpan.TicksPerSecond);
            if (hours != 0)
            {
                Utf8Formatter.TryFormat(hours, dst[p..], out int w);
                p += w;
                dst[p++] = (byte)'H';
            }
            if (minutes != 0)
            {
                Utf8Formatter.TryFormat(minutes, dst[p..], out int w);
                p += w;
                dst[p++] = (byte)'M';
            }
            if (seconds != 0 || fraction != 0 || magnitude == 0)
            {
                Utf8Formatter.TryFormat(seconds, dst[p..], out int w);
                p += w;
                if (fraction != 0)
                    p += WriteTrimmedFraction(dst[p..], fraction);
                dst[p++] = (byte)'S';
            }
        }
        return p;
    }

    private static int WriteCalendarTimestamp(Span<byte> dst, DateTime value)
    {
        int year = value.Year;
        int month = value.Month;
        int day = value.Day;
        long tod = value.Ticks % TimeSpan.TicksPerDay;
        int totalSec = (int)(tod / TimeSpan.TicksPerSecond);
        int fraction = (int)(tod % TimeSpan.TicksPerSecond);
        int hour = totalSec / 3600;
        int rem = totalSec - hour * 3600;
        int minute = rem / 60;
        int second = rem - minute * 60;

        dst[0] = (byte)('0' + year / 1000);
        dst[1] = (byte)('0' + (year / 100) % 10);
        dst[2] = (byte)('0' + (year / 10) % 10);
        dst[3] = (byte)('0' + year % 10);
        dst[4] = (byte)'-';
        dst[5] = (byte)('0' + month / 10);
        dst[6] = (byte)('0' + month % 10);
        dst[7] = (byte)'-';
        dst[8] = (byte)('0' + day / 10);
        dst[9] = (byte)('0' + day % 10);
        dst[10] = (byte)'T';
        dst[11] = (byte)('0' + hour / 10);
        dst[12] = (byte)('0' + hour % 10);
        dst[13] = (byte)':';
        dst[14] = (byte)('0' + minute / 10);
        dst[15] = (byte)('0' + minute % 10);
        dst[16] = (byte)':';
        dst[17] = (byte)('0' + second / 10);
        dst[18] = (byte)('0' + second % 10);
        if (fraction == 0) return 19;
        return 19 + WriteTrimmedFraction(dst[19..], fraction);
    }

    private static int WriteTrimmedFraction(Span<byte> dst, int fraction)
    {
        dst[0] = (byte)'.';
        int f = fraction;
        dst[7] = (byte)('0' + f % 10); f /= 10;
        dst[6] = (byte)('0' + f % 10); f /= 10;
        dst[5] = (byte)('0' + f % 10); f /= 10;
        dst[4] = (byte)('0' + f % 10); f /= 10;
        dst[3] = (byte)('0' + f % 10); f /= 10;
        dst[2] = (byte)('0' + f % 10); f /= 10;
        dst[1] = (byte)('0' + f);
        int len = 8;
        while (dst[len - 1] == (byte)'0') len--;
        return len;
    }

    private static int WriteOffset(Span<byte> dst, TimeSpan offset)
    {
        dst[0] = offset < TimeSpan.Zero ? (byte)'-' : (byte)'+';
        offset = offset.Duration();
        int h = offset.Hours;
        int m = offset.Minutes;
        dst[1] = (byte)('0' + h / 10);
        dst[2] = (byte)('0' + h % 10);
        dst[3] = (byte)':';
        dst[4] = (byte)('0' + m / 10);
        dst[5] = (byte)('0' + m % 10);
        return 6;
    }

    internal readonly bool HasGrown
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _rented is not null;
    }

    public readonly ReadOnlySpan<byte> WrittenSpan
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _span[.._pos];
    }

    public readonly void CopyTo(IBufferWriter<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ReadOnlySpan<byte> remaining = _span[.._pos];
        while (!remaining.IsEmpty)
        {
            Span<byte> dst = destination.GetSpan(remaining.Length);
            if (dst.IsEmpty)
                ThrowHelper.ThrowInvalidOperationException("The destination buffer writer returned an empty span.");
            int toCopy = Math.Min(remaining.Length, dst.Length);
            remaining[..toCopy].CopyTo(dst);
            destination.Advance(toCopy);
            remaining = remaining[toCopy..];
        }
    }

    public readonly string ToUtf16String() =>
        _pos == 0 ? string.Empty : Encoding.UTF8.GetString(_span[.._pos]);

    public readonly byte[] ToArray() => _span[.._pos].ToArray();

    private const int LargePoolThreshold = 1024 * 1024;
    private static readonly ArrayPool<byte> s_largePool = ArrayPool<byte>.Create(maxArrayLength: 16 * 1024 * 1024, maxArraysPerBucket: 4);

    public void Dispose()
    {
        byte[]? rented = _rented;
        _rented = null;
        Span<byte> span = _span;
        int pos = _pos;
        int highWaterMark = _highWaterMark;
        _span = default;
        _pos = 0;
        _highWaterMark = 0;

        if (rented is not null)
        {
            ZeroingArrayPool.Return(rented, rented.Length > LargePoolThreshold ? s_largePool : ArrayPool<byte>.Shared);
        }
        else if (_zeroInitialBuffer && !span.IsEmpty)
        {
            int clearLen = Math.Min(Math.Max(pos, highWaterMark), span.Length);
            if (clearLen > 0)
                CryptographicOperations.ZeroMemory(span[..clearLen]);
        }
    }

    /// <summary>
    /// Zeroes any uncommitted bytes written to the initial buffer (even when <c>zeroInitialBufferOnDispose</c>
    /// was <see langword="false"/> for destination-wrapping callers) and returns any rented pool buffer.
    /// </summary>
    public void AbortAndDispose()
    {
        byte[]? rented = _rented;
        _rented = null;
        Span<byte> span = _span;
        int pos = _pos;
        int highWaterMark = _highWaterMark;
        _span = default;
        _pos = 0;
        _highWaterMark = 0;

        if (rented is not null)
        {
            ZeroingArrayPool.Return(rented, rented.Length > LargePoolThreshold ? s_largePool : ArrayPool<byte>.Shared);
        }
        else if (!span.IsEmpty)
        {
            int clearLen = Math.Min(Math.Max(pos, highWaterMark), span.Length);
            if (clearLen > 0)
                CryptographicOperations.ZeroMemory(span[..clearLen]);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Grow(int additional)
    {
        int required = checked(_pos + additional);
        int next = _span.Length == 0 ? 512 : _span.Length * 2;
        if (next < required) next = required;
        byte[] nextArr = (next > LargePoolThreshold ? s_largePool : ArrayPool<byte>.Shared).Rent(next);
        _span[.._pos].CopyTo(nextArr);
        byte[]? oldRented = _rented;
        Span<byte> oldSpan = _span;
        int oldHwm = _highWaterMark;
        _rented = nextArr;
        _span = nextArr;
        _highWaterMark = _pos;
        if (oldRented is not null)
            ZeroingArrayPool.Return(oldRented, oldRented.Length > LargePoolThreshold ? s_largePool : ArrayPool<byte>.Shared);
        else if (!oldSpan.IsEmpty)
        {
            // Always scrub uncommitted prefix bytes in the initial destination/stack span before abandoning it.
            int clearLen = Math.Min(Math.Max(_pos, oldHwm), oldSpan.Length);
            if (clearLen > 0)
                CryptographicOperations.ZeroMemory(oldSpan[..clearLen]);
        }
    }
}
