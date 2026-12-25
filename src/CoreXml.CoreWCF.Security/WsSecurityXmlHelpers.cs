using System.Buffers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using CoreXml.Cryptography;
using CoreXml.Dom;
using CoreXml.Internal;
using StxXmlDocument = CoreXml.Dom.XmlDocument;

namespace CoreXml.CoreWCF.Security;

/// <summary>
/// Shared internal XML security parsing, timestamp validation, and native UTF-8 DOM serialization helpers
/// used across WS-Security, SOAP attachments, WS-Trust, and XUA SAML validation.
/// </summary>
internal static class WsSecurityXmlHelpers
{
    private static readonly SearchValues<char> s_mimeControlChars = SearchValues.Create(
        "\x00\x01\x02\x03\x04\x05\x06\x07\x08\x09\x0A\x0B\x0C\x0D\x0E\x0F\x10\x11\x12\x13\x14\x15\x16\x17\x18\x19\x1A\x1B\x1C\x1D\x1E\x1F\x7F");
    private static readonly SearchValues<char> s_mimeControlOrQuoteChars = SearchValues.Create(
        "\x00\x01\x02\x03\x04\x05\x06\x07\x08\x09\x0A\x0B\x0C\x0D\x0E\x0F\x10\x11\x12\x13\x14\x15\x16\x17\x18\x19\x1A\x1B\x1C\x1D\x1E\x1F\"\x7F");

    private static ReadOnlySpan<byte> WsuNamespaceUtf8 => "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd"u8;

    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct ByteEdit(int Start, int End, int ArenaOffset, int ArenaLength);

    internal static bool IsAllXmlWhitespace(ReadOnlySpan<byte> span) =>
        XmlWhitespace.IsAllXmlWhitespace(span);

    internal static bool IsPrintableAscii(string value) =>
        !value.AsSpan().ContainsAnyExceptInRange('\x20', '\x7E');

    internal static bool ContainsMimeControl(string value) =>
        value.AsSpan().ContainsAny(s_mimeControlChars);

    internal static bool ContainsMimeControlOrQuote(string value) =>
        value.AsSpan().ContainsAny(s_mimeControlOrQuoteChars);

    internal static DateTimeOffset AddSkewClamped(DateTimeOffset valueUtc, TimeSpan skew)
    {
        if (skew >= TimeSpan.Zero)
            return DateTimeOffset.MaxValue - valueUtc <= skew ? DateTimeOffset.MaxValue : valueUtc + skew;
        if (skew == TimeSpan.MinValue)
            return DateTimeOffset.MinValue;
        TimeSpan absSkew = -skew;
        return valueUtc - DateTimeOffset.MinValue <= absSkew ? DateTimeOffset.MinValue : valueUtc + skew;
    }

    internal static byte[] ApplyByteEdits(
        ReadOnlySpan<byte> source,
        Span<ByteEdit> edits,
        ReadOnlySpan<byte> arena)
    {
        if (edits.IsEmpty)
            return source.ToArray();

        edits.Sort(static (a, b) => a.Start.CompareTo(b.Start));
        int totalLen = source.Length;
        for (int i = 0; i < edits.Length; i++)
            totalLen += edits[i].ArenaLength - (edits[i].End - edits[i].Start);

        byte[] output = new byte[totalLen];
        int srcPos = 0;
        int dstPos = 0;
        for (int i = 0; i < edits.Length; i++)
        {
            ByteEdit e = edits[i];
            int chunk = e.Start - srcPos;
            if (chunk > 0)
            {
                source.Slice(srcPos, chunk).CopyTo(output.AsSpan(dstPos));
                dstPos += chunk;
            }
            if (e.ArenaLength > 0)
            {
                arena.Slice(e.ArenaOffset, e.ArenaLength).CopyTo(output.AsSpan(dstPos));
                dstPos += e.ArenaLength;
            }
            srcPos = e.End;
        }
        int tail = source.Length - srcPos;
        if (tail > 0)
            source.Slice(srcPos, tail).CopyTo(output.AsSpan(dstPos));
        return output;
    }

    internal static byte[] RemoveByteRange(ReadOnlySpan<byte> source, int start, int end)
    {
        byte[] result = new byte[source.Length - (end - start)];
        source[..start].CopyTo(result);
        source[end..].CopyTo(result.AsSpan(start));
        return result;
    }

    internal static byte[] InsertBytesAt(ReadOnlySpan<byte> source, int offset, ReadOnlySpan<byte> insertion)
    {
        byte[] result = new byte[source.Length + insertion.Length];
        source[..offset].CopyTo(result);
        insertion.CopyTo(result.AsSpan(offset));
        source[offset..].CopyTo(result.AsSpan(offset + insertion.Length));
        return result;
    }

    internal static ReadOnlySpan<byte> CopySelectionUtf8(
        VerifiedXmlSelection selection,
        Span<byte> stackBuffer,
        out byte[]? rentedBuffer)
    {
        int len = selection.VerifiedUtf8Length;
        rentedBuffer = null;
        byte[]? localRented = len > stackBuffer.Length ? ArrayPool<byte>.Shared.Rent(len) : null;
        bool committed = false;
        try
        {
            Span<byte> dest = localRented is not null ? localRented.AsSpan(0, len) : stackBuffer[..len];
            if (!selection.TryCopyVerifiedUtf8(dest, out int written) || written != len)
                throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML");
            rentedBuffer = localRented;
            committed = true;
            return dest;
        }
        finally
        {
            if (!committed)
            {
                if (localRented is not null)
                {
                    CryptographicOperations.ZeroMemory(localRented.AsSpan(0, len));
                    ArrayPool<byte>.Shared.Return(localRented, clearArray: true);
                }
                else if (len > 0 && len <= stackBuffer.Length)
                {
                    CryptographicOperations.ZeroMemory(stackBuffer[..len]);
                }
            }
        }
    }

    internal static int CopyReaderValueUtf8(ref readonly Utf8XmlReader reader, Span<byte> destination)
    {
        if (!reader.HasValueSequence && !reader.ValueIsEscaped)
        {
            ReadOnlySpan<byte> valueSpan = reader.ValueSpan;
            if (valueSpan.Length <= destination.Length)
            {
                valueSpan.CopyTo(destination);
                return valueSpan.Length;
            }
            return -1;
        }

        return reader.TryCopyValueTo(destination, out int written) ? written : -1;
    }

    internal static void AppendReaderValueUtf8(ref readonly Utf8XmlReader reader, XmlPooledBufferWriter writer)
    {
        if (!reader.HasValueSequence && !reader.ValueIsEscaped)
        {
            ReadOnlySpan<byte> valueSpan = reader.ValueSpan;
            if (!valueSpan.IsEmpty)
            {
                valueSpan.CopyTo(writer.GetSpan(valueSpan.Length));
                writer.Advance(valueSpan.Length);
            }
            return;
        }

        int needed = Math.Max(reader.ValueSpan.Length, 256);
        while (true)
        {
            Span<byte> dest = writer.GetSpan(needed);
            if (reader.TryCopyValueTo(dest, out int written))
            {
                writer.Advance(written);
                return;
            }
            if (needed > 16 * 1024 * 1024)
                throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML");
            needed *= 2;
        }
    }

    internal static (DateTimeOffset CreatedUtc, DateTimeOffset ExpiresUtc) ParseAndValidateTimestamp(
        VerifiedXmlSelection selection,
        TimeSpan maxLifetime,
        TimeSpan clockSkew,
        DateTimeOffset nowUtc,
        XmlSecurityLimits limits,
        bool requireStrictBsp11Utc = false)
    {
        using var tag = new Utf8XmlStartTag(256, 8, zeroBuffersOnDispose: true);
        using var nsResolver = new Utf8XmlNamespaceResolver(limits.MaxNamespaceBindings);
        XmlPooledBufferWriter? overflowText = null;
        StackBuffer512<byte> stackBytesStorage = default;
        Span<byte> stackBytes = stackBytesStorage.AsSpan();
        byte[]? rentedBytes = null;
        ReadOnlySpan<byte> tsSpan = CopySelectionUtf8(selection, stackBytes, out rentedBytes);
        try
        {
            var reader = new Utf8XmlReader(tsSpan, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
            {
                MaxDepth = Math.Min(limits.MaxDepth, 16),
                MaxAttributes = Math.Min(limits.MaxAttributesPerElement, 32),
                MaxNamespaceDeclarations = Math.Min(limits.MaxNamespaceBindings, 32),
                SkipComments = true,
                SkipProcessingInstructions = true,
                SkipWhitespace = true,
            }));

            int depth = 0;
            DateTimeOffset createdUtc = default;
            DateTimeOffset expiresUtc = default;
            bool hasCreated = false;
            bool hasExpires = false;
            int createdCount = 0;
            int expiresCount = 0;
            int activeKind = 0; // 1 = Created, 2 = Expires

            StackBuffer64<byte> activeBufStorage = default;
            Span<byte> activeBuf = activeBufStorage.AsSpan();
            int activeLen = 0;

            bool more = reader.Read();
            while (more)
            {
                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    if (!tag.TryReadStartTag(ref reader, nsResolver, stageNamespaceDeclarations: false))
                        break;

                    depth++;
                    ReadOnlySpan<byte> elemLocal = tag.ElementLocalNameUtf8;
                    ReadOnlySpan<byte> ns = tag.ElementNamespaceUriUtf8;

                    if (depth == 1)
                    {
                        if (!elemLocal.SequenceEqual("Timestamp"u8) || !ns.SequenceEqual(WsuNamespaceUtf8))
                            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_INVALID_TIMESTAMP");
                    }
                    else if (depth == 2 && ns.SequenceEqual(WsuNamespaceUtf8))
                    {
                        if (elemLocal.SequenceEqual("Created"u8))
                        {
                            if (++createdCount > 1)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_INVALID_TIMESTAMP");
                            activeKind = 1;
                            activeLen = 0;
                            overflowText?.Reset();
                        }
                        else if (elemLocal.SequenceEqual("Expires"u8))
                        {
                            if (++expiresCount > 1)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_INVALID_TIMESTAMP");
                            activeKind = 2;
                            activeLen = 0;
                            overflowText?.Reset();
                        }
                        else
                        {
                            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_INVALID_TIMESTAMP");
                        }
                    }
                    else
                    {
                        throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_INVALID_TIMESTAMP");
                    }

                    continue;
                }

                if (reader.TokenType is XmlTokenType.Text or XmlTokenType.CData && activeKind != 0)
                {
                    if (overflowText is null)
                    {
                        int copied = CopyReaderValueUtf8(in reader, activeBuf[activeLen..]);
                        if (copied >= 0)
                        {
                            activeLen += copied;
                        }
                        else
                        {
                            overflowText = new XmlPooledBufferWriter(128, zeroBuffersOnDispose: true);
                            if (activeLen > 0)
                                overflowText.Write(activeBuf[..activeLen]);
                            activeLen = 0;
                            AppendReaderValueUtf8(in reader, overflowText);
                        }
                    }
                    else
                    {
                        AppendReaderValueUtf8(in reader, overflowText);
                    }
                }
                else if (reader.TokenType == XmlTokenType.EndElement)
                {
                    if (depth == 2 && activeKind != 0)
                    {
                        ReadOnlySpan<byte> rawText = overflowText is not null && overflowText.WrittenCount > 0
                            ? overflowText.WrittenSpan
                            : activeBuf[..activeLen];
                        ReadOnlySpan<byte> trimmed = XmlWhitespace.Trim(rawText);
                        if (trimmed.IsEmpty)
                            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_INVALID_TIMESTAMP");

                        DateTimeOffset parsed;
                        if (requireStrictBsp11Utc)
                        {
                            if (!TryParseBsp11UtcTimestamp(trimmed, out parsed))
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_BSP11_TIMESTAMP_NOT_UTC");
                        }
                        else if (!TryParseStrictUtcTimestamp(trimmed, out parsed))
                        {
                            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_INVALID_TIMESTAMP");
                        }

                        if (activeKind == 1)
                        {
                            createdUtc = parsed;
                            hasCreated = true;
                        }
                        else
                        {
                            expiresUtc = parsed;
                            hasExpires = true;
                        }

                        activeKind = 0;
                        activeLen = 0;
                        overflowText?.Reset();
                    }
                    if (depth > 0)
                    {
                        depth--;
                        nsResolver.PopScope();
                    }
                }

                more = reader.Read();
            }

            if (createdCount != 1 || expiresCount != 1 || !hasCreated || !hasExpires)
                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_INVALID_TIMESTAMP");

            if (expiresUtc < createdUtc || (expiresUtc - createdUtc) > maxLifetime)
                throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_WSSEC_INVALID_TIMESTAMP_WINDOW");
            if (createdUtc > AddSkewClamped(nowUtc, clockSkew))
                throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_WSSEC_TIMESTAMP_FUTURE");
            if (nowUtc >= AddSkewClamped(expiresUtc, clockSkew))
                throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_WSSEC_TIMESTAMP_EXPIRED");

            return (createdUtc, expiresUtc);
        }
        catch (XmlSecurityException) { throw; }
        catch (NotSupportedException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex); }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded && nsResolver.BindingCount >= limits.MaxNamespaceBindings)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_NAMESPACES", ex);
        }
        catch (XmlProcessingException ex) { throw SecurityFailures.FromProcessingException(ex); }
        catch (FormatException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex); }
        finally
        {
            overflowText?.Dispose();
            if (rentedBytes is not null)
            {
                CryptographicOperations.ZeroMemory(rentedBytes.AsSpan(0, tsSpan.Length));
                ArrayPool<byte>.Shared.Return(rentedBytes, clearArray: true);
            }
            else
            {
                CryptographicOperations.ZeroMemory(stackBytes[..tsSpan.Length]);
            }
        }
    }

    internal static bool TryParseStrictUtcTimestamp(ReadOnlySpan<byte> utf8Trimmed, out DateTimeOffset valueUtc)
    {
        if (!HasStrictXsdDateTimeWithZoneShape(utf8Trimmed, requireUtcZ: false) ||
            !XmlScalar.TryParseDateTimeOffset(utf8Trimmed, TimeSpan.Zero, out DateTimeOffset parsed))
        {
            valueUtc = default;
            return false;
        }

        long utcTicks = parsed.Ticks - parsed.Offset.Ticks;
        if (utcTicks < DateTimeOffset.MinValue.Ticks || utcTicks > DateTimeOffset.MaxValue.Ticks)
        {
            valueUtc = default;
            return false;
        }

        valueUtc = new DateTimeOffset(utcTicks, TimeSpan.Zero);
        return true;
    }

    internal static bool TryParseStrictSaml2UtcTimestamp(ReadOnlySpan<byte> utf8Trimmed, out DateTimeOffset valueUtc)
    {
        if (!HasStrictXsdDateTimeWithZoneShape(utf8Trimmed, requireUtcZ: true) ||
            !XmlScalar.TryParseDateTimeOffset(utf8Trimmed, TimeSpan.Zero, out DateTimeOffset parsed))
        {
            valueUtc = default;
            return false;
        }

        long utcTicks = parsed.Ticks - parsed.Offset.Ticks;
        if (utcTicks < DateTimeOffset.MinValue.Ticks || utcTicks > DateTimeOffset.MaxValue.Ticks)
        {
            valueUtc = default;
            return false;
        }

        valueUtc = new DateTimeOffset(utcTicks, TimeSpan.Zero);
        return true;
    }

    internal static bool TryParseBsp11UtcTimestamp(ReadOnlySpan<byte> utf8Trimmed, out DateTimeOffset valueUtc)
    {
        // OASIS WS-I BSP 1.1 R3203/R3220/R3221/R3224:
        // - MUST specify UTC using uppercase 'Z' (reject lowercase 'z' and +/-HH:MM offsets).
        // - MUST NOT include fractional seconds beyond millisecond precision (1..3 digits after '.').
        if (!HasStrictXsdDateTimeWithZoneShape(utf8Trimmed, requireUtcZ: true))
        {
            valueUtc = default;
            return false;
        }

        int dotIdx = utf8Trimmed.IndexOf((byte)'.');
        if (dotIdx >= 0)
        {
            int fracDigits = utf8Trimmed.Length - 1 - (dotIdx + 1);
            if (fracDigits < 1 || fracDigits > 3)
            {
                valueUtc = default;
                return false;
            }
        }

        if (!XmlScalar.TryParseDateTimeOffset(utf8Trimmed, TimeSpan.Zero, out DateTimeOffset parsed))
        {
            valueUtc = default;
            return false;
        }

        valueUtc = parsed.ToUniversalTime();
        return true;
    }

    internal static bool TryParseStrictUtcTimestamp(ReadOnlySpan<char> text, out DateTimeOffset valueUtc)
    {
        if (!HasStrictXsdDateTimeWithZoneShape(text, requireUtcZ: false) ||
            !XmlScalar.TryParseDateTimeOffset(text, TimeSpan.Zero, out DateTimeOffset parsed))
        {
            valueUtc = default;
            return false;
        }

        long utcTicks = parsed.Ticks - parsed.Offset.Ticks;
        if (utcTicks < DateTimeOffset.MinValue.Ticks || utcTicks > DateTimeOffset.MaxValue.Ticks)
        {
            valueUtc = default;
            return false;
        }

        valueUtc = new DateTimeOffset(utcTicks, TimeSpan.Zero);
        return true;
    }

    private static bool HasStrictXsdDateTimeWithZoneShape(ReadOnlySpan<byte> s, bool requireUtcZ)
    {
        // Require YYYY-MM-DD'T'HH:mm:ss('.'[0-9]+)?('Z'|[+-]HH:MM) with valid calendar/time/offset bounds.
        if (s.Length < 20 || s[4] != (byte)'-' || s[7] != (byte)'-' || s[10] != (byte)'T' || s[13] != (byte)':' || s[16] != (byte)':')
            return false;

        if (!TryParseFixedAsciiDigits(s, 0, 4, out int year) ||
            !TryParseFixedAsciiDigits(s, 5, 2, out int month) ||
            !TryParseFixedAsciiDigits(s, 8, 2, out int day) ||
            !TryParseFixedAsciiDigits(s, 11, 2, out int hour) ||
            !TryParseFixedAsciiDigits(s, 14, 2, out int minute) ||
            !TryParseFixedAsciiDigits(s, 17, 2, out int second))
        {
            return false;
        }

        if (year < 1 || month < 1 || month > 12 || day < 1 || day > DateTime.DaysInMonth(year, month))
            return false;

        int fracEnd;
        long offsetTicks = 0;
        if (s[^1] == (byte)'Z')
        {
            fracEnd = s.Length - 1;
        }
        else if (!requireUtcZ && s.Length >= 25 && (s[^6] is (byte)'+' or (byte)'-') && s[^3] == (byte)':')
        {
            if (!TryParseFixedAsciiDigits(s, s.Length - 5, 2, out int zh) ||
                !TryParseFixedAsciiDigits(s, s.Length - 2, 2, out int zm) ||
                zh > 14 || zm > 59 || (zh == 14 && zm != 0))
            {
                return false;
            }
            offsetTicks = ((zh * 60L) + zm) * TimeSpan.TicksPerMinute;
            if (s[^6] == (byte)'-')
                offsetTicks = -offsetTicks;
            fracEnd = s.Length - 6;
        }
        else
        {
            return false;
        }

        bool allFracZero = true;
        if (fracEnd != 19)
        {
            if (fracEnd < 21 || s[19] != (byte)'.')
                return false;
            for (int i = 20; i < fracEnd; i++)
            {
                byte b = s[i];
                if ((uint)(b - (byte)'0') > 9)
                    return false;
                if (b != (byte)'0')
                    allFracZero = false;
            }
        }

        long baseUtcTicks;
        if (hour == 24)
        {
            if (minute != 0 || second != 0 || !allFracZero || (year == 9999 && month == 12 && day == 31))
                return false;
            baseUtcTicks = new DateTime(year, month, day, 0, 0, 0, DateTimeKind.Utc).AddDays(1).Ticks;
        }
        else
        {
            if (hour > 23 || minute > 59 || second > 59)
                return false;
            baseUtcTicks = new DateTime(year, month, day, hour, minute, second, DateTimeKind.Utc).Ticks;
        }

        long utcTicks = baseUtcTicks - offsetTicks;
        return utcTicks >= DateTimeOffset.MinValue.Ticks && utcTicks <= DateTimeOffset.MaxValue.Ticks;
    }

    private static bool HasStrictXsdDateTimeWithZoneShape(ReadOnlySpan<char> s, bool requireUtcZ)
    {
        if (s.Length < 20 || s[4] != '-' || s[7] != '-' || s[10] != 'T' || s[13] != ':' || s[16] != ':')
            return false;

        if (!TryParseFixedAsciiDigits(s, 0, 4, out int year) ||
            !TryParseFixedAsciiDigits(s, 5, 2, out int month) ||
            !TryParseFixedAsciiDigits(s, 8, 2, out int day) ||
            !TryParseFixedAsciiDigits(s, 11, 2, out int hour) ||
            !TryParseFixedAsciiDigits(s, 14, 2, out int minute) ||
            !TryParseFixedAsciiDigits(s, 17, 2, out int second))
        {
            return false;
        }

        if (year < 1 || month < 1 || month > 12 || day < 1 || day > DateTime.DaysInMonth(year, month))
            return false;

        int fracEnd;
        long offsetTicks = 0;
        if (s[^1] == 'Z')
        {
            fracEnd = s.Length - 1;
        }
        else if (!requireUtcZ && s.Length >= 25 && (s[^6] is '+' or '-') && s[^3] == ':')
        {
            if (!TryParseFixedAsciiDigits(s, s.Length - 5, 2, out int zh) ||
                !TryParseFixedAsciiDigits(s, s.Length - 2, 2, out int zm) ||
                zh > 14 || zm > 59 || (zh == 14 && zm != 0))
            {
                return false;
            }
            offsetTicks = ((zh * 60L) + zm) * TimeSpan.TicksPerMinute;
            if (s[^6] == '-')
                offsetTicks = -offsetTicks;
            fracEnd = s.Length - 6;
        }
        else
        {
            return false;
        }

        bool allFracZero = true;
        if (fracEnd != 19)
        {
            if (fracEnd < 21 || s[19] != '.')
                return false;
            for (int i = 20; i < fracEnd; i++)
            {
                char c = s[i];
                if (!char.IsAsciiDigit(c))
                    return false;
                if (c != '0')
                    allFracZero = false;
            }
        }

        long baseUtcTicks;
        if (hour == 24)
        {
            if (minute != 0 || second != 0 || !allFracZero || (year == 9999 && month == 12 && day == 31))
                return false;
            baseUtcTicks = new DateTime(year, month, day, 0, 0, 0, DateTimeKind.Utc).AddDays(1).Ticks;
        }
        else
        {
            if (hour > 23 || minute > 59 || second > 59)
                return false;
            baseUtcTicks = new DateTime(year, month, day, hour, minute, second, DateTimeKind.Utc).Ticks;
        }

        long utcTicks = baseUtcTicks - offsetTicks;
        return utcTicks >= DateTimeOffset.MinValue.Ticks && utcTicks <= DateTimeOffset.MaxValue.Ticks;
    }

    private static bool TryParseFixedAsciiDigits(ReadOnlySpan<byte> s, int start, int count, out int value)
    {
        value = 0;
        for (int i = 0; i < count; i++)
        {
            int d = s[start + i] - (byte)'0';
            if ((uint)d > 9)
                return false;
            value = value * 10 + d;
        }
        return true;
    }

    private static bool TryParseFixedAsciiDigits(ReadOnlySpan<char> s, int start, int count, out int value)
    {
        value = 0;
        for (int i = 0; i < count; i++)
        {
            char c = s[start + i];
            if (!char.IsAsciiDigit(c))
                return false;
            value = value * 10 + (c - '0');
        }
        return true;
    }

    internal static string ReadVerifiedLeafElementText(VerifiedXmlSelection selection, XmlSecurityLimits limits, string errorCode)
    {
        XmlPooledBufferWriter? overflowText = null;
        char[]? rentedChars = null;
        StackBuffer512<byte> stackBytesStorage = default;
        Span<byte> stackBytes = stackBytesStorage.AsSpan();
        byte[]? rentedBytes = null;
        ReadOnlySpan<byte> bytes = CopySelectionUtf8(selection, stackBytes, out rentedBytes);
        try
        {
            var reader = new Utf8XmlReader(bytes, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
            {
                MaxDepth = 4,
                MaxAttributes = Math.Min(limits.MaxAttributesPerElement, 32),
                MaxNamespaceDeclarations = Math.Min(limits.MaxNamespaceBindings, 32),
                SkipComments = true,
                SkipProcessingInstructions = true,
                SkipWhitespace = false,
            }));

            int depth = 0;
            StackBuffer256<byte> textBufStorage = default;
            Span<byte> textBuf = textBufStorage.AsSpan();
            int textLen = 0;

            bool more = reader.Read();
            while (more)
            {
                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    if (++depth > 1)
                        throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, errorCode);
                    while ((more = reader.Read()) && reader.TokenType == XmlTokenType.Attribute) { }
                    continue;
                }
                if (reader.TokenType is XmlTokenType.Text or XmlTokenType.CData or XmlTokenType.Whitespace)
                {
                    if (overflowText is null)
                    {
                        int copied = CopyReaderValueUtf8(in reader, textBuf[textLen..]);
                        if (copied >= 0)
                        {
                            textLen += copied;
                        }
                        else
                        {
                            overflowText = new XmlPooledBufferWriter(512, zeroBuffersOnDispose: true);
                            if (textLen > 0)
                                overflowText.Write(textBuf[..textLen]);
                            textLen = 0;
                            AppendReaderValueUtf8(in reader, overflowText);
                        }
                    }
                    else
                    {
                        AppendReaderValueUtf8(in reader, overflowText);
                    }
                }
                else if (reader.TokenType == XmlTokenType.EndElement)
                {
                    depth--;
                }
                more = reader.Read();
            }

            ReadOnlySpan<byte> utf8Text = overflowText is not null && overflowText.WrittenCount > 0
                ? overflowText.WrittenSpan
                : textBuf[..textLen];

            if (utf8Text.IsEmpty)
                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, errorCode);

            int charCount = XmlEncoding.CountUtf16Chars(utf8Text);
            StackBuffer256<char> stackCharsStorage = default;
            Span<char> stackChars = stackCharsStorage.AsSpan();
            Span<char> charDest = charCount > stackChars.Length
                ? (rentedChars = ArrayPool<char>.Shared.Rent(charCount)).AsSpan(0, charCount)
                : stackChars[..charCount];

            int actualChars = Encoding.UTF8.GetChars(utf8Text, charDest);
            ReadOnlySpan<char> trimmed = charDest[..actualChars].Trim();
            if (trimmed.IsEmpty)
                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, errorCode);
            return new string(trimmed);
        }
        catch (XmlSecurityException) { throw; }
        catch (NotSupportedException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex); }
        catch (XmlProcessingException ex) { throw SecurityFailures.FromProcessingException(ex); }
        catch (FormatException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex); }
        finally
        {
            if (rentedChars is not null)
                ArrayPool<char>.Shared.Return(rentedChars, clearArray: true);
            overflowText?.Dispose();
            if (rentedBytes is not null)
            {
                CryptographicOperations.ZeroMemory(rentedBytes.AsSpan(0, bytes.Length));
                ArrayPool<byte>.Shared.Return(rentedBytes, clearArray: true);
            }
            else
            {
                CryptographicOperations.ZeroMemory(stackBytes[..bytes.Length]);
            }
        }
    }

    internal static StxXmlDocument LoadBoundedDomDocument(ReadOnlySpan<byte> utf8Xml, XmlSecurityLimits limits)
    {
        try
        {
            return StxXmlDocument.Parse(
                utf8Xml,
                new Utf8XmlReaderOptions
                {
                    MaxDepth = limits.MaxDepth,
                    MaxAttributes = limits.MaxAttributesPerElement,
                    MaxNamespaceDeclarations = limits.MaxNamespaceBindings,
                    SkipComments = false,
                    SkipProcessingInstructions = false,
                    SkipWhitespace = false,
                },
                limits.MaxInputBytes);
        }
        catch (XmlSecurityException) { throw; }
        catch (XmlProcessingException ex) { throw SecurityFailures.FromProcessingException(ex); }
        catch (NotSupportedException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex); }
        catch (FormatException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex); }
        catch (InvalidOperationException ex)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex);
        }
    }

    internal static byte[] SerializeElementWithInScopeNamespaces(XmlElementView element, XmlSecurityLimits limits)
    {
        using var buffer = new XmlPooledBufferWriter(256, zeroBuffersOnDispose: true);
        long maxDocumentBytes = Math.Max(limits.MaxInputBytes, limits.MaxExpandedCanonicalBytes);
        using (var writer = new Utf8XmlWriter(
            buffer,
            new XmlWriterOptions
            {
                MaxDepth = limits.MaxDepth,
                MaxNameLength = 1024,
                MaxAttributes = limits.MaxAttributesPerElement,
                MaxNamespaceDeclarations = limits.MaxNamespaceBindings,
                MaxDocumentBytes = maxDocumentBytes,
                NamespaceMode = true,
                LexicalMode = true,
            }))
        {
            element.WriteTo(writer);
            writer.Complete();
        }
        return buffer.ToArray();
    }
}
