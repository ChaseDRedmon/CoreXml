using CoreXml.Internal.Reader;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class XmlTextLineBreakTests
{
    [TestCase("\n",1,true,1)]
    [TestCase("\r",1,false,0)]
    [TestCase("\r\n",1,false,0)]
    [TestCase("\r\n",2,true,2)]
    [TestCase("\rX",2,true,1)]
    [TestCase("\r\r",2,true,1)]
    [TestCase("\n\r",2,true,1)]
    public void NormalizesOnlyWhenTheWholeBreakIsKnown(string raw, int size, bool recognized, int consumed)
    {
        using var input = new Utf16ParserInput(new StringReader(raw + "<"), bufferSize: size);
        input.Peek().ShouldBe(raw[0]);
        int available = input.BufferedCharacters;
        input.TryReadBufferedTextCharacter(out char value).ShouldBe(recognized);
        value.ShouldBe(recognized ? '\n' : default);
        input.BufferedCharacters.ShouldBe(available - consumed);
        ((input.Location.Line, input.Location.Column)).ShouldBe((recognized ? 2 : 1, 1));
        input.Budget.DocumentCharacters.ShouldBe(size);
        input.Peek().ShouldBe((raw + "<")[consumed]);
    }

    [Test]
    public void CaptureAndEntityInputStayWithTheLexer()
    {
        using var captured = new Utf16ParserInput(new StringReader("\r\n!"));
        captured.BeginCapture();
        captured.Peek().ShouldBe('\r');
        captured.TryReadBufferedTextCharacter(out _).ShouldBeFalse();
        captured.Read().ShouldBe('\r');
        captured.Read().ShouldBe('\n');
        captured.EndCapture().ShouldBe("\n");

        using var nested = new Utf16ParserInput(new StringReader("text"));
        nested.PushEntity(new EntityDefinition("e", false, "\r\n", Line: int.MaxValue));
        nested.Peek().ShouldBe('\r');
        nested.TryReadBufferedTextCharacter(out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => nested.Read()).Code.ShouldBe(ParserErrorCode.LocationLimit);
        using var input11 = new Utf16ParserInput(new StringReader("\r\u0085"), xml11: true);
        input11.Peek().ShouldBe('\n');
        input11.TryReadBufferedTextCharacter(out _).ShouldBeFalse();
    }
    [TestCase(1,false)]
    [TestCase(2,true)]
    [TestCase(7,false)]
    [TestCase(31,true)]
    [TestCase(57,false)]
    [TestCase(512,true)]
    [TestCase(1024,false)]
    [TestCase(4096,true)]
    public async Task TextNodesPreservePhysicalLocationsAndReferencedCharacters(int cap, bool asynchronous)
    {
        string raw = string.Concat(Enumerable.Repeat("記録\r\nx\ry\n\r\r\n]]\r>&amp;&#xD;&#xA;\t", 211));
        string expected = string.Concat(Enumerable.Repeat("記録\nx\ny\n\n\n]]\n>&\r\n\t", 211));
        string xml = "<r>" + raw + "<tail/>\r\n\r\n</r>";
        foreach (bool fourth in new[] { false, true })
        {
            using var reference = new Utf16ConformanceXmlReader(new StringReader(xml), bufferSize: 1,
                allowDtd: true, fourthEdition: fourth);
            using var reader = new Utf16ConformanceXmlReader(new StringReader(xml), bufferSize: cap,
                documentLimit: xml.Length, fourthEdition: fourth);
            int textCount = 0;
            while (true)
            {
                bool more = reference.Read();
                (asynchronous ? await reader.ReadAsync() : reader.Read()).ShouldBe(more);
                if (!more) break;
                ((reader.NodeType, reader.Name, reader.Value, reader.LineNumber, reader.LinePosition)).ShouldBe((reference.NodeType, reference.Name, reference.Value, reference.LineNumber, reference.LinePosition));
                if (reader.NodeType == CoreXmlNodeType.Text)
                {
                    reader.Value.ShouldBe(expected);
                    textCount++;
                }
                if (reader.NodeType == CoreXmlNodeType.Whitespace) reader.Value.ShouldBe("\n\n");
            }
            textCount.ShouldBe(1);
            reader.Input.Budget.DocumentCharacters.ShouldBe(xml.Length);
        }
    }
    [TestCase("\r\n]]>")]
    [TestCase("\r\u0001")]
    [TestCase("\n&missing;")]
    public async Task FaultsAfterPhysicalBreaksKeepTheirLocation(string suffix)
    {
        string xml = "<r>" + string.Concat(Enumerable.Repeat("ok\r\n", 128)) + suffix + "</r>";
        using var reference = new Utf16ConformanceXmlReader(new StringReader(xml), bufferSize: 1);
        reference.Read().ShouldBeTrue();
        var expected = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => reference.Read());
        foreach (int size in new[] { 2, 13, 57, 1024 })
        {
            using var reader = new Utf16ConformanceXmlReader(new StringReader(xml), bufferSize: size);
            (await reader.ReadAsync()).ShouldBeTrue();
            var actual = await ShouldlyTestExtensions.ShouldThrowExactAsync<ParserFailure>(async () => { await reader.ReadAsync(); });
            ((actual.Code, actual.Location, actual.Message)).ShouldBe((expected.Code, expected.Location, expected.Message));
            reader.ReadState.ShouldBe(CoreXmlReadState.Error);
        }
    }
    [TestCase("\nC</r>",false)]
    [TestCase("C</r>",false)]
    [TestCase("\nC</r>",true)]
    public async Task SplitCarriageReturnWaitsForThePendingRead(string tail, bool cancel)
    {
        using var source = new SplitReader();
        using var reader = new Utf16ConformanceXmlReader(source);
        using var cancellation = new CancellationTokenSource();
        (await reader.ReadAsync()).ShouldBeTrue();
        var pending = reader.ReadAsync(cancellation.Token).AsTask();
        source.Calls.ShouldBe(2);
        if (cancel) cancellation.Cancel();
        pending.IsCompleted.ShouldBeFalse();
        source.Complete(tail);
        if (cancel)
        {
            var error = await Should.ThrowAsync<OperationCanceledException>(() => pending);
            error.CancellationToken.ShouldBe(cancellation.Token);
            reader.ReadState.ShouldBe(CoreXmlReadState.Error);
            return;
        }

        (await pending).ShouldBeTrue();
        reader.Value.ShouldBe("A\nB\nC");
        (await reader.ReadAsync()).ShouldBeTrue();
        reader.NodeType.ShouldBe(CoreXmlNodeType.EndElement);
        reader.LineNumber.ShouldBe(3);
        (await reader.ReadAsync()).ShouldBeFalse();
        source.Calls.ShouldBe(3);
        reader.Input.Budget.DocumentCharacters.ShouldBe(SplitReader.First.Length + tail.Length);
    }

    private sealed class SplitReader : TextReader
    {
        internal const string First = "<r>A\r\nB\r";
        private readonly TaskCompletionSource<int> _resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Memory<char> _pending;
        internal int Calls { get; private set; }

        public override ValueTask<int> ReadAsync(Memory<char> buffer, CancellationToken cancellationToken = default)
        {
            switch (++Calls)
            {
                case 1:
                    First.AsSpan().CopyTo(buffer.Span);
                    return ValueTask.FromResult(First.Length);
                case 2:
                    _pending = buffer;
                    return new ValueTask<int>(_resume.Task);
                case 3:
                    return ValueTask.FromResult(0);
                default:
                    throw new InvalidOperationException();
            }
        }

        internal void Complete(string tail)
        {
            tail.AsSpan().CopyTo(_pending.Span);
            _pending = default;
            _resume.SetResult(tail.Length);
        }
    }
}
