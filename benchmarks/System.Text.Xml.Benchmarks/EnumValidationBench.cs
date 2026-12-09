using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using System.Security.Cryptography;
using System.Text;
using Serializer = System.Text.Xml.XmlSerializer;

namespace P4Performance;

// #365 item 4 gate: per-operation cost of the stock-aligned enum wire codec in Scalar
// (FormatEnum/ParseEnum re-parse member names per call, no cache yet). The question is what
// strictness costs versus the pre-#369 lenient codec (Enum.Parse / Enum.Format "G"), measured
// as candidate-vs-base cross-tree runs of this same file under the repo BDN discipline.
//
// Wire-shape note: for flag combinations the base tree emits Enum.Format "G" comma text and its
// reader accepts numeric/comma forms, while candidate emits space-separated names and rejects
// everything but member names. Each tree therefore round-trips ITS OWN canonical shape; the
// Ordinary* benchmarks below use an ordinary enum whose wire is byte-identical across trees
// (verified in setup), so their deltas are pure codec-cost comparisons on identical inputs.
[MemoryDiagnoser, GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
public class EnumValidationBench
{
    public enum Color { Red, Green, Blue }

    [Flags]
    public enum Perm { None = 0, Read = 1, Write = 2, Execute = 4 }

    public class Holder { public Color C { get; set; } public Perm P { get; set; } }
    public class OrdinaryHolder { public Color C { get; set; } }
    public class IntHolder { public int V { get; set; } }

    // Identical bytes on base and candidate trees (setup verifies the literal).
    private const string OrdinaryWire = "<OrdinaryHolder><C>Green</C></OrdinaryHolder>";
    private static readonly byte[] OrdinaryBytes = Encoding.UTF8.GetBytes(OrdinaryWire);

    private Holder _holder = null!;
    private OrdinaryHolder _ordinary = null!;
    private IntHolder _intControl = null!;

    [GlobalSetup]
    public void Setup()
    {
        _holder = new Holder { C = Color.Green, P = Perm.Read | Perm.Write };
        _ordinary = new OrdinaryHolder { C = Color.Green };
        _intControl = new IntHolder { V = 42 };

        string ordinaryOut = Serializer.Serialize(_ordinary);
        if (!string.Equals(ordinaryOut, OrdinaryWire, StringComparison.Ordinal))
            throw new InvalidOperationException($"Ordinary fixture wire drift: '{ordinaryOut}'");
        Holder roundTripped = Serializer.Deserialize<Holder>(Serializer.Serialize(_holder))!;
        if (roundTripped.C != _holder.C || roundTripped.P != _holder.P)
            throw new InvalidOperationException("Enum fixture round-trip mismatch.");
        Console.WriteLine($"BDN-PREFLIGHT model=EnumValidation ordinaryWire={Encoding.UTF8.GetByteCount(ordinaryOut)}B " +
            $"sha256={Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ordinaryOut)))} " +
            $"coreSha256={Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(Serializer).Assembly.Location)))}");
    }

    [Benchmark(Baseline = true), BenchmarkCategory("Write")]
    public string EnumWrite() => Serializer.Serialize(_holder);

    [Benchmark, BenchmarkCategory("Write")]
    public string OrdinaryWrite() => Serializer.Serialize(_ordinary);

    [Benchmark, BenchmarkCategory("Write")]
    public string IntControlWrite() => Serializer.Serialize(_intControl);

    [Benchmark(Baseline = true), BenchmarkCategory("Read")]
    public Color EnumRead() => Serializer.Deserialize<OrdinaryHolder>(OrdinaryWire)!.C;

    [Benchmark, BenchmarkCategory("Read")]
    public Color OrdinarySpanRead() => Serializer.Deserialize<OrdinaryHolder>(OrdinaryBytes.AsSpan())!.C;

    [Benchmark, BenchmarkCategory("Read")]
    public int IntControlRead() => Serializer.Deserialize<IntHolder>("<IntHolder><V>42</V></IntHolder>")!.V;
}