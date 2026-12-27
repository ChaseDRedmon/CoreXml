using System.Text;
using CoreXml.Internal.Reader;
using System.Xml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class CandidateStartTagByteBoundaryTests
{
    private const string XmlUri = "http://www.w3.org/XML/1998/namespace";
    private const string XmlnsUri = "http://www.w3.org/2000/xmlns/";
    private const string Document = "<p:é xmlns=\"urn:d\" xmlns:p='urn:p' xmlns:q=\"urn:q\" plain=\"L\tM\r\nN\rO&#x9;&#xA;&#xD;é中😀\" q:中='&lt;&gt;&amp;&apos;&quot;' refs=\"x&#xD;&#xA;y\"/>";
    [TestCase(1)] [TestCase(2)] [TestCase(7)] [TestCase(64)]
    public void Complete_start_tag_and_normalized_attributes_survive_every_byte_cut(int buffer)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(Document);
        foreach (var (cut, chunk) in Partitions(bytes.Length))
        {
            using var source = new BoundaryStream(bytes, cut, chunk);
            using var reader = new Utf16ConformanceXmlReader(source, bufferSize: buffer, documentLimit: Document.Length, historicalExperimentalSemantics: true);
            source.ReadCalls.ShouldBe(0);
            source.Observe = () => { reader.NodeType.ShouldBe(CoreXmlNodeType.None); reader.AttributeCount.ShouldBe(0); };
            reader.Read().ShouldBeTrue(); AssertRoot(reader); (source.ReadCalls > 0).ShouldBeTrue();
            reader.Read().ShouldBeFalse(); reader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
            reader.Input.Budget.DocumentCharacters.ShouldBe(Document.Length); reader.Input.Budget.EntityCharacters.ShouldBe(0);
            AssertClosedWithoutSourceIO(reader, source);
        }
    }

    [Test]
    public void Independent_root_oracle_also_matches_native_for_this_fixture()
    {
        using var reader = XmlReader.Create(new StringReader(Document), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        reader.Read().ShouldBeTrue(); AssertRoot(reader); reader.Read().ShouldBeFalse();
    }

    private static void AssertRoot(CoreXmlReader reader)
    {
        reader.NodeType.ShouldBe(CoreXmlNodeType.Element); reader.Name.ShouldBe("p:é");
        reader.LocalName.ShouldBe("é"); reader.Prefix.ShouldBe("p"); reader.NamespaceURI.ShouldBe("urn:p");
        reader.Depth.ShouldBe(0); reader.IsEmptyElement.ShouldBeTrue(); reader.AttributeCount.ShouldBe(6);
        reader.LookupNamespace("").ShouldBe("urn:d"); reader.LookupNamespace("p").ShouldBe("urn:p");
        reader.LookupNamespace("q").ShouldBe("urn:q"); reader.LookupNamespace("xml").ShouldBe(XmlUri);
        reader.GetAttribute("plain", "urn:d").ShouldBeNull();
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
            reader.Name.ShouldBe(expected.Name); reader.LocalName.ShouldBe(expected.Local);
            reader.Prefix.ShouldBe(expected.Prefix); reader.NamespaceURI.ShouldBe(expected.Uri);
            reader.Value.ShouldBe(expected.Value); reader.GetAttribute(expected.Local, expected.Uri).ShouldBe(expected.Value);
            reader.QuoteChar.ShouldBe(expected.Quote); reader.IsDefault.ShouldBeFalse(); reader.Depth.ShouldBe(1);
            reader.LookupNamespace("").ShouldBe("urn:d"); reader.LookupNamespace("q").ShouldBe("urn:q");
            reader.ReadAttributeValue().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.Text);
            reader.Depth.ShouldBe(2); reader.Value.ShouldBe(expected.Value);
            reader.ReadAttributeValue().ShouldBeFalse(); reader.MoveToElement().ShouldBeTrue();
        }
    }

    private static void AssertRoot(XmlReader reader)
    {
        reader.NodeType.ShouldBe(XmlNodeType.Element); reader.Name.ShouldBe("p:é");
        reader.LocalName.ShouldBe("é"); reader.Prefix.ShouldBe("p"); reader.NamespaceURI.ShouldBe("urn:p");
        reader.Depth.ShouldBe(0); reader.IsEmptyElement.ShouldBeTrue(); reader.AttributeCount.ShouldBe(6);
        reader.LookupNamespace("").ShouldBe("urn:d"); reader.LookupNamespace("p").ShouldBe("urn:p");
        reader.LookupNamespace("q").ShouldBe("urn:q"); reader.LookupNamespace("xml").ShouldBe(XmlUri);
        reader.GetAttribute("plain", "urn:d").ShouldBeNull();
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
            reader.Name.ShouldBe(expected.Name); reader.LocalName.ShouldBe(expected.Local);
            reader.Prefix.ShouldBe(expected.Prefix); reader.NamespaceURI.ShouldBe(expected.Uri);
            reader.Value.ShouldBe(expected.Value); reader.GetAttribute(expected.Local, expected.Uri).ShouldBe(expected.Value);
            reader.QuoteChar.ShouldBe(expected.Quote); reader.IsDefault.ShouldBeFalse(); reader.Depth.ShouldBe(1);
            reader.LookupNamespace("").ShouldBe("urn:d"); reader.LookupNamespace("q").ShouldBe("urn:q");
            reader.ReadAttributeValue().ShouldBeTrue(); reader.NodeType.ShouldBe(XmlNodeType.Text);
            reader.Depth.ShouldBe(2); reader.Value.ShouldBe(expected.Value);
            reader.ReadAttributeValue().ShouldBeFalse(); reader.MoveToElement().ShouldBeTrue();
        }
    }
    [TestCase(1)] [TestCase(64)]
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
            using var reader = new Utf16ConformanceXmlReader(source, bufferSize: buffer, historicalExperimentalSemantics: true);
            foreach (var expected in events)
            {
                reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe((CoreXmlNodeType)(int)expected.Type); reader.Name.ShouldBe(expected.Name);
                reader.NamespaceURI.ShouldBe(expected.Uri); reader.Depth.ShouldBe(expected.Depth); reader.IsEmptyElement.ShouldBe(expected.Empty);
                reader.LookupNamespace("").ShouldBe(expected.Default); reader.LookupNamespace("p").ShouldBe(expected.P);
                if (expected.Type == XmlNodeType.Element && string.Equals(expected.Name, "p:c", StringComparison.Ordinal))
                {
                    reader.MoveToAttribute("plain").ShouldBeTrue(); reader.NamespaceURI.ShouldBe(""); reader.Value.ShouldBe("v");
                    reader.LookupNamespace("").ShouldBe("urn:b"); reader.LookupNamespace("p").ShouldBe("urn:p2"); reader.MoveToElement().ShouldBeTrue();
                }
            }
            reader.Read().ShouldBeFalse(); reader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile); reader.LookupNamespace("p").ShouldBeNull();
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
    [TestCaseSource(nameof(InvalidTags))]
    public void Invalid_or_final_truncated_start_tag_never_publishes_its_root(byte[] bytes, string code)
    {
        foreach (int buffer in new[] { 1, 64 })
        foreach (var (cut, chunk) in Partitions(bytes.Length))
        {
            using var source = new BoundaryStream(bytes, cut, chunk);
            using var reader = new Utf16ConformanceXmlReader(source, bufferSize: buffer, historicalExperimentalSemantics: true);
            var failure = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => reader.Read()); failure.Code.ShouldBe(Enum.Parse<ParserErrorCode>(code));
            if (string.Equals(code, "InvalidEncoding", StringComparison.Ordinal)) failure.InnerException.ShouldBeOfType<DecoderFallbackException>();
            AssertTerminal(reader, source);
        }
    }

    [Test]
    public void Exact_document_limit_counts_raw_UTF16_units_without_refill_reset()
    {
        byte[] bytes = Encoding.UTF8.GetBytes(Document);
        foreach (int buffer in new[] { 1, 64 })
        foreach (var (cut, chunk) in Partitions(bytes.Length))
        {
            using var source = new BoundaryStream(bytes, cut, chunk);
            using var exact = new Utf16ConformanceXmlReader(source, documentLimit: Document.Length, bufferSize: buffer, historicalExperimentalSemantics: true);
            exact.Read().ShouldBeTrue(); AssertRoot(exact); exact.Read().ShouldBeFalse();
            exact.Input.Budget.DocumentCharacters.ShouldBe(Document.Length); exact.Input.Budget.EntityCharacters.ShouldBe(0);
            AssertClosedWithoutSourceIO(exact, source);
            using var shortSource = new BoundaryStream(bytes, cut, chunk);
            using var rejected = new Utf16ConformanceXmlReader(shortSource, documentLimit: Document.Length - 1, bufferSize: buffer, historicalExperimentalSemantics: true);
            ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => rejected.Read()).Code.ShouldBe(ParserErrorCode.DocumentLimit);
            AssertTerminal(rejected, shortSource);
        }
    }

    [Test]
    public void Source_IO_failure_inside_attribute_preserves_primary_and_stops_IO()
    {
        byte[] bytes = Encoding.UTF8.GetBytes("<r a='" + new string('x', 128) + "'/>");
        foreach (int buffer in new[] { 1, 64 })
        foreach (var (cut, chunk) in Partitions(bytes.Length))
        {
            var failure = new IOException("injected inside attribute");
            using var source = new BoundaryStream(bytes, cut, chunk) { FailureAt = 32, Failure = failure };
            using var reader = new Utf16ConformanceXmlReader(source, bufferSize: buffer, historicalExperimentalSemantics: true);
            ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => reader.Read()).ShouldBeSameAs(failure); source.Position.ShouldBe(32);
            AssertTerminal(reader, source);
        }
    }

    [Test]
    public void Transport_cut_is_not_lost_when_consumer_requests_less_than_first_part()
    {
        byte[] bytes = Encoding.UTF8.GetBytes("abcdefg"), buffer = new byte[bytes.Length];
        using var split = new BoundaryStream(bytes, 4, int.MaxValue);
        split.Read(buffer, 0, 1).ShouldBe(1); split.Read(buffer, 1, 6).ShouldBe(3);
        split.Position.ShouldBe(4); split.Read(buffer, 4, 3).ShouldBe(3); buffer.ShouldBe(bytes);
        split.Read(buffer, 0, buffer.Length).ShouldBe(0);
        using var oneByte = new BoundaryStream(bytes, bytes.Length, 1);
        for (int i = 0; i < bytes.Length; i++) oneByte.Read(buffer, i, bytes.Length - i).ShouldBe(1);
        buffer.ShouldBe(bytes); oneByte.Read(buffer, 0, buffer.Length).ShouldBe(0);
    }

    private static void AssertTerminal(Utf16ConformanceXmlReader reader, BoundaryStream source)
    {
        reader.ReadState.ShouldBe(CoreXmlReadState.Error); reader.EOF.ShouldBeFalse(); reader.NodeType.ShouldBe(CoreXmlNodeType.None);
        reader.Name.ShouldBeEmpty(); reader.LocalName.ShouldBeEmpty(); reader.Prefix.ShouldBeEmpty(); reader.NamespaceURI.ShouldBeEmpty();
        reader.AttributeCount.ShouldBe(0); reader.Input.EntityDepth.ShouldBe(0); reader.LookupNamespace("p").ShouldBeNull();
        reader.LookupNamespace("xml").ShouldBe(XmlUri); int calls = source.ReadCalls;
        reader.Read().ShouldBeFalse(); reader.Read().ShouldBeFalse(); source.ReadCalls.ShouldBe(calls);
        AssertClosedWithoutSourceIO(reader, source);
    }

    private static void AssertClosedWithoutSourceIO(Utf16ConformanceXmlReader reader, BoundaryStream source)
    {
        int calls = source.ReadCalls; reader.Close(); reader.Close();
        reader.ReadState.ShouldBe(CoreXmlReadState.Closed); reader.EOF.ShouldBeFalse(); reader.Read().ShouldBeFalse();
        source.ReadCalls.ShouldBe(calls); source.CanRead.ShouldBeTrue();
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
