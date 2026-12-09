using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using Xunit;
using XmlTools.Shared.HistoricalNativeReader;
using System.Text.Xml.Internal.Reader;
using static SystemTextXml.Tests.OwnedReaderFailureAssertions;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

// Independent literals for the bounded duplicate guard, not namespace projection or corpus substitutes.
public sealed class NormalizedNamespaceCollisionTests
{
    private const string DiagnosticPrefix = "Duplicate expanded XML attribute name.";
    private const string Dtd = "<!DOCTYPE r [<!ATTLIST r xmlns:a NMTOKENS #IMPLIED xmlns NMTOKENS #IMPLIED><!ATTLIST scope xmlns:a NMTOKENS #IMPLIED>]>";
    private static XmlSerializerOptions Options() => new()
    {
        AllowDtd = true, MaxCharactersInDocument = 4096, MaxCharactersFromEntities = 128, MaxDepth = 16
    };

    [Theory]
    [InlineData("<r xmlns:a=' urn:u ' xmlns:b='urn:u' a:x='1' b:x='2'/>")]
    [InlineData("<r a:x='1' b:x='2' xmlns:b='urn:u' xmlns:a=' urn:u '/>")]
    [InlineData("<r xmlns:a=' urn:u ' xmlns:b='urn:u'><bad a:x='1' b:x='2'/></r>")]
    [InlineData("<r xmlns:a=' urn:u ' xmlns:b='urn:u'><scope xmlns:a='urn:v'/><bad a:x='1' b:x='2'/></r>")]
    [InlineData("<r xmlns:a=' urn:u ' xmlns:b='urn:u'><scope xmlns:a='urn:v'></scope><bad a:x='1' b:x='2'/></r>")]
    public void Normalized_duplicates_are_rejected_before_the_start_node_is_returned(string body)
    {
        foreach (bool bytes in new[] { false, true })
        {
            using var text = new CountingTextReader(Dtd + body);
            using var stream = new CountingStream(Dtd + body);
            using var reader = bytes ? HistoricalNativeReaderFactory.CreateReader(stream, Options()) : HistoricalNativeReaderFactory.CreateReader(text, Options());
            var failure = Assert.Throws<XmlException>(() =>
            {
                while (reader.Read())
                    if (reader.NodeType == CoreXmlNodeType.Element)
                        Assert.DoesNotContain(reader.LocalName, new[] { body.Contains("<bad") ? "bad" : "r" }, StringComparer.Ordinal);
            });
            AssertGuardFailure(failure);
            Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
            int reads = text.Reads;
            int streamReads = stream.Reads;
            Assert.False(reader.Read()); Assert.False(reader.Read());
            Assert.Equal(reads, text.Reads); Assert.Equal(streamReads, stream.Reads);
        }
    }

    [Theory]
    // Typed declaration alone is valid. No assertion requires changing native namespace projection.
    [InlineData("<r xmlns:a=' urn:u ' a:x='1'/>")]
    // CDATA bindings must not be blanket-trimmed.
    [InlineData("<r xmlns:b=' urn:u ' xmlns:c='urn:u' b:x='1' c:x='2'/>")]
    // An empty element and a closed sibling must release their effective bindings.
    [InlineData("<r xmlns:a='urn:v' xmlns:b='urn:u'><scope xmlns:a=' urn:u '/><next a:x='1' b:x='2'/></r>")]
    [InlineData("<r xmlns:a='urn:v' xmlns:b='urn:u'><scope xmlns:a=' urn:u '></scope><next a:x='1' b:x='2'/></r>")]
    // Local rebinding overrides inherited normalization state.
    [InlineData("<r xmlns:a=' urn:u ' xmlns:b='urn:u'><next xmlns:a='urn:v' a:x='1' b:x='2'/></r>")]
    [InlineData("<r xmlns:a=' urn:u ' xmlns:b='urn:u'><next xmlns:a=' urn:u ' a:x='1' b:x='2'/></r>")]
    // Default namespaces never qualify unprefixed attributes; order is irrelevant.
    [InlineData("<r xmlns=' urn:u ' xmlns:a=' urn:u ' x='1' a:x='2'/>")]
    [InlineData("<r a:x='2' x='1' xmlns:a=' urn:u ' xmlns=' urn:u '/>")]
    // Names differing in local part are not duplicates.
    [InlineData("<r xmlns:a=' urn:u ' xmlns:b='urn:u' a:x='1' b:y='2'/>")]
    public void Nonduplicates_and_scope_changes_remain_accepted(string body)
    {
        foreach (bool bytes in new[] { false, true })
        {
            using var text = new StringReader(Dtd + body);
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(Dtd + body));
            using var reader = bytes ? HistoricalNativeReaderFactory.CreateReader(stream, Options()) : HistoricalNativeReaderFactory.CreateReader(text, Options());
            while (reader.Read()) { }
            Assert.Equal(CoreXmlReadState.EndOfFile, reader.ReadState);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Skip_and_subtree_cannot_bypass_the_guard(bool subtree)
    {
        const string body = "<r xmlns:a=' urn:u ' xmlns:b='urn:u'><bad a:x='1' b:x='2'/></r>";
        foreach (bool bytes in new[] { false, true })
        {
            using var text = new CountingTextReader(Dtd + body);
            using var stream = new CountingStream(Dtd + body);
            using var reader = bytes ? HistoricalNativeReaderFactory.CreateReader(stream, Options()) : HistoricalNativeReaderFactory.CreateReader(text, Options());
            reader.MoveToContent();
            var failure = Assert.Throws<XmlException>(() =>
            {
                if (subtree)
                {
                    using var nested = reader.ReadSubtree();
                    while (nested.Read()) { }
                }
                else reader.Skip();
            });
            AssertGuardFailure(failure);
            Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
            int reads = text.Reads, streamReads = stream.Reads;
            Assert.False(reader.Read());
            reader.Skip();
            Assert.False(reader.Read());
            Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
            Assert.Equal(reads, text.Reads);
            Assert.Equal(streamReads, stream.Reads);
        }
    }

    [Fact]
    public void Dtd_enabled_serializer_routes_reject_even_in_unknown_skipped_content()
    {
        foreach (string route in new[] { "string", "chars", "bytes", "stream", "metadata-string", "metadata-chars", "metadata-bytes", "metadata-stream", "context-string", "context-chars", "context-bytes", "context-stream" })
        {
            Assert.NotNull(Read(Dtd + "<r xmlns:a=' urn:u '><unknown a:x='1'/></r>", route));
            AssertOwnedDuplicate(Assert.Throws<XmlProcessingException>(() => Read(Dtd + "<r xmlns:a=' urn:u ' xmlns:b='urn:u'><unknown a:x='1' b:x='2'/></r>", route)));
            AssertOwnedDuplicate(Assert.Throws<XmlProcessingException>(() => Read(Dtd + "<r xmlns:a=' urn:u ' xmlns:b='urn:u' a:x='1' b:x='2'/>", route)));
        }
        // Async APIs intentionally prohibit DTDs and are not enabled by these tests.
    }

    [Theory]
    [InlineData(1, true, false)]
    [InlineData(16, true, true)]
    [InlineData(16, false, false)]
    public void Legitimate_siblings_have_a_cumulative_uri_work_boundary(int siblings, bool correction, bool exhausted)
    {
        string uri = "urn:" + new string('u', 508);
        string xml = Dtd + $"<r xmlns:a='{(correction ? " " + uri + " " : uri)}' xmlns:b='urn:b'>"
            + string.Concat(Enumerable.Repeat("<next a:x='1' b:x='2'/>", siblings)) + "</r>";
        Assert.True(xml.Length < 4096);
        using var text = new CountingTextReader(xml);
        using var reader = HistoricalNativeReaderFactory.CreateReader(text, Options());
        if (!exhausted)
        {
            while (reader.Read()) { }
            Assert.Equal(CoreXmlReadState.EndOfFile, reader.ReadState);
            return;
        }
        var failure = Assert.Throws<XmlException>(() => { while (reader.Read()) { } });
        Assert.StartsWith("XML namespace comparison resource limit exceeded.", failure.Message);
        Assert.Equal("resource-limit-policy", XmlConformance.Selection.PolicyReason(failure));
        Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
        int reads = text.Reads;
        Assert.False(reader.Read());
        Assert.False(reader.Read());
        Assert.Equal(reads, text.Reads);
    }

    private static void AssertOwnedDuplicate(XmlProcessingException failure)
    {
        AssertParserFailure(failure, ParserErrorCode.MalformedDocument, "Duplicate expanded attribute name.");
        Assert.True(failure.LineNumber > 0);
        Assert.True(failure.LinePosition > 0);
    }

    private static void AssertGuardFailure(XmlException failure)
    {
        Assert.StartsWith(DiagnosticPrefix, failure.Message);
        // Physical location is independent of the guard's diagnostic identity.
        Assert.True(failure.LineNumber > 0);
        Assert.True(failure.LinePosition > 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Unrelated_malformed_xml_is_not_a_duplicate_diagnostic(bool bytes)
    {
        using var text = new StringReader(Dtd + "<r><broken></r>");
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(Dtd + "<r><broken></r>"));
        using var reader = bytes ? HistoricalNativeReaderFactory.CreateReader(stream, Options()) : HistoricalNativeReaderFactory.CreateReader(text, Options());
        var failure = Assert.Throws<XmlException>(() => { while (reader.Read()) { } });
        Assert.False(failure.Message.StartsWith(DiagnosticPrefix, StringComparison.Ordinal));
        Assert.True(failure.LineNumber > 0);
        Assert.True(failure.LinePosition > 0);
    }

    private static NormalizedCollisionEnvelope? Read(string xml, string route)
    {
        var options = Options();
        var info = new XmlTypeInfo<NormalizedCollisionEnvelope>("r", static () => new(), []);
        var context = new NormalizedCollisionContext(options);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        return route switch
        {
            "string" => Serializer.Deserialize<NormalizedCollisionEnvelope>(xml, options),
            "chars" => Serializer.Deserialize<NormalizedCollisionEnvelope>(xml.AsSpan(), options),
            "bytes" => Serializer.Deserialize<NormalizedCollisionEnvelope>(Encoding.UTF8.GetBytes(xml).AsSpan(), options),
            "stream" => Serializer.Deserialize<NormalizedCollisionEnvelope>(stream, options),
            "metadata-string" => Serializer.Deserialize(xml, options, info),
            "metadata-chars" => Serializer.Deserialize(xml.AsSpan(), options, info),
            "metadata-bytes" => Serializer.Deserialize(Encoding.UTF8.GetBytes(xml).AsSpan(), options, info),
            "metadata-stream" => Serializer.Deserialize(stream, options, info),
            "context-string" => Serializer.Deserialize<NormalizedCollisionEnvelope>(xml, context),
            "context-chars" => Serializer.Deserialize<NormalizedCollisionEnvelope>(xml.AsSpan(), context),
            "context-bytes" => Serializer.Deserialize<NormalizedCollisionEnvelope>(Encoding.UTF8.GetBytes(xml).AsSpan(), context),
            "context-stream" => Serializer.Deserialize<NormalizedCollisionEnvelope>(stream, context),
            _ => throw new ArgumentOutOfRangeException(nameof(route))
        };
    }

    private sealed class CountingStream(string value) : MemoryStream(Encoding.UTF8.GetBytes(value), writable: false)
    {
        public int Reads { get; private set; }
        public override int Read(byte[] buffer, int offset, int count)
        {
            Reads++;
            return base.Read(buffer, offset, Math.Min(count, 1));
        }
        public override int Read(Span<byte> buffer)
        {
            Reads++;
            return base.Read(buffer[..Math.Min(buffer.Length, 1)]);
        }
    }

    private sealed class CountingTextReader(string value) : StringReader(value)
    {
        public int Reads { get; private set; }
        public override int Read(char[] buffer, int index, int count)
        {
            Reads++;
            return base.Read(buffer, index, Math.Min(count, 1));
        }
        public override int Read(Span<char> buffer)
        {
            Reads++;
            return base.Read(buffer[..Math.Min(buffer.Length, 1)]);
        }
    }
}

[XmlRoot("r")]
public sealed class NormalizedCollisionEnvelope { }
[XmlSerializable(typeof(NormalizedCollisionEnvelope))]
public partial class NormalizedCollisionContext : XmlSerializerContext { }
