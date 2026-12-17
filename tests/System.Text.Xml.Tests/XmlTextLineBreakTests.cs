using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class XmlTextLineBreakTests
{
    [Theory]
    [InlineData("\n", 1, true, 1)]
    [InlineData("\r", 1, false, 0)]
    [InlineData("\r\n", 1, false, 0)]
    [InlineData("\r\n", 2, true, 2)]
    [InlineData("\rX", 2, true, 1)]
    [InlineData("\r\r", 2, true, 1)]
    [InlineData("\n\r", 2, true, 1)]
    public void NormalizesOnlyWhenTheWholeBreakIsKnown(string raw, int size, bool recognized, int consumed)
    {
        using var input = new ParserInput(new StringReader(raw + "<"), bufferSize: size);
        Assert.Equal(raw[0], input.Peek());
        int available = input.BufferedCharacters;
        Assert.Equal(recognized, input.TryReadBufferedTextCharacter(out char value));
        Assert.Equal(recognized ? '\n' : default, value);
        Assert.Equal(available - consumed, input.BufferedCharacters);
        Assert.Equal((recognized ? 2 : 1, 1), (input.Location.Line, input.Location.Column));
        Assert.Equal(size, input.Budget.DocumentCharacters);
        Assert.Equal((raw + "<")[consumed], input.Peek());
    }

    [Fact]
    public void CaptureAndEntityInputStayWithTheLexer()
    {
        using var captured = new ParserInput(new StringReader("\r\n!"));
        captured.BeginCapture();
        Assert.Equal('\r', captured.Peek());
        Assert.False(captured.TryReadBufferedTextCharacter(out _));
        Assert.Equal('\r', captured.Read());
        Assert.Equal('\n', captured.Read());
        Assert.Equal("\n", captured.EndCapture());

        using var nested = new ParserInput(new StringReader("text"));
        nested.PushEntity(new EntityDefinition("e", false, "\r\n", Line: int.MaxValue));
        Assert.Equal('\r', nested.Peek());
        Assert.False(nested.TryReadBufferedTextCharacter(out _));
        Assert.Equal(ParserErrorCode.LocationLimit, Assert.Throws<ParserFailure>(() => nested.Read()).Code);
        using var input11 = new ParserInput(new StringReader("\r\u0085"), xml11: true);
        Assert.Equal('\n', input11.Peek());
        Assert.False(input11.TryReadBufferedTextCharacter(out _));
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, true)]
    [InlineData(7, false)]
    [InlineData(31, true)]
    [InlineData(57, false)]
    [InlineData(512, true)]
    [InlineData(1024, false)]
    [InlineData(4096, true)]
    public async Task TextNodesPreservePhysicalLocationsAndReferencedCharacters(int cap, bool asynchronous)
    {
        string raw = string.Concat(Enumerable.Repeat("記録\r\nx\ry\n\r\r\n]]\r>&amp;&#xD;&#xA;\t", 211));
        string expected = string.Concat(Enumerable.Repeat("記録\nx\ny\n\n\n]]\n>&\r\n\t", 211));
        string xml = "<r>" + raw + "<tail/>\r\n\r\n</r>";
        foreach (bool fourth in new[] { false, true })
        {
            using var reference = new StandardXmlReader(new StringReader(xml), bufferSize: 1,
                allowDtd: true, fourthEdition: fourth);
            using var reader = new StandardXmlReader(new StringReader(xml), bufferSize: cap,
                documentLimit: xml.Length, fourthEdition: fourth);
            int textCount = 0;
            while (true)
            {
                bool more = reference.Read();
                Assert.Equal(more, asynchronous ? await reader.ReadAsync() : reader.Read());
                if (!more) break;
                Assert.Equal((reference.NodeType, reference.Name, reference.Value, reference.LineNumber, reference.LinePosition),
                    (reader.NodeType, reader.Name, reader.Value, reader.LineNumber, reader.LinePosition));
                if (reader.NodeType == CoreXmlNodeType.Text)
                {
                    Assert.Equal(expected, reader.Value);
                    textCount++;
                }
                if (reader.NodeType == CoreXmlNodeType.Whitespace) Assert.Equal("\n\n", reader.Value);
            }
            Assert.Equal(1, textCount);
            Assert.Equal(xml.Length, reader.Input.Budget.DocumentCharacters);
        }
    }

    [Theory]
    [InlineData("\r\n]]>")]
    [InlineData("\r\u0001")]
    [InlineData("\n&missing;")]
    public async Task FaultsAfterPhysicalBreaksKeepTheirLocation(string suffix)
    {
        string xml = "<r>" + string.Concat(Enumerable.Repeat("ok\r\n", 128)) + suffix + "</r>";
        using var reference = new StandardXmlReader(new StringReader(xml), bufferSize: 1);
        Assert.True(reference.Read());
        var expected = Assert.Throws<ParserFailure>(() => reference.Read());
        foreach (int size in new[] { 2, 13, 57, 1024 })
        {
            using var reader = new StandardXmlReader(new StringReader(xml), bufferSize: size);
            Assert.True(await reader.ReadAsync());
            var actual = await Assert.ThrowsAsync<ParserFailure>(async () => { await reader.ReadAsync(); });
            Assert.Equal((expected.Code, expected.Location, expected.Message), (actual.Code, actual.Location, actual.Message));
            Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
        }
    }

    [Theory]
    [InlineData("\nC</r>", false)]
    [InlineData("C</r>", false)]
    [InlineData("\nC</r>", true)]
    public async Task SplitCarriageReturnWaitsForThePendingRead(string tail, bool cancel)
    {
        using var source = new SplitReader();
        using var reader = new StandardXmlReader(source);
        using var cancellation = new CancellationTokenSource();
        Assert.True(await reader.ReadAsync());
        var pending = reader.ReadAsync(cancellation.Token).AsTask();
        Assert.Equal(2, source.Calls);
        if (cancel) cancellation.Cancel();
        Assert.False(pending.IsCompleted);
        source.Complete(tail);
        if (cancel)
        {
            var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
            Assert.Equal(cancellation.Token, error.CancellationToken);
            Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
            return;
        }

        Assert.True(await pending);
        Assert.Equal("A\nB\nC", reader.Value);
        Assert.True(await reader.ReadAsync());
        Assert.Equal(CoreXmlNodeType.EndElement, reader.NodeType);
        Assert.Equal(3, reader.LineNumber);
        Assert.False(await reader.ReadAsync());
        Assert.Equal(3, source.Calls);
        Assert.Equal(SplitReader.First.Length + tail.Length, reader.Input.Budget.DocumentCharacters);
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
