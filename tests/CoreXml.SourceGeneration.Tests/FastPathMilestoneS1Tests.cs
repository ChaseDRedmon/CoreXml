using System.Runtime.Intrinsics;
using System.Runtime.Loader;
using System.Text;
using CoreXml.Internal;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using CoreXml.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public class S1Simple
{
    public int Value { get; set; }
    public string? Note { get; set; }
}

public class S1SimpleText
{
    [XmlText] public string? Text { get; set; }
}

public class S1AttrModel
{
    [XmlAttribute("A")] public string? A { get; set; }
    public int Value { get; set; }
}

public class S1UnicodeMember
{
    [XmlElement("\u0141")] public int Value { get; set; }
}

public class S1NullBagItem
{
    public int Id { get; set; }
}

public class S1NullBag
{
    public List<string?> Names { get; set; } = new();
    public List<S1NullBagItem?> Items { get; set; } = new();
    [XmlElement("NamespacedNames", Namespace = "urn:sub")] public List<string?> NamespacedNames { get; set; } = new();
    [XmlElement("NamespacedItems", Namespace = "urn:sub")] public List<S1NullBagItem?> NamespacedItems { get; set; } = new();
}

public class S1AttrRoot
{
    [XmlAttribute("Flag")] public string? Flag { get; set; }
    public int Value { get; set; }
}

[XmlRoot("\u037F")]
public class S1FifthEditionModel
{
    [XmlElement("\u037FMember")] public int Value { get; set; }
}

public class S1UnsignedModel
{
    public byte B { get; set; }
    public ushort U16 { get; set; }
    public uint U32 { get; set; }
    public ulong U64 { get; set; }
    [XmlAttribute("AttrU32")] public uint AttrU32 { get; set; }
}

public class S1OrderProbe
{
    [ThreadStatic] public static int ConstructorsCalled;
    [ThreadStatic] public static int SettersCalled;

    public S1OrderProbe() => ConstructorsCalled++;

    [XmlAttribute("Attr")] public int Attr { get; set; }
    [XmlAttribute("DefaultVal")] public int DefaultVal { get; set; } = 77;
    private int _elem;
    public int Elem { get => _elem; set { SettersCalled++; _elem = value; } }
}

public class S1TextOrderProbe
{
    [ThreadStatic] public static int ConstructorsCalled;

    public S1TextOrderProbe() => ConstructorsCalled++;

    [XmlText] public int Value { get; set; }
}

public class S1AstralModel
{
    [XmlElement("\U00010000")] public int Value { get; set; }
}

[XmlRoot("\u0141Root")]
public class S1UnicodeRootAndAttr
{
    [XmlAttribute("\u0141Attr")] public string? Attr { get; set; }
    [XmlElement("\u0141Elem")] public int Elem { get; set; }
}

public class S1ArrayAndMultiBag
{
    public string?[] ArrNames { get; set; } = Array.Empty<string?>();
    public S1NullBagItem?[] ArrItems { get; set; } = Array.Empty<S1NullBagItem?>();
    public List<string?> EmptyList { get; set; } = new();
    [XmlElement("SubNames", Namespace = "urn:sub2")] public string?[] SubNames { get; set; } = Array.Empty<string?>();
}

[XmlRoot("\u037FAttrRoot")]
public class S1FifthAttrModel
{
    [XmlAttribute("\u037FAttr")] public string? Attr { get; set; }
    public int Value { get; set; }
}

[XmlSourceGenerationOptions(XmlEdition = Xml10Edition.Fourth)]
[XmlSerializable(typeof(S1FifthEditionModel))]
[XmlSerializable(typeof(S1Simple))]
public partial class S1FourthCompiledContext : XmlSerializerContext;

public class S1AllScalars
{
    public bool Flag { get; set; }
    public float F { get; set; }
    public double D { get; set; }
    public decimal M { get; set; }
    public DateTime Dt { get; set; }
    public DateTimeOffset Dto { get; set; }
    public TimeSpan Ts { get; set; }
    public Guid G { get; set; }
    [XmlAttribute("AttrF")] public float AttrF { get; set; }
    [XmlAttribute("AttrD")] public double AttrD { get; set; }
    [XmlAttribute("AttrTs")] public TimeSpan AttrTs { get; set; }
    [XmlAttribute("AttrG")] public Guid AttrG { get; set; }
}

public class S1EmptyChild
{
}

public class S1OuterBufferModel
{
    public S1EmptyChild Empty { get; set; } = new();
    public string? Big { get; set; }
    public List<string?> Items { get; set; } = new();
}

[XmlSerializable(typeof(S1Simple))]
[XmlSerializable(typeof(S1SimpleText))]
[XmlSerializable(typeof(S1AttrModel))]
[XmlSerializable(typeof(S1UnicodeMember))]
[XmlSerializable(typeof(S1NullBag))]
[XmlSerializable(typeof(S1AttrRoot))]
[XmlSerializable(typeof(S1FifthEditionModel))]
[XmlSerializable(typeof(S1UnsignedModel))]
[XmlSerializable(typeof(S1OrderProbe))]
[XmlSerializable(typeof(S1TextOrderProbe))]
[XmlSerializable(typeof(S1AstralModel))]
[XmlSerializable(typeof(S1UnicodeRootAndAttr))]
[XmlSerializable(typeof(S1ArrayAndMultiBag))]
[XmlSerializable(typeof(S1FifthAttrModel))]
[XmlSerializable(typeof(S1AllScalars))]
[XmlSerializable(typeof(S1EmptyChild))]
[XmlSerializable(typeof(S1OuterBufferModel))]
public partial class S1FastContext : XmlSerializerContext;

public sealed class FastPathMilestoneS1Tests
{
    private static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s);
    private static readonly S1FastContext Ctx = new(new XmlSerializerOptions());
    [TestCase("S1Simple><Value>1</Value></S1Simple>")]
    [TestCase("<?xml version=\"2.0\"?><S1Simple><Value>1</Value></S1Simple>")]
    [TestCase("<?xml?><S1Simple><Value>1</Value></S1Simple>")]
    [TestCase("<?xml encoding=\"utf-16\"?><S1Simple><Value>1</Value></S1Simple>")]
    public void InvalidOpenersAndDeclarations_DeclineAndRejectViaReflection(string xml)
    {
        Ctx.TryDeserialize(typeof(S1Simple), Utf8(xml), out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<S1Simple>(Utf8(xml), Ctx));
    }

    [Test]
    public void ValidXmlDeclaration_AcceptsOnFastPath_AndSucceeds()
    {
        byte[] xml = Utf8("<?xml version=\"1.0\" encoding=\"utf-8\"?><S1Simple><Value>7</Value></S1Simple>");
        Ctx.TryDeserialize(typeof(S1Simple), xml, out object? fast).ShouldBeTrue();
        ((S1Simple)fast!).Value.ShouldBe(7);
        var result = S.Deserialize<S1Simple>(xml, Ctx);
        result.ShouldNotBeNull();
        result!.Value.ShouldBe(7);
    }
    [TestCase("<S1SimpleText>a]]>b</S1SimpleText>")]
    [TestCase("<S1SimpleText><![CDATA[ok]]>tail]]>end</S1SimpleText>")]
    [TestCase("<S1SimpleText>\uFFFE</S1SimpleText>")]
    [TestCase("<S1SimpleText>\uFFFF</S1SimpleText>")]
    [TestCase("<S1SimpleText><![CDATA[\uFFFE]]></S1SimpleText>")]
    [TestCase("<S1SimpleText><![CDATA[\uFFFF]]></S1SimpleText>")]
    public void TextAndCdataWellFormednessViolations_DeclineAndReject(string xml)
    {
        Ctx.TryDeserialize(typeof(S1SimpleText), Utf8(xml), out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<S1SimpleText>(Utf8(xml), Ctx));
    }
    [TestCase("<S1AttrModel A=\"\uFFFE\"><Value>1</Value></S1AttrModel>")]
    [TestCase("<S1AttrModel A=\"\uFFFF\"><Value>1</Value></S1AttrModel>")]
    [TestCase("<S1AttrModel Unknown=\"a&amp;b\" Bad=\"c&d\"><Value>1</Value></S1AttrModel>")]
    [TestCase("<S1AttrModel Extra=\"&bogus;\"><Value>1</Value></S1AttrModel>")]
    [TestCase("<S1AttrModel Extra=\"&#0;\"><Value>1</Value></S1AttrModel>")]
    [TestCase("<S1AttrModel Extra=\"x\u0001\"><Value>1</Value></S1AttrModel>")]
    [TestCase("<S1AttrModel Extra=\"\uFFFE\"><Value>1</Value></S1AttrModel>")]
    [TestCase("<S1AttrModel xmlns=\"http://www.w3.org/2000/xmlns/\"><Value>1</Value></S1AttrModel>")]
    [TestCase("<S1AttrModel xmlns:p=\"http://www.w3.org/2000/xmlns/\"><Value>1</Value></S1AttrModel>")]
    [TestCase("<S1AttrModel xmlns=\"urn:&#x61;\"><Value>1</Value></S1AttrModel>")]
    [TestCase("<S1AttrModel 1=\"x\"><Value>1</Value></S1AttrModel>")]
    [TestCase("<S1AttrModel xmlns:1=\"urn:a\"><Value>1</Value></S1AttrModel>")]
    [TestCase("<S1AttrModel a:b:c=\"x\"><Value>1</Value></S1AttrModel>")]
    [TestCase("<S1AttrModel xmlns:a:b=\"urn:a\"><Value>1</Value></S1AttrModel>")]
    public void AttributeWellFormednessAndNamespaceViolations_DeclineAndReject(string xml)
    {
        Ctx.TryDeserialize(typeof(S1AttrModel), Utf8(xml), out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<S1AttrModel>(Utf8(xml), Ctx));
    }

    [Test]
    public void UnmappedAttributeInvalidUtf8_DeclinesAndRejects()
    {
        byte[] raw = Utf8("<S1AttrModel Extra=\"X\"><Value>1</Value></S1AttrModel>");
        int idx = Array.IndexOf(raw, (byte)'X');
        raw[idx] = 0xFF;
        Ctx.TryDeserialize(typeof(S1AttrModel), raw, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<S1AttrModel>(raw, Ctx));
    }

    // #411
    [Test]
    public void IsName_DoesNotTruncateUtf16ToByte()
    {
        FastXmlReader.IsName("A"u8, "\u0141").ShouldBeFalse();
        FastXmlReader.IsName("\u0141"u8, "\u0141").ShouldBeTrue();
        Ctx.TryDeserialize(typeof(S1UnicodeMember), Utf8("<S1UnicodeMember><A>42</A></S1UnicodeMember>"), out object? skipped).ShouldBeTrue();
        skipped.ShouldBeOfType<S1UnicodeMember>().Value.ShouldBe(0);
        Ctx.TryDeserialize(typeof(S1UnicodeMember), Utf8("<S1UnicodeMember><\u0141>42</\u0141></S1UnicodeMember>"), out object? ok).ShouldBeTrue();
        ok.ShouldBeOfType<S1UnicodeMember>().Value.ShouldBe(42);
    }

    // #412
    [Test]
    public void SkipElement_HandlesSelfClosingCommentsCdataPiQuotesNamespacesAndErrors()
    {
        // Self-closing child + comment + CDATA + PI + quoted '>' + namespaces before sibling <Next>
        var xml = Utf8("<Root><Skip xmlns=\"urn:skip\" xmlns:p=\"urn:p\" a=\"x>y\"><!-- <fake> --><![CDATA[</Skip><fake>]]><?pi <tag> ?><Self c=\">\"/><p:Inner b=\">\"/></Skip><Next>ok</Next></Root>");
        var r = new FastXmlReader(xml);
        var root = r.SkipRootOpenTag();
        FastXmlReader.IsName(root, "Root").ShouldBeTrue();
        r.NextTag(out var first).ShouldBeTrue();
        FastXmlReader.IsName(first, "Skip").ShouldBeTrue();
        r.SkipElement();
        r.StructuralError.ShouldBeFalse();
        r.NamespaceUri.ShouldBeNull();

        r.NextTag(out var next).ShouldBeTrue();
        FastXmlReader.IsName(next, "Next").ShouldBeTrue();
        r.ReadText().ShouldBe("ok");
        r.NextTag(out var closeRoot).ShouldBeFalse();
        FastXmlReader.IsName(closeRoot, "Root").ShouldBeTrue();
        r.StructuralError.ShouldBeFalse();
        r.AtDocumentEnd().ShouldBeTrue();

        // Self-closing skipped element directly
        var selfXml = Utf8("<Root><Skip x=\">\"/><Next>ok</Next></Root>");
        var rs = new FastXmlReader(selfXml);
        _ = rs.SkipRootOpenTag();
        rs.NextTag(out _).ShouldBeTrue();
        rs.IsSelfClosing.ShouldBeTrue();
        rs.SkipElement();
        rs.StructuralError.ShouldBeFalse();
        rs.NextTag(out var n2).ShouldBeTrue();
        FastXmlReader.IsName(n2, "Next").ShouldBeTrue();

        // Mismatched close tag sets StructuralError
        var badClose = new FastXmlReader(Utf8("<Root><Skip></Wrong></Root>"));
        _ = badClose.SkipRootOpenTag();
        badClose.NextTag(out _).ShouldBeTrue();
        badClose.SkipElement();
        badClose.StructuralError.ShouldBeTrue();

        // Premature EOF sets StructuralError
        var eofReader = new FastXmlReader(Utf8("<Root><Skip><Inner>"));
        _ = eofReader.SkipRootOpenTag();
        eofReader.NextTag(out _).ShouldBeTrue();
        eofReader.SkipElement();
        eofReader.StructuralError.ShouldBeTrue();
    }
    [TestCase(false)]
    [TestCase(true)]
    public void NullCollectionItems_MatchReflectionByteForByte(bool writeIndented)
    {
        var model = new S1NullBag
        {
            Names = new List<string?> { null, "a", null },
            Items = new List<S1NullBagItem?> { null, new S1NullBagItem { Id = 5 }, null },
            NamespacedNames = new List<string?> { null, "b" },
            NamespacedItems = new List<S1NullBagItem?> { null, new S1NullBagItem { Id = 9 } },
        };
        var opts = new XmlSerializerOptions { WriteIndented = writeIndented };
        var ctx = new S1FastContext(opts);
        byte[] reflection = S.SerializeToUtf8Bytes(model, opts);
        byte[] fast = S.SerializeToUtf8Bytes(model, ctx);
        Encoding.UTF8.GetString(fast).ShouldBe(Encoding.UTF8.GetString(reflection));
        fast.ShouldBe(reflection);
    }

    // #414
    [Test]
    public void NilRootAndInvalidXsiNil_DeclineCleanly()
    {
        byte[] nilRoot = Utf8("<S1AttrRoot xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"></S1AttrRoot>");
        Ctx.TryDeserialize(typeof(S1AttrRoot), nilRoot, out _).ShouldBeFalse();
        S.Deserialize<S1AttrRoot>(nilRoot, Ctx).ShouldBeNull();

        byte[] invalidNilRoot = Utf8("<S1AttrRoot xsi:nil=\"bogus\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><Value>1</Value></S1AttrRoot>");
        Ctx.TryDeserialize(typeof(S1AttrRoot), invalidNilRoot, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize<S1AttrRoot>(invalidNilRoot, Ctx));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize<S1AttrRoot>(invalidNilRoot, new XmlSerializerOptions()));
    }

    [Test]
    public void FourthEdition_DeclinesFifthEditionNames_OnBothSerializeAndDeserialize()
    {
        var fifthCtx = new S1FastContext(new XmlSerializerOptions { XmlEdition = Xml10Edition.Fifth });
        var fourthCtx = new S1FastContext(new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth });
        var model = new S1FifthEditionModel { Value = 11 };

        fifthCtx.TrySerialize(typeof(S1FifthEditionModel), model, out byte[]? wire).ShouldBeTrue();
        fifthCtx.TryDeserialize(typeof(S1FifthEditionModel), wire!, out object? ok).ShouldBeTrue();
        ok.ShouldBeOfType<S1FifthEditionModel>().Value.ShouldBe(11);

        fourthCtx.TrySerialize(typeof(S1FifthEditionModel), model, out _).ShouldBeFalse();
        fourthCtx.TryDeserialize(typeof(S1FifthEditionModel), wire!, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.SerializeToUtf8Bytes(model, fourthCtx));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<S1FifthEditionModel>(wire!, fourthCtx));
    }

    // #415
    [Test]
    public void GeneratedSource_HasZeroXmlConvertAndXmlExceptionReferences()
    {
        var refs = CoreXml.TestSupport.RoslynTestReferences.Full;

        const string src = """
            #nullable enable
            using System;
            using CoreXml.Serialization;
            namespace GenAudit {
                public class M {
                    [XmlAttribute("A")] public int A { get; set; }
                    public byte B { get; set; }
                    public uint U { get; set; }
                    public ulong L { get; set; }
                    public decimal D { get; set; }
                    public DateTime Dt { get; set; }
                    public DateTimeOffset Dto { get; set; }
                    public TimeSpan Ts { get; set; }
                    public Guid G { get; set; }
                }
                [XmlSerializable(typeof(M))]
                public partial class C : XmlSerializerContext;
            }
            """;
        var comp = CSharpCompilation.Create("GenAudit", [CSharpSyntaxTree.ParseText(src)], refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]).RunGenerators(comp);
        string generated = driver.GetRunResult().Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString();
        generated.ShouldNotContain("System.Xml.XmlConvert",Shouldly.Case.Sensitive);
        generated.ShouldNotContain("System.Xml.XmlException",Shouldly.Case.Sensitive);
        generated.ShouldContain("FastScalar.Parse",Shouldly.Case.Sensitive);
    }
    [TestCase("<S1UnsignedModel><B>+1</B></S1UnsignedModel>")]
    [TestCase("<S1UnsignedModel><U16>+1</U16></S1UnsignedModel>")]
    [TestCase("<S1UnsignedModel><U32>+1</U32></S1UnsignedModel>")]
    [TestCase("<S1UnsignedModel><U64>+1</U64></S1UnsignedModel>")]
    [TestCase("<S1UnsignedModel AttrU32=\"+1\"><B>0</B></S1UnsignedModel>")]
    public void UnsignedInts_RejectLeadingPlus_MatchingScalarParse(string xml)
    {
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize<S1UnsignedModel>(Utf8(xml), Ctx));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize<S1UnsignedModel>(Utf8(xml), new XmlSerializerOptions()));
    }

    [Test]
    public void MalformedCloseTagWithInvalidScalarText_DeclinesToReflectionXmlProcessingException()
    {
        byte[] xml = Utf8("<S1Simple><Value>notanint</Wrong></S1Simple>");
        Ctx.TryDeserialize(typeof(S1Simple), xml, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<S1Simple>(xml, Ctx));
    }

    [Test]
    public void InvalidAttributeAndTextScalars_FailBeforeConstructingModel_AndAbsentAttributePreservesDefault()
    {
        S1OrderProbe.ConstructorsCalled = 0;
        S1OrderProbe.SettersCalled = 0;
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize<S1OrderProbe>(Utf8("<S1OrderProbe Attr=\"bad\"><Elem>5</Elem></S1OrderProbe>"), Ctx));
        S1OrderProbe.ConstructorsCalled.ShouldBe(0);
        S1OrderProbe.SettersCalled.ShouldBe(0);

        S1TextOrderProbe.ConstructorsCalled = 0;
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize<S1TextOrderProbe>(Utf8("<S1TextOrderProbe>bad</S1TextOrderProbe>"), Ctx));
        S1TextOrderProbe.ConstructorsCalled.ShouldBe(0);

        var ok = S.Deserialize<S1OrderProbe>(Utf8("<S1OrderProbe Attr=\"9\"><Elem>3</Elem></S1OrderProbe>"), Ctx);
        ok.ShouldNotBeNull();
        ok!.Attr.ShouldBe(9);
        ok.DefaultVal.ShouldBe(77);
        ok.Elem.ShouldBe(3);
    }

    // #416
    private sealed class RecordingContext : XmlSerializerContext
    {
        public int TrySerializeCalls;
        public RecordingContext() : base(null) { }
        public override XmlTypeInfo? GetTypeInfo(Type type) => S1FastContext.Default.GetTypeInfo(type);
        public override bool TrySerialize(Type type, object? value, out byte[]? bytes)
        {
            TrySerializeCalls++;
            return S1FastContext.Default.TrySerialize(type, value, out bytes);
        }
    }

    [Test]
    public void SerializeToUtf8Bytes_ObjectTypeContextOverload_InvokesTrySerializeFastPath()
    {
        var rec = new RecordingContext();
        byte[] bytes = S.SerializeToUtf8Bytes((object)new S1Simple { Value = 9, Note = "hi" }, typeof(S1Simple), rec);
        rec.TrySerializeCalls.ShouldBe(1);
        bytes.ShouldBe(S.SerializeToUtf8Bytes(new S1Simple { Value = 9, Note = "hi" }, Ctx));
    }

    [Test]
    public void FastUtf8Buffer_GrowthPastStackallocAndExceptionSafety_WorksCleanly()
    {
        string big = new string('x', 2000) + "&<>\"'" + new string('y', 500);
        var model = new S1Simple { Value = 123, Note = big };
        byte[] wire = S.SerializeToUtf8Bytes(model, Ctx);
        (wire.Length > 2500).ShouldBeTrue();
        var back = S.Deserialize<S1Simple>(wire, Ctx);
        back!.Note.ShouldBe(big);

        var bad = new S1Simple { Value = 1, Note = new string('z', 1500) + "\u0001" };
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => S.SerializeToUtf8Bytes(bad, Ctx));
    }

    [Test]
    public void IncrementalGenerator_CachesContextOutputAcrossUnrelatedEdits()
    {
        var refs = CoreXml.TestSupport.RoslynTestReferences.Full;

        const string modelCs = """
            #nullable enable
            using CoreXml.Serialization;
            namespace IncTest {
                public class Item { public int Id { get; set; } public string? Name { get; set; } }
                [XmlSerializable(typeof(Item))]
                public partial class Ctx : XmlSerializerContext;
            }
            """;
        var unrelatedV1 = CSharpSyntaxTree.ParseText("public static class Helper { public static int X() => 1; }", path: "Helper.cs");
        var unrelatedV2 = CSharpSyntaxTree.ParseText("public static class Helper { public static int X() => 42; }", path: "Helper.cs");
        var modelTree = CSharpSyntaxTree.ParseText(modelCs, path: "Model.cs");

        var comp1 = CSharpCompilation.Create("IncProbe", [modelTree, unrelatedV1], refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var gen = new XmlSerializerGenerator().AsSourceGenerator();
        var driverOpts = new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true);
        GeneratorDriver driver = CSharpGeneratorDriver.Create([gen], driverOptions: driverOpts);
        driver = driver.RunGenerators(comp1);

        var comp2 = comp1.ReplaceSyntaxTree(unrelatedV1, unrelatedV2);
        driver = driver.RunGenerators(comp2);
        var runResult = driver.GetRunResult().Results.ShouldHaveSingleItem();
        var outputSteps = runResult.TrackedOutputSteps.SelectMany(kv => kv.Value).SelectMany(s => s.Outputs).ToList();
        outputSteps.ShouldNotBeEmpty();
        outputSteps.ShouldAllMatch(step => (step.Reason is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged).ShouldBeTrue(            $"Expected Cached or Unchanged, got {step.Reason}"));
    }
    [TestCase("   XRoot><Value>1</Value></Root>")]
    [TestCase("<?xml version=\"1.0\" standalone=\"maybe\"?><S1Simple><Value>1</Value></S1Simple>")]
    [TestCase("<?xml version=\"1.0\" encoding=\"utf-16\"?><S1Simple><Value>1</Value></S1Simple>")]
    [TestCase("<?xml version=\"1.0\"?><S1Simple><Value>1</Value></S1Simple>X")]
    public void Gate2_InvalidPrologAndPi_DeclineAndRejectViaReflection(string xml)
    {
        Ctx.TryDeserialize(typeof(S1Simple), Utf8(xml), out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<S1Simple>(Utf8(xml), Ctx));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<S1Simple>(Utf8(xml), new XmlSerializerOptions()));
    }
    [Test]
    public void Gate2_ValidPrologWhitespace_AcceptsOnFastPath()
    {
        byte[] xml = Utf8("   <S1Simple><Value>12</Value></S1Simple>");
        Ctx.TryDeserialize(typeof(S1Simple), xml, out object? fast).ShouldBeTrue();
        ((S1Simple)fast!).Value.ShouldBe(12);
        var r = S.Deserialize<S1Simple>(xml, Ctx);
        r.ShouldNotBeNull();
        r!.Value.ShouldBe(12);
    }

    [TestCase("<!-- prolog --><S1Simple><Value>13</Value></S1Simple>",13)]
    [TestCase("<?pi?><S1Simple><Value>14</Value></S1Simple>",14)]
    [TestCase("<?pi a=\"b\"?><S1Simple><Value>15</Value></S1Simple>",15)]
    public void Gate2_ValidPrologCommentAndPi_DeclineAndSucceedViaReflection(string xml, int expected)
    {
        Ctx.TryDeserialize(typeof(S1Simple), Utf8(xml), out _).ShouldBeFalse();
        var r = S.Deserialize<S1Simple>(Utf8(xml), Ctx);
        r.ShouldNotBeNull();
        r!.Value.ShouldBe(expected);
    }
    [TestCase("<S1SimpleText>a]]>b<![CDATA[ok]]></S1SimpleText>")]
    [TestCase("<S1Simple><Note>a]]>b</Note></S1Simple>")]
    [TestCase("<S1SimpleText>\u0001</S1SimpleText>")]
    [TestCase("<S1SimpleText><![CDATA[\u0001]]></S1SimpleText>")]
    [TestCase("<S1SimpleText>\u000B</S1SimpleText>")]
    [TestCase("<S1SimpleText>\u000C</S1SimpleText>")]
    [TestCase("<S1AttrModel A=\"\u0001\"><Value>1</Value></S1AttrModel>")]
    [TestCase("<S1AttrModel Unknown=\"http://www.w3.org/2000/xmlns/\"><Value>1</Value></S1AttrModel>")]
    public void Gate2_TextAndAttrWellFormednessProbe(string xml)
    {
        if (xml.Contains("Unknown=\"http://www.w3.org/2000/xmlns/\""))
        {
            var fast = S.Deserialize<S1AttrModel>(Utf8(xml), Ctx);
            var refl = S.Deserialize<S1AttrModel>(Utf8(xml), new XmlSerializerOptions());
            fast!.Value.ShouldBe(refl!.Value);
        }
        else if (xml.Contains("S1SimpleText"))
        {
            Ctx.TryDeserialize(typeof(S1SimpleText), Utf8(xml), out _).ShouldBeFalse();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<S1SimpleText>(Utf8(xml), Ctx));
        }
        else if (xml.Contains("S1Simple"))
        {
            Ctx.TryDeserialize(typeof(S1Simple), Utf8(xml), out _).ShouldBeFalse();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<S1Simple>(Utf8(xml), Ctx));
        }
        else
        {
            Ctx.TryDeserialize(typeof(S1AttrModel), Utf8(xml), out _).ShouldBeFalse();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<S1AttrModel>(Utf8(xml), Ctx));
        }
    }
    [TestCase("<S1AttrModel xmlns=\"http://www.w3.org/2000/&#x78;mlns/\"><Value>1</Value></S1AttrModel>")]
    [TestCase("<S1AttrModel xmlns:p=\"http://www.w3.org/2000/&#x78;mlns/\"><Value>1</Value></S1AttrModel>")]
    [TestCase("<S1AttrModel xmlns:p=\"http://www.w3.org/XML/1998/&#x6e;amespace\"><Value>1</Value></S1AttrModel>")]
    [TestCase("<S1AttrModel Unknown=\"a&amp;b\"><Value>1</Value></S1AttrModel>")]
    [TestCase("<S1AttrModel Unknown=\"a&b\"><Value>1</Value></S1AttrModel>")]
    [TestCase("<S1AttrModel Unknown=\"&#X41;\"><Value>1</Value></S1AttrModel>")]
    [TestCase("<S1AttrModel Unknown=\"&#xD800;\"><Value>1</Value></S1AttrModel>")]
    [TestCase("<S1AttrModel Unknown=\"&#x110000;\"><Value>1</Value></S1AttrModel>")]
    [TestCase("<S1AttrModel :a=\"x\"><Value>1</Value></S1AttrModel>")]
    [TestCase("<S1AttrModel a:=\"x\"><Value>1</Value></S1AttrModel>")]
    [TestCase("<S1AttrModel xmlns:=\"urn:a\"><Value>1</Value></S1AttrModel>")]
    public void Gate2_EscapedReservedNsAndBadUnknownAttrs_MatchReflection(string xml)
    {
        if (xml.Contains("Unknown=\"a&amp;b\""))
        {
            var fast = S.Deserialize<S1AttrModel>(Utf8(xml), Ctx);
            fast!.Value.ShouldBe(1);
            return;
        }
        Ctx.TryDeserialize(typeof(S1AttrModel), Utf8(xml), out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<S1AttrModel>(Utf8(xml), Ctx));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<S1AttrModel>(Utf8(xml), new XmlSerializerOptions()));
    }

    [Test]
    public void Gate2_LiteralNulAndUtf8NonCharsInAllPositions_RejectWithXmlProcessingException()
    {
        byte[][] badPayloads =
        {
            Utf8("<S1SimpleText>a\0b</S1SimpleText>"),
            Utf8("<S1SimpleText><![CDATA[a\0b]]></S1SimpleText>"),
            Utf8("<S1AttrModel A=\"a\0b\"><Value>1</Value></S1AttrModel>"),
            Utf8("<S1AttrModel Unknown=\"a\0b\"><Value>1</Value></S1AttrModel>"),
            "<S1AttrModel Unknown=\"X\"><Value>1</Value></S1AttrModel>"u8.ToArray(),
        };
        int xIdx = Array.IndexOf(badPayloads[4], (byte)'X');
        var fffeAttr = new List<byte>(badPayloads[4]);
        fffeAttr.RemoveAt(xIdx);
        fffeAttr.InsertRange(xIdx, new byte[] { 0xEF, 0xBF, 0xBE });
        badPayloads[4] = fffeAttr.ToArray();

        for (int i = 0; i < badPayloads.Length; i++)
        {
            Type target = i < 2 ? typeof(S1SimpleText) : typeof(S1AttrModel);
            Ctx.TryDeserialize(target, badPayloads[i], out _).ShouldBeFalse();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(badPayloads[i], target, Ctx));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(badPayloads[i], target, new XmlSerializerOptions()));
        }
    }

    [Test]
    public void Gate2_ValidNonAsciiAndAstralNames_FastPathAndIsName()
    {
        FastXmlReader.IsName("\U00010000"u8, "\U00010000").ShouldBeTrue();
        FastXmlReader.IsName("\U00010001"u8, "\U00010000").ShouldBeFalse();
        FastXmlReader.IsName("A"u8, "\U00010000").ShouldBeFalse();
        FastXmlReader.IsName("\U00010000"u8, "A").ShouldBeFalse();

        var uModel = new S1UnicodeRootAndAttr { Attr = "val", Elem = 55 };
        byte[] uWire = S.SerializeToUtf8Bytes(uModel, Ctx);
        uWire.ShouldBe(S.SerializeToUtf8Bytes(uModel, new XmlSerializerOptions()));
        Ctx.TryDeserialize(typeof(S1UnicodeRootAndAttr), uWire, out object? uBack).ShouldBeTrue();
        uBack.ShouldBeOfType<S1UnicodeRootAndAttr>().Attr.ShouldBe("val");
        ((S1UnicodeRootAndAttr)uBack!).Elem.ShouldBe(55);

        var astral = new S1AstralModel { Value = 88 };
        byte[] aWire = S.SerializeToUtf8Bytes(astral, Ctx);
        aWire.ShouldBe(S.SerializeToUtf8Bytes(astral, new XmlSerializerOptions()));
        Ctx.TryDeserialize(typeof(S1AstralModel), aWire, out object? aBack).ShouldBeTrue();
        aBack.ShouldBeOfType<S1AstralModel>().Value.ShouldBe(88);

        byte[] fifthUnknown = Utf8("<S1AttrModel \u037F=\"ok\"><Value>7</Value></S1AttrModel>");
        var fifthRes = S.Deserialize<S1AttrModel>(fifthUnknown, Ctx);
        fifthRes!.Value.ShouldBe(7);
    }

    [Test]
    public void Gate2_CSharp10Fallback_EmitsCompilableNonU8FastPath()
    {
        var refs = CoreXml.TestSupport.RoslynTestReferences.Full;

        const string src = """
            #nullable enable
            using CoreXml.Serialization;
            namespace Cs10Test {
                [XmlRoot("\u0141Root")]
                public class Item {
                    [XmlAttribute("\u0141A")] public string? A { get; set; }
                    [XmlElement("\u0141E")] public int E { get; set; }
                }
                [XmlSerializable(typeof(Item))]
                public partial class Ctx10 : XmlSerializerContext { }
            }
            """;
        var parseOpts = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.CSharp10);
        var comp = CSharpCompilation.Create("Cs10Probe", [CSharpSyntaxTree.ParseText(src, parseOpts)], refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()], parseOptions: parseOpts);
        driver.RunGeneratorsAndUpdateCompilation(comp, out var outComp, out var genDiags);
        genDiags.ShouldBeEmpty();
        var compileDiags = outComp.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        compileDiags.ShouldBeEmpty();

        string generated = outComp.SyntaxTrees.Skip(1).ShouldHaveSingleItem().ToString();
        generated.ShouldNotContain("\"u8",Shouldly.Case.Sensitive);
        generated.ShouldContain("FastXmlReader.IsName",Shouldly.Case.Sensitive);

        using var ms = new MemoryStream();
        var emit = outComp.Emit(ms);
        emit.Success.ShouldBeTrue(string.Join("\n", emit.Diagnostics));
        ms.Position = 0;
        var alc = new AssemblyLoadContext("cs10-alc", isCollectible: true);
        try
        {
            var asm = alc.LoadFromStream(ms);
            var ctxType = asm.GetType("Cs10Test.Ctx10")!;
            var itemType = asm.GetType("Cs10Test.Item")!;
            var ctx = (XmlSerializerContext)Activator.CreateInstance(ctxType)!;
            var item = Activator.CreateInstance(itemType)!;
            itemType.GetProperty("A")!.SetValue(item, "hello");
            itemType.GetProperty("E")!.SetValue(item, 42);
            ctx.TrySerialize(itemType, item, out byte[]? bytes).ShouldBeTrue();
            ctx.TryDeserialize(itemType, bytes!, out object? back).ShouldBeTrue();
            itemType.GetProperty("A")!.GetValue(back).ShouldBe("hello");
            itemType.GetProperty("E")!.GetValue(back).ShouldBe(42);
        }
        finally
        {
            alc.Unload();
        }
    }

    [Test]
    public void Gate2_SkipElement_DeepNestingAndMalformedCommentsPiCdata()
    {
        var sb = new StringBuilder("<Root><Skip>");
        for (int d = 0; d < 22; d++) sb.Append("<N").Append(d).Append(" a=\">\">");
        sb.Append("<!-- <fake></Skip> --><![CDATA[</Root><fake>]]><?pi a>b ?>");
        for (int d = 21; d >= 0; d--) sb.Append("</N").Append(d).Append('>');
        sb.Append("</Skip><After>done</After></Root>");

        var r = new FastXmlReader(Utf8(sb.ToString()));
        _ = r.SkipRootOpenTag();
        r.NextTag(out var t1).ShouldBeTrue();
        FastXmlReader.IsName(t1, "Skip").ShouldBeTrue();
        r.SkipElement();
        r.StructuralError.ShouldBeFalse();
        r.NextTag(out var t2).ShouldBeTrue();
        FastXmlReader.IsName(t2, "After").ShouldBeTrue();
        r.ReadText().ShouldBe("done");
        r.NextTag(out var closeRoot).ShouldBeFalse();
        FastXmlReader.IsName(closeRoot, "Root").ShouldBeTrue();
        r.AtDocumentEnd().ShouldBeTrue();

        var badComment = new FastXmlReader(Utf8("<Root><Skip><!-- a -- b --></Skip></Root>"));
        _ = badComment.SkipRootOpenTag();
        badComment.NextTag(out _).ShouldBeTrue();
        badComment.SkipElement();
        badComment.StructuralError.ShouldBeTrue();

        var badPi = new FastXmlReader(Utf8("<Root><Skip><?pi a>b</Skip></Root>"));
        _ = badPi.SkipRootOpenTag();
        badPi.NextTag(out _).ShouldBeTrue();
        badPi.SkipElement();
        badPi.StructuralError.ShouldBeTrue();
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Gate2_ArrayAndMultiCollectionNullItems_MatchReflectionByteForByteAndRoundTrip(bool writeIndented)
    {
        var model = new S1ArrayAndMultiBag
        {
            ArrNames = new string?[] { null, "", "alpha", null },
            ArrItems = new S1NullBagItem?[] { null, new S1NullBagItem { Id = 1 }, null },
            EmptyList = new List<string?>(),
            SubNames = new string?[] { null, "sub", "" },
        };
        var opts = new XmlSerializerOptions { WriteIndented = writeIndented };
        var ctx = new S1FastContext(opts);
        byte[] refl = S.SerializeToUtf8Bytes(model, opts);
        byte[] fast = S.SerializeToUtf8Bytes(model, ctx);
        Encoding.UTF8.GetString(fast).ShouldBe(Encoding.UTF8.GetString(refl));
        fast.ShouldBe(refl);

        var back = S.Deserialize<S1ArrayAndMultiBag>(fast, ctx);
        back.ShouldNotBeNull();
        back!.ArrNames.ShouldBe(model.ArrNames);
        back.ArrItems.Length.ShouldBe(3);
        back.ArrItems[0].ShouldBeNull();
        back.ArrItems[1]!.Id.ShouldBe(1);
        back.ArrItems[2].ShouldBeNull();
        back.EmptyList.ShouldBeEmpty();
        back.SubNames.ShouldBe(model.SubNames);
    }

    [Test]
    public void Gate2_AttributedNilRootSelfClosingAndFalseNil_AndFourthEditionCompileTime()
    {
        byte[] selfClosingNil = Utf8("<S1AttrRoot xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />");
        Ctx.TryDeserialize(typeof(S1AttrRoot), selfClosingNil, out _).ShouldBeFalse();
        S.Deserialize<S1AttrRoot>(selfClosingNil, Ctx).ShouldBeNull();

        byte[] falseNil = Utf8("<S1AttrRoot xsi:nil=\"false\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" Flag=\"ok\"><Value>42</Value></S1AttrRoot>");
        Ctx.TryDeserialize(typeof(S1AttrRoot), falseNil, out object? obj).ShouldBeTrue();
        var typed = obj.ShouldBeOfType<S1AttrRoot>();
        typed.Flag.ShouldBe("ok");
        typed.Value.ShouldBe(42);

        var fifthModel = new S1FifthEditionModel { Value = 5 };
        S1FourthCompiledContext.Default.TrySerialize(typeof(S1FifthEditionModel), fifthModel, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.SerializeToUtf8Bytes(fifthModel, S1FourthCompiledContext.Default));
        byte[] wire = Utf8("<\u037F><\u037FMember>5</\u037FMember></\u037F>");
        S1FourthCompiledContext.Default.TryDeserialize(typeof(S1FifthEditionModel), wire, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<S1FifthEditionModel>(wire, S1FourthCompiledContext.Default));

        var fourthSimpleCtx = new S1FastContext(new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth });
        byte[] unknownFifthElem = Utf8("<S1Simple><\u037F>1</\u037F></S1Simple>");
        fourthSimpleCtx.TryDeserialize(typeof(S1Simple), unknownFifthElem, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<S1Simple>(unknownFifthElem, fourthSimpleCtx));
        byte[] unknownFifthAttr = Utf8("<S1AttrModel \u037F=\"1\"><Value>1</Value></S1AttrModel>");
        fourthSimpleCtx.TryDeserialize(typeof(S1AttrModel), unknownFifthAttr, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<S1AttrModel>(unknownFifthAttr, fourthSimpleCtx));
    }

    [Test]
    public void Gate2_ScalarDifferentialParity_FloatsTemporalGuidAndBadEntities()
    {
        var g = Guid.NewGuid();
        var dt = new DateTime(2026, 12, 9, 6, 14, 9, DateTimeKind.Utc);
        var dto = new DateTimeOffset(2026, 12, 9, 6, 14, 9, TimeSpan.FromHours(-5));
        var ts = new TimeSpan(1, 2, 3, 4, 500);
        string xml = $"""
            <S1AllScalars AttrF="INF" AttrD="-INF" AttrTs="P1DT2H3M4.5S" AttrG="{g:D}">
              <Flag>1</Flag>
              <F>NaN</F>
              <D>-0</D>
              <M>123.45</M>
              <Dt>2026-12-09T06:14:09Z</Dt>
              <Dto>2026-12-09T06:14:09-05:00</Dto>
              <Ts>PT30M</Ts>
              <G>{g:N}</G>
            </S1AllScalars>
            """;
        var refl = S.Deserialize<S1AllScalars>(Utf8(xml), new XmlSerializerOptions())!;
        Ctx.TryDeserialize(typeof(S1AllScalars), Utf8(xml), out object? fastObj).ShouldBeTrue();
        var fast = fastObj.ShouldBeOfType<S1AllScalars>();
        fast.Flag.ShouldBe(refl.Flag);
        float.IsNaN(fast.F).ShouldBeTrue();
        (double.IsNegative(fast.D) && fast.D == 0).ShouldBeTrue();
        fast.M.ShouldBe(refl.M);
        fast.Dt.ShouldBe(dt);
        fast.Dto.ShouldBe(dto);
        fast.Ts.ShouldBe(TimeSpan.FromMinutes(30));
        fast.G.ShouldBe(g);
        fast.AttrF.ShouldBe(float.PositiveInfinity);
        fast.AttrD.ShouldBe(double.NegativeInfinity);
        fast.AttrTs.ShouldBe(ts);
        fast.AttrG.ShouldBe(g);

        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<S1AttrModel>(Utf8("<S1AttrModel A=\"&bogus;\"><Value>1</Value></S1AttrModel>"), Ctx));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<S1Simple>(Utf8("<S1Simple><Note>&#0;</Note></S1Simple>"), Ctx));
    }

    [Test]
    public void Gate2_FastUtf8Buffer_Over4KbRollbackAndPoolReuse()
    {
        var model = new S1OuterBufferModel
        {
            Empty = new S1EmptyChild(),
            Big = new string('A', 5000) + "&<>\"'" + new string('B', 5000),
            Items = new List<string?> { null, "", new string('C', 1500) },
        };
        var opts = new XmlSerializerOptions { WriteIndented = true };
        var ctx = new S1FastContext(opts);
        byte[] refl = S.SerializeToUtf8Bytes(model, opts);
        byte[] fast = S.SerializeToUtf8Bytes(model, ctx);
        (fast.Length > 10000).ShouldBeTrue();
        fast.ShouldBe(refl);
        Encoding.UTF8.GetString(fast).ShouldContain("<Empty />",Shouldly.Case.Sensitive);

        var bad = new S1OuterBufferModel { Big = new string('Z', 5000) + "\u0002" };
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => S.SerializeToUtf8Bytes(bad, ctx));

        byte[] fast2 = S.SerializeToUtf8Bytes(model, ctx);
        fast2.ShouldBe(refl);
    }

    [Test]
    public void Gate2_FastWriteValidation_SimdVectorBoundariesAndSplitSurrogates()
    {
        int w = Vector512<ushort>.Count;
        int[] lengths = { w - 1, w, w + 1, w + 2, 2 * w - 1, 2 * w, 2 * w + 1 };
        foreach (int len in lengths)
        {
            string valid = new string('a', len);
            FastWriteValidation.Validate(valid);

            for (int pos = 0; pos < len; pos++)
            {
                char[] chars = valid.ToCharArray();
                chars[pos] = '\u0001';
                string s = new string(chars);
                var expected = ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => Utf8XmlWriter.ValidateCharacters(s.AsSpan()));
                var actual = ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => FastWriteValidation.Validate(s));
                actual.ParamName.ShouldBe(expected.ParamName);
                actual.Message.ShouldBe(expected.Message);
            }
        }

        char[] splitValid = new string('a', w + 2).ToCharArray();
        splitValid[w - 1] = '\uD83D';
        splitValid[w] = '\uDE00';
        FastWriteValidation.Validate(new string(splitValid));

        char[] endValid = new string('a', w).ToCharArray();
        endValid[w - 2] = '\uD83D';
        endValid[w - 1] = '\uDE00';
        FastWriteValidation.Validate(new string(endValid));

        char[] unpairedHigh = new string('a', w + 1).ToCharArray();
        unpairedHigh[w - 1] = '\uD83D';
        var expHigh = ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => Utf8XmlWriter.ValidateCharacters(unpairedHigh));
        var actHigh = ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => FastWriteValidation.Validate(new string(unpairedHigh)));
        actHigh.Message.ShouldBe(expHigh.Message);

        char[] unpairedLow = new string('a', 2 * w).ToCharArray();
        unpairedLow[w] = '\uDE00';
        var expLow = ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => Utf8XmlWriter.ValidateCharacters(unpairedLow));
        var actLow = ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => FastWriteValidation.Validate(new string(unpairedLow)));
        actLow.Message.ShouldBe(expLow.Message);

        char[] splitPlusBad = new string('a', w + 2).ToCharArray();
        splitPlusBad[w - 1] = '\uD83D';
        splitPlusBad[w] = '\uDE00';
        splitPlusBad[w + 1] = '\uFFFE';
        var expTail = ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => Utf8XmlWriter.ValidateCharacters(splitPlusBad));
        var actTail = ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => FastWriteValidation.Validate(new string(splitPlusBad)));
        actTail.Message.ShouldBe(expTail.Message);
    }

    [Test]
    public void Gate2_IncrementalGenerator_OptionsOnlyDiagnosticStabilityAcrossUnrelatedEdits()
    {
        var refs = CoreXml.TestSupport.RoslynTestReferences.Full;

        const string optsOnlyCs = """
            #nullable enable
            using CoreXml.Serialization;
            namespace IncDiagTest {
                [XmlSourceGenerationOptions(MaxDepth = 0)]
                public partial class OptionsOnlyBad : XmlSerializerContext;
            }
            """;
        var optsTree = CSharpSyntaxTree.ParseText(optsOnlyCs, path: "OptionsOnly.cs");
        var helperV1 = CSharpSyntaxTree.ParseText("public static class H { public static int V() => 1; }", path: "H.cs");
        var helperV2 = CSharpSyntaxTree.ParseText("public static class H { public static int V() => 2; }", path: "H.cs");

        var comp1 = CSharpCompilation.Create("IncDiag", [optsTree, helperV1], refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var driverOpts = new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true);
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()], driverOptions: driverOpts);
        driver = driver.RunGenerators(comp1);
        var d1 = driver.GetRunResult().Diagnostics.ShouldHaveSingleItem();
        d1.Id.ShouldBe("CXMLG005");

        var comp2 = comp1.ReplaceSyntaxTree(helperV1, helperV2);
        driver = driver.RunGenerators(comp2);
        var res2 = driver.GetRunResult().Results.ShouldHaveSingleItem();
        var d2 = res2.Diagnostics.ShouldHaveSingleItem();
        d2.Id.ShouldBe(d1.Id);
        d2.GetMessage(System.Globalization.CultureInfo.InvariantCulture).ShouldBe(d1.GetMessage(System.Globalization.CultureInfo.InvariantCulture));
        d2.Location.GetLineSpan().Span.ShouldBe(d1.Location.GetLineSpan().Span);
    }

    [Test]
    public void Gate2_MoreThan32AttributesAndSingleQuotedGt_MatchReflection()
    {
        var sb = new StringBuilder("<S1AttrModel A='x>y' ");
        for (int i = 0; i < 35; i++) sb.Append('u').Append(i).Append("='v").Append(i).Append("' ");
        sb.Append("><Value>99</Value></S1AttrModel>");
        byte[] okBytes = Utf8(sb.ToString());
        Ctx.TryDeserialize(typeof(S1AttrModel), okBytes, out object? okObj).ShouldBeTrue();
        var ok = okObj.ShouldBeOfType<S1AttrModel>();
        ok.A.ShouldBe("x>y");
        ok.Value.ShouldBe(99);

        // Duplicate attribute at index 34 (beyond PairwiseDuplicateCap = 32)
        sb.Insert(sb.Length - "><Value>99</Value></S1AttrModel>".Length, "u0='dup' ");
        byte[] dupBytes = Utf8(sb.ToString());
        Ctx.TryDeserialize(typeof(S1AttrModel), dupBytes, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<S1AttrModel>(dupBytes, Ctx));
    }

    [Test]
    public void Gate2_XsiNilOneAndFifthEditionAttrModelAndLongNonAsciiWrite()
    {
        byte[] nilOne = Utf8("<S1AttrRoot xsi:nil=\"1\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"></S1AttrRoot>");
        Ctx.TryDeserialize(typeof(S1AttrRoot), nilOne, out _).ShouldBeFalse();
        S.Deserialize<S1AttrRoot>(nilOne, Ctx).ShouldBeNull();

        var fifthCtx = new S1FastContext(new XmlSerializerOptions { XmlEdition = Xml10Edition.Fifth });
        var fourthCtx = new S1FastContext(new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth });
        var attrModel = new S1FifthAttrModel { Attr = "ok", Value = 3 };
        fifthCtx.TrySerialize(typeof(S1FifthAttrModel), attrModel, out byte[]? attrWire).ShouldBeTrue();
        var fifthBack = S.Deserialize<S1FifthAttrModel>(attrWire!, fifthCtx);
        fifthBack!.Attr.ShouldBe("ok");
        fifthBack.Value.ShouldBe(3);
        fourthCtx.TrySerialize(typeof(S1FifthAttrModel), attrModel, out _).ShouldBeFalse();
        fourthCtx.TryDeserialize(typeof(S1FifthAttrModel), attrWire!, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.SerializeToUtf8Bytes(attrModel, fourthCtx));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<S1FifthAttrModel>(attrWire!, fourthCtx));

        // >256 non-ASCII chars + astral surrogate pairs + escapes exercises WriteUnescaped >256 branch
        string nonAscii = new string('Ł', 300) + "&" + string.Concat(Enumerable.Repeat("😀", 300));
        var m = new S1Simple { Value = 1, Note = nonAscii };
        byte[] refl = S.SerializeToUtf8Bytes(m, new XmlSerializerOptions());
        byte[] fast = S.SerializeToUtf8Bytes(m, Ctx);
        fast.ShouldBe(refl);
        var back = S.Deserialize<S1Simple>(fast, Ctx);
        back!.Note.ShouldBe(nonAscii);
    }
}
