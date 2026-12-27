using System.Text;
using CoreXml.Dom;
using CoreXml.Nodes;
using CoreXml.Serialization;
using DomDocument = CoreXml.Dom.XmlDocument;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class P19XmlLinqErgonomicsTests
{
    private static readonly XmlNamespace Hl7 = "urn:hl7-org:v3";
    private static readonly XmlNamespace Soap = "http://www.w3.org/2003/05/soap-envelope";

    [Test]
    public void XmlNamespace_And_Clark_XmlExpandedName_Work_As_Expected()
    {
        XmlNamespace.None.IsEmpty.ShouldBeTrue();
        XmlNamespace.None.NamespaceName.ShouldBe(string.Empty);
        XmlNamespace.Xml.NamespaceName.ShouldBe("http://www.w3.org/XML/1998/namespace");
        XmlNamespace.Xmlns.NamespaceName.ShouldBe("http://www.w3.org/2000/xmlns/");

        XmlNamespace ns = "urn:hl7-org:v3";
        ns.ShouldBe(Hl7);
        ns.ShouldBe(XmlNamespace.Get("urn:hl7-org:v3"));
        ((XmlNamespace)(string?)null).ShouldBe(XmlNamespace.None);
        ((XmlNamespace)string.Empty).ShouldBe(XmlNamespace.None);

        XmlExpandedName composed = ns + "ClinicalDocument";
        XmlExpandedName fromClark = "{urn:hl7-org:v3}ClinicalDocument";
        XmlExpandedName fromGet = XmlExpandedName.Get("{urn:hl7-org:v3}ClinicalDocument");
        XmlExpandedName fromPair = XmlExpandedName.Get("ClinicalDocument", "urn:hl7-org:v3");

        composed.Name.ShouldBe("ClinicalDocument");
        composed.Namespace.ShouldBe("urn:hl7-org:v3");
        fromClark.ShouldBe(composed);
        fromGet.ShouldBe(composed);
        fromPair.ShouldBe(composed);

        XmlExpandedName unqualified = "Entry";
        unqualified.Name.ShouldBe("Entry");
        unqualified.Namespace.ShouldBe(string.Empty);

        ((XmlExpandedName?)(string?)null).ShouldBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlExpandedName.Get("{unclosed"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlExpandedName.Get("{urn:x}"));
    }

    [Test]
    public void Functional_Construction_Flattening_Cloning_Base64_And_Declarations()
    {
        byte[] payload = [1, 2, 3, 4];
        var sharedChild = XmlElementNode.Create("Tag", "shared");
        var otherRoot = new XmlElementNode("Other", sharedChild);
        sharedChild.Parent.ShouldBeSameAs(otherRoot);

        var root = new XmlElementNode(Hl7 + "Bundle",
            new XmlNamespaceDeclaration(string.Empty, Hl7.NamespaceName),
            new XmlNamespaceDeclaration("soap", Soap.NamespaceName),
            new XmlAttributeNode("id", 101),
            new XmlAttributeNode(XmlNamespace.Xml + "lang", "en-US"),
            null,
            new XmlCommentNode("created"),
            XmlElementNode.Create(Hl7 + "Title", "Patient Summary"),
            new XmlElementNode(Hl7 + "Payload", payload),
            new XmlElementNode(Hl7 + "Score", 98.5m),
            // Attached node must auto-clone rather than throwing or reparenting
            sharedChild,
            // Nested IEnumerable flattening
            new[] { "A", "B" }.Select(static code =>
                new XmlElementNode(Hl7 + "Entry",
                    new XmlAttributeNode("code", code),
                    new object?[] { null, XmlElementNode.Create(Hl7 + "Label", code + "-lbl") })));

        // Original remained attached to otherRoot; clone was inserted into root.
        sharedChild.Parent.ShouldBeSameAs(otherRoot);
        XmlElementNode? clonedTag = root.Element("Tag");
        clonedTag.ShouldNotBeNull();
        clonedTag.ShouldNotBeSameAs(sharedChild);
        clonedTag!.Value.ShouldBe("shared");

        (root.Attribute("id")?.Value).ShouldBe("101");
        (root.Attribute(XmlNamespace.Xml + "lang")?.Value).ShouldBe("en-US");
        (root.Attribute(XmlNamespace.Xml + "lang")?.Prefix).ShouldBe("xml");
        (root.Element(Hl7 + "Payload")?.Value).ShouldBe(Convert.ToBase64String(payload));
        root.Element(Hl7 + "Score")!.GetValue<decimal>().ShouldBe(98.5m);

        string[] codes = root.Elements(Hl7 + "Entry").Attributes("code").Select(static a => a.Value).ToArray();
        codes.ShouldBe(["A", "B"]);

        string xml = root.ToXmlString();
        xml.ShouldContain("xmlns=\"urn:hl7-org:v3\"",Shouldly.Case.Sensitive);
        xml.ShouldContain("xmlns:soap=\"http://www.w3.org/2003/05/soap-envelope\"",Shouldly.Case.Sensitive);
        xml.ShouldContain("xml:lang=\"en-US\"",Shouldly.Case.Sensitive);

        // Duplicate attribute in functional constructor throws
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() =>
            new XmlElementNode("Dup", new XmlAttributeNode("a", "1"), new XmlAttributeNode("a", "2")));

        // Self-ancestor auto-clones cleanly instead of creating cycle
        var selfHost = XmlElementNode.Create("Host", "x");
        selfHost.Add(selfHost);
        selfHost.Elements("Host").ShouldHaveSingleItem();
        selfHost.Element("Host").ShouldNotBeSameAs(selfHost);
    }

    [Test]
    public void XmlDocumentNode_Preserves_Declaration_Prolog_Root_And_Epilog()
    {
        const string input = "<?xml version=\"1.0\" encoding=\"utf-8\" standalone=\"yes\"?><!--prolog--><?pi-top v1?><Root a=\"1\"><Child>hello</Child></Root><!--epilog--><?pi-end v2?>";
        XmlDocumentNode doc = XmlDocumentNode.Parse(input);

        doc.Declaration.ShouldNotBeNull();
        doc.Declaration!.Version.ShouldBe("1.0");
        doc.Declaration.Encoding.ShouldBe("utf-8");
        doc.Declaration.Standalone.ShouldBe("yes");
        doc.Root.ShouldNotBeNull();
        doc.Root!.Document.ShouldBeSameAs(doc);
        doc.Root.Element("Child")!.Document.ShouldBeSameAs(doc);
        doc.Nodes.Count.ShouldBe(5);
        doc.Nodes[0].ShouldBeOfType<XmlCommentNode>();
        doc.Nodes[1].ShouldBeOfType<XmlProcessingInstructionNode>();
        doc.Nodes[2].ShouldBeSameAs(doc.Root);
        doc.Nodes[3].ShouldBeOfType<XmlCommentNode>();
        doc.Nodes[4].ShouldBeOfType<XmlProcessingInstructionNode>();

        string roundTrip = doc.ToXmlString();
        roundTrip.ShouldStartWith("<?xml version=\"1.0\" encoding=\"utf-8\" standalone=\"yes\"?>",Shouldly.Case.Sensitive);

        XmlDocumentNode reparsed = XmlDocumentNode.Parse(Encoding.UTF8.GetBytes(roundTrip));
        XmlDocumentNode.DeepEquals(doc, reparsed).ShouldBeTrue();

        XmlDocumentNode cloned = doc.Clone();
        XmlDocumentNode.DeepEquals(doc, cloned).ShouldBeTrue();
        cloned.Root.ShouldNotBeSameAs(doc.Root);
        cloned.Root!.Document.ShouldBeSameAs(cloned);

        // Reject second root element & verify ReplaceWith atomicity
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => doc.Add(new XmlElementNode("SecondRoot")));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => doc.Root.ReplaceWith("illegal-root-text"));
        doc.Root.ShouldNotBeNull();
        doc.Root!.Document.ShouldBeSameAs(doc);

        // Reject malformed XML declaration encoding (injection guard) & eager Elements(null!) throw
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlDeclarationNode("1.0", "utf-8\"?><evil/>"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => doc.Elements(null!));

        // Relative insert & replace at document level
        doc.Root.AddBeforeSelf(new XmlCommentNode("before-root"));
        doc.Root.AddAfterSelf(new XmlCommentNode("after-root"));
        doc.Nodes.Count.ShouldBe(7);
        doc.Root.ReplaceWith(new XmlElementNode("NewRoot"));
        doc.Root!.LocalName.ShouldBe("NewRoot");
    }

    [Test]
    public void Axes_Chained_Extensions_And_InDocumentOrder_Match_On_Node_And_View()
    {
        const string xml = """
            <ns:Root xmlns:ns="urn:hl7-org:v3" id="root">
              <ns:Section id="s1">
                <ns:Item code="a">10</ns:Item>
                <ns:Item code="b">20</ns:Item>
              </ns:Section>
              <ns:Section id="s2">
                <ns:Item code="c">30</ns:Item>
                <ns:Note>note-text</ns:Note>
              </ns:Section>
            </ns:Root>
            """;

        XmlElementNode nodeRoot = XmlElementNode.Parse(xml);
        using DomDocument domDoc = DomDocument.Parse(xml);
        XmlElementView viewRoot = domDoc.RootElement;

        // Descendants & chained Extensions
        string[] nodeItemCodes = nodeRoot.Elements(Hl7 + "Section").Elements(Hl7 + "Item").Attributes("code").Select(static a => a.Value).ToArray();
        string[] viewItemCodes = viewRoot.Elements(Hl7 + "Section").Elements(Hl7 + "Item").Attributes("code").Select(static a => a.Value).ToArray();
        nodeItemCodes.ShouldBe(["a", "b", "c"]);
        viewItemCodes.ShouldBe(nodeItemCodes);

        // Ancestors & AncestorsAndSelf
        XmlElementNode itemBNode = nodeRoot.Descendants(Hl7 + "Item").First(static e => string.Equals(e.Attribute("code")?.Value, "b", StringComparison.Ordinal));
        XmlElementView itemBView = viewRoot.Descendants(Hl7 + "Item").First(static e => string.Equals(e.Attribute("code")?.Value, "b", StringComparison.Ordinal));

        itemBNode.Ancestors().Select(static e => e.LocalName).ToArray().ShouldBe(["Section", "Root"]);
        itemBView.Ancestors().Select(static e => e.LocalName).ToArray().ShouldBe(["Section", "Root"]);
        itemBNode.AncestorsAndSelf().Select(static e => e.LocalName).ToArray().ShouldBe(["Item", "Section", "Root"]);
        itemBView.AncestorsAndSelf().Select(static e => e.LocalName).ToArray().ShouldBe(["Item", "Section", "Root"]);

        // ElementsBeforeSelf / ElementsAfterSelf
        itemBNode.ElementsBeforeSelf().Attributes("code").Select(static a => a.Value).ToArray().ShouldBe(["a"]);
        itemBView.ElementsBeforeSelf().Attributes("code").Select(static a => a.Value).ToArray().ShouldBe(["a"]);

        XmlElementNode itemANode = nodeRoot.Descendants(Hl7 + "Item").First();
        XmlElementView itemAView = viewRoot.Descendants(Hl7 + "Item").First();
        itemANode.ElementsAfterSelf(Hl7 + "Item").Attributes("code").Select(static a => a.Value).ToArray().ShouldBe(["b"]);
        itemAView.ElementsAfterSelf(Hl7 + "Item").Attributes("code").Select(static a => a.Value).ToArray().ShouldBe(["b"]);

        // InDocumentOrder deduplicates and sorts reverse-ordered sequences
        XmlElementNode[] revNodes = nodeRoot.Descendants().Reverse().ToArray();
        XmlElementNode[] orderedNodes = revNodes.Concat(revNodes).InDocumentOrder().ToArray();
        orderedNodes.ShouldBe(nodeRoot.Descendants().ToArray());

        XmlElementView[] revViews = viewRoot.Descendants().Reverse().ToArray();
        XmlElementView[] orderedViews = revViews.Concat(revViews).InDocumentOrder().ToArray();
        orderedViews.ShouldBe(viewRoot.Descendants().ToArray());

        // Cross-model DeepEquals
        XmlElementView.DeepEquals(viewRoot, nodeRoot).ShouldBeTrue();
        XmlElementView.DeepEquals(viewRoot, viewRoot.ToElementNode()).ShouldBeTrue();
        XmlElementView.DeepEquals(viewRoot, viewRoot).ShouldBeTrue();
    }

    [Test]
    public void InPlace_Mutations_Work_And_Snapshot_Remove_Is_Safe()
    {
        var root = new XmlElementNode("Root",
            XmlElementNode.Create("A", "1"),
            XmlElementNode.Create("B", "2"),
            XmlElementNode.Create("C", "3"));

        XmlElementNode b = root.Element("B")!;
        b.AddBeforeSelf(XmlElementNode.Create("BeforeB", "1.5"));
        b.AddAfterSelf(XmlElementNode.Create("AfterB", "2.5"));
        root.Elements().Select(static e => e.LocalName).ToArray().ShouldBe(["A", "BeforeB", "B", "AfterB", "C"]);

        // Self-referential ReplaceWith (e.ReplaceWith(e.Elements()))
        var wrapper = new XmlElementNode("Wrap", XmlElementNode.Create("X", "10"), XmlElementNode.Create("Y", "20"));
        root.Add(wrapper);
        wrapper.ReplaceWith(wrapper.Elements());
        root.Elements().Select(static e => e.LocalName).ToArray().ShouldBe(["A", "BeforeB", "B", "AfterB", "C", "X", "Y"]);

        // SetElementValue (update, add, remove)
        root.SetElementValue("A", 111);
        root.SetElementValue("NewEl", "added");
        root.SetElementValue("C", null);
        (root.Element("A")?.Value).ShouldBe("111");
        (root.Element("NewEl")?.Value).ShouldBe("added");
        root.Element("C").ShouldBeNull();

        // SetAttributeValue (add, update, remove)
        root.SetAttributeValue("ver", 2);
        ((int)root.Attribute("ver")!).ShouldBe(2);
        root.SetAttributeValue("ver", 3);
        ((int)root.Attribute("ver")!).ShouldBe(3);
        root.SetAttributeValue("ver", null);
        root.Attribute("ver").ShouldBeNull();

        // Snapshot-safe IEnumerable<XmlElementNode>.Remove()
        root.Elements().Where(static e => e.LocalName.Contains('B', StringComparison.Ordinal)).Remove();
        root.Elements().Select(static e => e.LocalName).ToArray().ShouldBe(["A", "X", "Y", "NewEl"]);

        root.RemoveAll();
        root.ChildNodes.ShouldBeEmpty();
        root.Attributes.ShouldBeEmpty();

        // SetValue is atomic on invalid XML character
        root.SetValue("keep-me");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => root.SetValue("\0bad"));
        root.Value.ShouldBe("keep-me");
    }

    [Test]
    public void Typed_Scalar_Casts_And_GetValue_Work_Across_Nodes_And_Views()
    {
        Guid g = Guid.Parse("12345678-1234-1234-1234-123456789abc");
        var dto = new DateTimeOffset(2026, 6, 15, 10, 30, 0, TimeSpan.FromHours(-5));
        var dOnly = new DateOnly(2026, 6, 15);
        var tOnly = new TimeOnly(14, 25, 30);

        var node = new XmlElementNode("Metrics",
            new XmlAttributeNode("flag", true),
            new XmlAttributeNode("count", 42),
            new XmlAttributeNode("big", 9_000_000_000L),
            new XmlAttributeNode("guid", g),
            new XmlElementNode("Price", 19.95m),
            new XmlElementNode("Ratio", 3.5d),
            new XmlElementNode("When", dto),
            new XmlElementNode("Day", dOnly),
            new XmlElementNode("Clock", tOnly),
            XmlElementNode.Create("Bad", "not-a-number"));

        ((bool)node.Attribute("flag")!).ShouldBeTrue();
        ((int)node.Attribute("count")!).ShouldBe(42);
        ((long)node.Attribute("big")!).ShouldBe(9_000_000_000L);
        ((Guid)node.Attribute("guid")!).ShouldBe(g);
        ((int?)node.Attribute("missing")).ShouldBeNull();
        ((string?)node.Element("Missing")).ShouldBeNull();
        ((decimal)node.Element("Price")!).ShouldBe(19.95m);
        ((double)node.Element("Ratio")!).ShouldBe(3.5d);
        ((DateTimeOffset)node.Element("When")!).ShouldBe(dto);
        ((DateOnly)node.Element("Day")!).ShouldBe(dOnly);
        ((TimeOnly)node.Element("Clock")!).ShouldBe(tOnly);
        node.Element("Bad")!.TryGetValue<int>(out _).ShouldBeFalse();
        (node.Element("Price")!.TryGetValue<decimal>(out decimal price) && price == 19.95m).ShouldBeTrue();

        using DomDocument dom = DomDocument.Parse(node.ToXmlString());
        XmlElementView view = dom.RootElement;
        ((bool)view.Attribute("flag")!).ShouldBeTrue();
        ((int)view.Attribute("count")!).ShouldBe(42);
        ((Guid)view.Attribute("guid")!).ShouldBe(g);
        ((int?)view.Attribute("missing")).ShouldBeNull();
        ((string?)view.Element("Missing")).ShouldBeNull();
        ((decimal)view.Element("Price")!).ShouldBe(19.95m);
        ((DateTimeOffset)view.Element("When")!).ShouldBe(dto);
        ((DateOnly)view.Element("Day")!).ShouldBe(dOnly);
        ((TimeOnly)view.Element("Clock")!).ShouldBe(tOnly);
        view.Element("Bad")!.Value.TryGetValue<int>(out _).ShouldBeFalse();
    }

    [Test]
    public void DeepEquals_Ignores_Prefixes_Xmlns_And_AttrOrder_Coalesces_Text()
    {
        XmlElementNode a = XmlElementNode.Parse("<p:Order xmlns:p=\"urn:shop\" b=\"2\" a=\"1\"><p:Note>Hello World</p:Note></p:Order>");
        XmlElementNode b = new XmlElementNode(XmlExpandedName.Get("Order", "urn:shop"),
            new XmlNamespaceDeclaration("q", "urn:shop"),
            new XmlAttributeNode("a", "1"),
            new XmlAttributeNode("b", "2"),
            new XmlElementNode(XmlExpandedName.Get("Note", "urn:shop"),
                new XmlTextNode("Hello "),
                new XmlTextNode("World")));

        XmlNode.DeepEquals(a, b).ShouldBeTrue();

        using DomDocument domA = DomDocument.Parse(a.ToXmlString());
        using DomDocument domB = DomDocument.Parse(b.ToXmlString());
        XmlElementView.DeepEquals(domA.RootElement, domB.RootElement).ShouldBeTrue();
        XmlElementView.DeepEquals(domA.RootElement, b).ShouldBeTrue();

        b.Element(XmlExpandedName.Get("Note", "urn:shop"))!.SetValue("Changed");
        XmlNode.DeepEquals(a, b).ShouldBeFalse();
        XmlElementView.DeepEquals(domA.RootElement, b).ShouldBeFalse();
    }

    [Test]
    public void Serializer_Bridge_RoundTrips_Via_Options_And_SourceGenerated_Context()
    {
        var original = new P19Order { Id = 7, Customer = "Ada", Total = 123.45m };

        // Reflection path
        XmlElementNode nodeRefl = XmlSerializer.SerializeToNode(original);
        nodeRefl.LocalName.ShouldBe("Order");
        nodeRefl.NamespaceUri.ShouldBe("urn:stx:p19:orders");
        nodeRefl.SetElementValue(XmlExpandedName.Get("Customer", "urn:stx:p19:orders"), "Grace");
        P19Order? edited = nodeRefl.Deserialize<P19Order>();
        edited.ShouldNotBeNull();
        edited!.Id.ShouldBe(7);
        edited.Customer.ShouldBe("Grace");
        edited.Total.ShouldBe(123.45m);

        // Source-generated context path (AOT-safe)
        var ctx = new P19OrderContext();
        XmlElementNode nodeGen = XmlSerializer.SerializeToNode(original, ctx);
        P19Order? fromNodeGen = nodeGen.Deserialize<P19Order>(ctx);
        fromNodeGen.ShouldNotBeNull();
        fromNodeGen!.Customer.ShouldBe("Ada");

        // Subtree XmlElementView.Deserialize with inherited ancestor namespace!
        const string envelopeXml = "<Envelope xmlns:ord=\"urn:stx:p19:orders\"><Body><ord:Order id=\"9\"><ord:Customer>Linus</ord:Customer><ord:Total>50.00</ord:Total></ord:Order></Body></Envelope>";
        using DomDocument dom = DomDocument.Parse(envelopeXml);
        XmlElementView orderView = dom.RootElement.Descendants(XmlExpandedName.Get("Order", "urn:stx:p19:orders")).Single();
        P19Order? fromSubtree = orderView.Deserialize<P19Order>(ctx);
        fromSubtree.ShouldNotBeNull();
        fromSubtree!.Id.ShouldBe(9);
        fromSubtree.Customer.ShouldBe("Linus");
        fromSubtree.Total.ShouldBe(50.00m);

        // XmlRootOverride round-trip via SerializeToNode & Deserialize (AOT context)
        var rootOverride = new XmlRootOverride { RootName = "CustomOrder", RootNamespace = "urn:stx:p19:orders" };
        XmlElementNode overridden = XmlSerializer.SerializeToNode(original, rootOverride, ctx);
        overridden.LocalName.ShouldBe("CustomOrder");
        P19Order? backOverride = overridden.Deserialize<P19Order>(rootOverride, ctx);
        backOverride.ShouldNotBeNull();
        backOverride!.Customer.ShouldBe("Ada");
    }
}

[XmlRoot("Order", Namespace = "urn:stx:p19:orders")]
public sealed class P19Order
{
    [XmlAttribute("id")]
    public int Id { get; set; }

    [XmlElement("Customer", Namespace = "urn:stx:p19:orders")]
    public string? Customer { get; set; }

    [XmlElement("Total", Namespace = "urn:stx:p19:orders")]
    public decimal Total { get; set; }
}

[XmlSerializable(typeof(P19Order))]
public partial class P19OrderContext : XmlSerializerContext;
