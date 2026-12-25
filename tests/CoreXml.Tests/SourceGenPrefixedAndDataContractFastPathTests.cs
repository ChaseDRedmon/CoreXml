using System.Buffers;
using System.IO.Pipelines;
using System.Runtime.Serialization;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using Xunit;

namespace CoreXml.Tests;

public sealed partial class SourceGenPrefixedAndDataContractFastPathTests
{
    [Fact]
    public void StandardSourceGen_PrefixedXml_Shadowing_And_StrictRejection()
    {
        var ctx = PrefixedSgContext.Default;

        // 1. Prefixed root, prefixed children, prefixed collection items, prefixed unknown skipped element
        const string prefixedXml = """
            <p:Envelope xmlns:p="urn:sg:env" xmlns:u="urn:sg:unknown">
              <u:IgnoreMe><u:Sub>drop</u:Sub></u:IgnoreMe>
              <p:Id>42</p:Id>
              <p:Title>Hello &amp; World</p:Title>
              <p:Inner xmlns:q="urn:sg:inner"><q:Code>7</q:Code><q:Label>ok</q:Label></p:Inner>
              <p:Tags><p:Tag>alpha</p:Tag><p:Tag>beta</p:Tag></p:Tags>
            </p:Envelope>
            """;
        byte[] prefixedBytes = Encoding.UTF8.GetBytes(prefixedXml);
        Assert.True(ctx.TryDeserialize(typeof(PrefixedEnvelope), prefixedBytes, out object? fastObj));
        var env = Assert.IsType<PrefixedEnvelope>(fastObj);
        Assert.Equal(42, env.Id);
        Assert.Equal("Hello & World", env.Title);
        Assert.NotNull(env.Inner);
        Assert.Equal(7, env.Inner!.Code);
        Assert.Equal("ok", env.Inner.Label);
        Assert.Equal(["alpha", "beta"], env.Tags!);

        // 2. Prefix shadowing:
        //    - <p:ShadowInner xmlns:p="urn:sg:inner"> rebinds 'p' for both itself and its children, then outer 'p' resumes urn:sg:env
        //    - <p:Inner> stays in urn:sg:env while leaf <p:Code xmlns:p="urn:sg:inner"> shadows 'p' locally
        const string shadowedXml = """
            <p:Envelope xmlns:p="urn:sg:env">
              <p:Id>99</p:Id>
              <p:ShadowInner xmlns:p="urn:sg:inner"><p:Code>123</p:Code><p:Label>shadow</p:Label></p:ShadowInner>
              <p:Inner><p:Code xmlns:p="urn:sg:inner">456</p:Code><p:Label xmlns:p="urn:sg:inner">leaf</p:Label></p:Inner>
              <p:Title>after-shadow</p:Title>
            </p:Envelope>
            """;
        byte[] shadowedBytes = Encoding.UTF8.GetBytes(shadowedXml);
        Assert.True(ctx.TryDeserialize(typeof(PrefixedEnvelope), shadowedBytes, out object? shadowObj));
        var shadowed = Assert.IsType<PrefixedEnvelope>(shadowObj);
        Assert.Equal(99, shadowed.Id);
        Assert.Equal(123, shadowed.ShadowInner!.Code);
        Assert.Equal("shadow", shadowed.ShadowInner.Label);
        Assert.Equal(456, shadowed.Inner!.Code);
        Assert.Equal("leaf", shadowed.Inner.Label);
        Assert.Equal("after-shadow", shadowed.Title);

        // 3. Wrong namespace bound to prefix must NOT match (TryDeserialize declines, Deserialize throws)
        const string wrongNsXml = "<p:Envelope xmlns:p=\"urn:sg:wrong\"><p:Id>1</p:Id></p:Envelope>";
        Assert.False(ctx.TryDeserialize(typeof(PrefixedEnvelope), Encoding.UTF8.GetBytes(wrongNsXml), out _));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<PrefixedEnvelope>(wrongNsXml, ctx));

        // 4. Unbound prefix must be rejected strictly (TryDeserialize returns false, Deserialize throws)
        const string unboundXml = "<nope:Envelope><nope:Id>1</nope:Id></nope:Envelope>";
        Assert.False(ctx.TryDeserialize(typeof(PrefixedEnvelope), Encoding.UTF8.GetBytes(unboundXml), out _));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<PrefixedEnvelope>(unboundXml, ctx));

        // 5. Malformed QName (multiple colons) must be rejected strictly
        const string malformedQName = "<a:b:Envelope xmlns:a=\"urn:sg:env\"><a:Id>1</a:Id></a:b:Envelope>";
        Assert.False(ctx.TryDeserialize(typeof(PrefixedEnvelope), Encoding.UTF8.GetBytes(malformedQName), out _));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<PrefixedEnvelope>(malformedQName, ctx));
    }

    [Fact]
    public async Task DataContractSourceGen_OnePassFastPaths_ParityAndAllRoutes()
    {
        var ctx = DcFastSgContext.Default;
        var sample = new DcFastOrder
        {
            Id = 77,
            Active = true,
            Total = 1234.56m,
            Ratio = 3.5,
            CreatedUtc = new DateTime(2026, 6, 15, 10, 30, 0, DateTimeKind.Utc),
            Duration = TimeSpan.FromMinutes(15),
            CorrelationId = Guid.Parse("11223344-5566-7788-99aa-bbccddeeff00"),
            Note = "A < B & C > D",
            EmptyNote = "",
            NullNote = null,
            OptionalZero = 0,
            OptionalNull = null,
            RequiredOmitDefault = 0,
            NullableCount = 5,
            NullableMissing = null,
            Payload = [1, 2, 3, 4],
            EmptyPayload = [],
            Buyer = new DcFastCustomer { CustomerId = 9, Name = "Contoso" },
            Tags = ["urgent", "", null, "vip"],
            Scores = [10, null, 30],
            Lines = [new DcFastLine { Sku = "SKU-1", Qty = 2 }, null!, new DcFastLine { Sku = "SKU-2", Qty = 4 }]
        };
        sample.SetSecret(555);

        // Oracle via reflection DataContract resolver (same contract semantics)
        var reflectionOpts = DataContractXmlTypeInfoResolver.CreateOptions();
        string expectedCompact = XmlSerializer.Serialize(sample, reflectionOpts);

        // 1. Direct context fast-path checks: byte[], IBufferWriter, Stream, String, PipeWriter
        Assert.True(ctx.TrySerialize(typeof(DcFastOrder), sample, out byte[]? fastBytes));
        Assert.Equal(expectedCompact, Encoding.UTF8.GetString(fastBytes!));

        var bw = new ArrayBufferWriter<byte>();
        Assert.True(ctx.TrySerialize(typeof(DcFastOrder), sample, bw));
        Assert.Equal(expectedCompact, Encoding.UTF8.GetString(bw.WrittenSpan));

        using (var ms = new MemoryStream())
        {
            Assert.True(ctx.TrySerialize(typeof(DcFastOrder), sample, ms));
            Assert.Equal(expectedCompact, Encoding.UTF8.GetString(ms.ToArray()));
        }

        Assert.True(ctx.TrySerializeToString(typeof(DcFastOrder), sample, out string? fastStr));
        Assert.Equal(expectedCompact, fastStr);

        var pipe = new Pipe();
        Assert.True(ctx.TrySerializeAsync(typeof(DcFastOrder), sample, pipe.Writer, CancellationToken.None, out Task? pipeTask));
        await pipeTask!;
        await pipe.Writer.CompleteAsync();
        var readResult = await pipe.Reader.ReadAsync();
        string pipeText = Encoding.UTF8.GetString(readResult.Buffer.ToArray());
        pipe.Reader.AdvanceTo(readResult.Buffer.End);
        await pipe.Reader.CompleteAsync();
        Assert.Equal(expectedCompact, pipeText);

        // 2. WriteIndented parity
        var indentedReflectionOpts = DataContractXmlTypeInfoResolver.CreateOptions();
        indentedReflectionOpts.WriteIndented = true;
        string expectedIndented = XmlSerializer.Serialize(sample, indentedReflectionOpts);
        var indentedCtx = new DcFastSgContext(new XmlSerializerOptions { WriteIndented = true });
        Assert.True(indentedCtx.TrySerializeToString(typeof(DcFastOrder), sample, out string? actualIndented));
        Assert.Equal(expectedIndented, actualIndented);

        // 3. FastRead round-trip on default wire output AND prefixed SOAP/WCF wire output
        Assert.True(ctx.TryDeserialize(typeof(DcFastOrder), fastBytes!, out object? rtObj));
        AssertOrderEqual(sample, Assert.IsType<DcFastOrder>(rtObj));

        // Prefixed WCF-style DataContract XML with unknown element and i:nil
        const string prefixedDcXml = """
            <ns0:DcFastOrder xmlns:ns0="urn:dc:fast:orders"
                             xmlns:c="urn:dc:fast:customers"
                             xmlns:a="http://schemas.microsoft.com/2003/10/Serialization/Arrays"
                             xmlns:i="http://www.w3.org/2001/XMLSchema-instance">
              <ns0:UnknownExtra><ns0:Inner>ignored</ns0:Inner></ns0:UnknownExtra>
              <ns0:Active>true</ns0:Active>
              <ns0:Buyer><c:CustomerId>9</c:CustomerId><c:Name>Contoso</c:Name></ns0:Buyer>
              <ns0:CorrelationId>11223344-5566-7788-99aa-bbccddeeff00</ns0:CorrelationId>
              <ns0:CreatedUtc>2026-06-15T10:30:00Z</ns0:CreatedUtc>
              <ns0:Duration>PT15M</ns0:Duration>
              <ns0:EmptyNote />
              <ns0:EmptyPayload />
              <ns0:Id>77</ns0:Id>
              <ns0:Lines>
                <ns0:DcFastLine><ns0:Qty>2</ns0:Qty><ns0:Sku>SKU-1</ns0:Sku></ns0:DcFastLine>
                <ns0:DcFastLine i:nil="true" />
                <ns0:DcFastLine><ns0:Qty>4</ns0:Qty><ns0:Sku>SKU-2</ns0:Sku></ns0:DcFastLine>
              </ns0:Lines>
              <ns0:Note>A &lt; B &amp; C &gt; D</ns0:Note>
              <ns0:NullNote i:nil="true" />
              <ns0:NullableCount>5</ns0:NullableCount>
              <ns0:NullableMissing i:nil="true" />
              <ns0:Payload>AQIDBA==</ns0:Payload>
              <ns0:Ratio>3.5</ns0:Ratio>
              <ns0:RequiredOmitDefault>0</ns0:RequiredOmitDefault>
              <ns0:Scores><a:int>10</a:int><a:int i:nil="true" /><a:int>30</a:int></ns0:Scores>
              <ns0:Secret>555</ns0:Secret>
              <ns0:Tags><a:string>urgent</a:string><a:string /><a:string i:nil="true" /><a:string>vip</a:string></ns0:Tags>
              <ns0:Total>1234.56</ns0:Total>
            </ns0:DcFastOrder>
            """;
        Assert.True(ctx.TryDeserialize(typeof(DcFastOrder), Encoding.UTF8.GetBytes(prefixedDcXml), out object? prefixedObj));
        AssertOrderEqual(sample, Assert.IsType<DcFastOrder>(prefixedObj));

        // 4. Self-closing empty root hits fast read
        byte[] emptyCustomerXml = Encoding.UTF8.GetBytes("<c:DcFastCustomer xmlns:c=\"urn:dc:fast:customers\" />");
        Assert.True(ctx.TryDeserialize(typeof(DcFastCustomer), emptyCustomerXml, out object? emptyCustObj));
        var emptyCust = Assert.IsType<DcFastCustomer>(emptyCustObj);
        Assert.Equal(0, emptyCust.CustomerId);
        Assert.Null(emptyCust.Name);

        // 5. Missing required member declines fast read and throws via general path
        byte[] missingReqXml = Encoding.UTF8.GetBytes("<DcFastOrder xmlns=\"urn:dc:fast:orders\"><Id>1</Id></DcFastOrder>");
        Assert.False(ctx.TryDeserialize(typeof(DcFastOrder), missingReqXml, out _));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<DcFastOrder>(missingReqXml, ctx));
    }

    [Fact]
    public void DataContractSourceGen_IneligibleModelsAndCustomConverters_FallBackCleanly()
    {
        var ctx = DcFastSgContext.Default;

        // IsReference = true declines fast path and still round-trips via metadata
        var refModel = new DcRefItem { Name = "shared" };
        Assert.False(ctx.TrySerialize(typeof(DcRefItem), refModel, out _));
        string refXml = XmlSerializer.Serialize(refModel, ctx);
        var refRt = XmlSerializer.Deserialize<DcRefItem>(refXml, ctx);
        Assert.Equal("shared", refRt!.Name);

        // Model with DateTimeOffset engages fast path and preserves DataContract <DateTime>+<OffsetMinutes> format
        var dtoModel = new DcWithDateTimeOffset { Stamp = new DateTimeOffset(2026, 3, 4, 5, 6, 7, TimeSpan.FromHours(-5)) };
        Assert.True(ctx.TrySerialize(typeof(DcWithDateTimeOffset), dtoModel, out byte[]? dtoFastBytes));
        string dtoXml = XmlSerializer.Serialize(dtoModel, ctx);
        Assert.Equal(dtoXml, Encoding.UTF8.GetString(dtoFastBytes!));
        Assert.Contains("<DateTime", dtoXml, StringComparison.Ordinal);
        Assert.Contains("OffsetMinutes", dtoXml, StringComparison.Ordinal);
        Assert.True(ctx.TryDeserialize(typeof(DcWithDateTimeOffset), dtoFastBytes!, out object? dtoFastRt));
        Assert.Equal(dtoModel.Stamp, Assert.IsType<DcWithDateTimeOffset>(dtoFastRt).Stamp);
        var dtoRt = XmlSerializer.Deserialize<DcWithDateTimeOffset>(dtoXml, ctx);
        Assert.Equal(dtoModel.Stamp, dtoRt!.Stamp);

        // Cyclic graph declines fast write (falls back cleanly), hits fast read on class Pending
        var node = new DcCyclicNode { Value = 1, Next = new DcCyclicNode { Value = 2 } };
        Assert.False(ctx.TrySerialize(typeof(DcCyclicNode), node, out _));
        string nodeXml = XmlSerializer.Serialize(node, ctx);
        Assert.True(ctx.TryDeserialize(typeof(DcCyclicNode), Encoding.UTF8.GetBytes(nodeXml), out object? nodeRtObj));
        var nodeRt = Assert.IsType<DcCyclicNode>(nodeRtObj);
        Assert.Equal(1, nodeRt.Value);
        Assert.Equal(2, nodeRt.Next!.Value);

        // Custom converter on user options declines fast path and runs converter
        var customConverter = new CountingCustomerConverter();
        var customOpts = new XmlSerializerOptions();
        customOpts.Converters.Add(customConverter);
        var customCtx = new DcFastSgContext(customOpts);
        Assert.False(customCtx.TrySerialize(typeof(DcFastCustomer), new DcFastCustomer { CustomerId = 1, Name = "X" }, out _));
        string customXml = XmlSerializer.Serialize(new DcFastCustomer { CustomerId = 1, Name = "X" }, customCtx);
        Assert.Equal(1, customConverter.Writes);
        Assert.Contains("CUSTOM", customXml, StringComparison.Ordinal);

        // TrySerializeAsync must decline for null/wrong-type EVEN WHEN CancellationToken is already canceled
        using var canceledCts = new CancellationTokenSource();
        canceledCts.Cancel();
        var dummyPipe = new Pipe();
        Assert.False(ctx.TrySerializeAsync(typeof(DcFastCustomer), null, dummyPipe.Writer, canceledCts.Token, out _));
        Assert.False(ctx.TrySerializeAsync(typeof(DcFastCustomer), "wrong-type", dummyPipe.Writer, canceledCts.Token, out _));
    }

    [Fact]
    public async Task DataContractSourceGen_EndToEndSerializerRoutes_AndEdgeCases()
    {
        var ctx = DcFastSgContext.Default;
        var sample = new DcFastOrder
        {
            Id = 88,
            Active = true,
            Total = 10.5m,
            Ratio = 1.25,
            CreatedUtc = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc),
            Duration = TimeSpan.FromSeconds(30),
            CorrelationId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"),
            Note = "end-to-end",
            EmptyNote = "",
            NullNote = null,
            RequiredOmitDefault = 1,
            NullableCount = 2,
            Payload = [9, 8],
            EmptyPayload = [],
            Buyer = new DcFastCustomer { CustomerId = 4, Name = "Fabrikam" },
            Tags = ["a", null],
            Scores = [1, null],
            Lines = [new DcFastLine { Sku = "X", Qty = 1 }]
        };
        sample.SetSecret(42);

        // 1. End-to-end XmlSerializer.Serialize / SerializeAsync -> Deserialize / DeserializeAsync (including TryDeserializeFast)
        byte[] bytes = XmlSerializer.SerializeToUtf8Bytes(sample, ctx);
        Assert.True(ctx.TryDeserializeFast(typeof(DcFastOrder), bytes, out object? viaFast));
        Assert.Equal(88, Assert.IsType<DcFastOrder>(viaFast).Id);

        Assert.Equal(88, XmlSerializer.Deserialize<DcFastOrder>(bytes.AsSpan(), ctx)!.Id);
        Assert.Equal(88, XmlSerializer.Deserialize<DcFastOrder>(Encoding.UTF8.GetString(bytes), ctx)!.Id);
        using (var ms = new MemoryStream(bytes))
            Assert.Equal(88, XmlSerializer.Deserialize<DcFastOrder>(ms, ctx)!.Id);

        var pipe = new Pipe();
        await XmlSerializer.SerializeAsync(pipe.Writer, sample, ctx);
        await pipe.Writer.CompleteAsync();
        var asyncRt = await XmlSerializer.DeserializeAsync<DcFastOrder>(pipe.Reader, ctx);
        Assert.NotNull(asyncRt);
        Assert.Equal(88, asyncRt!.Id);
        Assert.Equal(42, asyncRt.GetSecret());

        using (var asyncMs = new MemoryStream())
        {
            await XmlSerializer.SerializeAsync(asyncMs, sample, ctx);
            Assert.Equal(bytes, asyncMs.ToArray());
        }

        // 2. Shadowed (new) base [DataMember] & non-public nullable List<string?> round-trip on fast path
        var derivedShadow = new DcShadowDerived { Code = "derived" };
        ((DcShadowBase)derivedShadow).Code = "base";
        derivedShadow.SetNotes(["n1", null, "n2"]);
        Assert.True(ctx.TrySerialize(typeof(DcShadowDerived), derivedShadow, out byte[]? shadowBytes));
        Assert.True(ctx.TryDeserializeFast(typeof(DcShadowDerived), shadowBytes!, out object? shadowRtObj));
        var shadowRt = Assert.IsType<DcShadowDerived>(shadowRtObj);
        Assert.Equal("derived", shadowRt.Code);
        Assert.Equal("base", ((DcShadowBase)shadowRt).Code);
        Assert.Equal(["n1", null, "n2"], shadowRt.GetNotes()!);

        // 3. Custom IEnumerable subclass (not [CollectionDataContract]) must NOT be misclassified as POCO
        var customList = new DcCustomIntList { 10, 20, 30 };
        var listHolder = new DcCustomListHolder { Numbers = customList };
        Assert.False(ctx.TrySerialize(typeof(DcCustomListHolder), listHolder, out _));
        string listXml = XmlSerializer.Serialize(listHolder, ctx);
        Assert.Contains(">10<", listXml, StringComparison.Ordinal);
        Assert.Contains(">30<", listXml, StringComparison.Ordinal);
        Assert.DoesNotContain("Capacity", listXml, StringComparison.Ordinal);

        // 4. Public init-only [DataMember] engages fast read via UnsafeAccessor setter and round-trips cleanly
        var initModel = new DcInitOnlyModel { Label = "init-ok" };
        byte[] initBytes = Encoding.UTF8.GetBytes(XmlSerializer.Serialize(initModel, ctx));
        Assert.True(ctx.TryDeserialize(typeof(DcInitOnlyModel), initBytes, out object? initFastObj));
        Assert.Equal("init-ok", Assert.IsType<DcInitOnlyModel>(initFastObj).Label);
        Assert.Equal("init-ok", XmlSerializer.Deserialize<DcInitOnlyModel>(initBytes.AsSpan(), ctx)!.Label);

        // 5. GenerationMode = Metadata (per-type & context-wide) must exclude fast paths without omitting nested data
        var metaCtx = DcMetadataOnlyContext.Default;
        Assert.False(metaCtx.TrySerialize(typeof(DcFastCustomer), sample.Buyer, out _));
        Assert.False(metaCtx.TryDeserialize(typeof(DcFastCustomer), Encoding.UTF8.GetBytes("<DcFastCustomer xmlns=\"urn:dc:fast:customers\"><CustomerId>4</CustomerId></DcFastCustomer>"), out _));

        var mixedCtx = DcMixedModeContext.Default;
        var mixedOuter = new DcMixedOuter { Inner = new DcMixedInner { Text = "must-not-vanish" } };
        Assert.False(mixedCtx.TrySerialize(typeof(DcMixedOuter), mixedOuter, out _));
        string mixedXml = XmlSerializer.Serialize(mixedOuter, mixedCtx);
        Assert.Contains("must-not-vanish", mixedXml, StringComparison.Ordinal);
        Assert.Equal("must-not-vanish", XmlSerializer.Deserialize<DcMixedOuter>(mixedXml, mixedCtx)!.Inner!.Text);

        // 6. MaxDepth == 64 boundary with collection at depth 63 (items at depth 65 must decline & throw)
        var sb = new StringBuilder();
        for (int d = 0; d < 62; d++)
            sb.Append(d == 0 ? "<DcCyclicListNode xmlns=\"urn:dc:fast:orders\"><Next>" : "<Next>");
        sb.Append("<Items><string xmlns=\"http://schemas.microsoft.com/2003/10/Serialization/Arrays\">too-deep</string></Items>");
        for (int d = 0; d < 62; d++)
            sb.Append(d == 61 ? "</DcCyclicListNode>" : "</Next>");
        byte[] deepBytes = Encoding.UTF8.GetBytes(sb.ToString());
        Assert.False(ctx.TryDeserialize(typeof(DcCyclicListNode), deepBytes, out _));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<DcCyclicListNode>(deepBytes.AsSpan(), ctx));
    }

    private static void AssertOrderEqual(DcFastOrder expected, DcFastOrder actual)
    {
        Assert.Equal(expected.Id, actual.Id);
        Assert.Equal(expected.Active, actual.Active);
        Assert.Equal(expected.Total, actual.Total);
        Assert.Equal(expected.Ratio, actual.Ratio);
        Assert.Equal(expected.CreatedUtc, actual.CreatedUtc);
        Assert.Equal(expected.Duration, actual.Duration);
        Assert.Equal(expected.CorrelationId, actual.CorrelationId);
        Assert.Equal(expected.Note, actual.Note);
        Assert.Equal(expected.EmptyNote, actual.EmptyNote);
        Assert.Equal(expected.NullNote, actual.NullNote);
        Assert.Equal(expected.OptionalZero, actual.OptionalZero);
        Assert.Equal(expected.OptionalNull, actual.OptionalNull);
        Assert.Equal(expected.RequiredOmitDefault, actual.RequiredOmitDefault);
        Assert.Equal(expected.NullableCount, actual.NullableCount);
        Assert.Equal(expected.NullableMissing, actual.NullableMissing);
        Assert.Equal(expected.Payload, actual.Payload);
        Assert.Equal(expected.EmptyPayload, actual.EmptyPayload);
        Assert.Equal(expected.GetSecret(), actual.GetSecret());
        Assert.Equal(expected.Buyer!.CustomerId, actual.Buyer!.CustomerId);
        Assert.Equal(expected.Buyer.Name, actual.Buyer.Name);
        Assert.Equal(expected.Tags!, actual.Tags!);
        Assert.Equal(expected.Scores!, actual.Scores!);
        Assert.Equal(3, actual.Lines!.Count);
        Assert.Equal("SKU-1", actual.Lines[0]!.Sku);
        Assert.Equal(2, actual.Lines[0]!.Qty);
        Assert.Null(actual.Lines[1]);
        Assert.Equal("SKU-2", actual.Lines[2]!.Sku);
        Assert.Equal(4, actual.Lines[2]!.Qty);
    }

    private sealed class CountingCustomerConverter : XmlConverter<DcFastCustomer>
    {
        public int Writes { get; private set; }
        public override DcFastCustomer? Read(CoreXmlReader reader, XmlSerializerOptions options) => new() { Name = reader.ReadElementContentAsString() };
        public override void Write(CoreXmlWriter writer, DcFastCustomer value, XmlSerializerOptions options)
        {
            Writes++;
            writer.WriteString("CUSTOM:" + value.Name);
        }
    }
}

[XmlRoot("Envelope", Namespace = "urn:sg:env")]
public sealed class PrefixedEnvelope
{
    [XmlElement("Id", Namespace = "urn:sg:env")]
    public int Id { get; set; }

    [XmlElement("Title", Namespace = "urn:sg:env")]
    public string? Title { get; set; }

    [XmlElement("Inner", Namespace = "urn:sg:env")]
    public PrefixedInner? Inner { get; set; }

    [XmlElement("ShadowInner", Namespace = "urn:sg:inner")]
    public PrefixedInner? ShadowInner { get; set; }

    [XmlElement("Tags", Namespace = "urn:sg:env")]
    [XmlArrayItem("Tag", Namespace = "urn:sg:env")]
    public List<string>? Tags { get; set; }
}

public sealed class PrefixedInner
{
    [XmlElement("Code", Namespace = "urn:sg:inner")]
    public int Code { get; set; }

    [XmlElement("Label", Namespace = "urn:sg:inner")]
    public string? Label { get; set; }
}

[XmlSerializable(typeof(PrefixedEnvelope))]
public partial class PrefixedSgContext : XmlSerializerContext
{
}

[DataContract(Namespace = "urn:dc:fast:orders")]
public sealed class DcFastOrder
{
    [DataMember] public int Id { get; set; }
    [DataMember] public bool Active { get; set; }
    [DataMember] public decimal Total { get; set; }
    [DataMember] public double Ratio { get; set; }
    [DataMember] public DateTime CreatedUtc { get; set; }
    [DataMember] public TimeSpan Duration { get; set; }
    [DataMember] public Guid CorrelationId { get; set; }
    [DataMember] public string? Note { get; set; }
    [DataMember] public string? EmptyNote { get; set; }
    [DataMember] public string? NullNote { get; set; }
    [DataMember(EmitDefaultValue = false)] public int OptionalZero { get; set; }
    [DataMember(EmitDefaultValue = false)] public string? OptionalNull { get; set; }
    [DataMember(IsRequired = true, EmitDefaultValue = false)] public int RequiredOmitDefault { get; set; }
    [DataMember] public int? NullableCount { get; set; }
    [DataMember] public int? NullableMissing { get; set; }
    [DataMember] public byte[]? Payload { get; set; }
    [DataMember] public byte[]? EmptyPayload { get; set; }
    [DataMember] public DcFastCustomer? Buyer { get; set; }
    [DataMember] public string?[]? Tags { get; set; }
    [DataMember] public int?[]? Scores { get; set; }
    [DataMember] public List<DcFastLine>? Lines { get; set; }
    [DataMember(Name = "Secret")] private int _secret;

    public int GetSecret() => _secret;
    public void SetSecret(int v) => _secret = v;
}

[DataContract(Namespace = "urn:dc:fast:customers")]
public sealed class DcFastCustomer
{
    [DataMember] public int CustomerId { get; set; }
    [DataMember] public string? Name { get; set; }
}

[DataContract(Namespace = "urn:dc:fast:orders")]
public sealed class DcFastLine
{
    [DataMember] public string? Sku { get; set; }
    [DataMember] public int Qty { get; set; }
}

[DataContract(Namespace = "urn:dc:fast:orders", IsReference = true)]
public sealed class DcRefItem
{
    [DataMember] public string? Name { get; set; }
}

[DataContract(Namespace = "urn:dc:fast:orders")]
public sealed class DcWithDateTimeOffset
{
    [DataMember] public DateTimeOffset Stamp { get; set; }
}

[DataContract(Namespace = "urn:dc:fast:orders")]
public sealed class DcCyclicNode
{
    [DataMember] public int Value { get; set; }
    [DataMember] public DcCyclicNode? Next { get; set; }
}

[DataContract(Namespace = "urn:dc:fast:orders")]
public sealed class DcCyclicListNode
{
    [DataMember] public DcCyclicListNode? Next { get; set; }
    [DataMember] public List<string>? Items { get; set; }
}

[DataContract(Namespace = "urn:dc:fast:base")]
public class DcShadowBase
{
    [DataMember(Name = "BaseCode")] public string? Code { get; set; }
}

[DataContract(Namespace = "urn:dc:fast:derived")]
public sealed class DcShadowDerived : DcShadowBase
{
    [DataMember(Name = "DerivedCode")] public new string? Code { get; set; }
    [DataMember(Name = "Notes")] private List<string?>? _notes;
    public List<string?>? GetNotes() => _notes;
    public void SetNotes(List<string?>? value) => _notes = value;
}

public sealed class DcCustomIntList : List<int>
{
}

[DataContract(Namespace = "urn:dc:fast:orders")]
public sealed class DcCustomListHolder
{
    [DataMember] public DcCustomIntList? Numbers { get; set; }
}

[DataContract(Namespace = "urn:dc:fast:orders")]
public sealed class DcInitOnlyModel
{
    [DataMember] public string? Label { get; init; }
}

[DataContract(Namespace = "urn:dc:fast:orders")]
public sealed class DcMixedInner
{
    [DataMember] public string? Text { get; set; }
}

[DataContract(Namespace = "urn:dc:fast:orders")]
public sealed class DcMixedOuter
{
    [DataMember] public DcMixedInner? Inner { get; set; }
}

[XmlSourceGenerationOptions(UseDataContractAttributes = true)]
[XmlSerializable(typeof(DcFastOrder))]
[XmlSerializable(typeof(DcFastCustomer))]
[XmlSerializable(typeof(DcRefItem))]
[XmlSerializable(typeof(DcWithDateTimeOffset))]
[XmlSerializable(typeof(DcCyclicNode))]
[XmlSerializable(typeof(DcCyclicListNode))]
[XmlSerializable(typeof(DcShadowDerived))]
[XmlSerializable(typeof(DcCustomListHolder))]
[XmlSerializable(typeof(DcInitOnlyModel))]
public partial class DcFastSgContext : XmlSerializerContext
{
}

[XmlSourceGenerationOptions(UseDataContractAttributes = true, GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(DcFastCustomer))]
public partial class DcMetadataOnlyContext : XmlSerializerContext
{
}

[XmlSourceGenerationOptions(UseDataContractAttributes = true)]
[XmlSerializable(typeof(DcMixedOuter))]
[XmlSerializable(typeof(DcMixedInner), GenerationMode = XmlSourceGenerationMode.Metadata)]
public partial class DcMixedModeContext : XmlSerializerContext
{
}
