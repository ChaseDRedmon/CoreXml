using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal.Writer;
using System.Text.Xml.Nodes;
using System.Text.Xml.Serialization;
using System.Xml.Linq;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class OrderedSubtreeTests
{
    internal const string Cda = "urn:hl7-org:v3";
    internal const string Fhir = "http://hl7.org/fhir";
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private const string Xhtml = "http://www.w3.org/1999/xhtml";
    private const string Xmlns = "http://www.w3.org/2000/xmlns/";
    private const string Paragraph = """<paragraph xmlns="urn:hl7-org:v3">Take <content ID="dose">two</content> tablets.</paragraph>""";
    private const string Narrative = """<text xmlns="http://hl7.org/fhir"><status value="generated"/><div xmlns="http://www.w3.org/1999/xhtml"><p>Take <b>two</b> tablets.</p></div></text>""";

    // Synthetic CDA-shaped document. The outer fields stay typed while only
    // the section's narrative is captured. Prefix p is used solely in values.
    private const string Clinical = """
        <ClinicalDocument xmlns="urn:hl7-org:v3" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"
          xmlns:c="urn:hl7-org:v3" xmlns:p="urn:codes" xmlns:v="urn:vendor">
          <title>Directions</title>
          <component><structuredBody><component><section>
            <c:text xml:space="preserve" xsi:type="p:Section">
              <paragraph>Take <content ID="dose">two</content> tablets.</paragraph>
              <paragraph> a <v:note ref="#dose" v:id="18" xsi:type="p:Code">x &amp; y</v:note> b <content>c</content> d </paragraph>
              <paragraph><content/> <content/>  <content/></paragraph>
              <paragraph xmlns:p="urn:inner" xsi:type="p:Code">a<![CDATA[<b>]]><!--ignore--><?skip data?>&#xD;é💊</paragraph>
              <v:raw xmlns=""><unknown a="x&#9;y" xml:space="default">  plain  </unknown></v:raw>
              <paragraph xsi:type="p:Tail">end</paragraph>
            </c:text>
            <entry>1</entry>
          </section></component></structuredBody></component>
        </ClinicalDocument>
        """;

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Ordered_examples_and_siblings_round_trip(bool generated, bool segmented)
    {
        var options = new XmlSerializerOptions { WriteIndented = true };
        var context = generated ? new OrderedContext(options) : null;
        if (context is not null)
            Assert.IsType<XmlElementNodeConverter>(context.GetTypeInfo(typeof(XmlElementNode))!.Converter);

        string input = $"""<section xmlns="{Cda}">{Paragraph}<entry>1</entry></section>""";
        var section = await ReadAsync<OrderedSection>(input, options, context, segmented);
        Assert.Equal(1, section.Entry);
        section.Entry = 2;
        XElement copy = await WriteAsync(section, options, context, segmented);
        Assert.Equal("2", copy.Element(XName.Get("entry", Cda))!.Value);
        Compare(Parse(Paragraph), copy.Element(XName.Get("paragraph", Cda))!);

        input = $"""<Patient xmlns="{Fhir}"><id value="test"/>{Narrative}<active value="true"/></Patient>""";
        var patient = await ReadAsync<OrderedPatient>(input, options, context, segmented);
        Assert.Equal("test", patient.Id!.Value);
        Assert.True(patient.Active!.Value);
        patient.Active.Value = false;
        copy = await WriteAsync(patient, options, context, segmented);
        Assert.Equal("false", copy.Element(XName.Get("active", Fhir))!.Attribute("value")!.Value);
        XElement text = copy.Element(XName.Get("text", Fhir))!;
        Compare(Parse(Narrative), text);
        Assert.Equal("two", text.Descendants(XName.Get("b", Xhtml)).Single().Value);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Detached_document_keeps_scoped_qnames_and_order(bool generated, bool segmented)
    {
        var options = new XmlSerializerOptions { WriteIndented = true, UseXsiTypeDiscriminator = true };
        var context = generated ? new OrderedContext(options) : null;
        var document = await ReadAsync<OrderedDocument>(Clinical, options, context, segmented);
        Assert.Equal("Directions", document.Title);
        OrderedCdaSection section = document.Component!.Body!.Component!.Section!;
        Assert.Equal(1, section.Entry);
        section.Entry = 9;
        XmlElementNode captured = section.Text!;
        Assert.Equal(("c", "text", Cda), (captured.Prefix, captured.LocalName, captured.NamespaceUri));
        XElement expected = Parse(Clinical).Descendants(XName.Get("text", Cda)).Single();
        XElement copy = await WriteAsync(document, options, context, segmented);
        Assert.Equal("9", copy.Descendants(XName.Get("entry", Cda)).Single().Value);
        XElement text = copy.Descendants(XName.Get("text", Cda)).Single();
        Compare(expected, text);
        XElement note = text.Descendants(XName.Get("note", "urn:vendor")).Single();
        Assert.Equal("#dose", note.Attribute("ref")!.Value);
        Assert.Equal("18", note.Attribute(XName.Get("id", "urn:vendor"))!.Value);
        Assert.Equal("  plain  ", text.Descendants("unknown").Single().Value);

        var sink = new ArrayBufferWriter<byte>();
        using (var writer = CoreUtf8XmlWriter.Create(sink, options))
        {
            writer.WriteStartElement("outer", "urn:elsewhere");
            writer.WriteAttributeString("xmlns", "p", Xmlns, "urn:other");
            writer.WriteAttributeString("xmlns", "c", Xmlns, "urn:collision");
            captured.WriteTo(writer);
            writer.WriteStartElement("p", "sibling", "urn:other");
            writer.WriteEndElement();
            writer.WriteEndElement();
        }
        XElement wrapped = Parse(Encoding.UTF8.GetString(sink.WrittenSpan));
        Compare(expected, wrapped.Elements().First());
        Assert.Equal(XName.Get("sibling", "urn:other"), wrapped.Elements().Last().Name);
        Assert.Equal("urn:other", wrapped.Elements().Last().GetNamespaceOfPrefix("p")!.NamespaceName);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Reader_and_writer_quotas_apply_inside_capture(bool generated)
    {
        const string input = "<R><n><b>content</b></n><next>7</next></R>";
        var valid = new XmlSerializerOptions { MaxDepth = 3, MaxCharactersInDocument = input.Length };
        var context = generated ? new OrderedContext(valid) : null;
        OrderedBox data = await ReadAsync<OrderedBox>(input, valid, context, true);
        Assert.Equal(7, data.Next);
        Compare(Parse(input).Element("n")!, (await WriteAsync(data, valid, context, true)).Element("n")!);
        foreach (bool split in new[] { false, true })
        {
            var depth = new XmlSerializerOptions { MaxDepth = 2 };
            var depthContext = generated ? new OrderedContext(depth) : null;
            await Assert.ThrowsAsync<XmlProcessingException>(() => ReadAsync<OrderedBox>(input, depth, depthContext, split));
            await Assert.ThrowsAsync<XmlProcessingException>(() => WriteAsync(data, depth, depthContext, split));
            var chars = new XmlSerializerOptions { MaxCharactersInDocument = input.Length - 1 };
            await Assert.ThrowsAsync<XmlProcessingException>(() =>
                ReadAsync<OrderedBox>(input, chars, generated ? new OrderedContext(chars) : null, split));
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Captures_share_one_namespace_budget_per_document(bool generated, bool segmented)
    {
        string uri = "urn:" + new string('x', 80);
        string input = $"""<rows xmlns:p="{uri}"><n/><n/><n/></rows>""";
        var low = new XmlSerializerOptions { MaxCharactersInDocument = input.Length };
        var lowContext = generated ? new OrderedContext(low) : null;
        await Assert.ThrowsAsync<XmlProcessingException>(() =>
            ReadAsync<OrderedRows>(input, low, lowContext, segmented));

        var exact = new XmlSerializerOptions { MaxCharactersInDocument = 3 * (2 + uri.Length) };
        var context = generated ? new OrderedContext(exact) : null;
        for (int i = 0; i < 2; i++)
        {
            var rows = await ReadAsync<OrderedRows>(input, exact, context, segmented);
            Assert.Equal(3, rows.Nodes!.Count);
            var copy = await WriteAsync(rows, exact, context, segmented);
            Assert.Equal(3, copy.Elements("n").Count());
            Assert.All(copy.Elements("n"), item => Assert.Equal(uri, item.GetNamespaceOfPrefix("p")!.NamespaceName));
        }

        // Shadowed ancestors and later siblings do not spend the same binding twice.
        string shadowed = $"""<rows xmlns:p="{uri}"><n xmlns:p="urn:inner"/><n/></rows>""";
        var shadowLimit = new XmlSerializerOptions { MaxCharactersInDocument = shadowed.Length };
        context = generated ? new OrderedContext(shadowLimit) : null;
        var pair = await ReadAsync<OrderedRows>(shadowed, shadowLimit, context, segmented);
        XElement result = await WriteAsync(pair, shadowLimit, context, segmented);
        Assert.Equal(new[] { "urn:inner", uri }, result.Elements("n").Select(e => e.GetNamespaceOfPrefix("p")!.NamespaceName).ToArray());
    }

    [Theory]
    [InlineData("<R><n><bad:x/></n></R>")]
    [InlineData("<R><n xmlns:a='urn:test' xmlns:b='urn:test'><x a:v='1' b:v='2'/></n></R>")]
    [InlineData("<R><n><bad></n></R>")]
    [InlineData("<!DOCTYPE R [<!ENTITY e 'content'>]><R><n>&e;</n></R>")]
    public async Task Invalid_input_does_not_escape_reader_policy(string input)
    {
        foreach (bool split in new[] { false, true })
            await Assert.ThrowsAsync<XmlProcessingException>(() => ReadAsync<OrderedBox>(input, new(), null, split));
    }

    [Fact]
    public async Task Empty_element_and_expanded_names_survive_async_replay()
    {
        const string input = """<R xmlns:p="urn:test"><n/><next>6</next></R>""";
        var options = new XmlSerializerOptions();
        var box = await ReadAsync<OrderedBox>(input, options, null, true);
        Assert.Equal(6, box.Next);
        XElement n = (await WriteAsync(box, options, null, true)).Element("n")!;
        Assert.Empty(n.Nodes());
        Assert.Equal("urn:test", n.GetNamespaceOfPrefix("p")!.NamespaceName);
        var wrong = new OrderedPatient { Text = box.Node };
        await Assert.ThrowsAsync<XmlProcessingException>(() => WriteAsync(wrong, options, null, true));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(15)]
    [InlineData(63)]
    [InlineData(256)]
    public async Task Event_blocks_keep_order_across_boundaries_and_repeat_writes(int paragraphs)
    {
        var options = new XmlSerializerOptions { WriteIndented = true, DefaultBufferSize = 128 };
        var context = new OrderedContext(options);
        string contents = string.Concat(Enumerable.Range(0, paragraphs)
            .Select(i => $"<v:p v:ref=\"{i}\">a <b>{i}</b> c</v:p>"));
        string input = $"""<R xmlns:v="urn:part"><n>{contents}</n><next>71</next></R>""";
        XElement expected = Parse(input).Element("n")!;
        foreach (bool segmented in new[] { false, true })
        {
            var box = await ReadAsync<OrderedBox>(input, options, context, segmented);
            Assert.Equal(71, box.Next);
            foreach (bool streaming in new[] { true, false })
                Compare(expected, (await WriteAsync(box, options, context, streaming)).Element("n")!);
        }
    }

    [Fact]
    public async Task Streaming_output_chunks_large_surrogate_pairs()
    {
        string input = "<R><n>" + new string('x', 8191) + "💊" + new string('y', 80000) + "</n><next>7</next></R>";
        var options = new XmlSerializerOptions { DefaultBufferSize = 256, WriteIndented = true };
        var box = await ReadAsync<OrderedBox>(input, options, null, false);
        XElement output = await WriteAsync(box, options, null, true);
        Compare(Parse(input).Element("n")!, output.Element("n")!);
    }

    // LINQ to XML uses the platform reader and keeps whitespace. Compare full
    // start/attribute/text/end sequences, coalescing adjacent text and CDATA.
    private static XElement Parse(string xml) => XElement.Parse(xml, LoadOptions.PreserveWhitespace);

    private static void Compare(XElement expected, XElement actual) =>
        Assert.Equal(Events(expected).ToArray(), Events(actual).ToArray());

    private static IEnumerable<(string Kind, XName? Name, string Value)> Events(XElement element)
    {
        yield return ("start", element.Name, "");
        foreach (XAttribute attr in element.Attributes().Where(a => !a.IsNamespaceDeclaration)
                     .OrderBy(a => a.Name.ToString(), StringComparer.Ordinal))
        {
            yield return ("attribute", attr.Name, attr.Value);
            if (attr.Name == XName.Get("type", Xsi))
                yield return ("type", null, element.GetNamespaceOfPrefix(attr.Value.Split(':')[0])!.NamespaceName);
        }
        var text = new StringBuilder();
        foreach (XNode node in element.Nodes())
        {
            if (node is XText value) text.Append(value.Value);
            else if (node is XElement child)
            {
                if (text.Length != 0) yield return ("text", null, text.ToString());
                text.Clear();
                foreach (var item in Events(child)) yield return item;
            }
        }
        if (text.Length != 0) yield return ("text", null, text.ToString());
        yield return ("end", element.Name, "");
    }

    private static async Task<T> ReadAsync<T>(string input, XmlSerializerOptions options,
        OrderedContext? context, bool segmented) where T : class
    {
        byte[] bytes = Encoding.UTF8.GetBytes(input);
        try
        {
            if (!segmented)
                return (context is null ? XmlSerializer.Deserialize<T>(bytes, options) : XmlSerializer.Deserialize<T>(bytes, context))!;

            var first = new Segment(bytes.AsMemory(0, 1));
            var last = first;
            for (int i = 1; i < bytes.Length; i++) last = last.Append(bytes.AsMemory(i, 1));
            var pipe = PipeReader.Create(new ReadOnlySequence<byte>(first, 0, last, 1));
            try
            {
                return (context is null
                    ? await XmlSerializer.DeserializeAsync<T>(pipe, options)
                    : await XmlSerializer.DeserializeAsync<T>(pipe, context))!;
            }
            finally { await pipe.CompleteAsync(); }
        }
        finally { Array.Fill(bytes, (byte)'!'); }
    }

    private static async Task<XElement> WriteAsync<T>(T value, XmlSerializerOptions options,
        OrderedContext? context, bool streaming)
    {
        byte[] output;
        if (!streaming)
        {
            output = context is null ? XmlSerializer.SerializeToUtf8Bytes(value, options)
                : XmlSerializer.SerializeToUtf8Bytes(value, context);
        }
        else
        {
            using var stream = new MemoryStream();
            var writer = PipeWriter.Create(stream, new StreamPipeWriterOptions(leaveOpen: true));
            try
            {
                if (context is null) await XmlSerializer.SerializeAsync(writer, value, options);
                else await XmlSerializer.SerializeAsync(writer, value, context);
            }
            finally { await writer.CompleteAsync(); }
            output = stream.ToArray();
        }
        return Parse(Encoding.UTF8.GetString(output));
    }

    private sealed class Segment : ReadOnlySequenceSegment<byte>
    {
        internal Segment(ReadOnlyMemory<byte> memory) => Memory = memory;

        internal Segment Append(ReadOnlyMemory<byte> memory)
        {
            var next = new Segment(memory) { RunningIndex = RunningIndex + Memory.Length };
            Next = next;
            return next;
        }
    }
}

[XmlRoot("section", Namespace = OrderedSubtreeTests.Cda)]
public sealed class OrderedSection
{
    [XmlElement("paragraph", Namespace = OrderedSubtreeTests.Cda)] public XmlElementNode? Paragraph { get; set; }
    [XmlElement("entry", Namespace = OrderedSubtreeTests.Cda)] public int Entry { get; set; }
}

[XmlRoot("Patient", Namespace = OrderedSubtreeTests.Fhir)]
public sealed class OrderedPatient
{
    [XmlElement("id", Namespace = OrderedSubtreeTests.Fhir)] public OrderedId? Id { get; set; }
    [XmlElement("text", Namespace = OrderedSubtreeTests.Fhir)] public XmlElementNode? Text { get; set; }
    [XmlElement("active", Namespace = OrderedSubtreeTests.Fhir)] public OrderedBoolean? Active { get; set; }
}

public sealed class OrderedId
{
    [XmlAttribute("value")] public string? Value { get; set; }
}

public sealed class OrderedBoolean
{
    [XmlAttribute("value")] public bool Value { get; set; }
}

[XmlRoot("ClinicalDocument", Namespace = OrderedSubtreeTests.Cda)]
public sealed class OrderedDocument
{
    [XmlElement("title", Namespace = OrderedSubtreeTests.Cda)] public string? Title { get; set; }
    [XmlElement("component", Namespace = OrderedSubtreeTests.Cda)] public OrderedComponent? Component { get; set; }
}

public sealed class OrderedComponent
{
    [XmlElement("structuredBody", Namespace = OrderedSubtreeTests.Cda)] public OrderedBody? Body { get; set; }
}

public sealed class OrderedBody
{
    [XmlElement("component", Namespace = OrderedSubtreeTests.Cda)] public OrderedBodyComponent? Component { get; set; }
}

public sealed class OrderedBodyComponent
{
    [XmlElement("section", Namespace = OrderedSubtreeTests.Cda)] public OrderedCdaSection? Section { get; set; }
}

public sealed class OrderedCdaSection
{
    [XmlElement("text", Namespace = OrderedSubtreeTests.Cda)] public XmlElementNode? Text { get; set; }
    [XmlElement("entry", Namespace = OrderedSubtreeTests.Cda)] public int Entry { get; set; }
}

[XmlRoot("R")]
public sealed class OrderedBox
{
    [XmlElement("n")] public XmlElementNode? Node { get; set; }
    [XmlElement("next")] public int Next { get; set; }
}

[XmlRoot("rows")]
public sealed class OrderedRows
{
    [XmlElement("n", IsUnwrapped = true)] public List<XmlElementNode>? Nodes { get; set; }
}

[XmlSerializable(typeof(OrderedRows))]
[XmlSerializable(typeof(OrderedSection))]
[XmlSerializable(typeof(OrderedPatient))]
[XmlSerializable(typeof(OrderedDocument))]
[XmlSerializable(typeof(OrderedBox))]
public partial class OrderedContext : XmlSerializerContext;
