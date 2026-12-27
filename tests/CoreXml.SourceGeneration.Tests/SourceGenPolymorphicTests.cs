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
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

[NonParallelizable]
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
            hit.ShouldBe(expectFastPath);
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
        hit.ShouldBe(expectFastPath);
        return hit ? (T?)obj : S.Deserialize<T>(utf8.AsSpan(), ctx);
    }

    private static async Task<byte[]> SerializeWithPipeAsync<T>(XmlSerializerContext ctx, T? value, bool expectFastPath = true)
    {
        var pipe = new Pipe();
        bool hit = ctx.TrySerializeAsync(typeof(T), value, pipe.Writer, CancellationToken.None, out Task? task);
        hit.ShouldBe(expectFastPath);
        if (hit)
        {
            _ = task.ShouldNotBeNull();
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

    [Test]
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
                metaBytes.ShouldBe(reflBytes);

                // FastWrite: byte[], IBufferWriter, Stream, String, CoreXmlWriter, PipeWriter
                fastCtx.TrySerialize(typeof(SgPolyShape), sample, out byte[]? fastBytes).ShouldBeTrue($"{name} byte[] declined for {sample.GetType().Name}");
                fastBytes.ShouldBe(reflBytes);

                var abw = new ArrayBufferWriter<byte>();
                fastCtx.TrySerialize(typeof(SgPolyShape), sample, abw).ShouldBeTrue();
                abw.WrittenSpan.ToArray().ShouldBe(reflBytes);

                using (var ms = new MemoryStream())
                {
                    fastCtx.TrySerialize(typeof(SgPolyShape), sample, ms).ShouldBeTrue();
                    ms.ToArray().ShouldBe(reflBytes);
                }

                fastCtx.TrySerializeToString(typeof(SgPolyShape), sample, out string? fastStr).ShouldBeTrue();
                fastStr.ShouldBe(Encoding.UTF8.GetString(reflBytes));

                byte[] coreWriterBytes = SerializeWithCoreWriter(fastCtx, sample);
                coreWriterBytes.ShouldBe(reflBytes);

                byte[] pipeBytes = await SerializeWithPipeAsync(fastCtx, sample);
                pipeBytes.ShouldBe(reflBytes);

                // FastRead + CoreXmlReader parity
                fastCtx.TryDeserialize(typeof(SgPolyShape), reflBytes, out object? fastObj).ShouldBeTrue($"{name} FastRead declined for {sample.GetType().Name}");
                fastObj.ShouldNotBeNull();
                fastObj!.GetType().ShouldBe(sample.GetType());
                ((SgPolyShape)fastObj).Label.ShouldBe(sample.Label);

                SgPolyShape? coreObj = DeserializeWithCoreReader<SgPolyShape>(fastCtx, reflBytes);
                coreObj.ShouldNotBeNull();
                coreObj!.GetType().ShouldBe(sample.GetType());
                coreObj.Label.ShouldBe(sample.Label);

                if (sample is SgPolyHolder expectedHolder)
                {
                    var actualFastHolder = fastObj.ShouldBeOfType<SgPolyHolder>();
                    var actualInner = actualFastHolder.Inner.ShouldBeOfType<SgPolyFilledCircle>();
                    actualInner.Fill.ShouldBe(((SgPolyFilledCircle)expectedHolder.Inner!).Fill);

                    var actualCoreHolder = coreObj.ShouldBeOfType<SgPolyHolder>();
                    actualCoreHolder.Inner.ShouldBeOfType<SgPolyFilledCircle>().Fill.ShouldBe("amber");
                }
            }

            // Interface base root
            ISgPolyWidget widget = new SgPolyButton { Id = "btn-1", Caption = "Save & Close" };
            byte[] widgetRefl = S.SerializeToUtf8Bytes(widget, reflOpts);
            fastCtx.TrySerialize(typeof(ISgPolyWidget), widget, out byte[]? widgetFast).ShouldBeTrue();
            widgetFast.ShouldBe(widgetRefl);
            fastCtx.TryDeserialize(typeof(ISgPolyWidget), widgetRefl, out object? widgetObj).ShouldBeTrue();
            var btn = widgetObj.ShouldBeOfType<SgPolyButton>();
            btn.Id.ShouldBe("btn-1");
            btn.Caption.ShouldBe("Save & Close");
            var coreBtn = DeserializeWithCoreReader<ISgPolyWidget>(fastCtx, widgetRefl).ShouldBeOfType<SgPolyButton>();
            coreBtn.Caption.ShouldBe("Save & Close");

            // Concrete polymorphic base: BOTH base instance AND derived instance AND nil root
            SgPolyDelivery baseOnly = new SgPolyDelivery { Code = "STD-1" };
            byte[] baseRefl = S.SerializeToUtf8Bytes(baseOnly, reflOpts);
            fastCtx.TrySerialize(typeof(SgPolyDelivery), baseOnly, out byte[]? baseFast).ShouldBeTrue();
            baseFast.ShouldBe(baseRefl);
            SerializeWithCoreWriter(fastCtx, baseOnly).ShouldBe(baseRefl);
            fastCtx.TryDeserialize(typeof(SgPolyDelivery), baseRefl, out object? baseObj).ShouldBeTrue();
            baseObj!.GetType().ShouldBe(typeof(SgPolyDelivery));
            ((SgPolyDelivery)baseObj).Code.ShouldBe("STD-1");

            SgPolyDelivery derivedDelivery = new SgPolyExpress { Code = "EXP-2", Days = 1 };
            byte[] expRefl = S.SerializeToUtf8Bytes(derivedDelivery, reflOpts);
            fastCtx.TrySerialize(typeof(SgPolyDelivery), derivedDelivery, out byte[]? expFast).ShouldBeTrue();
            expFast.ShouldBe(expRefl);
            fastCtx.TryDeserialize(typeof(SgPolyDelivery), expRefl, out object? expObj).ShouldBeTrue();
            var expBack = expObj.ShouldBeOfType<SgPolyExpress>();
            expBack.Code.ShouldBe("EXP-2");
            expBack.Days.ShouldBe(1);

            // Nil root round-trip on abstract base
            byte[] nilRefl = S.SerializeToUtf8Bytes<SgPolyShape?>(null, reflOpts);
            fastCtx.TrySerialize(typeof(SgPolyShape), null, out byte[]? nilFast).ShouldBeTrue();
            nilFast.ShouldBe(nilRefl);
            fastCtx.TryDeserialize(typeof(SgPolyShape), nilRefl, out object? nilObj).ShouldBeTrue();
            nilObj.ShouldBeNull();
            DeserializeWithCoreReader<SgPolyShape>(fastCtx, nilRefl).ShouldBeNull();

            // [XmlInclude] hierarchy fast-path engagement & parity
            SgIncludeBase inc = new SgIncludeSub { Tag = "inc-1", Score = 77 };
            byte[] incRefl = S.SerializeToUtf8Bytes(inc, reflOpts);
            fastCtx.TrySerialize(typeof(SgIncludeBase), inc, out byte[]? incFast).ShouldBeTrue();
            incFast.ShouldBe(incRefl);
            SerializeWithCoreWriter(fastCtx, inc).ShouldBe(incRefl);
            fastCtx.TryDeserialize(typeof(SgIncludeBase), incRefl, out object? incObj).ShouldBeTrue();
            var incBack = incObj.ShouldBeOfType<SgIncludeSub>();
            incBack.Tag.ShouldBe("inc-1");
            incBack.Score.ShouldBe(77);
            DeserializeWithCoreReader<SgIncludeBase>(fastCtx, incRefl).ShouldBeOfType<SgIncludeSub>().Score.ShouldBe(77);
        }
    }

    [Test]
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
            metaBytes.ShouldBe(reflBytes);

            fastCtx.TrySerialize(typeof(SgPolyCanvas), canvas, out byte[]? fastBytes).ShouldBeTrue();
            fastBytes.ShouldBe(reflBytes);
            SerializeWithCoreWriter(fastCtx, canvas).ShouldBe(reflBytes);
            (await SerializeWithPipeAsync(fastCtx, canvas)).ShouldBe(reflBytes);

            fastCtx.TryDeserialize(typeof(SgPolyCanvas), reflBytes, out object? fastObj).ShouldBeTrue();
            AssertCanvasEqual(fastObj.ShouldBeOfType<SgPolyCanvas>());

            SgPolyCanvas? coreObj = DeserializeWithCoreReader<SgPolyCanvas>(fastCtx, reflBytes);
            AssertCanvasEqual(coreObj.ShouldBeOfType<SgPolyCanvas>());

            // WriteIndented = true parity
            var indentedOpts = makeOpts();
            indentedOpts.WriteIndented = true;
            var indentedCtx = new SgPolyDefaultContext(new XmlSerializerOptions(indentedOpts));
            byte[] indentedRefl = S.SerializeToUtf8Bytes(canvas, indentedOpts);
            indentedCtx.TrySerialize(typeof(SgPolyCanvas), canvas, out byte[]? indentedFast).ShouldBeTrue();
            indentedFast.ShouldBe(indentedRefl);
            indentedCtx.TryDeserialize(typeof(SgPolyCanvas), indentedFast!, out object? indentedObj).ShouldBeTrue();
            AssertCanvasEqual(indentedObj.ShouldBeOfType<SgPolyCanvas>());

            // Root polymorphic collections & root polymorphic dictionary
            var rootList = new List<SgPolyShape?> { new SgPolyCircle { Label = "rl1", Radius = 2 }, null, new SgPolyCrossNsRect { Label = "rl2", Width = 3, Height = 4 } };
            byte[] rlRefl = S.SerializeToUtf8Bytes(rootList, reflOpts);
            fastCtx.TrySerialize(typeof(List<SgPolyShape?>), rootList, out byte[]? rlFast).ShouldBeTrue();
            rlFast.ShouldBe(rlRefl);
            fastCtx.TryDeserialize(typeof(List<SgPolyShape?>), rlRefl, out object? rlObj).ShouldBeTrue();
            var rlBack = rlObj.ShouldBeOfType<List<SgPolyShape?>>();
            rlBack.Count.ShouldBe(3);
            rlBack[0].ShouldBeOfType<SgPolyCircle>().Radius.ShouldBe(2);
            rlBack[1].ShouldBeNull();
            rlBack[2].ShouldBeOfType<SgPolyCrossNsRect>().Height.ShouldBe(4);

            SgPolyShape[] rootArr = [new SgPolyFilledCircle { Label = "ra1", Radius = 9, Fill = "plum" }];
            byte[] raRefl = S.SerializeToUtf8Bytes(rootArr, reflOpts);
            fastCtx.TrySerialize(typeof(SgPolyShape[]), rootArr, out byte[]? raFast).ShouldBeTrue();
            raFast.ShouldBe(raRefl);
            fastCtx.TryDeserialize(typeof(SgPolyShape[]), raRefl, out object? raObj).ShouldBeTrue();
            var raBack = raObj.ShouldBeOfType<SgPolyShape[]>();
            raBack[0].ShouldBeOfType<SgPolyFilledCircle>().Fill.ShouldBe("plum");

            var rootDict = new Dictionary<string, SgPolyShape?>(StringComparer.Ordinal)
            {
                ["k1"] = new SgPolyFilledCircle { Label = "dk1", Radius = 5, Fill = "cyan" },
                ["k2"] = null,
            };
            byte[] rdRefl = S.SerializeToUtf8Bytes(rootDict, reflOpts);
            fastCtx.TrySerialize(typeof(Dictionary<string, SgPolyShape?>), rootDict, out byte[]? rdFast).ShouldBeTrue();
            rdFast.ShouldBe(rdRefl);
            fastCtx.TryDeserialize(typeof(Dictionary<string, SgPolyShape?>), rdRefl, out object? rdObj).ShouldBeTrue();
            var rdBack = rdObj.ShouldBeOfType<Dictionary<string, SgPolyShape?>>();
            rdBack["k1"].ShouldBeOfType<SgPolyFilledCircle>().Fill.ShouldBe("cyan");
            rdBack["k2"].ShouldBeNull();
        }
    }

    private static void AssertCanvasEqual(SgPolyCanvas actual)
    {
        actual.Title.ShouldBe("Composite");
        actual.Primary.ShouldBeOfType<SgPolyFilledCircle>().Fill.ShouldBe("crimson");
        actual.Highlight.ShouldBeOfType<SgPolyFilledCircle>().Fill.ShouldBe("gold");
        actual.Widget.ShouldBeOfType<SgPolyButton>().Caption.ShouldBe("Click");
        actual.Delivery.ShouldBeOfType<SgPolyExpress>().Days.ShouldBe(2);
        actual.ArrayItems!.Length.ShouldBe(3);
        actual.ArrayItems[1].ShouldBeNull();
        actual.ArrayItems[2].ShouldBeOfType<SgPolyCrossNsRect>().Height.ShouldBe(3);
        actual.ListItems![0].ShouldBeOfType<SgPolyFilledCircle>().Fill.ShouldBe("blue");
        actual.RoListItems![0].ShouldBeOfType<SgPolyCircle>().Radius.ShouldBe(5);
        actual.IListItems![0].ShouldBeOfType<SgPolyCrossNsRect>().Height.ShouldBe(7);
        (actual.IColItems!).ShouldHaveSingleItem().ShouldBeOfType<SgPolyCircle>().Radius.ShouldBe(9);
        (actual.EnumItems!).ShouldHaveSingleItem().ShouldBeOfType<SgPolyFilledCircle>().Fill.ShouldBe("teal");
        actual.RoColItems![0].ShouldBeOfType<SgPolyCircle>().Radius.ShouldBe(11);
        actual.ImmItems[0].ShouldBeOfType<SgPolyCircle>().Radius.ShouldBe(12);
        actual.Unwrapped!.Count.ShouldBe(2);
        actual.Unwrapped[1].ShouldBeOfType<SgPolyCrossNsRect>().Height.ShouldBe(15);
        actual.DictItems!["one"].ShouldBeOfType<SgPolyFilledCircle>().Fill.ShouldBe("green");
        actual.DictItems["nil"].ShouldBeNull();
        actual.RoDictItems!["r"].ShouldBeOfType<SgPolyCrossNsRect>().Height.ShouldBe(4);
        actual.FrozenDictItems!["f"].ShouldBeOfType<SgPolyCircle>().Radius.ShouldBe(7);
        actual.ImmDictItems!["i"].ShouldBeOfType<SgPolyCircle>().Radius.ShouldBe(8);
        var rec = actual.RecordHolder.ShouldBeOfType<SgPolyRecordDerived>();
        rec.Code.ShouldBe("REC-1");
        rec.Leaf.Count.ShouldBe(42);
        var qn = actual.QNameHolder.ShouldBeOfType<SgPolyQNameDerived>();
        qn.Tag.ShouldBe(new XmlQualifiedName("Local", "urn:sg:poly:qname"));
        qn.Extra.ShouldBe(7);
    }

    [Test]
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
        metaBytes.ShouldBe(reflBytes);

        xsiCtx.TrySerialize(typeof(SgPolyExpr), ast, out byte[]? fastBytes).ShouldBeTrue();
        fastBytes.ShouldBe(reflBytes);
        SerializeWithCoreWriter(xsiCtx, ast).ShouldBe(reflBytes);
        (await SerializeWithPipeAsync(xsiCtx, ast)).ShouldBe(reflBytes);

        xsiCtx.TryDeserialize(typeof(SgPolyExpr), reflBytes, out object? fastObj).ShouldBeTrue();
        var back = fastObj.ShouldBeOfType<SgPolyAdd>();
        back.Left.ShouldBeOfType<SgPolyLit>().Value.ShouldBe(1);
        back.Right.ShouldBeOfType<SgPolyAdd>().Right.ShouldBeOfType<SgPolyLit>().Value.ShouldBe(3);

        var coreBack = DeserializeWithCoreReader<SgPolyExpr>(xsiCtx, reflBytes).ShouldBeOfType<SgPolyAdd>();
        coreBack.Right.ShouldBeOfType<SgPolyAdd>().Right.ShouldBeOfType<SgPolyLit>().Value.ShouldBe(3);

        // MaxDepth (> 64) enforced on both write and read!
        SgPolyExpr deep = new SgPolyLit { Value = 0 };
        for (int i = 0; i < 65; i++)
            deep = new SgPolyAdd { Left = new SgPolyLit { Value = i }, Right = deep };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(deep, xsiCtx));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => SerializeWithCoreWriter(xsiCtx, deep));

        var deepXml = new StringBuilder();
        for (int i = 0; i < 65; i++)
            deepXml.Append(i == 0
                ? $"<SgPolyExpr xsi:type=\"add\" xmlns:xsi=\"{Xsi}\"><Left xsi:type=\"lit\"><Value>0</Value></Left><Right xsi:type=\"add\">"
                : "<Left xsi:type=\"lit\"><Value>0</Value></Left><Right xsi:type=\"add\">");
        deepXml.Append("<Left xsi:type=\"lit\"><Value>1</Value></Left><Right xsi:type=\"lit\"><Value>2</Value></Right>");
        for (int i = 0; i < 65; i++)
            deepXml.Append(i == 64 ? "</SgPolyExpr>" : "</Right>");
        byte[] deepBytes = Encoding.UTF8.GetBytes(deepXml.ToString());
        xsiCtx.TryDeserialize(typeof(SgPolyExpr), deepBytes, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SgPolyExpr>(deepBytes.AsSpan(), xsiCtx));

        // Reference cycle throws XmlProcessingException; IgnoreReferenceCycles declines cleanly and emits xsi:nil
        var cycleNode = new SgPolyMutableBranch { Name = "loop" };
        cycleNode.Child = cycleNode;
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize<SgPolyShape>(cycleNode, xsiCtx));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => SerializeWithCoreWriter<SgPolyShape>(xsiCtx, cycleNode));

        var ignoreCycleCtx = new SgPolyDefaultContext(new XmlSerializerOptions { UseXsiTypeDiscriminator = true, IgnoreReferenceCycles = true });
        ignoreCycleCtx.TrySerialize(typeof(SgPolyShape), cycleNode, out _).ShouldBeFalse();
        string ignoredXml = S.Serialize<SgPolyShape>(cycleNode, ignoreCycleCtx);
        ignoredXml.ShouldContain("xsi:nil=\"true\"",Shouldly.Case.Sensitive);

        // Root-only polymorphism under DEFAULT options MUST NOT leak to nested polymorphic properties!
        var defaultCtx = SgPolyDefaultContext.Default;

        // Root leaf succeeds on fast path with default {stx}type
        SgPolyExpr rootLit = new SgPolyLit { Value = 7 };
        defaultCtx.TrySerialize(typeof(SgPolyExpr), rootLit, out byte[]? litBytes).ShouldBeTrue();
        litBytes.ShouldBe(S.SerializeToUtf8Bytes(rootLit));
        defaultCtx.TryDeserialize(typeof(SgPolyExpr), litBytes!, out object? litObj).ShouldBeTrue();
        litObj.ShouldBeOfType<SgPolyLit>().Value.ShouldBe(7);

        // Nested polymorphic child under default options MUST throw NotSupportedException without writing partial bytes!
        var abw = new ArrayBufferWriter<byte>();
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => defaultCtx.TrySerialize(typeof(SgPolyExpr), ast, abw));
        abw.WrittenCount.ShouldBe(0);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(ast, defaultCtx));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => SerializeWithCoreWriter(defaultCtx, ast));

        // Nested concrete polymorphic base holding concrete base works under default options, while derived throws!
        var concreteCanvas = new SgPolyCanvas { Title = "base-only", Delivery = new SgPolyDelivery { Code = "PLAIN" }, ImmItems = ImmutableArray<SgPolyShape?>.Empty };
        defaultCtx.TrySerialize(typeof(SgPolyCanvas), concreteCanvas, out byte[]? baseCanvasBytes).ShouldBeTrue();
        baseCanvasBytes.ShouldBe(S.SerializeToUtf8Bytes(concreteCanvas));
        defaultCtx.TryDeserialize(typeof(SgPolyCanvas), baseCanvasBytes!, out object? baseCanvasObj).ShouldBeTrue();
        baseCanvasObj.ShouldBeOfType<SgPolyCanvas>().Delivery!.Code.ShouldBe("PLAIN");

        var derivedNestedCanvas = new SgPolyCanvas { Title = "bad", Delivery = new SgPolyExpress { Code = "E", Days = 1 }, ImmItems = ImmutableArray<SgPolyShape?>.Empty };
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(derivedNestedCanvas, defaultCtx));

        // Reading nested {stx}type discriminator under default options MUST fail closed on FastRead & CoreReader!
        byte[] nestedStxXml = Encoding.UTF8.GetBytes(
            $"<SgPolyExpr p1:type=\"add\" xmlns:p1=\"{Stx}\"><Left p2:type=\"lit\" xmlns:p2=\"{Stx}\"><Value>1</Value></Left><Right p2:type=\"lit\" xmlns:p2=\"{Stx}\"><Value>2</Value></Right></SgPolyExpr>");
        defaultCtx.TryDeserialize(typeof(SgPolyExpr), nestedStxXml, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize<SgPolyExpr>(nestedStxXml.AsSpan(), defaultCtx));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => DeserializeWithCoreReader<SgPolyExpr>(defaultCtx, nestedStxXml));
    }

    [Test]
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
        xsiCtx.TrySerialize(typeof(SgPolyShape), unreg, abw).ShouldBeFalse();
        abw.WrittenCount.ShouldBe(0);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(unreg, xsiCtx));

        var nestedUnreg = new SgPolyCanvas { Title = "bad", Primary = unreg, ImmItems = ImmutableArray<SgPolyShape?>.Empty };
        var nestedAbw = new ArrayBufferWriter<byte>();
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => xsiCtx.TrySerialize(typeof(SgPolyCanvas), nestedUnreg, nestedAbw));
        nestedAbw.WrittenCount.ShouldBe(0);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(nestedUnreg, xsiCtx));

        var pipe = new Pipe();
        await ShouldlyTestExtensions.ShouldThrowExactAsync<NotSupportedException>(async () => await S.SerializeAsync(pipe.Writer, nestedUnreg, xsiCtx));
        await pipe.Writer.CompleteAsync();
        var pipeRead = await pipe.Reader.ReadAsync();
        pipeRead.Buffer.Length.ShouldBe(0);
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
        SgPolyDefaultContext.Default.TryDeserialize(typeof(SgPolyShape), nilWithStx, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SgPolyShape>(nilWithStx.AsSpan(), SgPolyDefaultContext.Default));

        foreach (string xml in badXsiPayloads)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(xml);
            Type targetType = xml.StartsWith("<SgPolyCanvas", StringComparison.Ordinal) ? typeof(SgPolyCanvas) : typeof(SgPolyShape);
            xsiCtx.TryDeserialize(targetType, utf8, out _).ShouldBeFalse($"FastRead must reject: {xml}");
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(utf8.AsSpan(), targetType, xsiCtx));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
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
            customCtx.TryDeserialize(typeof(SgPolyShape), utf8, out _).ShouldBeFalse($"Custom FastRead must reject: {xml}");
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SgPolyShape>(utf8.AsSpan(), customCtx));
        }

        // 3. Non-polymorphic sibling & nested non-polymorphic child MUST reject bogus xsi:type under UseXsiTypeDiscriminator = true
        byte[] bogusXsiOnPlain = Encoding.UTF8.GetBytes(
            $"<SgPlainSibling xsi:type=\"BogusType\" xmlns:xsi=\"{Xsi}\"><Code>1</Code></SgPlainSibling>");
        xsiCtx.TryDeserialize(typeof(SgPlainSibling), bogusXsiOnPlain, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SgPlainSibling>(bogusXsiOnPlain.AsSpan(), xsiCtx));

        byte[] bogusXsiOnNestedLeaf = Encoding.UTF8.GetBytes(
            $"<SgPolyShape xsi:type=\"rec\" code=\"c\" xmlns:xsi=\"{Xsi}\"><Label>x</Label><Leaf xsi:type=\"BogusType\"><Name>n</Name><Count>1</Count></Leaf></SgPolyShape>");
        xsiCtx.TryDeserialize(typeof(SgPolyShape), bogusXsiOnNestedLeaf, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SgPolyShape>(bogusXsiOnNestedLeaf.AsSpan(), xsiCtx));

        // 4. UnmappedMemberHandling.Disallow accepts consumed discriminator & rejects extra unmapped attribute
        byte[] validDisallow = S.SerializeToUtf8Bytes<SgPolyShape>(new SgPolyCircle { Label = "ok", Radius = 4 }, disallowCtx);
        disallowCtx.TryDeserialize(typeof(SgPolyShape), validDisallow, out object? disallowObj).ShouldBeTrue();
        disallowObj.ShouldBeOfType<SgPolyCircle>().Radius.ShouldBe(4);
        DeserializeWithCoreReader<SgPolyShape>(disallowCtx, validDisallow).ShouldBeOfType<SgPolyCircle>().Radius.ShouldBe(4);

        byte[] extraAttrDisallow = Encoding.UTF8.GetBytes(
            $"<SgPolyShape xsi:type=\"circle\" extra=\"boom\" xmlns:xsi=\"{Xsi}\"><Label>ok</Label><Radius>4</Radius></SgPolyShape>");
        disallowCtx.TryDeserialize(typeof(SgPolyShape), extraAttrDisallow, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SgPolyShape>(extraAttrDisallow.AsSpan(), disallowCtx));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => DeserializeWithCoreReader<SgPolyShape>(disallowCtx, extraAttrDisallow));

        // 5. Unqualified attribute clash with TypeDiscriminatorAttribute = new("kind") declines & throws ArgumentException
        SgPolyClashBase clash = new SgPolyClashDerived { Kind = "user-attr" };
        unqualCtx.TrySerialize(typeof(SgPolyClashBase), clash, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => S.Serialize(clash, unqualCtx));

        // 6. Single-execution fallback purity: impure derived constructor MUST be called 0 times when trailing garbage fails FastRead!
        SgPolyImpureDerived.Reset();
        byte[] trailingGarbage = Encoding.UTF8.GetBytes(
            $"<SgPolyShape xsi:type=\"impure\" xmlns:xsi=\"{Xsi}\"><Label>x</Label><Value>5</Value></SgPolyShape><extra/>");
        xsiCtx.TryDeserialize(typeof(SgPolyShape), trailingGarbage, out _).ShouldBeFalse();
        SgPolyImpureDerived.CtorCalls.ShouldBe(0);

        // Sanity: valid XML calls constructor exactly once
        byte[] validImpure = Encoding.UTF8.GetBytes(
            $"<SgPolyShape xsi:type=\"impure\" xmlns:xsi=\"{Xsi}\"><Label>x</Label><Value>5</Value></SgPolyShape>");
        xsiCtx.TryDeserialize(typeof(SgPolyShape), validImpure, out object? impObj).ShouldBeTrue();
        SgPolyImpureDerived.CtorCalls.ShouldBe(1);
        impObj.ShouldBeOfType<SgPolyImpureDerived>().Value.ShouldBe(5);

        // 7. Leak-free PendingBuffer disposal when a derived type holding a struct-pending collection fails mid-document
        byte[] midFailLeaves = Encoding.UTF8.GetBytes(
            $"<SgPolyShape xsi:type=\"leaves\" xmlns:xsi=\"{Xsi}\"><Label>ok</Label><Leaves><Item><Id>1</Id></Item><Item><Id>not-an-int</Id></Item></Leaves></SgPolyShape>");
        xsiCtx.TryDeserialize(typeof(SgPolyShape), midFailLeaves, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize<SgPolyShape>(midFailLeaves.AsSpan(), xsiCtx));
    }

    [Test]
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
        ctx.TrySerialize(typeof(SgDcCanvas), canvas, out byte[]? fastBytes).ShouldBeTrue();
        fastBytes.ShouldBe(reflBytes);

        var abw = new ArrayBufferWriter<byte>();
        ctx.TrySerialize(typeof(SgDcCanvas), canvas, abw).ShouldBeTrue();
        abw.WrittenSpan.ToArray().ShouldBe(reflBytes);

        using (var ms = new MemoryStream())
        {
            ctx.TrySerialize(typeof(SgDcCanvas), canvas, ms).ShouldBeTrue();
            ms.ToArray().ShouldBe(reflBytes);
        }

        ctx.TrySerializeToString(typeof(SgDcCanvas), canvas, out string? fastStr).ShouldBeTrue();
        fastStr.ShouldBe(Encoding.UTF8.GetString(reflBytes));
        fastStr!.ShouldContain("d2p1:SgDcCrossNsRect",Shouldly.Case.Sensitive);

        byte[] pipeBytes = await SerializeWithPipeAsync(ctx, canvas);
        pipeBytes.ShouldBe(reflBytes);

        // FastRead on default wire output
        ctx.TryDeserialize(typeof(SgDcCanvas), reflBytes, out object? fastObj).ShouldBeTrue();
        AssertDcCanvasEqual(fastObj.ShouldBeOfType<SgDcCanvas>());

        // SourceGen DataContract ImmutableDictionary<string, SgDcShape?> round-trip on direct fast path
        var immHolder = new SgDcImmDictHolder
        {
            ImmByKey = ImmutableDictionary<string, SgDcShape?>.Empty
                .Add("i", new SgDcCircle { Name = "di", Radius = 9 })
                .Add("x", new SgDcCrossNsRect { Name = "dx", Width = 3, Height = 5 }),
        };
        ctx.TrySerialize(typeof(SgDcImmDictHolder), immHolder, out byte[]? immBytes).ShouldBeTrue();
        ctx.TryDeserialize(typeof(SgDcImmDictHolder), immBytes!, out object? immObj).ShouldBeTrue();
        var immBack = immObj.ShouldBeOfType<SgDcImmDictHolder>();
        immBack.ImmByKey!["i"].ShouldBeOfType<SgDcCircle>().Radius.ShouldBe(9);
        immBack.ImmByKey["x"].ShouldBeOfType<SgDcCrossNsRect>().Height.ShouldBe(5);

        // Root polymorphic DataContract abstract & concrete bases + nil root
        SgDcShape rootCross = new SgDcCrossNsRect { Name = "root-r", Width = 7, Height = 8 };
        byte[] rootCrossRefl = S.SerializeToUtf8Bytes(rootCross, reflOpts);
        ctx.TrySerialize(typeof(SgDcShape), rootCross, out byte[]? rootCrossFast).ShouldBeTrue();
        rootCrossFast.ShouldBe(rootCrossRefl);
        ctx.TryDeserialize(typeof(SgDcShape), rootCrossRefl, out object? rootCrossObj).ShouldBeTrue();
        var rootCrossBack = rootCrossObj.ShouldBeOfType<SgDcCrossNsRect>();
        rootCrossBack.Width.ShouldBe(7);
        rootCrossBack.Height.ShouldBe(8);

        byte[] nilRootRefl = S.SerializeToUtf8Bytes<SgDcShape?>(null, reflOpts);
        ctx.TrySerialize(typeof(SgDcShape), null, out byte[]? nilRootFast).ShouldBeTrue();
        nilRootFast.ShouldBe(nilRootRefl);
        ctx.TryDeserialize(typeof(SgDcShape), nilRootRefl, out object? nilRootObj).ShouldBeTrue();
        nilRootObj.ShouldBeNull();

        // WCF-style prefixed i:type & i:nil wire XML engages DC FastRead!
        const string wcfXml =
            """
            <ns:SgDcShape xmlns:ns="urn:sg:dc:poly" xmlns:i="http://www.w3.org/2001/XMLSchema-instance" xmlns:c="urn:sg:dc:poly:cross" i:type="c:SgDcCrossNsRect">
              <ns:Name>wcf-rect</ns:Name>
              <c:Height>44</c:Height>
              <c:Width>22</c:Width>
            </ns:SgDcShape>
            """;
        ctx.TryDeserialize(typeof(SgDcShape), Encoding.UTF8.GetBytes(wcfXml), out object? wcfObj).ShouldBeTrue();
        var wcfRect = wcfObj.ShouldBeOfType<SgDcCrossNsRect>();
        wcfRect.Name.ShouldBe("wcf-rect");
        wcfRect.Width.ShouldBe(22);
        wcfRect.Height.ShouldBe(44);

        // WriteIndented = true parity on DataContract polymorphic root
        var indentedReflOpts = DataContractXmlTypeInfoResolver.CreateOptions();
        indentedReflOpts.WriteIndented = true;
        var indentedDcCtx = new SgDcPolyContext(new XmlSerializerOptions { UseXsiTypeDiscriminator = true, WriteIndented = true });
        indentedDcCtx.TrySerialize(typeof(SgDcShape), rootCross, out byte[]? indentedDcFast).ShouldBeTrue();
        indentedDcFast.ShouldBe(S.SerializeToUtf8Bytes(rootCross, indentedReflOpts));

        // Security fail-closed on DataContract [KnownType]
        SgDcShape unregDc = new SgDcUnregistered { Name = "unreg" };
        ctx.TrySerialize(typeof(SgDcShape), unregDc, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(unregDc, ctx));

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
            ctx.TryDeserialize(t, utf8, out _).ShouldBeFalse($"DC FastRead must reject: {xml}");
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(utf8.AsSpan(), t, ctx));
        }

        // Disabling UseXsiTypeDiscriminator cleanly declines polymorphic DC fast paths
        var noXsiDcCtx = new SgDcPolyContext(new XmlSerializerOptions { UseXsiTypeDiscriminator = false });
        noXsiDcCtx.TrySerialize(typeof(SgDcShape), rootCross, out _).ShouldBeFalse();
        noXsiDcCtx.TryDeserialize(typeof(SgDcShape), rootCrossRefl, out _).ShouldBeFalse();

        // Namespaced nullable DataContract struct root null attribute order matches Reflection byte-for-byte
        SgDcNsStruct? nilStruct = null;
        byte[] nilStructRefl = S.SerializeToUtf8Bytes(nilStruct, reflOpts);
        Encoding.UTF8.GetString(nilStructRefl).ShouldBe($"<SgDcNsStruct xsi:nil=\"true\" xmlns:xsi=\"{Xsi}\" xmlns=\"{DcBaseNs}\" />");
        ctx.TrySerialize(typeof(SgDcNsStruct?), nilStruct, out byte[]? nilStructFast).ShouldBeTrue();
        nilStructFast.ShouldBe(nilStructRefl);
        ctx.TryDeserialize(typeof(SgDcNsStruct?), nilStructRefl, out object? nilStructObj).ShouldBeTrue();
        nilStructObj.ShouldBeNull();

        // Unexpected text/CDATA or truncated EOF inside DataContract collection fails closed cleanly
        byte[] textInDcCol = Encoding.UTF8.GetBytes($"<SgDcCanvas xmlns=\"{DcBaseNs}\"><Items>unexpected text</Items></SgDcCanvas>");
        ctx.TryDeserialize(typeof(SgDcCanvas), textInDcCol, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SgDcCanvas>(textInDcCol.AsSpan(), ctx));

        byte[] eofInDcCol = Encoding.UTF8.GetBytes($"<SgDcCanvas xmlns=\"{DcBaseNs}\"><Items><SgDcShape xmlns:i=\"{Xsi}\" i:type=\"SgDcCircle\"><Name>a</Name><Radius>1</Radius></SgDcShape>");
        ctx.TryDeserialize(typeof(SgDcCanvas), eofInDcCol, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SgDcCanvas>(eofInDcCol.AsSpan(), ctx));
    }

    [Test]
    public async Task ReviewRegressions_SameNameDerived_NestedPolyDict_NamespacedNilRoot_CoreReaderNonPoly_AndNonReadOnlyStruct()
    {
        // 1. Concrete base sharing XML root name with empty-namespace derived token (no CS1525 / CS0152)
        var xsiOpts = XsiOptions();
        var xsiCtx = new SgPolyDefaultContext(XsiOptions());
        var metaCtx = new SgPolyMetadataContext(XsiOptions());

        SgSameNameItem baseItem = new SgSameNameItem { BaseTag = "base-only" };
        byte[] baseRefl = S.SerializeToUtf8Bytes(baseItem, xsiOpts);
        S.SerializeToUtf8Bytes(baseItem, metaCtx).ShouldBe(baseRefl);
        xsiCtx.TrySerialize(typeof(SgSameNameItem), baseItem, out byte[]? baseFast).ShouldBeTrue();
        baseFast.ShouldBe(baseRefl);
        SerializeWithCoreWriter(xsiCtx, baseItem).ShouldBe(baseRefl);
        xsiCtx.TryDeserialize(typeof(SgSameNameItem), baseRefl, out object? baseObj).ShouldBeTrue();
        baseObj!.GetType().ShouldBe(typeof(SgSameNameItem));
        ((SgSameNameItem)baseObj).BaseTag.ShouldBe("base-only");
        SgSameNameItem? baseCoreObj = DeserializeWithCoreReader<SgSameNameItem>(xsiCtx, baseRefl);
        baseCoreObj!.GetType().ShouldBe(typeof(SgSameNameItem));
        baseCoreObj.BaseTag.ShouldBe("base-only");

        SgSameNameItem specialItem = new SgSpecialItem { BaseTag = "special", Bonus = 42 };
        byte[] specRefl = S.SerializeToUtf8Bytes(specialItem, xsiOpts);
        S.SerializeToUtf8Bytes(specialItem, metaCtx).ShouldBe(specRefl);
        xsiCtx.TrySerialize(typeof(SgSameNameItem), specialItem, out byte[]? specFast).ShouldBeTrue();
        specFast.ShouldBe(specRefl);
        SerializeWithCoreWriter(xsiCtx, specialItem).ShouldBe(specRefl);
        xsiCtx.TryDeserialize(typeof(SgSameNameItem), specRefl, out object? specObj).ShouldBeTrue();
        var specFastBack = specObj.ShouldBeOfType<SgSpecialItem>();
        specFastBack.BaseTag.ShouldBe("special");
        specFastBack.Bonus.ShouldBe(42);
        var specCoreBack = DeserializeWithCoreReader<SgSameNameItem>(xsiCtx, specRefl).ShouldBeOfType<SgSpecialItem>();
        specCoreBack.Bonus.ShouldBe(42);

        // Explicit xsi:type="SgSameNameItem" resolves to empty-namespace derived SgSpecialItem unconditionally (matches Reflection)
        byte[] explicitSameName = Encoding.UTF8.GetBytes(
            $"<SgSameNameItem xsi:type=\"SgSameNameItem\" xmlns:xsi=\"{Xsi}\"><BaseTag>win</BaseTag><Bonus>7</Bonus></SgSameNameItem>");
        var reflSameName = S.Deserialize<SgSameNameItem>(explicitSameName.AsSpan(), xsiOpts).ShouldBeOfType<SgSpecialItem>();
        reflSameName.Bonus.ShouldBe(7);
        xsiCtx.TryDeserialize(typeof(SgSameNameItem), explicitSameName, out object? fastSameName).ShouldBeTrue();
        fastSameName.ShouldBeOfType<SgSpecialItem>().Bonus.ShouldBe(7);
        DeserializeWithCoreReader<SgSameNameItem>(xsiCtx, explicitSameName).ShouldBeOfType<SgSpecialItem>().Bonus.ShouldBe(7);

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
        S.SerializeToUtf8Bytes(nestedHost, metaCtx).ShouldBe(nestedRefl);
        xsiCtx.TrySerialize(typeof(SgNestedPolyDictHost), nestedHost, out byte[]? nestedFast).ShouldBeTrue();
        nestedFast.ShouldBe(nestedRefl);
        SerializeWithCoreWriter(xsiCtx, nestedHost).ShouldBe(nestedRefl);
        (await SerializeWithPipeAsync(xsiCtx, nestedHost)).ShouldBe(nestedRefl);
        xsiCtx.TryDeserialize(typeof(SgNestedPolyDictHost), nestedRefl, out object? nestedObj).ShouldBeTrue();
        var nestedBack = nestedObj.ShouldBeOfType<SgNestedPolyDictHost>();
        nestedBack.NestedMap!["outer"]["c"].ShouldBeOfType<SgPolyCircle>().Radius.ShouldBe(5);
        nestedBack.NestedMap["outer"]["nil"].ShouldBeNull();
        nestedBack.DictOfLists!["grp"][0].ShouldBeOfType<SgPolyFilledCircle>().Fill.ShouldBe("gold");
        nestedBack.DictOfLists["grp"][1].ShouldBeNull();
        var nestedCoreBack = DeserializeWithCoreReader<SgNestedPolyDictHost>(xsiCtx, nestedRefl).ShouldBeOfType<SgNestedPolyDictHost>();
        nestedCoreBack.NestedMap!["outer"]["c"].ShouldBeOfType<SgPolyCircle>().Radius.ShouldBe(5);

        // 3. Namespaced polymorphic root null attribute order matches Reflection byte-for-byte
        byte[] nsNilRefl = S.SerializeToUtf8Bytes<SgNsPolyRootBase?>(null, xsiOpts);
        Encoding.UTF8.GetString(nsNilRefl).ShouldBe($"<NsPolyRoot xsi:nil=\"true\" xmlns:xsi=\"{Xsi}\" xmlns=\"urn:sg:poly:nsroot\" />");
        xsiCtx.TrySerialize(typeof(SgNsPolyRootBase), null, out byte[]? nsNilFast).ShouldBeTrue();
        nsNilFast.ShouldBe(nsNilRefl);
        var nsNilAbw = new ArrayBufferWriter<byte>();
        xsiCtx.TrySerialize(typeof(SgNsPolyRootBase), null, nsNilAbw).ShouldBeTrue();
        nsNilAbw.WrittenSpan.ToArray().ShouldBe(nsNilRefl);
        SerializeWithCoreWriter<SgNsPolyRootBase>(xsiCtx, null).ShouldBe(nsNilRefl);
        xsiCtx.TrySerializeToString(typeof(SgNsPolyRootBase), null, out string? nsNilStr).ShouldBeTrue();
        nsNilStr.ShouldBe(Encoding.UTF8.GetString(nsNilRefl));
        using (var nsNilMs = new MemoryStream())
        {
            xsiCtx.TrySerialize(typeof(SgNsPolyRootBase), null, nsNilMs).ShouldBeTrue();
            nsNilMs.ToArray().ShouldBe(nsNilRefl);
        }
        (await SerializeWithPipeAsync<SgNsPolyRootBase>(xsiCtx, null, expectFastPath: false)).ShouldBe(nsNilRefl);
        xsiCtx.TryDeserialize(typeof(SgNsPolyRootBase), nsNilRefl, out object? nsNilObj).ShouldBeTrue();
        nsNilObj.ShouldBeNull();
        DeserializeWithCoreReader<SgNsPolyRootBase>(xsiCtx, nsNilRefl).ShouldBeNull();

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
        S.Deserialize<SgPlainSibling>(plainWithMatchingXsi.AsSpan(), disallowXsiOpts)!.Code.ShouldBe(7);
        DeserializeWithCoreReader<SgPlainSibling>(disallowXsiCtx, plainWithMatchingXsi)!.Code.ShouldBe(7);

        byte[] plainAttrWithMatchingXsi = Encoding.UTF8.GetBytes(
            $"<SgPlainWithAttr id=\"a1\" xsi:type=\"SgPlainWithAttr\" xmlns:xsi=\"{Xsi}\"><Code>8</Code></SgPlainWithAttr>");
        var reflPlainAttr = S.Deserialize<SgPlainWithAttr>(plainAttrWithMatchingXsi.AsSpan(), disallowXsiOpts)!;
        var corePlainAttr = DeserializeWithCoreReader<SgPlainWithAttr>(disallowXsiCtx, plainAttrWithMatchingXsi)!;
        corePlainAttr.Id.ShouldBe(reflPlainAttr.Id);
        corePlainAttr.Code.ShouldBe(8);

        byte[] plainPosWithMatchingXsi = Encoding.UTF8.GetBytes(
            $"<SgPlainPositionalWithAttr id=\"p1\" xsi:type=\"SgPlainPositionalWithAttr\" xmlns:xsi=\"{Xsi}\"><Code>9</Code></SgPlainPositionalWithAttr>");
        var reflPlainPos = S.Deserialize<SgPlainPositionalWithAttr>(plainPosWithMatchingXsi.AsSpan(), disallowXsiOpts)!;
        var corePlainPos = DeserializeWithCoreReader<SgPlainPositionalWithAttr>(disallowXsiCtx, plainPosWithMatchingXsi)!;
        corePlainPos.Id.ShouldBe(reflPlainPos.Id);
        corePlainPos.Code.ShouldBe(9);

        // Mismatched xsi:type on non-poly element still fails closed via CoreXmlReader
        byte[] plainWithBadXsi = Encoding.UTF8.GetBytes(
            $"<SgPlainSibling xsi:type=\"WrongName\" xmlns:xsi=\"{Xsi}\"><Code>7</Code></SgPlainSibling>");
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => DeserializeWithCoreReader<SgPlainSibling>(disallowXsiCtx, plainWithBadXsi));

        // 4b. Non-poly element carrying xsi:type or stx:type under custom TypeDiscriminatorAttribute + Skip is ignored (matches Reflection)
        var customSkipOpts = QualifiedCustomOptions();
        var customSkipCtx = new SgPolyDefaultContext(QualifiedCustomOptions());
        byte[] plainWithXsiUnderCustom = Encoding.UTF8.GetBytes(
            $"<SgPlainSibling xsi:type=\"Other\" xmlns:xsi=\"{Xsi}\"><Code>11</Code></SgPlainSibling>");
        S.Deserialize<SgPlainSibling>(plainWithXsiUnderCustom.AsSpan(), customSkipOpts)!.Code.ShouldBe(11);
        DeserializeWithCoreReader<SgPlainSibling>(customSkipCtx, plainWithXsiUnderCustom)!.Code.ShouldBe(11);

        byte[] plainWithStxUnderCustom = Encoding.UTF8.GetBytes(
            $"<SgPlainSibling p1:type=\"Other\" xmlns:p1=\"{Stx}\"><Code>12</Code></SgPlainSibling>");
        S.Deserialize<SgPlainSibling>(plainWithStxUnderCustom.AsSpan(), customSkipOpts)!.Code.ShouldBe(12);
        DeserializeWithCoreReader<SgPlainSibling>(customSkipCtx, plainWithStxUnderCustom)!.Code.ShouldBe(12);

        // 5. Polymorphic derived type with non-readonly struct getter propagates through PipeStream exclusion cleanly
        SgNonRoPolyBase nonRoVal = new SgNonRoPolyDerived { Box = new SgMutableStruct(99) };
        byte[] nonRoRefl = S.SerializeToUtf8Bytes(nonRoVal, xsiOpts);
        xsiCtx.TrySerialize(typeof(SgNonRoPolyBase), nonRoVal, out byte[]? nonRoFast).ShouldBeTrue();
        nonRoFast.ShouldBe(nonRoRefl);
        (await SerializeWithPipeAsync(xsiCtx, nonRoVal, expectFastPath: false)).ShouldBe(nonRoRefl);
    }

    private static void AssertDcCanvasEqual(SgDcCanvas actual)
    {
        var rect = actual.Primary.ShouldBeOfType<SgDcCrossNsRect>();
        rect.Name.ShouldBe("rect");
        rect.Width.ShouldBe(10);
        rect.Height.ShouldBe(20);
        actual.Delivery.ShouldBeOfType<SgDcExpress>().Days.ShouldBe(3);
        actual.BaseDelivery!.GetType().ShouldBe(typeof(SgDcParcel));
        actual.BaseDelivery.Code.ShouldBe("BASE-0");
        actual.Items!.Count.ShouldBe(3);
        actual.Items[0].ShouldBeOfType<SgDcCircle>().Radius.ShouldBe(5);
        actual.Items[1].ShouldBeNull();
        actual.Items[2].ShouldBeOfType<SgDcFilledCircle>().Fill.ShouldBe("red");
        actual.ByKey!["a"].ShouldBeOfType<SgDcCircle>().Radius.ShouldBe(2);
        actual.ByKey["b"].ShouldBeOfType<SgDcCrossNsRect>().Height.ShouldBe(4);
        actual.ByKey["nil"].ShouldBeNull();
        actual.FrozenByKey!["f"].ShouldBeOfType<SgDcFilledCircle>().Fill.ShouldBe("navy");
        var grp = actual.Tree.ShouldBeOfType<SgDcGroup>();
        grp.Left.ShouldBeOfType<SgDcCircle>().Radius.ShouldBe(1);
        grp.Right.ShouldBeOfType<SgDcCrossNsRect>().Height.ShouldBe(3);
    }
#if NET11_0_OR_GREATER
    [Test]
    public async Task CSharp15ClosedHierarchy_DirectFastPaths_AndInferClosedOptionParity()
    {
        var inferCtx = SgClosedInferContext.Default;
        var noInferCtx = SgClosedNoInferContext.Default;
        var metaInferCtx = SgClosedInferMetadataContext.Default;

        // 1. Per-type [XmlPolymorphic(InferClosedTypePolymorphism = true)] engages fast paths even without global option!
        SgClosedShape tri = new SgClosedTriangle { Color = "emerald", Sides = 3, BaseLen = 8 };
        byte[] triRefl = S.SerializeToUtf8Bytes(tri);
        S.SerializeToUtf8Bytes(tri, metaInferCtx).ShouldBe(triRefl);
        inferCtx.TrySerialize(typeof(SgClosedShape), tri, out byte[]? triFast).ShouldBeTrue();
        triFast.ShouldBe(triRefl);
        SerializeWithCoreWriter(inferCtx, tri).ShouldBe(triRefl);
        (await SerializeWithPipeAsync(inferCtx, tri)).ShouldBe(triRefl);
        inferCtx.TryDeserialize(typeof(SgClosedShape), triRefl, out object? triObj).ShouldBeTrue();
        var triBack = triObj.ShouldBeOfType<SgClosedTriangle>();
        triBack.Color.ShouldBe("emerald");
        triBack.BaseLen.ShouldBe(8);
        ((DeserializeWithCoreReader<SgClosedShape>(inferCtx, triRefl)).ShouldBeOfType<SgClosedTriangle>().BaseLen).ShouldBe(8);

        // 2. Global closed hierarchy (no per-type attribute) dispatches on InferClosedTypePolymorphism = true context
        SgGlobalClosedEvent ev = new SgGlobalClosedPing { Source = "edge", Seq = 99 };
        var reflGlobalOpts = new XmlSerializerOptions { InferClosedTypePolymorphism = true };
        byte[] evRefl = S.SerializeToUtf8Bytes(ev, reflGlobalOpts);
        inferCtx.TrySerialize(typeof(SgGlobalClosedEvent), ev, out byte[]? evFast).ShouldBeTrue();
        evFast.ShouldBe(evRefl);
        inferCtx.TryDeserialize(typeof(SgGlobalClosedEvent), evRefl, out object? evObj).ShouldBeTrue();
        (evObj.ShouldBeOfType<SgGlobalClosedPing>().Seq).ShouldBe(99);

        // Explicit [XmlDerivedType] on closed hierarchy replaces inference even on InferClosedTypePolymorphism = false context:
        // SgExplicitClosedA engages fast path while inferred sibling SgExplicitClosedExcludedB is rejected even with runtime option!
        SgExplicitClosedBase expA = new SgExplicitClosedA { Name = "a", Code = 7 };
        byte[] expARefl = S.SerializeToUtf8Bytes(expA);
        noInferCtx.TrySerialize(typeof(SgExplicitClosedBase), expA, out byte[]? expAFast).ShouldBeTrue();
        expAFast.ShouldBe(expARefl);
        noInferCtx.TryDeserialize(typeof(SgExplicitClosedBase), expARefl, out object? expAObj).ShouldBeTrue();
        (expAObj.ShouldBeOfType<SgExplicitClosedA>().Code).ShouldBe(7);

        SgExplicitClosedBase expB = new SgExplicitClosedExcludedB { Name = "b", Extra = 8 };
        noInferCtx.TrySerialize(typeof(SgExplicitClosedBase), expB, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(expB, noInferCtx));
        var runtimeOnlyCtx = new SgClosedNoInferContext(new XmlSerializerOptions { InferClosedTypePolymorphism = true });
        runtimeOnlyCtx.TrySerialize(typeof(SgExplicitClosedBase), expB, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(expB, runtimeOnlyCtx));
    }
#endif

    [TestCase(LanguageVersion.CSharp10,NullableContextOptions.Enable)]
    [TestCase(LanguageVersion.CSharp10,NullableContextOptions.Disable)]
    [TestCase(LanguageVersion.Latest,NullableContextOptions.Enable)]
    [TestCase(LanguageVersion.Latest,NullableContextOptions.Disable)]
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

        var refs = CoreXml.TestSupport.RoslynTestReferences.Full;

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
        genDiags.ShouldBeEmpty();

        using var pe = new MemoryStream();
        var emit = updated.Emit(pe);
        emit.Success.ShouldBeTrue(string.Join("\n", emit.Diagnostics));
        emit.Diagnostics.Where(static d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning).ShouldBeEmpty();

        string generated = string.Join("\n", driver.GetRunResult().GeneratedTrees.Select(static t => t.ToString()));
        generated.ShouldContain("TryReadXsiTypeDiscriminator",Shouldly.Case.Sensitive);
        generated.ShouldContain("__xmlDcReadPoly_",Shouldly.Case.Sensitive);
    }

    [Test]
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

        var bclOnlyRefs = CoreXml.TestSupport.RoslynTestReferences.WithoutCore;

        var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
        var coreComp = CSharpCompilation.Create(
            "CoreXml",
            [CSharpSyntaxTree.ParseText(downlevelCoreSource, parseOptions)],
            bclOnlyRefs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var corePe = new MemoryStream();
        var coreEmit = coreComp.Emit(corePe);
        coreEmit.Success.ShouldBeTrue(string.Join("\n", coreEmit.Diagnostics));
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
        genDiags.ShouldBeEmpty();

        using var pe = new MemoryStream();
        var emit = updated.Emit(pe);
        emit.Success.ShouldBeTrue(string.Join("\n", emit.Diagnostics));
        emit.Diagnostics.Where(static d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning).ShouldBeEmpty();

        string generated = string.Join("\n", driver.GetRunResult().GeneratedTrees.Select(static t => t.ToString()));
        generated.ShouldContain("GetTypeInfo",Shouldly.Case.Sensitive);
        generated.ShouldNotContain("TryReadXsiTypeDiscriminator",Shouldly.Case.Sensitive);
        generated.ShouldNotContain("__WritePoly_",Shouldly.Case.Sensitive);
        generated.ShouldNotContain("IsValidNCName",Shouldly.Case.Sensitive);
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
