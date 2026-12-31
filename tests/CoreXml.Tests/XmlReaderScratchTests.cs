using System.Runtime.InteropServices;
using System.Text;
using CoreXml.Internal.Reader;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class XmlReaderScratchTests
{
    [TestCase(5)]
    [TestCase(257)]
    [TestCase(513)]
    [TestCase(4095)]
    [TestCase(4096)]
    public void BucketCapacityDoesNotIncreaseThePhysicalRead(int size)
    {
        string data = new('x', 2 * size + 4);
        using var text = new StringReader(data);
        using var reader = new Utf16ConformanceXmlReader(text, bufferSize: size);
        reader.PrimeDecodedInput();
        reader.Input.BufferedCharacters.ShouldBe(size);
        reader.Input.Budget.DocumentCharacters.ShouldBe(size);
        reader.Close();
        text.ReadToEnd().Length.ShouldBe(data.Length - size);

        using var bytes = new MemoryStream(Encoding.UTF8.GetBytes(data));
        using var bridge = new XmlStreamTextReader(bytes, byteBufferSize: size);
        using var input = new Utf16ParserInput(bridge);
        bridge.Attach(input);
        input.Read().ShouldBe('x');
        bytes.Position.ShouldBe(4);
        bridge.CompleteEncoding(null);
        for (int i = 1; i < 4; i++) input.Read().ShouldBe('x');
        input.Peek().ShouldBe('x');
        bytes.Position.ShouldBe(4 + size);
    }
    [TestCase(257)]
    [TestCase(513)]
    [TestCase(4095)]
    public void QuotaProbeConsumesOnlyOneExcessCharacter(int size)
    {
        using var source = new StringReader("<r>" + new string('a', size - 2) + "suffix");
        using var reader = new Utf16ConformanceXmlReader(source, documentLimit: size, bufferSize: size);
        reader.PrimeDecodedInput();
        reader.Input.BufferedCharacters.ShouldBe(size);
        reader.Read().ShouldBeTrue();
        ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => reader.Read()).Code.ShouldBe(ParserErrorCode.DocumentLimit);
        source.ReadToEnd().ShouldBe("suffix");
        reader.Read().ShouldBeFalse();
    }
    [TestCase(true)]
    [TestCase(false)]
    public async Task CallerOverridesKeepPrivateExactDestinations(bool asynchronous)
    {
        const int Size = 257;
        const string Document = "<r>payload</r>";
        using var text = new InspectText(Document);
        using var bytes = new InspectBytes(Encoding.UTF8.GetBytes(Document));
        using var a = new Utf16ConformanceXmlReader(text, bufferSize: Size);
        using var b = new Utf16ConformanceXmlReader(bytes, bufferSize: Size, byteBufferSize: Size);
        foreach (var reader in new[] { a, b })
        {
            (asynchronous ? await reader.ReadAsync() : reader.Read()).ShouldBeTrue();
            (asynchronous ? await reader.ReadAsync() : reader.Read()).ShouldBeTrue();
            reader.Value.ShouldBe("payload");
            reader.Close();
            reader.Close();
        }
        text.Destination.ShouldNotBeNull();
        bytes.Destination.ShouldNotBeNull();
        text.Destination.Length.ShouldBe(Size);
        bytes.Destination.Length.ShouldBe(Size);
        text.ObservedSecondChar.ShouldBe('r');
        text.Destination.AsSpan().ContainsAnyExcept('\0').ShouldBeFalse();
        bytes.CanRead.ShouldBeTrue();
        bytes.Destination.AsSpan().ContainsAnyExcept((byte)0).ShouldBeFalse();
    }
    [TestCase(true)]
    [TestCase(false)]
    public async Task RejectedCloseKeepsAnOutstandingRefillAlive(bool lateFailure)
    {
        var gates = new P3RefillGates();
        using var stream = new P3AwaitedStream("<root/>", gates);
        using var reader = new Utf16ConformanceXmlReader(stream);
        Task<bool> pending = reader.ReadAsync();
        var gate = await gates.Next();
        var failure = new IOException("late");
        try
        {
            ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(reader.Close).Code.ShouldBe(ParserErrorCode.ReentrantOperation);
            pending.IsCompleted.ShouldBeFalse();
            gates.Active.ShouldBe(1);
            using var other = new Utf16ConformanceXmlReader(new StringReader("<other/>"));
            other.Read().ShouldBeTrue();
            other.Name.ShouldBe("other");
            other.Read().ShouldBeFalse();
        }
        finally
        {
            if (lateFailure) gate.TrySetException(failure);
            else gate.TrySetResult();
        }
        if (lateFailure)
            (await ShouldlyTestExtensions.ShouldThrowExactAsync<IOException>(() => pending.WaitAsync(P3RefillGates.Limit))).ShouldBeSameAs(failure);
        else
            (await ShouldlyTestExtensions.ShouldThrowExactAsync<ParserFailure>(() => pending.WaitAsync(P3RefillGates.Limit))).Code.ShouldBe(ParserErrorCode.ReentrantOperation);
        gates.Active.ShouldBe(0);
        reader.ReadState.ShouldBe(CoreXmlReadState.Error);
        reader.Close();
        reader.Close();
        stream.Closed.ShouldBeFalse();
    }

    [Test]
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
            error = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(reader.Close);
            pending.IsCompleted.ShouldBeFalse();
        }
        finally { gate.TrySetResult(); }
        (await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() => gates.Drive(pending))).ShouldBeSameAs(error);
        gates.Active.ShouldBe(0);
        reader.ReadState.ShouldBe(CoreXmlReadState.Error);
        reader.Read().ShouldBeFalse();
        reader.Close();
        reader.Close();
        reader.ReadState.ShouldBe(CoreXmlReadState.Closed);
        stream.Closed.ShouldBeFalse();
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task LiveEntitiesKeepTheParentFrameAcrossAnotherReader(bool asynchronous)
    {
        const string Xml = "<!DOCTYPE r [<!ENTITY e '<n/>'>]><r>&e;tail</r>";
        using var source = new MemoryStream(Encoding.UTF8.GetBytes(Xml));
        using var reader = new Utf16ConformanceXmlReader(source, allowDtd: true, bufferSize: 257, byteBufferSize: 257);
        bool nested = false, tail = false;
        while (asynchronous ? await reader.ReadAsync() : reader.Read())
        {
            if (reader.Name is "n")
            {
                nested = true;
                using var other = new Utf16ConformanceXmlReader(new MemoryStream("<other/>"u8.ToArray()),
                    bufferSize: 257, byteBufferSize: 257);
                other.Read().ShouldBeTrue();
                other.Read().ShouldBeFalse();
            }
            if (reader.NodeType == CoreXmlNodeType.Text)
            {
                reader.Value.ShouldBe("tail");
                tail = true;
            }
        }
        nested.ShouldBeTrue();
        tail.ShouldBeTrue();
        reader.Read().ShouldBeFalse();
        reader.Close();
        source.CanRead.ShouldBeTrue();
    }

    private sealed class InspectText(string data) : StringReader(data)
    {
        internal char[]? Destination;
        internal char ObservedSecondChar;

        public override int Read(char[] buffer, int index, int count)
        {
            bool first = Destination is null;
            Destination ??= buffer;
            int read = base.Read(buffer, index, count);
            if (first && read > 1)
                ObservedSecondChar = buffer[index + 1];
            return read;
        }

        public override ValueTask<int> ReadAsync(Memory<char> buffer, CancellationToken cancellationToken = default)
        {
            MemoryMarshal.TryGetArray<char>(buffer, out var segment).ShouldBeTrue();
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
            MemoryMarshal.TryGetArray<byte>(buffer, out var segment).ShouldBeTrue();
            return ValueTask.FromResult(Read(segment.Array!, segment.Offset, segment.Count));
        }
    }
}
