using System.Buffers;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using CoreXml;
using CoreXml.Internal;
using CoreXml.Internal.Writer;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using Xunit;

namespace CoreXml.Tests;

public sealed class FastPathCliffsAndAotReadTests
{
    private static XmlSerializerOptions GeneralWriteOptions(XmlSerializerOptions source)
    {
        var clone = new XmlSerializerOptions(source) { IgnoreReferenceCycles = true };
        return clone;
    }

    private static XmlSerializerOptions GeneralReadOptions(XmlSerializerOptions source)
    {
        var clone = new XmlSerializerOptions(source) { AllowDtd = true };
        return clone;
    }

    private static string SerializeViaCoreWriter(object value, Type type, XmlSerializerOptions options)
    {
        var buf = new ArrayBufferWriter<byte>();
        using var writer = CoreUtf8XmlWriter.Create(buf, options);
        Assert.True(ReflectionFastWrite.TrySerializeToCoreWriter(writer, value, type, options, rootInfo: null));
        writer.Flush();
        return Encoding.UTF8.GetString(buf.WrittenSpan);
    }

    private static T DeserializeViaCoreReader<T>(string xml, XmlSerializerOptions options)
    {
        using var sr = new StringReader(xml);
        using var reader = options.CreateSerializerReader(sr);
        Assert.True(ReflectionFastRead.TryDeserializeFromCoreReader(reader, typeof(T), options, rootInfo: null, out object? parsed));
        return (T)parsed!;
    }

    // =========================================================================
    // 1. Leaf [XmlConverter] Delegation
    // =========================================================================

    public sealed record MoneyAmount(decimal Amount, string Currency);

    public sealed class MoneyAmountConverter : XmlConverter<MoneyAmount>
    {
        public int WriteCalls;
        public int ReadCalls;
        public bool ReturnNullOnRead;
        public bool ThrowOnRead;
        public bool WriteNestedChild;

        public override void Write(CoreXmlWriter writer, MoneyAmount value, XmlSerializerOptions options)
        {
            WriteCalls++;
            writer.WriteAttributeString("currency", value.Currency);
            if (WriteNestedChild)
            {
                writer.WriteStartElement("Amount");
                writer.WriteString(value.Amount.ToString(CultureInfo.InvariantCulture));
                writer.WriteEndElement();
            }
            else
            {
                writer.WriteString(value.Amount.ToString(CultureInfo.InvariantCulture));
            }
        }

        public override MoneyAmount Read(CoreXmlReader reader, XmlSerializerOptions options)
        {
            ReadCalls++;
            if (ThrowOnRead)
                throw new InvalidOperationException("Simulated leaf converter read failure.");
            string currency = reader.GetAttribute("currency") ?? "USD";
            if (reader.IsEmptyElement)
            {
                reader.ReadStartElement();
                return ReturnNullOnRead ? null! : new MoneyAmount(0m, currency);
            }
            reader.ReadStartElement();
            decimal amount;
            if (reader.MoveToContent() == CoreXmlNodeType.Element && string.Equals(reader.LocalName, "Amount", StringComparison.Ordinal))
            {
                amount = decimal.Parse(reader.ReadElementContentAsString(), CultureInfo.InvariantCulture);
                reader.MoveToContent();
                reader.ReadEndElement();
            }
            else
            {
                string raw = reader.ReadContentAsString();
                amount = decimal.Parse(raw, CultureInfo.InvariantCulture);
                reader.ReadEndElement();
            }
            return ReturnNullOnRead ? null! : new MoneyAmount(amount, currency);
        }
    }

    public sealed class TagTokenConverter : XmlConverter<string>
    {
        public override void Write(CoreXmlWriter writer, string value, XmlSerializerOptions options) =>
            writer.WriteString("tok:" + value);

        public override string Read(CoreXmlReader reader, XmlSerializerOptions options)
        {
            string raw = reader.ReadElementContentAsString();
            if (!raw.StartsWith("tok:", StringComparison.Ordinal))
                throw new XmlProcessingException("Invalid token prefix: " + raw);
            return raw["tok:".Length..];
        }
    }

    public sealed class CountingTokenConverter : XmlConverter<string>
    {
        public static int StaticReads;
        public static int StaticWrites;

        public override void Write(CoreXmlWriter writer, string value, XmlSerializerOptions options)
        {
            StaticWrites++;
            writer.WriteString("cnt:" + value);
        }

        public override string Read(CoreXmlReader reader, XmlSerializerOptions options)
        {
            StaticReads++;
            string raw = reader.ReadElementContentAsString();
            return raw.StartsWith("cnt:", StringComparison.Ordinal) ? raw["cnt:".Length..] : raw;
        }
    }

    public sealed class WideInvoiceWithMemberConverter
    {
        [XmlAttribute("id")] public string Id { get; set; } = "";
        public string P01 { get; set; } = "";
        public string P02 { get; set; } = "";
        public string P03 { get; set; } = "";
        public string P04 { get; set; } = "";
        public string P05 { get; set; } = "";
        public int P06 { get; set; }
        public int P07 { get; set; }
        public int P08 { get; set; }
        public int P09 { get; set; }
        public int P10 { get; set; }
        public long P11 { get; set; }
        public decimal P12 { get; set; }
        public bool P13 { get; set; }
        public double P14 { get; set; }
        public Guid P15 { get; set; }
        public DateOnly P16 { get; set; }
        public TimeOnly P17 { get; set; }
        public string? P18 { get; set; }
        public List<int>? P19 { get; set; }
        [XmlConverter(typeof(TagTokenConverter))]
        public string? Token { get; set; }
        public string P21 { get; set; } = "";
    }

    public sealed class WideInvoiceWithOptionsConverter
    {
        public string P01 { get; set; } = "";
        public int P02 { get; set; }
        public MoneyAmount? Total { get; set; }
        public string P04 { get; set; } = "";
        public string P05 { get; set; } = "";
        public string P06 { get; set; } = "";
        public string P07 { get; set; } = "";
    }

    [XmlConverter(typeof(TypeLevelMoneyConverter))]
    public sealed record TypeLevelMoney(decimal Value, string Code);

    public sealed class TypeLevelMoneyConverter : XmlConverter<TypeLevelMoney>
    {
        public override void Write(CoreXmlWriter writer, TypeLevelMoney value, XmlSerializerOptions options)
        {
            writer.WriteAttributeString("code", value.Code);
            writer.WriteString(value.Value.ToString(CultureInfo.InvariantCulture));
        }

        public override TypeLevelMoney Read(CoreXmlReader reader, XmlSerializerOptions options)
        {
            string code = reader.GetAttribute("code") ?? "EUR";
            decimal val = decimal.Parse(reader.ReadElementContentAsString(), CultureInfo.InvariantCulture);
            return new TypeLevelMoney(val, code);
        }
    }

    [XmlRoot("NsDoc", Namespace = "urn:root")]
    public sealed class NamespacedLeafConverterDoc
    {
        [XmlElement("Title", Namespace = "urn:root")]
        public string Title { get; set; } = "";

        [XmlElement("Price", Namespace = "urn:leaf")]
        public TypeLevelMoney? Price { get; set; }

        [XmlElement("UnboundPrice", Namespace = "")]
        public TypeLevelMoney? UnboundPrice { get; set; }

        [XmlElement("Count", Namespace = "urn:root")]
        public int Count { get; set; }
    }

    public sealed class PurityLeafConverterModel
    {
        [XmlConverter(typeof(CountingTokenConverter))]
        public string? First { get; set; }

        [XmlRequired]
        public int Second { get; set; }
    }

    public sealed class ParameterizedLeafConverterModel(string label, MoneyAmount? price)
    {
        public string Label { get; } = label;
        public MoneyAmount? Price { get; } = price;
        public string? Trailing { get; set; }
    }

    public sealed class NullableConverterModel
    {
        public MoneyAmount RequiredPrice { get; set; } = new(1m, "USD");
        public MoneyAmount? OptionalPrice { get; set; }
    }

    public sealed class DefaultValueConverterModel
    {
        [DefaultValue("init")]
        [XmlConverter(typeof(TagTokenConverter))]
        public string? Token { get; set; } = "init";

        public int Code { get; set; }
    }

    [Fact]
    public async Task LeafMemberConverter_22PropertyModel_EngagesAllFastPaths_AndMatchesGeneral()
    {
        var model = new WideInvoiceWithMemberConverter
        {
            Id = "INV-1",
            P01 = "a", P02 = "b", P03 = "c", P04 = "d", P05 = "e",
            P06 = 6, P07 = 7, P08 = 8, P09 = 9, P10 = 10,
            P11 = 11L, P12 = 12.5m, P13 = true, P14 = 14.25,
            P15 = Guid.Parse("11111111-2222-3333-4444-555555555555"),
            P16 = new DateOnly(2026, 12, 25),
            P17 = new TimeOnly(10, 30, 0),
            P18 = "opt",
            P19 = [1, 2, 3],
            Token = "secret-xyz",
            P21 = "tail",
        };
        var opts = new XmlSerializerOptions();
        opts.MakeReadOnly();
        string expectedXml = XmlSerializer.Serialize(model, GeneralWriteOptions(opts));
        byte[] expectedBytes = Encoding.UTF8.GetBytes(expectedXml);

        // Multiple hits exercise both interpreted (hit 1) and JIT compiled (hits 2-4) fast paths.
        for (int hit = 0; hit < 4; hit++)
        {
            Assert.True(ReflectionFastWrite.TrySerializeToBytes(model, typeof(WideInvoiceWithMemberConverter), opts, null, out byte[]? fastBytes));
            Assert.Equal(expectedBytes, fastBytes);

            Assert.True(ReflectionFastWrite.TrySerializeToString(model, typeof(WideInvoiceWithMemberConverter), opts, null, out string? fastStr));
            Assert.Equal(expectedXml, fastStr);

            Assert.Equal(expectedXml, SerializeViaCoreWriter(model, typeof(WideInvoiceWithMemberConverter), opts));

            Assert.True(ReflectionFastRead.TryDeserializeSpan(fastBytes, typeof(WideInvoiceWithMemberConverter), opts, null, out object? readObj));
            var parsed = Assert.IsType<WideInvoiceWithMemberConverter>(readObj);
            Assert.Equal("INV-1", parsed.Id);
            Assert.Equal("secret-xyz", parsed.Token);
            Assert.Equal("tail", parsed.P21);
            Assert.Equal([1, 2, 3], parsed.P19);
        }

        // CoreReader fast path
        var coreParsed = DeserializeViaCoreReader<WideInvoiceWithMemberConverter>(expectedXml, opts);
        Assert.Equal("secret-xyz", coreParsed.Token);
        Assert.Equal("tail", coreParsed.P21);

        // Streaming fast path
        Assert.True(ReflectionFastWrite.TryGetStreamingPlan(model, typeof(WideInvoiceWithMemberConverter), opts, null, out _));
        using var ms = new MemoryStream();
        await XmlSerializer.SerializeAsync(ms, model, opts);
        Assert.Equal(expectedXml, Encoding.UTF8.GetString(ms.ToArray()));

        // Deferred interpreted (AOT-equivalent) path
        Assert.True(ReflectionFastRead.TryDeserializeSpanInterpretedDeferred(expectedBytes, typeof(WideInvoiceWithMemberConverter), opts, null, out object? deferredObj));
        var deferredParsed = Assert.IsType<WideInvoiceWithMemberConverter>(deferredObj);
        Assert.Equal("secret-xyz", deferredParsed.Token);
        Assert.Equal("tail", deferredParsed.P21);
    }

    [Fact]
    public void LeafOptionsConverter_EngagesFastPath_SupportsCustomAttributesAndNil_AndIsolatesCache()
    {
        var conv = new MoneyAmountConverter();
        var opts = new XmlSerializerOptions { Converters = { conv } };
        opts.MakeReadOnly();

        var model = new WideInvoiceWithOptionsConverter
        {
            P01 = "head",
            P02 = 77,
            Total = new MoneyAmount(99.50m, "JPY"),
            P04 = "four", P05 = "five", P06 = "six", P07 = "seven",
        };
        string expected = XmlSerializer.Serialize(model, GeneralWriteOptions(opts));

        for (int hit = 0; hit < 4; hit++)
        {
            Assert.True(ReflectionFastWrite.TrySerializeToBytes(model, typeof(WideInvoiceWithOptionsConverter), opts, null, out byte[]? bytes));
            Assert.Equal(expected, Encoding.UTF8.GetString(bytes!));

            Assert.True(ReflectionFastRead.TryDeserializeSpan(bytes, typeof(WideInvoiceWithOptionsConverter), opts, null, out object? obj));
            var back = Assert.IsType<WideInvoiceWithOptionsConverter>(obj);
            Assert.Equal(new MoneyAmount(99.50m, "JPY"), back.Total);
            Assert.Equal("seven", back.P07);
        }

        // Nil leaf converter property: converter Read/Write must NOT be invoked on null.
        int writesBefore = conv.WriteCalls;
        int readsBefore = conv.ReadCalls;
        var nilModel = new WideInvoiceWithOptionsConverter { P01 = "nil", Total = null };
        Assert.True(ReflectionFastWrite.TrySerializeToBytes(nilModel, typeof(WideInvoiceWithOptionsConverter), opts, null, out byte[]? nilBytes));
        Assert.Equal(writesBefore, conv.WriteCalls);
        Assert.Contains("xsi:nil=\"true\"", Encoding.UTF8.GetString(nilBytes!));

        Assert.True(ReflectionFastRead.TryDeserializeSpan(nilBytes, typeof(WideInvoiceWithOptionsConverter), opts, null, out object? nilObj));
        Assert.Equal(readsBefore, conv.ReadCalls);
        Assert.Null(((WideInvoiceWithOptionsConverter)nilObj!).Total);

        // Cache isolation: default options without MoneyAmountConverter must NOT reuse the converter plan.
        var defaultOpts = new XmlSerializerOptions();
        defaultOpts.MakeReadOnly();
        Assert.True(ReflectionFastWrite.TrySerializeToBytes(model, typeof(WideInvoiceWithOptionsConverter), defaultOpts, null, out byte[]? defaultBytes));
        string defaultXml = Encoding.UTF8.GetString(defaultBytes!);
        Assert.DoesNotContain("currency=", defaultXml, StringComparison.Ordinal);
        Assert.Contains("<Amount>99.50</Amount>", defaultXml, StringComparison.Ordinal);
    }

    [Fact]
    public void LeafConverter_SingleExecutionPurity_DoesNotInvokeConverterWhenLaterSiblingFails()
    {
        var opts = new XmlSerializerOptions();
        opts.MakeReadOnly();

        // Missing required <Second> after valid <First>: fast-read must decline WITHOUT invoking CountingTokenConverter.Read!
        byte[] badXml = "<PurityLeafConverterModel><First>cnt:alpha</First></PurityLeafConverterModel>"u8.ToArray();
        CountingTokenConverter.StaticReads = 0;
        Assert.False(ReflectionFastRead.TryDeserializeSpan(badXml, typeof(PurityLeafConverterModel), opts, null, out _));
        Assert.Equal(0, CountingTokenConverter.StaticReads);

        // Through full XmlSerializer.Deserialize, general fallback executes the converter at most once before failing on missing required member.
        CountingTokenConverter.StaticReads = 0;
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<PurityLeafConverterModel>(badXml, opts));
        Assert.Equal(1, CountingTokenConverter.StaticReads);

        // Duplicate element after converter element: 0 invocations on fast-read decline.
        byte[] dupXml = "<PurityLeafConverterModel><First>cnt:alpha</First><Second>1</Second><Second>2</Second></PurityLeafConverterModel>"u8.ToArray();
        CountingTokenConverter.StaticReads = 0;
        Assert.False(ReflectionFastRead.TryDeserializeSpan(dupXml, typeof(PurityLeafConverterModel), opts, null, out _));
        Assert.Equal(0, CountingTokenConverter.StaticReads);

        // Valid XML: fast-read succeeds and invokes converter EXACTLY once!
        byte[] goodXml = "<PurityLeafConverterModel><First>cnt:beta</First><Second>5</Second></PurityLeafConverterModel>"u8.ToArray();
        CountingTokenConverter.StaticReads = 0;
        Assert.True(ReflectionFastRead.TryDeserializeSpan(goodXml, typeof(PurityLeafConverterModel), opts, null, out object? okObj));
        Assert.Equal(1, CountingTokenConverter.StaticReads);
        var ok = Assert.IsType<PurityLeafConverterModel>(okObj);
        Assert.Equal("beta", ok.First);
        Assert.Equal(5, ok.Second);
    }

    [Fact]
    public void LeafConverter_NamespacesAndHoistedPrefixes_MatchGeneralByteForByte()
    {
        var ns = new XmlSerializerNamespaces();
        ns.Add("r", "urn:root");
        ns.Add("l", "urn:leaf");

        foreach (XmlSerializerOptions opts in new[]
        {
            new XmlSerializerOptions(),
            new XmlSerializerOptions { Namespaces = ns },
            new XmlSerializerOptions { WriteIndented = true },
        })
        {
            opts.MakeReadOnly();
            var doc = new NamespacedLeafConverterDoc
            {
                Title = "Hello",
                Price = new TypeLevelMoney(42.5m, "CHF"),
                UnboundPrice = new TypeLevelMoney(10m, "GBP"),
                Count = 3,
            };

            string expected = XmlSerializer.Serialize(doc, GeneralWriteOptions(opts));
            Assert.True(ReflectionFastWrite.TrySerializeToBytes(doc, typeof(NamespacedLeafConverterDoc), opts, null, out byte[]? fastBytes));
            Assert.Equal(expected, Encoding.UTF8.GetString(fastBytes!));

            Assert.True(ReflectionFastRead.TryDeserializeSpan(fastBytes, typeof(NamespacedLeafConverterDoc), opts, null, out object? readObj));
            var parsed = Assert.IsType<NamespacedLeafConverterDoc>(readObj);
            Assert.Equal("Hello", parsed.Title);
            Assert.Equal(new TypeLevelMoney(42.5m, "CHF"), parsed.Price);
            Assert.Equal(new TypeLevelMoney(10m, "GBP"), parsed.UnboundPrice);
            Assert.Equal(3, parsed.Count);
        }
    }

    [Fact]
    public void LeafConverter_MaxDepthEnforcedOnWriteAndRead()
    {
        var nestedConv = new MoneyAmountConverter { WriteNestedChild = true };
        var model = new WideInvoiceWithOptionsConverter { P01 = "x", Total = new MoneyAmount(12m, "USD") };

        // Depth 2 allows <Root><Total>12</Total></Root>, NOT <Root><Total><Amount>12</Amount></Total></Root> (depth 3).
        var depth2 = new XmlSerializerOptions { MaxDepth = 2, Converters = { nestedConv } };
        depth2.MakeReadOnly();
        Assert.ThrowsAny<Exception>(() => XmlSerializer.Serialize(model, depth2));

        var depth3 = new XmlSerializerOptions { MaxDepth = 3, Converters = { nestedConv } };
        depth3.MakeReadOnly();
        Assert.True(ReflectionFastWrite.TrySerializeToBytes(model, typeof(WideInvoiceWithOptionsConverter), depth3, null, out byte[]? bytes));
        Assert.Contains("<Amount>12</Amount>", Encoding.UTF8.GetString(bytes!));

        // Reading depth-3 converter XML with MaxDepth=2 must fail.
        Assert.False(ReflectionFastRead.TryDeserializeSpan(bytes, typeof(WideInvoiceWithOptionsConverter), depth2, null, out _));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<WideInvoiceWithOptionsConverter>(bytes, depth2));

        // Reading with MaxDepth=3 engages fast path and succeeds.
        Assert.True(ReflectionFastRead.TryDeserializeSpan(bytes, typeof(WideInvoiceWithOptionsConverter), depth3, null, out object? backObj));
        Assert.Equal(new MoneyAmount(12m, "USD"), ((WideInvoiceWithOptionsConverter)backObj!).Total);
    }

    [Fact]
    public void LeafConverter_RespectNullableAnnotations_NullResultThrowsWithoutDoubleExecution()
    {
        var conv = new MoneyAmountConverter { ReturnNullOnRead = true };
        var opts = new XmlSerializerOptions
        {
            RespectNullableAnnotations = true,
            Converters = { conv },
        };
        opts.MakeReadOnly();

        byte[] xml = "<NullableConverterModel><RequiredPrice currency=\"USD\">5</RequiredPrice></NullableConverterModel>"u8.ToArray();
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<NullableConverterModel>(xml, opts));
        Assert.Equal(1, conv.ReadCalls);
    }

    [Fact]
    public void LeafConverter_ParameterizedConstructor_RoundTripsViaDeferredFastRead()
    {
        var conv = new MoneyAmountConverter();
        var opts = new XmlSerializerOptions { Converters = { conv } };
        opts.MakeReadOnly();

        byte[] xml = "<ParameterizedLeafConverterModel><Label>item</Label><Price currency=\"CAD\">19.99</Price><Trailing>end</Trailing></ParameterizedLeafConverterModel>"u8.ToArray();
        Assert.True(ReflectionFastRead.TryDeserializeSpan(xml, typeof(ParameterizedLeafConverterModel), opts, null, out object? obj));
        var back = Assert.IsType<ParameterizedLeafConverterModel>(obj);
        Assert.Equal("item", back.Label);
        Assert.Equal(new MoneyAmount(19.99m, "CAD"), back.Price);
        Assert.Equal("end", back.Trailing);
        Assert.Equal(1, conv.ReadCalls);
    }

    [Fact]
    public void LeafConverter_WhenWritingDefaultWithDefaultValue_AndFastConverterBridgeDirectApis()
    {
        var opts = new XmlSerializerOptions
        {
            DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault,
            ApplyDefaultValuesOnRead = true,
        };
        opts.MakeReadOnly();

        var defModel = new DefaultValueConverterModel { Token = "init", Code = 0 };
        string expectedDef = XmlSerializer.Serialize(defModel, GeneralWriteOptions(opts));
        Assert.True(ReflectionFastWrite.TrySerializeToBytes(defModel, typeof(DefaultValueConverterModel), opts, null, out byte[]? fastDefBytes));
        Assert.Equal(expectedDef, Encoding.UTF8.GetString(fastDefBytes!));
        Assert.DoesNotContain("Token", expectedDef);

        // Direct FastConverterBridge + FastXmlReader.TryCaptureCurrentElementSlice test
        var bridgeBuf = new FastUtf8Buffer(new byte[256]);
        try
        {
            var tagConv = new TagTokenConverter();
            bool wrote = FastConverterBridge.TryWriteLeafWithConverter(
                ref bridgeBuf, tagConv, "hello", typeof(string), "Token", "urn:t", "urn:t", depth: 1, opts);
            Assert.True(wrote);
            string leafXml = Encoding.UTF8.GetString(bridgeBuf.WrittenSpan);
            Assert.Equal("<Token>tok:hello</Token>", leafXml);

            byte[] docBytes = Encoding.UTF8.GetBytes("<Root xmlns=\"urn:t\">" + leafXml + "</Root>");
            var reader = new FastXmlReader(docBytes);
            _ = reader.SkipRootOpenTag();
            Assert.True(reader.NextTag(out _));
            Assert.True(reader.TryCaptureCurrentElementSlice(out int start, out int len, out var ancestorNs, out int elemDepth));
            Assert.Equal(1, elemDepth);
            Assert.NotNull(ancestorNs);
            object? readVal = FastConverterBridge.ReadLeafWithConverter(tagConv, typeof(string), reader.GetSlice(start, len), ancestorNs, opts.MaxDepth - elemDepth, opts);
            Assert.Equal("hello", readVal);
        }
        finally
        {
            bridgeBuf.Dispose();
        }
    }

    // =========================================================================
    // 2. NativeAOT Interpreted Deferred ReflectionFastRead (Purity & Shapes)
    // =========================================================================

    public sealed class SideEffectModel
    {
        public static List<string> Trace { get; } = [];

        public SideEffectModel() => Trace.Add("ctor");

        private string _name = "";
        private int _count;

        [XmlAttribute("tag")]
        public string Tag
        {
            get => _tag;
            set { Trace.Add("set:Tag=" + value); _tag = value; }
        }
        private string _tag = "";

        public string Name
        {
            get => _name;
            set { Trace.Add("set:Name=" + value); _name = value; }
        }

        [XmlRequired]
        public int Count
        {
            get => _count;
            set { Trace.Add("set:Count=" + value); _count = value; }
        }
    }

    public sealed class DeferredChild
    {
        [XmlAttribute("k")] public string Key { get; set; } = "";
        public int Val { get; set; }
    }

    public sealed class DeferredRichCollectionsModel
    {
        public int[]? IntArray { get; set; }
        public List<string?>? StringList { get; set; }
        public HashSet<string>? TagSet { get; set; }
        public Collection<int>? NumCollection { get; set; }
        public ImmutableArray<int> ImmNums { get; set; } = ImmutableArray<int>.Empty;
        public DeferredChild? SingleChild { get; set; }
        public List<DeferredChild?>? NestedList { get; set; }
        [XmlElement("Flat", IsUnwrapped = true)]
        public List<DeferredChild?>? UnwrappedChildren { get; set; }
        [XmlElement("FlatNum", IsUnwrapped = true)]
        public int[]? UnwrappedNums { get; set; }
    }

    public sealed class DeferredTextModel
    {
        [XmlAttribute("lang")] public string? Lang { get; set; }
        [XmlText] public int? Number { get; set; }
    }

    [Fact]
    public void InterpretedDeferredRead_PreservesSingleExecutionPurityAndExactEncounterOrder()
    {
        var opts = new XmlSerializerOptions();
        opts.MakeReadOnly();

        // Valid XML: ctor and setters execute once in exact attribute-then-XML-element order.
        SideEffectModel.Trace.Clear();
        byte[] good = "<SideEffectModel tag=\"t1\"><Count>7</Count><Name>alpha</Name></SideEffectModel>"u8.ToArray();
        Assert.True(ReflectionFastRead.TryDeserializeSpanInterpretedDeferred(good, typeof(SideEffectModel), opts, null, out object? obj));
        var parsed = Assert.IsType<SideEffectModel>(obj);
        Assert.Equal("t1", parsed.Tag);
        Assert.Equal("alpha", parsed.Name);
        Assert.Equal(7, parsed.Count);
        Assert.Equal(["ctor", "set:Tag=t1", "set:Count=7", "set:Name=alpha"], SideEffectModel.Trace);

        // Failing XML (missing required Count after Name, or trailing garbage): ZERO ctor / setter executions!
        foreach (byte[] bad in new[]
        {
            "<SideEffectModel tag=\"t1\"><Name>alpha</Name></SideEffectModel>"u8.ToArray(),
            "<SideEffectModel tag=\"t1\"><Name>alpha</Name><Count>7</Count></SideEffectModel><Trailing/>"u8.ToArray(),
            "<SideEffectModel tag=\"t1\"><Name>alpha</Name><Count>7</Count><Name>dup</Name></SideEffectModel>"u8.ToArray(),
            "<SideEffectModel tag=\"t1\"><Name>alpha</Name><Count>not-an-int</Count></SideEffectModel>"u8.ToArray(),
        })
        {
            SideEffectModel.Trace.Clear();
            Assert.False(ReflectionFastRead.TryDeserializeSpanInterpretedDeferred(bad, typeof(SideEffectModel), opts, null, out _));
            Assert.Empty(SideEffectModel.Trace);
        }
    }

    [Fact]
    public void InterpretedDeferredRead_SupportsAllCollectionShapesNestedAndText()
    {
        var opts = new XmlSerializerOptions();
        opts.MakeReadOnly();

        var sample = new DeferredRichCollectionsModel
        {
            IntArray = [1, 2, 3],
            StringList = ["a", null, "c"],
            TagSet = new HashSet<string>(StringComparer.Ordinal) { "x", "y" },
            NumCollection = new Collection<int> { 10, 20 },
            ImmNums = ImmutableArray.Create(7, 8, 9),
            SingleChild = new DeferredChild { Key = "s", Val = 42 },
            NestedList = [new DeferredChild { Key = "n1", Val = 1 }, null, new DeferredChild { Key = "n2", Val = 2 }],
            UnwrappedChildren = [new DeferredChild { Key = "u1", Val = 5 }, new DeferredChild { Key = "u2", Val = 6 }],
            UnwrappedNums = [100, 200],
        };
        byte[] bytes = XmlSerializer.SerializeToUtf8Bytes(sample, opts);

        Assert.True(ReflectionFastRead.TryDeserializeSpanInterpretedDeferred(bytes, typeof(DeferredRichCollectionsModel), opts, null, out object? obj));
        var back = Assert.IsType<DeferredRichCollectionsModel>(obj);
        Assert.Equal([1, 2, 3], back.IntArray!);
        Assert.Equal(["a", null, "c"], back.StringList);
        Assert.Equal(new HashSet<string>(StringComparer.Ordinal) { "x", "y" }, back.TagSet);
        Assert.Equal([10, 20], back.NumCollection);
        Assert.Equal([7, 8, 9], back.ImmNums.AsSpan().ToArray());
        Assert.Equal("s", back.SingleChild?.Key);
        Assert.Equal(42, back.SingleChild?.Val);
        Assert.Equal(3, back.NestedList?.Count);
        Assert.Null(back.NestedList![1]);
        Assert.Equal("n2", back.NestedList[2]?.Key);
        Assert.Equal(2, back.UnwrappedChildren?.Count);
        Assert.Equal([100, 200], back.UnwrappedNums!);

        // [XmlText] nullable value type (non-empty and empty)
        byte[] txtXml = "<DeferredTextModel lang=\"en\">123</DeferredTextModel>"u8.ToArray();
        Assert.True(ReflectionFastRead.TryDeserializeSpanInterpretedDeferred(txtXml, typeof(DeferredTextModel), opts, null, out object? txtObj));
        var txt = Assert.IsType<DeferredTextModel>(txtObj);
        Assert.Equal("en", txt.Lang);
        Assert.Equal(123, txt.Number);

        byte[] emptyTxtXml = "<DeferredTextModel lang=\"en\" />"u8.ToArray();
        Assert.True(ReflectionFastRead.TryDeserializeSpanInterpretedDeferred(emptyTxtXml, typeof(DeferredTextModel), opts, null, out object? emptyObj));
        Assert.Null(((DeferredTextModel)emptyObj!).Number);
    }

    // =========================================================================
    // 3. PropertyNameCaseInsensitive
    // =========================================================================

    public sealed class CaseInsensitiveWideModel
    {
        [XmlAttribute("AttrOne")] public string? AttrOne { get; set; }
        [XmlAttribute("AttrTwo")] public int AttrTwo { get; set; }
        [XmlAttribute("AttrThree")] public bool AttrThree { get; set; }
        [XmlAttribute("AttrFour")] public string? AttrFour { get; set; }
        [XmlAttribute("AttrFive")] public string? AttrFive { get; set; }

        [XmlElement("Alpha")] public string? Alpha { get; set; }
        [XmlElement("Beta")] public int Beta { get; set; }
        [XmlElement("Gamma")] public string? Gamma { get; set; }
        [XmlElement("Delta")] public string? Delta { get; set; }
        [XmlElement("Äpfel")] public string? Aepfel { get; set; }
        [XmlElement("Qualified", Namespace = "urn:CaseTest")] public string? Qualified { get; set; }
        [XmlElement("Numbers")] public List<int>? Numbers { get; set; }
        [XmlElement("Tag", IsUnwrapped = true)] public List<string>? Tags { get; set; }
    }

    public sealed class CaseCollisionModel
    {
        public string? Code { get; set; }
        [XmlElement("code")] public string? LowerCode { get; set; }
    }

    public sealed class CaseCollisionAttrModel
    {
        [XmlAttribute("id")] public string? Id1 { get; set; }
        [XmlAttribute("ID")] public string? Id2 { get; set; }
    }

    [Fact]
    public void PropertyNameCaseInsensitive_EngagesFastRead_AsciiUnicodeAndStrictNamespaces()
    {
        var opts = new XmlSerializerOptions { PropertyNameCaseInsensitive = true };
        opts.MakeReadOnly();

        // Notice: mixed-case attrs & elements (including Unicode ÄPFEL -> Äpfel), exact-case root & <Item>, exact-case namespace,
        // and wrong-case namespace <QUALIFIED xmlns="urn:casetest"> which MUST NOT match <Qualified xmlns="urn:CaseTest">!
        string xml = "<CaseInsensitiveWideModel attrone=\"a1\" ATTRTWO=\"2\" attrThree=\"true\" ATTRFOUR=\"a4\" attrfive=\"a5\">"
            + "<ALPHA>one</ALPHA><bEtA>22</bEtA><gamma>g</gamma><DELTA>d</DELTA>"
            + "<äPFEL>apple</äPFEL>"
            + "<QUALIFIED xmlns=\"urn:casetest\">wrong-ns</QUALIFIED>"
            + "<qualified xmlns=\"urn:CaseTest\">right-ns</qualified>"
            + "<NUMBERS><Item>10</Item><item>999</item><Item>20</Item></NUMBERS>"
            + "<TAG>t1</TAG><tag>t2</tag>"
            + "</CaseInsensitiveWideModel>";
        byte[] bytes = Encoding.UTF8.GetBytes(xml);

        // Verify parity against general engine across interpreted, compiled, CoreReader, and deferred paths.
        var oracle = XmlSerializer.Deserialize<CaseInsensitiveWideModel>(bytes, GeneralReadOptions(opts))!;
        for (int hit = 0; hit < 4; hit++)
        {
            Assert.True(ReflectionFastRead.TryDeserializeSpan(bytes, typeof(CaseInsensitiveWideModel), opts, null, out object? obj));
            var parsed = Assert.IsType<CaseInsensitiveWideModel>(obj);
            Assert.Equal(oracle.AttrOne, parsed.AttrOne);
            Assert.Equal(oracle.AttrTwo, parsed.AttrTwo);
            Assert.Equal(oracle.AttrThree, parsed.AttrThree);
            Assert.Equal(oracle.AttrFour, parsed.AttrFour);
            Assert.Equal(oracle.AttrFive, parsed.AttrFive);
            Assert.Equal(oracle.Alpha, parsed.Alpha);
            Assert.Equal(oracle.Beta, parsed.Beta);
            Assert.Equal(oracle.Gamma, parsed.Gamma);
            Assert.Equal(oracle.Delta, parsed.Delta);
            Assert.Equal("apple", parsed.Aepfel);
            Assert.Equal("right-ns", parsed.Qualified);
            Assert.Equal([10, 20], parsed.Numbers); // <item>999</item> ignored because collection item name is strictly case-sensitive!
            Assert.Equal(["t1", "t2"], parsed.Tags);
        }

        var coreParsed = DeserializeViaCoreReader<CaseInsensitiveWideModel>(xml, opts);
        Assert.Equal("apple", coreParsed.Aepfel);
        Assert.Equal("right-ns", coreParsed.Qualified);
        Assert.Equal([10, 20], coreParsed.Numbers);

        Assert.True(ReflectionFastRead.TryDeserializeSpanInterpretedDeferred(bytes, typeof(CaseInsensitiveWideModel), opts, null, out object? defObj));
        Assert.Equal("apple", ((CaseInsensitiveWideModel)defObj!).Aepfel);

        // Root tag remains strictly case-sensitive!
        byte[] wrongCaseRoot = "<caseinsensitivewidemodel><ALPHA>one</ALPHA></caseinsensitivewidemodel>"u8.ToArray();
        Assert.False(ReflectionFastRead.TryDeserializeSpan(wrongCaseRoot, typeof(CaseInsensitiveWideModel), opts, null, out _));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<CaseInsensitiveWideModel>(wrongCaseRoot, opts));
    }

    [Fact]
    public void PropertyNameCaseInsensitive_AmbiguousMemberCollision_DeclinesFastReadAndThrows()
    {
        var opts = new XmlSerializerOptions { PropertyNameCaseInsensitive = true };
        opts.MakeReadOnly();

        byte[] elemXml = "<CaseCollisionModel><Code>x</Code></CaseCollisionModel>"u8.ToArray();
        Assert.False(ReflectionFastRead.TryDeserializeSpan(elemXml, typeof(CaseCollisionModel), opts, null, out _));
        Assert.Throws<InvalidOperationException>(() => XmlSerializer.Deserialize<CaseCollisionModel>(elemXml, opts));

        byte[] attrXml = "<CaseCollisionAttrModel id=\"1\" />"u8.ToArray();
        Assert.False(ReflectionFastRead.TryDeserializeSpan(attrXml, typeof(CaseCollisionAttrModel), opts, null, out _));
        Assert.Throws<InvalidOperationException>(() => XmlSerializer.Deserialize<CaseCollisionAttrModel>(attrXml, opts));

        // Direct FastXmlReader case-insensitive helper tests
        Assert.True(FastXmlReader.IsNameIgnoreCase("aLpHa"u8, "Alpha"));
        Assert.True(FastXmlReader.IsNameIgnoreCase("äpfel"u8, "Äpfel"u8));
        Assert.False(FastXmlReader.IsNameIgnoreCase("Alpha"u8, "Beta"));

        byte[] attrBytes = "<Root xmlns=\"urn:ns\" MYATTR=\"val&amp;1\" />"u8.ToArray();
        var reader = new FastXmlReader(attrBytes);
        _ = reader.SkipRootOpenTag();
        Assert.Equal("val&1", reader.ReadAttributeIgnoreCase("myattr"));
        Assert.Null(reader.ReadAttributeIgnoreCase("XMLNS")); // xmlns declaration must never match attribute lookup!
    }

    // =========================================================================
    // 4. UseCollectionPropertyNameAsItemName
    // =========================================================================

    [XmlRoot("Catalog", Namespace = "urn:cat")]
    public sealed class CollectionItemNameModel
    {
        [XmlElement("Scores", Namespace = "urn:cat")]
        public int[]? Scores { get; set; }

        [XmlElement("Lines", Namespace = "urn:lines")]
        public List<DeferredChild>? Lines { get; set; }

        [XmlElement("CustomTags", Namespace = "urn:cat")]
        [XmlArrayItem("ExplicitTag", Namespace = "")]
        public HashSet<string>? CustomTags { get; set; }

        [XmlElement("ImmCodes", Namespace = "urn:cat")]
        public ImmutableArray<int> ImmCodes { get; set; } = ImmutableArray<int>.Empty;
    }

    [Fact]
    public async Task UseCollectionPropertyNameAsItemName_EngagesAllFastPaths_RespectsExplicitArrayItemAndIsolatesCache()
    {
        var model = new CollectionItemNameModel
        {
            Scores = [10, 20],
            Lines = [new DeferredChild { Key = "k1", Val = 1 }, new DeferredChild { Key = "k2", Val = 2 }],
            CustomTags = new HashSet<string>(StringComparer.Ordinal) { "alpha" },
            ImmCodes = ImmutableArray.Create(5, 6),
        };

        var propItemOpts = new XmlSerializerOptions { UseCollectionPropertyNameAsItemName = true };
        propItemOpts.MakeReadOnly();
        var defaultOpts = new XmlSerializerOptions { UseCollectionPropertyNameAsItemName = false };
        defaultOpts.MakeReadOnly();

        string expectedPropItem = XmlSerializer.Serialize(model, GeneralWriteOptions(propItemOpts));
        string expectedDefault = XmlSerializer.Serialize(model, GeneralWriteOptions(defaultOpts));
        Assert.NotEqual(expectedDefault, expectedPropItem, StringComparer.Ordinal);
        Assert.Contains("<Scores><Scores>10</Scores><Scores>20</Scores></Scores>", expectedPropItem);
        Assert.Contains("<ExplicitTag xmlns=\"\">alpha</ExplicitTag>", expectedPropItem);

        for (int hit = 0; hit < 4; hit++)
        {
            Assert.True(ReflectionFastWrite.TrySerializeToBytes(model, typeof(CollectionItemNameModel), propItemOpts, null, out byte[]? fastPropBytes));
            Assert.Equal(expectedPropItem, Encoding.UTF8.GetString(fastPropBytes!));

            Assert.True(ReflectionFastWrite.TrySerializeToBytes(model, typeof(CollectionItemNameModel), defaultOpts, null, out byte[]? fastDefBytes));
            Assert.Equal(expectedDefault, Encoding.UTF8.GetString(fastDefBytes!));

            Assert.Equal(expectedPropItem, SerializeViaCoreWriter(model, typeof(CollectionItemNameModel), propItemOpts));

            Assert.True(ReflectionFastRead.TryDeserializeSpan(fastPropBytes, typeof(CollectionItemNameModel), propItemOpts, null, out object? backObj));
            var back = Assert.IsType<CollectionItemNameModel>(backObj);
            Assert.Equal([10, 20], back.Scores!);
            Assert.Equal(2, back.Lines?.Count);
            Assert.Equal("k2", back.Lines![1].Key);
            Assert.Contains("alpha", back.CustomTags!, StringComparer.Ordinal);
            Assert.Equal([5, 6], back.ImmCodes.AsSpan().ToArray());
        }

        // CoreReader + Streaming + Deferred
        var coreBack = DeserializeViaCoreReader<CollectionItemNameModel>(expectedPropItem, propItemOpts);
        Assert.Equal([10, 20], coreBack.Scores!);

        using var ms = new MemoryStream();
        await XmlSerializer.SerializeAsync(ms, model, propItemOpts);
        Assert.Equal(expectedPropItem, Encoding.UTF8.GetString(ms.ToArray()));

        Assert.True(ReflectionFastRead.TryDeserializeSpanInterpretedDeferred(Encoding.UTF8.GetBytes(expectedPropItem), typeof(CollectionItemNameModel), propItemOpts, null, out object? defBack));
        Assert.Equal([10, 20], ((CollectionItemNameModel)defBack!).Scores!);
    }

    // =========================================================================
    // 5. RespectNullableAnnotations
    // =========================================================================

    public sealed class NullableAnnotationsModel
    {
        [XmlAttribute("optAttr")] public string NonNullAttr { get; set; } = "";
        public string NonNullElem { get; set; } = "";
        public string? NullableElem { get; set; }
        public List<string> NonNullList { get; set; } = [];
        [XmlElement("Unwrap", IsUnwrapped = true)]
        public List<string> NonNullUnwrapped { get; set; } = [];
        [XmlIgnore(Condition = XmlIgnoreCondition.Never)]
        public string NeverIgnoreNonNull { get; set; } = "";
    }

    public sealed class NullableTextModel
    {
        [XmlText] public string NonNullText { get; set; } = "";
    }

    public sealed class RequiredNonNullAttrModel
    {
        [XmlRequired]
        [XmlAttribute("req")]
        public string ReqAttr { get; set; } = "";
    }

    [Fact]
    public async Task RespectNullableAnnotations_WriteAndReadParityAcrossAllFastPaths()
    {
        var opts = new XmlSerializerOptions { RespectNullableAnnotations = true };
        opts.MakeReadOnly();

        // Valid non-null write + nullable elem null -> fast path engages and succeeds.
        var valid = new NullableAnnotationsModel
        {
            NonNullAttr = null!, // non-required attribute null is omitted, never rejected
            NonNullElem = "ok",
            NullableElem = null,
            NonNullList = ["a", null!], // collection item null is allowed
            NonNullUnwrapped = ["u"],
            NeverIgnoreNonNull = "v",
        };
        string expectedValid = XmlSerializer.Serialize(valid, GeneralWriteOptions(opts));
        for (int hit = 0; hit < 4; hit++)
        {
            Assert.True(ReflectionFastWrite.TrySerializeToBytes(valid, typeof(NullableAnnotationsModel), opts, null, out byte[]? bytes));
            Assert.Equal(expectedValid, Encoding.UTF8.GetString(bytes!));
            Assert.Equal(expectedValid, SerializeViaCoreWriter(valid, typeof(NullableAnnotationsModel), opts));

            Assert.True(ReflectionFastRead.TryDeserializeSpan(bytes, typeof(NullableAnnotationsModel), opts, null, out object? backObj));
            var back = Assert.IsType<NullableAnnotationsModel>(backObj);
            Assert.Equal("ok", back.NonNullElem);
            Assert.Null(back.NullableElem);
        }

        // Streaming valid
        using (var ms = new MemoryStream())
        {
            await XmlSerializer.SerializeAsync(ms, valid, opts);
            Assert.Equal(expectedValid, Encoding.UTF8.GetString(ms.ToArray()));
        }

        // Non-null element == null -> throws on fast write (interpreted, compiled, CoreWriter, streaming).
        var badElem = new NullableAnnotationsModel { NonNullElem = null!, NonNullList = [], NonNullUnwrapped = [], NeverIgnoreNonNull = "v" };
        Assert.Throws<XmlProcessingException>(() => ReflectionFastWrite.TrySerializeToBytes(badElem, typeof(NullableAnnotationsModel), opts, null, out _));
        Assert.Throws<XmlProcessingException>(() => SerializeViaCoreWriter(badElem, typeof(NullableAnnotationsModel), opts));
        await Assert.ThrowsAsync<XmlProcessingException>(async () =>
        {
            using var ms = new MemoryStream();
            await XmlSerializer.SerializeAsync(ms, badElem, opts);
        });

        // Non-null unwrapped collection == null -> throws under RespectNullableAnnotations.
        var badUnwrapped = new NullableAnnotationsModel { NonNullElem = "ok", NonNullList = [], NonNullUnwrapped = null!, NeverIgnoreNonNull = "v" };
        Assert.Throws<XmlProcessingException>(() => ReflectionFastWrite.TrySerializeToBytes(badUnwrapped, typeof(NullableAnnotationsModel), opts, null, out _));

        // WhenWritingNull omits BEFORE nullable check!
        var omitNullOpts = new XmlSerializerOptions
        {
            RespectNullableAnnotations = true,
            DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull,
        };
        omitNullOpts.MakeReadOnly();
        string expectedOmit = XmlSerializer.Serialize(badElem, GeneralWriteOptions(omitNullOpts));
        Assert.True(ReflectionFastWrite.TrySerializeToBytes(badElem, typeof(NullableAnnotationsModel), omitNullOpts, null, out byte[]? omitBytes));
        Assert.Equal(expectedOmit, Encoding.UTF8.GetString(omitBytes!));

        // Legacy IgnoreNullValues=true omits InheritOptions null, but [XmlIgnore(Condition=Never)] STILL throws!
        var legacyOpts = new XmlSerializerOptions { RespectNullableAnnotations = true, IgnoreNullValues = true };
        legacyOpts.MakeReadOnly();
        Assert.True(ReflectionFastWrite.TrySerializeToBytes(badElem, typeof(NullableAnnotationsModel), legacyOpts, null, out _));
        var badNever = new NullableAnnotationsModel { NonNullElem = "ok", NonNullList = [], NonNullUnwrapped = [], NeverIgnoreNonNull = null! };
        Assert.Throws<XmlProcessingException>(() => ReflectionFastWrite.TrySerializeToBytes(badNever, typeof(NullableAnnotationsModel), legacyOpts, null, out _));

        // Required non-nullable attribute null -> throws nullable message.
        var badReqAttr = new RequiredNonNullAttrModel { ReqAttr = null! };
        var attrEx = Assert.Throws<XmlProcessingException>(() => ReflectionFastWrite.TrySerializeToBytes(badReqAttr, typeof(RequiredNonNullAttrModel), opts, null, out _));
        Assert.Contains("does not allow a null getter result", attrEx.Message);

        // Non-nullable [XmlText] null -> throws nullable message.
        var badText = new NullableTextModel { NonNullText = null! };
        var textEx = Assert.Throws<XmlProcessingException>(() => ReflectionFastWrite.TrySerializeToBytes(badText, typeof(NullableTextModel), opts, null, out _));
        Assert.Contains("does not allow a null getter result", textEx.Message);

        // Read: xsi:nil="true" on non-nullable element declines fast-read span -> general throws; CoreReader throws directly.
        string nilNonNullXml = "<NullableAnnotationsModel><NonNullElem xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" /></NullableAnnotationsModel>";
        byte[] nilNonNullBytes = Encoding.UTF8.GetBytes(nilNonNullXml);
        Assert.False(ReflectionFastRead.TryDeserializeSpan(nilNonNullBytes, typeof(NullableAnnotationsModel), opts, null, out _));
        Assert.False(ReflectionFastRead.TryDeserializeSpanInterpretedDeferred(nilNonNullBytes, typeof(NullableAnnotationsModel), opts, null, out _));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<NullableAnnotationsModel>(nilNonNullBytes, opts));
        Assert.Throws<XmlProcessingException>(() => DeserializeViaCoreReader<NullableAnnotationsModel>(nilNonNullXml, opts));

        // Read: missing non-nullable element succeeds (RespectNullableAnnotations only checks present nil input!).
        byte[] missingXml = "<NullableAnnotationsModel />"u8.ToArray();
        Assert.True(ReflectionFastRead.TryDeserializeSpan(missingXml, typeof(NullableAnnotationsModel), opts, null, out object? missingObj));
        Assert.NotNull(missingObj);
    }

    // =========================================================================
    // 6. ApplyDefaultValuesOnRead & [DefaultValue(...)]
    // =========================================================================

    public sealed class DefaultValuesModel
    {
        [XmlAttribute("tier")]
        [DefaultValue("gold")]
        public string? Tier { get; set; } = "ctor-tier";

        [XmlAttribute("retries")]
        [DefaultValue(3)]
        public int Retries { get; set; } = 1;

        [DefaultValue(42)]
        public int Count { get; set; } = 99;

        [DefaultValue("standard")]
        public string? Label { get; set; } = "ctor-label";

        [DefaultValue(true)]
        public bool Enabled { get; set; }

        public string Plain { get; set; } = "plain";
    }

    public sealed class RequiredDefaultValueModel
    {
        [XmlRequired]
        [DefaultValue(7)]
        public int MustBePresent { get; set; }
    }

    public sealed class ParameterizedDefaultValueModel(int code, string? note)
    {
        [DefaultValue(55)]
        public int Code { get; } = code;

        [DefaultValue("ctor-default-override")]
        public string? Note { get; } = note;

        [DefaultValue("unbound-default")]
        public string? Unbound { get; set; } = "initial";
    }

    [Fact]
    public async Task DefaultValue_WhenWritingDefault_HonorsExplicitDefaultAndWritesClrZero()
    {
        var opts = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault };
        opts.MakeReadOnly();

        // Values matching [DefaultValue]: omitted.
        var atDefault = new DefaultValuesModel { Tier = "gold", Retries = 3, Count = 42, Label = "standard", Enabled = true, Plain = "p" };
        string expectedAtDef = XmlSerializer.Serialize(atDefault, GeneralWriteOptions(opts));
        Assert.DoesNotContain("tier=", expectedAtDef);
        Assert.DoesNotContain("retries=", expectedAtDef);
        Assert.DoesNotContain("Count", expectedAtDef);
        Assert.DoesNotContain("Label", expectedAtDef);
        Assert.DoesNotContain("Enabled", expectedAtDef);

        // CLR zero/false/null when [DefaultValue] is non-zero/true/non-null: MUST BE WRITTEN!
        var atClrZero = new DefaultValuesModel { Tier = null, Retries = 0, Count = 0, Label = null, Enabled = false, Plain = "p" };
        string expectedClrZero = XmlSerializer.Serialize(atClrZero, GeneralWriteOptions(opts));
        Assert.Contains("retries=\"0\"", expectedClrZero);
        Assert.Contains("<Count>0</Count>", expectedClrZero);
        Assert.Contains("<Label xsi:nil=\"true\"", expectedClrZero);
        Assert.Contains("<Enabled>false</Enabled>", expectedClrZero);

        for (int hit = 0; hit < 4; hit++)
        {
            Assert.True(ReflectionFastWrite.TrySerializeToBytes(atDefault, typeof(DefaultValuesModel), opts, null, out byte[]? defBytes));
            Assert.Equal(expectedAtDef, Encoding.UTF8.GetString(defBytes!));
            Assert.Equal(expectedAtDef, SerializeViaCoreWriter(atDefault, typeof(DefaultValuesModel), opts));

            Assert.True(ReflectionFastWrite.TrySerializeToBytes(atClrZero, typeof(DefaultValuesModel), opts, null, out byte[]? zeroBytes));
            Assert.Equal(expectedClrZero, Encoding.UTF8.GetString(zeroBytes!));
            Assert.Equal(expectedClrZero, SerializeViaCoreWriter(atClrZero, typeof(DefaultValuesModel), opts));
        }

        // Streaming parity
        using var ms = new MemoryStream();
        await XmlSerializer.SerializeAsync(ms, atClrZero, opts);
        Assert.Equal(expectedClrZero, Encoding.UTF8.GetString(ms.ToArray()));
    }

    [Fact]
    public void ApplyDefaultValuesOnRead_AppliesDefaultsToUnseenMembers_RespectsRequiredAndParameterized()
    {
        var applyOpts = new XmlSerializerOptions { ApplyDefaultValuesOnRead = true };
        applyOpts.MakeReadOnly();
        var offOpts = new XmlSerializerOptions { ApplyDefaultValuesOnRead = false };
        offOpts.MakeReadOnly();

        string partialXml = "<DefaultValuesModel><Plain>supplied</Plain></DefaultValuesModel>";
        byte[] partialBytes = Encoding.UTF8.GetBytes(partialXml);

        for (int hit = 0; hit < 4; hit++)
        {
            // ApplyDefaultValuesOnRead = true
            Assert.True(ReflectionFastRead.TryDeserializeSpan(partialBytes, typeof(DefaultValuesModel), applyOpts, null, out object? onObj));
            var on = Assert.IsType<DefaultValuesModel>(onObj);
            Assert.Equal("gold", on.Tier);
            Assert.Equal(3, on.Retries);
            Assert.Equal(42, on.Count);
            Assert.Equal("standard", on.Label);
            Assert.True(on.Enabled);
            Assert.Equal("supplied", on.Plain);

            // ApplyDefaultValuesOnRead = false -> constructor initializers stay untouched
            Assert.True(ReflectionFastRead.TryDeserializeSpan(partialBytes, typeof(DefaultValuesModel), offOpts, null, out object? offObj));
            var off = Assert.IsType<DefaultValuesModel>(offObj);
            Assert.Equal("ctor-tier", off.Tier);
            Assert.Equal(1, off.Retries);
            Assert.Equal(99, off.Count);
            Assert.Equal("ctor-label", off.Label);
            Assert.False(off.Enabled);
        }

        // CoreReader + Deferred interpreted paths
        var coreOn = DeserializeViaCoreReader<DefaultValuesModel>(partialXml, applyOpts);
        Assert.Equal(42, coreOn.Count);
        Assert.Equal("gold", coreOn.Tier);

        Assert.True(ReflectionFastRead.TryDeserializeSpanInterpretedDeferred(partialBytes, typeof(DefaultValuesModel), applyOpts, null, out object? defOnObj));
        var defOn = Assert.IsType<DefaultValuesModel>(defOnObj);
        Assert.Equal(42, defOn.Count);
        Assert.Equal("standard", defOn.Label);

        // Present values override [DefaultValue]
        byte[] presentBytes = "<DefaultValuesModel tier=\"silver\" retries=\"0\"><Count>0</Count><Label>custom</Label><Enabled>false</Enabled></DefaultValuesModel>"u8.ToArray();
        Assert.True(ReflectionFastRead.TryDeserializeSpan(presentBytes, typeof(DefaultValuesModel), applyOpts, null, out object? presObj));
        var pres = Assert.IsType<DefaultValuesModel>(presObj);
        Assert.Equal("silver", pres.Tier);
        Assert.Equal(0, pres.Retries);
        Assert.Equal(0, pres.Count);
        Assert.Equal("custom", pres.Label);
        Assert.False(pres.Enabled);

        // [XmlRequired] is NOT bypassed by [DefaultValue]
        byte[] missingReq = "<RequiredDefaultValueModel />"u8.ToArray();
        Assert.False(ReflectionFastRead.TryDeserializeSpan(missingReq, typeof(RequiredDefaultValueModel), applyOpts, null, out _));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<RequiredDefaultValueModel>(missingReq, applyOpts));

        // Parameterized constructor + [DefaultValue] on ctor params and unbound property
        string paramXml = "<ParameterizedDefaultValueModel />";
        byte[] paramBytes = Encoding.UTF8.GetBytes(paramXml);
        Assert.True(ReflectionFastRead.TryDeserializeSpan(paramBytes, typeof(ParameterizedDefaultValueModel), applyOpts, null, out object? pObj));
        var pBack = Assert.IsType<ParameterizedDefaultValueModel>(pObj);
        Assert.Equal(55, pBack.Code);
        Assert.Equal("ctor-default-override", pBack.Note);
        Assert.Equal("unbound-default", pBack.Unbound);

        Assert.True(ReflectionFastRead.TryDeserializeSpanInterpretedDeferred(paramBytes, typeof(ParameterizedDefaultValueModel), applyOpts, null, out object? pDefObj));
        var pDef = Assert.IsType<ParameterizedDefaultValueModel>(pDefObj);
        Assert.Equal(55, pDef.Code);
        Assert.Equal("ctor-default-override", pDef.Note);
        Assert.Equal("unbound-default", pDef.Unbound);

        var pCore = DeserializeViaCoreReader<ParameterizedDefaultValueModel>(paramXml, applyOpts);
        Assert.Equal(55, pCore.Code);
        Assert.Equal("unbound-default", pCore.Unbound);
    }

    // =========================================================================
    // 7. Leaf Converter Writer Balancing, Context Depth & Document Limit Hardening
    // =========================================================================

    private sealed class ExtraEndElementConverter : XmlConverter<string>
    {
        public override string? Read(CoreXmlReader reader, XmlSerializerOptions options) => reader.ReadElementContentAsString();
        public override void Write(CoreXmlWriter writer, string value, XmlSerializerOptions options)
        {
            writer.WriteString(value);
            writer.WriteEndElement();
        }
    }

    private sealed class ExtraFullEndElementConverter : XmlConverter<string>
    {
        public override string? Read(CoreXmlReader reader, XmlSerializerOptions options) => reader.ReadElementContentAsString();
        public override void Write(CoreXmlWriter writer, string value, XmlSerializerOptions options)
        {
            writer.WriteString(value);
            writer.WriteFullEndElement();
        }
    }

    private sealed class InjectSiblingAfterEndElementConverter : XmlConverter<string>
    {
        public override string? Read(CoreXmlReader reader, XmlSerializerOptions options) => reader.ReadElementContentAsString();
        public override void Write(CoreXmlWriter writer, string value, XmlSerializerOptions options)
        {
            writer.WriteString(value);
            try { writer.WriteEndElement(); }
            catch (InvalidOperationException) { /* attempt to continue injecting sibling after fault */ }
            writer.WriteStartElement("Evil");
            writer.WriteString("injected");
            writer.WriteEndElement();
        }
    }

    private sealed class UnclosedChildElementConverter : XmlConverter<string>
    {
        public override string? Read(CoreXmlReader reader, XmlSerializerOptions options) => reader.ReadElementContentAsString();
        public override void Write(CoreXmlWriter writer, string value, XmlSerializerOptions options)
        {
            writer.WriteStartElement("Child");
            writer.WriteString(value);
            // Deliberately omit WriteEndElement().
        }
    }

    private sealed class UnclosedAttributeConverter : XmlConverter<string>
    {
        public override string? Read(CoreXmlReader reader, XmlSerializerOptions options) => reader.ReadElementContentAsString();
        public override void Write(CoreXmlWriter writer, string value, XmlSerializerOptions options)
        {
            writer.WriteStartAttribute("a");
            writer.WriteString(value);
            // Deliberately omit WriteEndAttribute().
        }
    }

    public sealed class ExtraEndModel
    {
        [XmlConverter(typeof(ExtraEndElementConverter))]
        public string? Leaf { get; set; }
    }

    public sealed class ExtraFullEndModel
    {
        [XmlConverter(typeof(ExtraFullEndElementConverter))]
        public string? Leaf { get; set; }
    }

    public sealed class InjectSiblingModel
    {
        [XmlConverter(typeof(InjectSiblingAfterEndElementConverter))]
        public string? Leaf { get; set; }
    }

    public sealed class UnclosedChildModel
    {
        [XmlConverter(typeof(UnclosedChildElementConverter))]
        public string? Leaf { get; set; }
    }

    public sealed class UnclosedAttrModel
    {
        [XmlConverter(typeof(UnclosedAttributeConverter))]
        public string? Leaf { get; set; }
    }

    [Fact]
    public void LeafConverter_UnbalancedWriterOperations_ThrowAndDoNotLeakMarkup()
    {
        var opts = new XmlSerializerOptions();
        opts.MakeReadOnly();

        // (a) Extra WriteEndElement() & WriteFullEndElement()
        Assert.Throws<InvalidOperationException>(() =>
            ReflectionFastWrite.TrySerializeToString(new ExtraEndModel { Leaf = "x" }, typeof(ExtraEndModel), opts, null, out _));
        Assert.Throws<InvalidOperationException>(() =>
            XmlSerializer.Serialize(new ExtraEndModel { Leaf = "x" }, opts));
        Assert.Throws<InvalidOperationException>(() =>
            ReflectionFastWrite.TrySerializeToString(new ExtraFullEndModel { Leaf = "x" }, typeof(ExtraFullEndModel), opts, null, out _));

        // (b) Extra WriteEndElement() + injected sibling WriteStartElement("Evil")
        Assert.Throws<InvalidOperationException>(() =>
            ReflectionFastWrite.TrySerializeToString(new InjectSiblingModel { Leaf = "x" }, typeof(InjectSiblingModel), opts, null, out _));
        Assert.Throws<InvalidOperationException>(() =>
            XmlSerializer.Serialize(new InjectSiblingModel { Leaf = "x" }, opts));

        // (c) Unclosed WriteStartElement("Child")
        Assert.Throws<InvalidOperationException>(() =>
            ReflectionFastWrite.TrySerializeToString(new UnclosedChildModel { Leaf = "x" }, typeof(UnclosedChildModel), opts, null, out _));
        Assert.Throws<InvalidOperationException>(() =>
            XmlSerializer.Serialize(new UnclosedChildModel { Leaf = "x" }, opts));

        // (d) Unclosed WriteStartAttribute("a")
        Assert.Throws<InvalidOperationException>(() =>
            ReflectionFastWrite.TrySerializeToString(new UnclosedAttrModel { Leaf = "x" }, typeof(UnclosedAttrModel), opts, null, out _));
        Assert.Throws<InvalidOperationException>(() =>
            XmlSerializer.Serialize(new UnclosedAttrModel { Leaf = "x" }, opts));

        // Direct FastConverterBridge buffer-isolation check: nothing written to FastUtf8Buffer on any unbalanced failure.
        XmlConverter[] badConverters =
        [
            new ExtraEndElementConverter(),
            new ExtraFullEndElementConverter(),
            new InjectSiblingAfterEndElementConverter(),
            new UnclosedChildElementConverter(),
            new UnclosedAttributeConverter(),
        ];
        foreach (XmlConverter bad in badConverters)
        {
            byte[] backing = new byte[256];
            var sb = new FastUtf8Buffer(backing);
            try
            {
                bool threw = false;
                try
                {
                    FastConverterBridge.WriteLeafWithConverter(
                        ref sb, bad, "payload", typeof(string), "Leaf", string.Empty, string.Empty, depth: 1, opts);
                }
                catch (InvalidOperationException)
                {
                    threw = true;
                }
                Assert.True(threw);
                Assert.Equal(0, sb.Length);
            }
            finally
            {
                sb.Dispose();
            }
        }
    }

    private sealed class QuotedNamespaceLeafConverter : XmlConverter<string>
    {
        public override string? Read(CoreXmlReader reader, XmlSerializerOptions options)
        {
            string ns = reader.NamespaceURI;
            string text = reader.ReadElementContentAsString();
            return ns + "|" + text;
        }

        public override void Write(CoreXmlWriter writer, string value, XmlSerializerOptions options) =>
            writer.WriteString(value);
    }

    [XmlRoot("R", Namespace = "urn:a\"b")]
    public sealed class QuotedNamespaceLeafModel
    {
        [XmlElement("L", Namespace = "urn:a\"b")]
        [XmlConverter(typeof(QuotedNamespaceLeafConverter))]
        public string? Leaf { get; set; }
    }

    [Fact]
    public void LeafConverter_TightDocumentLimitWithQuotedAncestorNamespace_Succeeds()
    {
        // Single-quoted xmlns='urn:a"b' (32 chars total) re-encodes as <_ xmlns="urn:a&quot;b"><L>ok</L></_> (37 chars).
        // Exact document-length MaxCharactersInDocument must NOT fail spuriously due to synthetic wrapper expansion.
        string xml = "<R xmlns='urn:a\"b'><L>ok</L></R>";
        byte[] bytes = Encoding.UTF8.GetBytes(xml);
        var opts = new XmlSerializerOptions { MaxCharactersInDocument = xml.Length };
        opts.MakeReadOnly();

        var oracle = XmlSerializer.Deserialize<QuotedNamespaceLeafModel>(bytes, GeneralReadOptions(opts))!;
        Assert.Equal("urn:a\"b|ok", oracle.Leaf);

        Assert.True(ReflectionFastRead.TryDeserializeSpan(bytes, typeof(QuotedNamespaceLeafModel), opts, null, out object? obj));
        var parsed = Assert.IsType<QuotedNamespaceLeafModel>(obj);
        Assert.Equal(oracle.Leaf, parsed.Leaf);
    }

    private sealed class NestedWriteLeafConverter : XmlConverter<string>
    {
        public override string? Read(CoreXmlReader reader, XmlSerializerOptions options) => reader.ReadElementContentAsString();
        public override void Write(CoreXmlWriter writer, string value, XmlSerializerOptions options) =>
            XmlSerializer.WriteNestedElement(writer, "Inner", string.Empty, value, typeof(string), options);
    }

    public sealed class NestedWriteLeafModel
    {
        [XmlConverter(typeof(NestedWriteLeafConverter))]
        public string? Leaf { get; set; }
    }

    [Fact]
    public void LeafConverter_CoreWriterAndDirectUtf8_PropagateConverterWriteContextDepth()
    {
        var model = new NestedWriteLeafModel { Leaf = "hello" };

        // MaxDepth = 3 allows Root (0) -> Leaf (1) -> Inner (2) -> succeeds.
        var okOpts = new XmlSerializerOptions { MaxDepth = 3 };
        okOpts.MakeReadOnly();
        string directOk = XmlSerializer.Serialize(model, okOpts);
        Assert.Equal("<NestedWriteLeafModel><Leaf><Inner>hello</Inner></Leaf></NestedWriteLeafModel>", directOk);
        Assert.Equal(directOk, SerializeViaCoreWriter(model, typeof(NestedWriteLeafModel), okOpts));

        // MaxDepth = 2 rejects Inner (depth 2 >= MaxDepth 2) on BOTH direct UTF-8 and CoreWriter paths!
        var tightOpts = new XmlSerializerOptions { MaxDepth = 2 };
        tightOpts.MakeReadOnly();
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Serialize(model, tightOpts));
        Assert.Throws<XmlProcessingException>(() => SerializeViaCoreWriter(model, typeof(NestedWriteLeafModel), tightOpts));
    }
}
