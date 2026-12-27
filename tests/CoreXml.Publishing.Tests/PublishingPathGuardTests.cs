using System.Text;
using CoreXml.Catalogs;
using CoreXml.Publishing;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Publishing.Tests;

public sealed class PublishingPathGuardTests
{
    [TestCase("file://host/share",PublishingFailureKind.NetworkSchemeProhibited)]
    [TestCase("file://host/share/topic.dita",PublishingFailureKind.NetworkSchemeProhibited)]
    [TestCase("  file://host/share/topic.dita  ",PublishingFailureKind.NetworkSchemeProhibited)]
    [TestCase("file://host/share/topic.dita#sec1",PublishingFailureKind.NetworkSchemeProhibited)]
    [TestCase("file:///etc/passwd",PublishingFailureKind.NetworkSchemeProhibited)]
    [TestCase("//host/share/topic.dita",PublishingFailureKind.NetworkSchemeProhibited)]
    [TestCase("https://evil.example/topic.dita",PublishingFailureKind.NetworkSchemeProhibited)]
    [TestCase(@"\\host\share\topic.dita",PublishingFailureKind.PathTraversal)]
    [TestCase("/etc/passwd",PublishingFailureKind.PathTraversal)]
    [TestCase("C:/Windows/win.ini",PublishingFailureKind.PathTraversal)]
    [TestCase("../outside.dita",PublishingFailureKind.PathTraversal)]
    public void DitaMapResolver_ClassifiesDisallowedReferencesConsistently(string disallowedRef, PublishingFailureKind expectedKind)
    {
        // Root map URI classification.
        var emptyResolver = new DitaMapResolver(static _ => null);
        PublishingException rootEx = ShouldlyTestExtensions.ShouldThrowExact<PublishingException>(() => emptyResolver.Resolve(disallowedRef));
        rootEx.FailureKind.ShouldBe(expectedKind);

        // Nested topicref href classification.
        var content = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
        {
            ["main.ditamap"] = Encoding.UTF8.GetBytes($"<map><topicref href=\"{disallowedRef}\"/></map>"),
        };
        var mapResolver = new DitaMapResolver(uri =>
        {
            if (content.TryGetValue(uri, out ReadOnlyMemory<byte> bytes))
                return bytes;

            return null;
        });
        PublishingException hrefEx = ShouldlyTestExtensions.ShouldThrowExact<PublishingException>(() => mapResolver.Resolve("main.ditamap"));
        hrefEx.FailureKind.ShouldBe(expectedKind);
    }
    [TestCase("file://host/share","DOCBOOK_ASSEMBLY_NetworkSchemeProhibited")]
    [TestCase("file://host/share/ch1.xml","DOCBOOK_ASSEMBLY_NetworkSchemeProhibited")]
    [TestCase("file:///etc/passwd","DOCBOOK_ASSEMBLY_NetworkSchemeProhibited")]
    [TestCase("//host/share/ch1.xml","DOCBOOK_ASSEMBLY_NetworkSchemeProhibited")]
    [TestCase("https://evil.example/ch1.xml","DOCBOOK_ASSEMBLY_NetworkSchemeProhibited")]
    [TestCase(@"\\host\share\ch1.xml","DOCBOOK_ASSEMBLY_PathTraversal")]
    [TestCase("/etc/passwd","DOCBOOK_ASSEMBLY_PathTraversal")]
    [TestCase("../outside.xml","DOCBOOK_ASSEMBLY_PathTraversal")]
    public void DocBookAssemblyProcessor_ClassifiesDisallowedFilerefConsistently(string disallowedFileref, string expectedDiagnosticCode)
    {
        var includeResolver = new CatalogIncludeResolver(XmlCatalog.Parse("<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"/>"), static _ => null);
        byte[] assemblyXml = Encoding.UTF8.GetBytes($"""
            <assembly xmlns="http://docbook.org/ns/docbook" version="5.2">
              <resources>
                <resource xml:id="r1" fileref="{disallowedFileref}"/>
              </resources>
              <structure>
                <module resourceref="r1"/>
              </structure>
            </assembly>
            """);

        DocBookProcessResult result = DocBookAssemblyProcessor.Process(assemblyXml, includeResolver);
        result.IsValid.ShouldBeFalse();
        result.Diagnostics.Any(d => string.Equals(d.Code, expectedDiagnosticCode, StringComparison.Ordinal)).ShouldBeTrue();
    }
}
