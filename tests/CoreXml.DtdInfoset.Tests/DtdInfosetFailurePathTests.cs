using System.Text;
using CoreXml.Catalogs;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.DtdInfoset.Tests;

[TestFixture]
public sealed class DtdInfosetFailurePathTests
{
    [Test]
    public void CatalogJailedDtdResolver_SynthesizedCatalogLimitExceeded_PrivacySafeDropsInnerException()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "stx-dtd-lim-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var sys = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i < 40; i++)
                sys[$"urn:example:dtd:{i}"] = $"dtd/file{i}.dtd";

            XmlCatalogException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
                CatalogJailedDtdResolver.FromDirectory(
                    tempDir,
                    systemMappings: sys,
                    options: new XmlCatalogOptions { MaxCatalogBytes = 128, PrivacySafeDiagnostics = true }));

            ex.FailureKind.ShouldBe(XmlCatalogFailureKind.LimitExceeded);
            ex.InnerException.ShouldBeNull();
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Test]
    public void CatalogJailedDtdResolver_IllegalXmlCharInMappingKey_WrapsInXmlCatalogException()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "stx-dtd-chr-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var sys = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["urn:bad\x01key"] = "dtd/a.dtd",
            };

            XmlCatalogException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
                CatalogJailedDtdResolver.FromDirectory(
                    tempDir,
                    systemMappings: sys,
                    options: new XmlCatalogOptions { PrivacySafeDiagnostics = true }));

            ex.FailureKind.ShouldBe(XmlCatalogFailureKind.SyntaxError);
            ex.InnerException.ShouldBeNull();
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Test]
    public void CatalogJailedDtdResolver_UnmappedScheme_RedactsSchemeWhenPrivacySafe()
    {
        CatalogJailedDtdResolver resolver = CatalogJailedDtdResolver.FromInMemoryCatalog(
            "<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"/>"u8.ToArray(),
            new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal));

        XmlCatalogException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
            resolver.Resolve(new XmlExternalResourceRequest(
                XmlExternalResourceKind.ExternalDtdSubset,
                entityName: null,
                publicId: null,
                systemId: "secretscheme99://evil.example/a.dtd")));

        ex.FailureKind.ShouldBe(XmlCatalogFailureKind.NetworkSchemeProhibited);
        ex.Message.ShouldNotContain("secretscheme99", Shouldly.Case.Sensitive);
    }

    [Test]
    public async Task DtdInfosetReader_ParseAsync_CancelAfterFirstStreamRead_ThrowsOperationCanceled()
    {
        using var cts = new CancellationTokenSource();
        await using var stream = new CancelAfterFirstChunkStream("<?xml version=\"1.0\"?><root>hi</root>"u8.ToArray(), cts);

        await Should.ThrowAsync<OperationCanceledException>(() =>
            DtdInfosetReader.ParseAsync(stream, new DtdInfosetOptions { AllowInternalSubset = false }, cts.Token).AsTask());
    }

    [Test]
    public void GuardedDtdInfosetXmlReader_DoubleDispose_IsIdempotentAndSafe()
    {
        string xml = $"<?xml version=\"1.0\"?><!--{new string('A', 2500)}--><root>ok</root>";
        using var sr = new StringReader(xml);
        CoreXmlReader reader = DtdInfosetReader.CreateReader(sr, new DtdInfosetOptions { AllowInternalSubset = false });
        reader.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
        reader.LocalName.ShouldBe("root");

        // Second Dispose must be a no-op (no double-return of PrefixChainTextReader pooled char[] buffer).
        reader.Dispose();
        Should.NotThrow(() => reader.Dispose());
    }

    [Test]
    public void NamedEntityAugmentingResolver_TrailerAppendingStream_SniffFaultRecovery_AllowsRetry()
    {
        byte[] dtd = "<!ENTITY greeting \"hello\">"u8.ToArray();
        using var inner = new FailOnceThenReadStream(dtd);
        using Stream appended = NamedEntityAugmentingResolver.CreateAppendedStream(
            inner,
            DtdNamedEntityTable.MathMlAndJats,
            "__stx_ne_test");

        byte[] buf = new byte[128];
        // First read faults during initial sniff; stream must not leave _sniffer/_trailer corrupted.
        Should.Throw<IOException>(() => appended.Read(buf, 0, buf.Length));

        // Subsequent reads must succeed and emit both the original DTD bytes and the named-entity trailer.
        using var output = new MemoryStream();
        int n;
        while ((n = appended.Read(buf, 0, buf.Length)) > 0)
            output.Write(buf, 0, n);

        string text = Encoding.UTF8.GetString(output.ToArray());
        text.ShouldContain("<!ENTITY greeting \"hello\">");
        text.ShouldContain("<!ENTITY ");
    }

    [Test]
    public async Task PrologRewriter_PrefixChainTextReader_ReadAsync_PreCanceledToken_ThrowsOperationCanceled()
    {
        string xml = $"<?xml version=\"1.0\"?><!--{new string('B', 2500)}--><root>ok</root>";
        using var sr = new StringReader(xml);
        PrologRewriter.RewriteResult<TextReader> rewritten = PrologRewriter.Rewrite(
            sr,
            allowInternalSubset: false,
            hasNamedEntities: false,
            wrapCustomExternalDoctype: false,
            maxCharactersInDocument: 100_000);
        try
        {
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            char[] buf = new char[64];
            await Should.ThrowAsync<OperationCanceledException>(() =>
                rewritten.Input.ReadAsync(buf.AsMemory(), cts.Token).AsTask());
        }
        finally
        {
            if (rewritten.OwnsInput)
                rewritten.Input.Dispose();
        }
    }

    private sealed class CancelAfterFirstChunkStream(byte[] data, CancellationTokenSource cts) : Stream
    {
        private int _offset;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_offset >= data.Length)
                return ValueTask.FromResult(0);
            int toCopy = Math.Min(8, Math.Min(buffer.Length, data.Length - _offset));
            data.AsMemory(_offset, toCopy).CopyTo(buffer);
            _offset += toCopy;
            cts.Cancel();
            return ValueTask.FromResult(toCopy);
        }
    }

    private sealed class FailOnceThenReadStream(byte[] data) : Stream
    {
        private bool _failedOnce;
        private int _offset;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (!_failedOnce)
            {
                _failedOnce = true;
                throw new IOException("Simulated sniff fault");
            }

            int remaining = data.Length - _offset;
            if (remaining <= 0)
                return 0;
            int toCopy = Math.Min(remaining, count);
            data.AsSpan(_offset, toCopy).CopyTo(buffer.AsSpan(offset, toCopy));
            _offset += toCopy;
            return toCopy;
        }
    }
}
