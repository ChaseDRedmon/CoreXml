using System.Text;
using CoreXml.Packaging.Zip;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Packaging.Zip.Tests;

[TestFixture]
public sealed class PackagingFaultInjectionTests
{
    [Test]
    public void XmlZipPackageWriter_MidStreamIoFault_AbortsWithoutValidCentralDirectory()
    {
        using var sink = new FaultingStream(failAfterWriteBytes: 64);
        using (var writer = XmlZipPackageWriter.Create(sink, leaveOpen: true))
        {
            Should.Throw<IOException>(() =>
                writer.AddEntry("doc.xml", Encoding.UTF8.GetBytes("<doc>" + new string('A', 2048) + "</doc>")));
        }

        byte[] partial = sink.GetWrittenBytes();
        using var readBack = new MemoryStream(partial);
        ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() =>
            XmlZipPackageReader.Open(readBack, leaveOpen: true));
    }

    [Test]
    public void XmlZipPackageReader_TruncatedOrCorruptZipStream_FailsClosedWithXmlZipPackageException()
    {
        using var validMs = new MemoryStream();
        using (var writer = XmlZipPackageWriter.Create(validMs, leaveOpen: true))
        {
            writer.AddEntry("a.xml", "<a/>"u8);
            writer.Finish();
        }

        byte[] truncated = validMs.ToArray()[..(int)(validMs.Length / 2)];
        using var badMs = new MemoryStream(truncated);
        ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() =>
            XmlZipPackageReader.Open(badMs, leaveOpen: true));
    }
}
