using System.Security.Cryptography;
using System.Text;
using CoreXml.CoreWCF.Security;
using Xunit;

namespace CoreXml.CoreWCF.Security.Tests;

[Collection(SequentialAllocationCollection.Name)]
public sealed class P28CoreWcfSecurityBclTests
{
    [Fact]
    public void BoundedMemoryReplayCache_ComputeHashedKey_ExactSha256ParityAndMinimalAlloc()
    {
        const string scope = "wsse:urn:example:service";
        const string id = "urn:uuid:12345678-9abc-def0-1234-56789abcdef0";
        string expected = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Concat(scope, "\0", id))));

        // Warm up
        Assert.Equal(expected, BoundedMemoryReplayCache.ComputeHashedKey(scope, id));

        // Verify only the 64-char hex output string (~152 B) is allocated on the stackalloc path (no concat string or byte[]).
        long before = GC.GetAllocatedBytesForCurrentThread();
        string actual = BoundedMemoryReplayCache.ComputeHashedKey(scope, id);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(expected, actual);
        Assert.True(allocated <= 256, $"Expected <= 256 bytes (output hex string only), got {allocated}.");

        // Pooled fallback (> 512 max UTF-8 bytes)
        string longScope = new string('s', 250);
        string longId = new string('i', 250);
        string expectedLong = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Concat(longScope, "\0", longId))));
        Assert.Equal(expectedLong, BoundedMemoryReplayCache.ComputeHashedKey(longScope, longId));
    }

    [Fact]
    public void WsSecurityXmlHelpers_SharedValidators_MatchExactBoundaries()
    {
        Assert.True(WsSecurityXmlHelpers.IsAllXmlWhitespace(" \t\r\n"u8));
        Assert.False(WsSecurityXmlHelpers.IsAllXmlWhitespace(" a "u8));

        Assert.True(WsSecurityXmlHelpers.IsPrintableAscii("boundary_123 !~"));
        Assert.False(WsSecurityXmlHelpers.IsPrintableAscii("bad\tboundary"));
        Assert.False(WsSecurityXmlHelpers.IsPrintableAscii("bad\u007Fboundary"));

        Assert.False(WsSecurityXmlHelpers.ContainsMimeControl("application/pdf; name=\"doc\""));
        Assert.True(WsSecurityXmlHelpers.ContainsMimeControl("bad\r\nheader"));
        Assert.True(WsSecurityXmlHelpers.ContainsMimeControl("bad\u007Fheader"));

        Assert.False(WsSecurityXmlHelpers.ContainsMimeControlOrQuote("safe-boundary-123"));
        Assert.True(WsSecurityXmlHelpers.ContainsMimeControlOrQuote("bad\"quote"));
        Assert.True(WsSecurityXmlHelpers.ContainsMimeControlOrQuote("bad\nline"));
    }
}
