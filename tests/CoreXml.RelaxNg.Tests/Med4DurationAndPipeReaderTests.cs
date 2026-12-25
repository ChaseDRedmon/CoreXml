using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using CoreXml.RelaxNg;
using Xunit;

namespace CoreXml.RelaxNg.Tests;

public sealed class Med4DurationAndPipeReaderTests
{
    private const string DurationSchemaRnc = "element d { xsd:duration }";
    private const string SimpleRootRnc = "element r { text }";

    [Theory]
    [InlineData("P1D2M3Y")]
    [InlineData("P1M2Y")]
    [InlineData("P1D1D")]
    [InlineData("P1Y1Y")]
    [InlineData("PT1S2M")]
    [InlineData("PT1M1H")]
    [InlineData("PT1S1S")]
    [InlineData("PT1S1.5S")]
    [InlineData("PT.S")]
    [InlineData("PT.5S")]
    [InlineData("-PT.5S")]
    [InlineData("PT5.S")]
    [InlineData("PT5.5S1H")]
    [InlineData("P")]
    [InlineData("PT")]
    [InlineData("P1DT")]
    [InlineData("P1.5D")]
    public void Issue1317_RelaxNg_XsdDuration_RejectsOutOfOrderDuplicateAndMalformedLiterals(string lexical)
    {
        RelaxNgSchema schema = RelaxNgSchema.CompileCompact(DurationSchemaRnc);
        RelaxNgValidationResult res = schema.Validate(Encoding.UTF8.GetBytes($"<d>{lexical}</d>"));
        Assert.False(res.IsValid, $"Expected invalid xsd:duration '{lexical}'.");
    }

    [Theory]
    [InlineData("P1Y2M3DT4H5M6.7S")]
    [InlineData("-P1DT0.5S")]
    [InlineData("P1Y")]
    [InlineData("P2M")]
    [InlineData("P3D")]
    [InlineData("PT0S")]
    [InlineData("PT0.5S")]
    public void Issue1317_RelaxNg_XsdDuration_AcceptsValidCanonicalOrderLiterals(string lexical)
    {
        RelaxNgSchema schema = RelaxNgSchema.CompileCompact(DurationSchemaRnc);
        RelaxNgValidationResult res = schema.Validate(Encoding.UTF8.GetBytes($"<d>{lexical}</d>"));
        Assert.True(res.IsValid, $"Expected valid xsd:duration '{lexical}'.");
    }

    [Fact]
    public async Task Issue1319_RelaxNg_ValidatePipeReaderAsync_CancelPendingRead_ThrowsOperationCanceledAndAdvancesReader()
    {
        RelaxNgSchema schema = RelaxNgSchema.CompileCompact(SimpleRootRnc);
        var pipe = new Pipe();

        Task<RelaxNgValidationResult> task = schema.ValidateAsync(pipe.Reader).AsTask();
        pipe.Reader.CancelPendingRead();

        await Assert.ThrowsAsync<OperationCanceledException>(async () => await task);

        await pipe.Writer.WriteAsync(Encoding.UTF8.GetBytes("<r>ok</r>"));
        await pipe.Writer.CompleteAsync();
        RelaxNgValidationResult subsequent = await schema.ValidateAsync(pipe.Reader);
        Assert.True(subsequent.IsValid);
        await pipe.Reader.CompleteAsync();
    }

    [Fact]
    public async Task Issue1319_RelaxNg_ValidatePipeReaderAsync_CustomCanceledResult_AdvancesOnceWithoutSpinning()
    {
        RelaxNgSchema schema = RelaxNgSchema.CompileCompact(SimpleRootRnc);
        var reader = new SingleCanceledPipeReader();

        await Assert.ThrowsAsync<OperationCanceledException>(async () => await schema.ValidateAsync(reader));
        Assert.Equal(1, reader.ReadCalls);
        Assert.Equal(1, reader.AdvanceCalls);
    }

    [Fact]
    public async Task Issue1319_RelaxNg_ValidatePipeReaderAsync_ExceptionDuringProcessing_StillAdvancesPipeReader()
    {
        RelaxNgSchema schema = RelaxNgSchema.CompileCompact(SimpleRootRnc);
        var pipe = new Pipe();

        byte[] utf16BomPayload = [0xFF, 0xFE, 0x3C, 0x00, 0x72, 0x00, 0x2F, 0x00, 0x3E, 0x00];
        await pipe.Writer.WriteAsync(utf16BomPayload);
        await pipe.Writer.CompleteAsync();

        await Assert.ThrowsAsync<NotSupportedException>(async () => await schema.ValidateAsync(pipe.Reader));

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
