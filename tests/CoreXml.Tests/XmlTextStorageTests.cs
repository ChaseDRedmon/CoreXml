using System.Text;
using CoreXml.Internal.Reader;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class XmlTextStorageTests
{
    [TestCase(17,false)]
    [TestCase(513,true)]
    [TestCase(1024,false)]
    [TestCase(4096,true)]
    [TestCase(8192,false)]
    [TestCase(65536,true)]
    public async Task RunsAndLexerOutputStayInOrder(int buffer, bool asynchronous)
    {
        string first = new('é', 4093);
        string second = new('字', 8193);
        string last = new('y', 65537);
        string escaped = string.Concat(Enumerable.Repeat("&#x20;", 1025));
        string xml = $"<r>{first}\r\n&amp;{second}😀]{escaped}{last}&#xD;<e/>ok</r>";
        using var source = new StringReader(xml);
        using var reader = new Utf16ConformanceXmlReader(source, bufferSize: buffer, documentLimit: xml.Length);
        async Task Next(CoreXmlNodeType type)
        {
            (asynchronous ? await reader.ReadAsync() : reader.Read()).ShouldBeTrue();
            reader.NodeType.ShouldBe(type);
        }

        await Next(CoreXmlNodeType.Element);
        await Next(CoreXmlNodeType.Text);
        string retained = reader.Value;
        retained.ShouldBe(first + "\n&" + second + "😀]" + new string(' ', 1025) + last + "\r");
        reader.LineNumber.ShouldBe(1);
        reader.LinePosition.ShouldBe(4);
        await Next(CoreXmlNodeType.Element);
        reader.IsEmptyElement.ShouldBeTrue();
        reader.LineNumber.ShouldBe(2);
        await Next(CoreXmlNodeType.Text);
        reader.Value.ShouldBe("ok");
        await Next(CoreXmlNodeType.EndElement);
        (asynchronous ? await reader.ReadAsync() : reader.Read()).ShouldBeFalse();
        reader.Input.Budget.DocumentCharacters.ShouldBe(xml.Length);
        reader.Input.Budget.EntityCharacters.ShouldBe(0);
        retained.ShouldEndWith(last + "\r",Shouldly.Case.Sensitive);
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task WholeAndSplitWhitespaceRetainTheirNodeKind(bool preserve)
    {
        string tag = preserve ? "<r xml:space='preserve'>" : "<r>";
        foreach (int length in new[] { 1, 1023, 1024, 1025, 4095, 4096, 28672, 65537 })
        {
            string pad = new(' ', length);
            using var source = new StringReader(tag + pad + "<e/>" + pad + "x</r>");
            using var reader = new Utf16ConformanceXmlReader(source);
            (await reader.ReadAsync()).ShouldBeTrue();
            (await reader.ReadAsync()).ShouldBeTrue();
            reader.NodeType.ShouldBe(preserve ? CoreXmlNodeType.SignificantWhitespace : CoreXmlNodeType.Whitespace);
            reader.Value.ShouldBe(pad);
            (await reader.ReadAsync()).ShouldBeTrue();
            reader.Name.ShouldBe("e");
            (await reader.ReadAsync()).ShouldBeTrue();
            reader.NodeType.ShouldBe(CoreXmlNodeType.Text);
            reader.Value.ShouldBe(pad + "x");
            (await reader.ReadAsync()).ShouldBeTrue();
            (await reader.ReadAsync()).ShouldBeFalse();
        }
    }
    [TestCase("]]>")]
    [TestCase("&bad;")]
    [TestCase("&#0;")]
    [TestCase("\uFFFF")]
    [TestCase("quota")]
    public async Task LateFailuresMatchTheObservingReader(string suffix)
    {
        string xml = "<r>" + new string('λ', 32764) + "\r\n" + new string('X', 16383) +
            (suffix is "quota" ? "x" : suffix) + "</r>";
        long limit = xml.Length - (suffix is "quota" ? 1 : 0);
        async Task<ParserFailure> Fail(bool observe)
        {
            using var source = new StringReader(xml);
            using var reader = new Utf16ConformanceXmlReader(source, documentLimit: limit, eventObservation: observe);
            var error = await ShouldlyTestExtensions.ShouldThrowExactAsync<ParserFailure>(async () =>
            {
                while (await reader.ReadAsync()) { }
            });
            reader.ReadState.ShouldBe(CoreXmlReadState.Error);
            reader.NodeType.ShouldBe(CoreXmlNodeType.None);
            reader.Read().ShouldBeFalse();
            return error;
        }

        var expected = await Fail(true);
        var actual = await Fail(false);
        actual.Code.ShouldBe(expected.Code);
        actual.Location.ShouldBe(expected.Location);
        actual.Message.ShouldBe(expected.Message);
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task CancellationWaitsForAnOutstandingRefillAndPreservesItsFailure(bool fault)
    {
        using var source = new DelayedRefill();
        using var reader = new Utf16ConformanceXmlReader(source);
        using var cancellation = new CancellationTokenSource();
        (await reader.ReadAsync(cancellation.Token)).ShouldBeTrue();
        var pending = reader.ReadAsync(cancellation.Token).AsTask();
        source.Calls.ShouldBe(3);
        cancellation.Cancel();
        pending.IsCompleted.ShouldBeFalse();

        if (fault)
        {
            var error = new IOException("Late refill failure");
            source.End.SetException(error);
            (await ShouldlyTestExtensions.ShouldThrowExactAsync<IOException>(() => pending)).ShouldBeSameAs(error);
        }
        else
        {
            source.End.SetResult(0);
            var error = await Should.ThrowAsync<OperationCanceledException>(() => pending);
            error.CancellationToken.ShouldBe(cancellation.Token);
        }
        reader.ReadState.ShouldBe(CoreXmlReadState.Error);
        (await reader.ReadAsync()).ShouldBeFalse();
        source.Calls.ShouldBe(3);
    }

    [Test]
    public void PagedTextUsesRemainingScratchWithoutGrowingItForTheNextRun()
    {
        var scratch = new StringBuilder(600);
        using var pages = new XmlTextBuffer();
        pages.Append(scratch, "prefix");
        scratch.Append('x', 548);
        int remaining = scratch.Capacity - scratch.Length;
        pages.NeedsBlock(scratch, remaining).ShouldBeFalse();
        pages.NeedsBlock(scratch, remaining + 1).ShouldBeTrue();
        pages.Append(scratch, "suffix");
        pages.Finish(scratch).ShouldBe("prefix" + new string('x', 548) + "suffix");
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
