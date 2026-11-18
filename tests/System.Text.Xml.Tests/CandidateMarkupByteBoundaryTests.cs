using System.Text;
using System.Text.Xml.Experimental.Reader;
using System.Xml;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class CandidateMarkupByteBoundaryTests
{
    private const string Document = "<!--pre é😀--><?pré before?><r xmlns='urn:r'><!--a-b &amp; &#xD; \r\n😀--><?π \t\r\nv??x &#13; &amp; \rX?><![CDATA[é€😀\r\nx\rY &amp; &#xD; ]]]]><![CDATA[>tail]]><e/></r><?end?>";

    private static readonly (XmlNodeType Type, string Name, string Uri, string Value, int Depth, bool Empty)[] Events =
    [
        (XmlNodeType.Comment, "", "", "pre é😀", 0, false),
        (XmlNodeType.ProcessingInstruction, "pré", "", "before", 0, false),
        (XmlNodeType.Element, "r", "urn:r", "", 0, false),
        (XmlNodeType.Comment, "", "", "a-b &amp; &#xD; \n😀", 1, false),
        (XmlNodeType.ProcessingInstruction, "π", "", "v??x &#13; &amp; \nX", 1, false),
        (XmlNodeType.CDATA, "", "", "é€😀\nx\nY &amp; &#xD; ]]", 1, false),
        (XmlNodeType.CDATA, "", "", ">tail", 1, false),
        (XmlNodeType.Element, "e", "urn:r", "", 1, true),
        (XmlNodeType.EndElement, "r", "urn:r", "", 0, false),
        (XmlNodeType.ProcessingInstruction, "end", "", "", 0, false)
    ];

    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(7)] [InlineData(64)]
    public void Complete_markup_events_survive_every_byte_cut_without_partial_publication(int buffer)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(Document);
        foreach (var (cut, chunk) in Partitions(bytes.Length))
        {
            using var source = new BoundaryStream(bytes, cut, chunk);
            using var reader = new CandidateXmlReader(source, bufferSize: buffer, documentLimit: Document.Length);
            source.Observe = () => AssertUnpublished(reader);
            AssertEvents(reader);
            Assert.Equal(ReadState.EndOfFile, reader.ReadState);
            Assert.Equal(Document.Length, reader.Input.Budget.DocumentCharacters);
            Assert.Equal(0, reader.Input.Budget.EntityCharacters);
            Assert.True(source.ReadCalls > 0);
            AssertClosedWithoutSourceIO(reader, source);
        }
    }

    [Fact]
    public void Independent_markup_oracle_also_matches_native_for_this_fixture()
    {
        using var reader = XmlReader.Create(new StringReader(Document), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
            IgnoreComments = false, IgnoreProcessingInstructions = false
        });
        AssertEvents(reader);
    }

    private static void AssertEvents(XmlReader reader)
    {
        foreach (var expected in Events)
        {
            Assert.True(reader.Read());
            Assert.Equal(expected.Type, reader.NodeType); Assert.Equal(expected.Name, reader.Name);
            Assert.Equal(expected.Uri, reader.NamespaceURI); Assert.Equal(expected.Value, reader.Value);
            Assert.Equal(expected.Depth, reader.Depth); Assert.Equal(expected.Empty, reader.IsEmptyElement);
            if (expected.Type is XmlNodeType.Comment or XmlNodeType.ProcessingInstruction or XmlNodeType.CDATA)
            {
                Assert.True(reader.HasValue); Assert.Equal(0, reader.AttributeCount);
                Assert.Empty(reader.Prefix); Assert.Equal(expected.Name, reader.LocalName);
            }
        }
        Assert.False(reader.Read());
    }

    public static IEnumerable<object[]> InvalidMarkup()
    {
        yield return [Encoding.UTF8.GetBytes("<r><!--bad--x--></r>"), "MalformedSubset"];
        yield return [Encoding.UTF8.GetBytes("<r><!--bad---></r>"), "MalformedSubset"];
        yield return [Encoding.UTF8.GetBytes("<r><?XML?></r>"), "MalformedSubset"];
        yield return [Encoding.UTF8.GetBytes("<r><?p?bad?></r>"), "MalformedSubset"];
        yield return [Encoding.UTF8.GetBytes("<r><!--unterminated"), "TruncatedToken"];
        yield return [Encoding.UTF8.GetBytes("<r><?p data?"), "TruncatedToken"];
        yield return [Encoding.UTF8.GetBytes("<r><![CDATA[body]]"), "TruncatedToken"];
        yield return [Encoding.UTF8.GetBytes("<![CDATA[x]]><r/>"), "MalformedDocument"];
        yield return [Encoding.UTF8.GetBytes("<r><!--bad\0--></r>"), "MalformedSubset"];
        yield return [Encoding.UTF8.GetBytes("<r><!--é😀").Concat(Convert.FromHexString("C0AF")).Concat(Encoding.UTF8.GetBytes("--></r>")).ToArray(), "InvalidEncoding"];
        yield return [Encoding.UTF8.GetBytes("<r><?p é😀").Concat(Convert.FromHexString("F09F92")).ToArray(), "InvalidEncoding"];
        yield return [Encoding.UTF8.GetBytes("<r><![CDATA[é😀").Concat(Convert.FromHexString("EDA080")).Concat(Encoding.UTF8.GetBytes("]]></r>")).ToArray(), "InvalidEncoding"];
    }

    [Theory]
    [MemberData(nameof(InvalidMarkup))]
    public void Malformed_or_final_truncated_markup_faults_terminally_at_every_byte_cut(byte[] bytes, string code)
    {
        foreach (int buffer in new[] { 1, 64 })
        foreach (var (cut, chunk) in Partitions(bytes.Length))
        {
            using var source = new BoundaryStream(bytes, cut, chunk);
            using var reader = new CandidateXmlReader(source, bufferSize: buffer);
            source.Observe = () => AssertUnpublished(reader);
            var error = Assert.Throws<ParserFailure>(() => { while (reader.Read()) { } });
            Assert.Equal(Enum.Parse<ParserErrorCode>(code), error.Code);
            if (code == "InvalidEncoding") Assert.IsType<DecoderFallbackException>(error.InnerException);
            AssertTerminal(reader, source);
        }
    }

    [Fact]
    public void Markup_refills_do_not_reset_the_raw_UTF16_document_budget()
    {
        byte[] bytes = Encoding.UTF8.GetBytes(Document);
        foreach (int buffer in new[] { 1, 64 })
        foreach (var (cut, chunk) in Partitions(bytes.Length))
        {
            using var exactSource = new BoundaryStream(bytes, cut, chunk);
            using var exact = new CandidateXmlReader(exactSource, documentLimit: Document.Length, bufferSize: buffer);
            AssertEvents(exact); Assert.Equal(Document.Length, exact.Input.Budget.DocumentCharacters);
            Assert.Equal(0, exact.Input.Budget.EntityCharacters); AssertClosedWithoutSourceIO(exact, exactSource);
            using var shortSource = new BoundaryStream(bytes, cut, chunk);
            using var shortReader = new CandidateXmlReader(shortSource, documentLimit: Document.Length - 1, bufferSize: buffer);
            Assert.Equal(ParserErrorCode.DocumentLimit, Assert.Throws<ParserFailure>(() => { while (shortReader.Read()) { } }).Code);
            AssertTerminal(shortReader, shortSource);
        }
    }

    [Theory]
    [InlineData("comment")] [InlineData("pi")] [InlineData("cdata")]
    public void Source_IO_failure_inside_markup_keeps_primary_and_never_publishes_the_token(string kind)
    {
        string open = kind switch { "comment" => "<!--", "pi" => "<?p ", _ => "<![CDATA[" };
        string close = kind switch { "comment" => "-->", "pi" => "?>", _ => "]]>" };
        byte[] bytes = Encoding.UTF8.GetBytes("<r>" + open + new string('x', 80) + close + "</r>");
        int failureAt = 3 + open.Length + 8;
        foreach (int buffer in new[] { 1, 64 })
        foreach (var (cut, chunk) in Partitions(bytes.Length))
        {
            var failure = new IOException("injected inside " + kind);
            using var source = new BoundaryStream(bytes, cut, chunk) { FailureAt = failureAt, Failure = failure };
            using var reader = new CandidateXmlReader(source, bufferSize: buffer);
            Assert.True(reader.Read()); Assert.Equal(XmlNodeType.Element, reader.NodeType);
            source.Observe = () => AssertUnpublished(reader);
            Assert.Same(failure, Assert.Throws<IOException>(() => reader.Read())); Assert.Equal(failureAt, source.Position);
            AssertTerminal(reader, source);
        }
    }

    private static void AssertUnpublished(CandidateXmlReader reader)
    {
        Assert.Equal(XmlNodeType.None, reader.NodeType); Assert.Empty(reader.Value); Assert.Equal(0, reader.AttributeCount);
    }

    private static void AssertTerminal(CandidateXmlReader reader, BoundaryStream source)
    {
        Assert.Equal(ReadState.Error, reader.ReadState); Assert.False(reader.EOF);
        AssertUnpublished(reader); Assert.Empty(reader.Name); Assert.Equal(0, reader.Input.EntityDepth);
        int calls = source.ReadCalls; Assert.False(reader.Read()); Assert.False(reader.Read()); Assert.Equal(calls, source.ReadCalls);
        AssertClosedWithoutSourceIO(reader, source);
    }

    private static void AssertClosedWithoutSourceIO(CandidateXmlReader reader, BoundaryStream source)
    {
        int calls = source.ReadCalls; reader.Close(); reader.Close(); Assert.Equal(ReadState.Closed, reader.ReadState);
        Assert.False(reader.Read()); Assert.Equal(calls, source.ReadCalls); Assert.True(source.CanRead);
    }

    // Stream transport partitions, not ReadOnlySequence or nonfinal parser checkpoints.
    private static IEnumerable<(int Cut, int Chunk)> Partitions(int length)
    {
        yield return (length, int.MaxValue);
        for (int cut = 1; cut < length; cut++) yield return (cut, int.MaxValue);
        yield return (length, 1);
    }

    private sealed class BoundaryStream(byte[] bytes, int cut, int chunk) : MemoryStream(bytes, writable: false)
    {
        internal int ReadCalls { get; private set; }
        internal Action? Observe { get; set; }
        internal long FailureAt { get; init; } = long.MaxValue;
        internal IOException? Failure { get; init; }
        public override int Read(byte[] buffer, int offset, int count)
        {
            ReadCalls++; Observe?.Invoke();
            if (Position >= FailureAt) throw Failure!;
            long end = Math.Min(Position < cut ? cut : Length, FailureAt);
            return base.Read(buffer, offset, Math.Min(count, Math.Min(chunk, (int)(end - Position))));
        }
    }
}
