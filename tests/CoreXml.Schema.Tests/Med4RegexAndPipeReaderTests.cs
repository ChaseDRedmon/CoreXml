using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using System.Text.RegularExpressions;
using CoreXml.Schema;
using Xunit;

namespace CoreXml.Schema.Tests;

public sealed class Med4RegexAndPipeReaderTests
{
    private const string SimpleRootXsd = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema">
          <xs:element name="root" type="xs:string"/>
        </xs:schema>
        """;

    [Theory]
    [InlineData("[[a].{10000000}")]
    [InlineData("[-[a].{10000000}")]
    [InlineData("[^-[a].{10000000}")]
    [InlineData("[!--[b].{10000000}")]
    [InlineData("[a[b]]")]
    [InlineData("[a-[b]c]")]
    [InlineData("[a-[b]")]
    [InlineData("[]")]
    [InlineData("[^]")]
    [InlineData("[a-[]]")]
    [InlineData("[unclosed")]
    [InlineData(@"a\")]
    [InlineData(@"[a\-[b]].{10000000}")]
    [InlineData("(?#[)a{10000000}(?#])")]
    [InlineData("(?x)#[\na{10000000}\n#]\n")]
    [InlineData("(?x:#[\na{10000000}\n#]\n)")]
    [InlineData("(?:a)")]
    [InlineData("(?i)a")]
    [InlineData("(?<n>a)")]
    [InlineData("(?")]
    public void Issue1316_XmlSchemaRegex_InvalidOrNestedBracketPatterns_ThrowSchemaCompileError(string pattern)
    {
        XmlSchemaException compileEx = Assert.Throws<XmlSchemaException>(() => XmlSchemaRegex.Compile(pattern));
        Assert.Equal(XmlSchemaErrorCode.SchemaCompileError, compileEx.ErrorCode);

        XmlSchemaException translateEx = Assert.Throws<XmlSchemaException>(() => XmlSchemaRegex.TranslateToDotNetPattern(pattern));
        Assert.Equal(XmlSchemaErrorCode.SchemaCompileError, translateEx.ErrorCode);
    }

    [Theory]
    [InlineData(@"[\[].{10000000}")]
    [InlineData(@"[\]].{10000000}")]
    [InlineData("[a-[b]].{10000000}")]
    [InlineData("[a-[b-[c]]].{10000000}")]
    [InlineData("[a-z--[c]].{10000000}")]
    [InlineData(@"[\w-[0-9]].{10000000}")]
    public void Issue1316_XmlSchemaRegex_BalancedOrSubtractedClassFollowedByHugeQuantifier_ThrowsLimitExceeded(string pattern)
    {
        XmlSchemaException ex = Assert.Throws<XmlSchemaException>(() => XmlSchemaRegex.Compile(pattern));
        Assert.Equal(XmlSchemaErrorCode.LimitExceeded, ex.ErrorCode);
    }

    [Theory]
    [InlineData("((a){101}){101}")]
    [InlineData("(((a){22}){22}){22}")]
    [InlineData("((a?){101}){101}")]
    public void Issue1316_XmlSchemaRegex_MultiplicativeNestedQuantifiers_ThrowSchemaCompileError(string pattern)
    {
        XmlSchemaException ex = Assert.Throws<XmlSchemaException>(() => XmlSchemaRegex.Compile(pattern));
        Assert.Equal(XmlSchemaErrorCode.SchemaCompileError, ex.ErrorCode);
    }

    [Fact]
    public void Issue1316_XmlSchemaRegex_ValidSubtractionAndEscapedBrackets_CompileAndMatchAccurately()
    {
        Regex consonants = XmlSchemaRegex.Compile("[a-z-[aeiou]]");
        Assert.Matches(consonants, "b");
        Assert.DoesNotMatch(consonants, "a");

        Regex nestedSub = XmlSchemaRegex.Compile("[a-z-[b-y-[m]]]");
        Assert.Matches(nestedSub, "a");
        Assert.Matches(nestedSub, "m");
        Assert.Matches(nestedSub, "z");
        Assert.DoesNotMatch(nestedSub, "b");

        Regex escapedOpen = XmlSchemaRegex.Compile(@"[\[].");
        Assert.Matches(escapedOpen, "[x");
        Assert.DoesNotMatch(escapedOpen, "[\n");
        Assert.DoesNotMatch(escapedOpen, "[\r");

        Regex hyphenAndSub = XmlSchemaRegex.Compile("[a-z--[c]]");
        Assert.Matches(hyphenAndSub, "-");
        Assert.Matches(hyphenAndSub, "a");
        Assert.DoesNotMatch(hyphenAndSub, "c");
    }

    [Fact]
    public async Task Issue1319_ValidatePipeReaderAsync_CancelPendingRead_ThrowsOperationCanceledAndAdvancesReader()
    {
        XmlCompiledSchema schema = XmlCompiledSchema.Compile(SimpleRootXsd);
        var pipe = new Pipe();

        Task<XmlSchemaValidationResult> validationTask = schema.ValidateAsync(pipe.Reader).AsTask();
        pipe.Reader.CancelPendingRead();

        await Assert.ThrowsAsync<OperationCanceledException>(async () => await validationTask);

        // PipeReader must not be left with an outstanding unadvanced read.
        await pipe.Writer.WriteAsync(Encoding.UTF8.GetBytes("<root>ok</root>"));
        await pipe.Writer.CompleteAsync();
        XmlSchemaValidationResult subsequent = await schema.ValidateAsync(pipe.Reader);
        Assert.True(subsequent.IsValid);
        await pipe.Reader.CompleteAsync();
    }

    [Fact]
    public async Task Issue1319_ValidatePipeReaderAsync_CustomCanceledResult_AdvancesOnceWithoutSpinning()
    {
        XmlCompiledSchema schema = XmlCompiledSchema.Compile(SimpleRootXsd);
        var reader = new SingleCanceledPipeReader();

        await Assert.ThrowsAsync<OperationCanceledException>(async () => await schema.ValidateAsync(reader));
        Assert.Equal(1, reader.ReadCalls);
        Assert.Equal(1, reader.AdvanceCalls);
    }

    [Fact]
    public async Task Issue1319_ValidatePipeReaderAsync_ExceptionDuringProcessing_StillAdvancesPipeReader()
    {
        XmlCompiledSchema schema = XmlCompiledSchema.Compile(SimpleRootXsd);
        var pipe = new Pipe();

        // UTF-16LE BOM causes Utf8XmlReader to throw NotSupportedException, which is not caught by ProcessSequenceChunk.
        byte[] utf16BomPayload = [0xFF, 0xFE, 0x3C, 0x00, 0x72, 0x00, 0x2F, 0x00, 0x3E, 0x00];
        await pipe.Writer.WriteAsync(utf16BomPayload);
        await pipe.Writer.CompleteAsync();

        await Assert.ThrowsAsync<NotSupportedException>(async () => await schema.ValidateAsync(pipe.Reader));

        // Subsequent ReadAsync/CompleteAsync must not throw InvalidOperationException("Reading is already in progress").
        ReadResult remaining = await pipe.Reader.ReadAsync();
        Assert.Equal(utf16BomPayload.Length, remaining.Buffer.Length);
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
