using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using CoreXml.Internal;
using CoreXml.Internal.Writer;
using CoreXml.Nodes;
using CoreXml.Serialization;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

public sealed class Tier1ElementNodeAndCycleTests
{
    internal const string FhirNs = "http://hl7.org/fhir";
    internal const string XhtmlNs = "http://www.w3.org/1999/xhtml";

    [Test]
    public void Tier1_ElementNode_FhirLikeGraph_HitsFastWriteAndFastRead_InBothSourceGenAndReflection()
    {
        const string richDiv =
            "<div xmlns=\"http://www.w3.org/1999/xhtml\"><p><b>Patient</b> <i>Summary</i>: <span class=\"hl\">Jane &amp; John</span></p></div>";

        var patient = new Tier1FhirLikePatient
        {
            Id = new Tier1FhirLikeString
            {
                Value = "pat-1",
                Extensions =
                [
                    new Tier1FhirLikeExtension
                    {
                        Url = "http://example.org/ext/note",
                        ValueString = new Tier1FhirLikeString { Value = "nested-ok" },
                    },
                ],
            },
            Text = new Tier1FhirLikeNarrative
            {
                Status = new Tier1FhirLikeString { Value = "generated" },
                Div = XmlElementNode.Parse(Encoding.UTF8.GetBytes(richDiv)),
            },
            Active = new Tier1FhirLikeBoolean
            {
                Value = true,
                Extensions =
                [
                    new Tier1FhirLikeExtension
                    {
                        Url = "http://example.org/ext/flag",
                        ValueBoolean = new Tier1FhirLikeBoolean { Value = false },
                    },
                ],
            },
        };

        var reflOpts = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull };
        var genCtx = new Tier1ElementNodeAndCycleContext(new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull });

        // 1. SourceGen Tier-1 FastWrite + FastRead (UTF-8 bytes/span)
        genCtx.TrySerialize(typeof(Tier1FhirLikeNarrative), patient.Text, out byte[]? genNarrBytes).ShouldBeTrue();
        genCtx.TryDeserialize(typeof(Tier1FhirLikeNarrative), genNarrBytes, out object? genNarrObj).ShouldBeTrue();
        ((Tier1FhirLikeNarrative)genNarrObj!).Div!.ToXmlString().ShouldBe(richDiv);

        genCtx.TrySerialize(typeof(Tier1FhirLikePatient), patient, out byte[]? genPatBytes).ShouldBeTrue();
        genCtx.TryDeserialize(typeof(Tier1FhirLikePatient), genPatBytes, out object? genPatObj).ShouldBeTrue();
        var genPat = (Tier1FhirLikePatient)genPatObj!;
        genPat.Id!.Value.ShouldBe("pat-1");
        genPat.Id.Extensions![0].ValueString!.Value.ShouldBe("nested-ok");
        genPat.Text!.Div!.ToXmlString().ShouldBe(richDiv);
        genPat.Active!.Value.ShouldBe(true);
        genPat.Active.Extensions![0].ValueBoolean!.Value.ShouldBe(false);

        // 2. SourceGen Tier-1 CoreXmlWriter + CoreXmlReader
        var genCoreBuf = new ArrayBufferWriter<byte>();
        using (CoreXmlWriter cw = CoreUtf8XmlWriter.Create(genCoreBuf, genCtx.Options))
            genCtx.TrySerialize(typeof(Tier1FhirLikePatient), patient, cw).ShouldBeTrue();
        using (var ms = new MemoryStream(genCoreBuf.WrittenSpan.ToArray()))
        using (CoreXmlReader cr = genCtx.Options.CreateReader(ms))
        {
            cr.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
            genCtx.TryDeserialize(typeof(Tier1FhirLikePatient), cr, out object? genCoreObj).ShouldBeTrue();
            ((Tier1FhirLikePatient)genCoreObj!).Text!.Div!.ToXmlString().ShouldBe(richDiv);
        }

        // 3. Reflection Tier-1 FastWrite (including custom getter on Tier1FhirLikeBoolean + cyclic extensions)
        //    and Reflection round-trip parity; plus Reflection Tier-1 FastRead + CoreReader on pure auto-property cyclic FHIR-like graph.
        ReflectionFastWrite.TrySerializeToBytes(patient.Text, typeof(Tier1FhirLikeNarrative), reflOpts, rootInfo: null, out byte[]? reflNarrBytes).ShouldBeTrue();
        XmlSerializer.Deserialize<Tier1FhirLikeNarrative>(reflNarrBytes!, reflOpts)!.Div!.ToXmlString().ShouldBe(richDiv);

        ReflectionFastWrite.TrySerializeToBytes(patient, typeof(Tier1FhirLikePatient), reflOpts, rootInfo: null, out byte[]? reflPatBytes).ShouldBeTrue();
        Tier1FhirLikePatient reflPat = XmlSerializer.Deserialize<Tier1FhirLikePatient>(reflPatBytes!, reflOpts)!;
        reflPat.Id!.Extensions![0].ValueString!.Value.ShouldBe("nested-ok");
        reflPat.Text!.Div!.ToXmlString().ShouldBe(richDiv);
        reflPat.Active!.Extensions![0].ValueBoolean!.Value.ShouldBe(false);

        // 4. Reflection Tier-1 CoreXmlWriter on FhirLikePatient + full Tier-1 FastWrite/FastRead/CoreWriter/CoreReader on auto-property cyclic Narrative
        var reflCoreBuf = new ArrayBufferWriter<byte>();
        using (CoreXmlWriter cw = CoreUtf8XmlWriter.Create(reflCoreBuf, reflOpts))
            ReflectionFastWrite.TrySerializeToCoreWriter(cw, patient, typeof(Tier1FhirLikePatient), reflOpts, rootInfo: null).ShouldBeTrue();
        XmlSerializer.Deserialize<Tier1FhirLikePatient>(reflCoreBuf.WrittenSpan, reflOpts)!.Text!.Div!.ToXmlString().ShouldBe(richDiv);

        var autoNarrative = new Tier1AutoNarrative
        {
            Status = new Tier1AutoString
            {
                Value = "generated",
                Extensions = [new Tier1AutoExtension { Url = "http://example.org/ext/auto", ValueString = new Tier1AutoString { Value = "ok" } }],
            },
            Div = XmlElementNode.Parse(Encoding.UTF8.GetBytes(richDiv)),
        };
        ReflectionFastWrite.TrySerializeToBytes(autoNarrative, typeof(Tier1AutoNarrative), reflOpts, rootInfo: null, out byte[]? autoNarrBytes).ShouldBeTrue();
        ReflectionFastRead.TryDeserializeSpan(autoNarrBytes!, typeof(Tier1AutoNarrative), reflOpts, rootInfo: null, out object? autoNarrObj).ShouldBeTrue();
        ((Tier1AutoNarrative)autoNarrObj!).Div!.ToXmlString().ShouldBe(richDiv);
        ((Tier1AutoNarrative)autoNarrObj).Status!.Extensions![0].ValueString!.Value.ShouldBe("ok");

        var autoCoreBuf = new ArrayBufferWriter<byte>();
        using (CoreXmlWriter cw = CoreUtf8XmlWriter.Create(autoCoreBuf, reflOpts))
            ReflectionFastWrite.TrySerializeToCoreWriter(cw, autoNarrative, typeof(Tier1AutoNarrative), reflOpts, rootInfo: null).ShouldBeTrue();
        using (var ms = new MemoryStream(autoCoreBuf.WrittenSpan.ToArray()))
        using (CoreXmlReader cr = reflOpts.CreateReader(ms))
        {
            ReflectionFastRead.TryDeserializeFromCoreReader(cr, typeof(Tier1AutoNarrative), reflOpts, rootInfo: null, out object? autoCoreObj).ShouldBeTrue();
            ((Tier1AutoNarrative)autoCoreObj!).Div!.ToXmlString().ShouldBe(richDiv);
        }

        // 5. Parity & default-namespace elision + XHTML re-declaration
        string genXml = Encoding.UTF8.GetString(genPatBytes!);
        string reflXml = Encoding.UTF8.GetString(reflPatBytes!);
        genXml.ShouldBe(reflXml);
        genXml.ShouldContain($"<Patient xmlns=\"{FhirNs}\">", Case.Sensitive);
        genXml.ShouldContain("<text><status value=\"generated\" /><div xmlns=\"http://www.w3.org/1999/xhtml\">", Case.Sensitive);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Tier1_PureConcreteCycle_ThrowsOnRuntimeCycle_DeclinesWhenIgnoreCycles_EnforcesMaxDepth(bool generated)
    {
        var opts = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull };
        var ctx = generated ? new Tier1ElementNodeAndCycleContext(opts) : null;

        // Self-cycle
        var self = new Tier1PureCycleNode { Id = "self" };
        self.Next = self;
        AssertCycleThrows(self, opts, ctx);

        // Mutual cycle (A -> B -> A)
        var a = new Tier1PureCycleNode { Id = "a" };
        var b = new Tier1PureCycleNode { Id = "b", Next = a };
        a.Next = b;
        AssertCycleThrows(a, opts, ctx);

        // Collection cycle (A -> Items[B] -> Items[A])
        var c1 = new Tier1PureCycleNode { Id = "c1" };
        var c2 = new Tier1PureCycleNode { Id = "c2", Items = [c1] };
        c1.Items = [c2];
        AssertCycleThrows(c1, opts, ctx);

        // IgnoreReferenceCycles = true declines Tier-1 cleanly and falls back to general serializer
        var ignoreOpts = new XmlSerializerOptions { IgnoreReferenceCycles = true, DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull };
        if (generated)
        {
            var ignoreCtx = new Tier1ElementNodeAndCycleContext(ignoreOpts);
            ignoreCtx.TrySerialize(typeof(Tier1PureCycleNode), self, out _).ShouldBeFalse();
            byte[] ignored = XmlSerializer.SerializeToUtf8Bytes(self, ignoreCtx);
            Encoding.UTF8.GetString(ignored).ShouldContain("id=\"self\"", Case.Sensitive);
        }
        else
        {
            ReflectionFastWrite.TrySerializeToBytes(self, typeof(Tier1PureCycleNode), ignoreOpts, rootInfo: null, out _).ShouldBeFalse();
            byte[] ignored = XmlSerializer.SerializeToUtf8Bytes(self, ignoreOpts);
            Encoding.UTF8.GetString(ignored).ShouldContain("id=\"self\"", Case.Sensitive);
        }

        // Acyclic chain at exact depth 64 succeeds on Tier-1
        Tier1PureCycleNode chain64 = BuildChain(64);
        if (generated)
        {
            ctx!.TrySerialize(typeof(Tier1PureCycleNode), chain64, out byte[]? bytes64).ShouldBeTrue();
            ctx.TryDeserialize(typeof(Tier1PureCycleNode), bytes64, out object? round64).ShouldBeTrue();
            CountChainDepth((Tier1PureCycleNode)round64!).ShouldBe(64);
        }
        else
        {
            ReflectionFastWrite.TrySerializeToBytes(chain64, typeof(Tier1PureCycleNode), opts, rootInfo: null, out byte[]? bytes64).ShouldBeTrue();
            ReflectionFastRead.TryDeserializeSpan(bytes64!, typeof(Tier1PureCycleNode), opts, rootInfo: null, out object? round64).ShouldBeTrue();
            CountChainDepth((Tier1PureCycleNode)round64!).ShouldBe(64);
        }

        // Acyclic chain at depth 65 (> MaxDepth 64) throws XmlProcessingException on both UTF-8 fast path and CoreWriter
        Tier1PureCycleNode chain65 = BuildChain(65);
        Should.Throw<XmlProcessingException>(() =>
        {
            if (generated)
                ctx!.TrySerialize(typeof(Tier1PureCycleNode), chain65, out _);
            else
                ReflectionFastWrite.TrySerializeToBytes(chain65, typeof(Tier1PureCycleNode), opts, rootInfo: null, out _);
        });
        Should.Throw<XmlProcessingException>(() =>
        {
            var buf = new ArrayBufferWriter<byte>();
            using CoreXmlWriter cw = CoreUtf8XmlWriter.Create(buf, opts);
            if (generated)
                ctx!.TrySerialize(typeof(Tier1PureCycleNode), chain65, cw);
            else
                ReflectionFastWrite.TrySerializeToCoreWriter(cw, chain65, typeof(Tier1PureCycleNode), opts, rootInfo: null);
        });
    }

    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    [TestCase(true, true)]
    public void Tier1_MultiPropertyElementNode_SharesNamespaceBudgetPerDocument(bool generated, bool useCoreReader)
    {
        string uri = "urn:" + new string('x', 80);
        string input = $"""<multi xmlns:p="{uri}"><a/><b/><c/></multi>""";
        byte[] utf8 = Encoding.UTF8.GetBytes(input);

        // Low budget (= input.Length) must fail because 3 captures each inherit xmlns:p="urn:xxxx..."
        var lowOpts = new XmlSerializerOptions { MaxCharactersInDocument = input.Length };
        var lowCtx = generated ? new Tier1ElementNodeAndCycleContext(lowOpts) : null;
        Should.Throw<XmlProcessingException>(() => ReadMulti(utf8, lowOpts, lowCtx, useCoreReader));

        // Exact budget (= 3 * (2 + uri.Length)) must succeed on Tier-1 and preserve xmlns:p on all 3 captures
        var exactOpts = new XmlSerializerOptions { MaxCharactersInDocument = 3 * (2 + uri.Length) };
        var exactCtx = generated ? new Tier1ElementNodeAndCycleContext(exactOpts) : null;
        for (int pass = 0; pass < 2; pass++)
        {
            Tier1MultiElementNodes multi = ReadMulti(utf8, exactOpts, exactCtx, useCoreReader);
            multi.A.ShouldNotBeNull();
            multi.B.ShouldNotBeNull();
            multi.C.ShouldNotBeNull();
            multi.A!.ToXmlString().ShouldContain(uri, Case.Sensitive);
            multi.B!.ToXmlString().ShouldContain(uri, Case.Sensitive);
            multi.C!.ToXmlString().ShouldContain(uri, Case.Sensitive);
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Tier1_ElementNode_EdgeCases_MismatchedNames_CaseInsensitive_ExactMaxDepth_Prefixed_Attached_CDataCommentPi(bool generated)
    {
        var opts = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull };
        var ctx = generated ? new Tier1ElementNodeAndCycleContext(opts) : null;

        // 1. Mismatched LocalName and mismatched NamespaceUri throw on FastWrite and CoreWriter
        var wrongLocal = new Tier1FhirLikeNarrative { Div = XmlElementNode.Parse("<span xmlns=\"http://www.w3.org/1999/xhtml\"/>"u8) };
        var wrongNs = new Tier1FhirLikeNarrative { Div = XmlElementNode.Parse("<div xmlns=\"urn:wrong\"/>"u8) };
        foreach (Tier1FhirLikeNarrative bad in new[] { wrongLocal, wrongNs })
        {
            Should.Throw<XmlProcessingException>(() =>
            {
                if (generated) ctx!.TrySerialize(typeof(Tier1FhirLikeNarrative), bad, out _);
                else ReflectionFastWrite.TrySerializeToBytes(bad, typeof(Tier1FhirLikeNarrative), opts, rootInfo: null, out _);
            });
            Should.Throw<XmlProcessingException>(() =>
            {
                var buf = new ArrayBufferWriter<byte>();
                using CoreXmlWriter cw = CoreUtf8XmlWriter.Create(buf, opts);
                if (generated) ctx!.TrySerialize(typeof(Tier1FhirLikeNarrative), bad, cw);
                else ReflectionFastWrite.TrySerializeToCoreWriter(cw, bad, typeof(Tier1FhirLikeNarrative), opts, rootInfo: null);
            });
        }

        // 2. PropertyNameCaseInsensitive matches <DIV> on Tier-1 FastRead and CoreReader
        const string ciInput = $"<Narrative xmlns=\"{FhirNs}\"><DIV xmlns=\"{XhtmlNs}\"><p>case-ok</p></DIV></Narrative>";
        byte[] ciBytes = Encoding.UTF8.GetBytes(ciInput);
        var ciOpts = new XmlSerializerOptions { PropertyNameCaseInsensitive = true };
        var ciCtx = generated ? new Tier1ElementNodeAndCycleContext(ciOpts) : null;
        if (generated)
        {
            ciCtx!.TryDeserialize(typeof(Tier1AutoNarrative), ciBytes, out object? ciObj).ShouldBeTrue();
            ((Tier1AutoNarrative)ciObj!).Div!.LocalName.ShouldBe("DIV");
            using var ms = new MemoryStream(ciBytes);
            using CoreXmlReader cr = ciOpts.CreateReader(ms);
            cr.MoveToContent();
            ciCtx.TryDeserialize(typeof(Tier1AutoNarrative), cr, out object? ciCoreObj).ShouldBeTrue();
            ((Tier1AutoNarrative)ciCoreObj!).Div!.LocalName.ShouldBe("DIV");
        }
        else
        {
            ReflectionFastRead.TryDeserializeSpan(ciBytes, typeof(Tier1AutoNarrative), ciOpts, rootInfo: null, out object? ciObj).ShouldBeTrue();
            ((Tier1AutoNarrative)ciObj!).Div!.LocalName.ShouldBe("DIV");
            using var ms = new MemoryStream(ciBytes);
            using CoreXmlReader cr = ciOpts.CreateReader(ms);
            ReflectionFastRead.TryDeserializeFromCoreReader(cr, typeof(Tier1AutoNarrative), ciOpts, rootInfo: null, out object? ciCoreObj).ShouldBeTrue();
            ((Tier1AutoNarrative)ciCoreObj!).Div!.LocalName.ShouldBe("DIV");
        }

        // 3. Exact MaxDepth: depth 3 (<multi> -> <a> -> <b>) passes at MaxDepth=3 and fails at MaxDepth=2,
        // and default MaxDepth=64 passes at depth 64 and fails at depth 65 directly on Tier-1.
        byte[] depthInput = "<multi><a><b>leaf</b></a></multi>"u8.ToArray();
        var depth3Opts = new XmlSerializerOptions { MaxDepth = 3 };
        var depth2Opts = new XmlSerializerOptions { MaxDepth = 2 };
        var depth2Ctx = generated ? new Tier1ElementNodeAndCycleContext(depth2Opts) : null;
        Tier1MultiElementNodes okDepth = generated
            ? XmlSerializer.Deserialize<Tier1MultiElementNodes>(depthInput, new Tier1ElementNodeAndCycleContext(depth3Opts))!
            : XmlSerializer.Deserialize<Tier1MultiElementNodes>(depthInput, depth3Opts)!;
        okDepth.A!.ToXmlString().ShouldBe("<a><b>leaf</b></a>");

        Should.Throw<XmlProcessingException>(() =>
            _ = generated
                ? XmlSerializer.Deserialize<Tier1MultiElementNodes>(depthInput, depth2Ctx!)
                : XmlSerializer.Deserialize<Tier1MultiElementNodes>(depthInput, depth2Opts));
        Should.Throw<XmlProcessingException>(() =>
            _ = generated
                ? XmlSerializer.SerializeToUtf8Bytes(okDepth, depth2Ctx!)
                : XmlSerializer.SerializeToUtf8Bytes(okDepth, depth2Opts));

        byte[] depth64Input = Encoding.UTF8.GetBytes("<multi><a>" + string.Concat(Enumerable.Repeat("<x>", 62)) + "ok" + string.Concat(Enumerable.Repeat("</x>", 62)) + "</a></multi>");
        byte[] depth65Input = Encoding.UTF8.GetBytes("<multi><a>" + string.Concat(Enumerable.Repeat("<x>", 63)) + "ok" + string.Concat(Enumerable.Repeat("</x>", 63)) + "</a></multi>");
        Tier1MultiElementNodes parsed64;
        if (generated)
        {
            ctx!.TryDeserialize(typeof(Tier1MultiElementNodes), depth64Input, out object? obj64).ShouldBeTrue();
            parsed64 = (Tier1MultiElementNodes)obj64!;
            ctx.TrySerialize(typeof(Tier1MultiElementNodes), parsed64, out _).ShouldBeTrue();
            Should.Throw<XmlProcessingException>(() =>
            {
                if (!ctx.TryDeserialize(typeof(Tier1MultiElementNodes), depth65Input, out _))
                    XmlSerializer.Deserialize<Tier1MultiElementNodes>(depth65Input, ctx);
            });
        }
        else
        {
            ReflectionFastRead.TryDeserializeSpan(depth64Input, typeof(Tier1MultiElementNodes), opts, rootInfo: null, out object? obj64).ShouldBeTrue();
            parsed64 = (Tier1MultiElementNodes)obj64!;
            ReflectionFastWrite.TrySerializeToBytes(parsed64, typeof(Tier1MultiElementNodes), opts, rootInfo: null, out _).ShouldBeTrue();
            Should.Throw<XmlProcessingException>(() =>
            {
                if (!ReflectionFastRead.TryDeserializeSpan(depth65Input, typeof(Tier1MultiElementNodes), opts, rootInfo: null, out _))
                    XmlSerializer.Deserialize<Tier1MultiElementNodes>(depth65Input, opts);
            });
        }

        // Build an XmlElementNode of depth 64 inside <multi> (total depth 65) and verify write rejects it on Tier-1
        var deepNode = new XmlElementNode("a");
        XmlElementNode curDeep = deepNode;
        for (int i = 0; i < 63; i++)
        {
            var next = new XmlElementNode("x");
            curDeep.Add(next);
            curDeep = next;
        }
        var tooDeepWrite = new Tier1MultiElementNodes { A = deepNode };
        Should.Throw<XmlProcessingException>(() =>
        {
            if (generated) ctx!.TrySerialize(typeof(Tier1MultiElementNodes), tooDeepWrite, out _);
            else ReflectionFastWrite.TrySerializeToBytes(tooDeepWrite, typeof(Tier1MultiElementNodes), opts, rootInfo: null, out _);
        });

        // 4. Prefixed element, inherited QName prefixes, CDATA, comment, PI round-trip through Tier-1 FastWrite/CoreWriter/FastRead/CoreReader
        const string richPrefixed =
            "<multi xmlns:c=\"urn:c\" xmlns:p=\"urn:codes\" xmlns:v=\"urn:vendor\">" +
            "<a xmlns:q=\"urn:inner\" v:id=\"42\" xsi:type=\"p:Code\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">" +
            "pre<![CDATA[<raw>]]><!--note--><?pi data?>post</a>" +
            "</multi>";
        byte[] richBytes = Encoding.UTF8.GetBytes(richPrefixed);
        Tier1MultiElementNodes parsedRich;
        if (generated)
        {
            ctx!.TryDeserialize(typeof(Tier1MultiElementNodes), richBytes, out object? richObj).ShouldBeTrue();
            parsedRich = (Tier1MultiElementNodes)richObj!;
            ctx.TrySerialize(typeof(Tier1MultiElementNodes), parsedRich, out byte[]? reBytes).ShouldBeTrue();
            string reXml = Encoding.UTF8.GetString(reBytes!);
            reXml.ShouldContain("xmlns:p=\"urn:codes\"", Case.Sensitive);
            reXml.ShouldContain("<![CDATA[<raw>]]>", Case.Sensitive);
            reXml.ShouldContain("<!--note-->", Case.Sensitive);
            reXml.ShouldContain("<?pi data?>", Case.Sensitive);

            var cwBuf = new ArrayBufferWriter<byte>();
            using (CoreXmlWriter cw = CoreUtf8XmlWriter.Create(cwBuf, opts))
                ctx.TrySerialize(typeof(Tier1MultiElementNodes), parsedRich, cw).ShouldBeTrue();
            Encoding.UTF8.GetString(cwBuf.WrittenSpan).ShouldContain("xmlns:p=\"urn:codes\"", Case.Sensitive);
        }
        else
        {
            ReflectionFastRead.TryDeserializeSpan(richBytes, typeof(Tier1MultiElementNodes), opts, rootInfo: null, out object? richObj).ShouldBeTrue();
            parsedRich = (Tier1MultiElementNodes)richObj!;
            ReflectionFastWrite.TrySerializeToBytes(parsedRich, typeof(Tier1MultiElementNodes), opts, rootInfo: null, out byte[]? reBytes).ShouldBeTrue();
            string reXml = Encoding.UTF8.GetString(reBytes!);
            reXml.ShouldContain("xmlns:p=\"urn:codes\"", Case.Sensitive);
            reXml.ShouldContain("<![CDATA[<raw>]]>", Case.Sensitive);
            reXml.ShouldContain("<!--note-->", Case.Sensitive);
            reXml.ShouldContain("<?pi data?>", Case.Sensitive);
        }

        // 5. Attached subtree (Parent != null) falls back cleanly and preserves ancestor namespace declarations
        XmlElementNode parentDoc = XmlElementNode.Parse("<outer xmlns:ext=\"urn:ext\"><a ext:k=\"1\"><inner>ok</inner></a></outer>"u8);
        XmlElementNode attachedChild = parentDoc.Elements("a").Single();
        attachedChild.Parent.ShouldNotBeNull();
        var withAttached = new Tier1MultiElementNodes { A = attachedChild };
        byte[] attachedOut;
        if (generated)
            ctx!.TrySerialize(typeof(Tier1MultiElementNodes), withAttached, out attachedOut!).ShouldBeTrue();
        else
            ReflectionFastWrite.TrySerializeToBytes(withAttached, typeof(Tier1MultiElementNodes), opts, rootInfo: null, out attachedOut!).ShouldBeTrue();
        string attachedXml = Encoding.UTF8.GetString(attachedOut);
        attachedXml.ShouldContain("xmlns:ext=\"urn:ext\"", Case.Sensitive);
        attachedXml.ShouldContain("ext:k=\"1\"", Case.Sensitive);
        attachedXml.ShouldContain("<inner>ok</inner>", Case.Sensitive);
    }

    private static void AssertCycleThrows(Tier1PureCycleNode cyclic, XmlSerializerOptions opts, Tier1ElementNodeAndCycleContext? ctx)
    {
        XmlProcessingException ex1 = Should.Throw<XmlProcessingException>(() =>
        {
            if (ctx is not null)
                ctx.TrySerialize(typeof(Tier1PureCycleNode), cyclic, out _);
            else
                ReflectionFastWrite.TrySerializeToBytes(cyclic, typeof(Tier1PureCycleNode), opts, rootInfo: null, out _);
        });
        ex1.Message.ShouldContain("cycle", Case.Insensitive);

        XmlProcessingException ex2 = Should.Throw<XmlProcessingException>(() =>
        {
            var buf = new ArrayBufferWriter<byte>();
            using CoreXmlWriter cw = CoreUtf8XmlWriter.Create(buf, opts);
            if (ctx is not null)
                ctx.TrySerialize(typeof(Tier1PureCycleNode), cyclic, cw);
            else
                ReflectionFastWrite.TrySerializeToCoreWriter(cw, cyclic, typeof(Tier1PureCycleNode), opts, rootInfo: null);
        });
        ex2.Message.ShouldContain("cycle", Case.Insensitive);
    }

    private static Tier1MultiElementNodes ReadMulti(byte[] utf8, XmlSerializerOptions opts, Tier1ElementNodeAndCycleContext? ctx, bool useCoreReader)
    {
        if (useCoreReader)
        {
            using var ms = new MemoryStream(utf8);
            using CoreXmlReader cr = opts.CreateReader(ms);
            if (ctx is not null)
            {
                cr.MoveToContent();
                ctx.TryDeserialize(typeof(Tier1MultiElementNodes), cr, out object? obj).ShouldBeTrue();
                return (Tier1MultiElementNodes)obj!;
            }
            ReflectionFastRead.TryDeserializeFromCoreReader(cr, typeof(Tier1MultiElementNodes), opts, rootInfo: null, out object? reflObj).ShouldBeTrue();
            return (Tier1MultiElementNodes)reflObj!;
        }

        if (ctx is not null)
        {
            ctx.TryDeserialize(typeof(Tier1MultiElementNodes), utf8, out object? obj).ShouldBeTrue();
            return (Tier1MultiElementNodes)obj!;
        }
        ReflectionFastRead.TryDeserializeSpan(utf8, typeof(Tier1MultiElementNodes), opts, rootInfo: null, out object? reflSpanObj).ShouldBeTrue();
        return (Tier1MultiElementNodes)reflSpanObj!;
    }

    private static Tier1PureCycleNode BuildChain(int depth)
    {
        var root = new Tier1PureCycleNode { Id = "n0" };
        Tier1PureCycleNode cur = root;
        for (int i = 1; i < depth; i++)
        {
            var next = new Tier1PureCycleNode { Id = $"n{i}" };
            cur.Next = next;
            cur = next;
        }
        return root;
    }

    private static int CountChainDepth(Tier1PureCycleNode node)
    {
        int count = 1;
        Tier1PureCycleNode? cur = node.Next;
        while (cur is not null)
        {
            count++;
            cur = cur.Next;
        }
        return count;
    }

    private static Tier1PureCycleNode GetTail(Tier1PureCycleNode node)
    {
        Tier1PureCycleNode cur = node;
        while (cur.Next is not null)
            cur = cur.Next;
        return cur;
    }

    [Test]
    public void FastConverterBridge_ReadLeafWithConverter_MalformedAndPrologSlices_NormalizeToXmlProcessingExceptionAndPreserveBudget()
    {
        var opts = new XmlSerializerOptions { MaxCharactersInDocument = 1024 };
        var converter = new XmlElementNodeConverter();
        KeyValuePair<string, string>[] ancestors = [new("p", "urn:example")];

        // Leading whitespace / comment / PI before root element must never throw IndexOutOfRangeException:
        // Utf8CoreXmlReader fallback either parses the element or throws normalized XmlProcessingException.
        foreach (byte[] prologSlice in new[]
        {
            " <a/>"u8.ToArray(),
            "<!--c--><a/>"u8.ToArray(),
            "<?pi data?><a/>"u8.ToArray(),
        })
        {
            long prev = FastConverterBridge.BeginElementNodeBudget(1024);
            try
            {
                object? parsed = FastConverterBridge.ReadLeafWithConverter(
                    converter, typeof(XmlElementNode), prologSlice, ancestors, remainingMaxDepth: 63, opts);
                XmlElementNode node = parsed.ShouldBeOfType<XmlElementNode>();
                node.LocalName.ShouldBe("a");
            }
            finally
            {
                FastConverterBridge.EndElementNodeBudget(prev);
            }
        }

        // Leading UTF-8 BOM inside an element slice with ancestor namespaces must fail with XmlProcessingException (never silently stripped).
        byte[] bomSlice = [0xEF, 0xBB, 0xBF, .. "<a/>"u8];
        long bomPrev = FastConverterBridge.BeginElementNodeBudget(1024);
        try
        {
            Should.Throw<XmlProcessingException>(() =>
                FastConverterBridge.ReadLeafWithConverter(converter, typeof(XmlElementNode), bomSlice, ancestors, remainingMaxDepth: 63, opts));
        }
        finally
        {
            FastConverterBridge.EndElementNodeBudget(bomPrev);
        }

        // Malformed XML slices must normalize to XmlProcessingException (never raw FormatException/NotSupportedException)
        // and must NOT leak/consume the active namespace budget on bailout.
        byte[][] malformedSlices =
        [
            "<a>&unknown;</a>"u8.ToArray(),
            "<a bad"u8.ToArray(),
            "<a>]]></a>"u8.ToArray(),
            "<a><!-- -- --></a>"u8.ToArray(),
            [0xFF, 0xFE, (byte)'<', 0, (byte)'a', 0, (byte)'/', 0, (byte)'>', 0],
        ];
        foreach (byte[] bad in malformedSlices)
        {
            long prev = FastConverterBridge.BeginElementNodeBudget(1024);
            try
            {
                Should.Throw<XmlProcessingException>(() =>
                    FastConverterBridge.ReadLeafWithConverter(converter, typeof(XmlElementNode), bad, ancestors, remainingMaxDepth: 63, opts));
            }
            finally
            {
                FastConverterBridge.EndElementNodeBudget(prev);
            }
        }

        // Verify BeginElementNodeBudget clamps long.MaxValue - 1 without overflowing into unlimited sentinel bug
        long prevMax = FastConverterBridge.BeginElementNodeBudget(long.MaxValue - 1);
        try
        {
            object? ok = FastConverterBridge.ReadLeafWithConverter(converter, typeof(XmlElementNode), "<a/>"u8, ancestorNamespaces: null, remainingMaxDepth: 63, opts);
            ok.ShouldBeOfType<XmlElementNode>().LocalName.ShouldBe("a");
        }
        finally
        {
            FastConverterBridge.EndElementNodeBudget(prevMax);
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Tier1_PureConcreteCycle_EnforcesExactMaxDepth64_AcrossAllChildKinds_AndCustomCoreXmlWriter(bool generated)
    {
        var ignoreNullOpts = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull };
        var ignoreNullCtx = generated ? new Tier1ElementNodeAndCycleContext(ignoreNullOpts) : null;
        var neverIgnoreOpts = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.Never };
        var neverIgnoreCtx = generated ? new Tier1ElementNodeAndCycleContext(neverIgnoreOpts) : null;

        // CoreXmlWriter with MaxDepth=1024 simulates a custom CoreXmlWriter subclass without CoreUtf8XmlWriter's 64 cap
        var highWriterOpts = new XmlSerializerOptions { MaxDepth = 1024 };
        highWriterOpts.MakeReadOnly();

        void AssertDepthThrows(Tier1PureCycleNode root, XmlSerializerOptions opts, Tier1ElementNodeAndCycleContext? ctx)
        {
            Should.Throw<XmlProcessingException>(() =>
            {
                if (ctx is not null)
                    ctx.TrySerialize(typeof(Tier1PureCycleNode), root, out _);
                else
                    ReflectionFastWrite.TrySerializeToBytes(root, typeof(Tier1PureCycleNode), opts, rootInfo: null, out _);
            });

            Should.Throw<XmlProcessingException>(() =>
            {
                var buf = new ArrayBufferWriter<byte>();
                using CoreXmlWriter cw = CoreUtf8XmlWriter.Create(buf, highWriterOpts);
                if (ctx is not null)
                    ctx.TrySerialize(typeof(Tier1PureCycleNode), root, cw);
                else
                    ReflectionFastWrite.TrySerializeToCoreWriter(cw, root, typeof(Tier1PureCycleNode), opts, rootInfo: null);
            });
        }

        // 1. Depth-64 chain with DefaultIgnoreCondition.Never emits <next xsi:nil="true" /> at depth 65 -> must throw
        AssertDepthThrows(BuildChain(64), neverIgnoreOpts, neverIgnoreCtx);

        // 2. Depth-64 chain with empty wrapped collection on n63 -> <items /> at depth 65 -> must throw
        Tier1PureCycleNode emptyColAt64 = BuildChain(64);
        GetTail(emptyColAt64).Items = [];
        AssertDepthThrows(emptyColAt64, ignoreNullOpts, ignoreNullCtx);

        // 3. Depth-64 chain with scalar element on n63 -> <label>x</label> at depth 65 -> must throw
        Tier1PureCycleNode scalarAt64 = BuildChain(64);
        GetTail(scalarAt64).Label = "x";
        AssertDepthThrows(scalarAt64, ignoreNullOpts, ignoreNullCtx);

        // 4. Depth-63 chain with [null] item on n62 -> <items> (64) -> <Item xsi:nil="true" /> (65) -> must throw
        Tier1PureCycleNode nilItemAt63 = BuildChain(63);
        GetTail(nilItemAt63).Items = [null!];
        AssertDepthThrows(nilItemAt63, ignoreNullOpts, ignoreNullCtx);

        // 5. Depth-63 chain with non-cyclic leaf child on n62 -> <leaf> (64) -> <text>x</text> (65) -> must throw
        Tier1PureCycleNode leafAt63 = BuildChain(63);
        GetTail(leafAt63).Leaf = new Tier1CycleLeaf { Text = "x" };
        AssertDepthThrows(leafAt63, ignoreNullOpts, ignoreNullCtx);

        // 6. Depth-64 chain with empty dictionary on n63 -> <map /> at depth 65 -> must throw
        Tier1PureCycleNode emptyDictAt64 = BuildChain(64);
        GetTail(emptyDictAt64).Map = new Dictionary<string, string>(StringComparer.Ordinal);
        AssertDepthThrows(emptyDictAt64, ignoreNullOpts, ignoreNullCtx);

        // 7. Depth-63 chain with populated dictionary on n62 -> <map> (64) -> <Entry> (65) -> <Value> (66) -> must throw
        Tier1PureCycleNode dictEntryAt63 = BuildChain(63);
        GetTail(dictEntryAt63).Map = new Dictionary<string, string>(StringComparer.Ordinal) { ["k"] = "v" };
        AssertDepthThrows(dictEntryAt63, ignoreNullOpts, ignoreNullCtx);
    }

    [Test]
    public async Task ReflectionStreaming_DeclinesHasRequiredAttributesWithCustomGetter_AndStreamsCleanlyViaFallback()
    {
        var patient = new Tier1FhirLikePatient
        {
            Id = new Tier1FhirLikeString { Value = "pat-stream" },
            Active = new Tier1FhirLikeBoolean
            {
                Value = true,
                Extensions = [new Tier1FhirLikeExtension { Url = "http://example.org/ext/s", ValueBoolean = new Tier1FhirLikeBoolean { Value = false } }],
            },
        };
        var list = new List<Tier1FhirLikePatient> { patient };
        var dict = new Dictionary<string, Tier1FhirLikePatient>(StringComparer.Ordinal) { ["p1"] = patient };

        var opts = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull };

        ReflectionFastWrite.TryGetStreamingPlan(patient, typeof(Tier1FhirLikePatient), opts, rootInfo: null, out _).ShouldBeFalse();
        ReflectionFastWrite.TryGetStreamingCollectionPlan(list, typeof(List<Tier1FhirLikePatient>), "ArrayOfTier1FhirLikePatient", "", opts, rootInfo: null, out _).ShouldBeFalse();
        ReflectionFastWrite.TryGetStreamingCollectionPlan(dict, typeof(Dictionary<string, Tier1FhirLikePatient>), "Dictionary", "", opts, rootInfo: null, out _).ShouldBeFalse();

        static async Task<byte[]> StreamViaPipeAsync<T>(T value, XmlSerializerOptions o)
        {
            using var ms = new MemoryStream();
            var pw = PipeWriter.Create(ms, new StreamPipeWriterOptions(leaveOpen: true));
            try
            {
                await XmlSerializer.SerializeAsync(pw, value, o);
            }
            finally
            {
                await pw.CompleteAsync();
            }
            return ms.ToArray();
        }

        Encoding.UTF8.GetString(await StreamViaPipeAsync(patient, opts))
            .ShouldBe(Encoding.UTF8.GetString(XmlSerializer.SerializeToUtf8Bytes(patient, opts)));
        Encoding.UTF8.GetString(await StreamViaPipeAsync(list, opts))
            .ShouldBe(Encoding.UTF8.GetString(XmlSerializer.SerializeToUtf8Bytes(list, opts)));
        Encoding.UTF8.GetString(await StreamViaPipeAsync(dict, opts))
            .ShouldBe(Encoding.UTF8.GetString(XmlSerializer.SerializeToUtf8Bytes(dict, opts)));
    }
}

[XmlRoot("Narrative", Namespace = Tier1ElementNodeAndCycleTests.FhirNs)]
public sealed class Tier1FhirLikeNarrative
{
    [XmlElement("status", Namespace = Tier1ElementNodeAndCycleTests.FhirNs)]
    public Tier1FhirLikeString? Status { get; set; }

    [XmlElement("div", Namespace = Tier1ElementNodeAndCycleTests.XhtmlNs)]
    public XmlElementNode? Div { get; set; }
}

public sealed class Tier1FhirLikeString
{
    [XmlAttribute("value")]
    public string? Value { get; set; }

    [XmlElement("extension", Namespace = Tier1ElementNodeAndCycleTests.FhirNs, IsUnwrapped = true)]
    public List<Tier1FhirLikeExtension>? Extensions { get; set; }
}

public sealed class Tier1FhirLikeBoolean
{
    [XmlIgnore]
    public bool? Value { get; set; }

    [XmlAttribute("value")]
    public string? RawValue
    {
        get => Value.HasValue ? (Value.Value ? "true" : "false") : null;
        set => Value = value is null
            ? null
            : string.Equals(value, "true", StringComparison.Ordinal)
                ? true
                : string.Equals(value, "false", StringComparison.Ordinal)
                    ? false
                    : throw new FormatException("Invalid boolean.");
    }

    [XmlElement("extension", Namespace = Tier1ElementNodeAndCycleTests.FhirNs, IsUnwrapped = true)]
    public List<Tier1FhirLikeExtension>? Extensions { get; set; }
}

public sealed class Tier1FhirLikeExtension
{
    [XmlAttribute("url")]
    [XmlRequired]
    public string? Url { get; set; }

    [XmlElement("valueString", Namespace = Tier1ElementNodeAndCycleTests.FhirNs)]
    public Tier1FhirLikeString? ValueString { get; set; }

    [XmlElement("valueBoolean", Namespace = Tier1ElementNodeAndCycleTests.FhirNs)]
    public Tier1FhirLikeBoolean? ValueBoolean { get; set; }

    [XmlElement("extension", Namespace = Tier1ElementNodeAndCycleTests.FhirNs, IsUnwrapped = true)]
    public List<Tier1FhirLikeExtension>? Extensions { get; set; }
}

[XmlRoot("Patient", Namespace = Tier1ElementNodeAndCycleTests.FhirNs)]
public sealed class Tier1FhirLikePatient
{
    [XmlElement("id", Namespace = Tier1ElementNodeAndCycleTests.FhirNs)]
    public Tier1FhirLikeString? Id { get; set; }

    [XmlElement("text", Namespace = Tier1ElementNodeAndCycleTests.FhirNs)]
    public Tier1FhirLikeNarrative? Text { get; set; }

    [XmlElement("active", Namespace = Tier1ElementNodeAndCycleTests.FhirNs)]
    public Tier1FhirLikeBoolean? Active { get; set; }
}

[XmlRoot("multi")]
public sealed class Tier1MultiElementNodes
{
    [XmlElement("a")]
    public XmlElementNode? A { get; set; }

    [XmlElement("b")]
    public XmlElementNode? B { get; set; }

    [XmlElement("c")]
    public XmlElementNode? C { get; set; }
}

public sealed class Tier1CycleLeaf
{
    [XmlElement("text")]
    public string? Text { get; set; }
}

[XmlRoot("node")]
public sealed class Tier1PureCycleNode
{
    [XmlAttribute("id")]
    public string? Id { get; set; }

    [XmlElement("label")]
    public string? Label { get; set; }

    [XmlElement("next")]
    public Tier1PureCycleNode? Next { get; set; }

    [XmlElement("items")]
    public List<Tier1PureCycleNode>? Items { get; set; }

    [XmlElement("leaf")]
    public Tier1CycleLeaf? Leaf { get; set; }

    [XmlElement("map")]
    public Dictionary<string, string>? Map { get; set; }
}

[XmlRoot("Narrative", Namespace = Tier1ElementNodeAndCycleTests.FhirNs)]
public sealed class Tier1AutoNarrative
{
    [XmlElement("status", Namespace = Tier1ElementNodeAndCycleTests.FhirNs)]
    public Tier1AutoString? Status { get; set; }

    [XmlElement("div", Namespace = Tier1ElementNodeAndCycleTests.XhtmlNs)]
    public XmlElementNode? Div { get; set; }
}

public sealed class Tier1AutoString
{
    [XmlAttribute("value")]
    public string? Value { get; set; }

    [XmlElement("extension", Namespace = Tier1ElementNodeAndCycleTests.FhirNs, IsUnwrapped = true)]
    public List<Tier1AutoExtension>? Extensions { get; set; }
}

public sealed class Tier1AutoExtension
{
    [XmlAttribute("url")]
    [XmlRequired]
    public string? Url { get; set; }

    [XmlElement("valueString", Namespace = Tier1ElementNodeAndCycleTests.FhirNs)]
    public Tier1AutoString? ValueString { get; set; }
}

[XmlSerializable(typeof(Tier1AutoNarrative))]
[XmlSerializable(typeof(Tier1FhirLikeNarrative))]
[XmlSerializable(typeof(Tier1FhirLikePatient))]
[XmlSerializable(typeof(Tier1MultiElementNodes))]
[XmlSerializable(typeof(Tier1PureCycleNode))]
public partial class Tier1ElementNodeAndCycleContext : XmlSerializerContext;
