using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Xml;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
int count = int.Parse(args[0], CultureInfo.InvariantCulture);
bool resume = args[1] == "resume";
string xml = "<r" + string.Concat(Enumerable.Range(0, count).Select(i => $" fieldKey{i}='v'")) + "/>";
byte[] wire = Encoding.UTF8.GetBytes(xml);
var state = new Utf8XmlReaderState(new Utf8XmlReaderOptions { MaxAttributes = count });
var path = typeof(Utf8XmlReader).Assembly.Location;
Console.Error.WriteLine($"{Environment.Version} {count} {args[1]} {Environment.ProcessorCount} " +
    $"{Convert.ToHexString(SHA256.HashData(wire))} {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))}");
int batchSize = count switch { <= 24 => 8192, <= 64 => 4096, <= 256 => 512, <= 1024 => 32, _ => 3 };
for (int i = 0; i < 2; i++) Check(wire, state, count, resume, batchSize);
for (int sample = 0; sample < 7; sample++)
{
    int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
    long before = GC.GetAllocatedBytesForCurrentThread();
    long start = Stopwatch.GetTimestamp();
    Check(wire, state, count, resume, batchSize);
    long elapsed = Stopwatch.GetTimestamp() - start;
    long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
    Console.WriteLine($"{Environment.Version},{count},{args[1]},{wire.Length},{sample},{batchSize}," +
        $"{elapsed * 1e6 / Stopwatch.Frequency / batchSize:F3},{allocated / (double)batchSize:F2}," +
        $"{GC.CollectionCount(0) - g0},{GC.CollectionCount(1) - g1},{GC.CollectionCount(2) - g2}");
}

static void Check(byte[] xml, in Utf8XmlReaderState state, int count, bool resume, int iterations)
{
    for (int i = 0; i < iterations; i++)
    {
        var reader = new Utf8XmlReader(xml, state: state);
        int attributes = 0;
        int consumed = 0;
        while (reader.Read())
        {
            if (reader.TokenType != XmlTokenType.Attribute) continue;
            attributes++;
            if (resume && attributes == count / 2)
            {
                consumed = checked((int)reader.BytesConsumed);
                reader = new Utf8XmlReader(xml.AsSpan(consumed), state: reader.CurrentState);
            }
        }
        if (attributes != count || consumed + reader.BytesConsumed != xml.Length)
            throw new InvalidDataException("Wrong attribute count or bytes consumed.");
    }
}
