using System.Text;
using CoreXml.RelaxNg.Nvdl;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.RelaxNg.Tests;

[TestFixture]
public sealed class RelaxNgAndNvdlFailurePathTests
{
    private sealed class CancelAfterFirstReadStream(byte[] payload, CancellationTokenSource cts) : Stream
    {
        private bool _served;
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
            if (_served)
                return ValueTask.FromResult(0);
            _served = true;
            payload.AsMemory().CopyTo(buffer);
            cts.Cancel();
            return ValueTask.FromResult(payload.Length);
        }
    }

    [Test]
    public async Task RelaxNgSchema_ValidateStreamAsync_ObservesCancellationDuringChunkValidation()
    {
        RelaxNgSchema schema = RelaxNgSchema.CompileCompact("element root { element item { text }* }");
        byte[] xml = Encoding.UTF8.GetBytes("<root><item>a</item><item>b</item></root>");
        using var cts = new CancellationTokenSource();
        await using var stream = new CancelAfterFirstReadStream(xml, cts);

        await Should.ThrowAsync<OperationCanceledException>(() =>
            schema.ValidateAsync(stream, cancellationToken: cts.Token).AsTask());
    }

    [Test]
    public void RelaxNgSchema_InvalidAttributeValue_TruncatesLongValueInDiagnostic()
    {
        RelaxNgSchema schema = RelaxNgSchema.CompileCompact("element root { attribute code { \"OK\" } }");
        string longSecret = new('Z', 200);
        RelaxNgValidationResult res = schema.Validate(Encoding.UTF8.GetBytes($"<root code=\"{longSecret}\"/>"));

        res.IsValid.ShouldBeFalse();
        res.Diagnostics[0].Message.ShouldNotContain(longSecret, Shouldly.Case.Sensitive);
    }

    [Test]
    public void NvdlCompiler_InvalidSubValidatorXsdOrSchematron_WrapsInRelaxNgException()
    {
        const string badInlineXsdNvdl = """
            <rules xmlns="http://purl.oclc.org/dsdl/nvdl/ns/structure/1.0">
              <namespace ns="urn:a">
                <validate schemaType="application/xsd+xml">
                  <schema>
                    <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema">
                      <xs:element name="bad" type="xs:NoSuchType"/>
                    </xs:schema>
                  </schema>
                </validate>
              </namespace>
            </rules>
            """;

        ShouldlyTestExtensions.ShouldThrowExact<RelaxNgException>(() =>
            NvdlSchema.Compile(Encoding.UTF8.GetBytes(badInlineXsdNvdl)));

        const string badInlineSchNvdl = """
            <rules xmlns="http://purl.oclc.org/dsdl/nvdl/ns/structure/1.0">
              <namespace ns="urn:a">
                <validate schemaType="application/schematron+xml">
                  <schema>
                    <sch:schema xmlns:sch="http://purl.oclc.org/dsdl/schematron">
                      <sch:pattern><sch:rule context="[invalid xpath"><sch:assert test="true()">ok</sch:assert></sch:rule></sch:pattern>
                    </sch:schema>
                  </schema>
                </validate>
              </namespace>
            </rules>
            """;

        ShouldlyTestExtensions.ShouldThrowExact<RelaxNgException>(() =>
            NvdlSchema.Compile(Encoding.UTF8.GetBytes(badInlineSchNvdl)));
    }

    [Test]
    public void NvdlCompiler_CumulativeInlineSchemaBytes_EnforcesMaxSchemaBytes()
    {
        string pad = new('a', 150);
        string nvdl = $$"""
            <rules xmlns="http://purl.oclc.org/dsdl/nvdl/ns/structure/1.0">
              <namespace ns="urn:a">
                <validate schemaType="application/relax-ng-compact-syntax">
                  <schema># {{pad}}
            element a { text }</schema>
                </validate>
              </namespace>
              <namespace ns="urn:b">
                <validate schemaType="application/relax-ng-compact-syntax">
                  <schema># {{pad}}
            element b { text }</schema>
                </validate>
              </namespace>
            </rules>
            """;

        RelaxNgException ex = ShouldlyTestExtensions.ShouldThrowExact<RelaxNgException>(() =>
            NvdlSchema.Compile(Encoding.UTF8.GetBytes(nvdl), new NvdlCompilationOptions { MaxSchemaBytes = 250 }));
        ex.ErrorCode.ShouldBe(RelaxNgErrorCode.LimitExceeded);
    }

    [Test]
    public async Task NvdlSchema_ValidateStreamAsync_MethodCancellationAfterBuffer_ThrowsOperationCanceled()
    {
        const string nvdl = """
            <rules xmlns="http://purl.oclc.org/dsdl/nvdl/ns/structure/1.0">
              <namespace ns="">
                <validate schemaType="application/relax-ng-compact-syntax">
                  <schema>element root { text }</schema>
                </validate>
              </namespace>
            </rules>
            """;
        NvdlSchema schema = NvdlSchema.Compile(Encoding.UTF8.GetBytes(nvdl));
        using var cts = new CancellationTokenSource();
        await using var stream = new CancelAfterFirstReadStream("<root>ok</root>"u8.ToArray(), cts);

        await Should.ThrowAsync<OperationCanceledException>(() =>
            schema.ValidateAsync(stream, cancellationToken: cts.Token).AsTask());
    }

    [Test]
    public void NvdlSchema_Validate_SchematronOptionsCancellation_ReturnsTruncatedResultWithoutThrowing()
    {
        const string nvdl = """
            <rules xmlns="http://purl.oclc.org/dsdl/nvdl/ns/structure/1.0">
              <namespace ns="urn:a">
                <validate schemaType="application/schematron+xml">
                  <schema>
                    <sch:schema xmlns:sch="http://purl.oclc.org/dsdl/schematron">
                      <sch:pattern>
                        <sch:rule context="*">
                          <sch:assert test="true()">ok</sch:assert>
                        </sch:rule>
                      </sch:pattern>
                    </sch:schema>
                  </schema>
                </validate>
              </namespace>
            </rules>
            """;

        NvdlSchema schema = NvdlSchema.Compile(Encoding.UTF8.GetBytes(nvdl));
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        NvdlValidationResult res = schema.Validate(
            "<root xmlns=\"urn:a\"><child/></root>"u8,
            new NvdlValidationOptions { CancellationToken = cts.Token });

        res.Truncated.ShouldBeTrue();
    }

    [Test]
    public void NvdlSchema_Validate_ProjectionLimitExceeded_RecordsDiagnosticWithoutThrowing()
    {
        const string nvdl = """
            <rules xmlns="http://purl.oclc.org/dsdl/nvdl/ns/structure/1.0">
              <namespace ns="urn:a">
                <validate schemaType="application/relax-ng-compact-syntax">
                  <schema>default namespace = "urn:a"
            element root { attribute a { text }?, attribute b { text }?, attribute c { text }?, text }</schema>
                </validate>
              </namespace>
            </rules>
            """;

        NvdlSchema schema = NvdlSchema.Compile(Encoding.UTF8.GetBytes(nvdl));
        // Input has 2 non-namespace attributes + xmlns (valid under Utf8XmlReader MaxAttributes=2),
        // while projection emits xmlns + a + b (3 total attributes -> MaxAttributesExceeded in Utf8XmlWriter).
        byte[] xml = "<root xmlns=\"urn:a\" a=\"1\" b=\"2\">ok</root>"u8.ToArray();
        NvdlValidationResult res = schema.Validate(
            xml,
            new NvdlValidationOptions
            {
                ReaderOptions = new Utf8XmlReaderOptions { MaxAttributes = 2 },
            });

        res.IsValid.ShouldBeFalse();
        res.Truncated.ShouldBeTrue();
        res.Diagnostics.Count.ShouldBeGreaterThan(0);
    }

    [Test]
    public void NvdlSchema_Validate_SchematronRuntimeError_RecordsStructuredDiagnosticWithoutThrowing()
    {
        const string nvdl = """
            <rules xmlns="http://purl.oclc.org/dsdl/nvdl/ns/structure/1.0">
              <namespace ns="urn:a">
                <validate schemaType="application/schematron+xml">
                  <schema>
                    <sch:schema xmlns:sch="http://purl.oclc.org/dsdl/schematron">
                      <sch:pattern>
                        <sch:rule context="*">
                          <sch:assert test="true()">ok</sch:assert>
                        </sch:rule>
                      </sch:pattern>
                    </sch:schema>
                  </schema>
                </validate>
              </namespace>
            </rules>
            """;

        NvdlSchema schema = NvdlSchema.Compile(Encoding.UTF8.GetBytes(nvdl));
        // 75 nested elements pass NVDL MaxDepth=256 and projection, then trigger SchematronException (MaxDepth=64) inside RunValidator.
        var sb = new StringBuilder();
        sb.Append("<root xmlns=\"urn:a\">");
        for (int i = 0; i < 75; i++) sb.Append("<a>");
        for (int i = 0; i < 75; i++) sb.Append("</a>");
        sb.Append("</root>");

        NvdlValidationResult res = schema.Validate(Encoding.UTF8.GetBytes(sb.ToString()));

        res.IsValid.ShouldBeFalse();
        res.Truncated.ShouldBeTrue();
        res.Diagnostics.ShouldContain(d => d.ValidatorKind == NvdlValidatorKind.Schematron);
    }
}
