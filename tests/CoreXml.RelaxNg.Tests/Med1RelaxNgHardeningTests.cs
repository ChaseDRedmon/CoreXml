using System.IO.Pipelines;
using System.Text;
using CoreXml;
using CoreXml.RelaxNg;
using CoreXml.RelaxNg.Nvdl;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.RelaxNg.Tests;

public sealed class Med1RelaxNgHardeningTests
{
    private const string ValidRng = "<element name='r' xmlns='http://relaxng.org/ns/structure/1.0'><text/></element>";
    private const string ValidRnc = "element r { text }";
    private const string ValidNvdl = "<rules xmlns='http://purl.oclc.org/dsdl/nvdl/ns/structure/1.0'><namespace ns=''><allow/></namespace></rules>";

    // ---- #1304: RelaxNgCompactParser strict UTF-8 regression tests ----

    [Test]
    public void RelaxNgCompactParser_MalformedUtf8Bytes_ThrowsRelaxNgExceptionCompactSyntaxError()
    {
        byte[][] malformed =
        [
            [.. "element r { text } # "u8, 0xFF],
            [.. "element r { text } # "u8, 0xC0, 0xAF],
            [.. "element r { text } # "u8, 0xE2, 0x82],
        ];

        foreach (byte[] payload in malformed)
        {
            RelaxNgException compactEx = ShouldlyTestExtensions.ShouldThrowExact<RelaxNgException>(() => RelaxNgSchema.CompileCompact(payload));
            compactEx.ErrorCode.ShouldBe(RelaxNgErrorCode.CompactSyntaxError);

            RelaxNgException autoEx = ShouldlyTestExtensions.ShouldThrowExact<RelaxNgException>(() => RelaxNgSchema.Compile(payload, RelaxNgSyntax.Auto));
            autoEx.ErrorCode.ShouldBe(RelaxNgErrorCode.CompactSyntaxError);
        }
    }

    // ---- #1305: Leading U+FEFF rejected across string entry points ----

    [Test]
    public void RelaxNgAndNvdl_StringEntryPoints_RejectLeadingUfeff()
    {
        ShouldlyTestExtensions.ShouldThrowExact<RelaxNgException>(() => RelaxNgSchema.Compile("\uFEFF" + ValidRng));
        ShouldlyTestExtensions.ShouldThrowExact<RelaxNgException>(() => RelaxNgSchema.CompileXml("\uFEFF" + ValidRng));
        ShouldlyTestExtensions.ShouldThrowExact<RelaxNgException>(() => RelaxNgSchema.CompileCompact("\uFEFF" + ValidRnc));

        var resolver = new DictionaryRelaxNgResourceResolver();
        ShouldlyTestExtensions.ShouldThrowExact<RelaxNgException>(() => resolver.Add("bom.rng", "\uFEFF" + ValidRng));

        ShouldlyTestExtensions.ShouldThrowExact<RelaxNgException>(() => NvdlSchema.Compile("\uFEFF" + ValidNvdl));

        RelaxNgSchema rng = RelaxNgSchema.CompileXml(ValidRng);
        RelaxNgValidationResult rngRes = rng.Validate("\uFEFF<r>ok</r>");
        rngRes.IsValid.ShouldBeFalse();
        rngRes.Diagnostics.Any(d => d.ErrorCode == RelaxNgErrorCode.XmlSyntaxError).ShouldBeTrue();

        NvdlSchema nvdl = NvdlSchema.Compile(ValidNvdl);
        NvdlValidationResult nvdlRes = nvdl.Validate("\uFEFF<r>ok</r>");
        nvdlRes.IsValid.ShouldBeFalse();
        nvdlRes.Diagnostics.Any(d => string.Equals(d.Code, "xml-well-formed", StringComparison.Ordinal)).ShouldBeTrue();

        // UTF-8 BOM byte spans remain valid.
        byte[] bomBytes = [0xEF, 0xBB, 0xBF, .. "<r>ok</r>"u8];
        rng.Validate(bomBytes).IsValid.ShouldBeTrue();
        nvdl.Validate(bomBytes).IsValid.ShouldBeTrue();
    }

    // ---- #1307: Reject <?xml version="1.1"?> under XmlVersion.Xml10 ----

    [Test]
    public async Task RelaxNgAndNvdl_RejectXml11DeclarationUnderXml10()
    {
        ShouldlyTestExtensions.ShouldThrowExact<RelaxNgException>(() => RelaxNgSchema.CompileXml("<?xml version=\"1.1\"?>" + ValidRng));
        ShouldlyTestExtensions.ShouldThrowExact<RelaxNgException>(() => RelaxNgSchema.CompileXml(Encoding.UTF8.GetBytes("<?xml version=\"1.1\"?>" + ValidRng)));
        ShouldlyTestExtensions.ShouldThrowExact<RelaxNgException>(() => NvdlSchema.Compile("<?xml version=\"1.1\"?>" + ValidNvdl));
        ShouldlyTestExtensions.ShouldThrowExact<RelaxNgException>(() => NvdlSchema.Compile(Encoding.UTF8.GetBytes("<?xml version=\"1.1\"?>" + ValidNvdl)));

        RelaxNgSchema rng = RelaxNgSchema.CompileXml(ValidRng);
        NvdlSchema nvdl = NvdlSchema.Compile(ValidNvdl);

        const string xml11Doc = "<?xml version=\"1.1\"?><r>ok</r>";
        byte[] xml11Utf8 = Encoding.UTF8.GetBytes(xml11Doc);
        byte[] xml11BomUtf8 = [0xEF, 0xBB, 0xBF, .. xml11Utf8];

        AssertInvalidRng(rng.Validate(xml11Doc));
        AssertInvalidRng(rng.Validate(xml11Utf8));
        AssertInvalidRng(rng.Validate(xml11BomUtf8));
        AssertInvalidRng(rng.Validate(xml11Utf8.AsMemory()));

        using (var ms = new MemoryStream(xml11Utf8))
            AssertInvalidRng(rng.Validate(ms));

        using (var trickle = new OneByteReadStream(xml11Utf8))
            AssertInvalidRng(rng.Validate(trickle));

        using (var ms = new MemoryStream(xml11Utf8))
            AssertInvalidRng(await rng.ValidateAsync(ms));

        using (var trickle = new OneByteReadStream(xml11BomUtf8))
            AssertInvalidRng(await rng.ValidateAsync(trickle));

        var pipe = new Pipe();
        await pipe.Writer.WriteAsync(xml11Utf8);
        await pipe.Writer.CompleteAsync();
        AssertInvalidRng(await rng.ValidateAsync(pipe.Reader));
        await pipe.Reader.CompleteAsync();

        var reader = new Utf8XmlReader(xml11Utf8, isFinalBlock: true);
        AssertInvalidRng(rng.Validate(ref reader));

        // Normal XML 1.0 streams/pipes still validate cleanly after prefix peeking.
        byte[] validUtf8 = "<r>ok</r>"u8.ToArray();
        using (var trickleOk = new OneByteReadStream(validUtf8))
            rng.Validate(trickleOk).IsValid.ShouldBeTrue();
        using (var trickleOkAsync = new OneByteReadStream(validUtf8))
            (await rng.ValidateAsync(trickleOkAsync)).IsValid.ShouldBeTrue();

        var okPipe = new Pipe();
        await okPipe.Writer.WriteAsync(validUtf8);
        await okPipe.Writer.CompleteAsync();
        (await rng.ValidateAsync(okPipe.Reader)).IsValid.ShouldBeTrue();
        await okPipe.Reader.CompleteAsync();

        nvdl.Validate(xml11Doc).IsValid.ShouldBeFalse();
        nvdl.Validate(xml11Utf8).IsValid.ShouldBeFalse();
    }

    [Test]
    public async Task NvdlStreamingOverloads_RejectXml11DeclarationWithXmlVersionCode()
    {
        NvdlSchema nvdl = NvdlSchema.Compile(ValidNvdl);
        byte[][] xml11Payloads =
        [
            Encoding.UTF8.GetBytes("<?xml version=\"1.1\"?><r>ok</r>"),
            [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("<?xml version='1.1'?><r>ok</r>")],
            Encoding.UTF8.GetBytes("<?xml" + new string(' ', 300) + "version=\"1.1\"?><r>ok</r>"),
        ];

        foreach (byte[] payload in xml11Payloads)
        {
            AssertInvalidNvdlXmlVersion(nvdl.Validate(payload));
            AssertInvalidNvdlXmlVersion(nvdl.Validate(payload.AsMemory()));

            using (var ms = new MemoryStream(payload))
                AssertInvalidNvdlXmlVersion(nvdl.Validate(ms));

            using (var ms = new MemoryStream(payload))
                AssertInvalidNvdlXmlVersion(NvdlDispatcher.Validate(nvdl, ms));

            using (var ms = new MemoryStream(payload))
                AssertInvalidNvdlXmlVersion(await nvdl.ValidateAsync(ms));

            using (var ms = new MemoryStream(payload))
                AssertInvalidNvdlXmlVersion(await NvdlDispatcher.ValidateAsync(nvdl, ms));

            var pipe = new Pipe();
            await pipe.Writer.WriteAsync(payload);
            await pipe.Writer.CompleteAsync();
            AssertInvalidNvdlXmlVersion(await nvdl.ValidateAsync(pipe.Reader));
            await pipe.Reader.CompleteAsync();

            var dispatchPipe = new Pipe();
            await dispatchPipe.Writer.WriteAsync(payload);
            await dispatchPipe.Writer.CompleteAsync();
            AssertInvalidNvdlXmlVersion(await NvdlDispatcher.ValidateAsync(nvdl, dispatchPipe.Reader));
            await dispatchPipe.Reader.CompleteAsync();
        }
    }

    [Test]
    public async Task RelaxNgStreamingOverloads_LongWhitespaceInXml11Declaration_StillRejected()
    {
        RelaxNgSchema rng = RelaxNgSchema.CompileXml(ValidRng);
        string longWsXml11 = "<?xml" + new string(' ', 300) + "version=\"1.1\"?><r>ok</r>";
        byte[] payload = Encoding.UTF8.GetBytes(longWsXml11);

        AssertInvalidRng(rng.Validate(longWsXml11));
        AssertInvalidRng(rng.Validate(payload));
        AssertInvalidRng(rng.Validate(payload.AsMemory()));

        using (var ms = new MemoryStream(payload))
            AssertInvalidRng(rng.Validate(ms));

        using (var ms = new MemoryStream(payload))
            AssertInvalidRng(await rng.ValidateAsync(ms));

        var pipe = new Pipe();
        await pipe.Writer.WriteAsync(payload);
        await pipe.Writer.CompleteAsync();
        AssertInvalidRng(await rng.ValidateAsync(pipe.Reader));
        await pipe.Reader.CompleteAsync();

        var reader = new Utf8XmlReader(payload, isFinalBlock: true);
        AssertInvalidRng(rng.Validate(ref reader));
    }

    [Test]
    public void RelaxNgIncludeAndExternalRef_Xml11SubSchema_ThrowsRelaxNgExceptionXmlSyntaxError()
    {
        const string xml11SubGrammar = "<?xml version=\"1.1\"?><grammar xmlns='http://relaxng.org/ns/structure/1.0'><start><element name='r'><text/></element></start></grammar>";
        const string xml11SubPattern = "<?xml version=\"1.1\"?><element name='r' xmlns='http://relaxng.org/ns/structure/1.0'><text/></element>";

        var resolver = new DictionaryRelaxNgResourceResolver()
            .Add("sub-grammar.rng", Encoding.UTF8.GetBytes(xml11SubGrammar))
            .Add("sub-pattern.rng", Encoding.UTF8.GetBytes(xml11SubPattern));

        var opts = new RelaxNgCompilationOptions { ResourceResolver = resolver };

        const string includeHost = "<grammar xmlns='http://relaxng.org/ns/structure/1.0'><include href='sub-grammar.rng'/></grammar>";
        RelaxNgException incEx = ShouldlyTestExtensions.ShouldThrowExact<RelaxNgException>(() => RelaxNgSchema.CompileXml(includeHost, opts));
        incEx.ErrorCode.ShouldBe(RelaxNgErrorCode.XmlSyntaxError);

        const string extRefHost = "<externalRef xmlns='http://relaxng.org/ns/structure/1.0' href='sub-pattern.rng'/>";
        RelaxNgException extEx = ShouldlyTestExtensions.ShouldThrowExact<RelaxNgException>(() => RelaxNgSchema.CompileXml(extRefHost, opts));
        extEx.ErrorCode.ShouldBe(RelaxNgErrorCode.XmlSyntaxError);

        const string nvdlHost = "<rules xmlns='http://purl.oclc.org/dsdl/nvdl/ns/structure/1.0'><namespace ns=''><validate schema='sub-pattern.rng'/></namespace></rules>";
        RelaxNgException nvdlEx = ShouldlyTestExtensions.ShouldThrowExact<RelaxNgException>(() =>
            NvdlSchema.Compile(nvdlHost, new NvdlCompilationOptions { ResourceResolver = resolver }));
        nvdlEx.ErrorCode.ShouldBe(RelaxNgErrorCode.XmlSyntaxError);
    }

    [Test]
    public void RelaxNgCompactParser_SingleUtf8BomAccepted_DoubleUtf8BomRejected()
    {
        byte[] singleBom = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(ValidRnc)];
        RelaxNgSchema ok = RelaxNgSchema.CompileCompact(singleBom);
        ok.Validate("<r>ok</r>").IsValid.ShouldBeTrue();

        byte[] doubleBom = [0xEF, 0xBB, 0xBF, 0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(ValidRnc)];
        RelaxNgException compactEx = ShouldlyTestExtensions.ShouldThrowExact<RelaxNgException>(() => RelaxNgSchema.CompileCompact(doubleBom));
        compactEx.ErrorCode.ShouldBe(RelaxNgErrorCode.CompactSyntaxError);

        RelaxNgException autoEx = ShouldlyTestExtensions.ShouldThrowExact<RelaxNgException>(() => RelaxNgSchema.Compile(doubleBom, RelaxNgSyntax.Auto));
        autoEx.ErrorCode.ShouldBe(RelaxNgErrorCode.CompactSyntaxError);
    }

    private static void AssertInvalidNvdlXmlVersion(NvdlValidationResult result)
    {
        result.IsValid.ShouldBeFalse();
        result.Diagnostics.Any(d => string.Equals(d.Code, "xml-version", StringComparison.Ordinal)).ShouldBeTrue();
    }

    private static void AssertInvalidRng(RelaxNgValidationResult result)
    {
        result.IsValid.ShouldBeFalse();
        result.Diagnostics.Any(d => d.ErrorCode == RelaxNgErrorCode.XmlSyntaxError).ShouldBeTrue();
    }

    private sealed class OneByteReadStream(byte[] data) : Stream
    {
        private int _pos;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _pos; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_pos >= data.Length || count <= 0) return 0;
            buffer[offset] = data[_pos++];
            return 1;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_pos >= data.Length || buffer.IsEmpty) return ValueTask.FromResult(0);
            buffer.Span[0] = data[_pos++];
            return ValueTask.FromResult(1);
        }
    }
}
