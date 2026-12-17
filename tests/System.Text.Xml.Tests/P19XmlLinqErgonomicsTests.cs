using System.Text;
using System.Text.Xml.Dom;
using System.Text.Xml.Nodes;
using System.Text.Xml.Serialization;
using Xunit;
using DomDocument = System.Text.Xml.Dom.XmlDocument;

namespace System.Text.Xml.Tests;

public sealed class P19XmlLinqErgonomicsTests
{
    private static readonly XmlNamespace Hl7 = "urn:hl7-org:v3";
    private static readonly XmlNamespace Soap = "http://www.w3.org/2003/05/soap-envelope";

    [Fact]
    public void XmlNamespace_And_Clark_XmlExpandedName_Work_As_Expected()
    {
        Assert.True(XmlNamespace.None.IsEmpty);
        Assert.Equal(string.Empty, XmlNamespace.None.NamespaceName);
        Assert.Equal("http://www.w3.org/XML/1998/namespace", XmlNamespace.Xml.NamespaceName);
        Assert.Equal("http://www.w3.org/2000/xmlns/", XmlNamespace.Xmlns.NamespaceName);

        XmlNamespace ns = "urn:hl7-org:v3";
        Assert.Equal(Hl7, ns);
        Assert.Equal(XmlNamespace.Get("urn:hl7-org:v3"), ns);
        Assert.Equal(XmlNamespace.None, (XmlNamespace)(string?)null);
        Assert.Equal(XmlNamespace.None, (XmlNamespace)string.Empty);

        XmlExpandedName composed = ns + "ClinicalDocument";
        XmlExpandedName fromClark = "{urn:hl7-org:v3}ClinicalDocument";
        XmlExpandedName fromGet = XmlExpandedName.Get("{urn:hl7-org:v3}ClinicalDocument");
        XmlExpandedName fromPair = XmlExpandedName.Get("ClinicalDocument", "urn:hl7-org:v3");

        Assert.Equal("ClinicalDocument", composed.Name);
        Assert.Equal("urn:hl7-org:v3", composed.Namespace);
        Assert.Equal(composed, fromClark);
        Assert.Equal(composed, fromGet);
        Assert.Equal(composed, fromPair);

        XmlExpandedName unqualified = "Entry";
        Assert.Equal("Entry", unqualified.Name);
        Assert.Equal(string.Empty, unqualified.Namespace);

        Assert.Null((XmlExpandedName?)(string?)null);
        Assert.Throws<ArgumentException>(() => XmlExpandedName.Get("{unclosed"));
        Assert.Throws<ArgumentException>(() => XmlExpandedName.Get("{urn:x}"));
    }

    [Fact]
    public void Functional_Construction_Flattening_Cloning_Base64_And_Declarations()
    {
        byte[] payload = [1, 2, 3, 4];
        var sharedChild = XmlElementNode.Create("Tag", "shared");
        var otherRoot = new XmlElementNode("Other", sharedChild);
        Assert.Same(otherRoot, sharedChild.Parent);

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
        Assert.Same(otherRoot, sharedChild.Parent);
        XmlElementNode? clonedTag = root.Element("Tag");
        Assert.NotNull(clonedTag);
        Assert.NotSame(sharedChild, clonedTag);
        Assert.Equal("shared", clonedTag!.Value);

        Assert.Equal("101", root.Attribute("id")?.Value);
        Assert.Equal("en-US", root.Attribute(XmlNamespace.Xml + "lang")?.Value);
        Assert.Equal("xml", root.Attribute(XmlNamespace.Xml + "lang")?.Prefix);
        Assert.Equal(Convert.ToBase64String(payload), root.Element(Hl7 + "Payload")?.Value);
        Assert.Equal(98.5m, root.Element(Hl7 + "Score")!.GetValue<decimal>());

        string[] codes = root.Elements(Hl7 + "Entry").Attributes("code").Select(static a => a.Value).ToArray();
        Assert.Equal(["A", "B"], codes);

        string xml = root.ToXmlString();
        Assert.Contains("xmlns=\"urn:hl7-org:v3\"", xml, StringComparison.Ordinal);
        Assert.Contains("xmlns:soap=\"http://www.w3.org/2003/05/soap-envelope\"", xml, StringComparison.Ordinal);
        Assert.Contains("xml:lang=\"en-US\"", xml, StringComparison.Ordinal);

        // Duplicate attribute in functional constructor throws
        Assert.Throws<InvalidOperationException>(() =>
            new XmlElementNode("Dup", new XmlAttributeNode("a", "1"), new XmlAttributeNode("a", "2")));

        // Self-ancestor auto-clones cleanly instead of creating cycle
        var selfHost = XmlElementNode.Create("Host", "x");
        selfHost.Add(selfHost);
        Assert.Single(selfHost.Elements("Host"));
        Assert.NotSame(selfHost, selfHost.Element("Host"));
    }

    [Fact]
    public void XmlDocumentNode_Preserves_Declaration_Prolog_Root_And_Epilog()
    {
        const string input = "<?xml version=\"1.0\" encoding=\"utf-8\" standalone=\"yes\"?><!--prolog--><?pi-top v1?><Root a=\"1\"><Child>hello</Child></Root><!--epilog--><?pi-end v2?>";
        XmlDocumentNode doc = XmlDocumentNode.Parse(input);

        Assert.NotNull(doc.Declaration);
        Assert.Equal("1.0", doc.Declaration!.Version);
        Assert.Equal("utf-8", doc.Declaration.Encoding);
        Assert.Equal("yes", doc.Declaration.Standalone);
        Assert.NotNull(doc.Root);
        Assert.Same(doc, doc.Root!.Document);
        Assert.Same(doc, doc.Root.Element("Child")!.Document);
        Assert.Equal(5, doc.Nodes.Count);
        Assert.IsType<XmlCommentNode>(doc.Nodes[0]);
        Assert.IsType<XmlProcessingInstructionNode>(doc.Nodes[1]);
        Assert.Same(doc.Root, doc.Nodes[2]);
        Assert.IsType<XmlCommentNode>(doc.Nodes[3]);
        Assert.IsType<XmlProcessingInstructionNode>(doc.Nodes[4]);

        string roundTrip = doc.ToXmlString();
        Assert.StartsWith("<?xml version=\"1.0\" encoding=\"utf-8\" standalone=\"yes\"?>", roundTrip, StringComparison.Ordinal);

        XmlDocumentNode reparsed = XmlDocumentNode.Parse(Encoding.UTF8.GetBytes(roundTrip));
        Assert.True(XmlDocumentNode.DeepEquals(doc, reparsed));

        XmlDocumentNode cloned = doc.Clone();
        Assert.True(XmlDocumentNode.DeepEquals(doc, cloned));
        Assert.NotSame(doc.Root, cloned.Root);
        Assert.Same(cloned, cloned.Root!.Document);

        // Reject second root element & verify ReplaceWith atomicity
        Assert.Throws<InvalidOperationException>(() => doc.Add(new XmlElementNode("SecondRoot")));
        Assert.Throws<InvalidOperationException>(() => doc.Root.ReplaceWith("illegal-root-text"));
        Assert.NotNull(doc.Root);
        Assert.Same(doc, doc.Root!.Document);

        // Reject malformed XML declaration encoding (injection guard) & eager Elements(null!) throw
        Assert.Throws<ArgumentException>(() => new XmlDeclarationNode("1.0", "utf-8\"?><evil/>"));
        Assert.Throws<ArgumentNullException>(() => doc.Elements(null!));

        // Relative insert & replace at document level
        doc.Root.AddBeforeSelf(new XmlCommentNode("before-root"));
        doc.Root.AddAfterSelf(new XmlCommentNode("after-root"));
        Assert.Equal(7, doc.Nodes.Count);
        doc.Root.ReplaceWith(new XmlElementNode("NewRoot"));
        Assert.Equal("NewRoot", doc.Root!.LocalName);
    }

    [Fact]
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
        Assert.Equal(["a", "b", "c"], nodeItemCodes);
        Assert.Equal(nodeItemCodes, viewItemCodes);

        // Ancestors & AncestorsAndSelf
        XmlElementNode itemBNode = nodeRoot.Descendants(Hl7 + "Item").First(static e => string.Equals(e.Attribute("code")?.Value, "b", StringComparison.Ordinal));
        XmlElementView itemBView = viewRoot.Descendants(Hl7 + "Item").First(static e => string.Equals(e.Attribute("code")?.Value, "b", StringComparison.Ordinal));

        Assert.Equal(["Section", "Root"], itemBNode.Ancestors().Select(static e => e.LocalName).ToArray());
        Assert.Equal(["Section", "Root"], itemBView.Ancestors().Select(static e => e.LocalName).ToArray());
        Assert.Equal(["Item", "Section", "Root"], itemBNode.AncestorsAndSelf().Select(static e => e.LocalName).ToArray());
        Assert.Equal(["Item", "Section", "Root"], itemBView.AncestorsAndSelf().Select(static e => e.LocalName).ToArray());

        // ElementsBeforeSelf / ElementsAfterSelf
        Assert.Equal(["a"], itemBNode.ElementsBeforeSelf().Attributes("code").Select(static a => a.Value).ToArray());
        Assert.Equal(["a"], itemBView.ElementsBeforeSelf().Attributes("code").Select(static a => a.Value).ToArray());

        XmlElementNode itemANode = nodeRoot.Descendants(Hl7 + "Item").First();
        XmlElementView itemAView = viewRoot.Descendants(Hl7 + "Item").First();
        Assert.Equal(["b"], itemANode.ElementsAfterSelf(Hl7 + "Item").Attributes("code").Select(static a => a.Value).ToArray());
        Assert.Equal(["b"], itemAView.ElementsAfterSelf(Hl7 + "Item").Attributes("code").Select(static a => a.Value).ToArray());

        // InDocumentOrder deduplicates and sorts reverse-ordered sequences
        XmlElementNode[] revNodes = nodeRoot.Descendants().Reverse().ToArray();
        XmlElementNode[] orderedNodes = revNodes.Concat(revNodes).InDocumentOrder().ToArray();
        Assert.Equal(nodeRoot.Descendants().ToArray(), orderedNodes);

        XmlElementView[] revViews = viewRoot.Descendants().Reverse().ToArray();
        XmlElementView[] orderedViews = revViews.Concat(revViews).InDocumentOrder().ToArray();
        Assert.Equal(viewRoot.Descendants().ToArray(), orderedViews);

        // Cross-model DeepEquals
        Assert.True(XmlElementView.DeepEquals(viewRoot, nodeRoot));
        Assert.True(XmlElementView.DeepEquals(viewRoot, viewRoot.ToElementNode()));
        Assert.True(XmlElementView.DeepEquals(viewRoot, viewRoot));
    }

    [Fact]
    public void InPlace_Mutations_Work_And_Snapshot_Remove_Is_Safe()
    {
        var root = new XmlElementNode("Root",
            XmlElementNode.Create("A", "1"),
            XmlElementNode.Create("B", "2"),
            XmlElementNode.Create("C", "3"));

        XmlElementNode b = root.Element("B")!;
        b.AddBeforeSelf(XmlElementNode.Create("BeforeB", "1.5"));
        b.AddAfterSelf(XmlElementNode.Create("AfterB", "2.5"));
        Assert.Equal(["A", "BeforeB", "B", "AfterB", "C"], root.Elements().Select(static e => e.LocalName).ToArray());

        // Self-referential ReplaceWith (e.ReplaceWith(e.Elements()))
        var wrapper = new XmlElementNode("Wrap", XmlElementNode.Create("X", "10"), XmlElementNode.Create("Y", "20"));
        root.Add(wrapper);
        wrapper.ReplaceWith(wrapper.Elements());
        Assert.Equal(["A", "BeforeB", "B", "AfterB", "C", "X", "Y"], root.Elements().Select(static e => e.LocalName).ToArray());

        // SetElementValue (update, add, remove)
        root.SetElementValue("A", 111);
        root.SetElementValue("NewEl", "added");
        root.SetElementValue("C", null);
        Assert.Equal("111", root.Element("A")?.Value);
        Assert.Equal("added", root.Element("NewEl")?.Value);
        Assert.Null(root.Element("C"));

        // SetAttributeValue (add, update, remove)
        root.SetAttributeValue("ver", 2);
        Assert.Equal(2, (int)root.Attribute("ver")!);
        root.SetAttributeValue("ver", 3);
        Assert.Equal(3, (int)root.Attribute("ver")!);
        root.SetAttributeValue("ver", null);
        Assert.Null(root.Attribute("ver"));

        // Snapshot-safe IEnumerable<XmlElementNode>.Remove()
        root.Elements().Where(static e => e.LocalName.Contains('B', StringComparison.Ordinal)).Remove();
        Assert.Equal(["A", "X", "Y", "NewEl"], root.Elements().Select(static e => e.LocalName).ToArray());

        root.RemoveAll();
        Assert.Empty(root.ChildNodes);
        Assert.Empty(root.Attributes);

        // SetValue is atomic on invalid XML character
        root.SetValue("keep-me");
        Assert.Throws<ArgumentException>(() => root.SetValue("\0bad"));
        Assert.Equal("keep-me", root.Value);
    }

    [Fact]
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

        Assert.True((bool)node.Attribute("flag")!);
        Assert.Equal(42, (int)node.Attribute("count")!);
        Assert.Equal(9_000_000_000L, (long)node.Attribute("big")!);
        Assert.Equal(g, (Guid)node.Attribute("guid")!);
        Assert.Null((int?)node.Attribute("missing"));
        Assert.Null((string?)node.Element("Missing"));
        Assert.Equal(19.95m, (decimal)node.Element("Price")!);
        Assert.Equal(3.5d, (double)node.Element("Ratio")!);
        Assert.Equal(dto, (DateTimeOffset)node.Element("When")!);
        Assert.Equal(dOnly, (DateOnly)node.Element("Day")!);
        Assert.Equal(tOnly, (TimeOnly)node.Element("Clock")!);
        Assert.False(node.Element("Bad")!.TryGetValue<int>(out _));
        Assert.True(node.Element("Price")!.TryGetValue<decimal>(out decimal price) && price == 19.95m);

        using DomDocument dom = DomDocument.Parse(node.ToXmlString());
        XmlElementView view = dom.RootElement;
        Assert.True((bool)view.Attribute("flag")!);
        Assert.Equal(42, (int)view.Attribute("count")!);
        Assert.Equal(g, (Guid)view.Attribute("guid")!);
        Assert.Null((int?)view.Attribute("missing"));
        Assert.Null((string?)view.Element("Missing"));
        Assert.Equal(19.95m, (decimal)view.Element("Price")!);
        Assert.Equal(dto, (DateTimeOffset)view.Element("When")!);
        Assert.Equal(dOnly, (DateOnly)view.Element("Day")!);
        Assert.Equal(tOnly, (TimeOnly)view.Element("Clock")!);
        Assert.False(view.Element("Bad")!.Value.TryGetValue<int>(out _));
    }

    [Fact]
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

        Assert.True(XmlNode.DeepEquals(a, b));

        using DomDocument domA = DomDocument.Parse(a.ToXmlString());
        using DomDocument domB = DomDocument.Parse(b.ToXmlString());
        Assert.True(XmlElementView.DeepEquals(domA.RootElement, domB.RootElement));
        Assert.True(XmlElementView.DeepEquals(domA.RootElement, b));

        b.Element(XmlExpandedName.Get("Note", "urn:shop"))!.SetValue("Changed");
        Assert.False(XmlNode.DeepEquals(a, b));
        Assert.False(XmlElementView.DeepEquals(domA.RootElement, b));
    }

    [Fact]
    public void Serializer_Bridge_RoundTrips_Via_Options_And_SourceGenerated_Context()
    {
        var original = new P19Order { Id = 7, Customer = "Ada", Total = 123.45m };

        // Reflection path
        XmlElementNode nodeRefl = XmlSerializer.SerializeToNode(original);
        Assert.Equal("Order", nodeRefl.LocalName);
        Assert.Equal("urn:stx:p19:orders", nodeRefl.NamespaceUri);
        nodeRefl.SetElementValue(XmlExpandedName.Get("Customer", "urn:stx:p19:orders"), "Grace");
        P19Order? edited = nodeRefl.Deserialize<P19Order>();
        Assert.NotNull(edited);
        Assert.Equal(7, edited!.Id);
        Assert.Equal("Grace", edited.Customer);
        Assert.Equal(123.45m, edited.Total);

        // Source-generated context path (AOT-safe)
        var ctx = new P19OrderContext();
        XmlElementNode nodeGen = XmlSerializer.SerializeToNode(original, ctx);
        P19Order? fromNodeGen = nodeGen.Deserialize<P19Order>(ctx);
        Assert.NotNull(fromNodeGen);
        Assert.Equal("Ada", fromNodeGen!.Customer);

        // Subtree XmlElementView.Deserialize with inherited ancestor namespace!
        const string envelopeXml = "<Envelope xmlns:ord=\"urn:stx:p19:orders\"><Body><ord:Order id=\"9\"><ord:Customer>Linus</ord:Customer><ord:Total>50.00</ord:Total></ord:Order></Body></Envelope>";
        using DomDocument dom = DomDocument.Parse(envelopeXml);
        XmlElementView orderView = dom.RootElement.Descendants(XmlExpandedName.Get("Order", "urn:stx:p19:orders")).Single();
        P19Order? fromSubtree = orderView.Deserialize<P19Order>(ctx);
        Assert.NotNull(fromSubtree);
        Assert.Equal(9, fromSubtree!.Id);
        Assert.Equal("Linus", fromSubtree.Customer);
        Assert.Equal(50.00m, fromSubtree.Total);

        // XmlRootOverride round-trip via SerializeToNode & Deserialize (AOT context)
        var rootOverride = new XmlRootOverride { RootName = "CustomOrder", RootNamespace = "urn:stx:p19:orders" };
        XmlElementNode overridden = XmlSerializer.SerializeToNode(original, rootOverride, ctx);
        Assert.Equal("CustomOrder", overridden.LocalName);
        P19Order? backOverride = overridden.Deserialize<P19Order>(rootOverride, ctx);
        Assert.NotNull(backOverride);
        Assert.Equal("Ada", backOverride!.Customer);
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
