using System.Text;
using System.Text.Xml.Catalogs;
using System.Text.Xml.Publishing;
using Xunit;

namespace SystemTextXml.Publishing.Tests;

public sealed class PublishingPathGuardTests
{
    [Theory]
    [InlineData("file://host/share", PublishingFailureKind.NetworkSchemeProhibited)]
    [InlineData("file://host/share/topic.dita", PublishingFailureKind.NetworkSchemeProhibited)]
    [InlineData("  file://host/share/topic.dita  ", PublishingFailureKind.NetworkSchemeProhibited)]
    [InlineData("file://host/share/topic.dita#sec1", PublishingFailureKind.NetworkSchemeProhibited)]
    [InlineData("file:///etc/passwd", PublishingFailureKind.NetworkSchemeProhibited)]
    [InlineData("//host/share/topic.dita", PublishingFailureKind.NetworkSchemeProhibited)]
    [InlineData("https://evil.example/topic.dita", PublishingFailureKind.NetworkSchemeProhibited)]
    [InlineData(@"\\host\share\topic.dita", PublishingFailureKind.PathTraversal)]
    [InlineData("/etc/passwd", PublishingFailureKind.PathTraversal)]
    [InlineData("C:/Windows/win.ini", PublishingFailureKind.PathTraversal)]
    [InlineData("../outside.dita", PublishingFailureKind.PathTraversal)]
    public void DitaMapResolver_ClassifiesDisallowedReferencesConsistently(string disallowedRef, PublishingFailureKind expectedKind)
    {
        // Root map URI classification.
        var emptyResolver = new DitaMapResolver(static _ => null);
        PublishingException rootEx = Assert.Throws<PublishingException>(() => emptyResolver.Resolve(disallowedRef));
        Assert.Equal(expectedKind, rootEx.FailureKind);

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
        PublishingException hrefEx = Assert.Throws<PublishingException>(() => mapResolver.Resolve("main.ditamap"));
        Assert.Equal(expectedKind, hrefEx.FailureKind);
    }

    [Theory]
    [InlineData("file://host/share", "DOCBOOK_ASSEMBLY_NetworkSchemeProhibited")]
    [InlineData("file://host/share/ch1.xml", "DOCBOOK_ASSEMBLY_NetworkSchemeProhibited")]
    [InlineData("file:///etc/passwd", "DOCBOOK_ASSEMBLY_NetworkSchemeProhibited")]
    [InlineData("//host/share/ch1.xml", "DOCBOOK_ASSEMBLY_NetworkSchemeProhibited")]
    [InlineData("https://evil.example/ch1.xml", "DOCBOOK_ASSEMBLY_NetworkSchemeProhibited")]
    [InlineData(@"\\host\share\ch1.xml", "DOCBOOK_ASSEMBLY_PathTraversal")]
    [InlineData("/etc/passwd", "DOCBOOK_ASSEMBLY_PathTraversal")]
    [InlineData("../outside.xml", "DOCBOOK_ASSEMBLY_PathTraversal")]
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
        Assert.False(result.IsValid);
        Assert.Contains(result.Diagnostics, d => string.Equals(d.Code, expectedDiagnosticCode, StringComparison.Ordinal));
    }
}
