using System.Runtime.Serialization;
using System.Text;
using CoreXml.Internal;
using CoreXml.Mtom;
using CoreXml.Serialization;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

[DataContract]
public enum Wave2BStatus
{
    [EnumMember(Value = "open")]
    Open = 1,
}

[Flags, DataContract]
public enum Wave2BFlags
{
    [EnumMember(Value = "read")]
    Read = 1,
}

public sealed class Wave2BSecurityHardeningTests
{
    private const string SentinelPhi = "PHI-SSN-999-88-7777";

    [Test]
    public void DataContractEnum_And_FastEnum_DoNotInterpolateInvalidValues()
    {
        var conv = new DataContractEnumConverter<Wave2BStatus>([new(Wave2BStatus.Open, "open")], isFlags: false);
        XmlProcessingException ex1 = Should.Throw<XmlProcessingException>(() => conv.FormatValue((Wave2BStatus)987654));
        ex1.Message.ShouldNotContain("987654");

        var flagsConv = new DataContractEnumConverter<Wave2BFlags>([new(Wave2BFlags.Read, "read")], isFlags: true);
        XmlProcessingException ex2 = Should.Throw<XmlProcessingException>(() => flagsConv.FormatValue((Wave2BFlags)765432));
        ex2.Message.ShouldNotContain("765432");

        XmlProcessingException ex3 = Should.Throw<XmlProcessingException>(() =>
        {
            byte[] buf = new byte[64];
            var writer = new FastUtf8Buffer(buf);
            try
            {
                DataContractFastEnum.WriteUtf8(ref writer, (Wave2BStatus)987654);
            }
            finally
            {
                writer.Dispose();
            }
        });
        ex3.Message.ShouldNotContain("987654");

        XmlProcessingException ex4 = Should.Throw<XmlProcessingException>(() =>
        {
            byte[] buf = new byte[64];
            var writer = new FastUtf8Buffer(buf);
            try
            {
                DataContractFastEnum.WriteUtf8(ref writer, (Wave2BFlags)765432);
            }
            finally
            {
                writer.Dispose();
            }
        });
        ex4.Message.ShouldNotContain("765432");
    }

    [Test]
    public void XmlXopCid_And_XmlMtomPackageReader_DoNotInterpolateUntrustedValues()
    {
        XmlProcessingException cidEx = Should.Throw<XmlProcessingException>(() => XmlXopCid.ParseCidHref($"http://evil/{SentinelPhi}"));
        cidEx.Message.ShouldNotContain(SentinelPhi);

        XmlProcessingException ctEx = Should.Throw<XmlProcessingException>(() => XmlMtomPackageReader.ParseContentTypeHeader($"application/{SentinelPhi}; boundary=b"));
        ctEx.Message.ShouldNotContain(SentinelPhi);

        string boundary = "bnd-dup-test";
        string dupBody =
            $"--{boundary}\r\n" +
            $"Content-ID: <root-{SentinelPhi}>\r\n" +
            "Content-Type: application/xop+xml; charset=utf-8; type=\"application/soap+xml\"\r\n\r\n" +
            "<root/>\r\n" +
            $"--{boundary}\r\n" +
            $"Content-ID: <root-{SentinelPhi}>\r\n" +
            "Content-Type: application/octet-stream\r\n\r\n" +
            "abc\r\n" +
            $"--{boundary}--\r\n";

        XmlProcessingException dupEx = Should.Throw<XmlProcessingException>(() =>
        {
            using var ms = new MemoryStream(Encoding.ASCII.GetBytes(dupBody));
            using var reader = XmlMtomPackageReader.Read(ms, $"multipart/related; boundary=\"{boundary}\"; type=\"application/xop+xml\"; start=\"<root-{SentinelPhi}>\"");
        });
        dupEx.Message.ShouldNotContain(SentinelPhi);
    }

    [Test]
    public void FastUtf8Buffer_OptInZeroing_ClearsInitialBufferOnDisposeAndGrow_WhileDefaultPreservesCallerSpan()
    {
        // Default 1-arg constructor preserves caller-owned output span bytes after Dispose.
        byte[] outputBuf = new byte[16];
        var outWriter = new FastUtf8Buffer(outputBuf);
        outWriter.Write("secret"u8);
        outWriter.Dispose();
        outputBuf.AsSpan(0, 6).SequenceEqual("secret"u8).ShouldBeTrue();

        // Opt-in 2-arg constructor zeros full initial scratch buffer on Dispose (including truncated tail).
        byte[] scratchDispose = new byte[16];
        var disposeWriter = new FastUtf8Buffer(scratchDispose, zeroInitialBufferOnDispose: true);
        disposeWriter.Write("topsecret!"u8);
        disposeWriter.Length = 3;
        disposeWriter.Dispose();
        scratchDispose.ShouldAllBe(b => b == 0);

        // Opt-in 2-arg constructor zeros initial scratch buffer on Grow (stack-to-pool transition).
        byte[] scratchGrow = new byte[8];
        var growWriter = new FastUtf8Buffer(scratchGrow, zeroInitialBufferOnDispose: true);
        try
        {
            growWriter.Write("abcd"u8);
            growWriter.Write("0123456789ABCDEF"u8);
            growWriter.HasGrown.ShouldBeTrue();
            scratchGrow.ShouldAllBe(b => b == 0);
        }
        finally
        {
            growWriter.Dispose();
        }
    }
}
