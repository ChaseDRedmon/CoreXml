using System.Text;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Catalogs.Tests;

[TestFixture]
public sealed class CatalogFailurePathTests
{
    private sealed class FaultingStream(Exception error) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => throw error;
    }

    [Test]
    public void XmlCatalog_ParseStream_WrapsIoExceptionRespectingPrivacySafeDiagnostics()
    {
        using var stream = new FaultingStream(new IOException("DISK_SECRET_PATH_/var/data/secret.xml"));
        XmlCatalogException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
            XmlCatalog.Parse(stream, new XmlCatalogOptions { PrivacySafeDiagnostics = true }));

        ex.FailureKind.ShouldBe(XmlCatalogFailureKind.IoError);
        ex.InnerException.ShouldBeNull();
        ex.Message.ShouldNotContain("DISK_SECRET_PATH", Shouldly.Case.Sensitive);
    }

    [Test]
    public void XmlCatalog_InvalidPreferAttribute_PrivacySafeDoesNotEchoUntrustedValue()
    {
        const string secret = "UNTRUSTED_PREFER_SECRET_XYZ";
        string xml = $"<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\" prefer=\"{secret}\"/>";

        XmlCatalogException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
            XmlCatalog.Parse(xml, new XmlCatalogOptions { PrivacySafeDiagnostics = true }));

        ex.FailureKind.ShouldBe(XmlCatalogFailureKind.InvalidEntry);
        ex.Message.ShouldNotContain(secret, Shouldly.Case.Sensitive);
    }

    [Test]
    public void XmlCatalog_ProhibitedScheme_PrivacySafeDoesNotEchoUntrustedScheme()
    {
        const string xml = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <system systemId="urn:x" uri="mysecretscheme42://host/file.dtd"/>
            </catalog>
            """;

        var opts = new XmlCatalogOptions { PrivacySafeDiagnostics = true };
        XmlCatalog catalog = XmlCatalog.Parse(xml, opts);
        var resolver = new CatalogRestrictedResolver(catalog, _ => null, opts);

        XmlCatalogException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
            resolver.ResolveSystemBytes("urn:x", out _, out _));

        ex.FailureKind.ShouldBe(XmlCatalogFailureKind.NetworkSchemeProhibited);
        ex.Message.ShouldNotContain("mysecretscheme42", Shouldly.Case.Sensitive);
    }
}
