using System.IO.Compression;
using System.Text;
using CoreXml.Schema;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Niem.Tests;

[TestFixture]
public sealed class NiemFailurePathTests
{
    [Test]
    public void CompileSchema_CallerOptionsWithNullResolver_DoesNotMutateCallerOptions()
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteEntry(archive, "xml-catalog.xml", """
                <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
                  <uri name="urn:test:niem:exchange" uri="base-xsd/exchange.xsd"/>
                </catalog>
                """);
            WriteEntry(archive, "base-xsd/exchange.xsd", """
                <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"
                           targetNamespace="urn:test:niem:exchange"
                           elementFormDefault="qualified">
                  <xs:element name="Exchange" type="xs:string"/>
                </xs:schema>
                """);
        }

        ms.Position = 0;
        NiemIepdPackage pkg = NiemIepdReader.ReadFromZip(ms, leaveOpen: true);

        var callerOptions = new XmlSchemaCompilationOptions { Resolver = null };
        XmlCompiledSchema compiled = pkg.CompileSchema("base-xsd/exchange.xsd", callerOptions);

        compiled.ShouldNotBeNull();
        callerOptions.Resolver.ShouldBeNull();
    }

    private static void WriteEntry(ZipArchive archive, string path, string content)
    {
        ZipArchiveEntry entry = archive.CreateEntry(path);
        using Stream s = entry.Open();
        byte[] bytes = Encoding.UTF8.GetBytes(content);
        s.Write(bytes, 0, bytes.Length);
    }
}
