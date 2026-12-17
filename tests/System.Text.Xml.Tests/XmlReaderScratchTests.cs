using System.Runtime.InteropServices;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class XmlReaderScratchTests
{
    [Theory]
    [InlineData(5)]
    [InlineData(257)]
    [InlineData(513)]
    [InlineData(4095)]
    [InlineData(4096)]
    public void BucketCapacityDoesNotIncreaseThePhysicalRead(int size)
    {
        string data = new('x', 2 * size + 4);
        using var text = new StringReader(data);
        using var reader = new StandardXmlReader(text, bufferSize: size);
        reader.PrimeDecodedInput();
        Assert.Equal(size, reader.Input.BufferedCharacters);
        Assert.Equal(size, reader.Input.Budget.DocumentCharacters);
        reader.Close();
        Assert.Equal(data.Length - size, text.ReadToEnd().Length);

        using var bytes = new MemoryStream(Encoding.UTF8.GetBytes(data));
        using var bridge = new XmlStreamTextReader(bytes, byteBufferSize: size);
        using var input = new ParserInput(bridge);
        bridge.Attach(input);
        Assert.Equal('x', input.Read());
        Assert.Equal(4, bytes.Position);
        bridge.CompleteEncoding(null);
        for (int i = 1; i < 4; i++) Assert.Equal('x', input.Read());
        Assert.Equal('x', input.Peek());
        Assert.Equal(4 + size, bytes.Position);
    }

    [Theory]
    [InlineData(257)]
    [InlineData(513)]
    [InlineData(4095)]
    public void QuotaProbeConsumesOnlyOneExcessCharacter(int size)
    {
        using var source = new StringReader("<r>" + new string('a', size - 2) + "suffix");
        using var reader = new StandardXmlReader(source, documentLimit: size, bufferSize: size);
        reader.PrimeDecodedInput();
        Assert.Equal(size, reader.Input.BufferedCharacters);
        Assert.True(reader.Read());
        Assert.Equal(ParserErrorCode.DocumentLimit, Assert.Throws<ParserFailure>(() => reader.Read()).Code);
        Assert.Equal("suffix", source.ReadToEnd());
        Assert.False(reader.Read());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CallerOverridesKeepPrivateExactDestinations(bool asynchronous)
    {
        const int Size = 257;
        const string Document = "<r>payload</r>";
        using var text = new InspectText(Document);
        using var bytes = new InspectBytes(Encoding.UTF8.GetBytes(Document));
        using var a = new StandardXmlReader(text, bufferSize: Size);
        using var b = new StandardXmlReader(bytes, bufferSize: Size, byteBufferSize: Size);
        foreach (var reader in new[] { a, b })
        {
            Assert.True(asynchronous ? await reader.ReadAsync() : reader.Read());
            Assert.True(asynchronous ? await reader.ReadAsync() : reader.Read());
            Assert.Equal("payload", reader.Value);
            reader.Close();
            reader.Close();
        }
        Assert.NotNull(text.Destination);
        Assert.NotNull(bytes.Destination);
        Assert.Equal(Size, text.Destination.Length);
        Assert.Equal(Size, bytes.Destination.Length);
        Assert.Equal('r', text.Destination[1]);
        Assert.True(bytes.CanRead);
        Assert.False(bytes.Destination.AsSpan().ContainsAnyExcept((byte)0));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RejectedCloseKeepsAnOutstandingRefillAlive(bool lateFailure)
    {
        var gates = new P3RefillGates();
        using var stream = new P3AwaitedStream("<root/>", gates);
        using var reader = new StandardXmlReader(stream);
        Task<bool> pending = reader.ReadAsync();
        var gate = await gates.Next();
        var failure = new IOException("late");
        try
        {
            Assert.Equal(ParserErrorCode.ReentrantOperation, Assert.Throws<ParserFailure>(reader.Close).Code);
            Assert.False(pending.IsCompleted);
            Assert.Equal(1, gates.Active);
            using var other = new StandardXmlReader(new StringReader("<other/>"));
            Assert.True(other.Read());
            Assert.Equal("other", other.Name);
            Assert.False(other.Read());
        }
        finally
        {
            if (lateFailure) gate.TrySetException(failure);
            else gate.TrySetResult();
        }
        if (lateFailure)
            Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => pending.WaitAsync(P3RefillGates.Limit)));
        else
            Assert.Equal(ParserErrorCode.ReentrantOperation,
                (await Assert.ThrowsAsync<ParserFailure>(() => pending.WaitAsync(P3RefillGates.Limit))).Code);
        Assert.Equal(0, gates.Active);
        Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
        reader.Close();
        reader.Close();
        Assert.False(stream.Closed);
    }

    [Fact]
    public async Task RejectedPublicClosePreservesTheFirstFailureThroughDisposal()
    {
        var gates = new P3RefillGates();
        using var stream = new P3AwaitedStream("<r/>", gates, chunk: 4);
        using var reader = new XmlSerializerOptions().CreatePublicByteReader(stream);
        Task<bool> pending = reader.ReadAsync();
        var gate = await gates.Next();
        InvalidOperationException error;
        try
        {
            error = Assert.Throws<InvalidOperationException>(reader.Close);
            Assert.False(pending.IsCompleted);
        }
        finally { gate.TrySetResult(); }
        Assert.Same(error, await Assert.ThrowsAsync<InvalidOperationException>(() => gates.Drive(pending)));
        Assert.Equal(0, gates.Active);
        Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
        Assert.False(reader.Read());
        reader.Close();
        reader.Close();
        Assert.Equal(CoreXmlReadState.Closed, reader.ReadState);
        Assert.False(stream.Closed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LiveEntitiesKeepTheParentFrameAcrossAnotherReader(bool asynchronous)
    {
        const string Xml = "<!DOCTYPE r [<!ENTITY e '<n/>'>]><r>&e;tail</r>";
        using var source = new MemoryStream(Encoding.UTF8.GetBytes(Xml));
        using var reader = new StandardXmlReader(source, allowDtd: true, bufferSize: 257, byteBufferSize: 257);
        bool nested = false, tail = false;
        while (asynchronous ? await reader.ReadAsync() : reader.Read())
        {
            if (reader.Name is "n")
            {
                nested = true;
                using var other = new StandardXmlReader(new MemoryStream("<other/>"u8.ToArray()),
                    bufferSize: 257, byteBufferSize: 257);
                Assert.True(other.Read());
                Assert.False(other.Read());
            }
            if (reader.NodeType == CoreXmlNodeType.Text)
            {
                Assert.Equal("tail", reader.Value);
                tail = true;
            }
        }
        Assert.True(nested);
        Assert.True(tail);
        Assert.False(reader.Read());
        reader.Close();
        Assert.True(source.CanRead);
    }

    private sealed class InspectText(string data) : StringReader(data)
    {
        internal char[]? Destination;

        public override int Read(char[] buffer, int index, int count)
        {
            Destination ??= buffer;
            return base.Read(buffer, index, count);
        }

        public override ValueTask<int> ReadAsync(Memory<char> buffer, CancellationToken cancellationToken = default)
        {
            Assert.True(MemoryMarshal.TryGetArray<char>(buffer, out var segment));
            return ValueTask.FromResult(Read(segment.Array!, segment.Offset, segment.Count));
        }
    }

    private sealed class InspectBytes(byte[] data) : MemoryStream(data, writable: false)
    {
        internal byte[]? Destination;

        public override int Read(byte[] buffer, int offset, int count)
        {
            Destination ??= buffer;
            return base.Read(buffer, offset, count);
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Assert.True(MemoryMarshal.TryGetArray<byte>(buffer, out var segment));
            return ValueTask.FromResult(Read(segment.Array!, segment.Offset, segment.Count));
        }
    }
}
