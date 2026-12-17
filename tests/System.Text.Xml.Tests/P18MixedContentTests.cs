using System.IO.Pipelines;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Nodes;
using System.Text.Xml.Serialization;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

[XmlRoot("br")]
public sealed class P18MixedBreak;

[XmlRoot("content")]
public sealed class P18MixedSpan
{
    [XmlAttribute("styleCode")]
    public string? StyleCode { get; set; }

    [XmlText]
    public string? Value { get; set; }
}

[XmlRoot("text")]
public sealed class P18CcdaNarrative
{
    [XmlAttribute("mediaType")]
    public string? MediaType { get; set; }

    [XmlAttribute("space", Namespace = "http://www.w3.org/XML/1998/namespace")]
    public string? XmlSpace { get; set; }

    [XmlText]
    [XmlElement("content", typeof(P18MixedSpan))]
    [XmlElement("br", typeof(P18MixedBreak))]
    [XmlAnyElement]
    public List<object>? Parts { get; set; }
}

[XmlRoot("rich")]
public sealed class P18NodeListNarrative
{
    [XmlAttribute("id")]
    public string? Id { get; set; }

    [XmlText]
    public List<XmlNode>? Nodes { get; set; }
}

[XmlRoot("arr-mixed")]
public sealed class P18ArrayMixedDoc
{
    [XmlText]
    [XmlElement("span", typeof(P18MixedSpan))]
    public object[]? Items { get; set; }
}

[XmlRoot("recursive-mixed")]
public sealed class P18RecursiveMixed
{
    [XmlText]
    [XmlElement("child", typeof(P18RecursiveMixed))]
    public List<object>? Parts { get; set; }
}

[XmlSerializable(typeof(P18CcdaNarrative))]
[XmlSerializable(typeof(P18NodeListNarrative))]
[XmlSerializable(typeof(P18ArrayMixedDoc))]
[XmlSerializable(typeof(P18RecursiveMixed))]
public sealed partial class P18MixedContext : XmlSerializerContext;

public sealed class P18MixedContentTests
{
    [Fact]
    public async Task TypedChoice_MixedContent_Preserves_Exact_Interleaved_Order_Whitespace_And_XmlSpace_Sync_And_Async()
    {
        const string xml =
            "<text mediaType=\"text/x-hl7-text+xml\" xml:space=\"preserve\">  Patient: <content styleCode=\"Bold\">Jane Doe</content>  <br />Line 2 <ext attr=\"1\">custom</ext>  end  </text>";

        // 1. Reflection sync round-trip (even with WriteIndented = true, mixed content must NOT gain indentation newlines!)
        var indentedOpts = new XmlSerializerOptions { WriteIndented = true };
        P18CcdaNarrative? refl = Serializer.Deserialize<P18CcdaNarrative>(xml);
        AssertNarrative(refl);

        string reflOut = Serializer.Serialize(refl!, indentedOpts);
        Assert.DoesNotContain('\n', reflOut);
        AssertNarrative(Serializer.Deserialize<P18CcdaNarrative>(reflOut));

        // 2. Source-generated sync + async Stream + async PipeReader round-trip
        P18CcdaNarrative? gen = Serializer.Deserialize<P18CcdaNarrative>(xml, P18MixedContext.Default);
        AssertNarrative(gen);

        using (var ms = new MemoryStream())
        {
            await Serializer.SerializeAsync(ms, gen!, P18MixedContext.Default);
            ms.Position = 0;
            P18CcdaNarrative? asyncStream = await Serializer.DeserializeAsync<P18CcdaNarrative>(ms, P18MixedContext.Default);
            AssertNarrative(asyncStream);
        }

        var pipe = new Pipe();
        await Serializer.SerializeAsync(pipe.Writer, gen!, P18MixedContext.Default);
        await pipe.Writer.CompleteAsync();
        P18CcdaNarrative? asyncPipe = await Serializer.DeserializeAsync<P18CcdaNarrative>(pipe.Reader, P18MixedContext.Default);
        await pipe.Reader.CompleteAsync();
        AssertNarrative(asyncPipe);

        static void AssertNarrative(P18CcdaNarrative? doc)
        {
            Assert.NotNull(doc);
            Assert.Equal("text/x-hl7-text+xml", doc!.MediaType);
            Assert.Equal("preserve", doc.XmlSpace);
            Assert.NotNull(doc.Parts);
            Assert.Equal(7, doc.Parts!.Count);
            Assert.Equal("  Patient: ", doc.Parts[0]);
            var span = Assert.IsType<P18MixedSpan>(doc.Parts[1]);
            Assert.Equal("Bold", span.StyleCode);
            Assert.Equal("Jane Doe", span.Value);
            Assert.Equal("  ", doc.Parts[2]);
            Assert.IsType<P18MixedBreak>(doc.Parts[3]);
            Assert.Equal("Line 2 ", doc.Parts[4]);
            var ext = Assert.IsType<XmlElementNode>(doc.Parts[5]);
            Assert.Equal("ext", ext.LocalName);
            Assert.Equal("1", ext.GetAttribute("attr"));
            Assert.Equal("custom", ext.GetInnerText());
            Assert.Equal("  end  ", doc.Parts[6]);
        }
    }

    [Fact]
    public async Task NodeList_MixedContent_Preserves_Text_CData_Comments_PI_And_Elements_In_Order()
    {
        const string xml =
            "<rich id=\"n1\">Hello <!--note--><![CDATA[<raw>]]><?pi data?><b k=\"v\">bold</b>   tail</rich>";

        P18NodeListNarrative? refl = Serializer.Deserialize<P18NodeListNarrative>(xml);
        AssertNodes(refl);

        string serialized = Serializer.Serialize(refl!, new XmlSerializerOptions { WriteIndented = true });
        Assert.Equal(xml, serialized);

        // Source-generated async round-trip
        using var ms = new MemoryStream();
        await Serializer.SerializeAsync(ms, refl!, P18MixedContext.Default);
        ms.Position = 0;
        P18NodeListNarrative? genAsync = await Serializer.DeserializeAsync<P18NodeListNarrative>(ms, P18MixedContext.Default);
        AssertNodes(genAsync);

        static void AssertNodes(P18NodeListNarrative? doc)
        {
            Assert.NotNull(doc);
            Assert.Equal("n1", doc!.Id);
            Assert.NotNull(doc.Nodes);
            Assert.Equal(6, doc.Nodes!.Count);
            Assert.Equal("Hello ", Assert.IsType<XmlTextNode>(doc.Nodes[0]).Value);
            Assert.Equal("note", Assert.IsType<XmlCommentNode>(doc.Nodes[1]).Value);
            Assert.Equal("<raw>", Assert.IsType<XmlCDataNode>(doc.Nodes[2]).Value);
            var pi = Assert.IsType<XmlProcessingInstructionNode>(doc.Nodes[3]);
            Assert.Equal(("pi", "data"), (pi.Target, pi.Data));
            var b = Assert.IsType<XmlElementNode>(doc.Nodes[4]);
            Assert.Equal("b", b.LocalName);
            Assert.Equal("v", b.GetAttribute("k"));
            Assert.Equal("bold", b.GetInnerText());
            Assert.Equal("   tail", Assert.IsType<XmlTextNode>(doc.Nodes[5]).Value);
        }
    }

    [Fact]
    public void Array_MixedContent_Empty_Element_And_Unmapped_Handling()
    {
        // Empty self-closing element -> empty array
        P18ArrayMixedDoc? empty = Serializer.Deserialize<P18ArrayMixedDoc>("<arr-mixed />", P18MixedContext.Default);
        Assert.NotNull(empty);
        Assert.NotNull(empty!.Items);
        Assert.Empty(empty.Items!);

        // Unknown child skipped by default, rejected under Disallow
        const string withUnknown = "<arr-mixed>a<unknown>x</unknown><span>b</span>c</arr-mixed>";
        P18ArrayMixedDoc? skipped = Serializer.Deserialize<P18ArrayMixedDoc>(withUnknown);
        Assert.Equal(3, skipped!.Items!.Length);
        Assert.Equal("a", skipped.Items[0]);
        Assert.Equal("b", Assert.IsType<P18MixedSpan>(skipped.Items[1]).Value);
        Assert.Equal("c", skipped.Items[2]);

        var disallow = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<P18ArrayMixedDoc>(withUnknown, disallow));
    }

    [Fact]
    public void Recursive_MixedContent_Enforces_Cycle_Detection_And_Reference_Preservation()
    {
        var root = new P18RecursiveMixed { Parts = [] };
        root.Parts.Add("outer");
        root.Parts.Add(root);

        Assert.Throws<XmlProcessingException>(() => Serializer.Serialize(root));

        var refOpts = new XmlSerializerOptions { ReferenceHandler = XmlReferenceHandler.Preserve };
        string refXml = Serializer.Serialize(root, refOpts);
        P18RecursiveMixed? back = Serializer.Deserialize<P18RecursiveMixed>(refXml, refOpts);
        Assert.NotNull(back);
        Assert.Equal("outer", back!.Parts![0]);
        Assert.Same(back, back.Parts[1]);
    }

    public sealed class InvalidStringBranchMixed
    {
        [XmlText]
        [XmlElement("em", typeof(string))]
        public List<object>? Parts { get; set; }
    }

    public sealed class InvalidSeparateElementMixed
    {
        [XmlText]
        [XmlElement("b", typeof(P18MixedSpan))]
        public List<object>? Parts { get; set; }

        public string? ExtraElement { get; set; }
    }

    [Fact]
    public void Invalid_MixedContent_Contracts_Are_Rejected()
    {
        Assert.Throws<InvalidOperationException>(() => Serializer.Serialize(new InvalidStringBranchMixed()));
        Assert.Throws<InvalidOperationException>(() => Serializer.Serialize(new InvalidSeparateElementMixed()));
    }
}
