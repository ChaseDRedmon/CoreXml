using System.Security.Cryptography;
using System.Text;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Cryptography.Tests;

public sealed class P28CryptographyBclTests
{
    [Test]
    [NonParallelizable]
    public void FixedTimeEqualsHexThumbprint_ZeroAllocAndExceptionFreeOnValidAndMalformedHex()
    {
        string left = StaticRsaDecryptionKeyResolver.ComputeSha256HexLower("cert-der-bytes"u8);
        string rightSame = left.ToUpperInvariant();
        string rightDiff = StaticRsaDecryptionKeyResolver.ComputeSha256HexLower("other-cert-der"u8);
        string malformed = new string('Z', 64);

        // Warm up
        XmlKeyInfoMatcher.FixedTimeEqualsHexThumbprint(left, rightSame).ShouldBeTrue();
        XmlKeyInfoMatcher.FixedTimeEqualsHexThumbprint(left, rightDiff).ShouldBeFalse();
        XmlKeyInfoMatcher.FixedTimeEqualsHexThumbprint(left, malformed).ShouldBeFalse();
        XmlKeyInfoMatcher.FixedTimeEqualsHexThumbprint("", "").ShouldBeFalse();
        XmlKeyInfoMatcher.FixedTimeEqualsHexThumbprint("ABC", "ABC").ShouldBeFalse();

        // > 64 bytes (130 hex chars) pooled fallback path
        string longHex = new string('a', 130);
        XmlKeyInfoMatcher.FixedTimeEqualsHexThumbprint(longHex, longHex).ShouldBeTrue();
        XmlKeyInfoMatcher.FixedTimeEqualsHexThumbprint(longHex, new string('b', 130)).ShouldBeFalse();

        long minAllocated = long.MaxValue;
        bool eq = false;
        bool neq = true;
        bool bad = true;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            for (int i = 0; i < 40; i++)
            {
                _ = XmlKeyInfoMatcher.FixedTimeEqualsHexThumbprint(left, rightSame);
                _ = XmlKeyInfoMatcher.FixedTimeEqualsHexThumbprint(left, rightDiff);
                _ = XmlKeyInfoMatcher.FixedTimeEqualsHexThumbprint(left, malformed);
            }

            long before = GC.GetAllocatedBytesForCurrentThread();
            eq = XmlKeyInfoMatcher.FixedTimeEqualsHexThumbprint(left, rightSame);
            neq = XmlKeyInfoMatcher.FixedTimeEqualsHexThumbprint(left, rightDiff);
            bad = XmlKeyInfoMatcher.FixedTimeEqualsHexThumbprint(left, malformed);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            if (allocated < minAllocated)
                minAllocated = allocated;
            if (minAllocated == 0)
                break;
        }

        eq.ShouldBeTrue();
        neq.ShouldBeFalse();
        bad.ShouldBeFalse();
        minAllocated.ShouldBe(0);
    }

    [Test]
    public void DecodeBoundedBase64_EnforcesStrictXmlWhitespaceAndMaxDecodedBytes()
    {
        int total = 0;
        byte[] ok = XmlKeyInfoMatcher.DecodeBoundedBase64(" \tSGVs\r\nbG8=\n ", ref total, maxDecodedBytes: 16);
        ok.ShouldBe("Hello"u8.ToArray());
        total.ShouldBe(5);

        // Vectorized (> 32 bytes) Base64 with interspersed XML whitespace
        byte[] bigExpected = new byte[48];
        for (int i = 0; i < bigExpected.Length; i++) bigExpected[i] = (byte)(i * 3 + 1);
        string bigB64 = Convert.ToBase64String(bigExpected);
        string wrapped = "  " + bigB64[..20] + "\r\n\t" + bigB64[20..40] + " \n" + bigB64[40..] + "\t ";
        int bigTotal = 0;
        XmlKeyInfoMatcher.DecodeBoundedBase64(wrapped, ref bigTotal, maxDecodedBytes: 64).ShouldBe(bigExpected);
        bigTotal.ShouldBe(48);

        // Non-XML Unicode whitespace must be rejected (unlike Convert.TryFromBase64String)
        string[] nonXmlWhitespace = ["SGVs\vbG8=", "SGVs\v\v\v\vbG8=", "SGVs\fbG8=", "SGVs\u00A0bG8="];
        foreach (string input in nonXmlWhitespace)
        {
            int count = 0;
            XmlSecurityException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
                XmlKeyInfoMatcher.DecodeBoundedBase64(input, ref count, maxDecodedBytes: 64));
            ex.FailureKind.ShouldBe(XmlSecurityFailureKind.InvalidInput);
        }

        // Limit enforcement
        int limitTotal = 0;
        XmlSecurityException limitEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlKeyInfoMatcher.DecodeBoundedBase64("SGVsbG8=", ref limitTotal, maxDecodedBytes: 4));
        limitEx.FailureKind.ShouldBe(XmlSecurityFailureKind.LimitExceeded);
    }

    [Test]
    public void ComputeSha256HexLower_MatchesBclSha256()
    {
        byte[] input = Encoding.UTF8.GetBytes("sample-certificate-der");
        string expected = Convert.ToHexStringLower(SHA256.HashData(input));
        StaticRsaDecryptionKeyResolver.ComputeSha256HexLower(input).ShouldBe(expected);
    }

    [Test]
    public void DetachedReferenceUri_RejectsControlCharsAndAllowsNonAsciiIri()
    {
        XmlDetachedResource.ValidateDetachedReferenceUri("https://example.org/caf\u00E9.bin");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlDetachedResource.ValidateDetachedReferenceUri("https://example.org/a b"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlDetachedResource.ValidateDetachedReferenceUri("https://example.org/a\u007Fb"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlDetachedResource.ValidateDetachedReferenceUri("https://example.org/a\u0001b"));
    }
}
