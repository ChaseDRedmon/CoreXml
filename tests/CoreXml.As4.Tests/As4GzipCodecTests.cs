using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.As4.Tests;

public sealed class As4GzipCodecTests
{
    [Test]
    public async Task Compress_And_Decompress_RoundTrip_And_BclInterop()
    {
        byte[] payload = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("<Invoice><Line id=\"1\">Sample</Line></Invoice>", 64)));
        byte[] gz = As4GzipCodec.Compress(payload, maxOutputBytes: 1024 * 1024);

        // Verify BCL GZipStream reads our output cleanly.
        using (var bclIn = new MemoryStream(gz))
        using (var bclGz = new GZipStream(bclIn, CompressionMode.Decompress))
        using (var bclOut = new MemoryStream())
        {
            await bclGz.CopyToAsync(bclOut);
            bclOut.ToArray().ShouldBe(payload);
        }

        // Verify our codec reads its own output cleanly (sync + async).
        byte[] restored = As4GzipCodec.Decompress(gz, maxUncompressedBytes: 1024 * 1024, maxCompressionRatio: 100.0);
        restored.ShouldBe(payload);

        using var inStream = new MemoryStream(gz);
        using var outStream = new MemoryStream();
        long written = await As4GzipCodec.DecompressAsync(inStream, outStream, maxUncompressedBytes: 1024 * 1024, maxCompressionRatio: 100.0);
        written.ShouldBe(payload.Length);
        outStream.ToArray().ShouldBe(payload);
    }

    [Test]
    public void Decompress_Rejects_GzipBomb_Exceeding_MaxUncompressedBytes()
    {
        byte[] zeros = new byte[256 * 1024]; // Highly compressible bomb fixture
        byte[] bomb = As4GzipCodec.Compress(zeros, maxOutputBytes: 64 * 1024, CompressionLevel.SmallestSize);
        (bomb.Length < 2048).ShouldBeTrue();

        As4Exception ex = ShouldlyTestExtensions.ShouldThrowExact<As4Exception>(() =>
            As4GzipCodec.Decompress(bomb, maxUncompressedBytes: 64 * 1024, maxCompressionRatio: 10_000.0));
        ex.FailureKind.ShouldBe(As4FailureKind.CompressionLimitExceeded);
    }

    [Test]
    public async Task DecompressAsync_Rejects_GzipBomb_Exceeding_MaxCompressionRatio()
    {
        byte[] zeros = new byte[128 * 1024];
        byte[] bomb = As4GzipCodec.Compress(zeros, maxOutputBytes: 64 * 1024, CompressionLevel.SmallestSize);

        using var input = new MemoryStream(bomb);
        using var output = new MemoryStream();
        As4Exception ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
            await As4GzipCodec.DecompressAsync(input, output, maxUncompressedBytes: 10 * 1024 * 1024, maxCompressionRatio: 20.0));
        ex.FailureKind.ShouldBe(As4FailureKind.CompressionRatioExceeded);
    }

    [Test]
    public void Decompress_Rejects_Concatenated_MultiMember_Gzip()
    {
        byte[] m1 = As4GzipCodec.Compress("part-one"u8, 1024);
        byte[] m2 = As4GzipCodec.Compress("part-two"u8, 1024);
        byte[] combined = [.. m1, .. m2];

        As4Exception ex = ShouldlyTestExtensions.ShouldThrowExact<As4Exception>(() =>
            As4GzipCodec.Decompress(combined, maxUncompressedBytes: 1024 * 1024, maxCompressionRatio: 100.0));
        ex.FailureKind.ShouldBe(As4FailureKind.InvalidGzip);
    }

    [Test]
    public void Decompress_Rejects_Trailing_Garbage_And_Corrupt_Crc()
    {
        byte[] valid = As4GzipCodec.Compress("hello-as4"u8, 1024);
        byte[] trailing = [.. valid, 0xDE, 0xAD, 0xBE, 0xEF];
        ShouldlyTestExtensions.ShouldThrowExact<As4Exception>(() =>
            As4GzipCodec.Decompress(trailing, 1024 * 1024, 100.0)).FailureKind.ShouldBe(As4FailureKind.InvalidGzip);

        byte[] badCrc = (byte[])valid.Clone();
        badCrc[^6] ^= 0xFF;
        ShouldlyTestExtensions.ShouldThrowExact<As4Exception>(() =>
            As4GzipCodec.Decompress(badCrc, 1024 * 1024, 100.0)).FailureKind.ShouldBe(As4FailureKind.InvalidGzip);
    }

    [Test]
    public void Decompress_Rejects_Invalid_Flags_And_Magic()
    {
        byte[] valid = As4GzipCodec.Compress("hello"u8, 1024);
        byte[] badFlag = (byte[])valid.Clone();
        badFlag[3] = 0x80; // Reserved flag bit
        ShouldlyTestExtensions.ShouldThrowExact<As4Exception>(() =>
            As4GzipCodec.Decompress(badFlag, 1024 * 1024, 100.0)).FailureKind.ShouldBe(As4FailureKind.InvalidGzip);

        byte[] badMagic = (byte[])valid.Clone();
        badMagic[0] = 0x00;
        ShouldlyTestExtensions.ShouldThrowExact<As4Exception>(() =>
            As4GzipCodec.Decompress(badMagic, 1024 * 1024, 100.0)).FailureKind.ShouldBe(As4FailureKind.InvalidGzip);
    }

    [Test]
    public async Task Decompress_Rejects_Large_Trailing_And_MultiMember_Without_Hanging()
    {
        byte[] m1 = As4GzipCodec.Compress("first-member-payload"u8, 1024);
        byte[] largeTrailing = [.. m1, .. new byte[80 * 1024]];

        ShouldlyTestExtensions.ShouldThrowExact<As4Exception>(() =>
            As4GzipCodec.Decompress(largeTrailing, 1024 * 1024, 100.0)).FailureKind.ShouldBe(As4FailureKind.InvalidGzip);

        using (var inStream = new MemoryStream(largeTrailing))
        using (var outStream = new MemoryStream())
        {
            As4Exception ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
                await As4GzipCodec.DecompressAsync(inStream, outStream, 1024 * 1024, 100.0));
            ex.FailureKind.ShouldBe(As4FailureKind.InvalidGzip);
        }

        byte[] largeSecondMember = As4GzipCodec.Compress(RandomNumberGenerator.GetBytes(80 * 1024), 256 * 1024);
        byte[] multiMemberLarge = [.. m1, .. largeSecondMember];
        ShouldlyTestExtensions.ShouldThrowExact<As4Exception>(() =>
            As4GzipCodec.Decompress(multiMemberLarge, 1024 * 1024, 100.0)).FailureKind.ShouldBe(As4FailureKind.InvalidGzip);
    }

    [Test]
    public async Task DecompressAsync_Handles_Optional_Header_Flags_And_Rejects_Trailing_Data()
    {
        byte[] payload = Encoding.UTF8.GetBytes("<doc>header-flags-ok</doc>");
        byte[] baseGz = As4GzipCodec.Compress(payload, maxOutputBytes: 1024);

        // Build RFC 1952 header with FEXTRA | FNAME | FCOMMENT | FHCRC (0x04 | 0x08 | 0x10 | 0x02 = 0x1E)
        byte[] extra = [0x01, 0x02, 0x03, 0x04, 0x05];
        byte[] fname = Encoding.ASCII.GetBytes("payload.xml\0");
        byte[] fcomment = Encoding.ASCII.GetBytes("optional-comment\0");
        using var combined = new MemoryStream();
        combined.Write([0x1F, 0x8B, 8, 0x1E, 0, 0, 0, 0, 0, 0xFF]);
        combined.Write([(byte)extra.Length, 0]);
        combined.Write(extra);
        combined.Write(fname);
        combined.Write(fcomment);
        combined.Write([0x00, 0x00]); // placeholder FHCRC
        combined.Write(baseGz, 10, baseGz.Length - 10);
        byte[] gzWithHeaders = combined.ToArray();

        using (var input = new MemoryStream(gzWithHeaders))
        using (var output = new MemoryStream())
        {
            long written = await As4GzipCodec.DecompressAsync(input, output, 1024 * 1024, 100.0);
            written.ShouldBe(payload.Length);
            output.ToArray().ShouldBe(payload);
        }

        byte[] trailing = [.. gzWithHeaders, 0x00];
        using (var input = new MemoryStream(trailing))
        using (var output = new MemoryStream())
        {
            As4Exception ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
                await As4GzipCodec.DecompressAsync(input, output, 1024 * 1024, 100.0));
            ex.FailureKind.ShouldBe(As4FailureKind.InvalidGzip);
        }
    }

    [Test]
    public async Task DecompressAsync_Handles_32KiB_Holdback_Boundaries_And_Rejects_Trailing_Byte()
    {
        foreach (int size in new[] { 32_759, 32_760, 32_768, 65_536, 100_000 })
        {
            byte[] payload = RandomNumberGenerator.GetBytes(size);
            byte[] gz = As4GzipCodec.Compress(payload, maxOutputBytes: size + (size / 4) + 4096);

            using (var input = new MemoryStream(gz))
            using (var output = new MemoryStream())
            {
                long written = await As4GzipCodec.DecompressAsync(input, output, maxUncompressedBytes: size + 1024, maxCompressionRatio: 100.0);
                written.ShouldBe(size);
                output.ToArray().ShouldBe(payload);
            }

            byte[] withTrailing = [.. gz, 0xFF];
            using (var input = new MemoryStream(withTrailing))
            using (var output = new MemoryStream())
            {
                As4Exception ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
                    await As4GzipCodec.DecompressAsync(input, output, maxUncompressedBytes: size + 1024, maxCompressionRatio: 100.0));
                ex.FailureKind.ShouldBe(As4FailureKind.InvalidGzip);
            }
        }
    }
}
