using System.Buffers;
using System.Buffers.Text;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using CoreXml.Internal.Platform;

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

    public FastUtf8Buffer(Span<byte> initialBuffer)
    {
        _span = initialBuffer;
        _rented = null;
        _pos = 0;
    }

    public int Length
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        readonly get => _pos;
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set => _pos = value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Write(ReadOnlySpan<byte> utf8)
    {
        if (utf8.Length > _span.Length - _pos) Grow(utf8.Length);
        utf8.CopyTo(_span.Slice(_pos));
        _pos += utf8.Length;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void WriteBytes(byte[] utf8)
    {
        int len = utf8.Length;
        if (len > _span.Length - _pos) Grow(len);
        utf8.AsSpan().CopyTo(_span.Slice(_pos));
        _pos += len;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteByte(byte value)
    {
        if (_pos >= _span.Length) Grow(1);
        _span[_pos++] = value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Span<byte> GetSpan(int sizeHint)
    {
        if (sizeHint > _span.Length - _pos) Grow(sizeHint);
        return _span.Slice(_pos);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Advance(int count) => _pos += count;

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
        if (!Utf8Formatter.TryFormat(value, _span.Slice(_pos), out int written))
        {
            Grow(8);
            Utf8Formatter.TryFormat(value, _span.Slice(_pos), out written);
        }
        _pos += written;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteFormat(sbyte value)
    {
        if (!Utf8Formatter.TryFormat(value, _span.Slice(_pos), out int written))
        {
            Grow(8);
            Utf8Formatter.TryFormat(value, _span.Slice(_pos), out written);
        }
        _pos += written;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteFormat(short value)
    {
        if (!Utf8Formatter.TryFormat(value, _span.Slice(_pos), out int written))
        {
            Grow(16);
            Utf8Formatter.TryFormat(value, _span.Slice(_pos), out written);
        }
        _pos += written;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteFormat(ushort value)
    {
        if (!Utf8Formatter.TryFormat(value, _span.Slice(_pos), out int written))
        {
            Grow(16);
            Utf8Formatter.TryFormat(value, _span.Slice(_pos), out written);
        }
        _pos += written;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteFormat(int value)
    {
        if (!Utf8Formatter.TryFormat(value, _span.Slice(_pos), out int written))
        {
            Grow(16);
            Utf8Formatter.TryFormat(value, _span.Slice(_pos), out written);
        }
        _pos += written;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteFormat(uint value)
    {
        if (!Utf8Formatter.TryFormat(value, _span.Slice(_pos), out int written))
        {
            Grow(16);
            Utf8Formatter.TryFormat(value, _span.Slice(_pos), out written);
        }
        _pos += written;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteFormat(long value)
    {
        if (!Utf8Formatter.TryFormat(value, _span.Slice(_pos), out int written))
        {
            Grow(24);
            Utf8Formatter.TryFormat(value, _span.Slice(_pos), out written);
        }
        _pos += written;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteFormat(ulong value)
    {
        if (!Utf8Formatter.TryFormat(value, _span.Slice(_pos), out int written))
        {
            Grow(24);
            Utf8Formatter.TryFormat(value, _span.Slice(_pos), out written);
        }
        _pos += written;
    }

    public void WriteFormat(float value)
    {
        if (float.IsNegativeInfinity(value)) { Write("-INF"u8); return; }
        if (float.IsPositiveInfinity(value)) { Write("INF"u8); return; }
        if (value == 0 && float.IsNegative(value)) { Write("-0"u8); return; }
        int written;
        while (!value.TryFormat(_span.Slice(_pos), out written, "R", NumberFormatInfo.InvariantInfo))
            Grow(32);
        _pos += written;
    }

    public void WriteFormat(double value)
    {
        if (double.IsNegativeInfinity(value)) { Write("-INF"u8); return; }
        if (double.IsPositiveInfinity(value)) { Write("INF"u8); return; }
        if (value == 0 && double.IsNegative(value)) { Write("-0"u8); return; }
        int written;
        while (!value.TryFormat(_span.Slice(_pos), out written, "R", NumberFormatInfo.InvariantInfo))
            Grow(64);
        _pos += written;
    }

    public void WriteFormat(decimal value)
    {
        int written;
        while (!value.TryFormat(_span.Slice(_pos), out written, default, NumberFormatInfo.InvariantInfo))
            Grow(32);
        _pos += written;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteFormat(Guid value)
    {
        if (!Utf8Formatter.TryFormat(value, _span.Slice(_pos), out int written))
        {
            Grow(36);
            Utf8Formatter.TryFormat(value, _span.Slice(_pos), out written);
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
        while (!value.TryFormat(_span.Slice(_pos), out written, "G", NumberFormatInfo.InvariantInfo))
            Grow(16);
        _pos += written;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public void WriteFormat(Int128 value)
    {
        int written;
        while (!value.TryFormat(_span.Slice(_pos), out written, default, CultureInfo.InvariantCulture))
            Grow(48);
        _pos += written;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public void WriteFormat(UInt128 value)
    {
        int written;
        while (!value.TryFormat(_span.Slice(_pos), out written, default, CultureInfo.InvariantCulture))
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
        while (!value.TryFormat(_span.Slice(_pos), out written))
            Grow(48);
        _pos += written;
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
                p += WriteOffset(dst.Slice(p), TimeZoneInfo.Local.GetUtcOffset(value));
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
            p += WriteOffset(dst.Slice(p), offset);
        return p;
    }

    internal static int FormatTimeSpan(Span<byte> dst, TimeSpan value)
    {
        int p = 0;
        long ticks = value.Ticks;
        ulong magnitude = ticks < 0 ? (ulong)(-(ticks + 1)) + 1 : (ulong)ticks;
        if (ticks < 0) dst[p++] = (byte)'-';
        dst[p++] = (byte)'P';
        ulong days = magnitude / (ulong)TimeSpan.TicksPerDay;
        ulong remainder = magnitude % (ulong)TimeSpan.TicksPerDay;
        if (days != 0)
        {
            Utf8Formatter.TryFormat(days, dst.Slice(p), out int w);
            p += w;
            dst[p++] = (byte)'D';
        }
        if (remainder != 0 || magnitude == 0)
        {
            dst[p++] = (byte)'T';
            ulong hours = remainder / (ulong)TimeSpan.TicksPerHour;
            remainder %= (ulong)TimeSpan.TicksPerHour;
            ulong minutes = remainder / (ulong)TimeSpan.TicksPerMinute;
            remainder %= (ulong)TimeSpan.TicksPerMinute;
            ulong seconds = remainder / (ulong)TimeSpan.TicksPerSecond;
            int fraction = (int)(remainder % (ulong)TimeSpan.TicksPerSecond);
            if (hours != 0)
            {
                Utf8Formatter.TryFormat(hours, dst.Slice(p), out int w);
                p += w;
                dst[p++] = (byte)'H';
            }
            if (minutes != 0)
            {
                Utf8Formatter.TryFormat(minutes, dst.Slice(p), out int w);
                p += w;
                dst[p++] = (byte)'M';
            }
            if (seconds != 0 || fraction != 0 || magnitude == 0)
            {
                Utf8Formatter.TryFormat(seconds, dst.Slice(p), out int w);
                p += w;
                if (fraction != 0)
                    p += WriteTrimmedFraction(dst.Slice(p), fraction);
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
        return 19 + WriteTrimmedFraction(dst.Slice(19), fraction);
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
        get => _span.Slice(0, _pos);
    }

    public readonly void CopyTo(IBufferWriter<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ReadOnlySpan<byte> remaining = _span.Slice(0, _pos);
        while (!remaining.IsEmpty)
        {
            Span<byte> dst = destination.GetSpan(remaining.Length);
            if (dst.IsEmpty)
                ThrowHelper.ThrowInvalidOperationException("The destination buffer writer returned an empty span.");
            int toCopy = Math.Min(remaining.Length, dst.Length);
            remaining.Slice(0, toCopy).CopyTo(dst);
            destination.Advance(toCopy);
            remaining = remaining.Slice(toCopy);
        }
    }

    public readonly string ToUtf16String() =>
        _pos == 0 ? string.Empty : Encoding.UTF8.GetString(_span.Slice(0, _pos));

    public readonly byte[] ToArray() => _span.Slice(0, _pos).ToArray();

    private const int LargePoolThreshold = 1024 * 1024;
    private static readonly ArrayPool<byte> s_largePool = ArrayPool<byte>.Create(maxArrayLength: 16 * 1024 * 1024, maxArraysPerBucket: 4);

    public void Dispose()
    {
        if (_rented is not null)
        {
            (_rented.Length > LargePoolThreshold ? s_largePool : ArrayPool<byte>.Shared).Return(_rented, clearArray: true);
            _rented = null;
        }
        _span = default;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Grow(int additional)
    {
        int required = checked(_pos + additional);
        int next = _span.Length == 0 ? 512 : _span.Length * 2;
        if (next < required) next = required;
        byte[] nextArr = (next > LargePoolThreshold ? s_largePool : ArrayPool<byte>.Shared).Rent(next);
        _span.Slice(0, _pos).CopyTo(nextArr);
        if (_rented is not null)
            (_rented.Length > LargePoolThreshold ? s_largePool : ArrayPool<byte>.Shared).Return(_rented, clearArray: true);
        _rented = nextArr;
        _span = nextArr;
    }
}
