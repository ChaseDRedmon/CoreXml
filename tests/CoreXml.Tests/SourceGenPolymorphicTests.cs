using System.Buffers;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.IO.Pipelines;
using System.Runtime.Serialization;
using System.Text;
using System.Xml;
using CoreXml.Serialization;
using CoreXml.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;
using S = CoreXml.XmlSerializer;

namespace CoreXml.Tests;

public sealed class SourceGenPolymorphicTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private const string Stx = "urn:system-text-xml:polymorphism:v1";
    private const string CustomNs = "urn:sg:poly:disc";
    private const string CrossNs = "urn:sg:poly:cross";
    private const string DcBaseNs = "urn:sg:dc:poly";
    private const string DcCrossNs = "urn:sg:dc:poly:cross";

    private static XmlSerializerOptions XsiOptions() => new() { UseXsiTypeDiscriminator = true };
    private static XmlSerializerOptions QualifiedCustomOptions() => new() { TypeDiscriminatorAttribute = new("kind", CustomNs) };
    private static XmlSerializerOptions UnqualifiedCustomOptions() => new() { TypeDiscriminatorAttribute = new("kind") };

    private static byte[] SerializeWithCoreWriter<T>(XmlSerializerContext ctx, T? value, bool expectFastPath = true)
    {
        var ms = new MemoryStream();
        using (CoreXmlWriter w = ctx.Options.CreateCandidateWriter(ms))
        {
            bool hit = ctx.TrySerialize(typeof(T), value, w);
            Assert.Equal(expectFastPath, hit);
            if (!hit)
                S.Serialize(w, value, ctx);
        }
        return ms.ToArray();
    }

    private static T? DeserializeWithCoreReader<T>(XmlSerializerContext ctx, byte[] utf8, bool expectFastPath = true)
    {
        using var sr = new StringReader(Encoding.UTF8.GetString(utf8));
        using CoreXmlReader r = ctx.Options.CreateReader(sr);
        r.MoveToContent();
        bool hit = ctx.TryDeserialize(typeof(T), r, out object? obj);
        Assert.Equal(expectFastPath, hit);
        return hit ? (T?)obj : S.Deserialize<T>(utf8.AsSpan(), ctx);
    }

    private static async Task<byte[]> SerializeWithPipeAsync<T>(XmlSerializerContext ctx, T? value, bool expectFastPath = true)
    {
        var pipe = new Pipe();
        bool hit = ctx.TrySerializeAsync(typeof(T), value, pipe.Writer, CancellationToken.None, out Task? task);
        Assert.Equal(expectFastPath, hit);
        if (hit)
        {
            Assert.NotNull(task);
            await task!;
        }
        else
        {
            await S.SerializeAsync(pipe.Writer, value, ctx);
        }
        await pipe.Writer.CompleteAsync();
        var result = await pipe.Reader.ReadAsync();
        byte[] bytes = result.Buffer.ToArray();
        pipe.Reader.AdvanceTo(result.Buffer.End);
        await pipe.Reader.CompleteAsync();
        return bytes;
    }

    [Fact]
    public async Task RootPolymorphism_DefaultStx_Xsi_And_Custom_AllFastRoutes_MatchReflectionAndMetadata()
    {
        var samples = new SgPolyShape[]
        {
            new SgPolyCircle { Label = "c1", Radius = 3 },
            new SgPolyFilledCircle { Label = "fc1", Radius = 5, Fill = "cobalt" },
            new SgPolyCrossNsRect { Label = "r1", Width = 4, Height = 9 },
            new SgPolyHolder { Label = "h1", Inner = new SgPolyFilledCircle { Label = "in", Radius = 2, Fill = "amber" } },
        };

        var modes = new (string Name, Func<XmlSerializerOptions> MakeOptions, bool AllowNested)[]
        {
            ("default-stx", static () => new XmlSerializerOptions(), false),
            ("xsi", XsiOptions, true),
            ("custom-qualified", QualifiedCustomOptions, true),
            ("custom-unqualified", UnqualifiedCustomOptions, true),
        };

        foreach (var (name, makeOpts, allowNested) in modes)
        {
            var reflOpts = makeOpts();
            var fastCtx = new SgPolyDefaultContext(makeOpts());
            var metaCtx = new SgPolyMetadataContext(makeOpts());

            foreach (SgPolyShape sample in samples)
            {
                if (!allowNested && sample is SgPolyHolder)
                    continue;

                byte[] reflBytes = S.SerializeToUtf8Bytes(sample, reflOpts);
                byte[] metaBytes = S.SerializeToUtf8Bytes(sample, metaCtx);
                Assert.Equal(reflBytes, metaBytes);

                // FastWrite: byte[], IBufferWriter, Stream, String, CoreXmlWriter, PipeWriter
                Assert.True(fastCtx.TrySerialize(typeof(SgPolyShape), sample, out byte[]? fastBytes), $"{name} byte[] declined for {sample.GetType().Name}");
                Assert.Equal(reflBytes, fastBytes);

                var abw = new ArrayBufferWriter<byte>();
                Assert.True(fastCtx.TrySerialize(typeof(SgPolyShape), sample, abw));
                Assert.Equal(reflBytes, abw.WrittenSpan.ToArray());

                using (var ms = new MemoryStream())
                {
                    Assert.True(fastCtx.TrySerialize(typeof(SgPolyShape), sample, ms));
                    Assert.Equal(reflBytes, ms.ToArray());
                }

                Assert.True(fastCtx.TrySerializeToString(typeof(SgPolyShape), sample, out string? fastStr));
                Assert.Equal(Encoding.UTF8.GetString(reflBytes), fastStr);

                byte[] coreWriterBytes = SerializeWithCoreWriter(fastCtx, sample);
                Assert.Equal(reflBytes, coreWriterBytes);

                byte[] pipeBytes = await SerializeWithPipeAsync(fastCtx, sample);
                Assert.Equal(reflBytes, pipeBytes);

                // FastRead + CoreXmlReader parity
                Assert.True(fastCtx.TryDeserialize(typeof(SgPolyShape), reflBytes, out object? fastObj), $"{name} FastRead declined for {sample.GetType().Name}");
                Assert.NotNull(fastObj);
                Assert.Equal(sample.GetType(), fastObj!.GetType());
                Assert.Equal(sample.Label, ((SgPolyShape)fastObj).Label);

                SgPolyShape? coreObj = DeserializeWithCoreReader<SgPolyShape>(fastCtx, reflBytes);
                Assert.NotNull(coreObj);
                Assert.Equal(sample.GetType(), coreObj!.GetType());
                Assert.Equal(sample.Label, coreObj.Label);

                if (sample is SgPolyHolder expectedHolder)
                {
                    var actualFastHolder = Assert.IsType<SgPolyHolder>(fastObj);
                    var actualInner = Assert.IsType<SgPolyFilledCircle>(actualFastHolder.Inner);
                    Assert.Equal(((SgPolyFilledCircle)expectedHolder.Inner!).Fill, actualInner.Fill);

                    var actualCoreHolder = Assert.IsType<SgPolyHolder>(coreObj);
                    Assert.Equal("amber", Assert.IsType<SgPolyFilledCircle>(actualCoreHolder.Inner).Fill);
                }
            }

            // Interface base root
            ISgPolyWidget widget = new SgPolyButton { Id = "btn-1", Caption = "Save & Close" };
            byte[] widgetRefl = S.SerializeToUtf8Bytes(widget, reflOpts);
            Assert.True(fastCtx.TrySerialize(typeof(ISgPolyWidget), widget, out byte[]? widgetFast));
            Assert.Equal(widgetRefl, widgetFast);
            Assert.True(fastCtx.TryDeserialize(typeof(ISgPolyWidget), widgetRefl, out object? widgetObj));
            var btn = Assert.IsType<SgPolyButton>(widgetObj);
            Assert.Equal("btn-1", btn.Id);
            Assert.Equal("Save & Close", btn.Caption);
            var coreBtn = Assert.IsType<SgPolyButton>(DeserializeWithCoreReader<ISgPolyWidget>(fastCtx, widgetRefl));
            Assert.Equal("Save & Close", coreBtn.Caption);

            // Concrete polymorphic base: BOTH base instance AND derived instance AND nil root
            SgPolyDelivery baseOnly = new SgPolyDelivery { Code = "STD-1" };
            byte[] baseRefl = S.SerializeToUtf8Bytes(baseOnly, reflOpts);
            Assert.True(fastCtx.TrySerialize(typeof(SgPolyDelivery), baseOnly, out byte[]? baseFast));
            Assert.Equal(baseRefl, baseFast);
            Assert.Equal(baseRefl, SerializeWithCoreWriter(fastCtx, baseOnly));
            Assert.True(fastCtx.TryDeserialize(typeof(SgPolyDelivery), baseRefl, out object? baseObj));
            Assert.Equal(typeof(SgPolyDelivery), baseObj!.GetType());
            Assert.Equal("STD-1", ((SgPolyDelivery)baseObj).Code);

            SgPolyDelivery derivedDelivery = new SgPolyExpress { Code = "EXP-2", Days = 1 };
            byte[] expRefl = S.SerializeToUtf8Bytes(derivedDelivery, reflOpts);
            Assert.True(fastCtx.TrySerialize(typeof(SgPolyDelivery), derivedDelivery, out byte[]? expFast));
            Assert.Equal(expRefl, expFast);
            Assert.True(fastCtx.TryDeserialize(typeof(SgPolyDelivery), expRefl, out object? expObj));
            var expBack = Assert.IsType<SgPolyExpress>(expObj);
            Assert.Equal("EXP-2", expBack.Code);
            Assert.Equal(1, expBack.Days);

            // Nil root round-trip on abstract base
            byte[] nilRefl = S.SerializeToUtf8Bytes<SgPolyShape?>(null, reflOpts);
            Assert.True(fastCtx.TrySerialize(typeof(SgPolyShape), null, out byte[]? nilFast));
            Assert.Equal(nilRefl, nilFast);
            Assert.True(fastCtx.TryDeserialize(typeof(SgPolyShape), nilRefl, out object? nilObj));
            Assert.Null(nilObj);
            Assert.Null(DeserializeWithCoreReader<SgPolyShape>(fastCtx, nilRefl));

            // [XmlInclude] hierarchy fast-path engagement & parity
            SgIncludeBase inc = new SgIncludeSub { Tag = "inc-1", Score = 77 };
            byte[] incRefl = S.SerializeToUtf8Bytes(inc, reflOpts);
            Assert.True(fastCtx.TrySerialize(typeof(SgIncludeBase), inc, out byte[]? incFast));
            Assert.Equal(incRefl, incFast);
            Assert.Equal(incRefl, SerializeWithCoreWriter(fastCtx, inc));
            Assert.True(fastCtx.TryDeserialize(typeof(SgIncludeBase), incRefl, out object? incObj));
            var incBack = Assert.IsType<SgIncludeSub>(incObj);
            Assert.Equal("inc-1", incBack.Tag);
            Assert.Equal(77, incBack.Score);
            Assert.Equal(77, Assert.IsType<SgIncludeSub>(DeserializeWithCoreReader<SgIncludeBase>(fastCtx, incRefl)).Score);
        }
    }

    [Fact]
    public async Task NestedCollectionsDictionariesAndRootContainers_FastPathParity_AndIndented()
    {
        var canvas = new SgPolyCanvas
        {
            Title = "Composite",
            Primary = new SgPolyFilledCircle { Label = "main", Radius = 8, Fill = "crimson" },
            Highlight = new SgPolyFilledCircle { Label = "hi", Radius = 3, Fill = "gold" },
            Widget = new SgPolyButton { Id = "w1", Caption = "Click" },
            Delivery = new SgPolyExpress { Code = "D1", Days = 2 },
            ArrayItems = [new SgPolyCircle { Label = "a0", Radius = 1 }, null, new SgPolyCrossNsRect { Label = "a2", Width = 2, Height = 3 }],
            ListItems = [new SgPolyFilledCircle { Label = "l0", Radius = 4, Fill = "blue" }],
            RoListItems = [new SgPolyCircle { Label = "ro0", Radius = 5 }],
            IListItems = [new SgPolyCrossNsRect { Label = "il0", Width = 6, Height = 7 }],
            IColItems = [new SgPolyCircle { Label = "ic0", Radius = 9 }],
            EnumItems = [new SgPolyFilledCircle { Label = "e0", Radius = 2, Fill = "teal" }],
            RoColItems = new([new SgPolyCircle { Label = "rc0", Radius = 11 }]),
            ImmItems = [new SgPolyCircle { Label = "im0", Radius = 12 }],
            Unwrapped = [new SgPolyCircle { Label = "u0", Radius = 13 }, new SgPolyCrossNsRect { Label = "u1", Width = 14, Height = 15 }],
            DictItems = new Dictionary<string, SgPolyShape?>(StringComparer.Ordinal)
            {
                ["one"] = new SgPolyFilledCircle { Label = "d1", Radius = 6, Fill = "green" },
                ["nil"] = null,
            },
            RoDictItems = new Dictionary<string, SgPolyShape?>(StringComparer.Ordinal)
            {
                ["r"] = new SgPolyCrossNsRect { Label = "rd", Width = 3, Height = 4 },
            },
            FrozenDictItems = new Dictionary<string, SgPolyShape?>(StringComparer.Ordinal)
            {
                ["f"] = new SgPolyCircle { Label = "fd", Radius = 7 },
            }.ToFrozenDictionary(StringComparer.Ordinal),
            ImmDictItems = ImmutableDictionary<string, SgPolyShape?>.Empty.Add("i", new SgPolyCircle { Label = "id", Radius = 8 }),
            RecordHolder = new SgPolyRecordDerived("REC-1", new SgPolyPositionalLeaf("leaf-x", 42)),
            QNameHolder = new SgPolyQNameDerived { Tag = new XmlQualifiedName("Local", "urn:sg:poly:qname"), Extra = 7 },
        };

        foreach (Func<XmlSerializerOptions> makeOpts in new Func<XmlSerializerOptions>[] { XsiOptions, QualifiedCustomOptions, UnqualifiedCustomOptions })
        {
            var reflOpts = makeOpts();
            var fastCtx = new SgPolyDefaultContext(makeOpts());
            var metaCtx = new SgPolyMetadataContext(makeOpts());

            byte[] reflBytes = S.SerializeToUtf8Bytes(canvas, reflOpts);
            byte[] metaBytes = S.SerializeToUtf8Bytes(canvas, metaCtx);
            Assert.Equal(reflBytes, metaBytes);

            Assert.True(fastCtx.TrySerialize(typeof(SgPolyCanvas), canvas, out byte[]? fastBytes));
            Assert.Equal(reflBytes, fastBytes);
            Assert.Equal(reflBytes, SerializeWithCoreWriter(fastCtx, canvas));
            Assert.Equal(reflBytes, await SerializeWithPipeAsync(fastCtx, canvas));

            Assert.True(fastCtx.TryDeserialize(typeof(SgPolyCanvas), reflBytes, out object? fastObj));
            AssertCanvasEqual(Assert.IsType<SgPolyCanvas>(fastObj));

            SgPolyCanvas? coreObj = DeserializeWithCoreReader<SgPolyCanvas>(fastCtx, reflBytes);
            AssertCanvasEqual(Assert.IsType<SgPolyCanvas>(coreObj));

            // WriteIndented = true parity
            var indentedOpts = makeOpts();
            indentedOpts.WriteIndented = true;
            var indentedCtx = new SgPolyDefaultContext(new XmlSerializerOptions(indentedOpts));
            byte[] indentedRefl = S.SerializeToUtf8Bytes(canvas, indentedOpts);
            Assert.True(indentedCtx.TrySerialize(typeof(SgPolyCanvas), canvas, out byte[]? indentedFast));
            Assert.Equal(indentedRefl, indentedFast);
            Assert.True(indentedCtx.TryDeserialize(typeof(SgPolyCanvas), indentedFast!, out object? indentedObj));
            AssertCanvasEqual(Assert.IsType<SgPolyCanvas>(indentedObj));

            // Root polymorphic collections & root polymorphic dictionary
            var rootList = new List<SgPolyShape?> { new SgPolyCircle { Label = "rl1", Radius = 2 }, null, new SgPolyCrossNsRect { Label = "rl2", Width = 3, Height = 4 } };
            byte[] rlRefl = S.SerializeToUtf8Bytes(rootList, reflOpts);
            Assert.True(fastCtx.TrySerialize(typeof(List<SgPolyShape?>), rootList, out byte[]? rlFast));
            Assert.Equal(rlRefl, rlFast);
            Assert.True(fastCtx.TryDeserialize(typeof(List<SgPolyShape?>), rlRefl, out object? rlObj));
            var rlBack = Assert.IsType<List<SgPolyShape?>>(rlObj);
            Assert.Equal(3, rlBack.Count);
            Assert.Equal(2, Assert.IsType<SgPolyCircle>(rlBack[0]).Radius);
            Assert.Null(rlBack[1]);
            Assert.Equal(4, Assert.IsType<SgPolyCrossNsRect>(rlBack[2]).Height);

            SgPolyShape[] rootArr = [new SgPolyFilledCircle { Label = "ra1", Radius = 9, Fill = "plum" }];
            byte[] raRefl = S.SerializeToUtf8Bytes(rootArr, reflOpts);
            Assert.True(fastCtx.TrySerialize(typeof(SgPolyShape[]), rootArr, out byte[]? raFast));
            Assert.Equal(raRefl, raFast);
            Assert.True(fastCtx.TryDeserialize(typeof(SgPolyShape[]), raRefl, out object? raObj));
            var raBack = Assert.IsType<SgPolyShape[]>(raObj);
            Assert.Equal("plum", Assert.IsType<SgPolyFilledCircle>(raBack[0]).Fill);

            var rootDict = new Dictionary<string, SgPolyShape?>(StringComparer.Ordinal)
            {
                ["k1"] = new SgPolyFilledCircle { Label = "dk1", Radius = 5, Fill = "cyan" },
                ["k2"] = null,
            };
            byte[] rdRefl = S.SerializeToUtf8Bytes(rootDict, reflOpts);
            Assert.True(fastCtx.TrySerialize(typeof(Dictionary<string, SgPolyShape?>), rootDict, out byte[]? rdFast));
            Assert.Equal(rdRefl, rdFast);
            Assert.True(fastCtx.TryDeserialize(typeof(Dictionary<string, SgPolyShape?>), rdRefl, out object? rdObj));
            var rdBack = Assert.IsType<Dictionary<string, SgPolyShape?>>(rdObj);
            Assert.Equal("cyan", Assert.IsType<SgPolyFilledCircle>(rdBack["k1"]).Fill);
            Assert.Null(rdBack["k2"]);
        }
    }

    private static void AssertCanvasEqual(SgPolyCanvas actual)
    {
        Assert.Equal("Composite", actual.Title);
        Assert.Equal("crimson", Assert.IsType<SgPolyFilledCircle>(actual.Primary).Fill);
        Assert.Equal("gold", Assert.IsType<SgPolyFilledCircle>(actual.Highlight).Fill);
        Assert.Equal("Click", Assert.IsType<SgPolyButton>(actual.Widget).Caption);
        Assert.Equal(2, Assert.IsType<SgPolyExpress>(actual.Delivery).Days);
        Assert.Equal(3, actual.ArrayItems!.Length);
        Assert.Null(actual.ArrayItems[1]);
        Assert.Equal(3, Assert.IsType<SgPolyCrossNsRect>(actual.ArrayItems[2]).Height);
        Assert.Equal("blue", Assert.IsType<SgPolyFilledCircle>(actual.ListItems![0]).Fill);
        Assert.Equal(5, Assert.IsType<SgPolyCircle>(actual.RoListItems![0]).Radius);
        Assert.Equal(7, Assert.IsType<SgPolyCrossNsRect>(actual.IListItems![0]).Height);
        Assert.Equal(9, Assert.IsType<SgPolyCircle>(Assert.Single(actual.IColItems!)).Radius);
        Assert.Equal("teal", Assert.IsType<SgPolyFilledCircle>(Assert.Single(actual.EnumItems!)).Fill);
        Assert.Equal(11, Assert.IsType<SgPolyCircle>(actual.RoColItems![0]).Radius);
        Assert.Equal(12, Assert.IsType<SgPolyCircle>(actual.ImmItems[0]).Radius);
        Assert.Equal(2, actual.Unwrapped!.Count);
        Assert.Equal(15, Assert.IsType<SgPolyCrossNsRect>(actual.Unwrapped[1]).Height);
        Assert.Equal("green", Assert.IsType<SgPolyFilledCircle>(actual.DictItems!["one"]).Fill);
        Assert.Null(actual.DictItems["nil"]);
        Assert.Equal(4, Assert.IsType<SgPolyCrossNsRect>(actual.RoDictItems!["r"]).Height);
        Assert.Equal(7, Assert.IsType<SgPolyCircle>(actual.FrozenDictItems!["f"]).Radius);
        Assert.Equal(8, Assert.IsType<SgPolyCircle>(actual.ImmDictItems!["i"]).Radius);
        var rec = Assert.IsType<SgPolyRecordDerived>(actual.RecordHolder);
        Assert.Equal("REC-1", rec.Code);
        Assert.Equal(42, rec.Leaf.Count);
        var qn = Assert.IsType<SgPolyQNameDerived>(actual.QNameHolder);
        Assert.Equal(new XmlQualifiedName("Local", "urn:sg:poly:qname"), qn.Tag);
        Assert.Equal(7, qn.Extra);
    }

    [Fact]
    public async Task CyclicPolymorphicAst_RoundTrip_MaxDepth_ReferenceCycles_AndRootOnlyIsolation()
    {
        var xsiOpts = XsiOptions();
        var xsiCtx = new SgPolyDefaultContext(XsiOptions());
        var metaCtx = new SgPolyMetadataContext(XsiOptions());

        SgPolyExpr ast = new SgPolyAdd
        {
            Left = new SgPolyLit { Value = 1 },
            Right = new SgPolyAdd { Left = new SgPolyLit { Value = 2 }, Right = new SgPolyLit { Value = 3 } },
        };

        byte[] reflBytes = S.SerializeToUtf8Bytes(ast, xsiOpts);
        byte[] metaBytes = S.SerializeToUtf8Bytes(ast, metaCtx);
        Assert.Equal(reflBytes, metaBytes);

        Assert.True(xsiCtx.TrySerialize(typeof(SgPolyExpr), ast, out byte[]? fastBytes));
        Assert.Equal(reflBytes, fastBytes);
        Assert.Equal(reflBytes, SerializeWithCoreWriter(xsiCtx, ast));
        Assert.Equal(reflBytes, await SerializeWithPipeAsync(xsiCtx, ast));

        Assert.True(xsiCtx.TryDeserialize(typeof(SgPolyExpr), reflBytes, out object? fastObj));
        var back = Assert.IsType<SgPolyAdd>(fastObj);
        Assert.Equal(1, Assert.IsType<SgPolyLit>(back.Left).Value);
        Assert.Equal(3, Assert.IsType<SgPolyLit>(Assert.IsType<SgPolyAdd>(back.Right).Right).Value);

        var coreBack = Assert.IsType<SgPolyAdd>(DeserializeWithCoreReader<SgPolyExpr>(xsiCtx, reflBytes));
        Assert.Equal(3, Assert.IsType<SgPolyLit>(Assert.IsType<SgPolyAdd>(coreBack.Right).Right).Value);

        // MaxDepth (> 64) enforced on both write and read!
        SgPolyExpr deep = new SgPolyLit { Value = 0 };
        for (int i = 0; i < 65; i++)
            deep = new SgPolyAdd { Left = new SgPolyLit { Value = i }, Right = deep };
        Assert.Throws<XmlProcessingException>(() => S.Serialize(deep, xsiCtx));
        Assert.Throws<XmlProcessingException>(() => SerializeWithCoreWriter(xsiCtx, deep));

        var deepXml = new StringBuilder();
        for (int i = 0; i < 65; i++)
            deepXml.Append(i == 0
                ? $"<SgPolyExpr xsi:type=\"add\" xmlns:xsi=\"{Xsi}\"><Left xsi:type=\"lit\"><Value>0</Value></Left><Right xsi:type=\"add\">"
                : "<Left xsi:type=\"lit\"><Value>0</Value></Left><Right xsi:type=\"add\">");
        deepXml.Append("<Left xsi:type=\"lit\"><Value>1</Value></Left><Right xsi:type=\"lit\"><Value>2</Value></Right>");
        for (int i = 0; i < 65; i++)
            deepXml.Append(i == 64 ? "</SgPolyExpr>" : "</Right>");
        byte[] deepBytes = Encoding.UTF8.GetBytes(deepXml.ToString());
        Assert.False(xsiCtx.TryDeserialize(typeof(SgPolyExpr), deepBytes, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SgPolyExpr>(deepBytes.AsSpan(), xsiCtx));

        // Reference cycle throws XmlProcessingException; IgnoreReferenceCycles declines cleanly and emits xsi:nil
        var cycleNode = new SgPolyMutableBranch { Name = "loop" };
        cycleNode.Child = cycleNode;
        Assert.Throws<XmlProcessingException>(() => S.Serialize<SgPolyShape>(cycleNode, xsiCtx));
        Assert.Throws<XmlProcessingException>(() => SerializeWithCoreWriter<SgPolyShape>(xsiCtx, cycleNode));

        var ignoreCycleCtx = new SgPolyDefaultContext(new XmlSerializerOptions { UseXsiTypeDiscriminator = true, IgnoreReferenceCycles = true });
        Assert.False(ignoreCycleCtx.TrySerialize(typeof(SgPolyShape), cycleNode, out _));
        string ignoredXml = S.Serialize<SgPolyShape>(cycleNode, ignoreCycleCtx);
        Assert.Contains("xsi:nil=\"true\"", ignoredXml, StringComparison.Ordinal);

        // Root-only polymorphism under DEFAULT options MUST NOT leak to nested polymorphic properties!
        var defaultCtx = SgPolyDefaultContext.Default;

        // Root leaf succeeds on fast path with default {stx}type
        SgPolyExpr rootLit = new SgPolyLit { Value = 7 };
        Assert.True(defaultCtx.TrySerialize(typeof(SgPolyExpr), rootLit, out byte[]? litBytes));
        Assert.Equal(S.SerializeToUtf8Bytes(rootLit), litBytes);
        Assert.True(defaultCtx.TryDeserialize(typeof(SgPolyExpr), litBytes!, out object? litObj));
        Assert.Equal(7, Assert.IsType<SgPolyLit>(litObj).Value);

        // Nested polymorphic child under default options MUST throw NotSupportedException without writing partial bytes!
        var abw = new ArrayBufferWriter<byte>();
        Assert.Throws<NotSupportedException>(() => defaultCtx.TrySerialize(typeof(SgPolyExpr), ast, abw));
        Assert.Equal(0, abw.WrittenCount);
        Assert.Throws<NotSupportedException>(() => S.Serialize(ast, defaultCtx));
        Assert.Throws<NotSupportedException>(() => SerializeWithCoreWriter(defaultCtx, ast));

        // Nested concrete polymorphic base holding concrete base works under default options, while derived throws!
        var concreteCanvas = new SgPolyCanvas { Title = "base-only", Delivery = new SgPolyDelivery { Code = "PLAIN" }, ImmItems = ImmutableArray<SgPolyShape?>.Empty };
        Assert.True(defaultCtx.TrySerialize(typeof(SgPolyCanvas), concreteCanvas, out byte[]? baseCanvasBytes));
        Assert.Equal(S.SerializeToUtf8Bytes(concreteCanvas), baseCanvasBytes);
        Assert.True(defaultCtx.TryDeserialize(typeof(SgPolyCanvas), baseCanvasBytes!, out object? baseCanvasObj));
        Assert.Equal("PLAIN", Assert.IsType<SgPolyCanvas>(baseCanvasObj).Delivery!.Code);

        var derivedNestedCanvas = new SgPolyCanvas { Title = "bad", Delivery = new SgPolyExpress { Code = "E", Days = 1 }, ImmItems = ImmutableArray<SgPolyShape?>.Empty };
        Assert.Throws<NotSupportedException>(() => S.Serialize(derivedNestedCanvas, defaultCtx));

        // Reading nested {stx}type discriminator under default options MUST fail closed on FastRead & CoreReader!
        byte[] nestedStxXml = Encoding.UTF8.GetBytes(
            $"<SgPolyExpr p1:type=\"add\" xmlns:p1=\"{Stx}\"><Left p2:type=\"lit\" xmlns:p2=\"{Stx}\"><Value>1</Value></Left><Right p2:type=\"lit\" xmlns:p2=\"{Stx}\"><Value>2</Value></Right></SgPolyExpr>");
        Assert.False(defaultCtx.TryDeserialize(typeof(SgPolyExpr), nestedStxXml, out _));
        Assert.Throws<NotSupportedException>(() => S.Deserialize<SgPolyExpr>(nestedStxXml.AsSpan(), defaultCtx));
        Assert.Throws<NotSupportedException>(() => DeserializeWithCoreReader<SgPolyExpr>(defaultCtx, nestedStxXml));
    }

    [Fact]
    public async Task SecurityFailClosed_And_SingleExecutionFallbackPurity_And_PendingBufferDisposal()
    {
        var xsiCtx = new SgPolyDefaultContext(XsiOptions());
        var customCtx = new SgPolyDefaultContext(QualifiedCustomOptions());
        var unqualCtx = new SgPolyDefaultContext(UnqualifiedCustomOptions());
        var disallowCtx = new SgPolyDefaultContext(new XmlSerializerOptions
        {
            UseXsiTypeDiscriminator = true,
            UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow,
        });

        // 1. Unregistered runtime subtype on write (root, nested, CoreXmlWriter, PipeWriter -> 0 bytes written!)
        SgPolyShape unreg = new SgPolyUnregisteredShape { Label = "evil" };
        var abw = new ArrayBufferWriter<byte>();
        Assert.False(xsiCtx.TrySerialize(typeof(SgPolyShape), unreg, abw));
        Assert.Equal(0, abw.WrittenCount);
        Assert.Throws<NotSupportedException>(() => S.Serialize(unreg, xsiCtx));

        var nestedUnreg = new SgPolyCanvas { Title = "bad", Primary = unreg, ImmItems = ImmutableArray<SgPolyShape?>.Empty };
        var nestedAbw = new ArrayBufferWriter<byte>();
        Assert.Throws<NotSupportedException>(() => xsiCtx.TrySerialize(typeof(SgPolyCanvas), nestedUnreg, nestedAbw));
        Assert.Equal(0, nestedAbw.WrittenCount);
        Assert.Throws<NotSupportedException>(() => S.Serialize(nestedUnreg, xsiCtx));

        var pipe = new Pipe();
        await Assert.ThrowsAsync<NotSupportedException>(async () => await S.SerializeAsync(pipe.Writer, nestedUnreg, xsiCtx));
        await pipe.Writer.CompleteAsync();
        var pipeRead = await pipe.Reader.ReadAsync();
        Assert.Equal(0, pipeRead.Buffer.Length);
        pipe.Reader.AdvanceTo(pipeRead.Buffer.End);
        await pipe.Reader.CompleteAsync();

        // 2. Unknown / spoofed / malformed / duplicate / nil+discriminator / alternative discriminator on read
        string[] badXsiPayloads =
        [
            $"<SgPolyShape xsi:type=\"unknown\" xmlns:xsi=\"{Xsi}\" />",
            $"<SgPolyShape xmlns:xsi=\"{Xsi}\" xmlns:evil=\"urn:evil\" xsi:type=\"evil:crossRect\"><Width>1</Width><Height>2</Height></SgPolyShape>",
            $"<SgPolyShape xsi:type=\"unbound:circle\" xmlns:xsi=\"{Xsi}\" />",
            $"<SgPolyShape xsi:type=\"bad name\" xmlns:xsi=\"{Xsi}\" />",
            $"<SgPolyShape xsi:type=\"circle\" i:type=\"circle\" xmlns:xsi=\"{Xsi}\" xmlns:i=\"{Xsi}\" />",
            "<SgPolyShape />", // missing discriminator on abstract base
            $"<SgPolyShape xsi:nil=\"true\" xsi:type=\"circle\" xmlns:xsi=\"{Xsi}\" />",
            $"<SgPolyCanvas><Primary xsi:nil=\"true\" xsi:type=\"circle\" xmlns:xsi=\"{Xsi}\" /></SgPolyCanvas>",
        ];

        byte[] nilWithStx = Encoding.UTF8.GetBytes($"<SgPolyShape xsi:nil=\"true\" p1:type=\"circle\" xmlns:xsi=\"{Xsi}\" xmlns:p1=\"{Stx}\" />");
        Assert.False(SgPolyDefaultContext.Default.TryDeserialize(typeof(SgPolyShape), nilWithStx, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SgPolyShape>(nilWithStx.AsSpan(), SgPolyDefaultContext.Default));

        foreach (string xml in badXsiPayloads)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(xml);
            Type targetType = xml.StartsWith("<SgPolyCanvas", StringComparison.Ordinal) ? typeof(SgPolyCanvas) : typeof(SgPolyShape);
            Assert.False(xsiCtx.TryDeserialize(targetType, utf8, out _), $"FastRead must reject: {xml}");
            Assert.Throws<XmlProcessingException>(() => S.Deserialize(utf8.AsSpan(), targetType, xsiCtx));
            Assert.Throws<XmlProcessingException>(() =>
            {
                using var sr = new StringReader(xml);
                using CoreXmlReader cr = xsiCtx.Options.CreateReader(sr);
                cr.MoveToContent();
                if (!xsiCtx.TryDeserialize(targetType, cr, out _))
                    S.Deserialize(utf8.AsSpan(), targetType, xsiCtx);
            });
        }

        // Alternative discriminator under custom discriminator options
        string[] badCustomPayloads =
        [
            $"<SgPolyShape xsi:type=\"circle\" xmlns:xsi=\"{Xsi}\" />",
            $"<SgPolyShape p1:type=\"circle\" xmlns:p1=\"{Stx}\" />",
            $"<SgPolyShape p1:kind=\"circle\" xsi:type=\"circle\" xmlns:p1=\"{CustomNs}\" xmlns:xsi=\"{Xsi}\" />",
            $"<SgPolyShape p1:kind=\"unknown\" xmlns:p1=\"{CustomNs}\" />",
        ];
        foreach (string xml in badCustomPayloads)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(xml);
            Assert.False(customCtx.TryDeserialize(typeof(SgPolyShape), utf8, out _), $"Custom FastRead must reject: {xml}");
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<SgPolyShape>(utf8.AsSpan(), customCtx));
        }

        // 3. Non-polymorphic sibling & nested non-polymorphic child MUST reject bogus xsi:type under UseXsiTypeDiscriminator = true
        byte[] bogusXsiOnPlain = Encoding.UTF8.GetBytes(
            $"<SgPlainSibling xsi:type=\"BogusType\" xmlns:xsi=\"{Xsi}\"><Code>1</Code></SgPlainSibling>");
        Assert.False(xsiCtx.TryDeserialize(typeof(SgPlainSibling), bogusXsiOnPlain, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SgPlainSibling>(bogusXsiOnPlain.AsSpan(), xsiCtx));

        byte[] bogusXsiOnNestedLeaf = Encoding.UTF8.GetBytes(
            $"<SgPolyShape xsi:type=\"rec\" code=\"c\" xmlns:xsi=\"{Xsi}\"><Label>x</Label><Leaf xsi:type=\"BogusType\"><Name>n</Name><Count>1</Count></Leaf></SgPolyShape>");
        Assert.False(xsiCtx.TryDeserialize(typeof(SgPolyShape), bogusXsiOnNestedLeaf, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SgPolyShape>(bogusXsiOnNestedLeaf.AsSpan(), xsiCtx));

        // 4. UnmappedMemberHandling.Disallow accepts consumed discriminator & rejects extra unmapped attribute
        byte[] validDisallow = S.SerializeToUtf8Bytes<SgPolyShape>(new SgPolyCircle { Label = "ok", Radius = 4 }, disallowCtx);
        Assert.True(disallowCtx.TryDeserialize(typeof(SgPolyShape), validDisallow, out object? disallowObj));
        Assert.Equal(4, Assert.IsType<SgPolyCircle>(disallowObj).Radius);
        Assert.Equal(4, Assert.IsType<SgPolyCircle>(DeserializeWithCoreReader<SgPolyShape>(disallowCtx, validDisallow)).Radius);

        byte[] extraAttrDisallow = Encoding.UTF8.GetBytes(
            $"<SgPolyShape xsi:type=\"circle\" extra=\"boom\" xmlns:xsi=\"{Xsi}\"><Label>ok</Label><Radius>4</Radius></SgPolyShape>");
        Assert.False(disallowCtx.TryDeserialize(typeof(SgPolyShape), extraAttrDisallow, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SgPolyShape>(extraAttrDisallow.AsSpan(), disallowCtx));
        Assert.Throws<XmlProcessingException>(() => DeserializeWithCoreReader<SgPolyShape>(disallowCtx, extraAttrDisallow));

        // 5. Unqualified attribute clash with TypeDiscriminatorAttribute = new("kind") declines & throws ArgumentException
        SgPolyClashBase clash = new SgPolyClashDerived { Kind = "user-attr" };
        Assert.False(unqualCtx.TrySerialize(typeof(SgPolyClashBase), clash, out _));
        Assert.Throws<ArgumentException>(() => S.Serialize(clash, unqualCtx));

        // 6. Single-execution fallback purity: impure derived constructor MUST be called 0 times when trailing garbage fails FastRead!
        SgPolyImpureDerived.Reset();
        byte[] trailingGarbage = Encoding.UTF8.GetBytes(
            $"<SgPolyShape xsi:type=\"impure\" xmlns:xsi=\"{Xsi}\"><Label>x</Label><Value>5</Value></SgPolyShape><extra/>");
        Assert.False(xsiCtx.TryDeserialize(typeof(SgPolyShape), trailingGarbage, out _));
        Assert.Equal(0, SgPolyImpureDerived.CtorCalls);

        // Sanity: valid XML calls constructor exactly once
        byte[] validImpure = Encoding.UTF8.GetBytes(
            $"<SgPolyShape xsi:type=\"impure\" xmlns:xsi=\"{Xsi}\"><Label>x</Label><Value>5</Value></SgPolyShape>");
        Assert.True(xsiCtx.TryDeserialize(typeof(SgPolyShape), validImpure, out object? impObj));
        Assert.Equal(1, SgPolyImpureDerived.CtorCalls);
        Assert.Equal(5, Assert.IsType<SgPolyImpureDerived>(impObj).Value);

        // 7. Leak-free PendingBuffer disposal when a derived type holding a struct-pending collection fails mid-document
        byte[] midFailLeaves = Encoding.UTF8.GetBytes(
            $"<SgPolyShape xsi:type=\"leaves\" xmlns:xsi=\"{Xsi}\"><Label>ok</Label><Leaves><Item><Id>1</Id></Item><Item><Id>not-an-int</Id></Item></Leaves></SgPolyShape>");
        Assert.False(xsiCtx.TryDeserialize(typeof(SgPolyShape), midFailLeaves, out _));
        Assert.Throws<FormatException>(() => S.Deserialize<SgPolyShape>(midFailLeaves.AsSpan(), xsiCtx));
    }

    [Fact]
    public async Task DataContractKnownType_DirectFastPaths_CrossNamespace_Cyclic_Pipe_AndSecurity()
    {
        var ctx = SgDcPolyContext.Default;
        var reflOpts = DataContractXmlTypeInfoResolver.CreateOptions();

        var canvas = new SgDcCanvas
        {
            Primary = new SgDcCrossNsRect { Name = "rect", Width = 10, Height = 20 },
            Delivery = new SgDcExpress { Code = "EX-1", Days = 3 },
            BaseDelivery = new SgDcParcel { Code = "BASE-0" },
            Items = [new SgDcCircle { Name = "c1", Radius = 5 }, null, new SgDcFilledCircle { Name = "fc1", Radius = 6, Fill = "red" }],
            ByKey = new Dictionary<string, SgDcShape?>(StringComparer.Ordinal)
            {
                ["a"] = new SgDcCircle { Name = "da", Radius = 2 },
                ["b"] = new SgDcCrossNsRect { Name = "db", Width = 3, Height = 4 },
                ["nil"] = null,
            },
            FrozenByKey = new Dictionary<string, SgDcShape?>(StringComparer.Ordinal)
            {
                ["f"] = new SgDcFilledCircle { Name = "df", Radius = 8, Fill = "navy" },
            }.ToFrozenDictionary(StringComparer.Ordinal),
            Tree = new SgDcGroup
            {
                Name = "root",
                Left = new SgDcCircle { Name = "L", Radius = 1 },
                Right = new SgDcCrossNsRect { Name = "R", Width = 2, Height = 3 },
            },
        };

        byte[] reflBytes = S.SerializeToUtf8Bytes(canvas, reflOpts);
        Assert.True(ctx.TrySerialize(typeof(SgDcCanvas), canvas, out byte[]? fastBytes));
        Assert.Equal(reflBytes, fastBytes);

        var abw = new ArrayBufferWriter<byte>();
        Assert.True(ctx.TrySerialize(typeof(SgDcCanvas), canvas, abw));
        Assert.Equal(reflBytes, abw.WrittenSpan.ToArray());

        using (var ms = new MemoryStream())
        {
            Assert.True(ctx.TrySerialize(typeof(SgDcCanvas), canvas, ms));
            Assert.Equal(reflBytes, ms.ToArray());
        }

        Assert.True(ctx.TrySerializeToString(typeof(SgDcCanvas), canvas, out string? fastStr));
        Assert.Equal(Encoding.UTF8.GetString(reflBytes), fastStr);
        Assert.Contains("d2p1:SgDcCrossNsRect", fastStr, StringComparison.Ordinal);

        byte[] pipeBytes = await SerializeWithPipeAsync(ctx, canvas);
        Assert.Equal(reflBytes, pipeBytes);

        // FastRead on default wire output
        Assert.True(ctx.TryDeserialize(typeof(SgDcCanvas), reflBytes, out object? fastObj));
        AssertDcCanvasEqual(Assert.IsType<SgDcCanvas>(fastObj));

        // SourceGen DataContract ImmutableDictionary<string, SgDcShape?> round-trip on direct fast path
        var immHolder = new SgDcImmDictHolder
        {
            ImmByKey = ImmutableDictionary<string, SgDcShape?>.Empty
                .Add("i", new SgDcCircle { Name = "di", Radius = 9 })
                .Add("x", new SgDcCrossNsRect { Name = "dx", Width = 3, Height = 5 }),
        };
        Assert.True(ctx.TrySerialize(typeof(SgDcImmDictHolder), immHolder, out byte[]? immBytes));
        Assert.True(ctx.TryDeserialize(typeof(SgDcImmDictHolder), immBytes!, out object? immObj));
        var immBack = Assert.IsType<SgDcImmDictHolder>(immObj);
        Assert.Equal(9, Assert.IsType<SgDcCircle>(immBack.ImmByKey!["i"]).Radius);
        Assert.Equal(5, Assert.IsType<SgDcCrossNsRect>(immBack.ImmByKey["x"]).Height);

        // Root polymorphic DataContract abstract & concrete bases + nil root
        SgDcShape rootCross = new SgDcCrossNsRect { Name = "root-r", Width = 7, Height = 8 };
        byte[] rootCrossRefl = S.SerializeToUtf8Bytes(rootCross, reflOpts);
        Assert.True(ctx.TrySerialize(typeof(SgDcShape), rootCross, out byte[]? rootCrossFast));
        Assert.Equal(rootCrossRefl, rootCrossFast);
        Assert.True(ctx.TryDeserialize(typeof(SgDcShape), rootCrossRefl, out object? rootCrossObj));
        var rootCrossBack = Assert.IsType<SgDcCrossNsRect>(rootCrossObj);
        Assert.Equal(7, rootCrossBack.Width);
        Assert.Equal(8, rootCrossBack.Height);

        byte[] nilRootRefl = S.SerializeToUtf8Bytes<SgDcShape?>(null, reflOpts);
        Assert.True(ctx.TrySerialize(typeof(SgDcShape), null, out byte[]? nilRootFast));
        Assert.Equal(nilRootRefl, nilRootFast);
        Assert.True(ctx.TryDeserialize(typeof(SgDcShape), nilRootRefl, out object? nilRootObj));
        Assert.Null(nilRootObj);

        // WCF-style prefixed i:type & i:nil wire XML engages DC FastRead!
        const string wcfXml =
            """
            <ns:SgDcShape xmlns:ns="urn:sg:dc:poly" xmlns:i="http://www.w3.org/2001/XMLSchema-instance" xmlns:c="urn:sg:dc:poly:cross" i:type="c:SgDcCrossNsRect">
              <ns:Name>wcf-rect</ns:Name>
              <c:Height>44</c:Height>
              <c:Width>22</c:Width>
            </ns:SgDcShape>
            """;
        Assert.True(ctx.TryDeserialize(typeof(SgDcShape), Encoding.UTF8.GetBytes(wcfXml), out object? wcfObj));
        var wcfRect = Assert.IsType<SgDcCrossNsRect>(wcfObj);
        Assert.Equal("wcf-rect", wcfRect.Name);
        Assert.Equal(22, wcfRect.Width);
        Assert.Equal(44, wcfRect.Height);

        // WriteIndented = true parity on DataContract polymorphic root
        var indentedReflOpts = DataContractXmlTypeInfoResolver.CreateOptions();
        indentedReflOpts.WriteIndented = true;
        var indentedDcCtx = new SgDcPolyContext(new XmlSerializerOptions { UseXsiTypeDiscriminator = true, WriteIndented = true });
        Assert.True(indentedDcCtx.TrySerialize(typeof(SgDcShape), rootCross, out byte[]? indentedDcFast));
        Assert.Equal(S.SerializeToUtf8Bytes(rootCross, indentedReflOpts), indentedDcFast);

        // Security fail-closed on DataContract [KnownType]
        SgDcShape unregDc = new SgDcUnregistered { Name = "unreg" };
        Assert.False(ctx.TrySerialize(typeof(SgDcShape), unregDc, out _));
        Assert.Throws<NotSupportedException>(() => S.Serialize(unregDc, ctx));

        string[] badDcPayloads =
        [
            $"<SgDcShape xmlns=\"{DcBaseNs}\" xmlns:i=\"{Xsi}\" i:type=\"Unknown\" />",
            $"<SgDcShape xmlns=\"{DcBaseNs}\" xmlns:i=\"{Xsi}\" xmlns:evil=\"urn:evil\" i:type=\"evil:SgDcCrossNsRect\" />",
            $"<SgDcShape xmlns=\"{DcBaseNs}\" xmlns:i=\"{Xsi}\" i:nil=\"true\" i:type=\"SgDcCircle\" />",
            $"<SgDcShape xmlns=\"{DcBaseNs}\" xmlns:i=\"{Xsi}\" xmlns:z=\"http://schemas.microsoft.com/2003/10/Serialization/\" i:nil=\"true\" z:Id=\"1\" />",
            $"<SgDcShape xmlns=\"{DcBaseNs}\" />",
            $"<SgDcCanvas xmlns=\"{DcBaseNs}\" xmlns:i=\"{Xsi}\"><Primary i:nil=\"true\" i:type=\"SgDcCircle\" /></SgDcCanvas>",
        ];
        foreach (string xml in badDcPayloads)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(xml);
            Type t = xml.StartsWith("<SgDcCanvas", StringComparison.Ordinal) ? typeof(SgDcCanvas) : typeof(SgDcShape);
            Assert.False(ctx.TryDeserialize(t, utf8, out _), $"DC FastRead must reject: {xml}");
            Assert.Throws<XmlProcessingException>(() => S.Deserialize(utf8.AsSpan(), t, ctx));
        }

        // Disabling UseXsiTypeDiscriminator cleanly declines polymorphic DC fast paths
        var noXsiDcCtx = new SgDcPolyContext(new XmlSerializerOptions { UseXsiTypeDiscriminator = false });
        Assert.False(noXsiDcCtx.TrySerialize(typeof(SgDcShape), rootCross, out _));
        Assert.False(noXsiDcCtx.TryDeserialize(typeof(SgDcShape), rootCrossRefl, out _));

        // Namespaced nullable DataContract struct root null attribute order matches Reflection byte-for-byte
        SgDcNsStruct? nilStruct = null;
        byte[] nilStructRefl = S.SerializeToUtf8Bytes(nilStruct, reflOpts);
        Assert.Equal($"<SgDcNsStruct xsi:nil=\"true\" xmlns:xsi=\"{Xsi}\" xmlns=\"{DcBaseNs}\" />", Encoding.UTF8.GetString(nilStructRefl));
        Assert.True(ctx.TrySerialize(typeof(SgDcNsStruct?), nilStruct, out byte[]? nilStructFast));
        Assert.Equal(nilStructRefl, nilStructFast);
        Assert.True(ctx.TryDeserialize(typeof(SgDcNsStruct?), nilStructRefl, out object? nilStructObj));
        Assert.Null(nilStructObj);

        // Unexpected text/CDATA or truncated EOF inside DataContract collection fails closed cleanly
        byte[] textInDcCol = Encoding.UTF8.GetBytes($"<SgDcCanvas xmlns=\"{DcBaseNs}\"><Items>unexpected text</Items></SgDcCanvas>");
        Assert.False(ctx.TryDeserialize(typeof(SgDcCanvas), textInDcCol, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SgDcCanvas>(textInDcCol.AsSpan(), ctx));

        byte[] eofInDcCol = Encoding.UTF8.GetBytes($"<SgDcCanvas xmlns=\"{DcBaseNs}\"><Items><SgDcShape xmlns:i=\"{Xsi}\" i:type=\"SgDcCircle\"><Name>a</Name><Radius>1</Radius></SgDcShape>");
        Assert.False(ctx.TryDeserialize(typeof(SgDcCanvas), eofInDcCol, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<SgDcCanvas>(eofInDcCol.AsSpan(), ctx));
    }

    [Fact]
    public async Task ReviewRegressions_SameNameDerived_NestedPolyDict_NamespacedNilRoot_CoreReaderNonPoly_AndNonReadOnlyStruct()
    {
        // 1. Concrete base sharing XML root name with empty-namespace derived token (no CS1525 / CS0152)
        var xsiOpts = XsiOptions();
        var xsiCtx = new SgPolyDefaultContext(XsiOptions());
        var metaCtx = new SgPolyMetadataContext(XsiOptions());

        SgSameNameItem baseItem = new SgSameNameItem { BaseTag = "base-only" };
        byte[] baseRefl = S.SerializeToUtf8Bytes(baseItem, xsiOpts);
        Assert.Equal(baseRefl, S.SerializeToUtf8Bytes(baseItem, metaCtx));
        Assert.True(xsiCtx.TrySerialize(typeof(SgSameNameItem), baseItem, out byte[]? baseFast));
        Assert.Equal(baseRefl, baseFast);
        Assert.Equal(baseRefl, SerializeWithCoreWriter(xsiCtx, baseItem));
        Assert.True(xsiCtx.TryDeserialize(typeof(SgSameNameItem), baseRefl, out object? baseObj));
        Assert.Equal(typeof(SgSameNameItem), baseObj!.GetType());
        Assert.Equal("base-only", ((SgSameNameItem)baseObj).BaseTag);
        SgSameNameItem? baseCoreObj = DeserializeWithCoreReader<SgSameNameItem>(xsiCtx, baseRefl);
        Assert.Equal(typeof(SgSameNameItem), baseCoreObj!.GetType());
        Assert.Equal("base-only", baseCoreObj.BaseTag);

        SgSameNameItem specialItem = new SgSpecialItem { BaseTag = "special", Bonus = 42 };
        byte[] specRefl = S.SerializeToUtf8Bytes(specialItem, xsiOpts);
        Assert.Equal(specRefl, S.SerializeToUtf8Bytes(specialItem, metaCtx));
        Assert.True(xsiCtx.TrySerialize(typeof(SgSameNameItem), specialItem, out byte[]? specFast));
        Assert.Equal(specRefl, specFast);
        Assert.Equal(specRefl, SerializeWithCoreWriter(xsiCtx, specialItem));
        Assert.True(xsiCtx.TryDeserialize(typeof(SgSameNameItem), specRefl, out object? specObj));
        var specFastBack = Assert.IsType<SgSpecialItem>(specObj);
        Assert.Equal("special", specFastBack.BaseTag);
        Assert.Equal(42, specFastBack.Bonus);
        var specCoreBack = Assert.IsType<SgSpecialItem>(DeserializeWithCoreReader<SgSameNameItem>(xsiCtx, specRefl));
        Assert.Equal(42, specCoreBack.Bonus);

        // Explicit xsi:type="SgSameNameItem" resolves to empty-namespace derived SgSpecialItem unconditionally (matches Reflection)
        byte[] explicitSameName = Encoding.UTF8.GetBytes(
            $"<SgSameNameItem xsi:type=\"SgSameNameItem\" xmlns:xsi=\"{Xsi}\"><BaseTag>win</BaseTag><Bonus>7</Bonus></SgSameNameItem>");
        var reflSameName = Assert.IsType<SgSpecialItem>(S.Deserialize<SgSameNameItem>(explicitSameName.AsSpan(), xsiOpts));
        Assert.Equal(7, reflSameName.Bonus);
        Assert.True(xsiCtx.TryDeserialize(typeof(SgSameNameItem), explicitSameName, out object? fastSameName));
        Assert.Equal(7, Assert.IsType<SgSpecialItem>(fastSameName).Bonus);
        Assert.Equal(7, Assert.IsType<SgSpecialItem>(DeserializeWithCoreReader<SgSameNameItem>(xsiCtx, explicitSameName)).Bonus);

        // 2. Nested polymorphic dictionary (Dictionary<string, Dictionary<string, SgPolyShape?>> & Dictionary<string, List<SgPolyShape?>>) compiles without CS0136 & matches Reflection
        var nestedHost = new SgNestedPolyDictHost
        {
            NestedMap = new Dictionary<string, Dictionary<string, SgPolyShape?>>(StringComparer.Ordinal)
            {
                ["outer"] = new Dictionary<string, SgPolyShape?>(StringComparer.Ordinal)
                {
                    ["c"] = new SgPolyCircle { Label = "nc", Radius = 5 },
                    ["nil"] = null,
                },
            },
            DictOfLists = new Dictionary<string, List<SgPolyShape?>>(StringComparer.Ordinal)
            {
                ["grp"] = [new SgPolyFilledCircle { Label = "nl", Radius = 3, Fill = "gold" }, null],
            },
        };
        byte[] nestedRefl = S.SerializeToUtf8Bytes(nestedHost, xsiOpts);
        Assert.Equal(nestedRefl, S.SerializeToUtf8Bytes(nestedHost, metaCtx));
        Assert.True(xsiCtx.TrySerialize(typeof(SgNestedPolyDictHost), nestedHost, out byte[]? nestedFast));
        Assert.Equal(nestedRefl, nestedFast);
        Assert.Equal(nestedRefl, SerializeWithCoreWriter(xsiCtx, nestedHost));
        Assert.Equal(nestedRefl, await SerializeWithPipeAsync(xsiCtx, nestedHost));
        Assert.True(xsiCtx.TryDeserialize(typeof(SgNestedPolyDictHost), nestedRefl, out object? nestedObj));
        var nestedBack = Assert.IsType<SgNestedPolyDictHost>(nestedObj);
        Assert.Equal(5, Assert.IsType<SgPolyCircle>(nestedBack.NestedMap!["outer"]["c"]).Radius);
        Assert.Null(nestedBack.NestedMap["outer"]["nil"]);
        Assert.Equal("gold", Assert.IsType<SgPolyFilledCircle>(nestedBack.DictOfLists!["grp"][0]).Fill);
        Assert.Null(nestedBack.DictOfLists["grp"][1]);
        var nestedCoreBack = Assert.IsType<SgNestedPolyDictHost>(DeserializeWithCoreReader<SgNestedPolyDictHost>(xsiCtx, nestedRefl));
        Assert.Equal(5, Assert.IsType<SgPolyCircle>(nestedCoreBack.NestedMap!["outer"]["c"]).Radius);

        // 3. Namespaced polymorphic root null attribute order matches Reflection byte-for-byte
        byte[] nsNilRefl = S.SerializeToUtf8Bytes<SgNsPolyRootBase?>(null, xsiOpts);
        Assert.Equal($"<NsPolyRoot xsi:nil=\"true\" xmlns:xsi=\"{Xsi}\" xmlns=\"urn:sg:poly:nsroot\" />", Encoding.UTF8.GetString(nsNilRefl));
        Assert.True(xsiCtx.TrySerialize(typeof(SgNsPolyRootBase), null, out byte[]? nsNilFast));
        Assert.Equal(nsNilRefl, nsNilFast);
        var nsNilAbw = new ArrayBufferWriter<byte>();
        Assert.True(xsiCtx.TrySerialize(typeof(SgNsPolyRootBase), null, nsNilAbw));
        Assert.Equal(nsNilRefl, nsNilAbw.WrittenSpan.ToArray());
        Assert.Equal(nsNilRefl, SerializeWithCoreWriter<SgNsPolyRootBase>(xsiCtx, null));
        Assert.True(xsiCtx.TrySerializeToString(typeof(SgNsPolyRootBase), null, out string? nsNilStr));
        Assert.Equal(Encoding.UTF8.GetString(nsNilRefl), nsNilStr);
        using (var nsNilMs = new MemoryStream())
        {
            Assert.True(xsiCtx.TrySerialize(typeof(SgNsPolyRootBase), null, nsNilMs));
            Assert.Equal(nsNilRefl, nsNilMs.ToArray());
        }
        Assert.Equal(nsNilRefl, await SerializeWithPipeAsync<SgNsPolyRootBase>(xsiCtx, null, expectFastPath: false));
        Assert.True(xsiCtx.TryDeserialize(typeof(SgNsPolyRootBase), nsNilRefl, out object? nsNilObj));
        Assert.Null(nsNilObj);
        Assert.Null(DeserializeWithCoreReader<SgNsPolyRootBase>(xsiCtx, nsNilRefl));

        // 4. CoreXmlReader non-polymorphic parity when context has polymorphic read plans
        var disallowXsiOpts = new XmlSerializerOptions
        {
            UseXsiTypeDiscriminator = true,
            UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow,
        };
        var disallowXsiCtx = new SgPolyDefaultContext(new XmlSerializerOptions(disallowXsiOpts));

        // 4a. Non-poly element carrying matching xsi:type under UseXsiTypeDiscriminator = true + Disallow (both attrless & with attributes, parameterless & parameterized ctor)
        byte[] plainWithMatchingXsi = Encoding.UTF8.GetBytes(
            $"<SgPlainSibling xsi:type=\"SgPlainSibling\" xmlns:xsi=\"{Xsi}\"><Code>7</Code></SgPlainSibling>");
        Assert.Equal(7, S.Deserialize<SgPlainSibling>(plainWithMatchingXsi.AsSpan(), disallowXsiOpts)!.Code);
        Assert.Equal(7, DeserializeWithCoreReader<SgPlainSibling>(disallowXsiCtx, plainWithMatchingXsi)!.Code);

        byte[] plainAttrWithMatchingXsi = Encoding.UTF8.GetBytes(
            $"<SgPlainWithAttr id=\"a1\" xsi:type=\"SgPlainWithAttr\" xmlns:xsi=\"{Xsi}\"><Code>8</Code></SgPlainWithAttr>");
        var reflPlainAttr = S.Deserialize<SgPlainWithAttr>(plainAttrWithMatchingXsi.AsSpan(), disallowXsiOpts)!;
        var corePlainAttr = DeserializeWithCoreReader<SgPlainWithAttr>(disallowXsiCtx, plainAttrWithMatchingXsi)!;
        Assert.Equal(reflPlainAttr.Id, corePlainAttr.Id);
        Assert.Equal(8, corePlainAttr.Code);

        byte[] plainPosWithMatchingXsi = Encoding.UTF8.GetBytes(
            $"<SgPlainPositionalWithAttr id=\"p1\" xsi:type=\"SgPlainPositionalWithAttr\" xmlns:xsi=\"{Xsi}\"><Code>9</Code></SgPlainPositionalWithAttr>");
        var reflPlainPos = S.Deserialize<SgPlainPositionalWithAttr>(plainPosWithMatchingXsi.AsSpan(), disallowXsiOpts)!;
        var corePlainPos = DeserializeWithCoreReader<SgPlainPositionalWithAttr>(disallowXsiCtx, plainPosWithMatchingXsi)!;
        Assert.Equal(reflPlainPos.Id, corePlainPos.Id);
        Assert.Equal(9, corePlainPos.Code);

        // Mismatched xsi:type on non-poly element still fails closed via CoreXmlReader
        byte[] plainWithBadXsi = Encoding.UTF8.GetBytes(
            $"<SgPlainSibling xsi:type=\"WrongName\" xmlns:xsi=\"{Xsi}\"><Code>7</Code></SgPlainSibling>");
        Assert.Throws<XmlProcessingException>(() => DeserializeWithCoreReader<SgPlainSibling>(disallowXsiCtx, plainWithBadXsi));

        // 4b. Non-poly element carrying xsi:type or stx:type under custom TypeDiscriminatorAttribute + Skip is ignored (matches Reflection)
        var customSkipOpts = QualifiedCustomOptions();
        var customSkipCtx = new SgPolyDefaultContext(QualifiedCustomOptions());
        byte[] plainWithXsiUnderCustom = Encoding.UTF8.GetBytes(
            $"<SgPlainSibling xsi:type=\"Other\" xmlns:xsi=\"{Xsi}\"><Code>11</Code></SgPlainSibling>");
        Assert.Equal(11, S.Deserialize<SgPlainSibling>(plainWithXsiUnderCustom.AsSpan(), customSkipOpts)!.Code);
        Assert.Equal(11, DeserializeWithCoreReader<SgPlainSibling>(customSkipCtx, plainWithXsiUnderCustom)!.Code);

        byte[] plainWithStxUnderCustom = Encoding.UTF8.GetBytes(
            $"<SgPlainSibling p1:type=\"Other\" xmlns:p1=\"{Stx}\"><Code>12</Code></SgPlainSibling>");
        Assert.Equal(12, S.Deserialize<SgPlainSibling>(plainWithStxUnderCustom.AsSpan(), customSkipOpts)!.Code);
        Assert.Equal(12, DeserializeWithCoreReader<SgPlainSibling>(customSkipCtx, plainWithStxUnderCustom)!.Code);

        // 5. Polymorphic derived type with non-readonly struct getter propagates through PipeStream exclusion cleanly
        SgNonRoPolyBase nonRoVal = new SgNonRoPolyDerived { Box = new SgMutableStruct(99) };
        byte[] nonRoRefl = S.SerializeToUtf8Bytes(nonRoVal, xsiOpts);
        Assert.True(xsiCtx.TrySerialize(typeof(SgNonRoPolyBase), nonRoVal, out byte[]? nonRoFast));
        Assert.Equal(nonRoRefl, nonRoFast);
        Assert.Equal(nonRoRefl, await SerializeWithPipeAsync(xsiCtx, nonRoVal, expectFastPath: false));
    }

    private static void AssertDcCanvasEqual(SgDcCanvas actual)
    {
        var rect = Assert.IsType<SgDcCrossNsRect>(actual.Primary);
        Assert.Equal("rect", rect.Name);
        Assert.Equal(10, rect.Width);
        Assert.Equal(20, rect.Height);
        Assert.Equal(3, Assert.IsType<SgDcExpress>(actual.Delivery).Days);
        Assert.Equal(typeof(SgDcParcel), actual.BaseDelivery!.GetType());
        Assert.Equal("BASE-0", actual.BaseDelivery.Code);
        Assert.Equal(3, actual.Items!.Count);
        Assert.Equal(5, Assert.IsType<SgDcCircle>(actual.Items[0]).Radius);
        Assert.Null(actual.Items[1]);
        Assert.Equal("red", Assert.IsType<SgDcFilledCircle>(actual.Items[2]).Fill);
        Assert.Equal(2, Assert.IsType<SgDcCircle>(actual.ByKey!["a"]).Radius);
        Assert.Equal(4, Assert.IsType<SgDcCrossNsRect>(actual.ByKey["b"]).Height);
        Assert.Null(actual.ByKey["nil"]);
        Assert.Equal("navy", Assert.IsType<SgDcFilledCircle>(actual.FrozenByKey!["f"]).Fill);
        var grp = Assert.IsType<SgDcGroup>(actual.Tree);
        Assert.Equal(1, Assert.IsType<SgDcCircle>(grp.Left).Radius);
        Assert.Equal(3, Assert.IsType<SgDcCrossNsRect>(grp.Right).Height);
    }

#if NET11_0_OR_GREATER
    [Fact]
    public async Task CSharp15ClosedHierarchy_DirectFastPaths_AndInferClosedOptionParity()
    {
        var inferCtx = SgClosedInferContext.Default;
        var noInferCtx = SgClosedNoInferContext.Default;
        var metaInferCtx = SgClosedInferMetadataContext.Default;

        // 1. Per-type [XmlPolymorphic(InferClosedTypePolymorphism = true)] engages fast paths even without global option!
        SgClosedShape tri = new SgClosedTriangle { Color = "emerald", Sides = 3, BaseLen = 8 };
        byte[] triRefl = S.SerializeToUtf8Bytes(tri);
        Assert.Equal(triRefl, S.SerializeToUtf8Bytes(tri, metaInferCtx));
        Assert.True(inferCtx.TrySerialize(typeof(SgClosedShape), tri, out byte[]? triFast));
        Assert.Equal(triRefl, triFast);
        Assert.Equal(triRefl, SerializeWithCoreWriter(inferCtx, tri));
        Assert.Equal(triRefl, await SerializeWithPipeAsync(inferCtx, tri));
        Assert.True(inferCtx.TryDeserialize(typeof(SgClosedShape), triRefl, out object? triObj));
        var triBack = Assert.IsType<SgClosedTriangle>(triObj);
        Assert.Equal("emerald", triBack.Color);
        Assert.Equal(8, triBack.BaseLen);
        Assert.Equal(8, Assert.IsType<SgClosedTriangle>(DeserializeWithCoreReader<SgClosedShape>(inferCtx, triRefl)).BaseLen);

        // 2. Global closed hierarchy (no per-type attribute) dispatches on InferClosedTypePolymorphism = true context
        SgGlobalClosedEvent ev = new SgGlobalClosedPing { Source = "edge", Seq = 99 };
        var reflGlobalOpts = new XmlSerializerOptions { InferClosedTypePolymorphism = true };
        byte[] evRefl = S.SerializeToUtf8Bytes(ev, reflGlobalOpts);
        Assert.True(inferCtx.TrySerialize(typeof(SgGlobalClosedEvent), ev, out byte[]? evFast));
        Assert.Equal(evRefl, evFast);
        Assert.True(inferCtx.TryDeserialize(typeof(SgGlobalClosedEvent), evRefl, out object? evObj));
        Assert.Equal(99, Assert.IsType<SgGlobalClosedPing>(evObj).Seq);

        // Explicit [XmlDerivedType] on closed hierarchy replaces inference even on InferClosedTypePolymorphism = false context:
        // SgExplicitClosedA engages fast path while inferred sibling SgExplicitClosedExcludedB is rejected even with runtime option!
        SgExplicitClosedBase expA = new SgExplicitClosedA { Name = "a", Code = 7 };
        byte[] expARefl = S.SerializeToUtf8Bytes(expA);
        Assert.True(noInferCtx.TrySerialize(typeof(SgExplicitClosedBase), expA, out byte[]? expAFast));
        Assert.Equal(expARefl, expAFast);
        Assert.True(noInferCtx.TryDeserialize(typeof(SgExplicitClosedBase), expARefl, out object? expAObj));
        Assert.Equal(7, Assert.IsType<SgExplicitClosedA>(expAObj).Code);

        SgExplicitClosedBase expB = new SgExplicitClosedExcludedB { Name = "b", Extra = 8 };
        Assert.False(noInferCtx.TrySerialize(typeof(SgExplicitClosedBase), expB, out _));
        Assert.Throws<NotSupportedException>(() => S.Serialize(expB, noInferCtx));
        var runtimeOnlyCtx = new SgClosedNoInferContext(new XmlSerializerOptions { InferClosedTypePolymorphism = true });
        Assert.False(runtimeOnlyCtx.TrySerialize(typeof(SgExplicitClosedBase), expB, out _));
        Assert.Throws<NotSupportedException>(() => S.Serialize(expB, runtimeOnlyCtx));
    }
#endif

    [Theory]
    [InlineData(LanguageVersion.CSharp10, NullableContextOptions.Enable)]
    [InlineData(LanguageVersion.CSharp10, NullableContextOptions.Disable)]
    [InlineData(LanguageVersion.Latest, NullableContextOptions.Enable)]
    [InlineData(LanguageVersion.Latest, NullableContextOptions.Disable)]
    public void RoslynCompilationMatrix_ZeroWarnings_NoImplicitUsings(LanguageVersion langVersion, NullableContextOptions nullableMode)
    {
        string q = nullableMode == NullableContextOptions.Enable ? "?" : "";
        string source = $$"""
            namespace MatrixPoly
            {
                [global::CoreXml.Serialization.XmlDerivedType(typeof(LeafA), "a")]
                [global::CoreXml.Serialization.XmlDerivedType(typeof(BranchB), "b")]
                public abstract class Node
                {
                    public string{{q}} Name { get; set; }
                }

                public sealed class LeafA : Node
                {
                    [global::CoreXml.Serialization.XmlAttribute("id")]
                    public int Id { get; set; }
                }

                public sealed class BranchB : Node
                {
                    public Node{{q}} Next { get; set; }
                    public global::System.Collections.Generic.List<Node{{q}}>{{q}} Items { get; set; }
                    public global::System.Collections.Generic.Dictionary<string, Node{{q}}>{{q}} Map { get; set; }
                }

                [global::System.Runtime.Serialization.DataContract(Namespace = "urn:m:dc")]
                [global::System.Runtime.Serialization.KnownType(typeof(DcSub))]
                public abstract class DcBase
                {
                    [global::System.Runtime.Serialization.DataMember(Order = 0)]
                    public string{{q}} Label { get; set; }
                }

                [global::System.Runtime.Serialization.DataContract(Namespace = "urn:m:dc:sub")]
                public sealed class DcSub : DcBase
                {
                    [global::System.Runtime.Serialization.DataMember(Order = 1)]
                    public int Score { get; set; }
                }

                [global::CoreXml.Serialization.XmlSerializable(typeof(Node))]
                public partial class NodeCtx : global::CoreXml.Serialization.XmlSerializerContext { }

                [global::CoreXml.Serialization.XmlSourceGenerationOptions(UseDataContractAttributes = true)]
                [global::CoreXml.Serialization.XmlSerializable(typeof(DcBase))]
                public partial class DcCtx : global::CoreXml.Serialization.XmlSerializerContext { }
            }
            """;

        string corePath = typeof(XmlSerializerOptions).Assembly.Location;
        MetadataReference[] refs = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Distinct(StringComparer.Ordinal)
            .Select(static p => MetadataReference.CreateFromFile(p))
            .Append(MetadataReference.CreateFromFile(corePath))
            .ToArray();

        var parseOptions = new CSharpParseOptions(langVersion);
        var compilation = CSharpCompilation.Create(
            "MatrixPolyConsumer",
            [CSharpSyntaxTree.ParseText(source, parseOptions)],
            refs,
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: nullableMode,
                generalDiagnosticOption: ReportDiagnostic.Error));

        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()], parseOptions: parseOptions);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out Compilation updated, out var genDiags);
        Assert.Empty(genDiags);

        using var pe = new MemoryStream();
        var emit = updated.Emit(pe);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        Assert.Empty(emit.Diagnostics.Where(static d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));

        string generated = string.Join("\n", driver.GetRunResult().GeneratedTrees.Select(static t => t.ToString()));
        Assert.Contains("TryReadXsiTypeDiscriminator", generated, StringComparison.Ordinal);
        Assert.Contains("__xmlDcReadPoly_", generated, StringComparison.Ordinal);
    }

    [Fact]
    public void DownlevelCoreXml_WithoutPromotedPolymorphicHelpers_DegradesCleanlyWithoutWarnings()
    {
        // Includes XmlExpandedName, TypeDiscriminatorAttribute, IgnoreReferenceCycles, and wrong-signature overloads
        // on FastXmlReader, while omitting CoreXml.XmlName (IsValidNCName), XmlThrowHelper.ThrowNullTextMember,
        // and the exact 7 promoted FastXmlReader polymorphic helpers. Both Default and Metadata contexts must emit
        // with 0 warnings / 0 errors and never reference polymorphic fast-path helpers.
        const string downlevelCoreSource = """
            #nullable enable
            using System;

            namespace CoreXml
            {
                public static class XmlSerializer { }
                public enum Xml10Edition { Fifth = 0, Fourth = 1 }
                public readonly struct XmlExpandedName
                {
                    public string Name { get; }
                    public string Namespace { get; }
                    public XmlExpandedName(string name, string ns = "") { Name = name; Namespace = ns; }
                }
                public sealed class XmlSerializerOptions
                {
                    public Xml10Edition XmlEdition { get; set; }
                    public bool WriteIndented { get; set; }
                    public bool IgnoreNullValues { get; set; }
                    public bool UseXsiTypeDiscriminator { get; set; }
                    public XmlExpandedName? TypeDiscriminatorAttribute { get; set; }
                    public bool IgnoreReferenceCycles { get; set; }
                    public CoreXml.Serialization.XmlIgnoreCondition DefaultIgnoreCondition { get; set; }
                    public bool RespectRequiredConstructorParameters { get; set; }
                    public bool RespectNullableAnnotations { get; set; }
                    public bool PropertyNameCaseInsensitive { get; set; }
                    public bool ApplyDefaultValuesOnRead { get; set; }
                    public int MaxDepth { get; set; } = 64;
                    public int MaxCharactersInDocument { get; set; } = 10_000_000;
                    public object? DictionaryKeyPolicy { get; set; }
                    public int UnmappedMemberHandling { get; set; }
                    public System.Collections.Generic.List<object> Converters { get; } = new();
                }
                public sealed class XmlProcessingException : Exception
                {
                    public XmlProcessingException(string message) : base(message) { }
                }
            }
            namespace CoreXml.Serialization
            {
                public enum XmlSourceGenerationMode { Default = 0, Metadata = 1 }
                public enum XmlIgnoreCondition { Never = 0, Always = 1, WhenWritingDefault = 2, WhenWritingNull = 3 }
                [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
                public sealed class XmlSerializableAttribute : Attribute { public XmlSerializableAttribute(Type type) { } }
                [AttributeUsage(AttributeTargets.Class)]
                public sealed class XmlSourceGenerationOptionsAttribute : Attribute
                {
                    public XmlSourceGenerationMode GenerationMode { get; set; }
                }
                [AttributeUsage(AttributeTargets.Class | AttributeTargets.Interface, AllowMultiple = true)]
                public sealed class XmlDerivedTypeAttribute : Attribute
                {
                    public XmlDerivedTypeAttribute(Type derivedType, string? typeDiscriminator = null) { }
                }
                public abstract class XmlSerializerContext
                {
                    protected XmlSerializerContext() { }
                    protected XmlSerializerContext(XmlSerializerOptions? options) { }
                    public XmlSerializerOptions Options { get; } = new();
                    protected virtual XmlSerializerOptions? CreateGeneratedOptions() => null;
                    public virtual bool TrySerialize(Type type, object? value, out byte[]? bytes) { bytes = null; return false; }
                    public virtual bool TryDeserialize(Type type, ReadOnlySpan<byte> xml, out object? value) { value = null; return false; }
                    public abstract Metadata.XmlTypeInfo? GetTypeInfo(Type type);
                }
            }
            namespace CoreXml.Serialization.Metadata
            {
                public enum XmlMemberKind { Element = 0, Attribute = 1, Text = 2 }
                public abstract class XmlTypeInfo
                {
                    public XmlTypeInfo WithDerivedTypes(System.Collections.Generic.KeyValuePair<string, XmlTypeInfo>[] derived) => this;
                }
                public sealed class XmlTypeInfo<T> : XmlTypeInfo
                {
                    public XmlTypeInfo(string rootName, Func<object>? create, XmlPropertyInfo[] properties, string ns) { }
                    public new XmlTypeInfo<T> WithDerivedTypes(System.Collections.Generic.KeyValuePair<string, XmlTypeInfo>[] derived) => this;
                }
                public sealed class XmlPropertyInfo
                {
                    public XmlPropertyInfo(string name, Type propertyType, Func<object, object?> get, Action<object, object?>? set, XmlMemberKind kind = XmlMemberKind.Element, string namespaceUri = "", bool isRequired = false, int order = 0, Func<object, object?, bool>? shouldSerialize = null, bool isGetNullable = true, bool isSetNullable = true) { }
                }
            }
            namespace CoreXml.Internal
            {
                public ref struct FastUtf8Buffer
                {
                    public FastUtf8Buffer(Span<byte> initial) { }
                    public int Length { get; set; }
                    public void Write(ReadOnlySpan<byte> utf8) { }
                    public void WriteByte(byte b) { }
                    public void WriteFormat(int v) { }
                    public byte[] ToArray() => Array.Empty<byte>();
                    public void Dispose() { }
                }
                public struct StackBuffer512<T> { public Span<T> AsSpan() => default; }
                public static class FastXmlEscape
                {
                    public static void WriteText(ref FastUtf8Buffer sb, string s) { }
                    public static void WriteAttribute(ref FastUtf8Buffer sb, string s) { }
                }
                public static class FastWriteValidation { public static void Validate(string s) { } }
                public ref struct FastXmlReader
                {
                    public FastXmlReader(ReadOnlySpan<byte> utf8) { }
                    public bool StructuralError => false;
                    public bool HasAttributes => false;
                    public bool HasNamespacePrefix => false;
                    public bool IsSelfClosing => false;
                    public string? NamespaceUri => null;
                    public ReadOnlySpan<byte> SkipRootOpenTag() => default;
                    public bool IsNilElement() => false;
                    public bool AtDocumentEnd() => true;
                    public bool NextTag(out ReadOnlySpan<byte> tag) { tag = default; return false; }
                    public string ReadText() => string.Empty;
                    // Wrong-signature decoy overloads to ensure exact parameter-type probing rejects them.
                    public bool HasOtherAttributes(int a, int b, int c, int d) => false;
                    public bool TryReadXsiTypeDiscriminator(out int found, out int loc, out int ns) { found = 0; loc = 0; ns = 0; return false; }
                }
                public static class FastScalar { public static int ParseInt32(string s) => 0; }
                public static class XmlThrowHelper { public static void ThrowPolymorphismNotSupported() { } }
            }
            """;

        string corePath = typeof(XmlSerializerOptions).Assembly.Location;
        MetadataReference[] bclOnlyRefs = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Distinct(StringComparer.Ordinal)
            .Where(p => !string.Equals(p, corePath, StringComparison.Ordinal))
            .Select(static p => MetadataReference.CreateFromFile(p))
            .ToArray();

        var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
        var coreComp = CSharpCompilation.Create(
            "CoreXml",
            [CSharpSyntaxTree.ParseText(downlevelCoreSource, parseOptions)],
            bclOnlyRefs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var corePe = new MemoryStream();
        var coreEmit = coreComp.Emit(corePe);
        Assert.True(coreEmit.Success, string.Join("\n", coreEmit.Diagnostics));
        MetadataReference downlevelCoreRef = MetadataReference.CreateFromImage(corePe.ToArray());

        const string consumerSource = """
            #nullable enable
            using CoreXml.Serialization;

            [XmlDerivedType(typeof(DownlevelSub), "sub")]
            public abstract class DownlevelBase { public int X { get; set; } }
            public sealed class DownlevelSub : DownlevelBase { public int Y { get; set; } }

            [XmlSerializable(typeof(DownlevelBase))]
            public partial class DownlevelPolyDefaultCtx : XmlSerializerContext { }

            [XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
            [XmlSerializable(typeof(DownlevelBase))]
            public partial class DownlevelPolyMetadataCtx : XmlSerializerContext { }
            """;

        var compilation = CSharpCompilation.Create(
            "DownlevelPolyConsumer",
            [CSharpSyntaxTree.ParseText(consumerSource, parseOptions)],
            bclOnlyRefs.Append(downlevelCoreRef),
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable,
                generalDiagnosticOption: ReportDiagnostic.Error));

        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()], parseOptions: parseOptions);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out Compilation updated, out var genDiags);
        Assert.Empty(genDiags);

        using var pe = new MemoryStream();
        var emit = updated.Emit(pe);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        Assert.Empty(emit.Diagnostics.Where(static d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));

        string generated = string.Join("\n", driver.GetRunResult().GeneratedTrees.Select(static t => t.ToString()));
        Assert.Contains("GetTypeInfo", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("TryReadXsiTypeDiscriminator", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("__WritePoly_", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("IsValidNCName", generated, StringComparison.Ordinal);
    }
}

// -----------------------------------------------------------------------------
// XmlSerializer Polymorphic Models & Contexts
// -----------------------------------------------------------------------------

[XmlDerivedType(typeof(SgPolyCircle), "circle")]
[XmlDerivedType(typeof(SgPolyCrossNsRect), "crossRect")]
[XmlDerivedType(typeof(SgPolyHolder), "holder")]
[XmlDerivedType(typeof(SgPolyMutableBranch), "branch")]
[XmlDerivedType(typeof(SgPolyRecordDerived), "rec")]
[XmlDerivedType(typeof(SgPolyQNameDerived), "qname")]
[XmlDerivedType(typeof(SgPolyImpureDerived), "impure")]
[XmlDerivedType(typeof(SgPolyLeavesDerived), "leaves")]
public abstract class SgPolyShape
{
    public string Label { get; set; } = string.Empty;
}

[XmlDerivedType(typeof(SgPolyFilledCircle), "filled")]
public class SgPolyCircle : SgPolyShape
{
    public int Radius { get; set; }
}

public sealed class SgPolyFilledCircle : SgPolyCircle
{
    public string Fill { get; set; } = string.Empty;
}

[XmlRoot("CrossRect", Namespace = "urn:sg:poly:cross")]
public sealed class SgPolyCrossNsRect : SgPolyShape
{
    [XmlElement("Width", Namespace = "urn:sg:poly:cross")]
    public int Width { get; set; }

    [XmlElement("Height", Namespace = "urn:sg:poly:cross")]
    public int Height { get; set; }
}

public sealed class SgPolyHolder : SgPolyShape
{
    public SgPolyCircle? Inner { get; set; }
}

public sealed class SgPolyMutableBranch : SgPolyShape
{
    public string Name { get; set; } = string.Empty;
    public SgPolyShape? Child { get; set; }
}

public sealed record SgPolyPositionalLeaf(string Name, int Count);

public sealed class SgPolyRecordDerived : SgPolyShape
{
    public SgPolyRecordDerived()
    {
        Code = string.Empty;
        Leaf = new SgPolyPositionalLeaf(string.Empty, 0);
    }

    public SgPolyRecordDerived(string code, SgPolyPositionalLeaf leaf)
    {
        Code = code;
        Leaf = leaf;
    }

    [XmlAttribute("code")]
    public string Code { get; set; }

    public SgPolyPositionalLeaf Leaf { get; set; }
}

public sealed class SgPolyQNameDerived : SgPolyShape
{
    [XmlAttribute("tag")]
    public XmlQualifiedName? Tag { get; set; }

    public int Extra { get; set; }
}

public sealed class SgPolyImpureDerived : SgPolyShape
{
    public static int CtorCalls;
    public static void Reset() => CtorCalls = 0;
    public SgPolyImpureDerived() => CtorCalls++;
    public int Value { get; set; }
}

public sealed class SgSmallLeaf
{
    public int Id { get; set; }
}

public sealed class SgPolyLeavesDerived : SgPolyShape
{
    public List<SgSmallLeaf>? Leaves { get; set; }
}

public sealed class SgPolyUnregisteredShape : SgPolyShape;

[XmlDerivedType(typeof(SgPolyButton), "button")]
public interface ISgPolyWidget
{
    string Id { get; set; }
}

public sealed class SgPolyButton : ISgPolyWidget
{
    [XmlAttribute("id")]
    public string Id { get; set; } = string.Empty;
    public string Caption { get; set; } = string.Empty;
}

[XmlDerivedType(typeof(SgPolyExpress), "express")]
public class SgPolyDelivery
{
    public string Code { get; set; } = string.Empty;
}

public sealed class SgPolyExpress : SgPolyDelivery
{
    public int Days { get; set; }
}

[XmlDerivedType(typeof(SgPolyClashDerived), "clash")]
public abstract class SgPolyClashBase;

public sealed class SgPolyClashDerived : SgPolyClashBase
{
    [XmlAttribute("kind")]
    public string Kind { get; set; } = string.Empty;
}

public sealed class SgPlainSibling
{
    public int Code { get; set; }
}

public sealed class SgPlainWithAttr
{
    [XmlAttribute("id")]
    public string Id { get; set; } = string.Empty;
    public int Code { get; set; }
}

public sealed class SgPlainPositionalWithAttr
{
    public SgPlainPositionalWithAttr(string id, int code)
    {
        Id = id;
        Code = code;
    }

    [XmlAttribute("id")]
    public string Id { get; }

    public int Code { get; }
}

[XmlDerivedType(typeof(SgSpecialItem), "SgSameNameItem")]
public class SgSameNameItem
{
    public string BaseTag { get; set; } = string.Empty;
}

public sealed class SgSpecialItem : SgSameNameItem
{
    public int Bonus { get; set; }
}

public sealed class SgNestedPolyDictHost
{
    public Dictionary<string, Dictionary<string, SgPolyShape?>>? NestedMap { get; set; }
    public Dictionary<string, List<SgPolyShape?>>? DictOfLists { get; set; }
}

[XmlRoot("NsPolyRoot", Namespace = "urn:sg:poly:nsroot")]
[XmlDerivedType(typeof(SgNsPolyRootSub), "sub")]
public abstract class SgNsPolyRootBase
{
    public string Label { get; set; } = string.Empty;
}

public sealed class SgNsPolyRootSub : SgNsPolyRootBase
{
    public int Rank { get; set; }
}

public struct SgMutableStruct
{
    private int _v;
    public SgMutableStruct(int v) => _v = v;
    public int Value
    {
        get { return _v; }
        set { _v = value; }
    }
}

[XmlDerivedType(typeof(SgNonRoPolyDerived), "nonro")]
public abstract class SgNonRoPolyBase;

public sealed class SgNonRoPolyDerived : SgNonRoPolyBase
{
    public SgMutableStruct Box { get; set; }
}

public sealed class SgPolyCanvas
{
    public string Title { get; set; } = string.Empty;
    public SgPolyShape? Primary { get; set; }
    public SgPolyCircle? Highlight { get; set; }
    public ISgPolyWidget? Widget { get; set; }
    public SgPolyDelivery? Delivery { get; set; }
    public SgPolyShape?[]? ArrayItems { get; set; }
    public List<SgPolyShape?>? ListItems { get; set; }
    public IReadOnlyList<SgPolyShape?>? RoListItems { get; set; }
    public IList<SgPolyShape?>? IListItems { get; set; }
    public ICollection<SgPolyShape?>? IColItems { get; set; }
    public IEnumerable<SgPolyShape?>? EnumItems { get; set; }
    public ReadOnlyCollection<SgPolyShape?>? RoColItems { get; set; }
    public ImmutableArray<SgPolyShape?> ImmItems { get; set; }
    [XmlElement("UnwrappedItem", IsUnwrapped = true)]
    public List<SgPolyShape?>? Unwrapped { get; set; }
    public Dictionary<string, SgPolyShape?>? DictItems { get; set; }
    public IReadOnlyDictionary<string, SgPolyShape?>? RoDictItems { get; set; }
    public FrozenDictionary<string, SgPolyShape?>? FrozenDictItems { get; set; }
    public ImmutableDictionary<string, SgPolyShape?>? ImmDictItems { get; set; }
    public SgPolyShape? RecordHolder { get; set; }
    public SgPolyShape? QNameHolder { get; set; }
}

[XmlDerivedType(typeof(SgPolyLit), "lit")]
[XmlDerivedType(typeof(SgPolyAdd), "add")]
public abstract class SgPolyExpr;

public sealed class SgPolyLit : SgPolyExpr
{
    public int Value { get; set; }
}

public sealed class SgPolyAdd : SgPolyExpr
{
    public SgPolyExpr? Left { get; set; }
    public SgPolyExpr? Right { get; set; }
}

[XmlInclude(typeof(SgIncludeSub))]
public abstract class SgIncludeBase
{
    public string Tag { get; set; } = string.Empty;
}

public sealed class SgIncludeSub : SgIncludeBase
{
    public int Score { get; set; }
}

[XmlSerializable(typeof(SgPolyShape))]
[XmlSerializable(typeof(SgIncludeBase))]
[XmlSerializable(typeof(ISgPolyWidget))]
[XmlSerializable(typeof(SgPolyDelivery))]
[XmlSerializable(typeof(SgPolyClashBase))]
[XmlSerializable(typeof(SgPlainSibling))]
[XmlSerializable(typeof(SgPlainWithAttr))]
[XmlSerializable(typeof(SgPlainPositionalWithAttr))]
[XmlSerializable(typeof(SgSameNameItem))]
[XmlSerializable(typeof(SgNestedPolyDictHost))]
[XmlSerializable(typeof(SgNsPolyRootBase))]
[XmlSerializable(typeof(SgNonRoPolyBase))]
[XmlSerializable(typeof(SgPolyCanvas))]
[XmlSerializable(typeof(SgPolyExpr))]
[XmlSerializable(typeof(List<SgPolyShape?>))]
[XmlSerializable(typeof(SgPolyShape[]))]
[XmlSerializable(typeof(Dictionary<string, SgPolyShape?>))]
public partial class SgPolyDefaultContext : XmlSerializerContext;

#pragma warning disable CXML2051 // Explicitly tests Metadata-mode parity against Default fast path.
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(SgPolyShape))]
[XmlSerializable(typeof(SgIncludeBase))]
[XmlSerializable(typeof(ISgPolyWidget))]
[XmlSerializable(typeof(SgPolyDelivery))]
[XmlSerializable(typeof(SgPolyClashBase))]
[XmlSerializable(typeof(SgPlainSibling))]
[XmlSerializable(typeof(SgPlainWithAttr))]
[XmlSerializable(typeof(SgPlainPositionalWithAttr))]
[XmlSerializable(typeof(SgSameNameItem))]
[XmlSerializable(typeof(SgNestedPolyDictHost))]
[XmlSerializable(typeof(SgNsPolyRootBase))]
[XmlSerializable(typeof(SgNonRoPolyBase))]
[XmlSerializable(typeof(SgPolyCanvas))]
[XmlSerializable(typeof(SgPolyExpr))]
[XmlSerializable(typeof(List<SgPolyShape?>))]
[XmlSerializable(typeof(SgPolyShape[]))]
[XmlSerializable(typeof(Dictionary<string, SgPolyShape?>))]
public partial class SgPolyMetadataContext : XmlSerializerContext;
#pragma warning restore CXML2051

// -----------------------------------------------------------------------------
// DataContract [KnownType] Models & Context
// -----------------------------------------------------------------------------

[DataContract(Namespace = "urn:sg:dc:poly")]
[KnownType(typeof(SgDcCircle))]
[KnownType(typeof(SgDcFilledCircle))]
[KnownType(typeof(SgDcCrossNsRect))]
[KnownType(typeof(SgDcGroup))]
public abstract class SgDcShape
{
    [DataMember(Order = 0)] public string Name { get; set; } = string.Empty;
}

[DataContract(Namespace = "urn:sg:dc:poly")]
[KnownType(typeof(SgDcFilledCircle))]
public class SgDcCircle : SgDcShape
{
    [DataMember(Order = 1)] public int Radius { get; set; }
}

[DataContract(Namespace = "urn:sg:dc:poly")]
public sealed class SgDcFilledCircle : SgDcCircle
{
    [DataMember(Order = 2)] public string Fill { get; set; } = string.Empty;
}

[DataContract(Namespace = "urn:sg:dc:poly:cross")]
public sealed class SgDcCrossNsRect : SgDcShape
{
    [DataMember(Order = 1)] public int Width { get; set; }
    [DataMember(Order = 2)] public int Height { get; set; }
}

[DataContract(Namespace = "urn:sg:dc:poly")]
public sealed class SgDcGroup : SgDcShape
{
    [DataMember(Order = 1)] public SgDcShape? Left { get; set; }
    [DataMember(Order = 2)] public SgDcShape? Right { get; set; }
}

[DataContract(Namespace = "urn:sg:dc:poly")]
public sealed class SgDcUnregistered : SgDcShape;

[DataContract(Namespace = "urn:sg:dc:poly")]
[KnownType(typeof(SgDcExpress))]
public class SgDcParcel
{
    [DataMember(Order = 0)] public string Code { get; set; } = string.Empty;
}

[DataContract(Namespace = "urn:sg:dc:poly")]
public sealed class SgDcExpress : SgDcParcel
{
    [DataMember(Order = 1)] public int Days { get; set; }
}

[DataContract(Namespace = "urn:sg:dc:poly")]
public sealed class SgDcCanvas
{
    [DataMember(Order = 0)] public SgDcShape? Primary { get; set; }
    [DataMember(Order = 1)] public SgDcParcel? Delivery { get; set; }
    [DataMember(Order = 2)] public SgDcParcel? BaseDelivery { get; set; }
    [DataMember(Order = 3)] public List<SgDcShape?>? Items { get; set; }
    [DataMember(Order = 4)] public Dictionary<string, SgDcShape?>? ByKey { get; set; }
    [DataMember(Order = 5)] public FrozenDictionary<string, SgDcShape?>? FrozenByKey { get; set; }
    [DataMember(Order = 6)] public SgDcShape? Tree { get; set; }
}

[DataContract(Namespace = "urn:sg:dc:poly")]
public sealed class SgDcImmDictHolder
{
    [DataMember(Order = 0)] public ImmutableDictionary<string, SgDcShape?>? ImmByKey { get; set; }
}

[DataContract(Namespace = "urn:sg:dc:poly")]
public struct SgDcNsStruct
{
    [DataMember(Order = 0)] public int Code { get; set; }
}

[XmlSourceGenerationOptions(UseDataContractAttributes = true)]
[XmlSerializable(typeof(SgDcShape))]
[XmlSerializable(typeof(SgDcParcel))]
[XmlSerializable(typeof(SgDcCanvas))]
[XmlSerializable(typeof(SgDcImmDictHolder))]
[XmlSerializable(typeof(SgDcNsStruct))]
[XmlSerializable(typeof(SgDcNsStruct?))]
public partial class SgDcPolyContext : XmlSerializerContext;

// -----------------------------------------------------------------------------
// C# 15 `closed` Hierarchy Models & Contexts (.NET 11+)
// -----------------------------------------------------------------------------

#if NET11_0_OR_GREATER
[XmlPolymorphic(InferClosedTypePolymorphism = true)]
public closed class SgClosedShape
{
    public string Color { get; set; } = string.Empty;
}

public closed class SgClosedPolygon : SgClosedShape
{
    public int Sides { get; set; }
}

public sealed class SgClosedTriangle : SgClosedPolygon
{
    public int BaseLen { get; set; }
}

public sealed class SgClosedDot : SgClosedShape
{
    public int Size { get; set; }
}

public closed class SgGlobalClosedEvent
{
    public string Source { get; set; } = string.Empty;
}

public sealed class SgGlobalClosedPing : SgGlobalClosedEvent
{
    public int Seq { get; set; }
}

[XmlDerivedType(typeof(SgExplicitClosedA), "onlyA")]
public closed class SgExplicitClosedBase
{
    public string Name { get; set; } = string.Empty;
}

public sealed class SgExplicitClosedA : SgExplicitClosedBase
{
    public int Code { get; set; }
}

public sealed class SgExplicitClosedExcludedB : SgExplicitClosedBase
{
    public int Extra { get; set; }
}

[XmlSourceGenerationOptions(InferClosedTypePolymorphism = true)]
[XmlSerializable(typeof(SgClosedShape))]
[XmlSerializable(typeof(SgGlobalClosedEvent))]
public partial class SgClosedInferContext : XmlSerializerContext;

#pragma warning disable CXML2051 // Explicitly verifies Metadata-mode parity for C# 15 closed hierarchies.
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata, InferClosedTypePolymorphism = true)]
[XmlSerializable(typeof(SgClosedShape))]
[XmlSerializable(typeof(SgGlobalClosedEvent))]
public partial class SgClosedInferMetadataContext : XmlSerializerContext;
#pragma warning restore CXML2051

[XmlSerializable(typeof(SgExplicitClosedBase))]
public partial class SgClosedNoInferContext : XmlSerializerContext;
#endif
