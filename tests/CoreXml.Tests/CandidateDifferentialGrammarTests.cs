using System.Text;
using CoreXml.Internal.Reader;
using System.Xml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

// A finite DTD-free grammar, not a conformance or security stress suite.
public sealed class CandidateDifferentialGrammarTests
{
    private const uint Seed = 0x71A49B23;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    [Test]
    public void Seeded_grammar_matches_independent_events_on_original_bytes()
    {
        var coverage = new HashSet<string>(StringComparer.Ordinal);
        uint state = Seed;
        for (int sample = 0; sample < 96; sample++)
        {
            var xml = new StringBuilder();
            var expected = new List<string>();
            Element(0, "", "", sample);
            byte[] bytes = Utf8.GetBytes(xml.ToString());
            (bytes.Length < 8192).ShouldBeTrue("Generator exceeded its physical bound.");
            foreach (int schedule in new[] { 0, 1 })
            {
                string repro = $"seed=0x{Seed:X8}, sample={sample}, schedule={schedule}, xml={xml}";
                using var nativeInput = new Chunks(bytes, schedule);
                using var native = XmlReader.Create(nativeInput, new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                    IgnoreWhitespace = false, IgnoreComments = false, IgnoreProcessingInstructions = false
                });
                using var candidateInput = new Chunks(bytes, schedule);
                using var candidate = new Utf16ConformanceXmlReader(candidateInput, bufferSize: 7, historicalExperimentalSemantics: true);
                using var decoded = new Utf16ConformanceXmlReader(new StringReader(Utf8.GetString(bytes)), bufferSize: 1, historicalExperimentalSemantics: true);
                Check(expected, native, repro + ", native");
                Check(expected, candidate, repro + ", candidate-stream");
                Check(expected, decoded, repro + ", candidate-decoded");
            }

            void Element(int depth, string inheritedDefault, string inheritedPrefix, int choice)
            {
                string local = "n" + (Next() % 17);
                bool prefixed = (choice & 1) != 0;
                string name = prefixed ? "p:" + local : local;
                string defaultNs = inheritedDefault, prefixNs = inheritedPrefix;
                var attrs = new List<string>();
                xml.Append('<').Append(name);
                if (depth == 0 || choice % 3 == 0)
                {
                    defaultNs = depth == 0 ? "urn:root" : "";
                    Attribute("xmlns", "http://www.w3.org/2000/xmlns/", "xmlns", defaultNs, defaultNs);
                    coverage.Add(depth == 0 ? "default-bind" : "default-reset");
                }
                if (depth == 0 || choice % 3 == 1)
                {
                    prefixNs = depth == 0 ? "urn:p" : "urn:shadow";
                    Attribute("xmlns:p", "http://www.w3.org/2000/xmlns/", "p", prefixNs, prefixNs);
                    coverage.Add(depth == 0 ? "prefix-bind" : "prefix-shadow");
                }
                // Attribute normalization is generated from paired lexical/semantic atoms,
                // never inferred by reading the emitted XML with either implementation.
                int atom = choice % 4;
                string raw = atom switch
                {
                    0 => "é😀&amp;&lt;&gt;&quot;&apos;",
                    1 => "a\r\nb\rc\nd\te",
                    2 => "&#x9;&#10;&#13;&#x1F600;",
                    _ => "plain"
                };
                string value = atom switch
                {
                    0 => "é😀&<>\"'", 1 => "a b c d e", 2 => "\t\n\r😀", _ => "plain"
                };
                Attribute("a", "", "a", raw, value);
                Attribute("p:a", prefixNs, "a", "v", "v");
                coverage.Add("attribute-" + atom);
                string ns = prefixed ? prefixNs : defaultNs;
                bool empty = depth > 0 && choice % 4 == 0;
                attrs.Sort(StringComparer.Ordinal);
                expected.Add(Start(depth, local, ns, empty, attrs));
                xml.Append(empty ? "/>" : ">");
                coverage.Add(prefixed ? "prefixed" : "unprefixed");
                if (empty) { coverage.Add("empty"); return; }
                coverage.Add("paired");
                int content = choice % 4;
                if (content == 0)
                {
                    xml.Append("xé😀&amp;&#xD;\r\ny");
                    expected.Add(Event("text", depth + 1, "", "", "xé😀&\r\ny"));
                    coverage.Add("entity-text");
                }
                else if (content == 1)
                {
                    xml.Append("<!--c--><?go data?><![CDATA[é\r\nz]]>");
                    expected.Add(Event("Comment", depth + 1, "", "", "c"));
                    expected.Add(Event("ProcessingInstruction", depth + 1, "go", "", "data"));
                    expected.Add(Event("CDATA", depth + 1, "", "", "é\nz"));
                    coverage.Add("markup");
                }
                else if (content == 2)
                {
                    xml.Append(" \r\n\t");
                    expected.Add(Event("text", depth + 1, "", "", " \n\t"));
                    coverage.Add("whitespace");
                }
                if (depth < 2)
                {
                    int children = 1 + (int)(Next() % 3);
                    coverage.Add("children-" + children);
                    for (int child = 0; child < children; child++)
                        Element(depth + 1, defaultNs, prefixNs, (int)(Next() % 24));
                    // Reading this sibling after a shadowed child also checks scope restoration.
                    xml.Append("<p:after/>");
                    expected.Add(Start(depth + 1, "after", prefixNs, true, []));
                    coverage.Add("scope-restoration");
                }
                xml.Append("</").Append(name).Append('>');
                expected.Add(Event("EndElement", depth, local, ns, ""));

                void Attribute(string qname, string uri, string attributeLocal, string lexical, string semantic)
                {
                    char quote = (choice & 2) == 0 ? '"' : '\'';
                    xml.Append(' ').Append(qname).Append('=').Append(quote).Append(lexical).Append(quote);
                    attrs.Add(Event("attribute", 0, attributeLocal, uri, semantic));
                    coverage.Add(quote == '"' ? "double-quote" : "single-quote");
                }
            }
        }
        foreach (string branch in new[] { "default-bind", "default-reset", "prefix-bind", "prefix-shadow",
                     "prefixed", "unprefixed", "empty", "paired", "entity-text", "markup", "whitespace",
                     "children-1", "children-2", "children-3", "scope-restoration", "double-quote", "single-quote",
                     "attribute-0", "attribute-1", "attribute-2", "attribute-3" })
            coverage.Contains(branch).ShouldBeTrue($"seed=0x{Seed:X8}: missing grammar branch {branch}");

        uint Next() { state = unchecked(state * 1664525 + 1013904223); return state; }
    }

    [Test]
    public void Independently_located_malformed_mutations_require_syntax_rejection()
    {
        // Each insertion/deletion has an independent grammar reason and explicit offset;
        // no parser result is used to label wellformedness or locate the mutation.
        var mutations = new (string Before, string Bad, string After, string Reason)[]
        {
            ("<r><c>", "</wrong>", "</r>", "mismatched child end tag"),
            ("<r a='v'", " a='w'", "/>", "duplicate attribute"),
            ("<r>", "&missing;", "</r>", "undeclared entity without a DTD"),
            ("<r a='", "<", "'/>", "literal less-than in attribute"),
            ("<r>", "]]> ", "</r>", "CDATA terminator in character data"),
            ("<r><!--", "a--b", "--></r>", "double hyphen in comment"),
            ("<r><", "q:c", "/></r>", "unbound element prefix"),
            ("<r a='", "&#0;", "'/>", "forbidden character reference"),
            ("<r/>", "<s/>", "", "second document element"),
            ("<r><c", "", "", "truncated start tag")
        };
        for (int sample = 0; sample < mutations.Length; sample++)
        {
            var m = mutations[sample];
            byte[] bytes = Utf8.GetBytes(m.Before + m.Bad + m.After);
            foreach (int schedule in new[] { 0, 1 })
            {
                string repro = $"seed=0x{Seed:X8}, mutation={sample}, byteOffset={Utf8.GetByteCount(m.Before)}, " +
                    $"reason={m.Reason}, schedule={schedule}, xml={Utf8.GetString(bytes)}";
                using var nativeInput = new Chunks(bytes, schedule);
                using var native = XmlReader.Create(nativeInput, new XmlReaderSettings
                    { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
                (TestRecord.Exception(() => ReadEvents(native)) is XmlException).ShouldBeTrue(repro + ", native must reject");
                using var input = new Chunks(bytes, schedule);
                using var candidate = new Utf16ConformanceXmlReader(input, bufferSize: 7, historicalExperimentalSemantics: true);
                using var decoded = new Utf16ConformanceXmlReader(new StringReader(Utf8.GetString(bytes)), bufferSize: 1, historicalExperimentalSemantics: true);
                foreach (CoreXmlReader reader in new CoreXmlReader[] { candidate, decoded })
                {
                    Exception? error = TestRecord.Exception(() => ReadEvents(reader));
                    (error is ParserFailure failure && failure.Code is
                        ParserErrorCode.MalformedDocument or ParserErrorCode.MalformedSubset or ParserErrorCode.TruncatedToken).ShouldBeTrue(                        repro + $", route={(ReferenceEquals(reader, candidate) ? "stream" : "decoded")}, candidate error={error}");
                }
            }
        }
        mutations.Select(x => x.Reason).Distinct(StringComparer.Ordinal).Count().ShouldBe(10);
    }

    private static void Check(List<string> expected, CoreXmlReader reader, string repro)
    {
        List<string>? actual = null;
        Exception? error = TestRecord.Exception(() => actual = ReadEvents(reader));
        (error is null).ShouldBeTrue(repro + $", unexpected error={error}");
        expected.SequenceEqual(actual!, StringComparer.Ordinal).ShouldBeTrue(repro + "\nexpected=" + string.Join("\n", expected) +
            "\nactual=" + string.Join("\n", actual!));
    }

    private static void Check(List<string> expected, XmlReader reader, string repro)
    {
        List<string>? actual = null;
        Exception? error = TestRecord.Exception(() => actual = ReadEvents(reader));
        (error is null).ShouldBeTrue(repro + $", unexpected error={error}");
        expected.SequenceEqual(actual!, StringComparer.Ordinal).ShouldBeTrue(repro + "\nexpected=" + string.Join("\n", expected) +
            "\nactual=" + string.Join("\n", actual!));
    }

    private static List<string> ReadEvents(CoreXmlReader reader)
    {
        var events = new List<string>();
        var text = new StringBuilder();
        int textDepth = -1;
        while (reader.Read())
        {
            if (reader.NodeType is CoreXmlNodeType.Text or CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace)
            {
                if (textDepth != reader.Depth) Flush();
                textDepth = reader.Depth;
                text.Append(reader.Value);
                continue;
            }
            Flush();
            if (reader.NodeType == CoreXmlNodeType.Element)
            {
                string local = reader.LocalName, ns = reader.NamespaceURI;
                int depth = reader.Depth;
                bool empty = reader.IsEmptyElement;
                var attributes = new List<string>();
                if (reader.MoveToFirstAttribute())
                {
                    do { attributes.Add(Event("attribute", 0, reader.LocalName, reader.NamespaceURI, reader.Value)); }
                    while (reader.MoveToNextAttribute());
                    reader.MoveToElement();
                }
                attributes.Sort(StringComparer.Ordinal);
                events.Add(Start(depth, local, ns, empty, attributes));
            }
            else events.Add(Event(reader.NodeType.ToString(), reader.Depth, reader.LocalName, reader.NamespaceURI, reader.Value));
        }
        Flush();
        return events;
        void Flush()
        {
            if (textDepth < 0) return;
            events.Add(Event("text", textDepth, "", "", text.ToString()));
            text.Clear(); textDepth = -1;
        }
    }

    private static List<string> ReadEvents(XmlReader reader)
    {
        var events = new List<string>();
        var text = new StringBuilder();
        int textDepth = -1;
        while (reader.Read())
        {
            if (reader.NodeType is XmlNodeType.Text or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace)
            {
                if (textDepth != reader.Depth) Flush();
                textDepth = reader.Depth;
                text.Append(reader.Value);
                continue;
            }
            Flush();
            if (reader.NodeType == XmlNodeType.Element)
            {
                string local = reader.LocalName, ns = reader.NamespaceURI;
                int depth = reader.Depth;
                bool empty = reader.IsEmptyElement;
                var attributes = new List<string>();
                if (reader.MoveToFirstAttribute())
                {
                    do { attributes.Add(Event("attribute", 0, reader.LocalName, reader.NamespaceURI, reader.Value)); }
                    while (reader.MoveToNextAttribute());
                    reader.MoveToElement();
                }
                attributes.Sort(StringComparer.Ordinal);
                events.Add(Start(depth, local, ns, empty, attributes));
            }
            else events.Add(Event(reader.NodeType.ToString(), reader.Depth, reader.LocalName, reader.NamespaceURI, reader.Value));
        }
        Flush();
        return events;
        void Flush()
        {
            if (textDepth < 0) return;
            events.Add(Event("text", textDepth, "", "", text.ToString()));
            text.Clear(); textDepth = -1;
        }
    }

    // Length prefixes avoid delimiter collisions in values. Only adjacent text-like
    // chunks are merged; CDATA, comments, PI, depth, empty syntax and names survive.
    private static string Event(string kind, int depth, string local, string ns, string value) =>
        $"{kind}:{depth}:{local.Length}:{local}:{ns.Length}:{ns}:{value.Length}:{value}";
    private static string Start(int depth, string local, string ns, bool empty, List<string> attrs) =>
        Event("Element", depth, local, ns, empty.ToString()) + string.Concat(attrs.Select(a => $"|{a.Length}:{a}"));

    private sealed class Chunks(byte[] bytes, int schedule) : Stream
    {
        private int position, calls;
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            int chunk = schedule == 0 ? 1 : (calls++ % 4) switch { 0 => 2, 1 => 3, 2 => 1, _ => 7 };
            int count = Math.Min(Math.Min(buffer.Length, chunk), bytes.Length - position);
            bytes.AsSpan(position, count).CopyTo(buffer);
            position += count;
            return count;
        }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
