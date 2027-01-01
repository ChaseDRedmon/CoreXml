using System.Buffers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using CoreXml.Internal;

namespace CoreXml.DtdInfoset;

/// <summary>
/// Bounded XML-prolog-only scanner and rewriter. Stops at the root start tag or <c>DOCTYPE</c>
/// bracket/close delimiter and never mutates comments, CDATA, PIs, or document content.
/// </summary>
internal static class PrologRewriter
{
    private const int MaxPrologScanChars = 128 * 1024;
    private const int MaxPrologScanBytes = 256 * 1024;

    private static readonly Encoding s_strictUtf8 = XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf8);
    private static readonly Encoding s_strictUtf16Le = XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf16LittleEndian);
    private static readonly Encoding s_strictUtf16Be = XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf16BigEndian);
    private static readonly Encoding s_strictLatin1 = Encoding.GetEncoding(28591, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);

    private enum EncodingKind
    {
        Utf8,
        Utf16Le,
        Utf16Be,
        Latin1,
        Windows1252,
        Unknown,
    }

    private static bool IsSingleByte(EncodingKind kind) =>
        kind is EncodingKind.Utf8 or EncodingKind.Latin1 or EncodingKind.Windows1252;

    internal readonly record struct RewriteResult<TInput>(
        TInput Input,
        bool IsStandaloneYes,
        ExternalDoctypeInfo? WrappedExternalDoctype,
        bool OwnsInput);

    private static int ComputeScanByteCap(long maxCharactersInDocument)
    {
        long scaled = maxCharactersInDocument >= MaxPrologScanBytes / 4
            ? MaxPrologScanBytes
            : maxCharactersInDocument * 4 + 4;
        return (int)Math.Min(MaxPrologScanBytes, Math.Max(4L, scaled));
    }

    private static int ComputeScanCharCap(long maxCharactersInDocument) =>
        (int)Math.Min(MaxPrologScanChars, Math.Max(4L, maxCharactersInDocument));

    internal static RewriteResult<Stream> Rewrite(
        Stream stream,
        bool allowInternalSubset,
        bool hasNamedEntities,
        bool wrapCustomExternalDoctype,
        long maxCharactersInDocument)
    {
        int scanCap = ComputeScanByteCap(maxCharactersInDocument);
        byte[] buffer = new byte[Math.Min(4096, scanCap)];
        int filled = 0;
        bool transferred = false;

        try
        {
            while (true)
            {
                if (filled == buffer.Length)
                {
                    if (buffer.Length >= scanCap)
                    {
                        if (!allowInternalSubset)
                        {
                            ThrowPrologVerificationLimitExceeded();
                        }

                        var wrapped = new XmlPrefixedReadStream(buffer, 0, filled, stream, leaveOpen: true);
                        transferred = true;
                        return new RewriteResult<Stream>(
                            wrapped,
                            IsStandaloneYes: false,
                            WrappedExternalDoctype: null,
                            OwnsInput: true);
                    }

                    byte[] grown = new byte[Math.Min(buffer.Length * 2, scanCap)];
                    buffer.AsSpan(0, filled).CopyTo(grown);
                    CryptographicOperations.ZeroMemory(buffer);
                    buffer = grown;
                }

                int read = stream.Read(buffer, filled, buffer.Length - filled);
                if (read == 0)
                {
                    return BuildStreamResult(buffer, filled, stream, allowInternalSubset, hasNamedEntities, wrapCustomExternalDoctype, isEof: true, out transferred);
                }

                filled += read;
                if (TryEvaluateBytes(
                        buffer.AsSpan(0, filled),
                        isEof: false,
                        allowInternalSubset,
                        hasNamedEntities,
                        wrapCustomExternalDoctype,
                        out RewritePlan plan))
                {
                    return ApplyBytePlan(buffer, filled, stream, plan, out transferred);
                }
            }
        }
        finally
        {
            if (!transferred && buffer.Length > 0)
            {
                CryptographicOperations.ZeroMemory(buffer);
            }
        }
    }

    internal static async ValueTask<RewriteResult<Stream>> RewriteAsync(
        Stream stream,
        bool allowInternalSubset,
        bool hasNamedEntities,
        bool wrapCustomExternalDoctype,
        long maxCharactersInDocument,
        CancellationToken cancellationToken)
    {
        int scanCap = ComputeScanByteCap(maxCharactersInDocument);
        byte[] buffer = new byte[Math.Min(4096, scanCap)];
        int filled = 0;
        bool transferred = false;

        try
        {
            while (true)
            {
                if (filled == buffer.Length)
                {
                    if (buffer.Length >= scanCap)
                    {
                        if (!allowInternalSubset)
                        {
                            ThrowPrologVerificationLimitExceeded();
                        }

                        var wrapped = new XmlPrefixedReadStream(buffer, 0, filled, stream, leaveOpen: true);
                        transferred = true;
                        return new RewriteResult<Stream>(
                            wrapped,
                            IsStandaloneYes: false,
                            WrappedExternalDoctype: null,
                            OwnsInput: true);
                    }

                    byte[] grown = new byte[Math.Min(buffer.Length * 2, scanCap)];
                    buffer.AsSpan(0, filled).CopyTo(grown);
                    CryptographicOperations.ZeroMemory(buffer);
                    buffer = grown;
                }

                int read = await stream.ReadAsync(buffer.AsMemory(filled, buffer.Length - filled), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    return BuildStreamResult(buffer, filled, stream, allowInternalSubset, hasNamedEntities, wrapCustomExternalDoctype, isEof: true, out transferred);
                }

                filled += read;
                if (TryEvaluateBytes(
                        buffer.AsSpan(0, filled),
                        isEof: false,
                        allowInternalSubset,
                        hasNamedEntities,
                        wrapCustomExternalDoctype,
                        out RewritePlan plan))
                {
                    return ApplyBytePlan(buffer, filled, stream, plan, out transferred);
                }
            }
        }
        finally
        {
            if (!transferred && buffer.Length > 0)
            {
                CryptographicOperations.ZeroMemory(buffer);
            }
        }
    }

    internal static RewriteResult<TextReader> Rewrite(
        TextReader reader,
        bool allowInternalSubset,
        bool hasNamedEntities,
        bool wrapCustomExternalDoctype,
        long maxCharactersInDocument,
        ArrayPool<char>? charPool = null)
    {
        ArrayPool<char> pool = charPool ?? ArrayPool<char>.Shared;
        int scanCap = ComputeScanCharCap(maxCharactersInDocument);
        char[] buffer = pool.Rent(Math.Min(2048, scanCap));
        int filled = 0;
        bool transferred = false;

        try
        {
            while (true)
            {
                int cap = Math.Min(buffer.Length, scanCap);
                if (filled == cap)
                {
                    if (cap >= scanCap)
                    {
                        if (!allowInternalSubset)
                        {
                            ThrowPrologVerificationLimitExceeded();
                        }

                        var wrapped = new PrefixChainTextReader(buffer, filled, reader, pooled: true, pool);
                        transferred = true;
                        return new RewriteResult<TextReader>(
                            wrapped,
                            IsStandaloneYes: false,
                            WrappedExternalDoctype: null,
                            OwnsInput: true);
                    }

                    int nextSize = Math.Min(cap * 2, scanCap);
                    char[] grown = pool.Rent(nextSize);
                    buffer.AsSpan(0, filled).CopyTo(grown);
                    char[] oldBuffer = buffer;
                    buffer = grown;
                    ZeroingArrayPool.Return(oldBuffer, pool);
                    cap = Math.Min(buffer.Length, scanCap);
                }

                int read = reader.Read(buffer, filled, cap - filled);
                if (read == 0)
                {
                    TryEvaluateChars(
                        buffer.AsSpan(0, filled),
                        isEof: true,
                        allowInternalSubset,
                        hasNamedEntities,
                        wrapCustomExternalDoctype,
                        out RewritePlan plan);
                    return ApplyCharPlan(buffer, filled, reader, plan, pool, out transferred);
                }

                filled += read;
                if (TryEvaluateChars(
                        buffer.AsSpan(0, filled),
                        isEof: false,
                        allowInternalSubset,
                        hasNamedEntities,
                        wrapCustomExternalDoctype,
                        out RewritePlan plan2))
                {
                    return ApplyCharPlan(buffer, filled, reader, plan2, pool, out transferred);
                }
            }
        }
        finally
        {
            if (!transferred)
            {
                ZeroingArrayPool.Return(buffer, pool);
            }
        }
    }

    internal static RewriteResult<byte[]> RewriteBytes(
        ReadOnlySpan<byte> xmlBytes,
        bool allowInternalSubset,
        bool hasNamedEntities,
        bool wrapCustomExternalDoctype,
        long maxCharactersInDocument)
    {
        int scanCap = ComputeScanByteCap(maxCharactersInDocument);
        bool truncated = xmlBytes.Length > scanCap;
        ReadOnlySpan<byte> scanSlice = truncated ? xmlBytes[..scanCap] : xmlBytes;
        bool finished = TryEvaluateBytes(
            scanSlice,
            isEof: !truncated,
            allowInternalSubset,
            hasNamedEntities,
            wrapCustomExternalDoctype,
            out RewritePlan plan);
        if (!finished && truncated && !allowInternalSubset)
        {
            ThrowPrologVerificationLimitExceeded();
        }

        if (plan.ReplacementBytes is null)
        {
            return new RewriteResult<byte[]>(
                xmlBytes.ToArray(),
                plan.IsStandaloneYes,
                plan.WrappedExternalDoctype,
                OwnsInput: true);
        }

        int replaceStart = plan.ReplaceStart;
        int replaceEnd = plan.ReplaceEnd;
        byte[] replacement = plan.ReplacementBytes;
        byte[] output = new byte[replaceStart + replacement.Length + (xmlBytes.Length - replaceEnd)];
        xmlBytes[..replaceStart].CopyTo(output);
        replacement.CopyTo(output.AsSpan(replaceStart));
        xmlBytes[replaceEnd..].CopyTo(output.AsSpan(replaceStart + replacement.Length));
        return new RewriteResult<byte[]>(output, plan.IsStandaloneYes, plan.WrappedExternalDoctype, OwnsInput: true);
    }

    internal static RewriteResult<string> RewriteString(
        string xml,
        bool allowInternalSubset,
        bool hasNamedEntities,
        bool wrapCustomExternalDoctype,
        long maxCharactersInDocument)
    {
        int scanCap = ComputeScanCharCap(maxCharactersInDocument);
        bool truncated = xml.Length > scanCap;
        ReadOnlySpan<char> scanSlice = truncated ? xml.AsSpan(0, scanCap) : xml.AsSpan();
        bool finished = TryEvaluateChars(
            scanSlice,
            isEof: !truncated,
            allowInternalSubset,
            hasNamedEntities,
            wrapCustomExternalDoctype,
            out RewritePlan plan);
        if (!finished && truncated && !allowInternalSubset)
        {
            ThrowPrologVerificationLimitExceeded();
        }

        if (plan.ReplacementText is null)
        {
            return new RewriteResult<string>(xml, plan.IsStandaloneYes, plan.WrappedExternalDoctype, OwnsInput: false);
        }

        string updated = string.Concat(
            xml.AsSpan(0, plan.ReplaceStart),
            plan.ReplacementText.AsSpan(),
            xml.AsSpan(plan.ReplaceEnd));
        return new RewriteResult<string>(updated, plan.IsStandaloneYes, plan.WrappedExternalDoctype, OwnsInput: false);
    }

    private static void ThrowPrologVerificationLimitExceeded() =>
        throw new XmlProcessingException(
            "Internal DTD subsets are disabled and the XML prolog exceeded the bounded inspection limit before reaching the root element or DOCTYPE end.",
            XmlProcessingFailureKind.DtdProhibited);

    private static RewriteResult<Stream> BuildStreamResult(
        byte[] buffer,
        int filled,
        Stream stream,
        bool allowInternalSubset,
        bool hasNamedEntities,
        bool wrapCustomExternalDoctype,
        bool isEof,
        out bool transferred)
    {
        TryEvaluateBytes(
            buffer.AsSpan(0, filled),
            isEof,
            allowInternalSubset,
            hasNamedEntities,
            wrapCustomExternalDoctype,
            out RewritePlan plan);
        return ApplyBytePlan(buffer, filled, stream, plan, out transferred);
    }

    private static RewriteResult<Stream> ApplyBytePlan(byte[] buffer, int filled, Stream stream, RewritePlan plan, out bool transferred)
    {
        if (plan.ReplacementBytes is null)
        {
            var wrapped = new XmlPrefixedReadStream(buffer, 0, filled, stream, leaveOpen: true);
            transferred = true;
            return new RewriteResult<Stream>(
                wrapped,
                plan.IsStandaloneYes,
                plan.WrappedExternalDoctype,
                OwnsInput: true);
        }

        transferred = false;
        byte[] replacement = plan.ReplacementBytes;
        int combinedLen = plan.ReplaceStart + replacement.Length + (filled - plan.ReplaceEnd);
        byte[] combined = new byte[combinedLen];
        buffer.AsSpan(0, plan.ReplaceStart).CopyTo(combined);
        replacement.CopyTo(combined.AsSpan(plan.ReplaceStart));
        buffer.AsSpan(plan.ReplaceEnd, filled - plan.ReplaceEnd).CopyTo(combined.AsSpan(plan.ReplaceStart + replacement.Length));
        return new RewriteResult<Stream>(
            new XmlPrefixedReadStream(combined, 0, combinedLen, stream, leaveOpen: true),
            plan.IsStandaloneYes,
            plan.WrappedExternalDoctype,
            OwnsInput: true);
    }

    private static RewriteResult<TextReader> ApplyCharPlan(char[] buffer, int filled, TextReader reader, RewritePlan plan, ArrayPool<char> pool, out bool transferred)
    {
        if (plan.ReplacementText is null)
        {
            var wrapped = new PrefixChainTextReader(buffer, filled, reader, pooled: true, pool);
            transferred = true;
            return new RewriteResult<TextReader>(
                wrapped,
                plan.IsStandaloneYes,
                plan.WrappedExternalDoctype,
                OwnsInput: true);
        }

        transferred = false;
        ReadOnlySpan<char> replacement = plan.ReplacementText.AsSpan();
        int combinedLen = plan.ReplaceStart + replacement.Length + (filled - plan.ReplaceEnd);
        char[] combined = pool.Rent(combinedLen);
        bool combinedTransferred = false;
        try
        {
            buffer.AsSpan(0, plan.ReplaceStart).CopyTo(combined);
            replacement.CopyTo(combined.AsSpan(plan.ReplaceStart));
            buffer.AsSpan(plan.ReplaceEnd, filled - plan.ReplaceEnd).CopyTo(combined.AsSpan(plan.ReplaceStart + replacement.Length));
            var wrapped = new PrefixChainTextReader(combined, combinedLen, reader, pooled: true, pool);
            combinedTransferred = true;
            return new RewriteResult<TextReader>(
                wrapped,
                plan.IsStandaloneYes,
                plan.WrappedExternalDoctype,
                OwnsInput: true);
        }
        finally
        {
            if (!combinedTransferred)
            {
                ZeroingArrayPool.Return(combined, pool);
            }
        }
    }

    private readonly record struct RewritePlan(
        int ReplaceStart,
        int ReplaceEnd,
        byte[]? ReplacementBytes,
        string? ReplacementText,
        bool IsStandaloneYes,
        ExternalDoctypeInfo? WrappedExternalDoctype);

    private static bool TryEvaluateBytes(
        ReadOnlySpan<byte> bytes,
        bool isEof,
        bool allowInternalSubset,
        bool hasNamedEntities,
        bool wrapCustomExternalDoctype,
        out RewritePlan plan)
    {
        plan = default;
        if (bytes.Length < 4 && !isEof)
        {
            return false;
        }

        (EncodingKind encoding, int bomLength) = DetectEncoding(bytes);
        if (encoding == EncodingKind.Unknown)
        {
            if (!allowInternalSubset)
            {
                throw new XmlProcessingException(
                    "Internal DTD subsets are disabled and this document encoding (UTF-32/EBCDIC) cannot be inspected to verify absence of an internal subset.",
                    XmlProcessingFailureKind.DtdProhibited);
            }

            return true;
        }

        if (encoding == EncodingKind.Utf8 && bomLength == 0)
        {
            if (!TryRefineSingleByteDeclaredEncoding(bytes, isEof, ref encoding))
            {
                return false;
            }
        }

        int stride = IsSingleByte(encoding) ? 1 : 2;
        return TryScanProlog(
            new ByteUnitSource(bytes[bomLength..], bomLength, encoding),
            isEof,
            allowInternalSubset,
            hasNamedEntities,
            wrapCustomExternalDoctype,
            encoding,
            stride,
            out plan);
    }

    private static bool TryRefineSingleByteDeclaredEncoding(
        ReadOnlySpan<byte> bytes,
        bool isEof,
        ref EncodingKind encoding)
    {
        if (bytes.Length < 6)
        {
            if (!isEof && "<?xml"u8[..Math.Min(bytes.Length, 5)].SequenceEqual(bytes[..Math.Min(bytes.Length, 5)]))
            {
                return false;
            }

            return true;
        }

        if (!bytes.StartsWith("<?xml"u8) || !IsXmlSpace(bytes[5]))
        {
            return true;
        }

        int relEnd = bytes[6..].IndexOf("?>"u8);
        if (relEnd < 0)
        {
            return isEof;
        }

        ReadOnlySpan<byte> declBytes = bytes[..(6 + relEnd + 2)];
        if (!Ascii.IsValid(declBytes))
        {
            return true;
        }

        char[] rented = ArrayPool<char>.Shared.Rent(declBytes.Length);
        try
        {
            if (Ascii.ToUtf16(declBytes, rented, out int written) == OperationStatus.Done &&
                XmlEncoding.TryExtractXmlDeclarationEncoding(rented.AsSpan(0, written), out ReadOnlySpan<char> declared))
            {
                if (declared.Equals("iso-8859-1", StringComparison.OrdinalIgnoreCase) ||
                    declared.Equals("latin1", StringComparison.OrdinalIgnoreCase))
                {
                    encoding = EncodingKind.Latin1;
                }
                else if (declared.Equals("windows-1252", StringComparison.OrdinalIgnoreCase) ||
                    declared.Equals("cp1252", StringComparison.OrdinalIgnoreCase))
                {
                    encoding = EncodingKind.Windows1252;
                }
            }
        }
        finally
        {
            CoreXml.Internal.ZeroingArrayPool.Return(rented);
        }

        return true;
    }

    private static bool TryEvaluateChars(
        ReadOnlySpan<char> chars,
        bool isEof,
        bool allowInternalSubset,
        bool hasNamedEntities,
        bool wrapCustomExternalDoctype,
        out RewritePlan plan)
    {
        return TryScanProlog(
            new CharUnitSource(chars),
            isEof,
            allowInternalSubset,
            hasNamedEntities,
            wrapCustomExternalDoctype,
            encoding: EncodingKind.Utf8,
            stride: 1,
            out plan);
    }

    private static (EncodingKind Kind, int BomLength) DetectEncoding(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 4)
        {
            if ((bytes[0] == 0x00 && bytes[1] == 0x00 && bytes[2] == 0xFE && bytes[3] == 0xFF) ||
                (bytes[0] == 0xFF && bytes[1] == 0xFE && bytes[2] == 0x00 && bytes[3] == 0x00) ||
                (bytes[0] == 0x00 && bytes[1] == 0x00 && bytes[2] == 0x00 && bytes[3] == 0x3C) ||
                (bytes[0] == 0x3C && bytes[1] == 0x00 && bytes[2] == 0x00 && bytes[3] == 0x00) ||
                (bytes[0] == 0x4C && bytes[1] == 0x6F && bytes[2] == 0xA7 && bytes[3] == 0x94))
            {
                return (EncodingKind.Unknown, 0);
            }
        }

        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return (EncodingKind.Utf8, 3);
        }

        if (bytes.Length >= 2)
        {
            if (bytes[0] == 0xFF && bytes[1] == 0xFE)
            {
                return (EncodingKind.Utf16Le, 2);
            }

            if (bytes[0] == 0xFE && bytes[1] == 0xFF)
            {
                return (EncodingKind.Utf16Be, 2);
            }

            if (bytes[0] == 0x3C && bytes[1] == 0x00)
            {
                return (EncodingKind.Utf16Le, 0);
            }

            if (bytes[0] == 0x00 && bytes[1] == 0x3C)
            {
                return (EncodingKind.Utf16Be, 0);
            }
        }

        return (EncodingKind.Utf8, 0);
    }

    private readonly ref struct ByteUnitSource(ReadOnlySpan<byte> payload, int baseOffset, EncodingKind encoding)
    {
        public readonly ReadOnlySpan<byte> Payload = payload;
        public readonly int BaseOffset = baseOffset;
        public readonly EncodingKind Encoding = encoding;

        public int Length => IsSingleByte(Encoding) ? Payload.Length : Payload.Length / 2;

        public int PeekCodeUnit(int index)
        {
            return Encoding switch
            {
                EncodingKind.Utf8 or EncodingKind.Latin1 or EncodingKind.Windows1252 => Payload[index],
                EncodingKind.Utf16Le => Payload[index * 2] | (Payload[index * 2 + 1] << 8),
                EncodingKind.Utf16Be => (Payload[index * 2] << 8) | Payload[index * 2 + 1],
                _ => -1,
            };
        }

        public int ToRawOffset(int index) =>
            BaseOffset + (IsSingleByte(Encoding) ? index : index * 2);

        public string SliceString(int start, int length)
        {
            int stride = IsSingleByte(Encoding) ? 1 : 2;
            int rawStart = start * stride;
            int rawLength = length * stride;
            ReadOnlySpan<byte> slice = Payload.Slice(rawStart, rawLength);
            try
            {
                return Encoding switch
                {
                    EncodingKind.Utf8 => s_strictUtf8.GetString(slice),
                    EncodingKind.Utf16Le => s_strictUtf16Le.GetString(slice),
                    EncodingKind.Utf16Be => s_strictUtf16Be.GetString(slice),
                    EncodingKind.Latin1 => s_strictLatin1.GetString(slice),
                    EncodingKind.Windows1252 => XmlEncoding.Windows1252.GetString(slice),
                    _ => string.Empty,
                };
            }
            catch (DecoderFallbackException ex)
            {
                throw new FormatException("Invalid byte sequence in XML prolog.", ex);
            }
        }

        public byte[] EncodeReplacement(string text)
        {
            try
            {
                return Encoding switch
                {
                    EncodingKind.Utf8 => s_strictUtf8.GetBytes(text),
                    EncodingKind.Utf16Le => s_strictUtf16Le.GetBytes(text),
                    EncodingKind.Utf16Be => s_strictUtf16Be.GetBytes(text),
                    EncodingKind.Latin1 => s_strictLatin1.GetBytes(text),
                    EncodingKind.Windows1252 => XmlEncoding.Windows1252.GetBytes(text),
                    _ => [],
                };
            }
            catch (EncoderFallbackException ex)
            {
                throw new FormatException("Cannot encode XML prolog replacement in document encoding.", ex);
            }
        }
    }

    private readonly ref struct CharUnitSource(ReadOnlySpan<char> chars)
    {
        public readonly ReadOnlySpan<char> Chars = chars;

        public int Length => Chars.Length;

        public int PeekCodeUnit(int index) => Chars[index];

        public string SliceString(int start, int length) => Chars.Slice(start, length).ToString();
    }

    private static bool TryScanProlog(
        ByteUnitSource src,
        bool isEof,
        bool allowInternalSubset,
        bool hasNamedEntities,
        bool wrapCustomExternalDoctype,
        EncodingKind encoding,
        int stride,
        out RewritePlan plan)
    {
        _ = encoding;
        _ = stride;
        bool done = TryScanCore(
            src,
            isEof,
            allowInternalSubset,
            hasNamedEntities,
            wrapCustomExternalDoctype,
            out int startUnit,
            out int endUnit,
            out string? replacementText,
            out bool isStandaloneYes,
            out ExternalDoctypeInfo? wrapped);

        if (!done)
        {
            plan = default;
            return false;
        }

        if (replacementText is null)
        {
            plan = new RewritePlan(0, 0, null, null, isStandaloneYes, wrapped);
            return true;
        }

        plan = new RewritePlan(
            src.ToRawOffset(startUnit),
            src.ToRawOffset(endUnit),
            src.EncodeReplacement(replacementText),
            replacementText,
            isStandaloneYes,
            wrapped);
        return true;
    }

    private static bool TryScanProlog(
        CharUnitSource src,
        bool isEof,
        bool allowInternalSubset,
        bool hasNamedEntities,
        bool wrapCustomExternalDoctype,
        EncodingKind encoding,
        int stride,
        out RewritePlan plan)
    {
        _ = encoding;
        _ = stride;
        bool done = TryScanCoreChars(
            src,
            isEof,
            allowInternalSubset,
            hasNamedEntities,
            wrapCustomExternalDoctype,
            out int startUnit,
            out int endUnit,
            out string? replacementText,
            out bool isStandaloneYes,
            out ExternalDoctypeInfo? wrapped);

        if (!done)
        {
            plan = default;
            return false;
        }

        plan = new RewritePlan(startUnit, endUnit, null, replacementText, isStandaloneYes, wrapped);
        return true;
    }

    private static bool TryScanCore(
        ByteUnitSource src,
        bool isEof,
        bool allowInternalSubset,
        bool hasNamedEntities,
        bool wrapCustomExternalDoctype,
        out int replaceStart,
        out int replaceEnd,
        out string? replacementText,
        out bool isStandaloneYes,
        out ExternalDoctypeInfo? wrapped)
    {
        replaceStart = 0;
        replaceEnd = 0;
        replacementText = null;
        isStandaloneYes = false;
        wrapped = null;

        int pos = 0;
        int len = src.Length;
        bool atStart = true;
        bool seenDoctype = false;

        while (true)
        {
            while (pos < len && IsXmlSpace(src.PeekCodeUnit(pos)))
            {
                pos++;
                atStart = false;
            }

            if (pos >= len)
            {
                return isEof;
            }

            if (src.PeekCodeUnit(pos) != '<')
            {
                return true;
            }

            int ltPos = pos;
            if (pos + 1 >= len)
            {
                return isEof;
            }

            int next = src.PeekCodeUnit(pos + 1);
            if (next == '?')
            {
                int piEnd = FindSequence(src, pos + 2, '?', '>');
                if (piEnd < 0)
                {
                    return isEof;
                }

                if (atStart && MatchesXmlDeclPrefix(src, pos + 2))
                {
                    string decl = src.SliceString(pos + 2, piEnd - (pos + 2));
                    if (DeclaresStandaloneYes(decl))
                    {
                        isStandaloneYes = true;
                    }
                }

                pos = piEnd + 2;
                atStart = false;
                continue;
            }

            if (next == '!')
            {
                if (pos + 3 >= len)
                {
                    return isEof;
                }

                if (src.PeekCodeUnit(pos + 2) == '-' && src.PeekCodeUnit(pos + 3) == '-')
                {
                    int commentEnd = FindCommentEnd(src, pos + 4);
                    if (commentEnd < 0)
                    {
                        return isEof;
                    }

                    pos = commentEnd + 3;
                    atStart = false;
                    continue;
                }

                if (pos + 9 >= len)
                {
                    return isEof;
                }

                if (!MatchesAscii(src, pos + 2, "DOCTYPE") || !IsXmlSpace(src.PeekCodeUnit(pos + 9)))
                {
                    return true;
                }

                if (seenDoctype)
                {
                    return true;
                }

                pos += 9;
                while (pos < len && IsXmlSpace(src.PeekCodeUnit(pos)))
                {
                    pos++;
                }

                // Read DOCTYPE root name.
                int nameStart = pos;
                while (pos < len && !IsXmlSpace(src.PeekCodeUnit(pos)) && src.PeekCodeUnit(pos) is not ('[' or '>' or '<'))
                {
                    pos++;
                }

                if (pos >= len)
                {
                    return isEof;
                }

                if (pos == nameStart)
                {
                    return true;
                }

                while (pos < len && IsXmlSpace(src.PeekCodeUnit(pos)))
                {
                    pos++;
                }

                if (pos >= len)
                {
                    return isEof;
                }

                bool hasExternalId = false;
                int extIdStart = pos;
                int extIdEnd = pos;
                string? publicId = null;
                char publicQuote = '"';
                string? systemId = null;
                char systemQuote = '"';

                int ch = src.PeekCodeUnit(pos);
                if (ch is not ('[' or '>'))
                {
                    if (pos + 6 > len)
                    {
                        return isEof;
                    }

                    if (MatchesAscii(src, pos, "SYSTEM"))
                    {
                        hasExternalId = true;
                        pos += 6;
                        if (!SkipRequiredSpace(src, ref pos, isEof, out bool wait))
                        {
                            return !wait;
                        }

                        if (!ReadQuoted(src, ref pos, isEof, out systemId, out systemQuote, out bool waitQ))
                        {
                            return !waitQ;
                        }

                        extIdEnd = pos;
                    }
                    else if (MatchesAscii(src, pos, "PUBLIC"))
                    {
                        hasExternalId = true;
                        pos += 6;
                        if (!SkipRequiredSpace(src, ref pos, isEof, out bool wait1))
                        {
                            return !wait1;
                        }

                        if (!ReadQuoted(src, ref pos, isEof, out publicId, out publicQuote, out bool waitQ1))
                        {
                            return !waitQ1;
                        }

                        if (!SkipRequiredSpace(src, ref pos, isEof, out bool wait2))
                        {
                            return !wait2;
                        }

                        if (!ReadQuoted(src, ref pos, isEof, out systemId, out systemQuote, out bool waitQ2))
                        {
                            return !waitQ2;
                        }

                        extIdEnd = pos;
                    }
                    else
                    {
                        return true;
                    }

                    while (pos < len && IsXmlSpace(src.PeekCodeUnit(pos)))
                    {
                        pos++;
                    }

                    if (pos >= len)
                    {
                        return isEof;
                    }

                    ch = src.PeekCodeUnit(pos);
                }

                if (ch == '[')
                {
                    if (!allowInternalSubset)
                    {
                        throw new XmlProcessingException(
                            "Internal DTD subsets are disabled by DtdInfosetOptions.AllowInternalSubset.",
                            XmlProcessingFailureKind.DtdProhibited);
                    }

                    if (hasNamedEntities && !isStandaloneYes)
                    {
                        if (!hasExternalId)
                        {
                            replaceStart = pos;
                            replaceEnd = pos;
                            replacementText = " SYSTEM \"" + NamedEntityAugmentingResolver.VirtualSubsetUri + "\" ";
                        }
                        else if (wrapCustomExternalDoctype && systemId is not null)
                        {
                            replaceStart = extIdStart;
                            replaceEnd = extIdEnd;
                            replacementText = "SYSTEM \"" + NamedEntityAugmentingResolver.WrappedRootSubsetUri + "\"";
                            wrapped = new ExternalDoctypeInfo(publicId, publicQuote, systemId, systemQuote);
                        }
                    }

                    return true;
                }

                if (ch == '>')
                {
                    if (hasNamedEntities && !isStandaloneYes)
                    {
                        if (!hasExternalId)
                        {
                            replaceStart = pos;
                            replaceEnd = pos;
                            replacementText = " SYSTEM \"" + NamedEntityAugmentingResolver.VirtualSubsetUri + "\"";
                        }
                        else if (wrapCustomExternalDoctype && systemId is not null)
                        {
                            replaceStart = extIdStart;
                            replaceEnd = extIdEnd;
                            replacementText = "SYSTEM \"" + NamedEntityAugmentingResolver.WrappedRootSubsetUri + "\"";
                            wrapped = new ExternalDoctypeInfo(publicId, publicQuote, systemId, systemQuote);
                        }
                    }

                    return true;
                }

                return true;
            }

            // Root element start tag!
            if (seenDoctype || !hasNamedEntities || isStandaloneYes)
            {
                return true;
            }

            int rootNameStart = pos + 1;
            int rootPos = rootNameStart;
            while (rootPos < len && !IsXmlSpace(src.PeekCodeUnit(rootPos)) && src.PeekCodeUnit(rootPos) is not ('/' or '>' or '<'))
            {
                rootPos++;
            }

            if (rootPos >= len)
            {
                return isEof;
            }

            if (rootPos == rootNameStart)
            {
                return true;
            }

            string rootName = src.SliceString(rootNameStart, rootPos - rootNameStart);
            if (!XmlName.IsValidName(rootName.AsSpan()))
            {
                return true;
            }

            replaceStart = ltPos;
            replaceEnd = ltPos;
            replacementText = "<!DOCTYPE " + rootName + " SYSTEM \"" + NamedEntityAugmentingResolver.VirtualSubsetUri + "\">";
            return true;
        }
    }

    private static bool TryScanCoreChars(
        CharUnitSource src,
        bool isEof,
        bool allowInternalSubset,
        bool hasNamedEntities,
        bool wrapCustomExternalDoctype,
        out int replaceStart,
        out int replaceEnd,
        out string? replacementText,
        out bool isStandaloneYes,
        out ExternalDoctypeInfo? wrapped)
    {
        replaceStart = 0;
        replaceEnd = 0;
        replacementText = null;
        isStandaloneYes = false;
        wrapped = null;

        int pos = 0;
        int len = src.Length;
        bool atStart = true;
        bool seenDoctype = false;

        while (true)
        {
            while (pos < len && IsXmlSpace(src.PeekCodeUnit(pos)))
            {
                pos++;
                atStart = false;
            }

            if (pos >= len)
            {
                return isEof;
            }

            if (src.PeekCodeUnit(pos) != '<')
            {
                return true;
            }

            int ltPos = pos;
            if (pos + 1 >= len)
            {
                return isEof;
            }

            int next = src.PeekCodeUnit(pos + 1);
            if (next == '?')
            {
                int piEnd = FindSequence(src, pos + 2, '?', '>');
                if (piEnd < 0)
                {
                    return isEof;
                }

                if (atStart && MatchesXmlDeclPrefix(src, pos + 2))
                {
                    string decl = src.SliceString(pos + 2, piEnd - (pos + 2));
                    if (DeclaresStandaloneYes(decl))
                    {
                        isStandaloneYes = true;
                    }
                }

                pos = piEnd + 2;
                atStart = false;
                continue;
            }

            if (next == '!')
            {
                if (pos + 3 >= len)
                {
                    return isEof;
                }

                if (src.PeekCodeUnit(pos + 2) == '-' && src.PeekCodeUnit(pos + 3) == '-')
                {
                    int commentEnd = FindCommentEnd(src, pos + 4);
                    if (commentEnd < 0)
                    {
                        return isEof;
                    }

                    pos = commentEnd + 3;
                    atStart = false;
                    continue;
                }

                if (pos + 9 >= len)
                {
                    return isEof;
                }

                if (!MatchesAscii(src, pos + 2, "DOCTYPE") || !IsXmlSpace(src.PeekCodeUnit(pos + 9)))
                {
                    return true;
                }

                if (seenDoctype)
                {
                    return true;
                }

                pos += 9;
                while (pos < len && IsXmlSpace(src.PeekCodeUnit(pos)))
                {
                    pos++;
                }

                int nameStart = pos;
                while (pos < len && !IsXmlSpace(src.PeekCodeUnit(pos)) && src.PeekCodeUnit(pos) is not ('[' or '>' or '<'))
                {
                    pos++;
                }

                if (pos >= len)
                {
                    return isEof;
                }

                if (pos == nameStart)
                {
                    return true;
                }

                while (pos < len && IsXmlSpace(src.PeekCodeUnit(pos)))
                {
                    pos++;
                }

                if (pos >= len)
                {
                    return isEof;
                }

                bool hasExternalId = false;
                int extIdStart = pos;
                int extIdEnd = pos;
                string? publicId = null;
                char publicQuote = '"';
                string? systemId = null;
                char systemQuote = '"';

                int ch = src.PeekCodeUnit(pos);
                if (ch is not ('[' or '>'))
                {
                    if (pos + 6 > len)
                    {
                        return isEof;
                    }

                    if (MatchesAscii(src, pos, "SYSTEM"))
                    {
                        hasExternalId = true;
                        pos += 6;
                        if (!SkipRequiredSpace(src, ref pos, isEof, out bool wait))
                        {
                            return !wait;
                        }

                        if (!ReadQuoted(src, ref pos, isEof, out systemId, out systemQuote, out bool waitQ))
                        {
                            return !waitQ;
                        }

                        extIdEnd = pos;
                    }
                    else if (MatchesAscii(src, pos, "PUBLIC"))
                    {
                        hasExternalId = true;
                        pos += 6;
                        if (!SkipRequiredSpace(src, ref pos, isEof, out bool wait1))
                        {
                            return !wait1;
                        }

                        if (!ReadQuoted(src, ref pos, isEof, out publicId, out publicQuote, out bool waitQ1))
                        {
                            return !waitQ1;
                        }

                        if (!SkipRequiredSpace(src, ref pos, isEof, out bool wait2))
                        {
                            return !wait2;
                        }

                        if (!ReadQuoted(src, ref pos, isEof, out systemId, out systemQuote, out bool waitQ2))
                        {
                            return !waitQ2;
                        }

                        extIdEnd = pos;
                    }
                    else
                    {
                        return true;
                    }

                    while (pos < len && IsXmlSpace(src.PeekCodeUnit(pos)))
                    {
                        pos++;
                    }

                    if (pos >= len)
                    {
                        return isEof;
                    }

                    ch = src.PeekCodeUnit(pos);
                }

                if (ch == '[')
                {
                    if (!allowInternalSubset)
                    {
                        throw new XmlProcessingException(
                            "Internal DTD subsets are disabled by DtdInfosetOptions.AllowInternalSubset.",
                            XmlProcessingFailureKind.DtdProhibited);
                    }

                    if (hasNamedEntities && !isStandaloneYes)
                    {
                        if (!hasExternalId)
                        {
                            replaceStart = pos;
                            replaceEnd = pos;
                            replacementText = " SYSTEM \"" + NamedEntityAugmentingResolver.VirtualSubsetUri + "\" ";
                        }
                        else if (wrapCustomExternalDoctype && systemId is not null)
                        {
                            replaceStart = extIdStart;
                            replaceEnd = extIdEnd;
                            replacementText = "SYSTEM \"" + NamedEntityAugmentingResolver.WrappedRootSubsetUri + "\"";
                            wrapped = new ExternalDoctypeInfo(publicId, publicQuote, systemId, systemQuote);
                        }
                    }

                    return true;
                }

                if (ch == '>')
                {
                    if (hasNamedEntities && !isStandaloneYes)
                    {
                        if (!hasExternalId)
                        {
                            replaceStart = pos;
                            replaceEnd = pos;
                            replacementText = " SYSTEM \"" + NamedEntityAugmentingResolver.VirtualSubsetUri + "\"";
                        }
                        else if (wrapCustomExternalDoctype && systemId is not null)
                        {
                            replaceStart = extIdStart;
                            replaceEnd = extIdEnd;
                            replacementText = "SYSTEM \"" + NamedEntityAugmentingResolver.WrappedRootSubsetUri + "\"";
                            wrapped = new ExternalDoctypeInfo(publicId, publicQuote, systemId, systemQuote);
                        }
                    }

                    return true;
                }

                return true;
            }

            if (seenDoctype || !hasNamedEntities || isStandaloneYes)
            {
                return true;
            }

            int rootNameStart = pos + 1;
            int rootPos = rootNameStart;
            while (rootPos < len && !IsXmlSpace(src.PeekCodeUnit(rootPos)) && src.PeekCodeUnit(rootPos) is not ('/' or '>' or '<'))
            {
                rootPos++;
            }

            if (rootPos >= len)
            {
                return isEof;
            }

            if (rootPos == rootNameStart)
            {
                return true;
            }

            string rootName = src.SliceString(rootNameStart, rootPos - rootNameStart);
            if (!XmlName.IsValidName(rootName.AsSpan()))
            {
                return true;
            }

            replaceStart = ltPos;
            replaceEnd = ltPos;
            replacementText = "<!DOCTYPE " + rootName + " SYSTEM \"" + NamedEntityAugmentingResolver.VirtualSubsetUri + "\">";
            return true;
        }
    }

    private static bool IsXmlSpace(int c) => c is ' ' or '\t' or '\r' or '\n';

    private static bool MatchesAscii(ByteUnitSource src, int pos, string ascii)
    {
        if (pos + ascii.Length > src.Length)
        {
            return false;
        }

        for (int i = 0; i < ascii.Length; i++)
        {
            if (src.PeekCodeUnit(pos + i) != ascii[i])
            {
                return false;
            }
        }

        return true;
    }

    private static bool MatchesAscii(CharUnitSource src, int pos, string ascii)
    {
        if (pos + ascii.Length > src.Length)
        {
            return false;
        }

        for (int i = 0; i < ascii.Length; i++)
        {
            if (src.PeekCodeUnit(pos + i) != ascii[i])
            {
                return false;
            }
        }

        return true;
    }

    private static bool MatchesXmlDeclPrefix(ByteUnitSource src, int pos) =>
        pos + 4 <= src.Length && MatchesAscii(src, pos, "xml") && IsXmlSpace(src.PeekCodeUnit(pos + 3));

    private static bool MatchesXmlDeclPrefix(CharUnitSource src, int pos) =>
        pos + 4 <= src.Length && MatchesAscii(src, pos, "xml") && IsXmlSpace(src.PeekCodeUnit(pos + 3));

    private static int FindSequence(ByteUnitSource src, int pos, char a, char b)
    {
        for (int i = pos; i + 1 < src.Length; i++)
        {
            if (src.PeekCodeUnit(i) == a && src.PeekCodeUnit(i + 1) == b)
            {
                return i;
            }
        }

        return -1;
    }

    private static int FindSequence(CharUnitSource src, int pos, char a, char b)
    {
        for (int i = pos; i + 1 < src.Length; i++)
        {
            if (src.PeekCodeUnit(i) == a && src.PeekCodeUnit(i + 1) == b)
            {
                return i;
            }
        }

        return -1;
    }

    private static int FindCommentEnd(ByteUnitSource src, int pos)
    {
        for (int i = pos; i + 2 < src.Length; i++)
        {
            if (src.PeekCodeUnit(i) == '-' && src.PeekCodeUnit(i + 1) == '-' && src.PeekCodeUnit(i + 2) == '>')
            {
                return i;
            }
        }

        return -1;
    }

    private static int FindCommentEnd(CharUnitSource src, int pos)
    {
        for (int i = pos; i + 2 < src.Length; i++)
        {
            if (src.PeekCodeUnit(i) == '-' && src.PeekCodeUnit(i + 1) == '-' && src.PeekCodeUnit(i + 2) == '>')
            {
                return i;
            }
        }

        return -1;
    }

    private static bool SkipRequiredSpace(ByteUnitSource src, ref int pos, bool isEof, out bool needMoreData)
    {
        int start = pos;
        while (pos < src.Length && IsXmlSpace(src.PeekCodeUnit(pos)))
        {
            pos++;
        }

        if (pos >= src.Length)
        {
            needMoreData = !isEof;
            return false;
        }

        needMoreData = false;
        return pos > start;
    }

    private static bool SkipRequiredSpace(CharUnitSource src, ref int pos, bool isEof, out bool needMoreData)
    {
        int start = pos;
        while (pos < src.Length && IsXmlSpace(src.PeekCodeUnit(pos)))
        {
            pos++;
        }

        if (pos >= src.Length)
        {
            needMoreData = !isEof;
            return false;
        }

        needMoreData = false;
        return pos > start;
    }

    private static bool ReadQuoted(ByteUnitSource src, ref int pos, bool isEof, out string? value, out char quote, out bool needMoreData)
    {
        value = null;
        quote = '"';
        if (pos >= src.Length)
        {
            needMoreData = !isEof;
            return false;
        }

        int q = src.PeekCodeUnit(pos);
        if (q is not ('"' or '\''))
        {
            needMoreData = false;
            return false;
        }

        quote = (char)q;
        pos++;
        int start = pos;
        while (pos < src.Length && src.PeekCodeUnit(pos) != q)
        {
            pos++;
        }

        if (pos >= src.Length)
        {
            needMoreData = !isEof;
            return false;
        }

        value = src.SliceString(start, pos - start);
        pos++;
        needMoreData = false;
        return true;
    }

    private static bool ReadQuoted(CharUnitSource src, ref int pos, bool isEof, out string? value, out char quote, out bool needMoreData)
    {
        value = null;
        quote = '"';
        if (pos >= src.Length)
        {
            needMoreData = !isEof;
            return false;
        }

        int q = src.PeekCodeUnit(pos);
        if (q is not ('"' or '\''))
        {
            needMoreData = false;
            return false;
        }

        quote = (char)q;
        pos++;
        int start = pos;
        while (pos < src.Length && src.PeekCodeUnit(pos) != q)
        {
            pos++;
        }

        if (pos >= src.Length)
        {
            needMoreData = !isEof;
            return false;
        }

        value = src.SliceString(start, pos - start);
        pos++;
        needMoreData = false;
        return true;
    }

    private static bool DeclaresStandaloneYes(string xmlDeclBody)
    {
        ReadOnlySpan<char> span = xmlDeclBody.AsSpan();
        int idx = span.IndexOf("standalone".AsSpan(), StringComparison.Ordinal);
        if (idx < 0 || (idx > 0 && !IsXmlSpace(span[idx - 1])))
        {
            return false;
        }

        int pos = idx + "standalone".Length;
        while (pos < span.Length && IsXmlSpace(span[pos]))
        {
            pos++;
        }

        if (pos >= span.Length || span[pos] != '=')
        {
            return false;
        }

        pos++;
        while (pos < span.Length && IsXmlSpace(span[pos]))
        {
            pos++;
        }

        if (pos >= span.Length || span[pos] is not ('"' or '\''))
        {
            return false;
        }

        char quote = span[pos++];
        int valueStart = pos;
        while (pos < span.Length && span[pos] != quote)
        {
            pos++;
        }

        if (pos >= span.Length)
        {
            return false;
        }

        return span[valueStart..pos].SequenceEqual("yes".AsSpan());
    }

    private sealed class PrefixChainTextReader(char[] prefix, int prefixLength, TextReader tail, bool pooled, ArrayPool<char>? charPool = null) : TextReader
    {
        private char[]? _prefix = prefix;
        private int _prefixOffset;

        private char[] GetPrefixOrThrow() =>
            Volatile.Read(ref _prefix) ?? throw new ObjectDisposedException(nameof(PrefixChainTextReader));

        public override int Peek()
        {
            char[] buf = GetPrefixOrThrow();
            if (_prefixOffset < prefixLength)
            {
                return buf[_prefixOffset];
            }

            return tail.Peek();
        }

        public override int Read()
        {
            char[] buf = GetPrefixOrThrow();
            if (_prefixOffset < prefixLength)
            {
                return buf[_prefixOffset++];
            }

            return tail.Read();
        }

        public override int Read(char[] buffer, int index, int count) => Read(buffer.AsSpan(index, count));

        public override int Read(Span<char> buffer)
        {
            char[] buf = GetPrefixOrThrow();
            if (_prefixOffset < prefixLength)
            {
                int copy = Math.Min(buffer.Length, prefixLength - _prefixOffset);
                buf.AsSpan(_prefixOffset, copy).CopyTo(buffer);
                _prefixOffset += copy;
                return copy;
            }

            return tail.Read(buffer);
        }

        public override async Task<int> ReadAsync(char[] buffer, int index, int count) =>
            await ReadAsync(buffer.AsMemory(index, count)).ConfigureAwait(false);

        public override ValueTask<int> ReadAsync(Memory<char> buffer, CancellationToken cancellationToken = default)
        {
            if (cancellationToken.IsCancellationRequested)
                return ValueTask.FromCanceled<int>(cancellationToken);

            char[] buf = GetPrefixOrThrow();
            if (_prefixOffset < prefixLength)
            {
                int copy = Math.Min(buffer.Length, prefixLength - _prefixOffset);
                buf.AsSpan(_prefixOffset, copy).CopyTo(buffer.Span);
                _prefixOffset += copy;
                return new ValueTask<int>(copy);
            }

            return tail.ReadAsync(buffer, cancellationToken);
        }

        protected override void Dispose(bool disposing)
        {
            char[]? arr = Interlocked.Exchange(ref _prefix, null);
            if (arr is not null)
            {
                if (pooled)
                {
                    ZeroingArrayPool.Return(arr, charPool ?? ArrayPool<char>.Shared);
                }
                else if (arr.Length > 0)
                {
                    CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(arr.AsSpan()));
                }
            }

            base.Dispose(disposing);
        }
    }
}
