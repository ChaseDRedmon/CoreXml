using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using CoreXml.RelaxNg;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.RelaxNg.Tests;

public sealed class Med4DurationAndPipeReaderTests
{
    private const string DurationSchemaRnc = "element d { xsd:duration }";
    private const string SimpleRootRnc = "element r { text }";
    [TestCase("P1D2M3Y")]
    [TestCase("P1M2Y")]
    [TestCase("P1D1D")]
    [TestCase("P1Y1Y")]
    [TestCase("PT1S2M")]
    [TestCase("PT1M1H")]
    [TestCase("PT1S1S")]
    [TestCase("PT1S1.5S")]
    [TestCase("PT.S")]
    [TestCase("PT.5S")]
    [TestCase("-PT.5S")]
    [TestCase("PT5.S")]
    [TestCase("PT5.5S1H")]
    [TestCase("P")]
    [TestCase("PT")]
    [TestCase("P1DT")]
    [TestCase("P1.5D")]
    public void Issue1317_RelaxNg_XsdDuration_RejectsOutOfOrderDuplicateAndMalformedLiterals(string lexical)
    {
        RelaxNgSchema schema = RelaxNgSchema.CompileCompact(DurationSchemaRnc);
        RelaxNgValidationResult res = schema.Validate(Encoding.UTF8.GetBytes($"<d>{lexical}</d>"));
        res.IsValid.ShouldBeFalse($"Expected invalid xsd:duration '{lexical}'.");
    }
    [TestCase("P1Y2M3DT4H5M6.7S")]
    [TestCase("-P1DT0.5S")]
    [TestCase("P1Y")]
    [TestCase("P2M")]
    [TestCase("P3D")]
    [TestCase("PT0S")]
    [TestCase("PT0.5S")]
    public void Issue1317_RelaxNg_XsdDuration_AcceptsValidCanonicalOrderLiterals(string lexical)
    {
        RelaxNgSchema schema = RelaxNgSchema.CompileCompact(DurationSchemaRnc);
        RelaxNgValidationResult res = schema.Validate(Encoding.UTF8.GetBytes($"<d>{lexical}</d>"));
        res.IsValid.ShouldBeTrue($"Expected valid xsd:duration '{lexical}'.");
    }

    [Test]
    public async Task Issue1319_RelaxNg_ValidatePipeReaderAsync_CancelPendingRead_ThrowsOperationCanceledAndAdvancesReader()
    {
        RelaxNgSchema schema = RelaxNgSchema.CompileCompact(SimpleRootRnc);
        var pipe = new Pipe();

        Task<RelaxNgValidationResult> task = schema.ValidateAsync(pipe.Reader).AsTask();
        pipe.Reader.CancelPendingRead();

        await ShouldlyTestExtensions.ShouldThrowExactAsync<OperationCanceledException>(async () => await task);

        await pipe.Writer.WriteAsync(Encoding.UTF8.GetBytes("<r>ok</r>"));
        await pipe.Writer.CompleteAsync();
        RelaxNgValidationResult subsequent = await schema.ValidateAsync(pipe.Reader);
        subsequent.IsValid.ShouldBeTrue();
        await pipe.Reader.CompleteAsync();
    }

    [Test]
    public async Task Issue1319_RelaxNg_ValidatePipeReaderAsync_CustomCanceledResult_AdvancesOnceWithoutSpinning()
    {
        RelaxNgSchema schema = RelaxNgSchema.CompileCompact(SimpleRootRnc);
        var reader = new SingleCanceledPipeReader();

        await ShouldlyTestExtensions.ShouldThrowExactAsync<OperationCanceledException>(async () => await schema.ValidateAsync(reader));
        reader.ReadCalls.ShouldBe(1);
        reader.AdvanceCalls.ShouldBe(1);
    }

    [Test]
    public async Task Issue1319_RelaxNg_ValidatePipeReaderAsync_ExceptionDuringProcessing_StillAdvancesPipeReader()
    {
        RelaxNgSchema schema = RelaxNgSchema.CompileCompact(SimpleRootRnc);
        var pipe = new Pipe();

        byte[] utf16BomPayload = [0xFF, 0xFE, 0x3C, 0x00, 0x72, 0x00, 0x2F, 0x00, 0x3E, 0x00];
        await pipe.Writer.WriteAsync(utf16BomPayload);
        await pipe.Writer.CompleteAsync();

        await ShouldlyTestExtensions.ShouldThrowExactAsync<NotSupportedException>(async () => await schema.ValidateAsync(pipe.Reader));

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
