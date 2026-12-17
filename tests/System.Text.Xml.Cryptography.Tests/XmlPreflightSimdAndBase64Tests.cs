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
