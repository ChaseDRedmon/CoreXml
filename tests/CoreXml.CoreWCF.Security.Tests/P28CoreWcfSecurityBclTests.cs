using System.Security.Cryptography;
using System.Text;
using CoreXml.CoreWCF.Security;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.CoreWCF.Security.Tests;

public sealed class P28CoreWcfSecurityBclTests
{
    [Test]
    public void BoundedMemoryReplayCache_ComputeHashedKey_ExactSha256ParityAndMinimalAlloc()
    {
        const string scope = "wsse:urn:example:service";
        const string id = "urn:uuid:12345678-9abc-def0-1234-56789abcdef0";
        string expected = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Concat(scope, "\0", id))));

        // Warm up
        BoundedMemoryReplayCache.ComputeHashedKey(scope, id).ShouldBe(expected);

        // Verify only the 64-char hex output string (~152 B) is allocated on the stackalloc path (no concat string or byte[]).
        long before = GC.GetAllocatedBytesForCurrentThread();
        string actual = BoundedMemoryReplayCache.ComputeHashedKey(scope, id);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        actual.ShouldBe(expected);
        (allocated <= 256).ShouldBeTrue($"Expected <= 256 bytes (output hex string only), got {allocated}.");

        // Pooled fallback (> 512 max UTF-8 bytes)
        string longScope = new string('s', 250);
        string longId = new string('i', 250);
        string expectedLong = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Concat(longScope, "\0", longId))));
        BoundedMemoryReplayCache.ComputeHashedKey(longScope, longId).ShouldBe(expectedLong);
    }

    [Test]
    public void WsSecurityXmlHelpers_SharedValidators_MatchExactBoundaries()
    {
        WsSecurityXmlHelpers.IsAllXmlWhitespace(" \t\r\n"u8).ShouldBeTrue();
        WsSecurityXmlHelpers.IsAllXmlWhitespace(" a "u8).ShouldBeFalse();

        WsSecurityXmlHelpers.IsPrintableAscii("boundary_123 !~").ShouldBeTrue();
        WsSecurityXmlHelpers.IsPrintableAscii("bad\tboundary").ShouldBeFalse();
        WsSecurityXmlHelpers.IsPrintableAscii("bad\u007Fboundary").ShouldBeFalse();

        WsSecurityXmlHelpers.ContainsMimeControl("application/pdf; name=\"doc\"").ShouldBeFalse();
        WsSecurityXmlHelpers.ContainsMimeControl("bad\r\nheader").ShouldBeTrue();
        WsSecurityXmlHelpers.ContainsMimeControl("bad\u007Fheader").ShouldBeTrue();

        WsSecurityXmlHelpers.ContainsMimeControlOrQuote("safe-boundary-123").ShouldBeFalse();
        WsSecurityXmlHelpers.ContainsMimeControlOrQuote("bad\"quote").ShouldBeTrue();
        WsSecurityXmlHelpers.ContainsMimeControlOrQuote("bad\nline").ShouldBeTrue();
    }
}
