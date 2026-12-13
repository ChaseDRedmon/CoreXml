using System.Runtime;
using System.Security.Cryptography;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.CoreWCF;
using System.Text.Xml.IntegrationBenchmarks;
using System.Xml;
using System.Diagnostics;
using System.Reflection;
using System.Globalization;
using System.Xml.Linq;

if (args.Length != 1 || args[0] is not ("finite" or "control") ||
    GCSettings.IsServerGC || Environment.ProcessorCount != 1) throw new ArgumentException();
foreach (var asm in new[] { typeof(StxXmlSerializer).Assembly, typeof(XmlSerializer).Assembly, typeof(E2eXmlContext).Assembly })
    Console.Error.WriteLine($"{asm.GetName().Name} {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(asm.Location)))}");

var options = new XmlSerializerOptions(E2eXmlContext.Default.Options) { TypeInfoResolver = null };
if (args[0] == "control") options.MaxCharactersInDocument = long.MaxValue;
var context = new E2eXmlContext(options);
if (E2eXmlContext.Default.Options.MaxCharactersInDocument != 16777216 ||
    context.Options.MaxCharactersInDocument != options.MaxCharactersInDocument) throw new InvalidDataException();

// Obtain the original benchmark fixture before the measured loop.
const string ns = "http://tempuri.org/";
var fixtureAssembly = typeof(E2eXmlContext).Assembly;
const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
var fixtures = fixtureAssembly.GetType("System.Text.Xml.IntegrationBenchmarks.E2eFixtures", true);
var host = fixtureAssembly.GetType("System.Text.Xml.IntegrationBenchmarks.CoreWcfBenchmarks", true);
var order = (E2eOrderDto)fixtures.GetProperty("Order256", flags).GetValue(null);
var wire = (byte[])host.GetMethod("BuildOrderSoapEnvelope", flags).Invoke(null, [order]);
if (wire.Length != 38628 || order.Lines.Count != 256) throw new InvalidDataException();
var root = XElement.Parse(Encoding.UTF8.GetString(wire)).Descendants(XName.Get("order", ns)).Single();
if (root.DescendantsAndSelf().Attributes().Any()) throw new InvalidDataException();
var numbers = root.Descendants().Where(e => e.Name.LocalName is "OrderId" or "Quantity").Select(e => e.Value).ToArray();
var money = root.Descendants().Where(e => e.Name.LocalName is "Total" or "UnitPrice").Select(e => e.Value).ToArray();
if (numbers.Length != 257 || money.Length != 257) throw new InvalidDataException();
var expectations = numbers.Select(XmlConvert.ToInt32).ToArray();
var prices = money.Select(XmlConvert.ToDecimal).ToArray();
var adapter = new XmlDictionaryCoreXmlReader();
Run("order-256", wire, () =>
{
    using var input = XmlDictionaryReader.CreateTextReader(wire, XmlDictionaryReaderQuotas.Max);
    if (!input.ReadToDescendant("order", ns)) throw new InvalidDataException();
    var result = (E2eSoapOrderDto)StxXmlSerializer.DeserializePart(input, typeof(E2eSoapOrderDto),
        "order", ns, context, isRequest: true);
    if (input.NodeType != XmlNodeType.EndElement || input.LocalName != "EchoOrder" ||
        result.Lines.Count != 256 || result.OrderId != order.OrderId || result.Total != order.Total)
        throw new InvalidDataException();
    for (int i = 0; i < result.Lines.Count; i++)
        if (result.Lines[i].Quantity != order.Lines[i].Quantity || result.Lines[i].UnitPrice != order.Lines[i].UnitPrice)
            throw new InvalidDataException();
});
foreach (bool ints in new[]{true,false})
{
    byte[] data = Encoding.UTF8.GetBytes("<r>" + string.Concat((ints ? numbers : money).Select(t => "<v>" + t + "</v>")) + "</r>");
    Run(ints ? "integers" : "decimals", data, () =>
    {
        using var input = XmlDictionaryReader.CreateTextReader(data, XmlDictionaryReaderQuotas.Max);
        input.MoveToContent();
        adapter.Reset(input, null, null, options);
        if (!adapter.Read()) throw new InvalidDataException();
        for (int i = 0; i < 257; i++)
            if (ints ? adapter.ReadElementContentAsInt() != expectations[i] :
                adapter.ReadElementContentAsDecimal() != prices[i]) throw new InvalidDataException();
        if (adapter.Read() || !adapter.EOF || !input.EOF) throw new InvalidDataException();
        adapter.Detach();
    });
}

void Run(string key, byte[] data, Action read)
{
    const int N = 1024;
    for (int i = 0; i < 512; i++) read();
    var fields = $"{Environment.Version},{args[0]},{key},{options.MaxCharactersInDocument},{data.Length},{Convert.ToHexString(SHA256.HashData(data))}";
    for (int pass = 0; pass < 3; pass++)
    {
        GC.Collect(2, GCCollectionMode.Forced, true, true);
        GC.WaitForPendingFinalizers();
        long time = Stopwatch.GetTimestamp();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < N; i++) read();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        var elapsed = Stopwatch.GetElapsedTime(time);
        Console.WriteLine($"{fields},{pass},{N},{(double)allocated/N:F4},{elapsed.TotalMicroseconds/N:F4}");
    }
}
