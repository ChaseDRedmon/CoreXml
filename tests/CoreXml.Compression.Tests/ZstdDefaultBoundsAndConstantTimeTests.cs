using System.Buffers;
using System.IO.Compression;
using System.IO.Pipelines;
using System.Text;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Compression.Tests;

public sealed class ZstdDefaultBoundsAndConstantTimeTests
{
    [Test]
    public void DefaultConstructor_Enforces16MiBCap_AndExplicitParameterOverrides()
    {
        ZstandardPipeReader.DefaultMaxDecompressedBytes.ShouldBe(16L * 1024 * 1024);

        // 16 MiB + 64 KiB of zeros compresses into a tiny Zstandard frame.
        int payloadLen = (16 * 1024 * 1024) + (64 * 1024);
        byte[] raw = new byte[payloadLen];
        byte[] compressed = Compress(raw);

        using (var defaultReader = new ZstandardPipeReader(PipeReader.Create(new ReadOnlySequence<byte>(compressed))))
        {
            Should.Throw<InvalidDataException>(() => Drain(defaultReader));
        }

        // Named leaveOpen: false and positional (source, false) must also bind to the 16 MiB default cap, not long.MaxValue.
        using (var namedLeaveOpenReader = new ZstandardPipeReader(PipeReader.Create(new ReadOnlySequence<byte>(compressed)), leaveOpen: false))
        {
            Should.Throw<InvalidDataException>(() => Drain(namedLeaveOpenReader));
        }

        using (var positionalLeaveOpenReader = new ZstandardPipeReader(PipeReader.Create(new ReadOnlySequence<byte>(compressed)), false))
        {
            Should.Throw<InvalidDataException>(() => Drain(positionalLeaveOpenReader));
        }

        using (var optionsAndLeaveOpenReader = new ZstandardPipeReader(PipeReader.Create(new ReadOnlySequence<byte>(compressed)), options: null, leaveOpen: false))
        {
            Should.Throw<InvalidDataException>(() => Drain(optionsAndLeaveOpenReader));
        }

        using (var explicitReader = new ZstandardPipeReader(
                   PipeReader.Create(new ReadOnlySequence<byte>(compressed)),
                   options: null,
                   leaveOpen: true,
                   maxDecompressedBytes: payloadLen))
        {
            Drain(explicitReader).ShouldBe(payloadLen);
        }
    }

    [Test]
    public void TrySelectHttpEncoding_UsesExactConstantTimeComparisonForAvailableDictionary()
    {
        byte[] rawDict = Encoding.UTF8.GetBytes("0123456789abcdef-shared-raw-dictionary");
        var dict = ZstdXmlDictionary.ForHttp(rawDict);
        using var builder = new ZstdXmlDirectoryBuilder<int>("<r>"u8, "</r>"u8, dict);
        builder.Add(1, "<e>alpha</e>"u8);
        using var store = builder.Build(1);

        store.TrySelectHttpEncoding("dcz, identity;q=0", dict.AvailableDictionary, allowDictionary: true, out string? selected).ShouldBeTrue();
        selected.ShouldBe("dcz");

        string tampered = dict.AvailableDictionary![..^2] + "X:";
        store.TrySelectHttpEncoding("dcz, identity;q=0", tampered, allowDictionary: true, out _).ShouldBeFalse();
        store.TrySelectHttpEncoding("dcz, identity;q=0", dict.AvailableDictionary + "extra", allowDictionary: true, out _).ShouldBeFalse();
        store.TrySelectHttpEncoding("dcz, identity;q=0", "  " + dict.AvailableDictionary + "\t", allowDictionary: true, out string? trimmed).ShouldBeTrue();
        trimmed.ShouldBe("dcz");
    }

    private static byte[] Compress(byte[] raw)
    {
        using var encoder = new ZstandardEncoder();
        using var ms = new MemoryStream();
        byte[] outBuf = new byte[64 * 1024];
        ReadOnlySpan<byte> remaining = raw;
        while (true)
        {
            OperationStatus status = encoder.Compress(remaining, outBuf, out int consumed, out int written, isFinalBlock: true);
            if (written > 0)
                ms.Write(outBuf, 0, written);
            remaining = remaining[consumed..];
            if (status == OperationStatus.Done && remaining.IsEmpty)
                break;
        }
        return ms.ToArray();
    }

    private static long Drain(ZstandardPipeReader reader)
    {
        long total = 0;
        while (true)
        {
            Assert.That(reader.TryRead(out ReadResult result), Is.True);
            total += result.Buffer.Length;
            reader.AdvanceTo(result.Buffer.End);
            if (result.IsCompleted)
                return total;
        }
    }
}
