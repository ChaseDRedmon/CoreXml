using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Xml.Saml2;
using Xunit;

namespace SystemTextXml.Saml2.Tests;

public sealed class Saml2DeflateIncrementalBoundsTests
{
    [Fact]
    public void DeflateCompress_FailsIncrementallyBeforeAllocatingPastMaxCompressedBytes()
    {
        byte[] incompressible = RandomNumberGenerator.GetBytes(2 * 1024 * 1024);
        var limits = new Saml2Limits
        {
            MaxDecompressedBytes = incompressible.Length,
            MaxCompressedBytes = 1024,
        };

        long before = GC.GetAllocatedBytesForCurrentThread();
        Saml2Exception ex = Assert.Throws<Saml2Exception>(() =>
            Saml2HttpRedirectBinding.DeflateCompress(incompressible, limits, CompressionLevel.NoCompression));
        long after = GC.GetAllocatedBytesForCurrentThread();

        Assert.Equal(Saml2FailureKind.LimitExceeded, ex.FailureKind);
        Assert.Equal("STX_SAML2_LIMIT_COMPRESSED_BYTES", ex.FailureCode);
        Assert.True(after - before < incompressible.Length / 2, $"Expected bounded allocation before full compression, allocated {after - before} bytes.");
    }

    [Fact]
    public void DeflateDecompress_RoundTripsAndEnforcesMaxDecompressedBytes()
    {
        byte[] plain = "<samlp:AuthnRequest xmlns:samlp=\"urn:oasis:names:tc:SAML:2.0:protocol\" ID=\"_1\"/>"u8.ToArray();
        byte[] compressed = Saml2HttpRedirectBinding.DeflateCompress(plain);
        byte[] roundTripped = Saml2HttpRedirectBinding.DeflateDecompress(compressed);
        Assert.Equal(plain, roundTripped);

        var tightLimits = new Saml2Limits
        {
            MaxDecompressedBytes = plain.Length - 1,
            MaxCompressedBytes = 4096,
            MaxCompressionRatio = 100,
        };
        Saml2Exception ex = Assert.Throws<Saml2Exception>(() =>
            Saml2HttpRedirectBinding.DeflateDecompress(compressed, tightLimits));
        Assert.Equal(Saml2FailureKind.LimitExceeded, ex.FailureKind);
        Assert.Equal("STX_SAML2_DEFLATE_BOMB_SIZE", ex.FailureCode);
    }
}
