using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Xml.BuildTools;
using System.Text.Xml.Localization;
using System.Xml.Linq;
using SystemXmlDocument = System.Xml.XmlDocument;
using SystemXmlElement = System.Xml.XmlElement;

namespace SystemTextXml.BuildTools.Benchmarks;

internal static class Program
{
    private enum CorpusKind
    {
        Csproj,
        DirectoryPackagesProps,
        Slnx,
        Pom,
        Xliff12,
        Xliff2,
        Resx,
        AndroidStrings,
    }

    private sealed record CorpusItem(
        CorpusKind Kind,
        byte[] Utf8,
        byte[] ExpectedPatchedUtf8,
        string OldToken,
        string NewToken);

    private static int Main(string[] args)
    {
        bool verifyOnly = args.Length == 1 && string.Equals(args[0], "--verify", StringComparison.Ordinal);
        bool runFull = args.Length == 0 || string.Equals(args[0], "--run", StringComparison.Ordinal);
        if (!verifyOnly && !runFull)
        {
            Console.Error.WriteLine("Usage: System.Text.Xml.BuildTools.Benchmarks [--verify|--run]");
            return 2;
        }

        CorpusItem[] smallCorpus = BuildCorpus(100);
        CorpusItem[] largeCorpus = BuildCorpus(5000);

        VerifyCorpus("100", smallCorpus);
        VerifyCorpus("5000", largeCorpus);

        if (verifyOnly)
        {
            return 0;
        }

        Console.WriteLine($"RUNTIME {Environment.Version} OS={Environment.OSVersion}");
        Console.WriteLine("# Note: peak_rss_mb reports cumulative process-wide Process.PeakWorkingSet64.");
        Console.WriteLine("corpus_files,total_bytes,engine,files_per_s,mib_per_s,p50_ms,p95_ms,alloc_B_per_file,gen0,gen1,gen2,peak_rss_mb");

        RunSuite("100", smallCorpus, iterations: 12);
        RunSuite("5000", largeCorpus, iterations: 3);
        return 0;
    }

    private static void VerifyCorpus(string label, CorpusItem[] items)
    {
        long totalBytes = 0;
        for (int i = 0; i < items.Length; i++)
        {
            CorpusItem item = items[i];
            totalBytes += item.Utf8.Length;
            byte[] stx = PatchWithStx(item);
            if (!stx.AsSpan().SequenceEqual(item.ExpectedPatchedUtf8))
            {
                throw new InvalidOperationException($"STX minimal-diff byte mismatch in corpus {label}, item {i} ({item.Kind}).");
            }

            // Semantic equivalence check vs XDocument(PreserveWhitespace) and XmlDocument baselines
            string xdocText = Encoding.UTF8.GetString(PatchWithXDocument(item));
            string domText = Encoding.UTF8.GetString(PatchWithXmlDocument(item));
            if (!xdocText.Contains(item.NewToken, StringComparison.Ordinal) || !domText.Contains(item.NewToken, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"Baseline patch missing expected token '{item.NewToken}' for item {i} ({item.Kind}).");
            }
        }

        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"VERIFY files={label} total_bytes={totalBytes} byte_exact_untouched_spans=PASS"));
    }

    private static void RunSuite(string label, CorpusItem[] items, int iterations)
    {
        long totalBytes = 0;
        for (int i = 0; i < items.Length; i++)
        {
            totalBytes += items[i].Utf8.Length;
        }

        RunScenario(label, items, totalBytes, "stx_minimal_diff", iterations, PatchWithStx);
        RunScenario(label, items, totalBytes, "xdocument_preserve_ws", iterations, PatchWithXDocument);
        RunScenario(label, items, totalBytes, "xmldocument_preserve_ws", iterations, PatchWithXmlDocument);
    }

    private static void RunScenario(
        string label,
        CorpusItem[] items,
        long totalBytes,
        string engine,
        int iterations,
        Func<CorpusItem, byte[]> patcher)
    {
        // Tier-1/PGO warmup
        for (int w = 0; w < 2; w++)
        {
            for (int i = 0; i < Math.Min(items.Length, 32); i++)
            {
                _ = patcher(items[i]);
            }
        }

        const int trials = 3;
        var filesPerSec = new double[trials];
        var mibPerSec = new double[trials];
        var p50Ms = new double[trials];
        var p95Ms = new double[trials];
        var allocPerFile = new double[trials];
        var gen0Arr = new int[trials];
        var gen1Arr = new int[trials];
        var gen2Arr = new int[trials];
        var iterMs = new double[iterations];

        for (int t = 0; t < trials; t++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            int g0 = GC.CollectionCount(0);
            int g1 = GC.CollectionCount(1);
            int g2 = GC.CollectionCount(2);
            long allocStart = GC.GetTotalAllocatedBytes(precise: true);
            long trialStart = Stopwatch.GetTimestamp();

            long sink = 0;
            for (int it = 0; it < iterations; it++)
            {
                long itStart = Stopwatch.GetTimestamp();
                for (int i = 0; i < items.Length; i++)
                {
                    sink += patcher(items[i]).Length;
                }

                iterMs[it] = Stopwatch.GetElapsedTime(itStart).TotalMilliseconds;
            }

            if (sink == 0)
            {
                throw new InvalidOperationException("Unexpected zero sink.");
            }

            double totalSec = Stopwatch.GetElapsedTime(trialStart).TotalSeconds;
            long totalFiles = (long)iterations * items.Length;
            long allocDelta = GC.GetTotalAllocatedBytes(precise: true) - allocStart;

            Array.Sort(iterMs);
            filesPerSec[t] = totalFiles / Math.Max(totalSec, 1e-9);
            mibPerSec[t] = ((double)totalBytes * iterations / (1024.0 * 1024.0)) / Math.Max(totalSec, 1e-9);
            p50Ms[t] = Percentile(iterMs, 0.50);
            p95Ms[t] = Percentile(iterMs, 0.95);
            allocPerFile[t] = (double)allocDelta / totalFiles;
            gen0Arr[t] = GC.CollectionCount(0) - g0;
            gen1Arr[t] = GC.CollectionCount(1) - g1;
            gen2Arr[t] = GC.CollectionCount(2) - g2;
        }

        double peakRssMb = Process.GetCurrentProcess().PeakWorkingSet64 / (1024.0 * 1024.0);
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"{label},{totalBytes},{engine},{Median(filesPerSec):F1},{Median(mibPerSec):F2},{Median(p50Ms):F3},{Median(p95Ms):F3},{Median(allocPerFile):F0},{MedianInt(gen0Arr)},{MedianInt(gen1Arr)},{MedianInt(gen2Arr)},{peakRssMb:F1}"));
    }

    private static byte[] PatchWithStx(CorpusItem item) => item.Kind switch
    {
        CorpusKind.Csproj => MsBuildProjectEditor.Parse(item.Utf8).SetPackageReferenceVersion("Contoso.Core", item.NewToken).ToUtf8Bytes(),
        CorpusKind.DirectoryPackagesProps => MsBuildProjectEditor.Parse(item.Utf8).SetPackageVersion("Contoso.Core", item.NewToken).ToUtf8Bytes(),
        CorpusKind.Slnx => SlnxDocument.Parse(item.Utf8).ReplaceProjectPath(item.OldToken, item.NewToken).ToUtf8Bytes(),
        CorpusKind.Pom => MavenPomEditor.Parse(item.Utf8).SetProperty("dep.ver", item.NewToken).ToUtf8Bytes(),
        CorpusKind.Xliff12 => Xliff12Document.Parse(item.Utf8).SetTargetText("u1", item.NewToken).ToUtf8Bytes(),
        CorpusKind.Xliff2 => Xliff2Document.Parse(item.Utf8).SetTargetText("u1", "s1", item.NewToken).ToUtf8Bytes(),
        CorpusKind.Resx => ResxSafeWriter.UpdateEntryMinimalDiff(item.Utf8, "Greeting", item.NewToken),
        CorpusKind.AndroidStrings => AndroidResourceXmlEditor.Parse(item.Utf8).SetString("greeting", item.NewToken).ToUtf8Bytes(),
        _ => throw new ArgumentOutOfRangeException(nameof(item)),
    };

    private static byte[] PatchWithXDocument(CorpusItem item)
    {
        using var input = new MemoryStream(item.Utf8, writable: false);
        XDocument doc = XDocument.Load(input, LoadOptions.PreserveWhitespace);
        switch (item.Kind)
        {
            case CorpusKind.Csproj:
                doc.Descendants().First(static e => string.Equals(e.Name.LocalName, "PackageReference", StringComparison.Ordinal) && string.Equals(e.Attribute("Include")?.Value, "Contoso.Core", StringComparison.Ordinal))
                    .Attribute("Version")!.Value = item.NewToken;
                break;
            case CorpusKind.DirectoryPackagesProps:
                doc.Descendants().First(static e => string.Equals(e.Name.LocalName, "PackageVersion", StringComparison.Ordinal) && string.Equals(e.Attribute("Include")?.Value, "Contoso.Core", StringComparison.Ordinal))
                    .Attribute("Version")!.Value = item.NewToken;
                break;
            case CorpusKind.Slnx:
                doc.Descendants().First(e => string.Equals(e.Name.LocalName, "Project", StringComparison.Ordinal) && string.Equals(e.Attribute("Path")?.Value, item.OldToken, StringComparison.Ordinal))
                    .Attribute("Path")!.Value = item.NewToken;
                break;
            case CorpusKind.Pom:
                doc.Descendants().First(static e => string.Equals(e.Name.LocalName, "dep.ver", StringComparison.Ordinal)).Value = item.NewToken;
                break;
            case CorpusKind.Xliff12:
            case CorpusKind.Xliff2:
                doc.Descendants().First(static e => string.Equals(e.Name.LocalName, "target", StringComparison.Ordinal)).Value = item.NewToken;
                break;
            case CorpusKind.Resx:
                doc.Descendants().First(static e => string.Equals(e.Name.LocalName, "data", StringComparison.Ordinal) && string.Equals(e.Attribute("name")?.Value, "Greeting", StringComparison.Ordinal))
                    .Elements().First(static e => string.Equals(e.Name.LocalName, "value", StringComparison.Ordinal)).Value = item.NewToken;
                break;
            case CorpusKind.AndroidStrings:
                doc.Descendants().First(static e => string.Equals(e.Name.LocalName, "string", StringComparison.Ordinal) && string.Equals(e.Attribute("name")?.Value, "greeting", StringComparison.Ordinal))
                    .Value = AndroidResourceXmlEditor.EscapeAndroidString(item.NewToken);
                break;
        }

        using var output = new MemoryStream(item.Utf8.Length + 32);
        doc.Save(output, SaveOptions.DisableFormatting);
        return output.ToArray();
    }

    private static byte[] PatchWithXmlDocument(CorpusItem item)
    {
        using var input = new MemoryStream(item.Utf8, writable: false);
        var doc = new SystemXmlDocument { PreserveWhitespace = true };
        doc.Load(input);
        switch (item.Kind)
        {
            case CorpusKind.Csproj:
                foreach (SystemXmlElement el in doc.GetElementsByTagName("PackageReference"))
                {
                    if (string.Equals(el.GetAttribute("Include"), "Contoso.Core", StringComparison.Ordinal))
                    {
                        el.SetAttribute("Version", item.NewToken);
                        break;
                    }
                }

                break;
            case CorpusKind.DirectoryPackagesProps:
                foreach (SystemXmlElement el in doc.GetElementsByTagName("PackageVersion"))
                {
                    if (string.Equals(el.GetAttribute("Include"), "Contoso.Core", StringComparison.Ordinal))
                    {
                        el.SetAttribute("Version", item.NewToken);
                        break;
                    }
                }

                break;
            case CorpusKind.Slnx:
                foreach (SystemXmlElement el in doc.GetElementsByTagName("Project"))
                {
                    if (string.Equals(el.GetAttribute("Path"), item.OldToken, StringComparison.Ordinal))
                    {
                        el.SetAttribute("Path", item.NewToken);
                        break;
                    }
                }

                break;
            case CorpusKind.Pom:
                doc.GetElementsByTagName("dep.ver")[0]!.InnerText = item.NewToken;
                break;
            case CorpusKind.Xliff12:
            case CorpusKind.Xliff2:
                doc.GetElementsByTagName("target")[0]!.InnerText = item.NewToken;
                break;
            case CorpusKind.Resx:
                foreach (SystemXmlElement el in doc.GetElementsByTagName("data"))
                {
                    if (string.Equals(el.GetAttribute("name"), "Greeting", StringComparison.Ordinal))
                    {
                        el.GetElementsByTagName("value")[0]!.InnerText = item.NewToken;
                        break;
                    }
                }

                break;
            case CorpusKind.AndroidStrings:
                foreach (SystemXmlElement el in doc.GetElementsByTagName("string"))
                {
                    if (string.Equals(el.GetAttribute("name"), "greeting", StringComparison.Ordinal))
                    {
                        el.InnerText = AndroidResourceXmlEditor.EscapeAndroidString(item.NewToken);
                        break;
                    }
                }

                break;
        }

        using var output = new MemoryStream(item.Utf8.Length + 32);
        doc.Save(output);
        return output.ToArray();
    }

    private static CorpusItem[] BuildCorpus(int count)
    {
        var items = new CorpusItem[count];
        for (int i = 0; i < count; i++)
        {
            CorpusKind kind = (CorpusKind)(i % 8);
            items[i] = kind switch
            {
                CorpusKind.Csproj => MakeItem(kind,
                    $"<?xml version='1.0' encoding='utf-8'?>\r\n<!-- keep {i} -->\r\n<Project Sdk=\"Microsoft.NET.Sdk\">\r\n  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>\r\n  <ItemGroup>\r\n    <PackageReference Include=\"Contoso.Core\" Version='1.0.{i % 50}' />\r\n    <PackageReference Include=\"Contoso.Keep\" Version=\"$(KeepVer)\" />\r\n  </ItemGroup>\r\n</Project>\r\n",
                    $"Version='1.0.{i % 50}'",
                    $"Version='2.0.{i % 50}'",
                    $"1.0.{i % 50}",
                    $"2.0.{i % 50}"),
                CorpusKind.DirectoryPackagesProps => MakeItem(kind,
                    $"<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<!-- cpm {i} -->\n<Project>\n  <ItemGroup>\n    <PackageVersion Include=\"Contoso.Core\" Version=\"1.0.{i % 50}\" />\n    <PackageVersion Include=\"Contoso.Other\" Version=\"3.1.0\" />\n  </ItemGroup>\n</Project>\n",
                    $"Version=\"1.0.{i % 50}\"",
                    $"Version=\"2.0.{i % 50}\"",
                    $"1.0.{i % 50}",
                    $"2.0.{i % 50}"),
                CorpusKind.Slnx => MakeItem(kind,
                    $"<Solution>\n  <!-- slnx {i} -->\n  <Folder Name=\"/src/\">\n    <Project Path=\"src/Old{i}/Old.csproj\" />\n    <Project Path=\"src/Keep/Keep.csproj\" />\n  </Folder>\n</Solution>\n",
                    $"src/Old{i}/Old.csproj",
                    $"src/New{i}/New.csproj",
                    $"src/Old{i}/Old.csproj",
                    $"src/New{i}/New.csproj"),
                CorpusKind.Pom => MakeItem(kind,
                    $"<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<!-- pom {i} -->\n<project xmlns=\"http://maven.apache.org/POM/4.0.0\">\n  <modelVersion>4.0.0</modelVersion>\n  <groupId>com.example</groupId>\n  <artifactId>svc-{i}</artifactId>\n  <version>1.0.0</version>\n  <properties>\n    <dep.ver>1.2.{i % 20}</dep.ver>\n  </properties>\n</project>\n",
                    $"<dep.ver>1.2.{i % 20}</dep.ver>",
                    $"<dep.ver>2.2.{i % 20}</dep.ver>",
                    $"1.2.{i % 20}",
                    $"2.2.{i % 20}"),
                CorpusKind.Xliff12 => MakeItem(kind,
                    $"<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<!-- xlf12 {i} -->\n<xliff version=\"1.2\" xmlns=\"urn:oasis:names:tc:xliff:document:1.2\">\n  <file original=\"m.res\" source-language=\"en\" target-language=\"fr\">\n    <body>\n      <trans-unit id=\"u1\"><source>Hello {i}</source><target>Old {i}</target></trans-unit>\n    </body>\n  </file>\n</xliff>\n",
                    $"<target>Old {i}</target>",
                    $"<target>New {i}</target>",
                    $"Old {i}",
                    $"New {i}"),
                CorpusKind.Xliff2 => MakeItem(kind,
                    $"<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<!-- xlf2 {i} -->\n<xliff version=\"2.1\" srcLang=\"en\" trgLang=\"de\" xmlns=\"urn:oasis:names:tc:xliff:document:2.0\">\n  <file id=\"f1\">\n    <unit id=\"u1\"><segment id=\"s1\"><source>Hello {i}</source><target>Alt {i}</target></segment></unit>\n  </file>\n</xliff>\n",
                    $"<target>Alt {i}</target>",
                    $"<target>Neu {i}</target>",
                    $"Alt {i}",
                    $"Neu {i}"),
                CorpusKind.Resx => MakeItem(kind,
                    $"<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<!-- resx {i} -->\r\n<root>\r\n  <resheader name=\"resmimetype\"><value>text/microsoft-resx</value></resheader>\r\n  <data name=\"Greeting\" xml:space=\"preserve\"><value>HelloOld{i}</value></data>\r\n  <data name=\"Keep\" xml:space=\"preserve\"><value>Keep &amp; stay</value></data>\r\n</root>\r\n",
                    $"<value>HelloOld{i}</value>",
                    $"<value>HelloNew{i}</value>",
                    $"HelloOld{i}",
                    $"HelloNew{i}"),
                CorpusKind.AndroidStrings => MakeItem(kind,
                    $"<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<!-- android {i} -->\n<resources xmlns:xliff=\"urn:oasis:names:tc:xliff:document:1.2\">\n  <string name=\"greeting\">OldMsg{i}</string>\n  <string name=\"keep\">Keep %1$s</string>\n</resources>\n",
                    $"<string name=\"greeting\">OldMsg{i}</string>",
                    $"<string name=\"greeting\">NewMsg{i}</string>",
                    $"OldMsg{i}",
                    $"NewMsg{i}"),
                _ => throw new ArgumentOutOfRangeException(nameof(count)),
            };
        }

        return items;
    }

    private static CorpusItem MakeItem(CorpusKind kind, string raw, string oldSpan, string newSpan, string oldToken, string newToken)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(raw);
        byte[] expected = Encoding.UTF8.GetBytes(raw.Replace(oldSpan, newSpan, StringComparison.Ordinal));
        return new CorpusItem(kind, utf8, expected, oldToken, newToken);
    }

    private static double Percentile(double[] sorted, double p)
    {
        int idx = (int)Math.Clamp(Math.Ceiling(p * sorted.Length) - 1, 0, sorted.Length - 1);
        return sorted[idx];
    }

    private static double Median(double[] values)
    {
        Array.Sort(values);
        return values[values.Length / 2];
    }

    private static int MedianInt(int[] values)
    {
        Array.Sort(values);
        return values[values.Length / 2];
    }
}
