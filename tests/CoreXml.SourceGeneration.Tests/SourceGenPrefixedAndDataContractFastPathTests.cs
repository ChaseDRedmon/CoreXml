using System.Buffers;
using System.IO.Pipelines;
using System.Runtime.Serialization;
using System.Text;
using CoreXml.Serialization;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed partial class SourceGenPrefixedAndDataContractFastPathTests
{
    [Test]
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
        ctx.TryDeserialize(typeof(PrefixedEnvelope), prefixedBytes, out object? fastObj).ShouldBeTrue();
        var env = fastObj.ShouldBeOfType<PrefixedEnvelope>();
        env.Id.ShouldBe(42);
        env.Title.ShouldBe("Hello & World");
        env.Inner.ShouldNotBeNull();
        env.Inner!.Code.ShouldBe(7);
        env.Inner.Label.ShouldBe("ok");
        (env.Tags!).ShouldBe(["alpha", "beta"]);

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
        ctx.TryDeserialize(typeof(PrefixedEnvelope), shadowedBytes, out object? shadowObj).ShouldBeTrue();
        var shadowed = shadowObj.ShouldBeOfType<PrefixedEnvelope>();
        shadowed.Id.ShouldBe(99);
        shadowed.ShadowInner!.Code.ShouldBe(123);
        shadowed.ShadowInner.Label.ShouldBe("shadow");
        shadowed.Inner!.Code.ShouldBe(456);
        shadowed.Inner.Label.ShouldBe("leaf");
        shadowed.Title.ShouldBe("after-shadow");

        // 3. Wrong namespace bound to prefix must NOT match (TryDeserialize declines, Deserialize throws)
        const string wrongNsXml = "<p:Envelope xmlns:p=\"urn:sg:wrong\"><p:Id>1</p:Id></p:Envelope>";
        ctx.TryDeserialize(typeof(PrefixedEnvelope), Encoding.UTF8.GetBytes(wrongNsXml), out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<PrefixedEnvelope>(wrongNsXml, ctx));

        // 4. Unbound prefix must be rejected strictly (TryDeserialize returns false, Deserialize throws)
        const string unboundXml = "<nope:Envelope><nope:Id>1</nope:Id></nope:Envelope>";
        ctx.TryDeserialize(typeof(PrefixedEnvelope), Encoding.UTF8.GetBytes(unboundXml), out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<PrefixedEnvelope>(unboundXml, ctx));

        // 5. Malformed QName (multiple colons) must be rejected strictly
        const string malformedQName = "<a:b:Envelope xmlns:a=\"urn:sg:env\"><a:Id>1</a:Id></a:b:Envelope>";
        ctx.TryDeserialize(typeof(PrefixedEnvelope), Encoding.UTF8.GetBytes(malformedQName), out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<PrefixedEnvelope>(malformedQName, ctx));
    }

    [Test]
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
        ctx.TrySerialize(typeof(DcFastOrder), sample, out byte[]? fastBytes).ShouldBeTrue();
        Encoding.UTF8.GetString(fastBytes!).ShouldBe(expectedCompact);

        var bw = new ArrayBufferWriter<byte>();
        ctx.TrySerialize(typeof(DcFastOrder), sample, bw).ShouldBeTrue();
        Encoding.UTF8.GetString(bw.WrittenSpan).ShouldBe(expectedCompact);

        using (var ms = new MemoryStream())
        {
            ctx.TrySerialize(typeof(DcFastOrder), sample, ms).ShouldBeTrue();
            Encoding.UTF8.GetString(ms.ToArray()).ShouldBe(expectedCompact);
        }

        ctx.TrySerializeToString(typeof(DcFastOrder), sample, out string? fastStr).ShouldBeTrue();
        fastStr.ShouldBe(expectedCompact);

        var pipe = new Pipe();
        ctx.TrySerializeAsync(typeof(DcFastOrder), sample, pipe.Writer, CancellationToken.None, out Task? pipeTask).ShouldBeTrue();
        await pipeTask!;
        await pipe.Writer.CompleteAsync();
        var readResult = await pipe.Reader.ReadAsync();
        string pipeText = Encoding.UTF8.GetString(readResult.Buffer.ToArray());
        pipe.Reader.AdvanceTo(readResult.Buffer.End);
        await pipe.Reader.CompleteAsync();
        pipeText.ShouldBe(expectedCompact);

        // 2. WriteIndented parity
        var indentedReflectionOpts = DataContractXmlTypeInfoResolver.CreateOptions();
        indentedReflectionOpts.WriteIndented = true;
        string expectedIndented = XmlSerializer.Serialize(sample, indentedReflectionOpts);
        var indentedCtx = new DcFastSgContext(new XmlSerializerOptions { WriteIndented = true });
        indentedCtx.TrySerializeToString(typeof(DcFastOrder), sample, out string? actualIndented).ShouldBeTrue();
        actualIndented.ShouldBe(expectedIndented);

        // 3. FastRead round-trip on default wire output AND prefixed SOAP/WCF wire output
        ctx.TryDeserialize(typeof(DcFastOrder), fastBytes!, out object? rtObj).ShouldBeTrue();
        AssertOrderEqual(sample, rtObj.ShouldBeOfType<DcFastOrder>());

        // Prefixed WCF-style DataContract XML with unknown element and i:nil
        const string prefixedDcXml = """
            <ns0:DcFastOrder xmlns:ns0="urn:dc:fast:orders"
                             xmlns:c="urn:dc:fast:customers"
                             xmlns:a="http://schemas.microsoft.com/2003/10/Serialization/Arrays"
                             xmlns:s="http://schemas.datacontract.org/2004/07/System"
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
              <ns0:Scores><s:int>10</s:int><s:int i:nil="true" /><s:int>30</s:int></ns0:Scores>
              <ns0:Secret>555</ns0:Secret>
              <ns0:Tags><a:string>urgent</a:string><a:string /><a:string i:nil="true" /><a:string>vip</a:string></ns0:Tags>
              <ns0:Total>1234.56</ns0:Total>
            </ns0:DcFastOrder>
            """;
        ctx.TryDeserialize(typeof(DcFastOrder), Encoding.UTF8.GetBytes(prefixedDcXml), out object? prefixedObj).ShouldBeTrue();
        AssertOrderEqual(sample, prefixedObj.ShouldBeOfType<DcFastOrder>());

        // 4. Self-closing empty root hits fast read
        byte[] emptyCustomerXml = Encoding.UTF8.GetBytes("<c:DcFastCustomer xmlns:c=\"urn:dc:fast:customers\" />");
        ctx.TryDeserialize(typeof(DcFastCustomer), emptyCustomerXml, out object? emptyCustObj).ShouldBeTrue();
        var emptyCust = emptyCustObj.ShouldBeOfType<DcFastCustomer>();
        emptyCust.CustomerId.ShouldBe(0);
        emptyCust.Name.ShouldBeNull();

        // 5. Missing required member declines fast read and throws via general path
        byte[] missingReqXml = Encoding.UTF8.GetBytes("<DcFastOrder xmlns=\"urn:dc:fast:orders\"><Id>1</Id></DcFastOrder>");
        ctx.TryDeserialize(typeof(DcFastOrder), missingReqXml, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<DcFastOrder>(missingReqXml, ctx));
    }

    [Test]
    public void DataContractSourceGen_IneligibleModelsAndCustomConverters_FallBackCleanly()
    {
        var ctx = DcFastSgContext.Default;

        // IsReference = true declines fast path and still round-trips via metadata
        var refModel = new DcRefItem { Name = "shared" };
        ctx.TrySerialize(typeof(DcRefItem), refModel, out _).ShouldBeFalse();
        string refXml = XmlSerializer.Serialize(refModel, ctx);
        var refRt = XmlSerializer.Deserialize<DcRefItem>(refXml, ctx);
        refRt!.Name.ShouldBe("shared");

        // Model with DateTimeOffset engages fast path and preserves DataContract <DateTime>+<OffsetMinutes> format
        var dtoModel = new DcWithDateTimeOffset { Stamp = new DateTimeOffset(2026, 3, 4, 5, 6, 7, TimeSpan.FromHours(-5)) };
        ctx.TrySerialize(typeof(DcWithDateTimeOffset), dtoModel, out byte[]? dtoFastBytes).ShouldBeTrue();
        string dtoXml = XmlSerializer.Serialize(dtoModel, ctx);
        Encoding.UTF8.GetString(dtoFastBytes!).ShouldBe(dtoXml);
        dtoXml.ShouldContain("<DateTime",Shouldly.Case.Sensitive);
        dtoXml.ShouldContain("OffsetMinutes",Shouldly.Case.Sensitive);
        ctx.TryDeserialize(typeof(DcWithDateTimeOffset), dtoFastBytes!, out object? dtoFastRt).ShouldBeTrue();
        dtoFastRt.ShouldBeOfType<DcWithDateTimeOffset>().Stamp.ShouldBe(dtoModel.Stamp);
        var dtoRt = XmlSerializer.Deserialize<DcWithDateTimeOffset>(dtoXml, ctx);
        dtoRt!.Stamp.ShouldBe(dtoModel.Stamp);

        // Cyclic graph declines fast write (falls back cleanly), hits fast read on class Pending
        var node = new DcCyclicNode { Value = 1, Next = new DcCyclicNode { Value = 2 } };
        ctx.TrySerialize(typeof(DcCyclicNode), node, out _).ShouldBeFalse();
        string nodeXml = XmlSerializer.Serialize(node, ctx);
        ctx.TryDeserialize(typeof(DcCyclicNode), Encoding.UTF8.GetBytes(nodeXml), out object? nodeRtObj).ShouldBeTrue();
        var nodeRt = nodeRtObj.ShouldBeOfType<DcCyclicNode>();
        nodeRt.Value.ShouldBe(1);
        nodeRt.Next!.Value.ShouldBe(2);

        // Custom converter on user options declines fast path and runs converter
        var customConverter = new CountingCustomerConverter();
        var customOpts = new XmlSerializerOptions();
        customOpts.Converters.Add(customConverter);
        var customCtx = new DcFastSgContext(customOpts);
        customCtx.TrySerialize(typeof(DcFastCustomer), new DcFastCustomer { CustomerId = 1, Name = "X" }, out _).ShouldBeFalse();
        string customXml = XmlSerializer.Serialize(new DcFastCustomer { CustomerId = 1, Name = "X" }, customCtx);
        customConverter.Writes.ShouldBe(1);
        customXml.ShouldContain("CUSTOM",Shouldly.Case.Sensitive);

        // TrySerializeAsync must decline for null/wrong-type EVEN WHEN CancellationToken is already canceled
        using var canceledCts = new CancellationTokenSource();
        canceledCts.Cancel();
        var dummyPipe = new Pipe();
        ctx.TrySerializeAsync(typeof(DcFastCustomer), null, dummyPipe.Writer, canceledCts.Token, out _).ShouldBeFalse();
        ctx.TrySerializeAsync(typeof(DcFastCustomer), "wrong-type", dummyPipe.Writer, canceledCts.Token, out _).ShouldBeFalse();
    }

    [Test]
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
        ctx.TryDeserializeFast(typeof(DcFastOrder), bytes, out object? viaFast).ShouldBeTrue();
        viaFast.ShouldBeOfType<DcFastOrder>().Id.ShouldBe(88);

        XmlSerializer.Deserialize<DcFastOrder>(bytes.AsSpan(), ctx)!.Id.ShouldBe(88);
        XmlSerializer.Deserialize<DcFastOrder>(Encoding.UTF8.GetString(bytes), ctx)!.Id.ShouldBe(88);
        using (var ms = new MemoryStream(bytes))
            XmlSerializer.Deserialize<DcFastOrder>(ms, ctx)!.Id.ShouldBe(88);

        var pipe = new Pipe();
        await XmlSerializer.SerializeAsync(pipe.Writer, sample, ctx);
        await pipe.Writer.CompleteAsync();
        var asyncRt = await XmlSerializer.DeserializeAsync<DcFastOrder>(pipe.Reader, ctx);
        asyncRt.ShouldNotBeNull();
        (asyncRt!.Id).ShouldBe(88);
        asyncRt.GetSecret().ShouldBe(42);

        using (var asyncMs = new MemoryStream())
        {
            await XmlSerializer.SerializeAsync(asyncMs, sample, ctx);
            asyncMs.ToArray().ShouldBe(bytes);
        }

        // 2. Shadowed (new) base [DataMember] & non-public nullable List<string?> round-trip on fast path
        var derivedShadow = new DcShadowDerived { Code = "derived" };
        ((DcShadowBase)derivedShadow).Code = "base";
        derivedShadow.SetNotes(["n1", null, "n2"]);
        ctx.TrySerialize(typeof(DcShadowDerived), derivedShadow, out byte[]? shadowBytes).ShouldBeTrue();
        ctx.TryDeserializeFast(typeof(DcShadowDerived), shadowBytes!, out object? shadowRtObj).ShouldBeTrue();
        var shadowRt = shadowRtObj.ShouldBeOfType<DcShadowDerived>();
        shadowRt.Code.ShouldBe("derived");
        ((DcShadowBase)shadowRt).Code.ShouldBe("base");
        (shadowRt.GetNotes()!).ShouldBe(["n1", null, "n2"]);

        // 3. Custom IEnumerable subclass (not [CollectionDataContract]) must NOT be misclassified as POCO
        var customList = new DcCustomIntList { 10, 20, 30 };
        var listHolder = new DcCustomListHolder { Numbers = customList };
        ctx.TrySerialize(typeof(DcCustomListHolder), listHolder, out _).ShouldBeFalse();
        string listXml = XmlSerializer.Serialize(listHolder, ctx);
        listXml.ShouldContain(">10<",Shouldly.Case.Sensitive);
        listXml.ShouldContain(">30<",Shouldly.Case.Sensitive);
        listXml.ShouldNotContain("Capacity",Shouldly.Case.Sensitive);

        // 4. Public init-only [DataMember] engages fast read via UnsafeAccessor setter and round-trips cleanly
        var initModel = new DcInitOnlyModel { Label = "init-ok" };
        byte[] initBytes = Encoding.UTF8.GetBytes(XmlSerializer.Serialize(initModel, ctx));
        ctx.TryDeserialize(typeof(DcInitOnlyModel), initBytes, out object? initFastObj).ShouldBeTrue();
        initFastObj.ShouldBeOfType<DcInitOnlyModel>().Label.ShouldBe("init-ok");
        XmlSerializer.Deserialize<DcInitOnlyModel>(initBytes.AsSpan(), ctx)!.Label.ShouldBe("init-ok");

        // 5. GenerationMode = Metadata (per-type & context-wide) must exclude fast paths without omitting nested data
        var metaCtx = DcMetadataOnlyContext.Default;
        metaCtx.TrySerialize(typeof(DcFastCustomer), sample.Buyer, out _).ShouldBeFalse();
        metaCtx.TryDeserialize(typeof(DcFastCustomer), Encoding.UTF8.GetBytes("<DcFastCustomer xmlns=\"urn:dc:fast:customers\"><CustomerId>4</CustomerId></DcFastCustomer>"), out _).ShouldBeFalse();

        var mixedCtx = DcMixedModeContext.Default;
        var mixedOuter = new DcMixedOuter { Inner = new DcMixedInner { Text = "must-not-vanish" } };
        mixedCtx.TrySerialize(typeof(DcMixedOuter), mixedOuter, out _).ShouldBeFalse();
        string mixedXml = XmlSerializer.Serialize(mixedOuter, mixedCtx);
        mixedXml.ShouldContain("must-not-vanish",Shouldly.Case.Sensitive);
        XmlSerializer.Deserialize<DcMixedOuter>(mixedXml, mixedCtx)!.Inner!.Text.ShouldBe("must-not-vanish");

        // 6. MaxDepth == 64 boundary with collection at depth 63 (items at depth 65 must decline & throw)
        var sb = new StringBuilder();
        for (int d = 0; d < 62; d++)
            sb.Append(d == 0 ? "<DcCyclicListNode xmlns=\"urn:dc:fast:orders\"><Next>" : "<Next>");
        sb.Append("<Items><string xmlns=\"http://schemas.microsoft.com/2003/10/Serialization/Arrays\">too-deep</string></Items>");
        for (int d = 0; d < 62; d++)
            sb.Append(d == 61 ? "</DcCyclicListNode>" : "</Next>");
        byte[] deepBytes = Encoding.UTF8.GetBytes(sb.ToString());
        ctx.TryDeserialize(typeof(DcCyclicListNode), deepBytes, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<DcCyclicListNode>(deepBytes.AsSpan(), ctx));
    }

    private static void AssertOrderEqual(DcFastOrder expected, DcFastOrder actual)
    {
        actual.Id.ShouldBe(expected.Id);
        actual.Active.ShouldBe(expected.Active);
        actual.Total.ShouldBe(expected.Total);
        actual.Ratio.ShouldBe(expected.Ratio);
        actual.CreatedUtc.ShouldBe(expected.CreatedUtc);
        actual.Duration.ShouldBe(expected.Duration);
        actual.CorrelationId.ShouldBe(expected.CorrelationId);
        actual.Note.ShouldBe(expected.Note);
        actual.EmptyNote.ShouldBe(expected.EmptyNote);
        actual.NullNote.ShouldBe(expected.NullNote);
        actual.OptionalZero.ShouldBe(expected.OptionalZero);
        actual.OptionalNull.ShouldBe(expected.OptionalNull);
        actual.RequiredOmitDefault.ShouldBe(expected.RequiredOmitDefault);
        actual.NullableCount.ShouldBe(expected.NullableCount);
        actual.NullableMissing.ShouldBe(expected.NullableMissing);
        actual.Payload.ShouldBe(expected.Payload);
        actual.EmptyPayload.ShouldBe(expected.EmptyPayload);
        actual.GetSecret().ShouldBe(expected.GetSecret());
        actual.Buyer!.CustomerId.ShouldBe(expected.Buyer!.CustomerId);
        actual.Buyer.Name.ShouldBe(expected.Buyer.Name);
        (actual.Tags!).ShouldBe(expected.Tags!);
        (actual.Scores!).ShouldBe(expected.Scores!);
        actual.Lines!.Count.ShouldBe(3);
        actual.Lines[0]!.Sku.ShouldBe("SKU-1");
        actual.Lines[0]!.Qty.ShouldBe(2);
        actual.Lines[1].ShouldBeNull();
        actual.Lines[2]!.Sku.ShouldBe("SKU-2");
        actual.Lines[2]!.Qty.ShouldBe(4);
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
