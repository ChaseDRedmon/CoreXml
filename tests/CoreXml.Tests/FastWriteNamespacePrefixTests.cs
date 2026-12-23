using System.Buffers;
using System.IO.Pipelines;
using System.Runtime.Serialization;
using System.Text;
using CoreXml.Serialization;
using Xunit;

namespace CoreXml.Tests;

public sealed class FastWriteNamespacePrefixTests
{
    [DataContract(Name = "OrderEnvelope", Namespace = "http://schemas.example.com/orders")]
    public sealed class DataContractOrderEnvelope
    {
        [DataMember(Order = 1)] public int OrderId { get; set; }
        [DataMember(Order = 2)] public string?[]? Tags { get; set; }
        [DataMember(Order = 3)] public string? OptionalNote { get; set; }
        [DataMember(Order = 4)] public DataContractCustomer? Customer { get; set; }
        [DataMember(Order = 5)] public List<DataContractLine>? Lines { get; set; }
    }

    [DataContract(Name = "Customer", Namespace = "http://schemas.example.com/crm")]
    public sealed class DataContractCustomer
    {
        [DataMember(Order = 1)] public string? Name { get; set; }
        [DataMember(Order = 2)] public int? Tier { get; set; }
    }

    [DataContract(Name = "Line", Namespace = "http://schemas.example.com/orders")]
    public sealed class DataContractLine
    {
        [DataMember(Order = 1)] public string? Sku { get; set; }
        [DataMember(Order = 2)] public decimal Price { get; set; }
    }

    [XmlRoot("AttrRoot", Namespace = "urn:root")]
    public sealed class PrefixedAttrModel
    {
        [XmlAttribute("id")] public int Id { get; set; }
        [XmlAttribute("code")] public string? Code { get; set; }
        [XmlElement("Title", Namespace = "urn:root")] public string? Title { get; set; }
        [XmlElement("Sub", Namespace = "urn:sub")] public string? Sub { get; set; }
        [XmlElement("Unmapped", Namespace = "urn:unmapped")] public string? Unmapped { get; set; }
        [XmlElement("NoNs", Namespace = "")] public string? NoNs { get; set; }
        [XmlElement("NullSub", Namespace = "urn:sub")] public string? NullSub { get; set; }
        [XmlElement("Child", Namespace = "urn:sub")] public PrefixedChild? Child { get; set; }
        [XmlElement("Item", Namespace = "urn:sub", IsUnwrapped = true)] public string?[]? UnwrappedItems { get; set; }
    }

    public sealed class PrefixedChild
    {
        [XmlAttribute("k")] public int K { get; set; }
        [XmlElement("V", Namespace = "urn:root")] public int V { get; set; }
        [XmlElement("Plain", Namespace = "")] public string? Plain { get; set; }
    }

    private static string SerializeViaCoreWriterOracle<T>(T value, XmlSerializerOptions options)
    {
        options.MakeReadOnly();
        using var ms = new MemoryStream();
        using (var writer = options.CreateCandidateWriter(ms))
        {
            XmlSerializer.Serialize(writer, value, options);
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DataContractWithHoistedPrefixesAndXsi_MatchesCoreWriterByteForByteAndIsCompact(bool indented)
    {
        XmlSerializerOptions opts = DataContractXmlTypeInfoResolver.CreateOptions();
        opts.WriteIndented = indented;
        opts.Namespaces = new XmlSerializerNamespaces();
        opts.Namespaces.Add("o", "http://schemas.example.com/orders");
        opts.Namespaces.Add("c", "http://schemas.example.com/crm");
        opts.Namespaces.Add("arr", "http://schemas.microsoft.com/2003/10/Serialization/Arrays");
        opts.Namespaces.Add("xsi", "http://www.w3.org/2001/XMLSchema-instance");

        var sample = new DataContractOrderEnvelope
        {
            OrderId = 42,
            Tags = ["alpha", "beta", "gamma", null],
            OptionalNote = null,
            Customer = new DataContractCustomer { Name = "Ada", Tier = null },
            Lines =
            [
                new DataContractLine { Sku = "SKU-1", Price = 19.99m },
                new DataContractLine { Sku = "SKU-2", Price = 5.50m }
            ]
        };

        string oracle = SerializeViaCoreWriterOracle(sample, opts);

        // Run >= 4 times to exercise both interpreted and compiled DynamicMethod body writers
        for (int iter = 0; iter < 5; iter++)
        {
            byte[] fastBytes = XmlSerializer.SerializeToUtf8Bytes(sample, opts);
            string fastXml = Encoding.UTF8.GetString(fastBytes);
            Assert.Equal(oracle, fastXml);

            string fastStr = XmlSerializer.Serialize(sample, opts);
            Assert.Equal(oracle, fastStr);
        }

        // Verify plan was cached on options.PrefixedFastWritePlans and compiled when !indented
        Assert.NotNull(opts.PrefixedFastWritePlans);
        if (!indented)
        {
            var typeInfo = opts.GetTypeInfoCore(typeof(DataContractOrderEnvelope));
            var plan = Assert.IsType<Internal.ReflectionFastWrite.FastWritePlan>(opts.PrefixedFastWritePlans![typeInfo]);
            Assert.NotNull(plan.CompiledBody);
        }

        // Verify compact prefix hoisting: arrays use <arr:string> instead of repeating xmlns="..."
        Assert.Contains("<arr:string>alpha</arr:string>", oracle, StringComparison.Ordinal);
        Assert.Contains("<o:OptionalNote xsi:nil=\"true\" />", oracle, StringComparison.Ordinal);
        Assert.DoesNotContain("<arr:string xmlns=", oracle, StringComparison.Ordinal);

        // Compare payload size vs unprefixed DataContract serialization
        if (!indented)
        {
            XmlSerializerOptions unprefixedOpts = DataContractXmlTypeInfoResolver.CreateOptions();
            byte[] unprefixedBytes = XmlSerializer.SerializeToUtf8Bytes(sample, unprefixedOpts);
            byte[] prefixedBytes = XmlSerializer.SerializeToUtf8Bytes(sample, opts);
            Assert.True(prefixedBytes.Length < unprefixedBytes.Length,
                $"Expected prefixed payload ({prefixedBytes.Length}B) to be smaller than unprefixed ({unprefixedBytes.Length}B).");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PrefixedAttributesMixedUnmappedAndEmptyNs_MatchesCoreWriterAcrossSyncAndAsyncSinks(bool indented)
    {
        var opts = new XmlSerializerOptions
        {
            WriteIndented = indented,
            Namespaces = new XmlSerializerNamespaces()
        };
        opts.Namespaces.Add("r", "urn:root");
        opts.Namespaces.Add("s", "urn:sub");

        var sample = new PrefixedAttrModel
        {
            Id = 7,
            Code = "ABC",
            Title = "RootTitle",
            Sub = "SubVal",
            Unmapped = "UnmappedVal",
            NoNs = "NoNsVal",
            NullSub = null,
            Child = new PrefixedChild { K = 9, V = 11, Plain = "plain" },
            UnwrappedItems = ["x", null, "y"]
        };

        string oracle = SerializeViaCoreWriterOracle(sample, opts);

        for (int iter = 0; iter < 4; iter++)
        {
            Assert.Equal(oracle, Encoding.UTF8.GetString(XmlSerializer.SerializeToUtf8Bytes(sample, opts)));

            using var ms = new MemoryStream();
            await XmlSerializer.SerializeAsync(ms, sample, opts);
            Assert.Equal(oracle, Encoding.UTF8.GetString(ms.ToArray()));

            var pipe = new Pipe();
            await XmlSerializer.SerializeAsync(pipe.Writer, sample, opts);
            await pipe.Writer.CompleteAsync();
            ReadResult rr = await pipe.Reader.ReadAsync();
            string pipeXml = Encoding.UTF8.GetString(rr.Buffer);
            pipe.Reader.AdvanceTo(rr.Buffer.End);
            Assert.Equal(oracle, pipeXml);
        }

        // Round-trip back via FastXmlReader (which supports prefixed elements!)
        byte[] wire = XmlSerializer.SerializeToUtf8Bytes(sample, opts);
        PrefixedAttrModel? rt = XmlSerializer.Deserialize<PrefixedAttrModel>(wire.AsSpan(), new XmlSerializerOptions());
        Assert.NotNull(rt);
        Assert.Equal(7, rt!.Id);
        Assert.Equal("ABC", rt.Code);
        Assert.Equal("RootTitle", rt.Title);
        Assert.Equal("SubVal", rt.Sub);
        Assert.Equal("UnmappedVal", rt.Unmapped);
        Assert.Equal("NoNsVal", rt.NoNs);
        Assert.Null(rt.NullSub);
        Assert.NotNull(rt.Child);
        Assert.Equal(9, rt.Child!.K);
        Assert.Equal(11, rt.Child.V);
        Assert.Equal("plain", rt.Child.Plain);
        Assert.Equal(new string?[] { "x", null, "y" }, rt.UnwrappedItems);
    }

    [Fact]
    public void PrefixCollisionAndDefaultNamespaceConflict_PreserveExactCoreWriterBehavior()
    {
        var sample = new PrefixedAttrModel { Id = 1, Title = "t", NullSub = null };

        // 1. Conflicting default namespace declaration ("" -> "urn:other" while root is unprefixed "urn:root") throws ArgumentException
        var conflictingDefault = new XmlSerializerOptions { Namespaces = new XmlSerializerNamespaces() };
        conflictingDefault.Namespaces.Add("", "urn:other");
        Assert.Throws<ArgumentException>(() => XmlSerializer.SerializeToUtf8Bytes(sample, conflictingDefault));

        // 2. Prefix "xsi" bound to a non-XSI URI declines fast path and matches CoreWriter
        var customXsi = new XmlSerializerOptions { Namespaces = new XmlSerializerNamespaces() };
        customXsi.Namespaces.Add("r", "urn:root");
        customXsi.Namespaces.Add("xsi", "urn:not-xsi");
        string oracle = SerializeViaCoreWriterOracle(sample, customXsi);
        Assert.Equal(oracle, Encoding.UTF8.GetString(XmlSerializer.SerializeToUtf8Bytes(sample, customXsi)));

        // 3. Default namespace + prefixed root ("r" -> "urn:root", "" -> "urn:sub") matches CoreWriter
        var defaultPlusPrefixed = new XmlSerializerOptions { Namespaces = new XmlSerializerNamespaces() };
        defaultPlusPrefixed.Namespaces.Add("r", "urn:root");
        defaultPlusPrefixed.Namespaces.Add("", "urn:sub");
        string oracleDef = SerializeViaCoreWriterOracle(sample, defaultPlusPrefixed);
        for (int iter = 0; iter < 4; iter++)
            Assert.Equal(oracleDef, Encoding.UTF8.GetString(XmlSerializer.SerializeToUtf8Bytes(sample, defaultPlusPrefixed)));
    }

    [XmlRoot("ShadowRoot", Namespace = "urn:r")]
    public sealed class ShadowedDefaultRoot
    {
        [XmlElement("Unmapped", Namespace = "urn:unmapped")] public ShadowedDefaultUnmapped? Unmapped { get; set; }
    }

    public sealed class ShadowedDefaultUnmapped
    {
        [XmlElement("Grandchild", Namespace = "urn:sub")] public string? Grandchild { get; set; }
        [XmlElement("NoNs", Namespace = "")] public string? NoNs { get; set; }
        [XmlElement("NoNsItems", Namespace = "")]
        [XmlArrayItem("Entry", Namespace = "")]
        public string[]? NoNsItems { get; set; }
    }

    [XmlRoot("TextRoot", Namespace = "urn:txt")]
    public sealed class PrefixedTextRoot
    {
        [XmlAttribute("k")] public string? Key { get; set; }
        [XmlText] public int? Value { get; set; }
    }

    [XmlRoot("EmptyRoot", Namespace = "urn:empty")]
    public sealed class PrefixedEmptyRoot
    {
        [XmlAttribute("tag")] public string? Tag { get; set; }
    }

    [Fact]
    public async Task ShadowedDefaultNamespace_OperationLocalTypeInfo_TextRoot_AndChunkedStreaming_MatchCoreWriter()
    {
        // 1. Shadowed default namespace with older prefixed alias ("s" -> "urn:sub", "" -> "urn:sub"):
        //    unmapped child resets default namespace to "urn:unmapped", so grandchild must emit
        //    <Grandchild xmlns="urn:sub"> (matching CoreUtf8XmlWriter.LookupPrefixCore) rather than <s:Grandchild>.
        var shadowSample = new ShadowedDefaultRoot
        {
            Unmapped = new ShadowedDefaultUnmapped
            {
                Grandchild = "leaf",
                NoNs = "plain",
                NoNsItems = ["a", "b"]
            }
        };
        var shadowOpts = new XmlSerializerOptions { Namespaces = new XmlSerializerNamespaces() };
        shadowOpts.Namespaces.Add("r", "urn:r");
        shadowOpts.Namespaces.Add("s", "urn:sub");
        shadowOpts.Namespaces.Add("", "urn:sub");
        string shadowOracle = SerializeViaCoreWriterOracle(shadowSample, shadowOpts);
        Assert.Contains("<Grandchild xmlns=\"urn:sub\">leaf</Grandchild>", shadowOracle, StringComparison.Ordinal);
        for (int iter = 0; iter < 4; iter++)
            Assert.Equal(shadowOracle, Encoding.UTF8.GetString(XmlSerializer.SerializeToUtf8Bytes(shadowSample, shadowOpts)));

        // 2. Operation-local XmlTypeInfo must match oracle and MUST NOT insert into options.PrefixedFastWritePlans
        var localOpts = new XmlSerializerOptions { Namespaces = new XmlSerializerNamespaces() };
        localOpts.Namespaces.Add("r", "urn:r");
        localOpts.Namespaces.Add("s", "urn:sub");
        var ephemeralInfo = new CoreXml.Serialization.Metadata.XmlTypeInfo<ShadowedDefaultRoot>(
            "ShadowRoot",
            static () => new ShadowedDefaultRoot(),
            [
                new CoreXml.Serialization.Metadata.XmlPropertyInfo(
                    "Unmapped",
                    typeof(ShadowedDefaultUnmapped),
                    static o => ((ShadowedDefaultRoot)o).Unmapped,
                    static (o, v) => ((ShadowedDefaultRoot)o).Unmapped = (ShadowedDefaultUnmapped?)v,
                    CoreXml.Serialization.Metadata.XmlMemberKind.Element,
                    "urn:unmapped")
            ],
            "urn:r");
        string localOracle = SerializeViaCoreWriterOracle(shadowSample, localOpts);
        // Serialize with operation-local XmlTypeInfo: must not leak ephemeralInfo into options.PrefixedFastWritePlans
        string localActual = Encoding.UTF8.GetString(XmlSerializer.SerializeToUtf8Bytes(shadowSample, localOpts, ephemeralInfo));
        Assert.Equal(localOracle, localActual);
        Assert.True(localOpts.PrefixedFastWritePlans is null || !localOpts.PrefixedFastWritePlans.ContainsKey(ephemeralInfo));

        // 3. [XmlText] root (non-null and nullable-null self-closing) & empty self-closing root with hoisted prefixes
        var txtOpts = new XmlSerializerOptions { Namespaces = new XmlSerializerNamespaces() };
        txtOpts.Namespaces.Add("t", "urn:txt");
        txtOpts.Namespaces.Add("e", "urn:empty");
        var txtNonNull = new PrefixedTextRoot { Key = "k1", Value = 42 };
        var txtNull = new PrefixedTextRoot { Key = "k2", Value = null };
        var emptyRoot = new PrefixedEmptyRoot { Tag = "v" };
        for (int iter = 0; iter < 4; iter++)
        {
            Assert.Equal(SerializeViaCoreWriterOracle(txtNonNull, txtOpts), Encoding.UTF8.GetString(XmlSerializer.SerializeToUtf8Bytes(txtNonNull, txtOpts)));
            Assert.Equal(SerializeViaCoreWriterOracle(txtNull, txtOpts), Encoding.UTF8.GetString(XmlSerializer.SerializeToUtf8Bytes(txtNull, txtOpts)));
            Assert.Equal(SerializeViaCoreWriterOracle(emptyRoot, txtOpts), Encoding.UTF8.GetString(XmlSerializer.SerializeToUtf8Bytes(emptyRoot, txtOpts)));
        }

        // 4. True chunked WriteStreamingRootAsync execution with DefaultBufferSize = 64 (non-indented)
        var chunkOpts = new XmlSerializerOptions { DefaultBufferSize = 64, Namespaces = new XmlSerializerNamespaces() };
        chunkOpts.Namespaces.Add("r", "urn:r");
        chunkOpts.Namespaces.Add("s", "urn:sub");
        string chunkOracle = SerializeViaCoreWriterOracle(shadowSample, chunkOpts);
        using (var ms = new MemoryStream())
        {
            await XmlSerializer.SerializeAsync(ms, shadowSample, chunkOpts);
            Assert.Equal(chunkOracle, Encoding.UTF8.GetString(ms.ToArray()));
        }
        var pipe = new Pipe();
        await XmlSerializer.SerializeAsync(pipe.Writer, shadowSample, chunkOpts);
        await pipe.Writer.CompleteAsync();
        ReadResult rr = await pipe.Reader.ReadAsync();
        string pipeActual = Encoding.UTF8.GetString(rr.Buffer);
        pipe.Reader.AdvanceTo(rr.Buffer.End);
        Assert.Equal(chunkOracle, pipeActual);
    }
}
