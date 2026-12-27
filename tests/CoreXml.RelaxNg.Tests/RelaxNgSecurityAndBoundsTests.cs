using System.Globalization;
using System.Text;
using CoreXml.RelaxNg;
using CoreXml.RelaxNg.Nvdl;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.RelaxNg.Tests;

public sealed class RelaxNgSecurityAndBoundsTests
{
    [Test]
    public void UnresolvedInclude_ExternalRef_AndNvdlSchema_FailClosed()
    {
        RelaxNgException ex1 = ShouldlyTestExtensions.ShouldThrowExact<RelaxNgException>(() =>
            RelaxNgSchema.CompileXml("<grammar xmlns=\"http://relaxng.org/ns/structure/1.0\"><include href=\"missing.rng\"/></grammar>"));
        ex1.ErrorCode.ShouldBe(RelaxNgErrorCode.UnresolvedResource);

        RelaxNgException ex2 = ShouldlyTestExtensions.ShouldThrowExact<RelaxNgException>(() =>
            RelaxNgSchema.CompileCompact("external \"missing.rnc\""));
        ex2.ErrorCode.ShouldBe(RelaxNgErrorCode.UnresolvedResource);

        RelaxNgException ex3 = ShouldlyTestExtensions.ShouldThrowExact<RelaxNgException>(() =>
            NvdlSchema.Compile("<rules xmlns=\"http://purl.oclc.org/dsdl/nvdl/ns/structure/1.0\"><namespace ns=\"urn:x\"><validate schema=\"missing.rng\"/></namespace></rules>"));
        ex3.ErrorCode.ShouldBe(RelaxNgErrorCode.UnresolvedResource);
    }

    [Test]
    public void CyclicInclude_ThrowsCyclicReference()
    {
        var resolver = new DictionaryRelaxNgResourceResolver()
            .Add("a.rng", "<grammar xmlns=\"http://relaxng.org/ns/structure/1.0\"><include href=\"b.rng\"/></grammar>")
            .Add("b.rng", "<grammar xmlns=\"http://relaxng.org/ns/structure/1.0\"><include href=\"a.rng\"/></grammar>");

        RelaxNgException ex = ShouldlyTestExtensions.ShouldThrowExact<RelaxNgException>(() =>
            RelaxNgSchema.CompileXml(
                "<grammar xmlns=\"http://relaxng.org/ns/structure/1.0\"><include href=\"a.rng\"/></grammar>",
                new RelaxNgCompilationOptions { ResourceResolver = resolver }));
        ex.ErrorCode.ShouldBe(RelaxNgErrorCode.CyclicReference);
    }

    [Test]
    public void UnguardedRecursion_AndDuplicateAttributes_FailRestrictionChecks()
    {
        RelaxNgException exCycle = ShouldlyTestExtensions.ShouldThrowExact<RelaxNgException>(() =>
            RelaxNgSchema.CompileCompact("""
                start = element root { loop }
                loop = loop
                """));
        exCycle.ErrorCode.ShouldBe(RelaxNgErrorCode.InvalidGrammarRestriction);

        RelaxNgException exDupAttr = ShouldlyTestExtensions.ShouldThrowExact<RelaxNgException>(() =>
            RelaxNgSchema.CompileCompact("""
                start = element root { attribute a { text }, attribute a { text } }
                """));
        exDupAttr.ErrorCode.ShouldBe(RelaxNgErrorCode.InvalidGrammarRestriction);

        RelaxNgException exAttrInAttr = ShouldlyTestExtensions.ShouldThrowExact<RelaxNgException>(() =>
            RelaxNgSchema.CompileCompact("""
                start = element root { attribute a { attribute b { text } } }
                """));
        exAttrInAttr.ErrorCode.ShouldBe(RelaxNgErrorCode.InvalidGrammarRestriction);
    }

    [Test]
    public void PathologicalInterleave_HitsDerivativeBudgetCleanly()
    {
        // 12-way optional interleave of identical/overlapping elements creates combinatorial derivative explosion
        var sb = new StringBuilder("start = element r { ");
        for (int i = 0; i < 12; i++)
        {
            if (i > 0) sb.Append(" & ");
            sb.Append(CultureInfo.InvariantCulture, $"element a{i} {{ empty }}?");
        }
        sb.Append(" }");

        RelaxNgSchema schema = RelaxNgSchema.CompileCompact(sb.ToString());
        var doc = new StringBuilder("<r>");
        for (int i = 11; i >= 0; i--)
            doc.Append(CultureInfo.InvariantCulture, $"<a{i}/>");
        doc.Append("</r>");

        RelaxNgValidationResult res = schema.Validate(
            doc.ToString(),
            new RelaxNgValidationOptions { MaxActiveDerivativeStates = 32, MaxDerivativeSteps = 500 });
        res.IsValid.ShouldBeFalse();
        res.Truncated.ShouldBeTrue();
        res.Diagnostics.Any(d => d.ErrorCode == RelaxNgErrorCode.LimitExceeded).ShouldBeTrue();
    }

    [Test]
    public void ReDoSPattern_ExecutesLinearly_AndBackreferencesFailClosed()
    {
        const string redosRnc = """
            element s { xsd:string { pattern = "(a+)+b" } }
            """;
        RelaxNgSchema schema = RelaxNgSchema.CompileCompact(redosRnc);
        string attack = "<s >" + new string('a', 5_000) + "!</s>";
        RelaxNgValidationResult res = schema.Validate(attack);
        res.IsValid.ShouldBeFalse();

        // Backreference is unsupported in RegexOptions.NonBacktracking and MUST fail closed (never fall back).
        const string backrefRnc = """
            element s { xsd:string { pattern = "(a)\1" } }
            """;
        RelaxNgException ex = ShouldlyTestExtensions.ShouldThrowExact<RelaxNgException>(() => RelaxNgSchema.CompileCompact(backrefRnc));
        ex.ErrorCode.ShouldBe(RelaxNgErrorCode.SchemaCompileError);

        // Pattern exceeding MaxRegexPatternLength fails closed with LimitExceeded.
        RelaxNgException exLen = ShouldlyTestExtensions.ShouldThrowExact<RelaxNgException>(() =>
            RelaxNgSchema.CompileCompact(
                "element s { xsd:string { pattern = \"abcdefghij\" } }",
                new RelaxNgCompilationOptions { MaxRegexPatternLength = 4 }));
        exLen.ErrorCode.ShouldBe(RelaxNgErrorCode.LimitExceeded);
    }

    [Test]
    public void MaxDepth_MaxDocumentBytes_MaxSections_AndCancellation_Enforced()
    {
        RelaxNgSchema tree = RelaxNgSchema.CompileCompact("start = n\nn = element n { n* }");

        RelaxNgValidationResult depthRes = tree.Validate("<n><n><n><n/></n></n></n>", new RelaxNgValidationOptions { MaxDepth = 2 });
        depthRes.IsValid.ShouldBeFalse();
        depthRes.Diagnostics.Any(d => d.ErrorCode == RelaxNgErrorCode.LimitExceeded).ShouldBeTrue();

        RelaxNgValidationResult byteRes = tree.Validate("<n><n/></n>", new RelaxNgValidationOptions { MaxDocumentBytes = 4 });
        byteRes.IsValid.ShouldBeFalse();
        byteRes.Diagnostics.Any(d => d.ErrorCode == RelaxNgErrorCode.LimitExceeded).ShouldBeTrue();

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        RelaxNgValidationResult cancelRes = tree.Validate("<n/>", new RelaxNgValidationOptions { CancellationToken = cts.Token });
        cancelRes.IsValid.ShouldBeFalse();
        cancelRes.Diagnostics.Any(d => d.ErrorCode == RelaxNgErrorCode.Cancelled).ShouldBeTrue();

        NvdlSchema nvdl = NvdlSchema.Compile("""
            <rules xmlns="http://purl.oclc.org/dsdl/nvdl/ns/structure/1.0">
              <namespace ns="urn:a"><allow/></namespace>
              <namespace ns="urn:b"><allow/></namespace>
            </rules>
            """);
        NvdlValidationResult secRes = nvdl.Validate(
            "<a xmlns=\"urn:a\"><b xmlns=\"urn:b\"><c xmlns=\"urn:a\"/></b></a>",
            new NvdlValidationOptions { MaxSections = 2 });
        secRes.IsValid.ShouldBeFalse();
        secRes.Diagnostics.Any(d => string.Equals(d.Code, "stx-limit-max-sections", StringComparison.Ordinal)).ShouldBeTrue();

        // NvdlValidationOptions.MaxDepth upper clamp prevents unbounded C# call-stack recursion
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() =>
            nvdl.Validate("<a xmlns=\"urn:a\"/>", new NvdlValidationOptions { MaxDepth = 2048 }));

        // NVDL Schematron sub-schema honors MaxSchemaBytes cap across Schematron <include>
        const string nvdlWithSch = """
            <rules xmlns="http://purl.oclc.org/dsdl/nvdl/ns/structure/1.0">
              <namespace ns="urn:a">
                <validate schemaType="application/schematron+xml">
                  <schema xmlns="http://purl.oclc.org/dsdl/schematron">
                    <include href="inc.sch"/>
                    <pattern><rule context="*"><assert test="true()">ok</assert></rule></pattern>
                  </schema>
                </validate>
              </namespace>
            </rules>
            """;
        string largeInc = "<pattern xmlns=\"http://purl.oclc.org/dsdl/schematron\" id=\"p2\">" +
                          new string(' ', 2048) +
                          "<rule context=\"*\"><assert test=\"true()\">ok</assert></rule></pattern>";
        var nvdlRes = new DictionaryRelaxNgResourceResolver().Add("inc.sch", Encoding.UTF8.GetBytes(largeInc));
        Should.Throw<Exception>(() => NvdlSchema.Compile(nvdlWithSch, new NvdlCompilationOptions
        {
            ResourceResolver = nvdlRes,
            MaxSchemaBytes = 1024,
        }));
    }

    [Test]
    public async Task Issue1253_StreamingRelaxNgValidation_DripIncompleteComment_RunsInLinearTime()
    {
        RelaxNgSchema grammar = RelaxNgSchema.CompileXml("""
            <element name="Order" xmlns="http://relaxng.org/ns/structure/1.0">
              <text/>
            </element>
            """);

        const int bodyLen = 1_024 * 1024;
        var sb = new StringBuilder(bodyLen);
        while (sb.Length < bodyLen)
            sb.Append("a > ' \" < / b ");
        string commentBody = sb.ToString(0, bodyLen);

        byte[] validBytes = Encoding.UTF8.GetBytes($"<Order><!--{commentBody}-->ok</Order>");
        byte[] unclosedBytes = Encoding.UTF8.GetBytes($"<Order><!--{commentBody}");

        using (var syncDrip = new DripStream(validBytes, 128))
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            RelaxNgValidationResult r = grammar.Validate(syncDrip);
            sw.Stop();
            r.IsValid.ShouldBeTrue();
            (sw.ElapsedMilliseconds < 2_000).ShouldBeTrue($"RelaxNg sync drip took {sw.ElapsedMilliseconds} ms");
        }

        await using (var asyncDrip = new DripStream(unclosedBytes, 128))
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            RelaxNgValidationResult r = await grammar.ValidateAsync(asyncDrip);
            sw.Stop();
            r.IsValid.ShouldBeFalse();
            r.Diagnostics.Any(static d => d.ErrorCode == RelaxNgErrorCode.XmlSyntaxError).ShouldBeTrue();
            (sw.ElapsedMilliseconds < 2_000).ShouldBeTrue($"RelaxNg async drip took {sw.ElapsedMilliseconds} ms");
        }

        var pipe = new System.IO.Pipelines.Pipe(new System.IO.Pipelines.PipeOptions(pauseWriterThreshold: 0, resumeWriterThreshold: 0));
        var swPipe = System.Diagnostics.Stopwatch.StartNew();
        ValueTask<RelaxNgValidationResult> pipeTask = grammar.ValidateAsync(pipe.Reader);
        for (int off = 0; off < validBytes.Length; off += 128)
            await pipe.Writer.WriteAsync(validBytes.AsMemory(off, Math.Min(128, validBytes.Length - off)));
        await pipe.Writer.CompleteAsync();
        RelaxNgValidationResult pipeRes = await pipeTask;
        swPipe.Stop();
        pipeRes.IsValid.ShouldBeTrue();
        (swPipe.ElapsedMilliseconds < 2_000).ShouldBeTrue($"RelaxNg PipeReader drip took {swPipe.ElapsedMilliseconds} ms");
    }

    [Test]
    public void Issue1278_DepthClamps_AndIterativeMakeChoice_PreventStackOverflow()
    {
        const string simpleRng = "<element name='r' xmlns='http://relaxng.org/ns/structure/1.0'><empty/></element>";
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() =>
            RelaxNgSchema.CompileXml(simpleRng, new RelaxNgCompilationOptions { MaxRecursionDepth = 1025 }));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() =>
            RelaxNgSchema.CompileXml(simpleRng, new RelaxNgCompilationOptions { MaxIncludeDepth = 1025 }));

        RelaxNgSchema compiled = RelaxNgSchema.CompileXml(simpleRng, new RelaxNgCompilationOptions { MaxRecursionDepth = 1024, MaxIncludeDepth = 1024 });
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() =>
            compiled.Validate("<r/>", new RelaxNgValidationOptions { MaxDepth = 1025 }));
        compiled.Validate("<r/>", new RelaxNgValidationOptions { MaxDepth = 1024 }).IsValid.ShouldBeTrue();

        // Build a wide 400-branch ambiguous choice whose derivative chains through MakeChoice/CollectChoiceItems.
        var sb = new StringBuilder("<element name='r' xmlns='http://relaxng.org/ns/structure/1.0'><choice>");
        for (int i = 0; i < 400; i++)
        {
            sb.Append("<group><element name='a'><empty/></element><element name='b")
              .Append(i)
              .Append("'><empty/></element></group>");
        }
        sb.Append("</choice></element>");

        RelaxNgSchema wideChoice = RelaxNgSchema.CompileXml(sb.ToString(), new RelaxNgCompilationOptions { DetectAmbiguity = false });
        var wideOpts = new RelaxNgValidationOptions { MaxActiveDerivativeStates = 8_192 };
        RelaxNgValidationResult valid = wideChoice.Validate("<r><a/><b399/></r>", wideOpts);
        valid.IsValid.ShouldBeTrue();
        RelaxNgValidationResult invalid = wideChoice.Validate("<r><a/><missing/></r>", wideOpts);
        invalid.IsValid.ShouldBeFalse();
    }

    private sealed class DripStream(byte[] data, int chunk) : Stream
    {
        private int _pos;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_pos >= data.Length) return 0;
            int n = Math.Min(Math.Min(count, chunk), data.Length - _pos);
            data.AsSpan(_pos, n).CopyTo(buffer.AsSpan(offset, n));
            _pos += n;
            return n;
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_pos >= data.Length) return ValueTask.FromResult(0);
            int n = Math.Min(Math.Min(buffer.Length, chunk), data.Length - _pos);
            data.AsMemory(_pos, n).CopyTo(buffer);
            _pos += n;
            return ValueTask.FromResult(n);
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
