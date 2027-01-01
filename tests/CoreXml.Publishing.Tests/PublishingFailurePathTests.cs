using System.Text;
using CoreXml.Catalogs;
using CoreXml.DtdInfoset;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Publishing.Tests;

public sealed class PublishingFailurePathTests
{
    [Test]
    public void OnixFeedReader_FaultedLatch_RejectsSubsequentReadsAfterFailure()
    {
        const string badOnix = """
            <ONIXMessage release="3.1">
              <Header/><Header/>
              <Product><RecordReference>AFTER-FAULT</RecordReference></Product>
            </ONIXMessage>
            """;

        using var ms = new MemoryStream(Encoding.UTF8.GetBytes(badOnix));
        using var reader = OnixFeedReader.Open(ms);

        PublishingException first = ShouldlyTestExtensions.ShouldThrowExact<PublishingException>(() =>
            reader.TryReadNextProduct(out _));
        first.FailureKind.ShouldBe(PublishingFailureKind.DuplicateDefinition);

        // Subsequent call must fail immediately due to _faulted latch rather than resuming dirty state.
        PublishingException second = ShouldlyTestExtensions.ShouldThrowExact<PublishingException>(() =>
            reader.TryReadNextProduct(out _));
        second.FailureKind.ShouldBe(PublishingFailureKind.InvalidXml);
        second.InnerException.ShouldBeNull();
    }

    [Test]
    public void OnixFeedReader_PrivacySafeDiagnosticsDefaultAndOptOut()
    {
        const string badRoot = "<WrongSecretRootMarker/>";

        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(badRoot)))
        using (var reader = OnixFeedReader.Open(ms))
        {
            PublishingException safeEx = ShouldlyTestExtensions.ShouldThrowExact<PublishingException>(() =>
                reader.TryReadNextProduct(out _));
            safeEx.Message.ShouldNotContain("WrongSecretRootMarker", Shouldly.Case.Sensitive);
            safeEx.InnerException.ShouldBeNull();
        }

        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(badRoot)))
        using (var reader = OnixFeedReader.Open(ms, new OnixFeedReaderOptions { PrivacySafeDiagnostics = false }))
        {
            PublishingException verboseEx = ShouldlyTestExtensions.ShouldThrowExact<PublishingException>(() =>
                reader.TryReadNextProduct(out _));
            verboseEx.Message.ShouldContain("WrongSecretRootMarker", Shouldly.Case.Sensitive);
        }
    }

    [Test]
    public void PublishingProfileValidator_ValidateJatsWithCatalogDtd_WrapsMalformedAndCatalogErrors()
    {
        byte[] catalogXml = "<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"/>"u8.ToArray();
        CatalogJailedDtdResolver dtdResolver = CatalogJailedDtdResolver.FromInMemoryCatalog(
            catalogXml,
            new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal));

        byte[] malformedJats = "<article><unclosed>"u8.ToArray();
        PublishingException ex = ShouldlyTestExtensions.ShouldThrowExact<PublishingException>(() =>
            PublishingProfileValidator.ValidateJatsWithCatalogDtd(malformedJats, dtdResolver));

        ex.FailureKind.ShouldBe(PublishingFailureKind.InvalidXml);
        ex.InnerException.ShouldBeNull();
    }

    [Test]
    public void DitaMapResolver_InvalidMapXml_RespectsPrivacySafeDiagnostics()
    {
        var files = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
        {
            ["secret/map.ditamap"] = "<map><broken"u8.ToArray(),
        };

        var safeResolver = new DitaMapResolver(uri => files.TryGetValue(uri, out ReadOnlyMemory<byte> b) ? b : null);
        PublishingException safeEx = ShouldlyTestExtensions.ShouldThrowExact<PublishingException>(() =>
            safeResolver.Resolve("secret/map.ditamap"));
        safeEx.FailureKind.ShouldBe(PublishingFailureKind.InvalidXml);
        safeEx.InnerException.ShouldBeNull();
        safeEx.Message.ShouldNotContain("secret/map.ditamap", Shouldly.Case.Sensitive);

        var verboseResolver = new DitaMapResolver(
            uri => files.TryGetValue(uri, out ReadOnlyMemory<byte> b) ? b : null,
            new DitaMapOptions { PrivacySafeDiagnostics = false });
        PublishingException verboseEx = ShouldlyTestExtensions.ShouldThrowExact<PublishingException>(() =>
            verboseResolver.Resolve("secret/map.ditamap"));
        verboseEx.FailureKind.ShouldBe(PublishingFailureKind.InvalidXml);
        verboseEx.InnerException.ShouldNotBeNull();
    }

    [Test]
    public void DocBookAssemblyProcessor_InvalidXml_RespectsPrivacySafeDiagnostics()
    {
        XmlCatalog catalog = XmlCatalog.Parse("<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"/>"u8);
        var restricted = new CatalogRestrictedResolver(catalog, _ => null);
        var includeResolver = new CatalogIncludeResolver(restricted);

        byte[] badDocBook = "<book xmlns=\"http://docbook.org/ns/docbook\"><unclosed>"u8.ToArray();

        PublishingException safeEx = ShouldlyTestExtensions.ShouldThrowExact<PublishingException>(() =>
            DocBookAssemblyProcessor.Process(badDocBook, includeResolver, new DocBookProcessOptions { BaseUri = "secret/book.xml" }));
        safeEx.FailureKind.ShouldBe(PublishingFailureKind.InvalidXml);
        safeEx.InnerException.ShouldBeNull();
        safeEx.Message.ShouldNotContain("secret/book.xml", Shouldly.Case.Sensitive);

        PublishingException verboseEx = ShouldlyTestExtensions.ShouldThrowExact<PublishingException>(() =>
            DocBookAssemblyProcessor.Process(badDocBook, includeResolver, new DocBookProcessOptions { BaseUri = "secret/book.xml", PrivacySafeDiagnostics = false }));
        verboseEx.FailureKind.ShouldBe(PublishingFailureKind.InvalidXml);
        verboseEx.InnerException.ShouldNotBeNull();
    }
}
