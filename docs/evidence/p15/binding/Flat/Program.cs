using System.Reflection;
using System.Text;
using System.Text.Xml;

namespace SystemTextXml.Tests;

public sealed class S4SerializerRegressionTests
{
    public sealed class FlatEmptyRoot { public int X { get; set; } }
    public sealed class NonFlatRoot { public int X { get; set; } public FlatEmptyRoot? Child { get; set; } }

    public static void Main()
    {
        var flat = new FlatEmptyRoot();
        var nonFlat = new NonFlatRoot();
        Console.WriteLine("runtime,options,order,iteration,flat,nested,delta");
        foreach (bool forceGeneral in new[] { false, true })
        foreach (bool flip in new[] { false, true })
        {
            var opts = new XmlSerializerOptions { IgnoreReferenceCycles = forceGeneral };
            opts.MakeReadOnly();
            long[] f = new long[65], n = new long[65];
            for (int i = 0; i < 65; i++)
            {
                if (!flip) f[i] = Measure(flat, opts);
                n[i] = Measure(nonFlat, opts);
                if (flip) f[i] = Measure(flat, opts);
            }
            Describe(flat, opts);
            Describe(nonFlat, opts);
            for (int i = 0; i < f.Length; i++)
                Console.WriteLine($"{Environment.Version},{(forceGeneral ? "general" : "default")},{(flip ? "nested" : "flat")},{i},{f[i]},{n[i]},{n[i]-f[i]}");
        }
    }

    static long Measure<T>(T value, XmlSerializerOptions opts)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        var bytes = XmlSerializer.SerializeToUtf8Bytes(value, opts);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        GC.KeepAlive(bytes);
        return allocated;
    }

    static void Describe<T>(T value, XmlSerializerOptions opts)
    {
        var info = opts.GetTypeInfo(typeof(T));
        object? Get(string name) => info.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(info);
        Console.Error.WriteLine($"{typeof(T).Name} track={Get("HasNonScalarElement")} plan={Get("FastWritePlan")?.GetType()} {Encoding.UTF8.GetString(XmlSerializer.SerializeToUtf8Bytes(value, opts))}");
    }
}
