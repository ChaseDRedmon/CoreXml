using System.Buffers;
using System.IO.Pipelines;
using CoreXml.Serialization;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.SourceGeneration.Tests;

[XmlSerializable(typeof(SourceGenFailurePathDto))]
internal sealed partial class SourceGenFailurePathContext : XmlSerializerContext
{
}

public sealed class SourceGenFailurePathDto
{
    public List<int>? Items { get; set; }
    public string? Secret { get; set; }

    public string? ThrowMidWrite
    {
        get => throw new InvalidOperationException("boom mid write");
        set { }
    }
}

public sealed class SourceGenFailurePathTests
{
    [Test]
    public async Task PipeWriter_MidObjectThrow_ZeroesUncommittedSpanViaAbortAndDispose()
    {
        var dto = new SourceGenFailurePathDto
        {
            // > 32 items bypasses __IsSmallPipe_ (which would read ThrowMidWrite during preflight)
            // and routes through __WritePipeOpenPrefix_ -> __WritePipeBatch_ -> __WritePipeSlice_,
            // writing Secret into the uncommitted PipeWriter span before ThrowMidWrite throws.
            Items = Enumerable.Range(0, 40).ToList(),
            Secret = "PHI-UNCOMMITTED-999"
        };
        var backingWriter = new SpyPipeWriter();

        await Should.ThrowAsync<InvalidOperationException>(async () =>
            await XmlSerializer.SerializeAsync(backingWriter, dto, SourceGenFailurePathContext.Default));

        backingWriter.GetSpanCalls.ShouldBeGreaterThan(0);
        backingWriter.AdvancedBytes.ShouldBeGreaterThan(0);
        backingWriter.Backing.AsSpan().IndexOf("PHI-UNCOMMITTED-999"u8).ShouldBe(-1);
    }

    private sealed class SpyPipeWriter : PipeWriter
    {
        public byte[] Backing { get; } = new byte[65536];
        public int AdvancedBytes { get; private set; }
        public int GetSpanCalls { get; private set; }

        public override void Advance(int bytes) => AdvancedBytes += bytes;
        public override Memory<byte> GetMemory(int sizeHint = 0) => Backing.AsMemory(AdvancedBytes);
        public override Span<byte> GetSpan(int sizeHint = 0)
        {
            GetSpanCalls++;
            return Backing.AsSpan(AdvancedBytes);
        }
        public override void CancelPendingFlush() { }
        public override void Complete(Exception? exception = null) { }
        public override ValueTask<FlushResult> FlushAsync(CancellationToken cancellationToken = default)
            => new(new FlushResult(isCanceled: false, isCompleted: false));
    }
}
