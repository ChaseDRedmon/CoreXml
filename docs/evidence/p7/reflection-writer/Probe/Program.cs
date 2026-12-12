using System.Diagnostics;
using System.Globalization;
using System.IO.Pipelines;
using System.Runtime;
using System.Security.Cryptography;
using System.Text.Xml;
using System.Text.Xml.Healthcare.Contracts.Fhir;
using System.Text.Xml.Serialization;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (args.Length != 2 || args[1] is not ("forward" or "reverse") || GCSettings.IsServerGC ||
    Environment.ProcessorCount != 1) throw new ArgumentException("Expected revision, order and one workstation processor.");

// Fail before warm-up if a stale or externally resolved binary was loaded.
foreach (var assembly in new[] { typeof(XmlSerializer).Assembly, typeof(FhirDirectoryFixtures).Assembly })
{
    var path = Path.Combine(AppContext.BaseDirectory, assembly.GetName().Name + ".dll");
    if (assembly.Location != path) throw new InvalidOperationException(assembly.Location);
    string digest = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    string expected = Environment.GetEnvironmentVariable(assembly == typeof(XmlSerializer).Assembly
        ? "STX_EXPECT_CORE" : "STX_EXPECT_CONTRACTS") ?? throw new InvalidOperationException("Missing expected hash.");
    if (!digest.Equals(expected, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException(path);
}

var cases = new (string Name, object Value, int Iterations)[]
{
    ("optional", new OptionalPacket { Items = Enumerable.Range(0, 1024).Select(_ => new OptionalItem()).ToArray() }, 192),
    ("required", new RequiredPacket { Items = Enumerable.Range(0, 1024).Select(_ => new RequiredItem()).ToArray() }, 192),
    ("directory-50", FhirDirectoryFixtures.CreateDirectoryBundle(50), 64),
    ("directory-500", FhirDirectoryFixtures.CreateDirectoryBundle(500), 12),
};
Console.WriteLine("revision,runtime,order,case,writer,plan,wire,sha256,requests,b_op,us_op,gen0,gen1,gen2");
if (args[1] is "reverse") Array.Reverse(cases);
foreach (var (name, value, count) in cases)
{
    Type type = value.GetType();
    var reference = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull, UseXsiTypeDiscriminator = true };
    byte[] expected = XmlSerializer.SerializeToUtf8Bytes(value, type, reference);
    string hash = Convert.ToHexString(SHA256.HashData(expected));
    foreach (string route in new[] { "stream", "bytes", "async", "pipe" })
    {
        foreach (bool general in args[1] is "forward" ? new[] { true, false } : new[] { false, true })
        {
            // These graphs have no derived-type contracts. Turning on discriminator
            // support disables the reflection plans without changing their XML.
            var options = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull, UseXsiTypeDiscriminator = general };
            using var target = new MemoryStream(expected.Length);
            var writer = PipeWriter.Create(target, new StreamPipeWriterOptions(leaveOpen: true));
            async Task Write(int iterations)
            {
                for (int i = 0; i < iterations; i++)
                {
                    target.SetLength(0);
                    switch (route)
                    {
                        case "stream":
                            XmlSerializer.Serialize(target, value, type, options);
                            break;
                        case "bytes":
                            byte[] xml = XmlSerializer.SerializeToUtf8Bytes(value, type, options);
                            if (xml.Length != expected.Length) throw new InvalidDataException(name);
                            if (i + 1 == iterations && !expected.AsSpan().SequenceEqual(xml)) throw new InvalidDataException(name);
                            continue;
                        case "async":
                            await XmlSerializer.SerializeAsync(target, value, type, options);
                            break;
                        case "pipe":
                            await XmlSerializer.SerializeAsync(writer, value, type, options);
                            break;
                        default: throw new ArgumentOutOfRangeException();
                    }
                    if (target.Length != expected.Length) throw new InvalidDataException($"{name} {route} {general} {target.Length} vs {expected.Length}");
                }
            }
            void Check()
            {
                if (route != "bytes" && !expected.AsSpan().SequenceEqual(target.GetBuffer().AsSpan(0, (int)target.Length)))
                    throw new InvalidDataException($"{name} {route} {general} changed the XML bytes");
            }

            await Write(Math.Max(10, count / 2));
            Check();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
            long start = GC.GetTotalAllocatedBytes(true);
            long timestamp = Stopwatch.GetTimestamp();
            await Write(count);
            double elapsed = Stopwatch.GetElapsedTime(timestamp).TotalMicroseconds;
            long bytes = GC.GetTotalAllocatedBytes(true) - start;
            int d0 = GC.CollectionCount(0) - g0, d1 = GC.CollectionCount(1) - g1, d2 = GC.CollectionCount(2) - g2;
            Check();
            await writer.CompleteAsync();
            string selection = general ? "general" : "default";
            Console.WriteLine($"{args[0]},{Environment.Version},{args[1]},{name},{route},{selection},{expected.Length},{hash},{count},{(double)bytes / count:F2},{elapsed / count:F3},{d0},{d1},{d2}");
        }
    }
}

[XmlRoot("packet")]
public sealed class OptionalPacket
{
    [XmlElement("leaf", IsUnwrapped = true)]
    public OptionalItem[] Items { get; set; } = [];
}

[XmlRoot("packet")]
public sealed class RequiredPacket
{
    [XmlElement("leaf", IsUnwrapped = true)]
    public RequiredItem[] Items { get; set; } = [];
}

public sealed class OptionalItem
{
    [XmlAttribute("url")]
    public string Url { get; set; } = "urn:test";
}

public sealed class RequiredItem
{
    [XmlAttribute("url"), XmlRequired]
    public string Url { get; set; } = "urn:test";
}
