using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using System.Xml;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class CandidateStartTagByteBoundaryTests
{
    private const string XmlUri = "http://www.w3.org/XML/1998/namespace";
    private const string XmlnsUri = "http://www.w3.org/2000/xmlns/";
    private const string Document = "<p:é xmlns=\"urn:d\" xmlns:p='urn:p' xmlns:q=\"urn:q\" plain=\"L\tM\r\nN\rO&#x9;&#xA;&#xD;é中😀\" q:中='&lt;&gt;&amp;&apos;&quot;' refs=\"x&#xD;&#xA;y\"/>";

    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(7)] [InlineData(64)]
    public void Complete_start_tag_and_normalized_attributes_survive_every_byte_cut(int buffer)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(Document);
        foreach (var (cut, chunk) in Partitions(bytes.Length))
        {
            using var source = new BoundaryStream(bytes, cut, chunk);
            using var reader = new CandidateXmlReader(source, bufferSize: buffer, documentLimit: Document.Length, historicalExperimentalSemantics: true);
            Assert.Equal(0, source.ReadCalls);
            source.Observe = () => { Assert.Equal(CoreXmlNodeType.None, reader.NodeType); Assert.Equal(0, reader.AttributeCount); };
            Assert.True(reader.Read()); AssertRoot(reader); Assert.True(source.ReadCalls > 0);
            Assert.False(reader.Read()); Assert.Equal(CoreXmlReadState.EndOfFile, reader.ReadState);
            Assert.Equal(Document.Length, reader.Input.Budget.DocumentCharacters); Assert.Equal(0, reader.Input.Budget.EntityCharacters);
            AssertClosedWithoutSourceIO(reader, source);
        }
    }

    [Fact]
    public void Independent_root_oracle_also_matches_native_for_this_fixture()
    {
        using var reader = XmlReader.Create(new StringReader(Document), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        Assert.True(reader.Read()); AssertRoot(reader); Assert.False(reader.Read());
    }

    private static void AssertRoot(CoreXmlReader reader)
    {
        Assert.Equal(CoreXmlNodeType.Element, reader.NodeType); Assert.Equal("p:é", reader.Name);
        Assert.Equal("é", reader.LocalName); Assert.Equal("p", reader.Prefix); Assert.Equal("urn:p", reader.NamespaceURI);
        Assert.Equal(0, reader.Depth); Assert.True(reader.IsEmptyElement); Assert.Equal(6, reader.AttributeCount);
        Assert.Equal("urn:d", reader.LookupNamespace("")); Assert.Equal("urn:p", reader.LookupNamespace("p"));
        Assert.Equal("urn:q", reader.LookupNamespace("q")); Assert.Equal(XmlUri, reader.LookupNamespace("xml"));
        Assert.Null(reader.GetAttribute("plain", "urn:d"));
        (string Name, string Local, string Prefix, string Uri, string Value, char Quote)[] attributes =
        [
            ("xmlns", "xmlns", "", XmlnsUri, "urn:d", '"'),
            ("xmlns:p", "p", "xmlns", XmlnsUri, "urn:p", '\''),
            ("xmlns:q", "q", "xmlns", XmlnsUri, "urn:q", '"'),
            ("plain", "plain", "", "", "L M N O\t\n\ré中😀", '"'),
            ("q:中", "中", "q", "urn:q", "<>&'\"", '\''),
            ("refs", "refs", "", "", "x\r\ny", '"')
        ];
        for (int i = 0; i < attributes.Length; i++)
        {
            var expected = attributes[i]; reader.MoveToAttribute(i);
            Assert.Equal(expected.Name, reader.Name); Assert.Equal(expected.Local, reader.LocalName);
            Assert.Equal(expected.Prefix, reader.Prefix); Assert.Equal(expected.Uri, reader.NamespaceURI);
            Assert.Equal(expected.Value, reader.Value); Assert.Equal(expected.Value, reader.GetAttribute(expected.Local, expected.Uri));
            Assert.Equal(expected.Quote, reader.QuoteChar); Assert.False(reader.IsDefault); Assert.Equal(1, reader.Depth);
            Assert.Equal("urn:d", reader.LookupNamespace("")); Assert.Equal("urn:q", reader.LookupNamespace("q"));
            Assert.True(reader.ReadAttributeValue()); Assert.Equal(CoreXmlNodeType.Text, reader.NodeType);
            Assert.Equal(2, reader.Depth); Assert.Equal(expected.Value, reader.Value);
            Assert.False(reader.ReadAttributeValue()); Assert.True(reader.MoveToElement());
        }
    }

    private static void AssertRoot(XmlReader reader)
    {
        Assert.Equal(XmlNodeType.Element, reader.NodeType); Assert.Equal("p:é", reader.Name);
        Assert.Equal("é", reader.LocalName); Assert.Equal("p", reader.Prefix); Assert.Equal("urn:p", reader.NamespaceURI);
        Assert.Equal(0, reader.Depth); Assert.True(reader.IsEmptyElement); Assert.Equal(6, reader.AttributeCount);
        Assert.Equal("urn:d", reader.LookupNamespace("")); Assert.Equal("urn:p", reader.LookupNamespace("p"));
        Assert.Equal("urn:q", reader.LookupNamespace("q")); Assert.Equal(XmlUri, reader.LookupNamespace("xml"));
        Assert.Null(reader.GetAttribute("plain", "urn:d"));
        (string Name, string Local, string Prefix, string Uri, string Value, char Quote)[] attributes =
        [
            ("xmlns", "xmlns", "", XmlnsUri, "urn:d", '"'),
            ("xmlns:p", "p", "xmlns", XmlnsUri, "urn:p", '\''),
            ("xmlns:q", "q", "xmlns", XmlnsUri, "urn:q", '"'),
            ("plain", "plain", "", "", "L M N O\t\n\ré中😀", '"'),
            ("q:中", "中", "q", "urn:q", "<>&'\"", '\''),
            ("refs", "refs", "", "", "x\r\ny", '"')
        ];
        for (int i = 0; i < attributes.Length; i++)
        {
            var expected = attributes[i]; reader.MoveToAttribute(i);
            Assert.Equal(expected.Name, reader.Name); Assert.Equal(expected.Local, reader.LocalName);
            Assert.Equal(expected.Prefix, reader.Prefix); Assert.Equal(expected.Uri, reader.NamespaceURI);
            Assert.Equal(expected.Value, reader.Value); Assert.Equal(expected.Value, reader.GetAttribute(expected.Local, expected.Uri));
            Assert.Equal(expected.Quote, reader.QuoteChar); Assert.False(reader.IsDefault); Assert.Equal(1, reader.Depth);
            Assert.Equal("urn:d", reader.LookupNamespace("")); Assert.Equal("urn:q", reader.LookupNamespace("q"));
            Assert.True(reader.ReadAttributeValue()); Assert.Equal(XmlNodeType.Text, reader.NodeType);
            Assert.Equal(2, reader.Depth); Assert.Equal(expected.Value, reader.Value);
            Assert.False(reader.ReadAttributeValue()); Assert.True(reader.MoveToElement());
        }
    }

    [Theory]
    [InlineData(1)] [InlineData(64)]
    public void Nested_start_and_end_events_retain_then_restore_namespace_scopes(int buffer)
    {
        const string document = "<r xmlns='urn:a' xmlns:p='urn:p1'><p:c xmlns='urn:b' xmlns:p='urn:p2' plain='v'><z xmlns=''/></p:c><p:s/></r>";
        byte[] bytes = Encoding.UTF8.GetBytes(document);
        (XmlNodeType Type, string Name, string Uri, int Depth, bool Empty, string Default, string P)[] events =
        [
            (XmlNodeType.Element, "r", "urn:a", 0, false, "urn:a", "urn:p1"),
            (XmlNodeType.Element, "p:c", "urn:p2", 1, false, "urn:b", "urn:p2"),
            (XmlNodeType.Element, "z", "", 2, true, "", "urn:p2"),
            (XmlNodeType.EndElement, "p:c", "urn:p2", 1, false, "urn:b", "urn:p2"),
            (XmlNodeType.Element, "p:s", "urn:p1", 1, true, "urn:a", "urn:p1"),
            (XmlNodeType.EndElement, "r", "urn:a", 0, false, "urn:a", "urn:p1")
        ];
        foreach (var (cut, chunk) in Partitions(bytes.Length))
        {
            using var source = new BoundaryStream(bytes, cut, chunk);
            using var reader = new CandidateXmlReader(source, bufferSize: buffer, historicalExperimentalSemantics: true);
            foreach (var expected in events)
            {
                Assert.True(reader.Read()); Assert.Equal((CoreXmlNodeType)(int)expected.Type, reader.NodeType); Assert.Equal(expected.Name, reader.Name);
                Assert.Equal(expected.Uri, reader.NamespaceURI); Assert.Equal(expected.Depth, reader.Depth); Assert.Equal(expected.Empty, reader.IsEmptyElement);
                Assert.Equal(expected.Default, reader.LookupNamespace("")); Assert.Equal(expected.P, reader.LookupNamespace("p"));
                if (expected.Type == XmlNodeType.Element && string.Equals(expected.Name, "p:c", StringComparison.Ordinal))
                {
                    Assert.True(reader.MoveToAttribute("plain")); Assert.Equal("", reader.NamespaceURI); Assert.Equal("v", reader.Value);
                    Assert.Equal("urn:b", reader.LookupNamespace("")); Assert.Equal("urn:p2", reader.LookupNamespace("p")); Assert.True(reader.MoveToElement());
                }
            }
            Assert.False(reader.Read()); Assert.Equal(CoreXmlReadState.EndOfFile, reader.ReadState); Assert.Null(reader.LookupNamespace("p"));
            AssertClosedWithoutSourceIO(reader, source);
        }
    }

    public static IEnumerable<object[]> InvalidTags()
    {
        byte[] prefix = Encoding.UTF8.GetBytes("<r xmlns:p='urn:p' p:a='é😀");
        foreach (string hex in new[] { "C0AF", "EDA080", "F4908080", "F09F92" })
            yield return [prefix.Concat(Convert.FromHexString(hex)).Concat(string.Equals(hex, "F09F92", StringComparison.Ordinal) ? Array.Empty<byte>() : Encoding.UTF8.GetBytes("'/>" )).ToArray(), "InvalidEncoding"];
        foreach (string xml in new[] { "<p:r/>", "<r p:a='v'/>", "<r a='1' a='2'/>", "<r xmlns:p='u' xmlns:q='u' p:a='1' q:a='2'/>", "<r xmlns:xml='bad'/>", "<r xmlns:p=''/>" })
            yield return [Encoding.UTF8.GetBytes(xml), "MalformedDocument"];
        yield return [Encoding.UTF8.GetBytes("<r a='&#0;'/>"), "MalformedSubset"];
        yield return [Encoding.UTF8.GetBytes("<r a='<bad'/>"), "MalformedSubset"];
        yield return [Encoding.UTF8.GetBytes("<r xmlns:p='urn:p' p:a='unterminated"), "TruncatedToken"];
    }

    [Theory]
    [MemberData(nameof(InvalidTags))]
    public void Invalid_or_final_truncated_start_tag_never_publishes_its_root(byte[] bytes, string code)
    {
        foreach (int buffer in new[] { 1, 64 })
        foreach (var (cut, chunk) in Partitions(bytes.Length))
        {
            using var source = new BoundaryStream(bytes, cut, chunk);
            using var reader = new CandidateXmlReader(source, bufferSize: buffer, historicalExperimentalSemantics: true);
            var failure = Assert.Throws<ParserFailure>(() => reader.Read()); Assert.Equal(Enum.Parse<ParserErrorCode>(code), failure.Code);
            if (string.Equals(code, "InvalidEncoding", StringComparison.Ordinal)) Assert.IsType<DecoderFallbackException>(failure.InnerException);
            AssertTerminal(reader, source);
        }
    }

    [Fact]
    public void Exact_document_limit_counts_raw_UTF16_units_without_refill_reset()
    {
        byte[] bytes = Encoding.UTF8.GetBytes(Document);
        foreach (int buffer in new[] { 1, 64 })
        foreach (var (cut, chunk) in Partitions(bytes.Length))
        {
            using var source = new BoundaryStream(bytes, cut, chunk);
            using var exact = new CandidateXmlReader(source, documentLimit: Document.Length, bufferSize: buffer, historicalExperimentalSemantics: true);
            Assert.True(exact.Read()); AssertRoot(exact); Assert.False(exact.Read());
            Assert.Equal(Document.Length, exact.Input.Budget.DocumentCharacters); Assert.Equal(0, exact.Input.Budget.EntityCharacters);
            AssertClosedWithoutSourceIO(exact, source);
            using var shortSource = new BoundaryStream(bytes, cut, chunk);
            using var rejected = new CandidateXmlReader(shortSource, documentLimit: Document.Length - 1, bufferSize: buffer, historicalExperimentalSemantics: true);
            Assert.Equal(ParserErrorCode.DocumentLimit, Assert.Throws<ParserFailure>(() => rejected.Read()).Code);
            AssertTerminal(rejected, shortSource);
        }
    }

    [Fact]
    public void Source_IO_failure_inside_attribute_preserves_primary_and_stops_IO()
    {
        byte[] bytes = Encoding.UTF8.GetBytes("<r a='" + new string('x', 128) + "'/>");
        foreach (int buffer in new[] { 1, 64 })
        foreach (var (cut, chunk) in Partitions(bytes.Length))
        {
            var failure = new IOException("injected inside attribute");
            using var source = new BoundaryStream(bytes, cut, chunk) { FailureAt = 32, Failure = failure };
            using var reader = new CandidateXmlReader(source, bufferSize: buffer, historicalExperimentalSemantics: true);
            Assert.Same(failure, Assert.Throws<IOException>(() => reader.Read())); Assert.Equal(32, source.Position);
            AssertTerminal(reader, source);
        }
    }

    [Fact]
    public void Transport_cut_is_not_lost_when_consumer_requests_less_than_first_part()
    {
        byte[] bytes = Encoding.UTF8.GetBytes("abcdefg"), buffer = new byte[bytes.Length];
        using var split = new BoundaryStream(bytes, 4, int.MaxValue);
        Assert.Equal(1, split.Read(buffer, 0, 1)); Assert.Equal(3, split.Read(buffer, 1, 6));
        Assert.Equal(4, split.Position); Assert.Equal(3, split.Read(buffer, 4, 3)); Assert.Equal(bytes, buffer);
        Assert.Equal(0, split.Read(buffer, 0, buffer.Length));
        using var oneByte = new BoundaryStream(bytes, bytes.Length, 1);
        for (int i = 0; i < bytes.Length; i++) Assert.Equal(1, oneByte.Read(buffer, i, bytes.Length - i));
        Assert.Equal(bytes, buffer); Assert.Equal(0, oneByte.Read(buffer, 0, buffer.Length));
    }

    private static void AssertTerminal(CandidateXmlReader reader, BoundaryStream source)
    {
        Assert.Equal(CoreXmlReadState.Error, reader.ReadState); Assert.False(reader.EOF); Assert.Equal(CoreXmlNodeType.None, reader.NodeType);
        Assert.Empty(reader.Name); Assert.Empty(reader.LocalName); Assert.Empty(reader.Prefix); Assert.Empty(reader.NamespaceURI);
        Assert.Equal(0, reader.AttributeCount); Assert.Equal(0, reader.Input.EntityDepth); Assert.Null(reader.LookupNamespace("p"));
        Assert.Equal(XmlUri, reader.LookupNamespace("xml")); int calls = source.ReadCalls;
        Assert.False(reader.Read()); Assert.False(reader.Read()); Assert.Equal(calls, source.ReadCalls);
        AssertClosedWithoutSourceIO(reader, source);
    }

    private static void AssertClosedWithoutSourceIO(CandidateXmlReader reader, BoundaryStream source)
    {
        int calls = source.ReadCalls; reader.Close(); reader.Close();
        Assert.Equal(CoreXmlReadState.Closed, reader.ReadState); Assert.False(reader.EOF); Assert.False(reader.Read());
        Assert.Equal(calls, source.ReadCalls); Assert.True(source.CanRead);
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
