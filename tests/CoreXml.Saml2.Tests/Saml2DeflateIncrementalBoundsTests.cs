using System.IO.Compression;
using System.Security.Cryptography;
using CoreXml.Saml2;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Saml2.Tests;

public sealed class Saml2DeflateIncrementalBoundsTests
{
    [Test]
    public void DeflateCompress_FailsIncrementallyBeforeAllocatingPastMaxCompressedBytes()
    {
        byte[] incompressible = RandomNumberGenerator.GetBytes(2 * 1024 * 1024);
        var limits = new Saml2Limits
        {
            MaxDecompressedBytes = incompressible.Length,
            MaxCompressedBytes = 1024,
        };

        long before = GC.GetAllocatedBytesForCurrentThread();
        Saml2Exception ex = ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() =>
            Saml2HttpRedirectBinding.DeflateCompress(incompressible, limits, CompressionLevel.NoCompression));
        long after = GC.GetAllocatedBytesForCurrentThread();

        ex.FailureKind.ShouldBe(Saml2FailureKind.LimitExceeded);
        ex.FailureCode.ShouldBe("CXML_SAML2_LIMIT_COMPRESSED_BYTES");
        (after - before < incompressible.Length / 2).ShouldBeTrue($"Expected bounded allocation before full compression, allocated {after - before} bytes.");
    }

    [Test]
    public void DeflateDecompress_RoundTripsAndEnforcesMaxDecompressedBytes()
    {
        byte[] plain = "<samlp:AuthnRequest xmlns:samlp=\"urn:oasis:names:tc:SAML:2.0:protocol\" ID=\"_1\"/>"u8.ToArray();
        byte[] compressed = Saml2HttpRedirectBinding.DeflateCompress(plain);
        byte[] roundTripped = Saml2HttpRedirectBinding.DeflateDecompress(compressed);
        roundTripped.ShouldBe(plain);

        var tightLimits = new Saml2Limits
        {
            MaxDecompressedBytes = plain.Length - 1,
            MaxCompressedBytes = 4096,
            MaxCompressionRatio = 100,
        };
        Saml2Exception ex = ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() =>
            Saml2HttpRedirectBinding.DeflateDecompress(compressed, tightLimits));
        ex.FailureKind.ShouldBe(Saml2FailureKind.LimitExceeded);
        ex.FailureCode.ShouldBe("CXML_SAML2_DEFLATE_BOMB_SIZE");
    }
}
