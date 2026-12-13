using System;
using System.IO;
using System.Text.Xml;
using System.Text.Xml.Healthcare.Contracts.Tefca;
using System.Text.Xml.Serialization;
using System.Xml.Linq;
using Stock = System.Xml.Serialization.XmlSerializer;

var serializer = new Stock(typeof(XcpdRequest));
var original = XcpdFixtures.Request();
using var buffer = new MemoryStream();
serializer.Serialize(buffer, original);
buffer.Position = 0;
var request = (XcpdRequest)serializer.Deserialize(buffer);
var unknown = request.ControlActProcess.QueryByParameter.ParameterList.MothersMaidenNames[0].Value;
Console.WriteLine($"{Environment.Version} nullFlavor={unknown.NullFlavor} parts={unknown.Parts?.Length.ToString() ?? "null"}");
var response = XcpdFixtures.Response(request);
XNamespace v3 = "urn:hl7-org:v3";
foreach (string mode in new[]{"reflection","generated"})
{
    try
    {
        byte[] bytes = mode == "reflection"
            ? XmlSerializer.SerializeToUtf8Bytes(response, new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull })
            : XmlSerializer.SerializeToUtf8Bytes(response, TefcaXmlContext.Default);
        var xml = XElement.Load(new MemoryStream(bytes));
        var name = System.Linq.Enumerable.Single(xml.Descendants(v3+"mothersMaidenName")).Element(v3+"value");
        if ((string)name.Attribute("nullFlavor") != "UNK" || !name.IsEmpty && (name.HasElements || name.Value.Length != 0))
            throw new InvalidDataException("Lost unknown name");
        Console.WriteLine($"{mode} PASS {name}");
    }
    catch (NullReferenceException e)
    {
        Console.WriteLine($"{mode} {e.GetType().Name} {e.StackTrace.Split('\n')[0].Trim()}");
        Environment.ExitCode = 1;
    }
}
