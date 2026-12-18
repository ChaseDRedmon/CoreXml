using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal;
using System.Text.Xml.Internal.Reader;
using Xunit;

namespace SystemTextXml.Tests;

/// <summary>
/// OS guard-page boundary tests (P25.9 / #810) verifying that every retained SIMD kernel using
/// <c>LoadUnsafe</c> / <c>StoreUnsafe</c> (and reverse scans) never reads or writes a single byte
/// before the start or past the end of its input/output spans across lengths <c>0..136</c>.
/// </summary>
public sealed partial class SimdGuardPageTests
{
    private const int MaxLength = 136;

    [Fact]
    public void GuardPageAllocator_IsActiveOnLinuxAndWindows()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows())
            return;

        using var buffer = GuardPageBuffer.Create();
        Span<byte> trailing = buffer.TrailingSpan<byte>(64);
        trailing.Fill(0x5A);
        Assert.Equal(0x5A, trailing[0]);
        Assert.Equal(0x5A, trailing[^1]);

        Span<byte> leading = buffer.LeadingSpan<byte>(64);
        leading.Fill(0xA5);
        Assert.Equal(0xA5, leading[0]);
        Assert.Equal(0xA5, leading[^1]);
    }

    [Fact]
    public void XmlByteScan_HasNoForbiddenXmlBytes_AndReverseLastIndexOfNonSpace_RespectGuardPages()
    {
        using var buffer = GuardPageBuffer.Create();

        for (int len = 0; len <= MaxLength; len++)
        {
            // Forward scan with trailing guard page: all valid ASCII.
            Span<byte> trailing = buffer.TrailingSpan<byte>(len);
            trailing.Fill((byte)'a');
            Assert.True(XmlByteScan.HasNoForbiddenXmlBytes(trailing));

            // Forbidden control byte at final lane.
            if (len > 0)
            {
                trailing[len - 1] = 0x0B;
                Assert.False(XmlByteScan.HasNoForbiddenXmlBytes(trailing));
                trailing[len - 1] = (byte)'a';
            }

            // Forbidden EF BF BE / EF BF BF at the exact tail boundary.
            if (len >= 3)
            {
                trailing[len - 3] = 0xEF;
                trailing[len - 2] = 0xBF;
                trailing[len - 1] = 0xBE;
                Assert.False(XmlByteScan.HasNoForbiddenXmlBytes(trailing));

                trailing[len - 1] = 0xBF;
                Assert.False(XmlByteScan.HasNoForbiddenXmlBytes(trailing));

                trailing[len - 1] = 0xBD; // U+FFFD is legal
                Assert.True(XmlByteScan.HasNoForbiddenXmlBytes(trailing));
            }

            // Reverse scan with leading guard page (inaccessible page immediately before index 0).
            Span<byte> leading = buffer.LeadingSpan<byte>(len);
            leading.Fill((byte)' ');
            Assert.Equal(-1, XmlByteScan.LastIndexOfNonSpace(leading));
            if (len > 0)
            {
                leading[0] = (byte)'X';
                Assert.Equal(0, XmlByteScan.LastIndexOfNonSpace(leading));
            }
        }
    }

    [Fact]
    public void XmlCharacterScan_ValidPrefixLength_AndCountCrLf_RespectGuardPages()
    {
        using var buffer = GuardPageBuffer.Create();

        for (int len = 0; len <= MaxLength; len++)
        {
            Span<char> trailing = buffer.TrailingSpan<char>(len);
            trailing.Fill('x');
            int validLen = XmlCharacterScan.ValidPrefixLength(trailing);
            if (Vector128.IsHardwareAccelerated || Vector64.IsHardwareAccelerated)
                Assert.Equal(len, validLen);
            else
                Assert.Equal(0, validLen);

            // Trailing high surrogate at the very last element must not over-read.
            if (len > 0)
            {
                trailing[len - 1] = '\uD800';
                int prefix = XmlCharacterScan.ValidPrefixLength(trailing);
                Assert.True(prefix <= len - 1);
                trailing[len - 1] = 'x';

                // Leading '\t' (< 0x20) forces IndexOfAnyExceptInRange to return 0 so len >= 64
                // actually executes the Vector512/256/128/64.LoadUnsafe loop across the full span.
                trailing[0] = '\t';
                int tabValidLen = XmlCharacterScan.ValidPrefixLength(trailing);
                if (Vector128.IsHardwareAccelerated || Vector64.IsHardwareAccelerated)
                    Assert.Equal(len, tabValidLen);
                else
                    Assert.Equal(0, tabValidLen);

                if (len >= 2)
                {
                    trailing[len - 1] = '\uD800';
                    int tabPrefix = XmlCharacterScan.ValidPrefixLength(trailing);
                    Assert.True(tabPrefix <= len - 1);
                    trailing[len - 1] = 'x';
                }
                trailing[0] = 'x';
            }

            // Alternating CR/LF pairs across every vector boundary.
            int expectedCrLf = 0;
            for (int i = 0; i < len; i++)
            {
                trailing[i] = (i & 1) == 0 ? '\r' : '\n';
                if ((i & 1) == 1)
                    expectedCrLf++;
            }
            Assert.Equal(expectedCrLf, XmlCharacterScan.CountCrLf(trailing));

            // Leading guard page check as well.
            Span<char> leading = buffer.LeadingSpan<char>(len);
            trailing.CopyTo(leading);
            Assert.Equal(expectedCrLf, XmlCharacterScan.CountCrLf(leading));
        }
    }

    [Fact]
    public void XmlBase64Whitespace_AllKernels_RespectGuardPages()
    {
        using var srcBuf = GuardPageBuffer.Create();
        using var dstBuf = GuardPageBuffer.Create();

        for (int len = 0; len <= MaxLength; len++)
        {
            Span<byte> src = srcBuf.TrailingSpan<byte>(len);
            Span<byte> dst = dstBuf.TrailingSpan<byte>(len);

            // All Base64 characters (no markup, no whitespace).
            src.Fill((byte)'A');
            Assert.Equal(-1, XmlBase64Whitespace.FindMarkup(src, out int firstSpecial));
            Assert.Equal(-1, firstSpecial);
            Assert.Equal(0, XmlBase64Whitespace.WhitespaceCount(src));
            Assert.Equal(len, XmlBase64Whitespace.RemoveSpacing(src, dst));
            Assert.True(src.SequenceEqual(dst));

            // Mix of XML whitespace every 5th byte + '<' at final byte for FindMarkup.
            int expectedSpaces = 0;
            for (int i = 0; i < len; i++)
            {
                if (i % 5 == 0)
                {
                    src[i] = (i % 15) switch
                    {
                        0 => (byte)' ',
                        5 => (byte)'\n',
                        _ => (byte)'\t',
                    };
                    expectedSpaces++;
                }
                else
                {
                    src[i] = (byte)'B';
                }
            }

            Assert.Equal(expectedSpaces, XmlBase64Whitespace.WhitespaceCount(src));
            int written = XmlBase64Whitespace.RemoveSpacing(src, dst);
            Assert.Equal(len - expectedSpaces, written);
            for (int i = 0; i < written; i++)
                Assert.Equal((byte)'B', dst[i]);

            // In-place compaction against trailing guard page.
            int inPlaceWritten = XmlBase64Whitespace.RemoveSpacing(src, src);
            Assert.Equal(len - expectedSpaces, inPlaceWritten);

            // Markup terminator '<' at final byte (exercises 2x-unrolled + overlapping tail).
            src.Fill((byte)'C');
            if (len > 0)
            {
                src[len - 1] = (byte)'<';
                Assert.Equal(len - 1, XmlBase64Whitespace.FindMarkup(src, out int fs));
                Assert.Equal(-1, fs);
            }
        }
    }

    [Fact]
    public void XmlAsciiWrite_TextAndAttribute_RespectGuardPages()
    {
        using var srcBuf = GuardPageBuffer.Create();
        using var dstBuf = GuardPageBuffer.Create();

        for (int len = 0; len <= MaxLength; len++)
        {
            Span<char> src = srcBuf.TrailingSpan<char>(len);
            Span<byte> dst = dstBuf.TrailingSpan<byte>(len);

            for (int i = 0; i < len; i++)
                src[i] = (char)('a' + (i % 26));

            int expected = len < 16 ? 0 : len;
            int textWritten = XmlAsciiWrite.ValidateAndNarrowPlainText(src, dst);
            Assert.Equal(expected, textWritten);
            for (int i = 0; i < textWritten; i++)
                Assert.Equal((byte)src[i], dst[i]);

            int attrWritten = XmlAsciiWrite.ValidateAndNarrowPlainAttribute(src, dst);
            Assert.Equal(expected, attrWritten);
            for (int i = 0; i < attrWritten; i++)
                Assert.Equal((byte)src[i], dst[i]);

            // Escape at final character stops before the escape without over-reading/over-writing.
            if (len >= 16)
            {
                src[len - 1] = '&';
                Assert.Equal(len - 1, XmlAsciiWrite.ValidateAndNarrowPlainText(src, dst));
                src[len - 1] = '"';
                Assert.Equal(len - 1, XmlAsciiWrite.ValidateAndNarrowPlainAttribute(src, dst));
            }
        }
    }

    [Fact]
    public void XmlEscapeScan_AttributeExpansion_AndTrimPlainSuffix_RespectGuardPages()
    {
        using var byteBuf = GuardPageBuffer.Create();
        using var charBuf = GuardPageBuffer.Create();

        for (int len = 0; len <= MaxLength; len++)
        {
            Span<byte> bytes = byteBuf.TrailingSpan<byte>(len);
            Span<char> chars = charBuf.TrailingSpan<char>(len);
            long expectedExtra = 0;
            for (int i = 0; i < len; i++)
            {
                char c = (i % 7) switch
                {
                    0 => '"',
                    2 => '&',
                    4 => '<',
                    6 => '\t',
                    _ => 'z',
                };
                bytes[i] = (byte)c;
                chars[i] = c;
                expectedExtra += c switch
                {
                    '"' => 5,
                    '&' or '\t' => 4,
                    '<' => 3,
                    _ => 0,
                };
            }

            Assert.Equal(expectedExtra, XmlEscapeScan.AttributeExpansion(bytes));
            Assert.Equal(expectedExtra, XmlEscapeScan.AttributeExpansion(chars));

            // Reverse scan against leading guard page.
            Span<byte> leading = byteBuf.LeadingSpan<byte>(len);
            leading.Fill((byte)'a');
            Assert.True(XmlEscapeScan.TrimPlainAttributeSuffix(leading).IsEmpty);
            if (len > 0)
            {
                leading[0] = (byte)'"';
                Assert.Equal(1, XmlEscapeScan.TrimPlainAttributeSuffix(leading).Length);
            }
        }
    }

    [Fact]
    public void XmlUtf8Transcoder_TwoByteAndThreeByte_RespectGuardPages()
    {
        using var srcBuf = GuardPageBuffer.Create();
        using var dstBuf = GuardPageBuffer.Create();

        bool twoAccel = BitConverter.IsLittleEndian && Vector128.IsHardwareAccelerated;
        bool threeAccel = twoAccel && (Ssse3.IsSupported || AdvSimd.Arm64.IsSupported);

        for (int len = 0; len <= MaxLength; len++)
        {
            // 2-byte UTF-8 ('é' = U+00E9 -> C3 A9)
            Span<char> src2 = srcBuf.TrailingSpan<char>(len);
            src2.Fill('é');
            Span<byte> dst2 = dstBuf.TrailingSpan<byte>(len * 2);
            int consumed2 = XmlUtf8Transcoder.EncodeUniformPrefix(src2, dst2, out int written2);
            if (twoAccel && len >= 64)
            {
                Assert.Equal(len, consumed2);
                Assert.Equal(len * 2, written2);
                Assert.Equal(0xC3, dst2[0]);
                Assert.Equal(0xA9, dst2[^1]);
            }
            else
            {
                Assert.Equal(0, consumed2);
                Assert.Equal(0, written2);
            }

            // 3-byte UTF-8 ('漢' = U+6F22 -> E6 BC A2)
            Span<char> src3 = srcBuf.TrailingSpan<char>(len);
            src3.Fill('漢');
            Span<byte> dst3 = dstBuf.TrailingSpan<byte>(len * 3);
            int consumed3 = XmlUtf8Transcoder.EncodeUniformPrefix(src3, dst3, out int written3);
            if (threeAccel && len >= 64)
            {
                Assert.Equal(len, consumed3);
                Assert.Equal(len * 3, written3);
                Assert.Equal(0xE6, dst3[0]);
                Assert.Equal(0xA2, dst3[^1]);
            }
            else
            {
                Assert.Equal(0, consumed3);
                Assert.Equal(0, written3);
            }
        }
    }

    [Fact]
    public void XmlBufferedScan_CountLineBreaks_AndCountText_RespectGuardPages()
    {
        using var buf = GuardPageBuffer.Create();

        for (int len = 0; len <= MaxLength; len++)
        {
            Span<char> trailing = buf.TrailingSpan<char>(len);
            trailing.Fill('m');
            Assert.Equal(len, XmlBufferedScan.CountText(trailing));
            if (len > 0)
            {
                trailing[len - 1] = '<';
                Assert.Equal(len - 1, XmlBufferedScan.CountText(trailing));
            }

            int expectedLines = 0;
            int lastBreak = -1;
            for (int i = 0; i < len; i++)
            {
                if (i % 9 == 0)
                {
                    trailing[i] = '\r';
                    expectedLines++;
                    lastBreak = i;
                }
                else if (i % 9 == 1)
                {
                    trailing[i] = '\n'; // paired with preceding CR
                    lastBreak = i;
                }
                else if (i % 9 == 5)
                {
                    trailing[i] = '\n';
                    expectedLines++;
                    lastBreak = i;
                }
                else
                {
                    trailing[i] = 'a';
                }
            }

            int lines = XmlBufferedScan.CountLineBreaks(trailing, previousCr: false, out int column);
            Assert.Equal(expectedLines, lines);
            Assert.Equal(len - lastBreak, column);
        }
    }

    [Fact]
    public void XmlSingleByteDecoder_Windows1252_AndLatin1_RespectGuardPages()
    {
        using var srcBuf = GuardPageBuffer.Create();
        using var dstBuf = GuardPageBuffer.Create();
        char[] expectedChars = new char[MaxLength];

        for (int len = 0; len <= MaxLength; len++)
        {
            Span<byte> src = srcBuf.TrailingSpan<byte>(len);
            Span<char> dst = dstBuf.TrailingSpan<char>(len);
            for (int i = 0; i < len; i++)
                src[i] = (byte)(0x20 + (i % 0x80)); // covers ASCII + 0x80..0x9F CP1252 specials

            int latinWritten = XmlSingleByteDecoder.Decode(src, dst, windows1252: false);
            Assert.Equal(len, latinWritten);
            for (int i = 0; i < len; i++)
                Assert.Equal((char)src[i], dst[i]);

            int expectedLen = XmlTranscodingReadStream.Windows1252.GetChars(src, expectedChars.AsSpan(0, len));
            int cp1252Written = XmlSingleByteDecoder.Decode(src, dst, windows1252: true);
            Assert.Equal(expectedLen, cp1252Written);
            Assert.True(dst.SequenceEqual(expectedChars.AsSpan(0, len)));
        }
    }

    [Fact]
    public void XmlEncoding_CountUtf16Chars_RespectsGuardPagesAndMatchesUtf8GetCharCount()
    {
        using var buf = GuardPageBuffer.Create();

        // Guard-page boundary check across lengths 0..136 for ASCII and mixed 1/2/3/4-byte UTF-8.
        ReadOnlySpan<byte> pattern = "aé€😀bΩ漢𝄞"u8;
        byte[] mixedSource = new byte[MaxLength + pattern.Length];
        for (int pos = 0; pos < MaxLength; pos += pattern.Length)
            pattern.CopyTo(mixedSource.AsSpan(pos));

        for (int len = 0; len <= MaxLength; len++)
        {
            Span<byte> ascii = buf.TrailingSpan<byte>(len);
            ascii.Fill((byte)'x');
            Assert.Equal(len, XmlEncoding.CountUtf16Chars(ascii));

            // Take a prefix that ends on a valid UTF-8 scalar boundary.
            int validLen = len;
            while (validLen > 0 && (mixedSource[validLen - 1] & 0xC0) == 0x80)
                validLen--;
            if (validLen > 0 && mixedSource[validLen - 1] >= 0xC0)
                validLen--;

            Span<byte> mixed = buf.TrailingSpan<byte>(validLen);
            mixedSource.AsSpan(0, validLen).CopyTo(mixed);
            Assert.Equal(Encoding.UTF8.GetCharCount(mixed), XmlEncoding.CountUtf16Chars(mixed));
        }

        // Scalar parity across lengths 0..4096 (ASCII, 2-byte, 3-byte, 4-byte, and mixed).
        string[] tokens = ["a", "Z", "é", "Ω", "€", "漢", "😀", "𝄞"];
        var rng = new Random(88201);
        var sb = new StringBuilder();
        while (Encoding.UTF8.GetByteCount(sb.ToString()) < 4120)
            sb.Append(tokens[rng.Next(tokens.Length)]);
        byte[] allMixed = Encoding.UTF8.GetBytes(sb.ToString());

        int testLen = 0;
        while (testLen <= 4096)
        {
            ReadOnlySpan<byte> slice = allMixed.AsSpan(0, testLen);
            Assert.Equal(Encoding.UTF8.GetCharCount(slice), XmlEncoding.CountUtf16Chars(slice));

            // Advance to next valid UTF-8 scalar boundary.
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

        byte[] pureAscii = new byte[4097];
        Array.Fill(pureAscii, (byte)'A');
        for (int len = 0; len <= 4096; len += 17)
            Assert.Equal(len, XmlEncoding.CountUtf16Chars(pureAscii.AsSpan(0, len)));
    }

    [Fact]
    public void XmlWhitespace_AndXmlName_AndXml11Validators_MatchScalarParityAcrossBoundaries()
    {
        using var srcBuf = GuardPageBuffer.Create();
        using var dstBuf = GuardPageBuffer.Create();

        // XmlWhitespace.Remove(char) guard-page + scalar parity (including in-place overlap) across 0..136 and up to 4096.
        for (int len = 0; len <= MaxLength; len++)
        {
            Span<char> src = srcBuf.TrailingSpan<char>(len);
            Span<char> dst = dstBuf.TrailingSpan<char>(len);
            var expected = new StringBuilder(len);
            for (int i = 0; i < len; i++)
            {
                char c = (i % 6) switch
                {
                    0 => ' ',
                    2 => '\t',
                    4 => '\r',
                    5 => '\n',
                    _ => (char)('A' + (i % 26)),
                };
                src[i] = c;
                if (c is not (' ' or '\t' or '\r' or '\n'))
                    expected.Append(c);
            }

            int written = XmlWhitespace.Remove(src, dst);
            Assert.Equal(expected.ToString(), new string(dst[..written]));

            int inPlaceWritten = XmlWhitespace.Remove(src, src);
            Assert.Equal(expected.ToString(), new string(src[..inPlaceWritten]));
        }

        // XmlWhitespace.Replace & Remove scalar parity across 0..4096.
        var rng = new Random(88202);
        char[] wsChoices = [' ', '\t', '\r', '\n', 'a', 'b', 'é', '\u00A0'];
        foreach (int len in new[] { 0, 1, 7, 8, 15, 16, 17, 31, 32, 33, 63, 64, 65, 136, 512, 4096 })
        {
            char[] raw = new char[len];
            for (int i = 0; i < len; i++)
                raw[i] = wsChoices[rng.Next(wsChoices.Length)];
            string s = new(raw);

            string expectedReplace = s.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');
            Assert.Equal(expectedReplace, XmlWhitespace.Replace(s));

            string expectedRemove = string.Concat(raw.Where(static c => c is not (' ' or '\t' or '\r' or '\n')));
            char[] remDst = new char[len];
            int remWritten = XmlWhitespace.Remove(s.AsSpan(), remDst);
            Assert.Equal(expectedRemove, new string(remDst, 0, remWritten));
        }

        // XmlName.IsValidName / IsValidNmToken / IsValidXmlChars parity across boundaries up to 4096.
        foreach (int len in new[] { 0, 1, 7, 8, 15, 16, 31, 32, 33, 63, 64, 65, 136, 4096 })
        {
            if (len == 0)
            {
                Assert.False(XmlName.IsValidName(string.Empty));
                Assert.False(XmlName.IsValidNmToken(string.Empty));
                Assert.True(XmlName.IsValidXmlChars(string.Empty, XmlVersion.Xml10));
                Assert.True(XmlName.IsValidXmlChars(string.Empty, XmlVersion.Xml11));
                continue;
            }

            string asciiName = "ns:" + new string('a', Math.Max(0, len - 3));
            asciiName = asciiName[..len];
            Assert.True(XmlName.IsValidName(asciiName, Xml10Edition.Fifth));
            Assert.True(XmlName.IsValidName(asciiName, Xml10Edition.Fourth));
            Assert.True(XmlName.IsValidNmToken(asciiName, Xml10Edition.Fifth));
            Assert.True(XmlName.IsValidXmlChars(asciiName, XmlVersion.Xml10));
            Assert.True(XmlName.IsValidXmlChars(asciiName, XmlVersion.Xml11));

            if (len >= 2)
            {
                string digitStart = "1" + new string('a', len - 1);
                Assert.False(XmlName.IsValidName(digitStart, Xml10Edition.Fifth));
                Assert.True(XmlName.IsValidNmToken(digitStart, Xml10Edition.Fifth));

                string fifthOnlyTail = new string('a', len - 1) + "\u037F";
                Assert.True(XmlName.IsValidName(fifthOnlyTail, Xml10Edition.Fifth));
                Assert.False(XmlName.IsValidName(fifthOnlyTail, Xml10Edition.Fourth));
                Assert.True(XmlName.IsValidNmToken(fifthOnlyTail, Xml10Edition.Fifth));
                Assert.False(XmlName.IsValidNmToken(fifthOnlyTail, Xml10Edition.Fourth));
            }

            // XML 1.0 vs XML 1.1 C0 control and surrogate boundary at tail.
            string withCtrl = new string('x', len - 1) + "\u000B";
            Assert.False(XmlName.IsValidXmlChars(withCtrl, XmlVersion.Xml10));
            Assert.True(XmlName.IsValidXmlChars(withCtrl, XmlVersion.Xml11));
            Assert.Throws<ArgumentException>(() => Utf8XmlWriter.ValidateCharacters(withCtrl.AsSpan()));
            Utf8XmlWriter.ValidateXml11Characters(withCtrl.AsSpan());
            Assert.Throws<ArgumentException>(() => Utf8XmlWriter.ValidateXml11LiteralCharacters(withCtrl.AsSpan()));
        }
    }

    /// <summary>
    /// Allocates 3 contiguous OS pages: [PROT_NONE leading guard][RW usable page][PROT_NONE trailing guard].
    /// Falls back to a managed array only on platforms other than Linux/Windows.
    /// </summary>
    private sealed unsafe class GuardPageBuffer : IDisposable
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

        public Span<T> TrailingSpan<T>(int count) where T : unmanaged
        {
            int byteLength = checked(count * Unsafe.SizeOf<T>());
            if (byteLength > _pageSize)
                throw new ArgumentOutOfRangeException(nameof(count));

            if (_managedFallback is not null)
                return MemoryMarshal.Cast<byte, T>(_managedFallback.AsSpan(_pageSize - byteLength, byteLength));

            byte* usableEnd = (byte*)_baseAddress + (_pageSize * 2);
            return new Span<T>(usableEnd - byteLength, count);
        }

        public Span<T> LeadingSpan<T>(int count) where T : unmanaged
        {
            int byteLength = checked(count * Unsafe.SizeOf<T>());
            if (byteLength > _pageSize)
                throw new ArgumentOutOfRangeException(nameof(count));

            if (_managedFallback is not null)
                return MemoryMarshal.Cast<byte, T>(_managedFallback.AsSpan(0, byteLength));

            byte* usableStart = (byte*)_baseAddress + _pageSize;
            return new Span<T>(usableStart, count);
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

    [LibraryImport("libc", EntryPoint = "mmap", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint Mmap(nint addr, nuint length, int prot, int flags, int fd, nint offset);

    [LibraryImport("libc", EntryPoint = "mprotect", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int Mprotect(nint addr, nuint len, int prot);

    [LibraryImport("libc", EntryPoint = "munmap", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int Munmap(nint addr, nuint length);

    [LibraryImport("kernel32.dll", EntryPoint = "VirtualAlloc", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint VirtualAlloc(nint lpAddress, nuint dwSize, uint flAllocationType, uint flProtect);

    [LibraryImport("kernel32.dll", EntryPoint = "VirtualProtect", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool VirtualProtect(nint lpAddress, nuint dwSize, uint flNewProtect, out uint lpflOldProtect);

    [LibraryImport("kernel32.dll", EntryPoint = "VirtualFree", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool VirtualFree(nint lpAddress, nuint dwSize, uint dwFreeType);
}
