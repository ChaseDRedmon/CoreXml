using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class XmlTextStorageTests
{
    [Theory]
    [InlineData(17, false)]
    [InlineData(513, true)]
    [InlineData(1024, false)]
    [InlineData(4096, true)]
    [InlineData(8192, false)]
    [InlineData(65536, true)]
    public async Task RunsAndLexerOutputStayInOrder(int buffer, bool asynchronous)
    {
        string first = new('é', 4093);
        string second = new('字', 8193);
        string last = new('y', 65537);
        string escaped = string.Concat(Enumerable.Repeat("&#x20;", 1025));
        string xml = $"<r>{first}\r\n&amp;{second}😀]{escaped}{last}&#xD;<e/>ok</r>";
        using var source = new StringReader(xml);
        using var reader = new StandardXmlReader(source, bufferSize: buffer, documentLimit: xml.Length);
        async Task Next(CoreXmlNodeType type)
        {
            Assert.True(asynchronous ? await reader.ReadAsync() : reader.Read());
            Assert.Equal(type, reader.NodeType);
        }

        await Next(CoreXmlNodeType.Element);
        await Next(CoreXmlNodeType.Text);
        string retained = reader.Value;
        Assert.Equal(first + "\n&" + second + "😀]" + new string(' ', 1025) + last + "\r", retained);
        Assert.Equal(1, reader.LineNumber);
        Assert.Equal(4, reader.LinePosition);
        await Next(CoreXmlNodeType.Element);
        Assert.True(reader.IsEmptyElement);
        Assert.Equal(2, reader.LineNumber);
        await Next(CoreXmlNodeType.Text);
        Assert.Equal("ok", reader.Value);
        await Next(CoreXmlNodeType.EndElement);
        Assert.False(asynchronous ? await reader.ReadAsync() : reader.Read());
        Assert.Equal(xml.Length, reader.Input.Budget.DocumentCharacters);
        Assert.Equal(0, reader.Input.Budget.EntityCharacters);
        Assert.EndsWith(last + "\r", retained, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WholeAndSplitWhitespaceRetainTheirNodeKind(bool preserve)
    {
        string tag = preserve ? "<r xml:space='preserve'>" : "<r>";
        foreach (int length in new[] { 1, 1023, 1024, 1025, 4095, 4096, 28672, 65537 })
        {
            string pad = new(' ', length);
            using var source = new StringReader(tag + pad + "<e/>" + pad + "x</r>");
            using var reader = new StandardXmlReader(source);
            Assert.True(await reader.ReadAsync());
            Assert.True(await reader.ReadAsync());
            Assert.Equal(preserve ? CoreXmlNodeType.SignificantWhitespace : CoreXmlNodeType.Whitespace, reader.NodeType);
            Assert.Equal(pad, reader.Value);
            Assert.True(await reader.ReadAsync());
            Assert.Equal("e", reader.Name);
            Assert.True(await reader.ReadAsync());
            Assert.Equal(CoreXmlNodeType.Text, reader.NodeType);
            Assert.Equal(pad + "x", reader.Value);
            Assert.True(await reader.ReadAsync());
            Assert.False(await reader.ReadAsync());
        }
    }

    [Theory]
    [InlineData("]]>")]
    [InlineData("&bad;")]
    [InlineData("&#0;")]
    [InlineData("\uFFFF")]
    [InlineData("quota")]
    public async Task LateFailuresMatchTheObservingReader(string suffix)
    {
        string xml = "<r>" + new string('λ', 32764) + "\r\n" + new string('X', 16383) +
            (suffix is "quota" ? "x" : suffix) + "</r>";
        long limit = xml.Length - (suffix is "quota" ? 1 : 0);
        async Task<ParserFailure> Fail(bool observe)
        {
            using var source = new StringReader(xml);
            using var reader = new StandardXmlReader(source, documentLimit: limit, eventObservation: observe);
            var error = await Assert.ThrowsAsync<ParserFailure>(async () =>
            {
                while (await reader.ReadAsync()) { }
            });
            Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
            Assert.Equal(CoreXmlNodeType.None, reader.NodeType);
            Assert.False(reader.Read());
            return error;
        }

        var expected = await Fail(true);
        var actual = await Fail(false);
        Assert.Equal(expected.Code, actual.Code);
        Assert.Equal(expected.Location, actual.Location);
        Assert.Equal(expected.Message, actual.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationWaitsForAnOutstandingRefillAndPreservesItsFailure(bool fault)
    {
        using var source = new DelayedRefill();
        using var reader = new StandardXmlReader(source);
        using var cancellation = new CancellationTokenSource();
        Assert.True(await reader.ReadAsync(cancellation.Token));
        var pending = reader.ReadAsync(cancellation.Token).AsTask();
        Assert.Equal(3, source.Calls);
        cancellation.Cancel();
        Assert.False(pending.IsCompleted);

        if (fault)
        {
            var error = new IOException("Late refill failure");
            source.End.SetException(error);
            Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => pending));
        }
        else
        {
            source.End.SetResult(0);
            var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
            Assert.Equal(cancellation.Token, error.CancellationToken);
        }
        Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
        Assert.False(await reader.ReadAsync());
        Assert.Equal(3, source.Calls);
    }

    [Fact]
    public void PagedTextUsesRemainingScratchWithoutGrowingItForTheNextRun()
    {
        var scratch = new StringBuilder(600);
        using var pages = new XmlTextBuffer();
        pages.Append(scratch, "prefix");
        scratch.Append('x', 548);
        int remaining = scratch.Capacity - scratch.Length;
        Assert.False(pages.NeedsBlock(scratch, remaining));
        Assert.True(pages.NeedsBlock(scratch, remaining + 1));
        pages.Append(scratch, "suffix");
        Assert.Equal("prefix" + new string('x', 548) + "suffix", pages.Finish(scratch));
    }

    private sealed class DelayedRefill : TextReader
    {
        internal int Calls { get; private set; }
        internal TaskCompletionSource<int> End { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override ValueTask<int> ReadAsync(Memory<char> buffer, CancellationToken cancellationToken = default)
        {
            if (++Calls == 3) return new ValueTask<int>(End.Task);
            if (Calls > 3) throw new InvalidOperationException("Unexpected extra refill.");
            buffer.Span.Fill('a');
            if (Calls == 1) "<r>".AsSpan().CopyTo(buffer.Span);
            return ValueTask.FromResult(buffer.Length);
        }
    }
}
