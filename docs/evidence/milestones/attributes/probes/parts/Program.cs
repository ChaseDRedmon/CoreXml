using System.Runtime;
using System.Security.Cryptography;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.CoreWCF;
using System.Text.Xml.Healthcare.Contracts.Carequality;
using System.Text.Xml.Healthcare.Contracts.Tefca;
using System.Xml;
using System.Xml.Linq;
using System.Diagnostics;

if (args.Length != 1 || args[0] is not ("finite" or "control") ||
    GCSettings.IsServerGC || Environment.ProcessorCount != 1) throw new ArgumentException();
foreach (var asm in new[] { typeof(StxXmlSerializer).Assembly, typeof(XmlSerializer).Assembly, typeof(CarequalityXmlContext).Assembly })
    Console.Error.WriteLine($"{asm.GetName().Name} {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(asm.Location)))}");

var context = CarequalityXmlContext.Default;
var options = new XmlSerializerOptions(context.Options) { TypeInfoResolver = null };
if (args[0] == "control") options.MaxCharactersInDocument = long.MaxValue;
var active = new CarequalityXmlContext(options);
if (context.Options.MaxCharactersInDocument == long.MaxValue ||
    active.Options.MaxCharactersInDocument != options.MaxCharactersInDocument) throw new InvalidDataException();
var header = XElement.Parse(XmlSerializer.Serialize(CarequalitySyntheticFixtures.CreateXuaSecurityHeader(), context));
header.SetAttributeValue(XName.Get("mustUnderstand","http://www.w3.org/2003/05/soap-envelope"), "1");
Measure("xua", typeof(WsseSecurityHeader), header.ToString(SaveOptions.DisableFormatting));
Measure("iti55", typeof(Iti55PatientDiscoveryRequest), XmlSerializer.Serialize(TefcaSyntheticFixtures.CreateIti55Request(), context));
Measure("iti38", typeof(Iti38AdhocQueryRequest), XmlSerializer.Serialize(TefcaSyntheticFixtures.CreateIti38Request(), context));
Measure("iti39", typeof(Iti39RetrieveDocumentSetRequest), XmlSerializer.Serialize(TefcaSyntheticFixtures.CreateIti39Request(), context));

void Measure(string key, Type type, string xml)
{
    var bytes = Encoding.UTF8.GetBytes(xml);
    var name = XElement.Parse(xml).Name;
    const int N = 4096;
    const int warmup = 2048;

    long ReadAttributes(bool materialize)
    {
        long sum = 0;
        using var r = XmlDictionaryReader.CreateTextReader(bytes, XmlDictionaryReaderQuotas.Max);
        while (r.Read())
        {
            if (r.NodeType != XmlNodeType.Element) continue;
            for (int i = 0; i < r.AttributeCount; i++)
                sum += materialize ? r.GetAttribute(i).Length : 1;
        }
        return sum;
    }

    void ReadPart()
    {
        using var reader = XmlDictionaryReader.CreateTextReader(bytes, XmlDictionaryReaderQuotas.Max);
        var value = StxXmlSerializer.DeserializePart(reader, type, name.LocalName, name.NamespaceName, active, isRequest: true);
        if (!reader.EOF || value switch
        {
            WsseSecurityHeader x => x.Assertion?.AttributeStatement?.Attributes?.Count != 7,
            Iti55PatientDiscoveryRequest x => x.Id?.Extension != "MSG-ITI55-REQ-0001",
            Iti38AdhocQueryRequest x => x.AdhocQuery?.Slots?.Count is not > 0,
            Iti39RetrieveDocumentSetRequest x => x.DocumentRequests?.Count is not > 0,
            _ => true
        }) throw new InvalidDataException(key);
    }

    for (int i = 0; i < warmup; i++) { ReadAttributes(false); ReadAttributes(true); ReadPart(); }
    var fields = $"{Environment.Version},{args[0]},{key},{active.Options.MaxCharactersInDocument},{bytes.Length},{Convert.ToHexString(SHA256.HashData(bytes))},{ReadAttributes(false)},{ReadAttributes(true)}";
    for (int pass = 0; pass < 3; pass++)
    {
        GC.Collect(2, GCCollectionMode.Forced, true, true);
        GC.WaitForPendingFinalizers();
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < N; i++) ReadAttributes(false);
        long mid = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < N; i++) ReadAttributes(true);
        long end = GC.GetAllocatedBytesForCurrentThread();
        long time = Stopwatch.GetTimestamp();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < N; i++) ReadPart();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        var elapsed = Stopwatch.GetElapsedTime(time);
        Console.WriteLine($"{fields},{pass},{N},{(double)(mid-start)/N:F4},{(double)(end-mid)/N:F4},{(double)allocated/N:F4},{elapsed.TotalMicroseconds/N:F4}");
    }
}
