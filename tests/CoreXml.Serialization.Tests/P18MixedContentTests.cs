using System.IO.Pipelines;
using System.Text;
using CoreXml;
using CoreXml.Nodes;
using CoreXml.Serialization;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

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
    [Test]
    public async Task TypedChoice_MixedContent_Preserves_Exact_Interleaved_Order_Whitespace_And_XmlSpace_Sync_And_Async()
    {
        const string xml =
            "<text mediaType=\"text/x-hl7-text+xml\" xml:space=\"preserve\">  Patient: <content styleCode=\"Bold\">Jane Doe</content>  <br />Line 2 <ext attr=\"1\">custom</ext>  end  </text>";

        // 1. Reflection sync round-trip (even with WriteIndented = true, mixed content must NOT gain indentation newlines!)
        var indentedOpts = new XmlSerializerOptions { WriteIndented = true };
        P18CcdaNarrative? refl = Serializer.Deserialize<P18CcdaNarrative>(xml);
        AssertNarrative(refl);

        string reflOut = Serializer.Serialize(refl!, indentedOpts);
        reflOut.ShouldNotContain('\n');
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
            doc.ShouldNotBeNull();
            doc!.MediaType.ShouldBe("text/x-hl7-text+xml");
            doc.XmlSpace.ShouldBe("preserve");
            doc.Parts.ShouldNotBeNull();
            doc.Parts!.Count.ShouldBe(7);
            doc.Parts[0].ShouldBe("  Patient: ");
            var span = doc.Parts[1].ShouldBeOfType<P18MixedSpan>();
            span.StyleCode.ShouldBe("Bold");
            span.Value.ShouldBe("Jane Doe");
            doc.Parts[2].ShouldBe("  ");
            doc.Parts[3].ShouldBeOfType<P18MixedBreak>();
            doc.Parts[4].ShouldBe("Line 2 ");
            var ext = doc.Parts[5].ShouldBeOfType<XmlElementNode>();
            ext.LocalName.ShouldBe("ext");
            ext.GetAttribute("attr").ShouldBe("1");
            ext.GetInnerText().ShouldBe("custom");
            doc.Parts[6].ShouldBe("  end  ");
        }
    }

    [Test]
    public async Task NodeList_MixedContent_Preserves_Text_CData_Comments_PI_And_Elements_In_Order()
    {
        const string xml =
            "<rich id=\"n1\">Hello <!--note--><![CDATA[<raw>]]><?pi data?><b k=\"v\">bold</b>   tail</rich>";

        P18NodeListNarrative? refl = Serializer.Deserialize<P18NodeListNarrative>(xml);
        AssertNodes(refl);

        string serialized = Serializer.Serialize(refl!, new XmlSerializerOptions { WriteIndented = true });
        serialized.ShouldBe(xml);

        // Source-generated async round-trip
        using var ms = new MemoryStream();
        await Serializer.SerializeAsync(ms, refl!, P18MixedContext.Default);
        ms.Position = 0;
        P18NodeListNarrative? genAsync = await Serializer.DeserializeAsync<P18NodeListNarrative>(ms, P18MixedContext.Default);
        AssertNodes(genAsync);

        static void AssertNodes(P18NodeListNarrative? doc)
        {
            doc.ShouldNotBeNull();
            doc!.Id.ShouldBe("n1");
            doc.Nodes.ShouldNotBeNull();
            doc.Nodes!.Count.ShouldBe(6);
            doc.Nodes[0].ShouldBeOfType<XmlTextNode>().Value.ShouldBe("Hello ");
            doc.Nodes[1].ShouldBeOfType<XmlCommentNode>().Value.ShouldBe("note");
            doc.Nodes[2].ShouldBeOfType<XmlCDataNode>().Value.ShouldBe("<raw>");
            var pi = doc.Nodes[3].ShouldBeOfType<XmlProcessingInstructionNode>();
            ((pi.Target, pi.Data)).ShouldBe(("pi", "data"));
            var b = doc.Nodes[4].ShouldBeOfType<XmlElementNode>();
            b.LocalName.ShouldBe("b");
            b.GetAttribute("k").ShouldBe("v");
            b.GetInnerText().ShouldBe("bold");
            doc.Nodes[5].ShouldBeOfType<XmlTextNode>().Value.ShouldBe("   tail");
        }
    }

    [Test]
    public void Array_MixedContent_Empty_Element_And_Unmapped_Handling()
    {
        // Empty self-closing element -> empty array
        P18ArrayMixedDoc? empty = Serializer.Deserialize<P18ArrayMixedDoc>("<arr-mixed />", P18MixedContext.Default);
        empty.ShouldNotBeNull();
        empty!.Items.ShouldNotBeNull();
        (empty.Items!).ShouldBeEmpty();

        // Unknown child skipped by default, rejected under Disallow
        const string withUnknown = "<arr-mixed>a<unknown>x</unknown><span>b</span>c</arr-mixed>";
        P18ArrayMixedDoc? skipped = Serializer.Deserialize<P18ArrayMixedDoc>(withUnknown);
        skipped!.Items!.Length.ShouldBe(3);
        skipped.Items[0].ShouldBe("a");
        skipped.Items[1].ShouldBeOfType<P18MixedSpan>().Value.ShouldBe("b");
        skipped.Items[2].ShouldBe("c");

        var disallow = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<P18ArrayMixedDoc>(withUnknown, disallow));
    }

    [Test]
    public void Recursive_MixedContent_Enforces_Cycle_Detection_And_Reference_Preservation()
    {
        var root = new P18RecursiveMixed { Parts = [] };
        root.Parts.Add("outer");
        root.Parts.Add(root);

        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Serialize(root));

        var refOpts = new XmlSerializerOptions { ReferenceHandler = XmlReferenceHandler.Preserve };
        string refXml = Serializer.Serialize(root, refOpts);
        P18RecursiveMixed? back = Serializer.Deserialize<P18RecursiveMixed>(refXml, refOpts);
        back.ShouldNotBeNull();
        back!.Parts![0].ShouldBe("outer");
        back.Parts[1].ShouldBeSameAs(back);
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

    [Test]
    public void Invalid_MixedContent_Contracts_Are_Rejected()
    {
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Serializer.Serialize(new InvalidStringBranchMixed()));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Serializer.Serialize(new InvalidSeparateElementMixed()));
    }
}
