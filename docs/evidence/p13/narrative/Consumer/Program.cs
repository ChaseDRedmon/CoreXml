using System.Text;
using System.Text.Xml;
using System.Text.Xml.Nodes;
using System.Text.Xml.Serialization;
using System.Xml.Linq;

const string wire = """
    <R xmlns:d="urn:dose"><n>Take <i code="d:example">two</i> tablets.</n><next>9</next></R>
    """;
var context = new DocumentContext(new XmlSerializerOptions { WriteIndented = true });
byte[] input = Encoding.UTF8.GetBytes(wire);
var doc = XmlSerializer.Deserialize<Document>(input, context) ?? throw new InvalidDataException();
Array.Clear(input);
if (doc.Node?.LocalName != "n" || doc.Next != 9) throw new InvalidDataException("Snapshot");
doc.Next = 10;
var output = XmlSerializer.SerializeToUtf8Bytes(doc, context);
var root = XElement.Parse(Encoding.UTF8.GetString(output), LoadOptions.PreserveWhitespace);
XElement n = root.Element("n")!;
if (n.GetNamespaceOfPrefix("d")?.NamespaceName != "urn:dose" || root.Element("next")?.Value != "10")
    throw new InvalidDataException("Scope or sibling");
n.RemoveAttributes();
if (!XNode.DeepEquals(n, XElement.Parse(wire, LoadOptions.PreserveWhitespace).Element("n")))
    throw new InvalidDataException("Mixed content");
Console.WriteLine($"PASS ordered snapshot .NET {Environment.Version}");

[XmlRoot("R")]
public sealed class Document
{
    [XmlElement("n")] public XmlElementNode? Node { get; set; }
    [XmlElement("next")] public int Next { get; set; }
}

[XmlSerializable(typeof(Document))]
public partial class DocumentContext : XmlSerializerContext;
