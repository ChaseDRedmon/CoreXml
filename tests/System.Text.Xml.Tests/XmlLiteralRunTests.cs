using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class XmlLiteralRunTests
{
    [Theory]
    [InlineData('\'')]
    [InlineData('"')]
    [InlineData('-')]
    [InlineData('?')]
    [InlineData(']')]
    public void EachDelimiterStopsBeforeItsOwnGrammarAndInvalidCharacters(char delimiter)
    {
        char[] storage = new string('x', 168).ToCharArray();
        Span<char> input = storage.AsSpan(3, 159);
        for (int code = 0; code <= char.MaxValue; code++)
        {
            int index = 1 + code % (input.Length - 1);
            char ch = (char)code;
            input[index] = ch;
            bool ordinary = ch is >= ' ' and <= '\uD7FF' && ch != delimiter &&
                !(delimiter is '\'' or '"' && ch is '<' or '&');
            Assert.Equal(ordinary ? input.Length : index, XmlBufferedScan.CountLiteral(input, delimiter));
            input[index] = 'x';
        }
    }

    [Fact]
    public void HighCharactersNeverConsumePartOfAScalarOrAnIllegalSuffix()
    {
        string pairs = string.Concat(Enumerable.Repeat("📋😀\uE001\uFFFD", 196));
        foreach (string suffix in new[] { "\uD800", "\uDC00", "\uFFFE", "\uFFFF", "\r", "<", "&", "-", "?", "]", "'" })
        {
            for (int offset = 0; offset < 1024; offset++)
            {
                string value = pairs[..offset] + suffix + "X" + pairs;
                int count = XmlBufferedScan.CountHighText(value);
                Assert.InRange(count, 0, offset + (suffix is "\uDC00" && offset > 0 && char.IsHighSurrogate(pairs[offset - 1]) ? 1 : 0));
                if (count > 0) Assert.False(char.IsHighSurrogate(value[count - 1]));
            }
        }
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(7, true)]
    [InlineData(16, false)]
    [InlineData(31, true)]
    [InlineData(64, false)]
    [InlineData(513, true)]
    [InlineData(4096, false)]
    [InlineData(8192, true)]
    public async Task RunsDoNotChangeReferencesDelimitersPositionsOrWhitespace(int cap, bool asynchronous)
    {
        string pad = new('漢', 4097);
        string high = string.Concat(Enumerable.Repeat("😀\uE001", 699));
        const string encoded = "&amp;&quot;&apos;&lt;&gt;&#xD;&#xA;&#x9;";
        const string decoded = "&\"'<>\r\n\t";
        string raw = pad + high + "\t\r\n&lit;<a>]-?]" + pad;
        string normalized = raw.Replace("\r\n", "\n", StringComparison.Ordinal);
        string xml = $"<r{new string('\t', 177)}a='{pad}{encoded}\t\r\n{high}' b=\"ok\">" +
            $"<!--{raw}--><?test {raw}?><![CDATA[{raw}]]>{pad}{encoded}{high}<a/></r>";
        using var source = new StringReader(xml);
        using var r = new StandardXmlReader(source, bufferSize: cap, documentLimit: xml.Length);
        async Task Read(CoreXmlNodeType kind, string expected)
        {
            Assert.True(asynchronous ? await r.ReadAsync() : r.Read());
            Assert.Equal(kind, r.NodeType);
            Assert.Equal(expected, r.Value);
        }
        await Read(CoreXmlNodeType.Element, "");
        Assert.Equal(pad + decoded + "  " + high, r.GetAttribute("a"));
        Assert.Equal("ok", r.GetAttribute("b"));
        await Read(CoreXmlNodeType.Comment, normalized);
        await Read(CoreXmlNodeType.ProcessingInstruction, normalized);
        Assert.Equal("test", r.Name);
        await Read(CoreXmlNodeType.CDATA, normalized);
        await Read(CoreXmlNodeType.Text, pad + decoded + high);
        await Read(CoreXmlNodeType.Element, "");
        Assert.Equal((5, "a"), (r.LineNumber, r.Name));
        await Read(CoreXmlNodeType.EndElement, "");
        Assert.False(asynchronous ? await r.ReadAsync() : r.Read());
        Assert.Equal(xml.Length, r.Input.Budget.DocumentCharacters);
        Assert.Equal(0, r.Input.Budget.EntityCharacters);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CapturedAndXml11InputRemainWithTheLexer(bool xml11)
    {
        const string data = "&amp;literal'";
        using var source = new StringReader(data);
        using var input = new ParserInput(source, xml11: xml11);
        Assert.Equal((int)'&', input.Peek());
        if (!xml11) input.BeginCapture();
        var start = input.Location;
        Assert.False(input.TryReadBufferedPredefinedReference(out _));
        Assert.False(input.TryReadBufferedLiteral(']', out _));
        Assert.False(input.TryReadCompleteBufferedAttribute('\'', out _));
        Assert.Equal(start, input.Location);
        if (!xml11)
        {
            foreach (char ch in data) Assert.Equal((int)ch, input.Read());
            Assert.Equal(data, input.EndCapture());
        }
    }

    [Theory]
    [InlineData("&amp")]
    [InlineData("&amp;")]
    [InlineData("&quot;")]
    [InlineData("&apos;")]
    [InlineData("&gt;")]
    [InlineData("&lt;")]
    [InlineData("&LT;")]
    [InlineData("&ampx;")]
    [InlineData("&#65;")]
    public void RequiresTheExactCompletePredefinedNameWithinTheCurrentBuffer(string spelling)
    {
        for (int n = 1; n <= spelling.Length; n++)
        {
            using var source = new StringReader(spelling + "<");
            using var input = new ParserInput(source, bufferSize: n);
            Assert.Equal((int)'&', input.Peek());
            var start = input.Location;
            char expected = spelling switch
            {
                "&amp;" => '&', "&lt;" => '<', "&gt;" => '>', "&apos;" => '\'', "&quot;" => '"', _ => default
            };
            bool matched = n == spelling.Length && expected != default;
            Assert.Equal(matched, input.TryReadBufferedPredefinedReference(out char result));
            Assert.Equal(matched ? expected : default, result);
            Assert.Equal(start.Column + (matched ? spelling.Length : 0), input.Location.Column);
            Assert.Equal((int)(matched ? '<' : '&'), input.Peek());
        }
    }

    [Theory]
    [InlineData("<r a='", "<")]
    [InlineData("<r a='", "&bogus;")]
    [InlineData("<r><!--", "--x")]
    [InlineData("<r><?test ", "?")]
    [InlineData("<r><![CDATA[", "]]")]
    [InlineData("<r>", "]]>")]
    [InlineData("<r>", "&amp x;")]
    public async Task LateFaultsKeepTheSameLocationAndErrorAcrossRefills(string prefix, string suffix)
    {
        foreach (string tail in new[] { suffix, "\0", "\uFFFF", "\uD800", "\uDC00" })
        {
            string doc = prefix + new string('p', 4096) + "\r\n" + new string('x', 2115) + tail;
            async Task<ParserFailure> Fail(int cap)
            {
                using var reader = new StandardXmlReader(new StringReader(doc), bufferSize: cap);
                var failure = await Assert.ThrowsAsync<ParserFailure>(async () =>
                {
                    while (await reader.ReadAsync()) { }
                });
                Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
                Assert.False(reader.Read());
                return failure;
            }
            var expected = await Fail(1);
            var actual = await Fail(4096);
            Assert.Equal((expected.Code, expected.Location, expected.Message), (actual.Code, actual.Location, actual.Message));
        }
    }

    [Theory]
    [InlineData("<r a='")]
    [InlineData("<r><!--")]
    [InlineData("<r><?test ")]
    [InlineData("<r><![CDATA[")]
    public async Task CanceledRefillDoesNotAbandonAnActiveLiteral(string prefix)
    {
        using var source = new PausedReader(prefix);
        using var r = new StandardXmlReader(source);
        using var cancellation = new CancellationTokenSource();
        if (!prefix.Contains('=')) Assert.True(await r.ReadAsync());
        var pending = r.ReadAsync(cancellation.Token).AsTask();
        Assert.Equal(2, source.Calls);
        cancellation.Cancel();
        Assert.False(pending.IsCompleted);
        source.End.SetResult(0);
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(CoreXmlReadState.Error, r.ReadState);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GeneralEntitiesAndTokenizedAttributesRetainTheirOriginalMeaning(bool asynchronous)
    {
        string pad = new('a', 8195);
        string xml = "<!DOCTYPE r [<!ENTITY x 'in&amp;ner'><!ATTLIST r ids NMTOKENS #IMPLIED>]>" +
            $"<r ids='  first  {pad}   last ' v='{pad}&x;&lt;&#x9;'>{pad}&x;&lt;</r>";
        using var source = new StringReader(xml);
        using var reader = new StandardXmlReader(source, allowDtd: true, bufferSize: 257);
        var text = new System.Text.StringBuilder();
        bool seen = false;
        while (asynchronous ? await reader.ReadAsync() : reader.Read())
        {
            if (reader.NodeType == CoreXmlNodeType.Element)
            {
                Assert.Equal("first " + pad + " last", reader.GetAttribute("ids"));
                Assert.Equal(pad + "in&ner<\t", reader.GetAttribute("v"));
                seen = true;
            }
            if (reader.NodeType == CoreXmlNodeType.Text) text.Append(reader.Value);
        }
        Assert.True(seen);
        Assert.Equal(pad + "in&ner<", text.ToString());
        Assert.True(reader.Input.Budget.EntityCharacters > 0);
    }

    [Fact]
    public void APartialFirstRunFitsInOneScratchArrayOrStartsOnPages()
    {
        foreach (int n in new[] { 1, 15, 16, 17, 31, 32, 33, 34, 65, 513, 1023, 1024, 1025, 4096, 65536 })
        {
            var scratch = XmlTextBuffer.Start(n);
            Assert.True(scratch.Capacity <= 1024);
            Assert.Equal(n > 1024, default(XmlTextBuffer).NeedsBlock(scratch, n));
            if (n > 1024) continue;
            int capacity = scratch.Capacity;
            scratch.Append('x', n);
            Assert.Equal(capacity, scratch.Capacity);
            int count = 0;
            foreach (var chunk in scratch.GetChunks())
            {
                Assert.Equal(n, chunk.Length);
                count++;
            }
            Assert.Equal(1, count);
        }
    }

    [Theory]
    [InlineData(17, false)]
    [InlineData(513, true)]
    [InlineData(4096, false)]
    [InlineData(4096, true)]
    public async Task DirectAndMixedNodesRetainOnlyTheirOwnTextAndWhitespace(int bufferSize, bool asynchronous)
    {
        string prefix = new('漢', 34);
        string large = new('β', 8194);
        string xml = $" <r xml:space='preserve'>short<i/>{prefix}😀&amp;{large}<i/> \t<i/>{prefix}&gt;x<i/>end</r>\t";
        using var reader = new StandardXmlReader(new StringReader(xml), bufferSize: bufferSize);
        var values = new List<(CoreXmlNodeType Kind, string Text)>();
        while (asynchronous ? await reader.ReadAsync() : reader.Read())
        {
            if (reader.NodeType is CoreXmlNodeType.Text or CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace)
                values.Add((reader.NodeType, reader.Value));
        }
        Assert.Equal(new (CoreXmlNodeType, string)[]
        {
            (CoreXmlNodeType.Whitespace, " "),
            (CoreXmlNodeType.Text, "short"),
            (CoreXmlNodeType.Text, prefix + "😀&" + large),
            (CoreXmlNodeType.SignificantWhitespace, " \t"),
            (CoreXmlNodeType.Text, prefix + ">x"),
            (CoreXmlNodeType.Text, "end"),
            (CoreXmlNodeType.Whitespace, "\t")
        }, values);
        Assert.Equal(xml.Length, reader.Input.Budget.DocumentCharacters);
    }

    [Fact]
    public void HighRunsOnlyBatchLegalCodeUnitsAndCompletePairs()
    {
        Span<char> value = stackalloc char[67];
        value.Fill('\uFFFD');
        for (int length = 0; length < 4; length++)
            Assert.Equal(0, XmlBufferedScan.CountHighText(value[..length]));

        for (int code = 0; code <= char.MaxValue; code++)
        {
            int at = 1 + code % (value.Length - 2);
            value[at] = (char)code;
            int expected = code is >= 0xE000 and <= 0xFFFD ? value.Length : at;
            Assert.Equal(expected, XmlBufferedScan.CountHighText(value));
            Assert.Equal(expected, XmlBufferedScan.CountLiteral(value, '"'));

            value[at + 1] = '\uDC00';
            expected = code is >= 0xD800 and <= 0xDBFF ? value.Length : Math.Min(expected, at + 1);
            Assert.Equal(expected, XmlBufferedScan.CountHighText(value));
            value[at] = value[at + 1] = '\uFFFD';
        }
    }

    [Fact]
    public void BatchedScalarTextKeepsTheSmallScratchAcrossRefills()
    {
        bool accelerated = System.Runtime.Intrinsics.Vector128.IsHardwareAccelerated ||
            System.Runtime.Intrinsics.Vector64.IsHardwareAccelerated;
        foreach (int n in new[] { 16, 17, 32, 33, 124, 457, 997, 1024, 1025 })
        {
            foreach (string run in new[] { new string('x', n), new string('\uE001', n), "😀" + new string('\uE001', n - 2) })
            {
                var scratch = XmlTextBuffer.StartText(run);
                int expected = !accelerated && run[0] >= '\uD800' && n is > 32 and <= 1024
                    ? 32 : XmlTextBuffer.Start(n).Capacity;
                Assert.Equal(expected, scratch.Capacity);
                XmlTextBuffer blocks = default;
                try
                {
                    blocks.AppendRun(scratch, run);
                    Assert.Equal(n > expected, !blocks.IsEmpty);
                    Assert.Equal(expected, scratch.Capacity);
                    Assert.Equal(run + "😀", blocks.Finish(scratch, "😀"));
                }
                finally
                {
                    blocks.Dispose();
                }
            }
        }
    }

    [Fact]
    public void HighRunsStopOnScalarBoundariesEvenInTheLastVector()
    {
        for (int i = 2; i < 260; i++)
        {
            string prefix = new string('\uE000', i) + "📋";
            foreach (char trailing in new[] { 'x', '\uD800', '\uDC00', '\uFFFE', '\uFFFF', '\r', '<' })
            {
                string sample = prefix + trailing + "\uF000";
                Assert.Equal(prefix.Length, XmlBufferedScan.CountHighText(sample));
            }
            Assert.Equal(prefix.Length, XmlBufferedScan.CountHighText(prefix));
        }
    }

    [Theory]
    [InlineData(32, 1)]
    [InlineData(63, 2)]
    [InlineData(466, 2)]
    [InlineData(467, 1)]
    [InlineData(1024, 2)]
    public void ShortContinuationDoesNotDoubleFullScratch(int length, int more)
    {
        var scratch = XmlTextBuffer.Start(length);
        scratch.Append('x', length);
        Assert.True(default(XmlTextBuffer).NeedsBlock(scratch, more));
        using var pages = new XmlTextBuffer();
        pages.Append(scratch, default);
        string scalar = more == 1 ? "\n" : "📋";
        scratch.Append(scalar);
        Assert.Equal(new string('x', length) + scalar, pages.Finish(scratch));
        Assert.Equal(length, scratch.Capacity);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PairCrossingRefillDoesNotChangeTheNextNode(bool asynchronous)
    {
        string prefix = string.Concat(Enumerable.Repeat("📋", 233));
        string content = prefix + "😀" + new string('z', 556);
        string xml = "<root><n>" + content + "</n><n>" + content + "</n></root>";
        using var reader = new StandardXmlReader(new StringReader(xml), bufferSize: 476);
        int count = 0;
        while (asynchronous ? await reader.ReadAsync() : reader.Read())
        {
            if (reader.NodeType != CoreXmlNodeType.Text) continue;
            Assert.Equal(content, reader.Value);
            count++;
        }
        Assert.Equal(2, count);
    }

    [Fact]
    public void ALastSingleUnitFitsAndDisposedStorageOwnsNoPages()
    {
        var scratch = XmlTextBuffer.Start(31);
        scratch.Append('a', 31);
        XmlTextBuffer pages = default;
        try
        {
            Assert.False(pages.NeedsBlock(scratch, 1));
            Assert.True(pages.NeedsBlock(scratch, 2));
            pages.AppendRun(scratch, "]");
            Assert.True(pages.IsEmpty);
            pages.AppendRun(scratch, new string('x', 16_384));
            Assert.False(pages.IsEmpty);
            Assert.Equal(new string('a', 31) + "]" + new string('x', 16_384), pages.Finish(scratch));
        }
        finally
        {
            pages.Dispose();
        }
        Assert.True(pages.IsEmpty);
        Assert.Equal("tail", pages.Finish(scratch, "tail"));
        pages.Dispose();
    }

    [Fact]
    public void AnOversizedRefillOfAFullBuilderCanMoveDirectlyToPages()
    {
        var scratch = XmlTextBuffer.Start(467);
        scratch.Append('a', 467);
        Assert.True(default(XmlTextBuffer).NeedsBlock(scratch, 467));
        Assert.True(default(XmlTextBuffer).NeedsBlock(scratch, 513));
        using var pages = new XmlTextBuffer();
        pages.Append(scratch, new string('b', 513));
        scratch.Append('c', 44);
        Assert.Equal(new string('a', 467) + new string('b', 513) + new string('c', 44), pages.Finish(scratch));
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(33, true)]
    [InlineData(4096, true)]
    [InlineData(4096, false)]
    public async Task CDataRetainsEmptyAndSplitClosingBrackets(int cap, bool asynchronous)
    {
        string body = new string('x', 34) + "📋\uE001\r\n]x]]\t" + new string('y', 1500);
        string xml = "<r><![CDATA[]]><![CDATA[]]]><![CDATA[" + body + "]]]]></r>";
        using var reader = new StandardXmlReader(new StringReader(xml), bufferSize: cap);
        var values = new List<string>();
        while (asynchronous ? await reader.ReadAsync() : reader.Read())
        {
            if (reader.NodeType == CoreXmlNodeType.CDATA) values.Add(reader.Value);
        }
        Assert.Equal(new[] { string.Empty, "]", body.Replace("\r\n", "\n", StringComparison.Ordinal) + "]]" }, values, StringComparer.Ordinal);
        Assert.Equal(xml.Length, reader.Input.Budget.DocumentCharacters);
    }

    [Fact]
    public void AFinalSpanFollowsFullPagesAndThePendingBuilderTail()
    {
        var scratch = XmlTextBuffer.Start(32);
        scratch.Append("prefix");
        const string last = "Ω😀!";
        Assert.Equal("prefix" + last, default(XmlTextBuffer).Finish(scratch, last));
        using var pages = new XmlTextBuffer();
        string body = new('漢', 8195);
        pages.Append(scratch, body);
        scratch.Append("tail&");
        Assert.Equal("prefix" + body + "tail&" + last, pages.Finish(scratch, last));
    }

    private sealed class PausedReader(string prefix) : TextReader
    {
        internal TaskCompletionSource<int> End { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Calls { get; private set; }
        public override ValueTask<int> ReadAsync(Memory<char> buffer, CancellationToken cancellationToken = default)
        {
            if (++Calls == 2) return new ValueTask<int>(End.Task);
            if (Calls > 2) throw new InvalidOperationException();
            buffer.Span.Fill('x');
            prefix.AsSpan().CopyTo(buffer.Span);
            return ValueTask.FromResult(buffer.Length);
        }
    }
}
