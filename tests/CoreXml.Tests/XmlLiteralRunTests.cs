using CoreXml.Internal.Reader;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class XmlLiteralRunTests
{
    [TestCase('\'')]
    [TestCase('"')]
    [TestCase('-')]
    [TestCase('?')]
    [TestCase(']')]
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
            XmlBufferedScan.CountLiteral(input, delimiter).ShouldBe(ordinary ? input.Length : index);
            input[index] = 'x';
        }
    }

    [Test]
    public void HighCharactersNeverConsumePartOfAScalarOrAnIllegalSuffix()
    {
        string pairs = string.Concat(Enumerable.Repeat("📋😀\uE001\uFFFD", 196));
        foreach (string suffix in new[] { "\uD800", "\uDC00", "\uFFFE", "\uFFFF", "\r", "<", "&", "-", "?", "]", "'" })
        {
            for (int offset = 0; offset < 1024; offset++)
            {
                string value = pairs[..offset] + suffix + "X" + pairs;
                int count = XmlBufferedScan.CountHighText(value);
                count.ShouldBeInRange(0,offset + (suffix is "\uDC00" && offset > 0 && char.IsHighSurrogate(pairs[offset - 1]) ? 1 : 0));
                if (count > 0) char.IsHighSurrogate(value[count - 1]).ShouldBeFalse();
            }
        }
    }
    [TestCase(1,false)]
    [TestCase(7,true)]
    [TestCase(16,false)]
    [TestCase(31,true)]
    [TestCase(64,false)]
    [TestCase(513,true)]
    [TestCase(4096,false)]
    [TestCase(8192,true)]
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
        using var r = new Utf16ConformanceXmlReader(source, bufferSize: cap, documentLimit: xml.Length);
        async Task Read(CoreXmlNodeType kind, string expected)
        {
            (asynchronous ? await r.ReadAsync() : r.Read()).ShouldBeTrue();
            r.NodeType.ShouldBe(kind);
            r.Value.ShouldBe(expected);
        }
        await Read(CoreXmlNodeType.Element, "");
        r.GetAttribute("a").ShouldBe(pad + decoded + "  " + high);
        r.GetAttribute("b").ShouldBe("ok");
        await Read(CoreXmlNodeType.Comment, normalized);
        await Read(CoreXmlNodeType.ProcessingInstruction, normalized);
        r.Name.ShouldBe("test");
        await Read(CoreXmlNodeType.CDATA, normalized);
        await Read(CoreXmlNodeType.Text, pad + decoded + high);
        await Read(CoreXmlNodeType.Element, "");
        ((r.LineNumber, r.Name)).ShouldBe((5, "a"));
        await Read(CoreXmlNodeType.EndElement, "");
        (asynchronous ? await r.ReadAsync() : r.Read()).ShouldBeFalse();
        r.Input.Budget.DocumentCharacters.ShouldBe(xml.Length);
        r.Input.Budget.EntityCharacters.ShouldBe(0);
    }
    [TestCase(false)]
    [TestCase(true)]
    public void CapturedAndXml11InputRemainWithTheLexer(bool xml11)
    {
        const string data = "&amp;literal'";
        using var source = new StringReader(data);
        using var input = new Utf16ParserInput(source, xml11: xml11);
        input.Peek().ShouldBe((int)'&');
        if (!xml11) input.BeginCapture();
        var start = input.Location;
        input.TryReadBufferedPredefinedReference(out _).ShouldBeFalse();
        input.TryReadBufferedLiteral(']', out _).ShouldBeFalse();
        input.TryReadCompleteBufferedAttribute('\'', out _).ShouldBeFalse();
        input.Location.ShouldBe(start);
        if (!xml11)
        {
            foreach (char ch in data) input.Read().ShouldBe((int)ch);
            input.EndCapture().ShouldBe(data);
        }
    }
    [TestCase("&amp")]
    [TestCase("&amp;")]
    [TestCase("&quot;")]
    [TestCase("&apos;")]
    [TestCase("&gt;")]
    [TestCase("&lt;")]
    [TestCase("&LT;")]
    [TestCase("&ampx;")]
    [TestCase("&#65;")]
    public void RequiresTheExactCompletePredefinedNameWithinTheCurrentBuffer(string spelling)
    {
        for (int n = 1; n <= spelling.Length; n++)
        {
            using var source = new StringReader(spelling + "<");
            using var input = new Utf16ParserInput(source, bufferSize: n);
            input.Peek().ShouldBe((int)'&');
            var start = input.Location;
            char expected = spelling switch
            {
                "&amp;" => '&', "&lt;" => '<', "&gt;" => '>', "&apos;" => '\'', "&quot;" => '"', _ => default
            };
            bool matched = n == spelling.Length && expected != default;
            input.TryReadBufferedPredefinedReference(out char result).ShouldBe(matched);
            result.ShouldBe(matched ? expected : default);
            input.Location.Column.ShouldBe(start.Column + (matched ? spelling.Length : 0));
            input.Peek().ShouldBe((int)(matched ? '<' : '&'));
        }
    }
    [TestCase("<r a='","<")]
    [TestCase("<r a='","&bogus;")]
    [TestCase("<r><!--","--x")]
    [TestCase("<r><?test ","?")]
    [TestCase("<r><![CDATA[","]]")]
    [TestCase("<r>","]]>")]
    [TestCase("<r>","&amp x;")]
    public async Task LateFaultsKeepTheSameLocationAndErrorAcrossRefills(string prefix, string suffix)
    {
        foreach (string tail in new[] { suffix, "\0", "\uFFFF", "\uD800", "\uDC00" })
        {
            string doc = prefix + new string('p', 4096) + "\r\n" + new string('x', 2115) + tail;
            async Task<ParserFailure> Fail(int cap)
            {
                using var reader = new Utf16ConformanceXmlReader(new StringReader(doc), bufferSize: cap);
                var failure = await ShouldlyTestExtensions.ShouldThrowExactAsync<ParserFailure>(async () =>
                {
                    while (await reader.ReadAsync()) { }
                });
                reader.ReadState.ShouldBe(CoreXmlReadState.Error);
                reader.Read().ShouldBeFalse();
                return failure;
            }
            var expected = await Fail(1);
            var actual = await Fail(4096);
            ((actual.Code, actual.Location, actual.Message)).ShouldBe((expected.Code, expected.Location, expected.Message));
        }
    }
    [TestCase("<r a='")]
    [TestCase("<r><!--")]
    [TestCase("<r><?test ")]
    [TestCase("<r><![CDATA[")]
    public async Task CanceledRefillDoesNotAbandonAnActiveLiteral(string prefix)
    {
        using var source = new PausedReader(prefix);
        using var r = new Utf16ConformanceXmlReader(source);
        using var cancellation = new CancellationTokenSource();
        if (!prefix.Contains('=')) (await r.ReadAsync()).ShouldBeTrue();
        var pending = r.ReadAsync(cancellation.Token).AsTask();
        source.Calls.ShouldBe(2);
        cancellation.Cancel();
        pending.IsCompleted.ShouldBeFalse();
        source.End.SetResult(0);
        var error = await Should.ThrowAsync<OperationCanceledException>(() => pending);
        error.CancellationToken.ShouldBe(cancellation.Token);
        r.ReadState.ShouldBe(CoreXmlReadState.Error);
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task GeneralEntitiesAndTokenizedAttributesRetainTheirOriginalMeaning(bool asynchronous)
    {
        string pad = new('a', 8195);
        string xml = "<!DOCTYPE r [<!ENTITY x 'in&amp;ner'><!ATTLIST r ids NMTOKENS #IMPLIED>]>" +
            $"<r ids='  first  {pad}   last ' v='{pad}&x;&lt;&#x9;'>{pad}&x;&lt;</r>";
        using var source = new StringReader(xml);
        using var reader = new Utf16ConformanceXmlReader(source, allowDtd: true, bufferSize: 257);
        var text = new System.Text.StringBuilder();
        bool seen = false;
        while (asynchronous ? await reader.ReadAsync() : reader.Read())
        {
            if (reader.NodeType == CoreXmlNodeType.Element)
            {
                reader.GetAttribute("ids").ShouldBe("first " + pad + " last");
                reader.GetAttribute("v").ShouldBe(pad + "in&ner<\t");
                seen = true;
            }
            if (reader.NodeType == CoreXmlNodeType.Text) text.Append(reader.Value);
        }
        seen.ShouldBeTrue();
        text.ToString().ShouldBe(pad + "in&ner<");
        (reader.Input.Budget.EntityCharacters > 0).ShouldBeTrue();
    }

    [Test]
    public void APartialFirstRunFitsInOneScratchArrayOrStartsOnPages()
    {
        foreach (int n in new[] { 1, 15, 16, 17, 31, 32, 33, 34, 65, 513, 1023, 1024, 1025, 4096, 65536 })
        {
            var scratch = XmlTextBuffer.Start(n);
            (scratch.Capacity <= 1024).ShouldBeTrue();
            default(XmlTextBuffer).NeedsBlock(scratch, n).ShouldBe(n > 1024);
            if (n > 1024) continue;
            int capacity = scratch.Capacity;
            scratch.Append('x', n);
            scratch.Capacity.ShouldBe(capacity);
            int count = 0;
            foreach (var chunk in scratch.GetChunks())
            {
                chunk.Length.ShouldBe(n);
                count++;
            }
            count.ShouldBe(1);
        }
    }
    [TestCase(17,false)]
    [TestCase(513,true)]
    [TestCase(4096,false)]
    [TestCase(4096,true)]
    public async Task DirectAndMixedNodesRetainOnlyTheirOwnTextAndWhitespace(int bufferSize, bool asynchronous)
    {
        string prefix = new('漢', 34);
        string large = new('β', 8194);
        string xml = $" <r xml:space='preserve'>short<i/>{prefix}😀&amp;{large}<i/> \t<i/>{prefix}&gt;x<i/>end</r>\t";
        using var reader = new Utf16ConformanceXmlReader(new StringReader(xml), bufferSize: bufferSize);
        var values = new List<(CoreXmlNodeType Kind, string Text)>();
        while (asynchronous ? await reader.ReadAsync() : reader.Read())
        {
            if (reader.NodeType is CoreXmlNodeType.Text or CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace)
                values.Add((reader.NodeType, reader.Value));
        }
        values.ShouldBe(new (CoreXmlNodeType, string)[]
        {
            (CoreXmlNodeType.Whitespace, " "),
            (CoreXmlNodeType.Text, "short"),
            (CoreXmlNodeType.Text, prefix + "😀&" + large),
            (CoreXmlNodeType.SignificantWhitespace, " \t"),
            (CoreXmlNodeType.Text, prefix + ">x"),
            (CoreXmlNodeType.Text, "end"),
            (CoreXmlNodeType.Whitespace, "\t")
        });
        reader.Input.Budget.DocumentCharacters.ShouldBe(xml.Length);
    }

    [Test]
    public void HighRunsOnlyBatchLegalCodeUnitsAndCompletePairs()
    {
        Span<char> value = stackalloc char[67];
        value.Fill('\uFFFD');
        for (int length = 0; length < 4; length++)
            XmlBufferedScan.CountHighText(value[..length]).ShouldBe(0);

        for (int code = 0; code <= char.MaxValue; code++)
        {
            int at = 1 + code % (value.Length - 2);
            value[at] = (char)code;
            int expected = code is >= 0xE000 and <= 0xFFFD ? value.Length : at;
            XmlBufferedScan.CountHighText(value).ShouldBe(expected);
            XmlBufferedScan.CountLiteral(value, '"').ShouldBe(expected);

            value[at + 1] = '\uDC00';
            expected = code is >= 0xD800 and <= 0xDBFF ? value.Length : Math.Min(expected, at + 1);
            XmlBufferedScan.CountHighText(value).ShouldBe(expected);
            value[at] = value[at + 1] = '\uFFFD';
        }
    }

    [Test]
    public void BatchedScalarTextKeepsTheSmallScratchAcrossRefills()
    {
        foreach (int n in new[] { 16, 17, 32, 33, 124, 457, 997, 1024, 1025 })
        {
            foreach (string run in new[] { new string('x', n), new string('\uE001', n), "😀" + new string('\uE001', n - 2) })
            {
                var scratch = XmlTextBuffer.StartText(run);
                int expected = XmlTextBuffer.Start(n).Capacity;
                scratch.Capacity.ShouldBe(expected);
                XmlTextBuffer blocks = default;
                try
                {
                    blocks.AppendRun(scratch, run);
                    (!blocks.IsEmpty).ShouldBe(n > expected);
                    scratch.Capacity.ShouldBe(expected);
                    blocks.Finish(scratch, "😀").ShouldBe(run + "😀");
                }
                finally
                {
                    blocks.Dispose();
                }
            }
        }
    }

    [Test]
    public void HighRunsStopOnScalarBoundariesEvenInTheLastVector()
    {
        for (int i = 2; i < 260; i++)
        {
            string prefix = new string('\uE000', i) + "📋";
            foreach (char trailing in new[] { 'x', '\uD800', '\uDC00', '\uFFFE', '\uFFFF', '\r', '<' })
            {
                string sample = prefix + trailing + "\uF000";
                XmlBufferedScan.CountHighText(sample).ShouldBe(prefix.Length);
            }
            XmlBufferedScan.CountHighText(prefix).ShouldBe(prefix.Length);
        }
    }
    [TestCase(32,1)]
    [TestCase(63,2)]
    [TestCase(466,2)]
    [TestCase(467,1)]
    [TestCase(1024,2)]
    public void ShortContinuationDoesNotDoubleFullScratch(int length, int more)
    {
        var scratch = XmlTextBuffer.Start(length);
        scratch.Append('x', length);
        default(XmlTextBuffer).NeedsBlock(scratch, more).ShouldBeTrue();
        using var pages = new XmlTextBuffer();
        pages.Append(scratch, default);
        string scalar = more == 1 ? "\n" : "📋";
        scratch.Append(scalar);
        pages.Finish(scratch).ShouldBe(new string('x', length) + scalar);
        scratch.Capacity.ShouldBe(length);
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task PairCrossingRefillDoesNotChangeTheNextNode(bool asynchronous)
    {
        string prefix = string.Concat(Enumerable.Repeat("📋", 233));
        string content = prefix + "😀" + new string('z', 556);
        string xml = "<root><n>" + content + "</n><n>" + content + "</n></root>";
        using var reader = new Utf16ConformanceXmlReader(new StringReader(xml), bufferSize: 476);
        int count = 0;
        while (asynchronous ? await reader.ReadAsync() : reader.Read())
        {
            if (reader.NodeType != CoreXmlNodeType.Text) continue;
            reader.Value.ShouldBe(content);
            count++;
        }
        count.ShouldBe(2);
    }

    [Test]
    public void ALastSingleUnitFitsAndDisposedStorageOwnsNoPages()
    {
        var scratch = XmlTextBuffer.Start(31);
        scratch.Append('a', 31);
        XmlTextBuffer pages = default;
        try
        {
            pages.NeedsBlock(scratch, 1).ShouldBeFalse();
            pages.NeedsBlock(scratch, 2).ShouldBeTrue();
            pages.AppendRun(scratch, "]");
            pages.IsEmpty.ShouldBeTrue();
            pages.AppendRun(scratch, new string('x', 16_384));
            pages.IsEmpty.ShouldBeFalse();
            pages.Finish(scratch).ShouldBe(new string('a', 31) + "]" + new string('x', 16_384));
        }
        finally
        {
            pages.Dispose();
        }
        pages.IsEmpty.ShouldBeTrue();
        pages.Finish(scratch, "tail").ShouldBe("tail");
        pages.Dispose();
    }

    [Test]
    public void AnOversizedRefillOfAFullBuilderCanMoveDirectlyToPages()
    {
        var scratch = XmlTextBuffer.Start(467);
        scratch.Append('a', 467);
        default(XmlTextBuffer).NeedsBlock(scratch, 467).ShouldBeTrue();
        default(XmlTextBuffer).NeedsBlock(scratch, 513).ShouldBeTrue();
        using var pages = new XmlTextBuffer();
        pages.Append(scratch, new string('b', 513));
        scratch.Append('c', 44);
        pages.Finish(scratch).ShouldBe(new string('a', 467) + new string('b', 513) + new string('c', 44));
    }
    [TestCase(1,false)]
    [TestCase(33,true)]
    [TestCase(4096,true)]
    [TestCase(4096,false)]
    public async Task CDataRetainsEmptyAndSplitClosingBrackets(int cap, bool asynchronous)
    {
        string body = new string('x', 34) + "📋\uE001\r\n]x]]\t" + new string('y', 1500);
        string xml = "<r><![CDATA[]]><![CDATA[]]]><![CDATA[" + body + "]]]]></r>";
        using var reader = new Utf16ConformanceXmlReader(new StringReader(xml), bufferSize: cap);
        var values = new List<string>();
        while (asynchronous ? await reader.ReadAsync() : reader.Read())
        {
            if (reader.NodeType == CoreXmlNodeType.CDATA) values.Add(reader.Value);
        }
        NUnit.Framework.Assert.That(values, Is.EqualTo(new[] { string.Empty, "]", body.Replace("\r\n", "\n", StringComparison.Ordinal) + "]]" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        reader.Input.Budget.DocumentCharacters.ShouldBe(xml.Length);
    }

    [Test]
    public void AFinalSpanFollowsFullPagesAndThePendingBuilderTail()
    {
        var scratch = XmlTextBuffer.Start(32);
        scratch.Append("prefix");
        const string last = "Ω😀!";
        default(XmlTextBuffer).Finish(scratch, last).ShouldBe("prefix" + last);
        using var pages = new XmlTextBuffer();
        string body = new('漢', 8195);
        pages.Append(scratch, body);
        scratch.Append("tail&");
        pages.Finish(scratch, last).ShouldBe("prefix" + body + "tail&" + last);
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
