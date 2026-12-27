using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using XmlTools.Shared.HistoricalNativeReader;
using CoreXml.Internal.Reader;
using static CoreXml.Tests.OwnedReaderFailureAssertions;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

// Independent literals for the bounded duplicate guard, not namespace projection or corpus substitutes.
public sealed class NormalizedNamespaceCollisionTests
{
    private const string DiagnosticPrefix = "Duplicate expanded XML attribute name.";
    private const string Dtd = "<!DOCTYPE r [<!ATTLIST r xmlns:a NMTOKENS #IMPLIED xmlns NMTOKENS #IMPLIED><!ATTLIST scope xmlns:a NMTOKENS #IMPLIED>]>";
    private static XmlSerializerOptions Options() => new()
    {
        AllowDtd = true, MaxCharactersInDocument = 4096, MaxCharactersFromEntities = 128, MaxDepth = 16
    };
    [TestCase("<r xmlns:a=' urn:u ' xmlns:b='urn:u' a:x='1' b:x='2'/>")]
    [TestCase("<r a:x='1' b:x='2' xmlns:b='urn:u' xmlns:a=' urn:u '/>")]
    [TestCase("<r xmlns:a=' urn:u ' xmlns:b='urn:u'><bad a:x='1' b:x='2'/></r>")]
    [TestCase("<r xmlns:a=' urn:u ' xmlns:b='urn:u'><scope xmlns:a='urn:v'/><bad a:x='1' b:x='2'/></r>")]
    [TestCase("<r xmlns:a=' urn:u ' xmlns:b='urn:u'><scope xmlns:a='urn:v'></scope><bad a:x='1' b:x='2'/></r>")]
    public void Normalized_duplicates_are_rejected_before_the_start_node_is_returned(string body)
    {
        foreach (bool bytes in new[] { false, true })
        {
            using var text = new CountingTextReader(Dtd + body);
            using var stream = new CountingStream(Dtd + body);
            using var reader = bytes ? HistoricalNativeReaderFactory.CreateReader(stream, Options()) : HistoricalNativeReaderFactory.CreateReader(text, Options());
            var failure = ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() =>
            {
                while (reader.Read())
                    if (reader.NodeType == CoreXmlNodeType.Element)
                        (new[] { body.Contains("<bad") ? "bad" : "r" }).Contains(reader.LocalName, StringComparer.Ordinal).ShouldBeFalse();
            });
            AssertGuardFailure(failure);
            reader.ReadState.ShouldBe(CoreXmlReadState.Error);
            int reads = text.Reads;
            int streamReads = stream.Reads;
            reader.Read().ShouldBeFalse(); reader.Read().ShouldBeFalse();
            text.Reads.ShouldBe(reads); stream.Reads.ShouldBe(streamReads);
        }
    }
    // Typed declaration alone is valid. No assertion requires changing native namespace projection.
    [TestCase("<r xmlns:a=' urn:u ' a:x='1'/>")]
    // CDATA bindings must not be blanket-trimmed.
    [TestCase("<r xmlns:b=' urn:u ' xmlns:c='urn:u' b:x='1' c:x='2'/>")]
    // An empty element and a closed sibling must release their effective bindings.
    [TestCase("<r xmlns:a='urn:v' xmlns:b='urn:u'><scope xmlns:a=' urn:u '/><next a:x='1' b:x='2'/></r>")]
    [TestCase("<r xmlns:a='urn:v' xmlns:b='urn:u'><scope xmlns:a=' urn:u '></scope><next a:x='1' b:x='2'/></r>")]
    // Local rebinding overrides inherited normalization state.
    [TestCase("<r xmlns:a=' urn:u ' xmlns:b='urn:u'><next xmlns:a='urn:v' a:x='1' b:x='2'/></r>")]
    [TestCase("<r xmlns:a=' urn:u ' xmlns:b='urn:u'><next xmlns:a=' urn:u ' a:x='1' b:x='2'/></r>")]
    // Default namespaces never qualify unprefixed attributes; order is irrelevant.
    [TestCase("<r xmlns=' urn:u ' xmlns:a=' urn:u ' x='1' a:x='2'/>")]
    [TestCase("<r a:x='2' x='1' xmlns:a=' urn:u ' xmlns=' urn:u '/>")]
    // Names differing in local part are not duplicates.
    [TestCase("<r xmlns:a=' urn:u ' xmlns:b='urn:u' a:x='1' b:y='2'/>")]
    public void Nonduplicates_and_scope_changes_remain_accepted(string body)
    {
        foreach (bool bytes in new[] { false, true })
        {
            using var text = new StringReader(Dtd + body);
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(Dtd + body));
            using var reader = bytes ? HistoricalNativeReaderFactory.CreateReader(stream, Options()) : HistoricalNativeReaderFactory.CreateReader(text, Options());
            while (reader.Read()) { }
            reader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
        }
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Skip_and_subtree_cannot_bypass_the_guard(bool subtree)
    {
        const string body = "<r xmlns:a=' urn:u ' xmlns:b='urn:u'><bad a:x='1' b:x='2'/></r>";
        foreach (bool bytes in new[] { false, true })
        {
            using var text = new CountingTextReader(Dtd + body);
            using var stream = new CountingStream(Dtd + body);
            using var reader = bytes ? HistoricalNativeReaderFactory.CreateReader(stream, Options()) : HistoricalNativeReaderFactory.CreateReader(text, Options());
            reader.MoveToContent();
            var failure = ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() =>
            {
                if (subtree)
                {
                    using var nested = reader.ReadSubtree();
                    while (nested.Read()) { }
                }
                else reader.Skip();
            });
            AssertGuardFailure(failure);
            reader.ReadState.ShouldBe(CoreXmlReadState.Error);
            int reads = text.Reads, streamReads = stream.Reads;
            reader.Read().ShouldBeFalse();
            reader.Skip();
            reader.Read().ShouldBeFalse();
            reader.ReadState.ShouldBe(CoreXmlReadState.Error);
            text.Reads.ShouldBe(reads);
            stream.Reads.ShouldBe(streamReads);
        }
    }

    [Test]
    public void Dtd_enabled_serializer_routes_reject_even_in_unknown_skipped_content()
    {
        foreach (string route in new[] { "string", "chars", "bytes", "stream", "metadata-string", "metadata-chars", "metadata-bytes", "metadata-stream", "context-string", "context-chars", "context-bytes", "context-stream" })
        {
            Read(Dtd + "<r xmlns:a=' urn:u '><unknown a:x='1'/></r>", route).ShouldNotBeNull();
            AssertOwnedDuplicate(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Read(Dtd + "<r xmlns:a=' urn:u ' xmlns:b='urn:u'><unknown a:x='1' b:x='2'/></r>", route)));
            AssertOwnedDuplicate(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Read(Dtd + "<r xmlns:a=' urn:u ' xmlns:b='urn:u' a:x='1' b:x='2'/>", route)));
        }
        // Async APIs intentionally prohibit DTDs and are not enabled by these tests.
    }
    [TestCase(1,true,false)]
    [TestCase(16,true,true)]
    [TestCase(16,false,false)]
    public void Legitimate_siblings_have_a_cumulative_uri_work_boundary(int siblings, bool correction, bool exhausted)
    {
        string uri = "urn:" + new string('u', 508);
        string xml = Dtd + $"<r xmlns:a='{(correction ? " " + uri + " " : uri)}' xmlns:b='urn:b'>"
            + string.Concat(Enumerable.Repeat("<next a:x='1' b:x='2'/>", siblings)) + "</r>";
        (xml.Length < 4096).ShouldBeTrue();
        using var text = new CountingTextReader(xml);
        using var reader = HistoricalNativeReaderFactory.CreateReader(text, Options());
        if (!exhausted)
        {
            while (reader.Read()) { }
            reader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
            return;
        }
        var failure = ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => { while (reader.Read()) { } });
        failure.Message.ShouldStartWith("XML namespace comparison resource limit exceeded.",Shouldly.Case.Sensitive);
        XmlConformance.Selection.PolicyReason(failure).ShouldBe("resource-limit-policy");
        reader.ReadState.ShouldBe(CoreXmlReadState.Error);
        int reads = text.Reads;
        reader.Read().ShouldBeFalse();
        reader.Read().ShouldBeFalse();
        text.Reads.ShouldBe(reads);
    }

    private static void AssertOwnedDuplicate(XmlProcessingException failure)
    {
        AssertParserFailure(failure, ParserErrorCode.MalformedDocument, "Duplicate expanded attribute name.");
        (failure.LineNumber > 0).ShouldBeTrue();
        (failure.LinePosition > 0).ShouldBeTrue();
    }

    private static void AssertGuardFailure(XmlException failure)
    {
        failure.Message.ShouldStartWith(DiagnosticPrefix,Shouldly.Case.Sensitive);
        // Physical location is independent of the guard's diagnostic identity.
        (failure.LineNumber > 0).ShouldBeTrue();
        (failure.LinePosition > 0).ShouldBeTrue();
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Unrelated_malformed_xml_is_not_a_duplicate_diagnostic(bool bytes)
    {
        using var text = new StringReader(Dtd + "<r><broken></r>");
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(Dtd + "<r><broken></r>"));
        using var reader = bytes ? HistoricalNativeReaderFactory.CreateReader(stream, Options()) : HistoricalNativeReaderFactory.CreateReader(text, Options());
        var failure = ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => { while (reader.Read()) { } });
        failure.Message.StartsWith(DiagnosticPrefix, StringComparison.Ordinal).ShouldBeFalse();
        (failure.LineNumber > 0).ShouldBeTrue();
        (failure.LinePosition > 0).ShouldBeTrue();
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
