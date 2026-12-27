using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using System.Text.RegularExpressions;
using CoreXml.Schema;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Schema.Tests;

public sealed class Med4RegexAndPipeReaderTests
{
    private const string SimpleRootXsd = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema">
          <xs:element name="root" type="xs:string"/>
        </xs:schema>
        """;
    [TestCase("[[a].{10000000}")]
    [TestCase("[-[a].{10000000}")]
    [TestCase("[^-[a].{10000000}")]
    [TestCase("[!--[b].{10000000}")]
    [TestCase("[a[b]]")]
    [TestCase("[a-[b]c]")]
    [TestCase("[a-[b]")]
    [TestCase("[]")]
    [TestCase("[^]")]
    [TestCase("[a-[]]")]
    [TestCase("[unclosed")]
    [TestCase(@"a\")]
    [TestCase(@"[a\-[b]].{10000000}")]
    [TestCase("(?#[)a{10000000}(?#])")]
    [TestCase("(?x)#[\na{10000000}\n#]\n")]
    [TestCase("(?x:#[\na{10000000}\n#]\n)")]
    [TestCase("(?:a)")]
    [TestCase("(?i)a")]
    [TestCase("(?<n>a)")]
    [TestCase("(?")]
    public void Issue1316_XmlSchemaRegex_InvalidOrNestedBracketPatterns_ThrowSchemaCompileError(string pattern)
    {
        XmlSchemaException compileEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSchemaException>(() => XmlSchemaRegex.Compile(pattern));
        compileEx.ErrorCode.ShouldBe(XmlSchemaErrorCode.SchemaCompileError);

        XmlSchemaException translateEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSchemaException>(() => XmlSchemaRegex.TranslateToDotNetPattern(pattern));
        translateEx.ErrorCode.ShouldBe(XmlSchemaErrorCode.SchemaCompileError);
    }
    [TestCase(@"[\[].{10000000}")]
    [TestCase(@"[\]].{10000000}")]
    [TestCase("[a-[b]].{10000000}")]
    [TestCase("[a-[b-[c]]].{10000000}")]
    [TestCase("[a-z--[c]].{10000000}")]
    [TestCase(@"[\w-[0-9]].{10000000}")]
    public void Issue1316_XmlSchemaRegex_BalancedOrSubtractedClassFollowedByHugeQuantifier_ThrowsLimitExceeded(string pattern)
    {
        XmlSchemaException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSchemaException>(() => XmlSchemaRegex.Compile(pattern));
        ex.ErrorCode.ShouldBe(XmlSchemaErrorCode.LimitExceeded);
    }
    [TestCase("((a){101}){101}")]
    [TestCase("(((a){22}){22}){22}")]
    [TestCase("((a?){101}){101}")]
    public void Issue1316_XmlSchemaRegex_MultiplicativeNestedQuantifiers_ThrowSchemaCompileError(string pattern)
    {
        XmlSchemaException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSchemaException>(() => XmlSchemaRegex.Compile(pattern));
        ex.ErrorCode.ShouldBe(XmlSchemaErrorCode.SchemaCompileError);
    }

    [Test]
    public void Issue1316_XmlSchemaRegex_ValidSubtractionAndEscapedBrackets_CompileAndMatchAccurately()
    {
        Regex consonants = XmlSchemaRegex.Compile("[a-z-[aeiou]]");
        consonants.IsMatch("b").ShouldBeTrue();
        consonants.IsMatch("a").ShouldBeFalse();

        Regex nestedSub = XmlSchemaRegex.Compile("[a-z-[b-y-[m]]]");
        nestedSub.IsMatch("a").ShouldBeTrue();
        nestedSub.IsMatch("m").ShouldBeTrue();
        nestedSub.IsMatch("z").ShouldBeTrue();
        nestedSub.IsMatch("b").ShouldBeFalse();

        Regex escapedOpen = XmlSchemaRegex.Compile(@"[\[].");
        escapedOpen.IsMatch("[x").ShouldBeTrue();
        escapedOpen.IsMatch("[\n").ShouldBeFalse();
        escapedOpen.IsMatch("[\r").ShouldBeFalse();

        Regex hyphenAndSub = XmlSchemaRegex.Compile("[a-z--[c]]");
        hyphenAndSub.IsMatch("-").ShouldBeTrue();
        hyphenAndSub.IsMatch("a").ShouldBeTrue();
        hyphenAndSub.IsMatch("c").ShouldBeFalse();
    }

    [Test]
    public async Task Issue1319_ValidatePipeReaderAsync_CancelPendingRead_ThrowsOperationCanceledAndAdvancesReader()
    {
        XmlCompiledSchema schema = XmlCompiledSchema.Compile(SimpleRootXsd);
        var pipe = new Pipe();

        Task<XmlSchemaValidationResult> validationTask = schema.ValidateAsync(pipe.Reader).AsTask();
        pipe.Reader.CancelPendingRead();

        await ShouldlyTestExtensions.ShouldThrowExactAsync<OperationCanceledException>(async () => await validationTask);

        // PipeReader must not be left with an outstanding unadvanced read.
        await pipe.Writer.WriteAsync(Encoding.UTF8.GetBytes("<root>ok</root>"));
        await pipe.Writer.CompleteAsync();
        XmlSchemaValidationResult subsequent = await schema.ValidateAsync(pipe.Reader);
        subsequent.IsValid.ShouldBeTrue();
        await pipe.Reader.CompleteAsync();
    }

    [Test]
    public async Task Issue1319_ValidatePipeReaderAsync_CustomCanceledResult_AdvancesOnceWithoutSpinning()
    {
        XmlCompiledSchema schema = XmlCompiledSchema.Compile(SimpleRootXsd);
        var reader = new SingleCanceledPipeReader();

        await ShouldlyTestExtensions.ShouldThrowExactAsync<OperationCanceledException>(async () => await schema.ValidateAsync(reader));
        reader.ReadCalls.ShouldBe(1);
        reader.AdvanceCalls.ShouldBe(1);
    }

    [Test]
    public async Task Issue1319_ValidatePipeReaderAsync_ExceptionDuringProcessing_StillAdvancesPipeReader()
    {
        XmlCompiledSchema schema = XmlCompiledSchema.Compile(SimpleRootXsd);
        var pipe = new Pipe();

        // UTF-16LE BOM causes Utf8XmlReader to throw NotSupportedException, which is not caught by ProcessSequenceChunk.
        byte[] utf16BomPayload = [0xFF, 0xFE, 0x3C, 0x00, 0x72, 0x00, 0x2F, 0x00, 0x3E, 0x00];
        await pipe.Writer.WriteAsync(utf16BomPayload);
        await pipe.Writer.CompleteAsync();

        await ShouldlyTestExtensions.ShouldThrowExactAsync<NotSupportedException>(async () => await schema.ValidateAsync(pipe.Reader));

        // Subsequent ReadAsync/CompleteAsync must not throw InvalidOperationException("Reading is already in progress").
        ReadResult remaining = await pipe.Reader.ReadAsync();
        remaining.Buffer.Length.ShouldBe(utf16BomPayload.Length);
        pipe.Reader.AdvanceTo(remaining.Buffer.End);
        await pipe.Reader.CompleteAsync();
    }

    private sealed class SingleCanceledPipeReader : PipeReader
    {
        public int ReadCalls { get; private set; }
        public int AdvanceCalls { get; private set; }

        public override void AdvanceTo(SequencePosition consumed) => AdvanceCalls++;
        public override void AdvanceTo(SequencePosition consumed, SequencePosition examined) => AdvanceCalls++;
        public override void CancelPendingRead() { }
        public override void Complete(Exception? exception = null) { }

        public override ValueTask<ReadResult> ReadAsync(CancellationToken cancellationToken = default)
        {
            ReadCalls++;
            if (ReadCalls > 1)
                throw new InvalidOperationException("ValidatePipeReaderAsync spun after ReadResult.IsCanceled.");
            return new ValueTask<ReadResult>(new ReadResult(ReadOnlySequence<byte>.Empty, isCanceled: true, isCompleted: false));
        }

        public override bool TryRead(out ReadResult result)
        {
            result = default;
            return false;
        }
    }
}
