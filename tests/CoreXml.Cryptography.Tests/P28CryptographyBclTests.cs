using System.Security.Cryptography;
using System.Text;
using CoreXml.Cryptography;
using Xunit;

namespace CoreXml.Cryptography.Tests;

[Collection(SequentialAllocationCollection.Name)]
public sealed class P28CryptographyBclTests
{
    [Fact]
    public void FixedTimeEqualsHexThumbprint_ZeroAllocAndExceptionFreeOnValidAndMalformedHex()
    {
        string left = StaticRsaDecryptionKeyResolver.ComputeSha256HexLower("cert-der-bytes"u8);
        string rightSame = left.ToUpperInvariant();
        string rightDiff = StaticRsaDecryptionKeyResolver.ComputeSha256HexLower("other-cert-der"u8);
        string malformed = new string('Z', 64);

        // Warm up
        Assert.True(XmlKeyInfoMatcher.FixedTimeEqualsHexThumbprint(left, rightSame));
        Assert.False(XmlKeyInfoMatcher.FixedTimeEqualsHexThumbprint(left, rightDiff));
        Assert.False(XmlKeyInfoMatcher.FixedTimeEqualsHexThumbprint(left, malformed));
        Assert.False(XmlKeyInfoMatcher.FixedTimeEqualsHexThumbprint("", ""));
        Assert.False(XmlKeyInfoMatcher.FixedTimeEqualsHexThumbprint("ABC", "ABC"));

        // > 64 bytes (130 hex chars) pooled fallback path
        string longHex = new string('a', 130);
        Assert.True(XmlKeyInfoMatcher.FixedTimeEqualsHexThumbprint(longHex, longHex));
        Assert.False(XmlKeyInfoMatcher.FixedTimeEqualsHexThumbprint(longHex, new string('b', 130)));

        long before = GC.GetAllocatedBytesForCurrentThread();
        bool eq = XmlKeyInfoMatcher.FixedTimeEqualsHexThumbprint(left, rightSame);
        bool neq = XmlKeyInfoMatcher.FixedTimeEqualsHexThumbprint(left, rightDiff);
        bool bad = XmlKeyInfoMatcher.FixedTimeEqualsHexThumbprint(left, malformed);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(eq);
        Assert.False(neq);
        Assert.False(bad);
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void DecodeBoundedBase64_EnforcesStrictXmlWhitespaceAndMaxDecodedBytes()
    {
        int total = 0;
        byte[] ok = XmlKeyInfoMatcher.DecodeBoundedBase64(" \tSGVs\r\nbG8=\n ", ref total, maxDecodedBytes: 16);
        Assert.Equal("Hello"u8.ToArray(), ok);
        Assert.Equal(5, total);

        // Vectorized (> 32 bytes) Base64 with interspersed XML whitespace
        byte[] bigExpected = new byte[48];
        for (int i = 0; i < bigExpected.Length; i++) bigExpected[i] = (byte)(i * 3 + 1);
        string bigB64 = Convert.ToBase64String(bigExpected);
        string wrapped = "  " + bigB64[..20] + "\r\n\t" + bigB64[20..40] + " \n" + bigB64[40..] + "\t ";
        int bigTotal = 0;
        Assert.Equal(bigExpected, XmlKeyInfoMatcher.DecodeBoundedBase64(wrapped, ref bigTotal, maxDecodedBytes: 64));
        Assert.Equal(48, bigTotal);

        // Non-XML Unicode whitespace must be rejected (unlike Convert.TryFromBase64String)
        string[] nonXmlWhitespace = ["SGVs\vbG8=", "SGVs\v\v\v\vbG8=", "SGVs\fbG8=", "SGVs\u00A0bG8="];
        foreach (string input in nonXmlWhitespace)
        {
            int count = 0;
            XmlSecurityException ex = Assert.Throws<XmlSecurityException>(() =>
                XmlKeyInfoMatcher.DecodeBoundedBase64(input, ref count, maxDecodedBytes: 64));
            Assert.Equal(XmlSecurityFailureKind.InvalidInput, ex.FailureKind);
        }

        // Limit enforcement
        int limitTotal = 0;
        XmlSecurityException limitEx = Assert.Throws<XmlSecurityException>(() =>
            XmlKeyInfoMatcher.DecodeBoundedBase64("SGVsbG8=", ref limitTotal, maxDecodedBytes: 4));
        Assert.Equal(XmlSecurityFailureKind.LimitExceeded, limitEx.FailureKind);
    }

    [Fact]
    public void ComputeSha256HexLower_MatchesBclSha256()
    {
        byte[] input = Encoding.UTF8.GetBytes("sample-certificate-der");
        string expected = Convert.ToHexStringLower(SHA256.HashData(input));
        Assert.Equal(expected, StaticRsaDecryptionKeyResolver.ComputeSha256HexLower(input));
    }

    [Fact]
    public void DetachedReferenceUri_RejectsControlCharsAndAllowsNonAsciiIri()
    {
        XmlDetachedResource.ValidateDetachedReferenceUri("https://example.org/caf\u00E9.bin");
        Assert.Throws<ArgumentException>(() => XmlDetachedResource.ValidateDetachedReferenceUri("https://example.org/a b"));
        Assert.Throws<ArgumentException>(() => XmlDetachedResource.ValidateDetachedReferenceUri("https://example.org/a\u007Fb"));
        Assert.Throws<ArgumentException>(() => XmlDetachedResource.ValidateDetachedReferenceUri("https://example.org/a\u0001b"));
    }
}
