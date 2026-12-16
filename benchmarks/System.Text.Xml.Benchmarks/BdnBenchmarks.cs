using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Engines;
using BenchmarkDotNet.Exporters.Json;
using BenchmarkDotNet.Reports;
using BenchmarkDotNet.Running;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using NativeSerializer = System.Xml.Serialization.XmlSerializer;
using StxSerializer = System.Text.Xml.XmlSerializer;
using StxAttribute = System.Text.Xml.Serialization.XmlAttributeAttribute;
using NativeAttribute = System.Xml.Serialization.XmlAttributeAttribute;

namespace P4Performance;

internal static class BdnSuite
{
    private static readonly System.Text.Json.JsonSerializerOptions s_indentedJson = new() { WriteIndented = true };

    internal static int Run(string[] args)
    {
        if (!args.Contains("--filter", StringComparer.Ordinal))
            throw new ArgumentException("Use --bdn --filter <benchmark pattern> (or '*' for all cases).");
        var summaries = BenchmarkSwitcher.FromTypes([typeof(FlatBench), typeof(AttributeBench), typeof(NestedBench), typeof(NullableBench), typeof(LongTextBench), typeof(TextContentBench), typeof(AttributedTextContentBench), typeof(DefaultNamespaceBench), typeof(MixedNamespaceBench), typeof(BorrowedFlatBench), typeof(BorrowedNestedBench), typeof(NumericIndentBench), typeof(OmissionBench), typeof(AttributedOmissionBench), typeof(AsyncFlatWriteBench), typeof(AsyncLongTextWriteBench), typeof(AsyncScalarReadBench), typeof(NamespaceTokenBench), typeof(WideNumericBench), typeof(DictionaryBench), typeof(StringFlatBench), typeof(StringNestedBench), typeof(SuspendedAsyncFlatWriteBench), typeof(SuspendedAsyncScalarReadBench), typeof(NullableAttributeBench), typeof(IntegralWidthBench), typeof(InitRequiredBench), typeof(SuspendedAsyncFlatFlushWriteBench), typeof(DeferredAsyncScalarReadBench), typeof(SuspendedTokenWriteBench), typeof(SuspendedTokenReadBench), typeof(ScalarRootBench), typeof(CaseInsensitiveNestedBench), typeof(EnumValidationBench), typeof(WideAttributeBench), typeof(XmlDomBench)])
            .Run(args, DefaultConfig.Instance.AddExporter(JsonExporter.Full)).ToArray();
        if (summaries.Length == 0 || !summaries.All(s => !s.HasCriticalValidationErrors &&
            s.Reports.Any() && s.Reports.All(r => r.Success))) return 1;
        WriteThroughput(summaries);
        return 0;
    }

    private static void WriteThroughput(Summary[] summaries)
    {
        // This runs in the parent after BDN completes, never within a timed invocation.
        // ColdStart (including Dry) and Monitoring do not produce warm-throughput rates.
        var rows = (from summary in summaries
                    from report in summary.Reports
                    where report.BenchmarkCase.Job.Run.RunStrategy == RunStrategy.Throughput
                    let benchmark = report.BenchmarkCase
                    let observation = BdnThroughput.Observe(benchmark.Descriptor.WorkloadMethod.Name,
                        report.ResultStatistics?.Mean, benchmark.Descriptor.OperationsPerInvoke,
                        report.ExecuteResults.Select(result => (result.IsSuccess && result.ExitCode == 0, (IEnumerable<string>?)result.StandardOutput)))
                    select new
                    {
                        Summary = summary.Title, summary.LogFilePath,
                        Type = benchmark.Descriptor.Type.FullName, Method = benchmark.Descriptor.WorkloadMethod.Name,
                        Parameters = benchmark.Parameters.PrintInfo, Job = benchmark.Job.DisplayInfo,
                        observation.MeanNanoseconds, observation.Preflight, observation.Rate
                    }).ToArray();
        if (rows.Length == 0) return;
        Assembly parent = typeof(BdnSuite).Assembly;
        string path = Path.Combine(summaries[0].ResultsDirectoryPath, $"stx-throughput-{Guid.NewGuid():N}.json");
        using var output = new FileStream(path, FileMode.CreateNew);
        System.Text.Json.JsonSerializer.Serialize(output, new
        {
            Profile = "bdn-document-throughput-v1",
            ParentBenchmarkInformationalVersion = parent.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
            ParentBenchmarkSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(parent.Location))),
            Rows = rows
        }, s_indentedJson);
        Console.WriteLine($"BDN-THROUGHPUT: {path}");
    }

    internal static void Verify(string[] args)
    {
        if (args.Length != 0) throw new ArgumentException("--bdn-verify takes no additional arguments.");
        new FlatBench().Setup();
        new AttributeBench().Setup();
        foreach (int items in new[] { 3, 10, 256, 32768 }) new NestedBench { Items = items }.Setup();
        new NullableBench { Nil = false }.Setup();
        new NullableBench { Nil = true }.Setup();
        foreach (string shape in new[] { "Plain", "Escaped", "Unicode" }) new LongTextBench { Shape = shape }.Setup();
        foreach (int length in new[] { 80, 500 })
        {
            new TextContentBench { Length = length }.Setup();
            new AttributedTextContentBench { Length = length }.Setup();
        }
        new DefaultNamespaceBench().Setup();
        new MixedNamespaceBench().Setup();
        var borrowedFlat = new BorrowedFlatBench();
        borrowedFlat.Setup(); borrowedFlat.Cleanup();
        foreach (int items in new[] { 3, 10 })
        {
            var borrowedNested = new BorrowedNestedBench { Items = items };
            borrowedNested.Setup(); borrowedNested.Cleanup();
        }
        new NumericIndentBench { Indented = false }.Setup();
        new NumericIndentBench { Indented = true }.Setup();
        foreach (string shape in new[] { "AllNull", "Mixed", "Present" }) new OmissionBench { Shape = shape }.Setup();
        new AttributedOmissionBench { Nil = false }.Setup();
        new AttributedOmissionBench { Nil = true }.Setup();
        using (var flat = new AsyncFlatWriteBench()) flat.Setup().GetAwaiter().GetResult();
        using (var text = new AsyncLongTextWriteBench()) text.Setup().GetAwaiter().GetResult();
        foreach (int repetitions in new[] { 1, 2000 })
        {
            using var read = new AsyncScalarReadBench { Repetitions = repetitions };
            read.Setup().GetAwaiter().GetResult();
        }
        foreach (int items in new[] { 2, 160, 10000, 40000, 100000 }) new NamespaceTokenBench { Items = items }.Setup().GetAwaiter().GetResult();
        new WideNumericBench { Nil = false }.Setup();
        new WideNumericBench { Nil = true }.Setup();
        foreach (int entries in new[] { 4, 256, 4096 }) new DictionaryBench { Entries = entries }.Setup();
        new StringFlatBench().Setup();
        foreach (int items in new[] { 3, 10 }) new StringNestedBench { Items = items }.Setup();
        using (var write = new SuspendedAsyncFlatWriteBench()) write.Setup().GetAwaiter().GetResult();
        using (var read = new SuspendedAsyncScalarReadBench()) read.Setup().GetAwaiter().GetResult();
        new NullableAttributeBench { Nil = false }.Setup();
        new NullableAttributeBench { Nil = true }.Setup();
        new IntegralWidthBench().Setup();
        new InitRequiredBench().Setup();
        using (var flush = new SuspendedAsyncFlatFlushWriteBench()) flush.Setup().GetAwaiter().GetResult();
        using (var read = new DeferredAsyncScalarReadBench()) read.Setup().GetAwaiter().GetResult();
        using (var tokenWrite = new SuspendedTokenWriteBench()) tokenWrite.Setup().GetAwaiter().GetResult();
        using (var tokenRead = new SuspendedTokenReadBench()) tokenRead.Setup().GetAwaiter().GetResult();
        new ScalarRootBench().Setup();
        foreach (int items in new[] { 3, 256 }) new CaseInsensitiveNestedBench { Items = items }.Setup();
        new EnumValidationBench().Setup();
        foreach (int count in new[] { 24, 64, 256, 1024, 4096 }) new WideAttributeBench { Count = count }.Setup();
        foreach (int items in new[] { 1, 128 }) new XmlDomBench { Items = items }.Setup();
        Console.WriteLine("BDN-VERIFY: 65/65 fixture/carrier preflights passed (no timing measurements).");
    }
}

public abstract class SerializerBench<T> where T : class
{
    private T _sample = null!;
    private byte[] _wire = null!;
    private XmlSerializerOptions _reflection = null!;
    private DefaultContext _default = null!;
    private MetadataContext _metadata = null!;
    private NativeSerializer _native = null!;
    private System.Xml.Serialization.XmlSerializerNamespaces _namespaces = null!;
    private XmlWriterSettings _writerSettings = null!;

    protected abstract T Create();
    protected abstract string ExpectedXml { get; }
    protected virtual string ExpectedNativeXml => ExpectedXml;
    protected virtual string NativeDefaultNamespace => "";
    protected virtual bool IndentOutput => false;
    protected abstract void Check(T? value);

    internal void PrepareFixture(string? backend = null)
    {
        PrepareInput();
        PrepareBackend(backend);
    }

    internal void PrepareInput()
    {
        _sample = Create();
        _wire = new UTF8Encoding(false, true).GetBytes(ExpectedXml);
    }

    internal void PrepareBackend(string? backend, bool initializeWriter = true)
    {
        // Normal BDN and carrier preflights still prepare all routes. The retention
        // probe prepares only the selected backend to avoid unrelated cache roots.
        if (backend is null or "reflection")
        {
            _reflection = new() { TypeInfoResolver = ReflectionXmlTypeInfoResolver.Instance };
            if (IndentOutput)
            {
                _reflection.WriteIndented = true;
                _reflection.NewLine = "\n";
            }
        }
        if (backend is null or "default")
            _default = IndentOutput ? new DefaultContext(new XmlSerializerOptions { WriteIndented = true, NewLine = "\n" }) : new DefaultContext();
        if (backend is null or "metadata")
            _metadata = IndentOutput ? new MetadataContext(new XmlSerializerOptions { WriteIndented = true, NewLine = "\n" }) : new MetadataContext();
        if (backend is not (null or "native")) return;
        // BCL uses its genuine decoder/reader, not the nonshipping Core-to-framework bridge
        // used by the older string smoke probe. Match the exact string-array item mapping.
        if (typeof(T) == typeof(Order))
        {
            var overrides = new System.Xml.Serialization.XmlAttributeOverrides();
            var tags = new System.Xml.Serialization.XmlAttributes();
            tags.XmlArrayItems.Add(new System.Xml.Serialization.XmlArrayItemAttribute("Item", typeof(string)));
            overrides.Add(typeof(Order), nameof(Order.Tags), tags);
            _native = new NativeSerializer(typeof(T), overrides);
        }
        else _native = new NativeSerializer(typeof(T));
        if (!initializeWriter) return; // A cold native read needs no writer settings or namespaces.
        _namespaces = new();
        _namespaces.Add("", NativeDefaultNamespace);
        _writerSettings = new()
        {
            Encoding = new UTF8Encoding(false, true), OmitXmlDeclaration = true, Indent = false,
            CloseOutput = false, CheckCharacters = true, NewLineHandling = NewLineHandling.Entitize,
            ConformanceLevel = ConformanceLevel.Document
        };
        if (IndentOutput)
        {
            _writerSettings.Indent = true;
            _writerSettings.IndentChars = "  ";
            _writerSettings.NewLineChars = "\n";
        }
    }

    [GlobalSetup]
    public void Setup()
    {
        PrepareFixture();
        byte[] nativeWire = Encoding.UTF8.GetBytes(ExpectedNativeXml);
        if (!NativeWrite().AsSpan().SequenceEqual(nativeWire))
            throw new InvalidOperationException($"{typeof(T).Name}: native literal byte oracle mismatch.");
        foreach (var bytes in new[] { ReflectionWrite(), GeneratedDefaultWrite(), GeneratedMetadataWrite() })
            if (!bytes.AsSpan().SequenceEqual(_wire))
                throw new InvalidOperationException($"{typeof(T).Name}: literal byte oracle mismatch.");
        Check(NativeRead()); Check(ReflectionRead()); Check(GeneratedDefaultRead()); Check(GeneratedMetadataRead());

        var defaultInfo = _default.GetTypeInfo(typeof(T)) ?? throw new InvalidOperationException("Missing Default metadata.");
        var metadataInfo = _metadata.GetTypeInfo(typeof(T)) ?? throw new InvalidOperationException("Missing Metadata metadata.");
        var handler = typeof(XmlTypeInfo).GetProperty("SerializeHandler", BindingFlags.Instance | BindingFlags.NonPublic);
        if (handler?.GetValue(metadataInfo) is not null)
            throw new InvalidOperationException("Metadata mode unexpectedly exposes a direct writer.");
        string handlerStatus = handler is null ? "unavailable" : (handler.GetValue(defaultInfo) is not null).ToString();
        Console.WriteLine($"BDN-PREFLIGHT model={typeof(T).Name} bytes={_wire.Length} sha256={Convert.ToHexString(SHA256.HashData(_wire))} " +
            $"coreSha256={Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(StxSerializer).Assembly.Location)))} " +
            $"defaultWriteHandler={handlerStatus} nativeBytes={nativeWire.Length} nativeSha256={Convert.ToHexString(SHA256.HashData(nativeWire))} outputs=4/4 values=4/4");
    }

    // Borrowed benchmarks reuse this exact fixture/mapping without inheriting its owned-byte methods.
    internal byte[] Wire => _wire;
    internal byte[] NativeWire => Encoding.UTF8.GetBytes(ExpectedNativeXml);
    internal void CheckValue(T? value) => Check(value);
    internal void NativeStreamWrite(Stream stream)
    {
        using var writer = XmlWriter.Create(stream, _writerSettings);
        _native.Serialize(writer, _sample, _namespaces);
    }
    // String operations preserve the actual public string carrier, not UTF-8 transcoding.
    internal string NativeStringWrite()
    {
        using var output = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        using (var writer = XmlWriter.Create(output, _writerSettings))
            _native.Serialize(writer, _sample, _namespaces);
        return output.ToString();
    }
    internal string ReflectionStringWrite() => StxSerializer.Serialize(_sample, _reflection);
    internal string DefaultStringWrite() => StxSerializer.Serialize(_sample, _default);
    internal string MetadataStringWrite() => StxSerializer.Serialize(_sample, _metadata);
    internal T NativeStringRead(string xml, XmlReaderSettings settings)
    {
        using var input = new StringReader(xml);
        using var reader = XmlReader.Create(input, settings);
        var value = (T)_native.Deserialize(reader)!;
        if (!BclDocument.IsComplete(reader))
            throw new InvalidOperationException("Native string reader did not complete the document.");
        return value;
    }
    internal T ReflectionStringRead(string xml) => StxSerializer.Deserialize<T>(xml, _reflection)!;
    internal T DefaultStringRead(string xml) => StxSerializer.Deserialize<T>(xml, _default)!;
    internal T MetadataStringRead(string xml) => StxSerializer.Deserialize<T>(xml, _metadata)!;
    internal void ReflectionStreamWrite(Stream stream) => StxSerializer.Serialize(stream, _sample, _reflection);
    internal void DefaultStreamWrite(Stream stream) => StxSerializer.Serialize(stream, _sample, _default);
    internal void MetadataStreamWrite(Stream stream) => StxSerializer.Serialize(stream, _sample, _metadata);
    internal Task ReflectionStreamWriteAsync(Stream stream) => StxSerializer.SerializeAsync(stream, _sample, _reflection);
    internal Task DefaultStreamWriteAsync(Stream stream) => StxSerializer.SerializeAsync(stream, _sample, _default.Options);
    internal Task MetadataStreamWriteAsync(Stream stream) => StxSerializer.SerializeAsync(stream, _sample, _metadata.Options);
    internal T NativeStreamRead(Stream stream, XmlReaderSettings settings)
    {
        using var reader = XmlReader.Create(stream, settings);
        var value = (T)_native.Deserialize(reader)!;
        if (!BclDocument.IsComplete(reader))
            throw new InvalidOperationException("Native reader did not complete the document.");
        return value;
    }
    internal T ReflectionStreamRead(Stream stream) => StxSerializer.Deserialize<T>(stream, _reflection)!;
    internal T DefaultStreamRead(Stream stream) => StxSerializer.Deserialize<T>(stream, _default)!;
    internal T MetadataStreamRead(Stream stream) => StxSerializer.Deserialize<T>(stream, _metadata)!;

    [Benchmark(Baseline = true), BenchmarkCategory("Write")]
    public byte[] NativeWrite()
    {
        using var stream = new MemoryStream();
        using (var writer = XmlWriter.Create(stream, _writerSettings))
            _native.Serialize(writer, _sample, _namespaces);
        return stream.ToArray();
    }

    [Benchmark, BenchmarkCategory("Write")]
    public byte[] ReflectionWrite() => StxSerializer.SerializeToUtf8Bytes(_sample, _reflection);

    [Benchmark, BenchmarkCategory("Write")]
    public byte[] GeneratedDefaultWrite() => StxSerializer.SerializeToUtf8Bytes(_sample, _default);

    [Benchmark, BenchmarkCategory("Write")]
    public byte[] GeneratedMetadataWrite() => StxSerializer.SerializeToUtf8Bytes(_sample, _metadata);

    [Benchmark(Baseline = true), BenchmarkCategory("Read")]
    public T NativeRead()
    {
        using var stream = new MemoryStream(_wire, false);
#pragma warning disable CA5369 // Benchmark intentionally measures native System.Xml.Serialization.XmlSerializer.Deserialize(Stream).
        return (T)_native.Deserialize(stream)!;
#pragma warning restore CA5369
    }

    [Benchmark, BenchmarkCategory("Read")]
    public T ReflectionRead() => StxSerializer.Deserialize<T>(_wire.AsSpan(), _reflection)!;

    [Benchmark, BenchmarkCategory("Read")]
    public T GeneratedDefaultRead() => StxSerializer.Deserialize<T>(_wire.AsSpan(), _default)!;

    [Benchmark, BenchmarkCategory("Read")]
    public T GeneratedMetadataRead() => StxSerializer.Deserialize<T>(_wire.AsSpan(), _metadata)!;
}

[MemoryDiagnoser, GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
public class FlatBench : SerializerBench<Flat>
{
    protected override Flat Create() => new() { Id = 42, Name = "Ω & Co", Active = true };
    protected override string ExpectedXml => "<Flat><Id>42</Id><Name>Ω &amp; Co</Name><Active>true</Active></Flat>";
    protected override void Check(Flat? value)
    {
        if (value is null || (value.Id, value.Name, value.Active) != (42, "Ω & Co", true))
            throw new InvalidOperationException("Flat value oracle mismatch.");
    }
}

// Compare only complete, present-member documents, not native enforcement of XmlRequired.
[MemoryDiagnoser, GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
public class InitRequiredBench : SerializerBench<InitRequiredItem>
{
    protected override InitRequiredItem Create() => new() { Id = 42, Name = "Ω & Co", Active = true };
    protected override string ExpectedXml => "<InitRequiredItem><Id>42</Id><Name>Ω &amp; Co</Name><Active>true</Active></InitRequiredItem>";
    protected override void Check(InitRequiredItem? value)
    {
        if (value is null || (value.Id, value.Name, value.Active) != (42, "Ω & Co", true))
            throw new InvalidOperationException("Init/required value oracle mismatch.");
    }
}

public sealed class InitRequiredItem
{
    [XmlRequired] public int Id { get; init; }
    public string? Name { get; init; }
    public bool Active { get; set; }
}

[MemoryDiagnoser, GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
public class AttributeBench : SerializerBench<AttrItem>
{
    protected override AttrItem Create() => new() { Id = "a<b", Count = 3, Name = "W & D" };
    protected override string ExpectedXml => "<AttrItem Id=\"a&lt;b\" Count=\"3\"><Name>W &amp; D</Name></AttrItem>";
    protected override void Check(AttrItem? value)
    {
        if (value is null || (value.Id, value.Count, value.Name) != ("a<b", 3, "W & D"))
            throw new InvalidOperationException("Attribute value oracle mismatch.");
    }
}

[MemoryDiagnoser, GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory, BenchmarkLogicalGroupRule.ByParams)]
public class NestedBench : SerializerBench<Order>
{
    [Params(3, 10, 256, 32768)] public int Items { get; set; }

    private bool Large => Items is 256 or 32768;

    protected override Order Create()
    {
        var order = new Order
        {
            Id = 42, Name = "Order Co", Total = 123.45m, Weight = 1.5, Active = true,
            CreatedAt = new DateTime(2025, 1, 15, 10, 30, 0, DateTimeKind.Utc), Tags = ["alpha", "beta", "gamma"],
            Address = new() { Street = "1 Main St", City = "Springfield", Zip = "12345" }
        };
        for (int i = 1; i <= Items; i++)
            order.Items.Add(Large
                ? new() { Sku = i, Price = i + 0.5, Code = LargeCode(i) }
                : new() { Sku = i, Price = (double)(i * 10 - 0.01m), Code = ((char)('A' + i - 1)).ToString() });
        return order;
    }

    private const string FirstThree = "<Item><Sku>1</Sku><Price>9.99</Price><Code>A</Code></Item>" +
        "<Item><Sku>2</Sku><Price>19.99</Price><Code>B</Code></Item>" +
        "<Item><Sku>3</Sku><Price>29.99</Price><Code>C</Code></Item>";
    private const string LastSeven = "<Item><Sku>4</Sku><Price>39.99</Price><Code>D</Code></Item>" +
        "<Item><Sku>5</Sku><Price>49.99</Price><Code>E</Code></Item>" +
        "<Item><Sku>6</Sku><Price>59.99</Price><Code>F</Code></Item>" +
        "<Item><Sku>7</Sku><Price>69.99</Price><Code>G</Code></Item>" +
        "<Item><Sku>8</Sku><Price>79.99</Price><Code>H</Code></Item>" +
        "<Item><Sku>9</Sku><Price>89.99</Price><Code>I</Code></Item>" +
        "<Item><Sku>10</Sku><Price>99.99</Price><Code>J</Code></Item>";
    private static readonly (int Sku, double Price, string Code)[] ExpectedItems =
        [(1, 9.99, "A"), (2, 19.99, "B"), (3, 29.99, "C"), (4, 39.99, "D"), (5, 49.99, "E"),
         (6, 59.99, "F"), (7, 69.99, "G"), (8, 79.99, "H"), (9, 89.99, "I"), (10, 99.99, "J")];

    private static string LargeCode(int i) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"part-{i:D5}&Ω");

    private string LargeItemsXml()
    {
        var xml = new StringBuilder();
        for (int i = 1; i <= Items; i++)
            xml.Append(System.Globalization.CultureInfo.InvariantCulture,
                $"<Item><Sku>{i}</Sku><Price>{i}.5</Price><Code>part-{i:D5}&amp;Ω</Code></Item>");
        return xml.ToString();
    }

    protected override string ExpectedXml
    {
        get
        {
            string xml = "<Order><Id>42</Id><Name>Order Co</Name><Total>123.45</Total><Weight>1.5</Weight><Active>true</Active><CreatedAt>2025-01-15T10:30:00Z</CreatedAt><Tags><Item>alpha</Item><Item>beta</Item><Item>gamma</Item></Tags><Items>" +
                (Items switch { 3 => FirstThree, 10 => FirstThree + LastSeven, 256 or 32768 => LargeItemsXml(), _ => throw new InvalidOperationException("Unsupported item count.") }) +
                "</Items><Address><Street>1 Main St</Street><City>Springfield</City><Zip>12345</Zip></Address></Order>";
            if (Large)
            {
                var (length, hash) = Items == 256
                    ? (19814, "38F678680739ADD52851C2BCB43B319E0A95BACDF7FB558E9BBA6F448E2337EB")
                    : (2632314, "1ED3BF4A1465D0EDF36DBB59BD6C565551F4970885AC0F90C93EB2874D303A7A");
                byte[] bytes = Encoding.UTF8.GetBytes(xml);
                if (bytes.Length != length || !string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), hash, StringComparison.Ordinal))
                    throw new InvalidOperationException("Large nested fixture identity mismatch.");
            }
            return xml;
        }
    }

    protected override void Check(Order? value)
    {
        if (value is null || value.Id != 42 || !string.Equals(value.Name, "Order Co", StringComparison.Ordinal) || value.Total != 123.45m || value.Weight != 1.5 ||
            !value.Active || value.CreatedAt != new DateTime(2025, 1, 15, 10, 30, 0, DateTimeKind.Utc) || value.CreatedAt.Kind != DateTimeKind.Utc ||
            !value.Tags.SequenceEqual(new[] { "alpha", "beta", "gamma" }) || value.Items.Count != Items ||
            (value.Address.Street, value.Address.City, value.Address.Zip) != ("1 Main St", "Springfield", "12345"))
            throw new InvalidOperationException("Nested value oracle mismatch.");
        if (Large)
        {
            for (int i = 1; i <= Items; i++)
            {
                var item = value.Items[i - 1];
                if ((item.Sku, item.Price, item.Code) != (i, i + 0.5, LargeCode(i)))
                    throw new InvalidOperationException("Large nested item oracle mismatch.");
            }
        }
        else if (!value.Items.Select(item => (item.Sku, item.Price, item.Code)).SequenceEqual(ExpectedItems.Take(Items)))
            throw new InvalidOperationException("Nested item oracle mismatch.");
    }
}

public sealed class Flat
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public bool Active { get; set; }
}
public sealed class AttrItem
{
    [StxAttribute("Id"), NativeAttribute("Id")] public string Id { get; set; } = "";
    [StxAttribute("Count"), NativeAttribute("Count")] public int Count { get; set; }
    public string Name { get; set; } = "";
}
public class Order
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public decimal Total { get; set; }
    public double Weight { get; set; }
    public bool Active { get; set; }
    public DateTime CreatedAt { get; set; }
    public string[] Tags { get; set; } = [];
    public List<Item> Items { get; set; } = [];
    public Address Address { get; set; } = new();
}
public class Item
{
    public int Sku { get; set; }
    public double Price { get; set; }
    public string Code { get; set; } = "";
}
public class Address
{
    public string Street { get; set; } = "";
    public string City { get; set; } = "";
    public string Zip { get; set; } = "";
}

[MemoryDiagnoser, GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory, BenchmarkLogicalGroupRule.ByParams)]
public class NullableBench : SerializerBench<NullableItem>
{
    [Params(false, true)] public bool Nil { get; set; }
    protected override NullableItem Create() => new() { Number = Nil ? null : -7, Flag = Nil ? null : true };
    protected override string ExpectedXml => Nil
        ? "<NullableItem><Number xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" /><Flag xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" /></NullableItem>"
        : "<NullableItem><Number>-7</Number><Flag>true</Flag></NullableItem>";
    // Native uses its own prefix when no xsi alias is supplied. Preserve both exact literal wires.
    protected override string ExpectedNativeXml => Nil
        ? "<NullableItem><Number p2:nil=\"true\" xmlns:p2=\"http://www.w3.org/2001/XMLSchema-instance\" /><Flag p2:nil=\"true\" xmlns:p2=\"http://www.w3.org/2001/XMLSchema-instance\" /></NullableItem>"
        : "<NullableItem><Number>-7</Number><Flag>true</Flag></NullableItem>";
    protected override void Check(NullableItem? value)
    {
        if (value is null || value.Number != (Nil ? (int?)null : -7) || value.Flag != (Nil ? (bool?)null : true))
            throw new InvalidOperationException("Nullable value oracle mismatch.");
    }
}

public sealed class NullableItem
{
    public int? Number { get; set; }
    public bool? Flag { get; set; }
}

[MemoryDiagnoser, GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory, BenchmarkLogicalGroupRule.ByParams)]
public class WideNumericBench : SerializerBench<WideNumericItem>
{
    [Params(false, true)] public bool Nil { get; set; }
    protected override WideNumericItem Create() => new() { Id = long.MaxValue, Rate = 1.2300m, Number = long.MinValue,
        Amount = decimal.MinValue, OptionalLong = Nil ? null : 0, OptionalDecimal = Nil ? null : 2.500m };
    private const string Start = "<WideNumericItem id=\"9223372036854775807\" rate=\"1.2300\"><Number>-9223372036854775808</Number><Amount>-79228162514264337593543950335</Amount>";
    protected override string ExpectedXml => Start + (Nil
        ? "<OptionalLong xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" /><OptionalDecimal xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />"
        : "<OptionalLong>0</OptionalLong><OptionalDecimal>2.500</OptionalDecimal>") + "</WideNumericItem>";
    protected override string ExpectedNativeXml => Start + (Nil
        ? "<OptionalLong p2:nil=\"true\" xmlns:p2=\"http://www.w3.org/2001/XMLSchema-instance\" /><OptionalDecimal p2:nil=\"true\" xmlns:p2=\"http://www.w3.org/2001/XMLSchema-instance\" />"
        : "<OptionalLong>0</OptionalLong><OptionalDecimal>2.500</OptionalDecimal>") + "</WideNumericItem>";
    protected override void Check(WideNumericItem? value)
    {
        if (value is null || value.Id != long.MaxValue || value.Rate != 1.2300m || value.Number != long.MinValue ||
            value.Amount != decimal.MinValue || value.OptionalLong != (Nil ? (long?)null : 0) ||
            value.OptionalDecimal != (Nil ? (decimal?)null : 2.500m) ||
            !decimal.GetBits(value.Rate).SequenceEqual(decimal.GetBits(1.2300m)) ||
            (!Nil && !decimal.GetBits(value.OptionalDecimal!.Value).SequenceEqual(decimal.GetBits(2.500m))))
            throw new InvalidOperationException("Wide numeric value/scale oracle mismatch.");
    }
}

public sealed class WideNumericItem
{
    [StxAttribute("id"), NativeAttribute("id")] public long Id { get; set; }
    [StxAttribute("rate"), NativeAttribute("rate")] public decimal Rate { get; set; }
    public long Number { get; set; }
    public decimal Amount { get; set; }
    public long? OptionalLong { get; set; }
    public decimal? OptionalDecimal { get; set; }
}

[MemoryDiagnoser, GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
public class IntegralWidthBench : SerializerBench<IntegralWidthItem>
{
    protected override IntegralWidthItem Create() => new()
    {
        Code = uint.MaxValue, Id = ulong.MaxValue, SignedByte = sbyte.MinValue, Byte = byte.MaxValue,
        Short = short.MinValue, UnsignedShort = ushort.MaxValue
    };
    protected override string ExpectedXml => "<IntegralWidthItem code=\"4294967295\" id=\"18446744073709551615\">" +
        "<SignedByte>-128</SignedByte><Byte>255</Byte><Short>-32768</Short><UnsignedShort>65535</UnsignedShort></IntegralWidthItem>";
    protected override void Check(IntegralWidthItem? value)
    {
        if (value is null || value.Code != uint.MaxValue || value.Id != ulong.MaxValue || value.SignedByte != sbyte.MinValue ||
            value.Byte != byte.MaxValue || value.Short != short.MinValue || value.UnsignedShort != ushort.MaxValue)
            throw new InvalidOperationException("Integral width value oracle mismatch.");
    }
}

public sealed class IntegralWidthItem
{
    [StxAttribute("code"), NativeAttribute("code")] public uint Code { get; set; }
    [StxAttribute("id"), NativeAttribute("id")] public ulong Id { get; set; }
    public sbyte SignedByte { get; set; }
    public byte Byte { get; set; }
#pragma warning disable CA1720 // Property name matches serialized XML element <Short>.
    public short Short { get; set; }
#pragma warning restore CA1720
    public ushort UnsignedShort { get; set; }
}

[MemoryDiagnoser, GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory, BenchmarkLogicalGroupRule.ByParams)]
public class LongTextBench : SerializerBench<TextPayload>
{
    [Params("Plain", "Escaped", "Unicode")] public string Shape { get; set; } = "Plain";
    protected override TextPayload Create() => new() { Value = Shape switch
    {
        "Plain" => new string('a', 10000),
        "Escaped" => string.Concat(Enumerable.Repeat("a&<z", 2500)),
        "Unicode" => string.Concat(Enumerable.Repeat("Ω😀x", 2500)),
        _ => throw new InvalidOperationException()
    } };
    protected override string ExpectedXml => "<TextPayload><Value>" + (Shape switch
    {
        "Plain" => new string('a', 10000),
        "Escaped" => string.Concat(Enumerable.Repeat("a&amp;&lt;z", 2500)),
        "Unicode" => string.Concat(Enumerable.Repeat("Ω😀x", 2500)),
        _ => throw new InvalidOperationException()
    }) + "</Value></TextPayload>";
    protected override void Check(TextPayload? value)
    {
        if (value is null || value.Value.Length != 10000) throw new InvalidOperationException("LongText value length mismatch.");
        string unit = Shape switch { "Plain" => "aaaa", "Escaped" => "a&<z", "Unicode" => "Ω😀x", _ => throw new InvalidOperationException() };
        for (int i = 0; i < value.Value.Length; i += 4)
            if (!value.Value.AsSpan(i, 4).SequenceEqual(unit)) throw new InvalidOperationException("LongText value mismatch.");
    }
}

public sealed class TextPayload
{
    public string Value { get; set; } = "";
}

internal static class TextContentFixture
{
    internal static string Value(int length) => string.Concat(Enumerable.Repeat("abc&<", length / 5));
    internal static string Literal(int length) => string.Concat(Enumerable.Repeat("abc&amp;&lt;", length / 5));
    internal static bool Matches(string? value, int length)
    {
        if (value is null || value.Length != length) return false;
        for (int i = 0; i < length; i += 5)
            if (!value.AsSpan(i, 5).SequenceEqual("abc&<")) return false;
        return true;
    }
}

[MemoryDiagnoser, GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory, BenchmarkLogicalGroupRule.ByParams)]
public class TextContentBench : SerializerBench<TextContent>
{
    [Params(80, 500)] public int Length { get; set; }
    protected override TextContent Create() => new() { Value = TextContentFixture.Value(Length) };
    protected override string ExpectedXml => "<TextContent>" + TextContentFixture.Literal(Length) + "</TextContent>";
    protected override void Check(TextContent? value)
    {
        if (!TextContentFixture.Matches(value?.Value, Length)) throw new InvalidOperationException("Text content oracle mismatch.");
    }
}

[MemoryDiagnoser, GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory, BenchmarkLogicalGroupRule.ByParams)]
public class AttributedTextContentBench : SerializerBench<AttributedTextContent>
{
    [Params(80, 500)] public int Length { get; set; }
    protected override AttributedTextContent Create() => new() { Id = 7, Active = true, Value = TextContentFixture.Value(Length) };
    protected override string ExpectedXml => "<AttributedTextContent id=\"7\" active=\"true\">" + TextContentFixture.Literal(Length) + "</AttributedTextContent>";
    protected override void Check(AttributedTextContent? value)
    {
        if (value is null || value.Id != 7 || !value.Active || !TextContentFixture.Matches(value.Value, Length))
            throw new InvalidOperationException("Attributed text content oracle mismatch.");
    }
}

public sealed class TextContent
{
    [System.Text.Xml.Serialization.XmlText, System.Xml.Serialization.XmlText]
    public string Value { get; set; } = "";
}

public sealed class AttributedTextContent
{
    [StxAttribute("id"), NativeAttribute("id")] public int Id { get; set; }
    [StxAttribute("active"), NativeAttribute("active")] public bool Active { get; set; }
    [System.Text.Xml.Serialization.XmlText, System.Xml.Serialization.XmlText]
    public string Value { get; set; } = "";
}

[MemoryDiagnoser, GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
public class DefaultNamespaceBench : SerializerBench<DefaultNamespaceItem>
{
    protected override DefaultNamespaceItem Create() => new() { Id = 42, Name = "Ω & Co", Active = true };
    protected override string NativeDefaultNamespace => "urn:root";
    protected override string ExpectedXml => "<record xmlns=\"urn:root\"><Id>42</Id><Name>Ω &amp; Co</Name><Active>true</Active></record>";
    protected override void Check(DefaultNamespaceItem? value)
    {
        if (value is null || (value.Id, value.Name, value.Active) != (42, "Ω & Co", true))
            throw new InvalidOperationException("Default namespace oracle mismatch.");
    }
}

[System.Text.Xml.Serialization.XmlRoot("record", Namespace = "urn:root"), System.Xml.Serialization.XmlRoot("record", Namespace = "urn:root")]
public sealed class DefaultNamespaceItem
{
    [System.Text.Xml.Serialization.XmlElement("Id", Namespace = "urn:root"), System.Xml.Serialization.XmlElement("Id", Namespace = "urn:root")] public int Id { get; set; }
    [System.Text.Xml.Serialization.XmlElement("Name", Namespace = "urn:root"), System.Xml.Serialization.XmlElement("Name", Namespace = "urn:root")] public string Name { get; set; } = "";
    [System.Text.Xml.Serialization.XmlElement("Active", Namespace = "urn:root"), System.Xml.Serialization.XmlElement("Active", Namespace = "urn:root")] public bool Active { get; set; }
}

[MemoryDiagnoser, GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
public class MixedNamespaceBench : SerializerBench<MixedNamespaceItem>
{
    protected override MixedNamespaceItem Create() => new() { Id = 7, Same = 42, Other = "W & D", Plain = false, Again = "last" };
    protected override string NativeDefaultNamespace => "urn:root";
    private const string Content = "<Same>42</Same><Other xmlns=\"urn:other\">W &amp; D</Other><Plain xmlns=\"\">false</Plain><Again>last</Again></record>";
    protected override string ExpectedXml => "<record id=\"7\" xmlns=\"urn:root\">" + Content;
    protected override void Check(MixedNamespaceItem? value)
    {
        if (value is null || (value.Id, value.Same, value.Other, value.Plain, value.Again) != (7, 42, "W & D", false, "last"))
            throw new InvalidOperationException("Mixed namespace oracle mismatch.");
    }
}

[System.Text.Xml.Serialization.XmlRoot("record", Namespace = "urn:root"), System.Xml.Serialization.XmlRoot("record", Namespace = "urn:root")]
public sealed class MixedNamespaceItem
{
    [StxAttribute("id"), NativeAttribute("id")] public int Id { get; set; }
    [System.Text.Xml.Serialization.XmlElement("Same", Namespace = "urn:root"), System.Xml.Serialization.XmlElement("Same", Namespace = "urn:root")] public int Same { get; set; }
    [System.Text.Xml.Serialization.XmlElement("Other", Namespace = "urn:other"), System.Xml.Serialization.XmlElement("Other", Namespace = "urn:other")] public string Other { get; set; } = "";
    [System.Text.Xml.Serialization.XmlElement("Plain", Namespace = ""), System.Xml.Serialization.XmlElement("Plain", Namespace = "")] public bool Plain { get; set; }
    [System.Text.Xml.Serialization.XmlElement("Again", Namespace = "urn:root"), System.Xml.Serialization.XmlElement("Again", Namespace = "urn:root")] public string Again { get; set; } = "";
}

[MemoryDiagnoser, GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory, BenchmarkLogicalGroupRule.ByParams)]
public class NumericIndentBench : SerializerBench<NumericIndentItem>
{
    [Params(false, true)] public bool Indented { get; set; }
    protected override bool IndentOutput => Indented;
    protected override NumericIndentItem Create() => new() { Number = -7, Flag = true, Count = 42, Enabled = false };
    protected override string ExpectedXml => Indented
        ? "<NumericIndentItem>\n  <Number>-7</Number>\n  <Flag>true</Flag>\n  <Count>42</Count>\n  <Enabled>false</Enabled>\n</NumericIndentItem>"
        : "<NumericIndentItem><Number>-7</Number><Flag>true</Flag><Count>42</Count><Enabled>false</Enabled></NumericIndentItem>";
    protected override void Check(NumericIndentItem? value)
    {
        if (value is null || (value.Number, value.Flag, value.Count, value.Enabled) != (-7, true, 42, false))
            throw new InvalidOperationException("Numeric indent oracle mismatch.");
    }
}

public sealed class NumericIndentItem
{
    public int Number { get; set; }
    public bool Flag { get; set; }
    public int Count { get; set; }
    public bool Enabled { get; set; } = true;
}

[MemoryDiagnoser, GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory, BenchmarkLogicalGroupRule.ByParams)]
public class OmissionBench : SerializerBench<OmissionItem>
{
    [Params("AllNull", "Mixed", "Present")] public string Shape { get; set; } = "AllNull";
    protected override OmissionItem Create() => Shape switch
    {
        "AllNull" => new(),
        "Mixed" => new() { Name = "W & D", Enabled = false },
        "Present" => new() { Name = new string('a', 80), Count = 0, Enabled = true },
        _ => throw new InvalidOperationException()
    };
    protected override string ExpectedXml => Shape switch
    {
        "AllNull" => "<OmissionItem />",
        "Mixed" => "<OmissionItem><Name>W &amp; D</Name><Enabled>false</Enabled></OmissionItem>",
        "Present" => "<OmissionItem><Name>" + new string('a', 80) + "</Name><Count>0</Count><Enabled>true</Enabled></OmissionItem>",
        _ => throw new InvalidOperationException()
    };
    protected override void Check(OmissionItem? value)
    {
        (string?, int?, bool?) expected = Shape switch
        {
            "AllNull" => (null, null, null),
            "Mixed" => ("W & D", null, false),
            "Present" => (new string('a', 80), 0, true),
            _ => throw new InvalidOperationException()
        };
        if (value is null || (value.Name, value.Count, value.Enabled) != expected) throw new InvalidOperationException("Omission oracle mismatch.");
    }
}

public sealed class OmissionItem
{
    [System.Text.Xml.Serialization.XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)] public string? Name { get; set; }
    [System.Text.Xml.Serialization.XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)] public int? Count { get; set; }
    [System.Text.Xml.Serialization.XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)] public bool? Enabled { get; set; }
    // Native XmlSerializer's standard ShouldSerialize convention supplies equivalent null omission.
    public bool ShouldSerializeName() => Name is not null;
    public bool ShouldSerializeCount() => Count.HasValue;
    public bool ShouldSerializeEnabled() => Enabled.HasValue;
}

[MemoryDiagnoser, GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory, BenchmarkLogicalGroupRule.ByParams)]
public class AttributedOmissionBench : SerializerBench<AttributedOmissionItem>
{
    [Params(false, true)] public bool Nil { get; set; }
    protected override AttributedOmissionItem Create() => new() { Id = 7, Name = Nil ? null : "Ω & Co", Count = Nil ? (int?)null : 0 };
    protected override string ExpectedXml => Nil
        ? "<AttributedOmissionItem id=\"7\" />"
        : "<AttributedOmissionItem id=\"7\"><Name>Ω &amp; Co</Name><Count>0</Count></AttributedOmissionItem>";
    protected override void Check(AttributedOmissionItem? value)
    {
        if (value is null || value.Id != 7 || !string.Equals(value.Name, Nil ? null : "Ω & Co", StringComparison.Ordinal) || value.Count != (Nil ? (int?)null : 0))
            throw new InvalidOperationException("Attributed omission oracle mismatch.");
    }
}

public sealed class AttributedOmissionItem
{
    [StxAttribute("id"), NativeAttribute("id")] public int Id { get; set; }
    [System.Text.Xml.Serialization.XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)] public string? Name { get; set; }
    [System.Text.Xml.Serialization.XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)] public int? Count { get; set; }
    public bool ShouldSerializeName() => Name is not null;
    public bool ShouldSerializeCount() => Count.HasValue;
}

[XmlSerializable(typeof(Flat)), XmlSerializable(typeof(AttrItem)), XmlSerializable(typeof(Order)), XmlSerializable(typeof(Item)), XmlSerializable(typeof(Address)), XmlSerializable(typeof(NullableItem)), XmlSerializable(typeof(TextPayload)), XmlSerializable(typeof(TextContent)), XmlSerializable(typeof(AttributedTextContent)), XmlSerializable(typeof(DefaultNamespaceItem)), XmlSerializable(typeof(MixedNamespaceItem)), XmlSerializable(typeof(NumericIndentItem)), XmlSerializable(typeof(OmissionItem)), XmlSerializable(typeof(AttributedOmissionItem)), XmlSerializable(typeof(WideNumericItem)), XmlSerializable(typeof(IntegralWidthItem)), XmlSerializable(typeof(InitRequiredItem))]
public partial class DefaultContext : XmlSerializerContext;

[XmlSerializable(typeof(Flat)), XmlSerializable(typeof(AttrItem)), XmlSerializable(typeof(Order)), XmlSerializable(typeof(Item)), XmlSerializable(typeof(Address)), XmlSerializable(typeof(NullableItem)), XmlSerializable(typeof(TextPayload)), XmlSerializable(typeof(TextContent)), XmlSerializable(typeof(AttributedTextContent)), XmlSerializable(typeof(DefaultNamespaceItem)), XmlSerializable(typeof(MixedNamespaceItem)), XmlSerializable(typeof(NumericIndentItem)), XmlSerializable(typeof(OmissionItem)), XmlSerializable(typeof(AttributedOmissionItem)), XmlSerializable(typeof(WideNumericItem)), XmlSerializable(typeof(IntegralWidthItem)), XmlSerializable(typeof(InitRequiredItem))]
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
public partial class MetadataContext : XmlSerializerContext;
