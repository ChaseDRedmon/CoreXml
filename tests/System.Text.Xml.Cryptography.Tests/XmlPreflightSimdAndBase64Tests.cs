using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Xml.Cryptography;
using Xunit;

namespace System.Text.Xml.Cryptography.Tests;

public sealed class XmlPreflightSimdAndBase64Tests
{
    private static long ReferenceCanonicalTextBytes(ReadOnlySpan<byte> utf8)
    {
        long total = 0;
        for (int i = 0; i < utf8.Length; i++)
        {
            total += utf8[i] switch
            {
                (byte)'&' => 5,
                (byte)'<' or (byte)'>' => 4,
                (byte)'\r' => 5,
                _ => 1,
            };
        }
        return total;
    }

    private static long ReferenceCanonicalAttrBytes(ReadOnlySpan<byte> utf8)
    {
        long total = 0;
        for (int i = 0; i < utf8.Length; i++)
        {
            total += utf8[i] switch
            {
                (byte)'"' => 6,
                (byte)'&' => 5,
                (byte)'<' => 4,
                (byte)'\t' or (byte)'\n' or (byte)'\r' => 5,
                _ => 1,
            };
        }
        return total;
    }

    [Fact]
    public void XmlPreflightSimd_AllLengths0To257_MatchesReferenceForAsciiAndEscapes()
    {
        byte[] alphabet = "abc&<>\" \t\n\rXYZ0123456789"u8.ToArray();
        var rng = new Random(2203);

        for (int len = 0; len <= 257; len++)
        {
            byte[] buf = new byte[len];
            for (int i = 0; i < len; i++)
                buf[i] = alphabet[rng.Next(alphabet.Length)];

            int expectedChars = Encoding.UTF8.GetCharCount(buf);
            long expectedText = ReferenceCanonicalTextBytes(buf);
            long expectedAttr = ReferenceCanonicalAttrBytes(buf);

            Assert.Equal(expectedChars, XmlPreflightSimd.CountUtf16Chars(buf));

            int textChars = XmlPreflightSimd.CountCharsAndCanonicalTextBytes(buf, out long textCanon);
            Assert.Equal(expectedChars, textChars);
            Assert.Equal(expectedText, textCanon);

            int attrChars = XmlPreflightSimd.CountCharsAndCanonicalAttributeValueBytes(buf, out long attrCanon);
            Assert.Equal(expectedChars, attrChars);
            Assert.Equal(expectedAttr, attrCanon);

            Assert.Equal(expectedAttr, XmlPreflightSimd.CountCanonicalAttributeValueBytes(buf));
        }
    }

    [Fact]
    public void XmlPreflightSimd_SingleSpecialByteAtEveryLanePosition0To128_MatchesReference()
    {
        byte[] specials = [(byte)'&', (byte)'<', (byte)'>', (byte)'"', (byte)'\t', (byte)'\n', (byte)'\r', (byte)'\v', (byte)'\f', (byte)' '];
        byte[] buf = new byte[129];

        foreach (byte special in specials)
        {
            for (int pos = 0; pos < buf.Length; pos++)
            {
                Array.Fill(buf, (byte)'x');
                buf[pos] = special;

                int expectedChars = Encoding.UTF8.GetCharCount(buf);
                long expectedText = ReferenceCanonicalTextBytes(buf);
                long expectedAttr = ReferenceCanonicalAttrBytes(buf);

                Assert.Equal(expectedChars, XmlPreflightSimd.CountUtf16Chars(buf));
                Assert.Equal(expectedChars, XmlPreflightSimd.CountCharsAndCanonicalTextBytes(buf, out long actualText));
                Assert.Equal(expectedText, actualText);
                Assert.Equal(expectedChars, XmlPreflightSimd.CountCharsAndCanonicalAttributeValueBytes(buf, out long actualAttr));
                Assert.Equal(expectedAttr, actualAttr);
                Assert.Equal(expectedAttr, XmlPreflightSimd.CountCanonicalAttributeValueBytes(buf));
            }
        }
    }

    [Fact]
    public void XmlPreflightSimd_MixedUtf8MultiByteAndSurrogatesAcrossVectorBoundaries_MatchesReference()
    {
        // Mix 1-byte ASCII, 2-byte (é, Ω), 3-byte (€, 漢), and 4-byte surrogate pairs (𝄞, 😀) plus XML escape chars.
        string[] tokens = ["a", "&", "<", ">", "\"", "\t", "\n", "\r", "é", "Ω", "€", "漢", "𝄞", "😀"];
        var rng = new Random(220302);

        for (int trial = 0; trial < 80; trial++)
        {
            int tokenCount = trial < 20 ? trial : rng.Next(1, 140);
            var sb = new StringBuilder();
            for (int t = 0; t < tokenCount; t++)
                sb.Append(tokens[rng.Next(tokens.Length)]);

            byte[] utf8 = Encoding.UTF8.GetBytes(sb.ToString());
            int expectedChars = Encoding.UTF8.GetCharCount(utf8);
            long expectedText = ReferenceCanonicalTextBytes(utf8);
            long expectedAttr = ReferenceCanonicalAttrBytes(utf8);

            Assert.Equal(expectedChars, XmlPreflightSimd.CountUtf16Chars(utf8));

            int textChars = XmlPreflightSimd.CountCharsAndCanonicalTextBytes(utf8, out long actualText);
            Assert.Equal(expectedChars, textChars);
            Assert.Equal(expectedText, actualText);

            int attrChars = XmlPreflightSimd.CountCharsAndCanonicalAttributeValueBytes(utf8, out long actualAttr);
            Assert.Equal(expectedChars, attrChars);
            Assert.Equal(expectedAttr, actualAttr);

            Assert.Equal(expectedAttr, XmlPreflightSimd.CountCanonicalAttributeValueBytes(utf8));
        }
    }

    [Fact]
    public void Preflight_LargeMultiLineBase64CipherValue_DecodesAcross4KiBChunksAndRejectsMidPadding()
    {
        // 9000 decoded bytes -> 12000 Base64 chars -> 3 chunked 4096-byte decode iterations in !retainBytes path.
        byte[] payload = new byte[9000];
        for (int i = 0; i < payload.Length; i++) payload[i] = (byte)(i * 31 + 7);
        string wrapped = WrapLines(Convert.ToBase64String(payload), 76);

        string validXml =
            "<xenc:EncryptedData xmlns:xenc=\"http://www.w3.org/2001/04/xmlenc#\">" +
            "<xenc:EncryptionMethod Algorithm=\"http://www.w3.org/2009/xmlenc11#aes256-gcm\"/>" +
            $"<xenc:CipherData><xenc:CipherValue>\n  {wrapped}\r\n\t</xenc:CipherValue></xenc:CipherData>" +
            "</xenc:EncryptedData>";

        XmlSecurityPreflightResult res = XmlSecurityPreflight.Analyze(
            Encoding.UTF8.GetBytes(validXml),
            XmlTargetSelector.WholeDocument,
            encryptionProfile: XmlEncryptionProfile.Aes256GcmRsaOaepSha256V1);

        Assert.Equal(9000, res.DecodedBase64ByteCount);

        // Misplaced '=' right at the end of the first 4096-byte chunk must be rejected as STX_SEC_INVALID_BASE64.
        string rawB64 = Convert.ToBase64String(payload);
        string badB64 = rawB64[..4095] + "=" + rawB64[4096..];
        string badXml =
            "<xenc:EncryptedData xmlns:xenc=\"http://www.w3.org/2001/04/xmlenc#\">" +
            "<xenc:EncryptionMethod Algorithm=\"http://www.w3.org/2009/xmlenc11#aes256-gcm\"/>" +
            $"<xenc:CipherData><xenc:CipherValue>{badB64}</xenc:CipherValue></xenc:CipherData>" +
            "</xenc:EncryptedData>";

        XmlSecurityException ex = Assert.Throws<XmlSecurityException>(() =>
            XmlSecurityPreflight.Analyze(
                Encoding.UTF8.GetBytes(badXml),
                XmlTargetSelector.WholeDocument,
                encryptionProfile: XmlEncryptionProfile.Aes256GcmRsaOaepSha256V1));

        Assert.Equal(XmlSecurityFailureKind.InvalidInput, ex.FailureKind);
        Assert.Equal("STX_SEC_INVALID_BASE64", ex.FailureCode);
    }

    [Fact]
    public void Preflight_WhitespaceHeavyBase64WithinLimit_SucceedsViaBoundedSlowPath()
    {
        // Decoded = 6 bytes, limit = 6 bytes -> maxChars = 8, but raw chunk with whitespace is > 600 bytes.
        string padded = new string(' ', 200) + "AQID" + new string('\n', 200) + "BAUG" + new string('\t', 220);
        string xml =
            "<xenc:EncryptedData xmlns:xenc=\"http://www.w3.org/2001/04/xmlenc#\">" +
            "<xenc:EncryptionMethod Algorithm=\"http://www.w3.org/2009/xmlenc11#aes256-gcm\"/>" +
            $"<xenc:CipherData><xenc:CipherValue>{padded}</xenc:CipherValue></xenc:CipherData>" +
            "</xenc:EncryptedData>";

        var limits = new XmlSecurityLimits { MaxDecodedBase64Bytes = 6 };
        XmlSecurityPreflightResult res = XmlSecurityPreflight.Analyze(
            Encoding.UTF8.GetBytes(xml),
            XmlTargetSelector.WholeDocument,
            encryptionProfile: XmlEncryptionProfile.Aes256GcmRsaOaepSha256V1,
            limits: limits);

        Assert.Equal(6, res.DecodedBase64ByteCount);
    }

    [Fact]
    public void Preflight_OverLimitBase64_PreservesInvalidInputBeforeLimitExceededPrecedence()
    {
        // Limit = 3 bytes -> maxChars = 4. Put a non-ASCII UTF-8 char ('é') inside the first 4 non-ws bytes,
        // followed by extra ASCII bytes exceeding maxChars: must report STX_SEC_INVALID_BASE64 (not LIMIT).
        string invalidBeforeLimit =
            "<xenc:EncryptedData xmlns:xenc=\"http://www.w3.org/2001/04/xmlenc#\">" +
            "<xenc:EncryptionMethod Algorithm=\"http://www.w3.org/2009/xmlenc11#aes256-gcm\"/>" +
            "<xenc:CipherData><xenc:CipherValue>AAéAAAAAAAAA</xenc:CipherValue></xenc:CipherData>" +
            "</xenc:EncryptedData>";

        var limits = new XmlSecurityLimits { MaxDecodedBase64Bytes = 3 };
        XmlSecurityException invalidEx = Assert.Throws<XmlSecurityException>(() =>
            XmlSecurityPreflight.Analyze(
                Encoding.UTF8.GetBytes(invalidBeforeLimit),
                XmlTargetSelector.WholeDocument,
                encryptionProfile: XmlEncryptionProfile.Aes256GcmRsaOaepSha256V1,
                limits: limits));

        Assert.Equal(XmlSecurityFailureKind.InvalidInput, invalidEx.FailureKind);
        Assert.Equal("STX_SEC_INVALID_BASE64", invalidEx.FailureCode);

        // Valid ASCII Base64 exceeding maxChars must report LimitExceeded.
        string overLimit =
            "<xenc:EncryptedData xmlns:xenc=\"http://www.w3.org/2001/04/xmlenc#\">" +
            "<xenc:EncryptionMethod Algorithm=\"http://www.w3.org/2009/xmlenc11#aes256-gcm\"/>" +
            "<xenc:CipherData><xenc:CipherValue>AAAAAAAA</xenc:CipherValue></xenc:CipherData>" +
            "</xenc:EncryptedData>";

        XmlSecurityException limitEx = Assert.Throws<XmlSecurityException>(() =>
            XmlSecurityPreflight.Analyze(
                Encoding.UTF8.GetBytes(overLimit),
                XmlTargetSelector.WholeDocument,
                encryptionProfile: XmlEncryptionProfile.Aes256GcmRsaOaepSha256V1,
                limits: limits));

        Assert.Equal(XmlSecurityFailureKind.LimitExceeded, limitEx.FailureKind);
        Assert.Equal("STX_SEC_LIMIT_BASE64", limitEx.FailureCode);
    }

    [Fact]
    public void IncrementalBase64Hasher_PaddingAt4096ByteBoundary_AllowsTrailingWhitespaceAndRejectsTrailingData()
    {
        // 3071 raw bytes -> 4096 Base64 chars ending in '=' (fills QuartetBufferSize exactly with padding!).
        byte[] raw = new byte[3071];
        for (int i = 0; i < raw.Length; i++) raw[i] = (byte)(i & 0xFF);
        string b64 = Convert.ToBase64String(raw);
        Assert.Equal(4096, b64.Length);
        Assert.EndsWith("=", b64, StringComparison.Ordinal);

        byte[] expectedHash = SHA256.HashData(raw);

        // Trailing whitespace after boundary padding must succeed.
        using (var inc = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
        using (var hasher = new IncrementalBase64Hasher(inc, captureWriter: null, maxDecodedBytes: 4096))
        {
            hasher.Append(Encoding.UTF8.GetBytes(b64 + " \t\r\n  "));
            hasher.Complete();
            Assert.Equal(3071, hasher.DecodedByteCount);
            Assert.Equal(expectedHash, inc.GetHashAndReset());
        }

        // Trailing non-whitespace after boundary padding must fail closed.
        using (var inc = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
        using (var hasher = new IncrementalBase64Hasher(inc, captureWriter: null, maxDecodedBytes: 8192))
        {
            XmlSecurityException ex = Assert.Throws<XmlSecurityException>(() =>
                hasher.Append(Encoding.UTF8.GetBytes(b64 + "\r\nAAAA")));
            Assert.Equal(XmlSecurityFailureKind.InvalidInput, ex.FailureKind);
            Assert.Equal("STX_SEC_INVALID_BASE64", ex.FailureCode);
        }
    }

    [Fact]
    public void Preflight_MultiByteTextAndAttributes_ReportsExactDecodedCharCountAndCanonicalLimits()
    {
        string text = string.Concat(Enumerable.Repeat("aé€𝄞&<>\"", 20)); // > 128 UTF-8 bytes
        string attr = string.Concat(Enumerable.Repeat("xé€𝄞\t\n\r\"&<", 12));
        string xml = $"<Root a=\"{EscapeAttr(attr)}\">{EscapeText(text)}</Root>";
        byte[] utf8 = Encoding.UTF8.GetBytes(xml);

        XmlSecurityPreflightResult res = XmlSecurityPreflight.Analyze(utf8, XmlTargetSelector.WholeDocument);
        Assert.Equal(attr.Length + text.Length, res.DecodedCharacterCount);
    }

    [Fact]
    public void XmlPreflightSimd_AndXmlEncodingCountUtf16Chars_RespectGuardPagesAndMatchScalarParityUpTo4096()
    {
        using var buf = GuardPageBuffer.Create();

        // Guard-page boundary check across lengths 0..136 for mixed ASCII, escapes, and 1/2/3/4-byte UTF-8.
        ReadOnlySpan<byte> pattern = "a&<>\r\n\t\"é€😀Ω漢𝄞"u8;
        byte[] mixedSource = new byte[136 + pattern.Length];
        for (int pos = 0; pos < 136; pos += pattern.Length)
            pattern.CopyTo(mixedSource.AsSpan(pos));

        for (int len = 0; len <= 136; len++)
        {
            // Trim to a valid UTF-8 scalar boundary.
            int validLen = len;
            while (validLen > 0 && (mixedSource[validLen - 1] & 0xC0) == 0x80)
                validLen--;
            if (validLen > 0 && mixedSource[validLen - 1] >= 0xC0)
                validLen--;

            Span<byte> trailing = buf.TrailingSpan(validLen);
            mixedSource.AsSpan(0, validLen).CopyTo(trailing);

            int expectedChars = Encoding.UTF8.GetCharCount(trailing);
            long expectedText = ReferenceCanonicalTextBytes(trailing);
            long expectedAttr = ReferenceCanonicalAttrBytes(trailing);

            Assert.Equal(expectedChars, XmlEncoding.CountUtf16Chars(trailing));
            Assert.Equal(expectedChars, XmlPreflightSimd.CountUtf16Chars(trailing));
            Assert.Equal(expectedChars, XmlPreflightSimd.CountCharsAndCanonicalTextBytes(trailing, out long actualText));
            Assert.Equal(expectedText, actualText);
            Assert.Equal(expectedChars, XmlPreflightSimd.CountCharsAndCanonicalAttributeValueBytes(trailing, out long actualAttr));
            Assert.Equal(expectedAttr, actualAttr);
            Assert.Equal(expectedAttr, XmlPreflightSimd.CountCanonicalAttributeValueBytes(trailing));
        }

        // Scalar parity across lengths 0..4096.
        string[] tokens = ["a", "&", "<", ">", "\"", "\t", "\n", "\r", "é", "Ω", "€", "漢", "𝄞", "😀"];
        var rng = new Random(88203);
        var sb = new StringBuilder();
        while (Encoding.UTF8.GetByteCount(sb.ToString()) < 4120)
            sb.Append(tokens[rng.Next(tokens.Length)]);
        byte[] allMixed = Encoding.UTF8.GetBytes(sb.ToString());

        int testLen = 0;
        while (testLen <= 4096)
        {
            ReadOnlySpan<byte> slice = allMixed.AsSpan(0, testLen);
            int expectedChars = Encoding.UTF8.GetCharCount(slice);
            long expectedText = ReferenceCanonicalTextBytes(slice);
            long expectedAttr = ReferenceCanonicalAttrBytes(slice);

            Assert.Equal(expectedChars, XmlEncoding.CountUtf16Chars(slice));
            Assert.Equal(expectedChars, XmlPreflightSimd.CountUtf16Chars(slice));
            Assert.Equal(expectedChars, XmlPreflightSimd.CountCharsAndCanonicalTextBytes(slice, out long actualText));
            Assert.Equal(expectedText, actualText);
            Assert.Equal(expectedChars, XmlPreflightSimd.CountCharsAndCanonicalAttributeValueBytes(slice, out long actualAttr));
            Assert.Equal(expectedAttr, actualAttr);
            Assert.Equal(expectedAttr, XmlPreflightSimd.CountCanonicalAttributeValueBytes(slice));

            if (testLen == allMixed.Length)
                break;
            int step = allMixed[testLen] switch
            {
                < 0x80 => 1,
                < 0xE0 => 2,
                < 0xF0 => 3,
                _ => 4,
            };
            testLen += step;
        }
    }

    private sealed class GuardPageBuffer : IDisposable
    {
        private readonly nint _baseAddress;
        private readonly int _pageSize;
        private readonly byte[]? _managedFallback;
        private bool _disposed;

        private GuardPageBuffer(nint baseAddress, int pageSize, byte[]? managedFallback)
        {
            _baseAddress = baseAddress;
            _pageSize = pageSize;
            _managedFallback = managedFallback;
        }

        public static GuardPageBuffer Create()
        {
            int pageSize = Environment.SystemPageSize;
            nuint totalBytes = (nuint)(pageSize * 3);

            if (OperatingSystem.IsLinux())
            {
                const int PROT_NONE = 0x0;
                const int PROT_READ = 0x1;
                const int PROT_WRITE = 0x2;
                const int MAP_PRIVATE = 0x02;
                const int MAP_ANONYMOUS = 0x20;
                nint mem = Mmap(0, totalBytes, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
                if (mem == -1)
                    throw new InvalidOperationException($"mmap failed with errno {Marshal.GetLastPInvokeError()}.");

                if (Mprotect(mem, (nuint)pageSize, PROT_NONE) != 0 ||
                    Mprotect(mem + (nint)(pageSize * 2), (nuint)pageSize, PROT_NONE) != 0)
                {
                    int err = Marshal.GetLastPInvokeError();
                    _ = Munmap(mem, totalBytes);
                    throw new InvalidOperationException($"mprotect failed with errno {err}.");
                }

                return new GuardPageBuffer(mem, pageSize, managedFallback: null);
            }

            if (OperatingSystem.IsWindows())
            {
                const uint MEM_COMMIT = 0x1000;
                const uint MEM_RESERVE = 0x2000;
                const uint PAGE_NOACCESS = 0x01;
                const uint PAGE_READWRITE = 0x04;
                nint mem = VirtualAlloc(0, totalBytes, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
                if (mem == 0)
                    throw new InvalidOperationException($"VirtualAlloc failed with error {Marshal.GetLastPInvokeError()}.");

                if (!VirtualProtect(mem, (nuint)pageSize, PAGE_NOACCESS, out _) ||
                    !VirtualProtect(mem + (nint)(pageSize * 2), (nuint)pageSize, PAGE_NOACCESS, out _))
                {
                    int err = Marshal.GetLastPInvokeError();
                    _ = VirtualFree(mem, 0, 0x8000);
                    throw new InvalidOperationException($"VirtualProtect failed with error {err}.");
                }

                return new GuardPageBuffer(mem, pageSize, managedFallback: null);
            }

            return new GuardPageBuffer(0, pageSize, new byte[pageSize]);
        }

        public Span<byte> TrailingSpan(int byteLength)
        {
            if ((uint)byteLength > (uint)_pageSize)
                throw new ArgumentOutOfRangeException(nameof(byteLength));

            if (byteLength == 0)
                return Span<byte>.Empty;

            if (_managedFallback is not null)
                return _managedFallback.AsSpan(_pageSize - byteLength, byteLength);

            nint addr = _baseAddress + (_pageSize * 2) - byteLength;
            ref byte start = ref Unsafe.AddByteOffset(ref Unsafe.NullRef<byte>(), addr);
            return MemoryMarshal.CreateSpan(ref start, byteLength);
        }

        public void Dispose()
        {
            if (_disposed || _baseAddress == 0)
                return;
            _disposed = true;

            if (OperatingSystem.IsLinux())
                _ = Munmap(_baseAddress, (nuint)(_pageSize * 3));
            else if (OperatingSystem.IsWindows())
                _ = VirtualFree(_baseAddress, 0, 0x8000);
        }
    }

#pragma warning disable SYSLIB1054 // System.Text.Xml.Cryptography.Tests does not enable AllowUnsafeBlocks for LibraryImport source generation.
    [DllImport("libc", EntryPoint = "mmap", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern nint Mmap(nint addr, nuint length, int prot, int flags, int fd, nint offset);

    [DllImport("libc", EntryPoint = "mprotect", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern int Mprotect(nint addr, nuint len, int prot);

    [DllImport("libc", EntryPoint = "munmap", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern int Munmap(nint addr, nuint length);

    [DllImport("kernel32.dll", EntryPoint = "VirtualAlloc", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint VirtualAlloc(nint lpAddress, nuint dwSize, uint flAllocationType, uint flProtect);

    [DllImport("kernel32.dll", EntryPoint = "VirtualProtect", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool VirtualProtect(nint lpAddress, nuint dwSize, uint flNewProtect, out uint lpflOldProtect);

    [DllImport("kernel32.dll", EntryPoint = "VirtualFree", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool VirtualFree(nint lpAddress, nuint dwSize, uint dwFreeType);
#pragma warning restore SYSLIB1054

    private static string WrapLines(string s, int width)
    {
        var sb = new StringBuilder(s.Length + (s.Length / width) * 2);
        for (int i = 0; i < s.Length; i += width)
        {
            if (i > 0) sb.Append("\r\n");
            sb.Append(s, i, Math.Min(width, s.Length - i));
        }
        return sb.ToString();
    }

    private static string EscapeAttr(string s) =>
        s.Replace("&", "&amp;", StringComparison.Ordinal)
         .Replace("<", "&lt;", StringComparison.Ordinal)
         .Replace("\"", "&quot;", StringComparison.Ordinal)
         .Replace("\t", "&#x9;", StringComparison.Ordinal)
         .Replace("\n", "&#xA;", StringComparison.Ordinal)
         .Replace("\r", "&#xD;", StringComparison.Ordinal);

    private static string EscapeText(string s) =>
        s.Replace("&", "&amp;", StringComparison.Ordinal)
         .Replace("<", "&lt;", StringComparison.Ordinal)
         .Replace(">", "&gt;", StringComparison.Ordinal);
}
