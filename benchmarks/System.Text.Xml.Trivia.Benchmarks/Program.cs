using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Trivia;
using System.Xml.Linq;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;
using SystemXmlDocument = System.Xml.XmlDocument;

if (args is ["--verify"])
{
    RunVerify();
    return 0;
}

if (args is ["--run"])
{
    RunQuickReport();
    return 0;
}

if (args is ["--bdn", .. var bdnArgs])
{
    BenchmarkSwitcher.FromAssembly(typeof(TriviaPatchBench).Assembly).Run(bdnArgs);
    return 0;
}

BenchmarkSwitcher.FromAssembly(typeof(TriviaPatchBench).Assembly).Run(args);
return 0;

static void RunVerify()
{
    foreach (string profile in PayloadFactory.Profiles)
    {
        foreach (int targetBytes in PayloadFactory.Sizes)
        {
            byte[] payload = PayloadFactory.Build(profile, targetBytes);
            VerifyCase(profile, payload);
        }
    }
}

static void VerifyCase(string profile, byte[] payload)
{
    // Untouched round-trip check
    XmlTriviaDocument triviaDoc = XmlTriviaDocument.Parse(payload);
    byte[] triviaRoundTrip = triviaDoc.ToUtf8Bytes();
    if (!triviaRoundTrip.AsSpan().SequenceEqual(payload))
    {
        throw new InvalidOperationException($"Trivia round-trip byte mismatch for {profile} ({payload.Length} B).");
    }

    // Single-attr version bump check
    byte[] triviaPatched = TriviaOperations.BumpVersion(payload, "9.9.9-patched");
    byte[] xdocPatched = XDocOperations.BumpVersion(payload, "9.9.9-patched");
    byte[] domPatched = XmlDomOperations.BumpVersion(payload, "9.9.9-patched");

    string tVal = ReadTargetVersion(triviaPatched);
    string xVal = ReadTargetVersion(xdocPatched);
    string dVal = ReadTargetVersion(domPatched);

    if (!string.Equals(tVal, "9.9.9-patched", StringComparison.Ordinal)
        || !string.Equals(xVal, "9.9.9-patched", StringComparison.Ordinal)
        || !string.Equals(dVal, "9.9.9-patched", StringComparison.Ordinal))
    {
        throw new InvalidOperationException($"Version bump mismatch for {profile}: trivia={tVal}, xdoc={xVal}, dom={dVal}");
    }

    Console.WriteLine(string.Create(
        CultureInfo.InvariantCulture,
        $"OK verify {profile,-6} size={payload.Length,7} B  triviaPatched={triviaPatched.Length,7} B  xdocPatched={xdocPatched.Length,7} B  domPatched={domPatched.Length,7} B"));
}

static string ReadTargetVersion(byte[] xmlBytes)
{
    XmlTriviaDocument doc = XmlTriviaDocument.Parse(xmlBytes);
    XmlTriviaElement? target = PayloadFactory.FindBumpTarget(doc);
    return target?.GetAttribute("version")?.DecodedValue
        ?? target?.GetAttribute("Version")?.DecodedValue
        ?? throw new InvalidOperationException("Target version attribute not found.");
}

static void RunQuickReport()
{
    Console.WriteLine("| Profile | Size | Operation | ops/s | MiB/s | p50 (ms) | p95 (ms) | B/op | Gen0/1/2 | Peak RSS (MiB) |");
    Console.WriteLine("|---|---:|---|---:|---:|---:|---:|---:|---|---:|");

    foreach (string profile in PayloadFactory.Profiles)
    {
        foreach (int targetBytes in PayloadFactory.Sizes)
        {
            byte[] payload = PayloadFactory.Build(profile, targetBytes);
            int iterations = targetBytes switch
            {
                <= 4 * 1024 => 400,
                <= 512 * 1024 => 30,
                _ => 8,
            };

            ReportRow(profile, payload.Length, "Trivia.RoundTrip", payload, iterations, static p => TriviaOperations.RoundTrip(p));
            ReportRow(profile, payload.Length, "XDoc.RoundTrip", payload, iterations, static p => XDocOperations.RoundTrip(p));
            ReportRow(profile, payload.Length, "XmlDoc.RoundTrip", payload, iterations, static p => XmlDomOperations.RoundTrip(p));
            ReportRow(profile, payload.Length, "Trivia.PatchAttr", payload, iterations, static p => TriviaOperations.BumpVersion(p, "9.9.9").Length);
            ReportRow(profile, payload.Length, "XDoc.PatchAttr", payload, iterations, static p => XDocOperations.BumpVersion(p, "9.9.9").Length);
            ReportRow(profile, payload.Length, "XmlDoc.PatchAttr", payload, iterations, static p => XmlDomOperations.BumpVersion(p, "9.9.9").Length);
        }
    }
}

static void ReportRow(string profile, int sizeBytes, string op, byte[] payload, int iterations, Func<byte[], int> action)
{
    // Warmup
    _ = action(payload);
    _ = action(payload);

    GC.Collect();
    GC.WaitForPendingFinalizers();
    GC.Collect();

    long allocBefore = GC.GetAllocatedBytesForCurrentThread();
    int g0Before = GC.CollectionCount(0);
    int g1Before = GC.CollectionCount(1);
    int g2Before = GC.CollectionCount(2);

    var samplesMs = new double[iterations];
    long totalTicks = 0;
    for (int i = 0; i < iterations; i++)
    {
        long t0 = Stopwatch.GetTimestamp();
        _ = action(payload);
        long dt = Stopwatch.GetTimestamp() - t0;
        totalTicks += dt;
        samplesMs[i] = dt * 1000.0 / Stopwatch.Frequency;
    }

    long allocAfter = GC.GetAllocatedBytesForCurrentThread();
    int g0 = GC.CollectionCount(0) - g0Before;
    int g1 = GC.CollectionCount(1) - g1Before;
    int g2 = GC.CollectionCount(2) - g2Before;

    Array.Sort(samplesMs);
    double totalSec = (double)totalTicks / Stopwatch.Frequency;
    double opsPerSec = iterations / Math.Max(totalSec, 1e-9);
    double mibPerSec = (sizeBytes * (double)iterations / (1024.0 * 1024.0)) / Math.Max(totalSec, 1e-9);
    double p50 = samplesMs[iterations / 2];
    double p95 = samplesMs[Math.Min(iterations - 1, (int)(iterations * 0.95))];
    double bytesPerOp = (double)(allocAfter - allocBefore) / iterations;
    double rssMib = Environment.WorkingSet / (1024.0 * 1024.0);

    string sizeLabel = sizeBytes >= 1024 * 1024
        ? string.Create(CultureInfo.InvariantCulture, $"{sizeBytes / (1024.0 * 1024.0):F2} MiB")
        : string.Create(CultureInfo.InvariantCulture, $"{sizeBytes / 1024.0:F1} KiB");

    Console.WriteLine(string.Create(
        CultureInfo.InvariantCulture,
        $"| {profile} | {sizeLabel} | {op} | {opsPerSec:F1} | {mibPerSec:F1} | {p50:F3} | {p95:F3} | {bytesPerOp:F0} | {g0}/{g1}/{g2} | {rssMib:F1} |"));
}

internal static class PayloadFactory
{
    internal static readonly string[] Profiles = ["csproj", "pom", "xliff"];
    internal static readonly int[] Sizes = [2 * 1024, 250 * 1024, 5 * 1024 * 1024];

    internal static byte[] Build(string profile, int targetBytes) => profile switch
    {
        "csproj" => BuildCsproj(targetBytes),
        "pom" => BuildPom(targetBytes),
        "xliff" => BuildXliff(targetBytes),
        _ => throw new ArgumentOutOfRangeException(nameof(profile)),
    };

    private static byte[] BuildCsproj(int targetBytes)
    {
        var sb = new StringBuilder(targetBytes + 512);
        sb.Append("<?xml version='1.0' encoding='utf-8'?>\r\n");
        sb.Append("<!-- Synthetic MSBuild project payload -->\r\n");
        sb.Append("<Project Sdk=\"Microsoft.NET.Sdk\">\r\n");
        sb.Append("  <PropertyGroup>\r\n");
        sb.Append("    <TargetFramework>net10.0</TargetFramework>\r\n");
        sb.Append("    <Nullable>enable</Nullable>\r\n");
        sb.Append("  </PropertyGroup>\r\n");
        sb.Append("  <ItemGroup>\r\n");
        int i = 0;
        while (sb.Length < targetBytes - 64)
        {
            sb.Append(CultureInfo.InvariantCulture, $"    <PackageReference Include=\"Contoso.Package{i}\" Version=\"1.{i % 10}.{i % 100}\" PrivateAssets=\"all\" />\r\n");
            i++;
        }

        sb.Append("  </ItemGroup>\r\n");
        sb.Append("</Project>\r\n");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    private static byte[] BuildPom(int targetBytes)
    {
        var sb = new StringBuilder(targetBytes + 512);
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n");
        sb.Append("<project xmlns=\"http://maven.apache.org/POM/4.0.0\">\n");
        sb.Append("  <modelVersion>4.0.0</modelVersion>\n");
        sb.Append("  <groupId>com.example</groupId>\n");
        sb.Append("  <artifactId>synthetic-app</artifactId>\n");
        sb.Append("  <dependencies>\n");
        int i = 0;
        while (sb.Length < targetBytes - 64)
        {
            sb.Append(CultureInfo.InvariantCulture, $"    <dependency id=\"dep-{i}\" version=\"2.{i % 10}.{i % 50}\"><groupId>org.example</groupId><artifactId>lib-{i}</artifactId></dependency>\n");
            i++;
        }

        sb.Append("  </dependencies>\n");
        sb.Append("</project>\n");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    private static byte[] BuildXliff(int targetBytes)
    {
        var sb = new StringBuilder(targetBytes + 512);
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n");
        sb.Append("<xliff version=\"1.2\" xmlns=\"urn:oasis:names:tc:xliff:document:1.2\">\n");
        sb.Append("  <file source-language=\"en\" target-language=\"fr\" datatype=\"plaintext\" original=\"messages\">\n");
        sb.Append("    <body>\n");
        int i = 0;
        while (sb.Length < targetBytes - 96)
        {
            sb.Append(CultureInfo.InvariantCulture, $"      <trans-unit id=\"u{i}\" version=\"1.{i % 9}.0\"><source>Hello &amp; welcome #{i}</source><target>Bonjour &amp; bienvenue #{i}</target></trans-unit>\n");
            i++;
        }

        sb.Append("    </body>\n");
        sb.Append("  </file>\n");
        sb.Append("</xliff>\n");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    internal static XmlTriviaElement? FindBumpTarget(XmlTriviaDocument doc) => doc.Root.Name switch
    {
        "Project" => doc.Root.Descendants("PackageReference").FirstOrDefault(),
        "project" => doc.Root.Descendants("dependency").FirstOrDefault(),
        "xliff" => doc.Root.Descendants("trans-unit").FirstOrDefault(),
        _ => null,
    };
}

internal static class TriviaOperations
{
    internal static int RoundTrip(byte[] payload)
    {
        XmlTriviaDocument doc = XmlTriviaDocument.Parse(payload);
        var writer = new ArrayBufferWriter<byte>(payload.Length);
        doc.Save(writer);
        return writer.WrittenCount;
    }

    internal static byte[] BumpVersion(byte[] payload, string newVersion)
    {
        XmlTriviaDocument doc = XmlTriviaDocument.Parse(payload);
        XmlTriviaElement target = PayloadFactory.FindBumpTarget(doc)!;
        XmlTriviaAttribute attr = target.GetAttribute("Version") ?? target.GetAttribute("version")!;
        return new XmlSpanPatcher(doc).ReplaceAttributeValue(attr, newVersion).ToUtf8Bytes();
    }
}

internal static class XDocOperations
{
    internal static int RoundTrip(byte[] payload)
    {
        using var input = new MemoryStream(payload, writable: false);
        XDocument doc = XDocument.Load(input, LoadOptions.PreserveWhitespace);
        using var output = new MemoryStream(payload.Length);
        doc.Save(output, SaveOptions.DisableFormatting);
        return (int)output.Length;
    }

    internal static byte[] BumpVersion(byte[] payload, string newVersion)
    {
        using var input = new MemoryStream(payload, writable: false);
        XDocument doc = XDocument.Load(input, LoadOptions.PreserveWhitespace);
        XElement? target = doc.Descendants().FirstOrDefault(static e => e.Name.LocalName is "PackageReference" or "dependency" or "trans-unit");
        XAttribute attr = target!.Attribute("Version") ?? target.Attribute("version")!;
        attr.Value = newVersion;
        using var output = new MemoryStream(payload.Length);
        doc.Save(output, SaveOptions.DisableFormatting);
        return output.ToArray();
    }
}

internal static class XmlDomOperations
{
    internal static int RoundTrip(byte[] payload)
    {
        using var input = new MemoryStream(payload, writable: false);
        var doc = new SystemXmlDocument { PreserveWhitespace = true };
        doc.Load(input);
        using var output = new MemoryStream(payload.Length);
        doc.Save(output);
        return (int)output.Length;
    }

    internal static byte[] BumpVersion(byte[] payload, string newVersion)
    {
        using var input = new MemoryStream(payload, writable: false);
        var doc = new SystemXmlDocument { PreserveWhitespace = true };
        doc.Load(input);
        System.Xml.XmlElement? target = doc.GetElementsByTagName("PackageReference").Cast<System.Xml.XmlElement>().FirstOrDefault()
            ?? doc.GetElementsByTagName("dependency").Cast<System.Xml.XmlElement>().FirstOrDefault()
            ?? doc.GetElementsByTagName("trans-unit").Cast<System.Xml.XmlElement>().FirstOrDefault();
        if (target!.HasAttribute("Version"))
        {
            target.SetAttribute("Version", newVersion);
        }
        else
        {
            target.SetAttribute("version", newVersion);
        }

        using var output = new MemoryStream(payload.Length);
        doc.Save(output);
        return output.ToArray();
    }
}

[MemoryDiagnoser]
public class TriviaPatchBench
{
    private byte[] _payload = [];

    [Params("csproj", "pom", "xliff")]
    public string Profile { get; set; } = "csproj";

    [Params(2 * 1024, 250 * 1024, 5 * 1024 * 1024)]
    public int SizeBytes { get; set; } = 2 * 1024;

    [GlobalSetup]
    public void Setup() => _payload = PayloadFactory.Build(Profile, SizeBytes);

    [Benchmark(Baseline = true)]
    public int Trivia_PatchAttr() => TriviaOperations.BumpVersion(_payload, "9.9.9").Length;

    [Benchmark]
    public int XDocument_PatchAttr() => XDocOperations.BumpVersion(_payload, "9.9.9").Length;

    [Benchmark]
    public int XmlDocument_PatchAttr() => XmlDomOperations.BumpVersion(_payload, "9.9.9").Length;

    [Benchmark]
    public int Trivia_RoundTrip() => TriviaOperations.RoundTrip(_payload);

    [Benchmark]
    public int XDocument_RoundTrip() => XDocOperations.RoundTrip(_payload);

    [Benchmark]
    public int XmlDocument_RoundTrip() => XmlDomOperations.RoundTrip(_payload);
}
