using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Runtime.Intrinsics;
using System.Runtime.Loader;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Text.Xml.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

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

    // #409
    [Theory]
    [InlineData("S1Simple><Value>1</Value></S1Simple>")]
    [InlineData("<?xml version=\"2.0\"?><S1Simple><Value>1</Value></S1Simple>")]
    [InlineData("<?xml?><S1Simple><Value>1</Value></S1Simple>")]
    [InlineData("<?xml encoding=\"utf-16\"?><S1Simple><Value>1</Value></S1Simple>")]
    public void InvalidOpenersAndDeclarations_DeclineAndRejectViaReflection(string xml)
    {
        Assert.False(Ctx.TryDeserialize(typeof(S1Simple), Utf8(xml), out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<S1Simple>(Utf8(xml), Ctx));
    }

    [Fact]
    public void ValidXmlDeclaration_DeclinesToReflection_AndSucceeds()
    {
        byte[] xml = Utf8("<?xml version=\"1.0\" encoding=\"utf-8\"?><S1Simple><Value>7</Value></S1Simple>");
        Assert.False(Ctx.TryDeserialize(typeof(S1Simple), xml, out _));
        var result = S.Deserialize<S1Simple>(xml, Ctx);
        Assert.NotNull(result);
        Assert.Equal(7, result!.Value);
    }

    // #410
    [Theory]
    [InlineData("<S1SimpleText>a]]>b</S1SimpleText>")]
    [InlineData("<S1SimpleText><![CDATA[ok]]>tail]]>end</S1SimpleText>")]
    [InlineData("<S1SimpleText>\uFFFE</S1SimpleText>")]
    [InlineData("<S1SimpleText>\uFFFF</S1SimpleText>")]
    [InlineData("<S1SimpleText><![CDATA[\uFFFE]]></S1SimpleText>")]
    [InlineData("<S1SimpleText><![CDATA[\uFFFF]]></S1SimpleText>")]
    public void TextAndCdataWellFormednessViolations_DeclineAndReject(string xml)
    {
        Assert.False(Ctx.TryDeserialize(typeof(S1SimpleText), Utf8(xml), out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<S1SimpleText>(Utf8(xml), Ctx));
    }

    [Theory]
    [InlineData("<S1AttrModel A=\"\uFFFE\"><Value>1</Value></S1AttrModel>")]
    [InlineData("<S1AttrModel A=\"\uFFFF\"><Value>1</Value></S1AttrModel>")]
    [InlineData("<S1AttrModel Unknown=\"a&amp;b\" Bad=\"c&d\"><Value>1</Value></S1AttrModel>")]
    [InlineData("<S1AttrModel Extra=\"&bogus;\"><Value>1</Value></S1AttrModel>")]
    [InlineData("<S1AttrModel Extra=\"&#0;\"><Value>1</Value></S1AttrModel>")]
    [InlineData("<S1AttrModel Extra=\"x\u0001\"><Value>1</Value></S1AttrModel>")]
    [InlineData("<S1AttrModel Extra=\"\uFFFE\"><Value>1</Value></S1AttrModel>")]
    [InlineData("<S1AttrModel xmlns=\"http://www.w3.org/2000/xmlns/\"><Value>1</Value></S1AttrModel>")]
    [InlineData("<S1AttrModel xmlns:p=\"http://www.w3.org/2000/xmlns/\"><Value>1</Value></S1AttrModel>")]
    [InlineData("<S1AttrModel xmlns=\"urn:&#x61;\"><Value>1</Value></S1AttrModel>")]
    [InlineData("<S1AttrModel 1=\"x\"><Value>1</Value></S1AttrModel>")]
    [InlineData("<S1AttrModel xmlns:1=\"urn:a\"><Value>1</Value></S1AttrModel>")]
    [InlineData("<S1AttrModel a:b:c=\"x\"><Value>1</Value></S1AttrModel>")]
    [InlineData("<S1AttrModel xmlns:a:b=\"urn:a\"><Value>1</Value></S1AttrModel>")]
    public void AttributeWellFormednessAndNamespaceViolations_DeclineAndReject(string xml)
    {
        Assert.False(Ctx.TryDeserialize(typeof(S1AttrModel), Utf8(xml), out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<S1AttrModel>(Utf8(xml), Ctx));
    }

    [Fact]
    public void UnmappedAttributeInvalidUtf8_DeclinesAndRejects()
    {
        byte[] raw = Utf8("<S1AttrModel Extra=\"X\"><Value>1</Value></S1AttrModel>");
        int idx = Array.IndexOf(raw, (byte)'X');
        raw[idx] = 0xFF;
        Assert.False(Ctx.TryDeserialize(typeof(S1AttrModel), raw, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<S1AttrModel>(raw, Ctx));
    }

    // #411
    [Fact]
    public void IsName_DoesNotTruncateUtf16ToByte()
    {
        Assert.False(FastXmlReader.IsName("A"u8, "\u0141"));
        Assert.True(FastXmlReader.IsName("\u0141"u8, "\u0141"));
        Assert.True(Ctx.TryDeserialize(typeof(S1UnicodeMember), Utf8("<S1UnicodeMember><A>42</A></S1UnicodeMember>"), out object? skipped));
        Assert.Equal(0, Assert.IsType<S1UnicodeMember>(skipped).Value);
        Assert.True(Ctx.TryDeserialize(typeof(S1UnicodeMember), Utf8("<S1UnicodeMember><\u0141>42</\u0141></S1UnicodeMember>"), out object? ok));
        Assert.Equal(42, Assert.IsType<S1UnicodeMember>(ok).Value);
    }

    // #412
    [Fact]
    public void SkipElement_HandlesSelfClosingCommentsCdataPiQuotesNamespacesAndErrors()
    {
        // Self-closing child + comment + CDATA + PI + quoted '>' + namespaces before sibling <Next>
        var xml = Utf8("<Root><Skip xmlns=\"urn:skip\" xmlns:p=\"urn:p\" a=\"x>y\"><!-- <fake> --><![CDATA[</Skip><fake>]]><?pi <tag> ?><Self c=\">\"/><p:Inner b=\">\"/></Skip><Next>ok</Next></Root>");
        var r = new FastXmlReader(xml);
        var root = r.SkipRootOpenTag();
        Assert.True(FastXmlReader.IsName(root, "Root"));
        Assert.True(r.NextTag(out var first));
        Assert.True(FastXmlReader.IsName(first, "Skip"));
        r.SkipElement();
        Assert.False(r.StructuralError);
        Assert.Null(r.NamespaceUri);

        Assert.True(r.NextTag(out var next));
        Assert.True(FastXmlReader.IsName(next, "Next"));
        Assert.Equal("ok", r.ReadText());
        Assert.False(r.NextTag(out var closeRoot));
        Assert.True(FastXmlReader.IsName(closeRoot, "Root"));
        Assert.False(r.StructuralError);
        Assert.True(r.AtDocumentEnd());

        // Self-closing skipped element directly
        var selfXml = Utf8("<Root><Skip x=\">\"/><Next>ok</Next></Root>");
        var rs = new FastXmlReader(selfXml);
        _ = rs.SkipRootOpenTag();
        Assert.True(rs.NextTag(out _));
        Assert.True(rs.IsSelfClosing);
        rs.SkipElement();
        Assert.False(rs.StructuralError);
        Assert.True(rs.NextTag(out var n2));
        Assert.True(FastXmlReader.IsName(n2, "Next"));

        // Mismatched close tag sets StructuralError
        var badClose = new FastXmlReader(Utf8("<Root><Skip></Wrong></Root>"));
        _ = badClose.SkipRootOpenTag();
        Assert.True(badClose.NextTag(out _));
        badClose.SkipElement();
        Assert.True(badClose.StructuralError);

        // Premature EOF sets StructuralError
        var eofReader = new FastXmlReader(Utf8("<Root><Skip><Inner>"));
        _ = eofReader.SkipRootOpenTag();
        Assert.True(eofReader.NextTag(out _));
        eofReader.SkipElement();
        Assert.True(eofReader.StructuralError);
    }

    // #413
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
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
        Assert.Equal(Encoding.UTF8.GetString(reflection), Encoding.UTF8.GetString(fast));
        Assert.Equal(reflection, fast);
    }

    // #414
    [Fact]
    public void NilRootAndInvalidXsiNil_DeclineCleanly()
    {
        byte[] nilRoot = Utf8("<S1AttrRoot xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"></S1AttrRoot>");
        Assert.False(Ctx.TryDeserialize(typeof(S1AttrRoot), nilRoot, out _));
        Assert.Null(S.Deserialize<S1AttrRoot>(nilRoot, Ctx));

        byte[] invalidNilRoot = Utf8("<S1AttrRoot xsi:nil=\"bogus\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><Value>1</Value></S1AttrRoot>");
        Assert.False(Ctx.TryDeserialize(typeof(S1AttrRoot), invalidNilRoot, out _));
        Assert.Throws<FormatException>(() => S.Deserialize<S1AttrRoot>(invalidNilRoot, Ctx));
        Assert.Throws<FormatException>(() => S.Deserialize<S1AttrRoot>(invalidNilRoot, new XmlSerializerOptions()));
    }

    [Fact]
    public void FourthEdition_DeclinesFifthEditionNames_OnBothSerializeAndDeserialize()
    {
        var fifthCtx = new S1FastContext(new XmlSerializerOptions { XmlEdition = Xml10Edition.Fifth });
        var fourthCtx = new S1FastContext(new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth });
        var model = new S1FifthEditionModel { Value = 11 };

        Assert.True(fifthCtx.TrySerialize(typeof(S1FifthEditionModel), model, out byte[]? wire));
        Assert.True(fifthCtx.TryDeserialize(typeof(S1FifthEditionModel), wire!, out object? ok));
        Assert.Equal(11, Assert.IsType<S1FifthEditionModel>(ok).Value);

        Assert.False(fourthCtx.TrySerialize(typeof(S1FifthEditionModel), model, out _));
        Assert.False(fourthCtx.TryDeserialize(typeof(S1FifthEditionModel), wire!, out _));
        Assert.Throws<XmlProcessingException>(() => S.SerializeToUtf8Bytes(model, fourthCtx));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<S1FifthEditionModel>(wire!, fourthCtx));
    }

    // #415
    [Fact]
    public void GeneratedSource_HasZeroXmlConvertAndXmlExceptionReferences()
    {
        string corePath = typeof(XmlSerializerOptions).Assembly.Location;
        var refs = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Distinct(StringComparer.Ordinal)
            .Where(p => !string.Equals(p, corePath, StringComparison.Ordinal)).Select(p => MetadataReference.CreateFromFile(p))
            .Append(MetadataReference.CreateFromFile(corePath)).ToArray();

        const string src = """
            #nullable enable
            using System;
            using System.Text.Xml.Serialization;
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
        string generated = Assert.Single(Assert.Single(driver.GetRunResult().Results).GeneratedSources).SourceText.ToString();
        Assert.DoesNotContain("System.Xml.XmlConvert", generated);
        Assert.DoesNotContain("System.Xml.XmlException", generated);
        Assert.Contains("FastScalar.Parse", generated);
    }

    [Theory]
    [InlineData("<S1UnsignedModel><B>+1</B></S1UnsignedModel>")]
    [InlineData("<S1UnsignedModel><U16>+1</U16></S1UnsignedModel>")]
    [InlineData("<S1UnsignedModel><U32>+1</U32></S1UnsignedModel>")]
    [InlineData("<S1UnsignedModel><U64>+1</U64></S1UnsignedModel>")]
    [InlineData("<S1UnsignedModel AttrU32=\"+1\"><B>0</B></S1UnsignedModel>")]
    public void UnsignedInts_RejectLeadingPlus_MatchingScalarParse(string xml)
    {
        Assert.Throws<FormatException>(() => S.Deserialize<S1UnsignedModel>(Utf8(xml), Ctx));
        Assert.Throws<FormatException>(() => S.Deserialize<S1UnsignedModel>(Utf8(xml), new XmlSerializerOptions()));
    }

    [Fact]
    public void MalformedCloseTagWithInvalidScalarText_DeclinesToReflectionXmlProcessingException()
    {
        byte[] xml = Utf8("<S1Simple><Value>notanint</Wrong></S1Simple>");
        Assert.False(Ctx.TryDeserialize(typeof(S1Simple), xml, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<S1Simple>(xml, Ctx));
    }

    [Fact]
    public void InvalidAttributeAndTextScalars_FailBeforeConstructingModel_AndAbsentAttributePreservesDefault()
    {
        S1OrderProbe.ConstructorsCalled = 0;
        S1OrderProbe.SettersCalled = 0;
        Assert.Throws<FormatException>(() => S.Deserialize<S1OrderProbe>(Utf8("<S1OrderProbe Attr=\"bad\"><Elem>5</Elem></S1OrderProbe>"), Ctx));
        Assert.Equal(0, S1OrderProbe.ConstructorsCalled);
        Assert.Equal(0, S1OrderProbe.SettersCalled);

        S1TextOrderProbe.ConstructorsCalled = 0;
        Assert.Throws<FormatException>(() => S.Deserialize<S1TextOrderProbe>(Utf8("<S1TextOrderProbe>bad</S1TextOrderProbe>"), Ctx));
        Assert.Equal(0, S1TextOrderProbe.ConstructorsCalled);

        var ok = S.Deserialize<S1OrderProbe>(Utf8("<S1OrderProbe Attr=\"9\"><Elem>3</Elem></S1OrderProbe>"), Ctx);
        Assert.NotNull(ok);
        Assert.Equal(9, ok!.Attr);
        Assert.Equal(77, ok.DefaultVal);
        Assert.Equal(3, ok.Elem);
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

    [Fact]
    public void SerializeToUtf8Bytes_ObjectTypeContextOverload_InvokesTrySerializeFastPath()
    {
        var rec = new RecordingContext();
        byte[] bytes = S.SerializeToUtf8Bytes((object)new S1Simple { Value = 9, Note = "hi" }, typeof(S1Simple), rec);
        Assert.Equal(1, rec.TrySerializeCalls);
        Assert.Equal(S.SerializeToUtf8Bytes(new S1Simple { Value = 9, Note = "hi" }, Ctx), bytes);
    }

    [Fact]
    public void FastUtf8Buffer_GrowthPastStackallocAndExceptionSafety_WorksCleanly()
    {
        string big = new string('x', 2000) + "&<>\"'" + new string('y', 500);
        var model = new S1Simple { Value = 123, Note = big };
        byte[] wire = S.SerializeToUtf8Bytes(model, Ctx);
        Assert.True(wire.Length > 2500);
        var back = S.Deserialize<S1Simple>(wire, Ctx);
        Assert.Equal(big, back!.Note);

        var bad = new S1Simple { Value = 1, Note = new string('z', 1500) + "\u0001" };
        Assert.Throws<ArgumentException>(() => S.SerializeToUtf8Bytes(bad, Ctx));
    }

    [Fact]
    public void IncrementalGenerator_CachesContextOutputAcrossUnrelatedEdits()
    {
        string corePath = typeof(XmlSerializerOptions).Assembly.Location;
        var refs = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Distinct(StringComparer.Ordinal)
            .Where(p => !string.Equals(p, corePath, StringComparison.Ordinal)).Select(p => MetadataReference.CreateFromFile(p))
            .Append(MetadataReference.CreateFromFile(corePath)).ToArray();

        const string modelCs = """
            #nullable enable
            using System.Text.Xml.Serialization;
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
        var runResult = Assert.Single(driver.GetRunResult().Results);
        var outputSteps = runResult.TrackedOutputSteps.SelectMany(kv => kv.Value).SelectMany(s => s.Outputs).ToList();
        Assert.NotEmpty(outputSteps);
        Assert.All(outputSteps, step => Assert.True(
            step.Reason is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged,
            $"Expected Cached or Unchanged, got {step.Reason}"));
    }

    // Gate 2 Adversarial Regression Probes (#409-#416)
    [Theory]
    [InlineData("   XRoot><Value>1</Value></Root>")]
    [InlineData("<?xml version=\"1.0\" standalone=\"maybe\"?><S1Simple><Value>1</Value></S1Simple>")]
    [InlineData("<?xml version=\"1.0\" encoding=\"utf-16\"?><S1Simple><Value>1</Value></S1Simple>")]
    [InlineData("<?xml version=\"1.0\"?><S1Simple><Value>1</Value></S1Simple>X")]
    public void Gate2_InvalidPrologAndPi_DeclineAndRejectViaReflection(string xml)
    {
        Assert.False(Ctx.TryDeserialize(typeof(S1Simple), Utf8(xml), out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<S1Simple>(Utf8(xml), Ctx));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<S1Simple>(Utf8(xml), new XmlSerializerOptions()));
    }

    [Theory]
    [InlineData("   <S1Simple><Value>12</Value></S1Simple>", 12)]
    [InlineData("<!-- prolog --><S1Simple><Value>13</Value></S1Simple>", 13)]
    [InlineData("<?pi?><S1Simple><Value>14</Value></S1Simple>", 14)]
    [InlineData("<?pi a=\"b\"?><S1Simple><Value>15</Value></S1Simple>", 15)]
    public void Gate2_ValidPrologWhitespaceAndComment_DeclineAndSucceedViaReflection(string xml, int expected)
    {
        Assert.False(Ctx.TryDeserialize(typeof(S1Simple), Utf8(xml), out _));
        var r = S.Deserialize<S1Simple>(Utf8(xml), Ctx);
        Assert.NotNull(r);
        Assert.Equal(expected, r!.Value);
    }

    [Theory]
    [InlineData("<S1SimpleText>a]]>b<![CDATA[ok]]></S1SimpleText>")]
    [InlineData("<S1Simple><Note>a]]>b</Note></S1Simple>")]
    [InlineData("<S1SimpleText>\u0001</S1SimpleText>")]
    [InlineData("<S1SimpleText><![CDATA[\u0001]]></S1SimpleText>")]
    [InlineData("<S1SimpleText>\u000B</S1SimpleText>")]
    [InlineData("<S1SimpleText>\u000C</S1SimpleText>")]
    [InlineData("<S1AttrModel A=\"\u0001\"><Value>1</Value></S1AttrModel>")]
    [InlineData("<S1AttrModel Unknown=\"http://www.w3.org/2000/xmlns/\"><Value>1</Value></S1AttrModel>")]
    public void Gate2_TextAndAttrWellFormednessProbe(string xml)
    {
        if (xml.Contains("Unknown=\"http://www.w3.org/2000/xmlns/\""))
        {
            var fast = S.Deserialize<S1AttrModel>(Utf8(xml), Ctx);
            var refl = S.Deserialize<S1AttrModel>(Utf8(xml), new XmlSerializerOptions());
            Assert.Equal(refl!.Value, fast!.Value);
        }
        else if (xml.Contains("S1SimpleText"))
        {
            Assert.False(Ctx.TryDeserialize(typeof(S1SimpleText), Utf8(xml), out _));
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<S1SimpleText>(Utf8(xml), Ctx));
        }
        else if (xml.Contains("S1Simple"))
        {
            Assert.False(Ctx.TryDeserialize(typeof(S1Simple), Utf8(xml), out _));
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<S1Simple>(Utf8(xml), Ctx));
        }
        else
        {
            Assert.False(Ctx.TryDeserialize(typeof(S1AttrModel), Utf8(xml), out _));
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<S1AttrModel>(Utf8(xml), Ctx));
        }
    }

    [Theory]
    [InlineData("<S1AttrModel xmlns=\"http://www.w3.org/2000/&#x78;mlns/\"><Value>1</Value></S1AttrModel>")]
    [InlineData("<S1AttrModel xmlns:p=\"http://www.w3.org/2000/&#x78;mlns/\"><Value>1</Value></S1AttrModel>")]
    [InlineData("<S1AttrModel xmlns:p=\"http://www.w3.org/XML/1998/&#x6e;amespace\"><Value>1</Value></S1AttrModel>")]
    [InlineData("<S1AttrModel Unknown=\"a&amp;b\"><Value>1</Value></S1AttrModel>")]
    [InlineData("<S1AttrModel Unknown=\"a&b\"><Value>1</Value></S1AttrModel>")]
    [InlineData("<S1AttrModel Unknown=\"&#X41;\"><Value>1</Value></S1AttrModel>")]
    [InlineData("<S1AttrModel Unknown=\"&#xD800;\"><Value>1</Value></S1AttrModel>")]
    [InlineData("<S1AttrModel Unknown=\"&#x110000;\"><Value>1</Value></S1AttrModel>")]
    [InlineData("<S1AttrModel :a=\"x\"><Value>1</Value></S1AttrModel>")]
    [InlineData("<S1AttrModel a:=\"x\"><Value>1</Value></S1AttrModel>")]
    [InlineData("<S1AttrModel xmlns:=\"urn:a\"><Value>1</Value></S1AttrModel>")]
    public void Gate2_EscapedReservedNsAndBadUnknownAttrs_MatchReflection(string xml)
    {
        if (xml.Contains("Unknown=\"a&amp;b\""))
        {
            var fast = S.Deserialize<S1AttrModel>(Utf8(xml), Ctx);
            Assert.Equal(1, fast!.Value);
            return;
        }
        Assert.False(Ctx.TryDeserialize(typeof(S1AttrModel), Utf8(xml), out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<S1AttrModel>(Utf8(xml), Ctx));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<S1AttrModel>(Utf8(xml), new XmlSerializerOptions()));
    }

    [Fact]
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
            Assert.False(Ctx.TryDeserialize(target, badPayloads[i], out _));
            Assert.Throws<XmlProcessingException>(() => S.Deserialize(badPayloads[i], target, Ctx));
            Assert.Throws<XmlProcessingException>(() => S.Deserialize(badPayloads[i], target, new XmlSerializerOptions()));
        }
    }

    [Fact]
    public void Gate2_ValidNonAsciiAndAstralNames_FastPathAndIsName()
    {
        Assert.True(FastXmlReader.IsName("\U00010000"u8, "\U00010000"));
        Assert.False(FastXmlReader.IsName("\U00010001"u8, "\U00010000"));
        Assert.False(FastXmlReader.IsName("A"u8, "\U00010000"));
        Assert.False(FastXmlReader.IsName("\U00010000"u8, "A"));

        var uModel = new S1UnicodeRootAndAttr { Attr = "val", Elem = 55 };
        byte[] uWire = S.SerializeToUtf8Bytes(uModel, Ctx);
        Assert.Equal(S.SerializeToUtf8Bytes(uModel, new XmlSerializerOptions()), uWire);
        Assert.True(Ctx.TryDeserialize(typeof(S1UnicodeRootAndAttr), uWire, out object? uBack));
        Assert.Equal("val", Assert.IsType<S1UnicodeRootAndAttr>(uBack).Attr);
        Assert.Equal(55, ((S1UnicodeRootAndAttr)uBack!).Elem);

        var astral = new S1AstralModel { Value = 88 };
        byte[] aWire = S.SerializeToUtf8Bytes(astral, Ctx);
        Assert.Equal(S.SerializeToUtf8Bytes(astral, new XmlSerializerOptions()), aWire);
        Assert.True(Ctx.TryDeserialize(typeof(S1AstralModel), aWire, out object? aBack));
        Assert.Equal(88, Assert.IsType<S1AstralModel>(aBack).Value);

        byte[] fifthUnknown = Utf8("<S1AttrModel \u037F=\"ok\"><Value>7</Value></S1AttrModel>");
        var fifthRes = S.Deserialize<S1AttrModel>(fifthUnknown, Ctx);
        Assert.Equal(7, fifthRes!.Value);
    }

    [Fact]
    public void Gate2_CSharp10Fallback_EmitsCompilableNonU8FastPath()
    {
        string corePath = typeof(XmlSerializerOptions).Assembly.Location;
        var refs = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Distinct(StringComparer.Ordinal)
            .Where(p => !string.Equals(p, corePath, StringComparison.Ordinal)).Select(p => MetadataReference.CreateFromFile(p))
            .Append(MetadataReference.CreateFromFile(corePath)).ToArray();

        const string src = """
            #nullable enable
            using System.Text.Xml.Serialization;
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
        Assert.Empty(genDiags);
        var compileDiags = outComp.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.Empty(compileDiags);

        string generated = Assert.Single(outComp.SyntaxTrees.Skip(1)).ToString();
        Assert.DoesNotContain("\"u8", generated);
        Assert.Contains("FastXmlReader.IsName", generated);

        using var ms = new MemoryStream();
        var emit = outComp.Emit(ms);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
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
            Assert.True(ctx.TrySerialize(itemType, item, out byte[]? bytes));
            Assert.True(ctx.TryDeserialize(itemType, bytes!, out object? back));
            Assert.Equal("hello", itemType.GetProperty("A")!.GetValue(back));
            Assert.Equal(42, itemType.GetProperty("E")!.GetValue(back));
        }
        finally
        {
            alc.Unload();
        }
    }

    [Fact]
    public void Gate2_SkipElement_DeepNestingAndMalformedCommentsPiCdata()
    {
        var sb = new StringBuilder("<Root><Skip>");
        for (int d = 0; d < 22; d++) sb.Append("<N").Append(d).Append(" a=\">\">");
        sb.Append("<!-- <fake></Skip> --><![CDATA[</Root><fake>]]><?pi a>b ?>");
        for (int d = 21; d >= 0; d--) sb.Append("</N").Append(d).Append('>');
        sb.Append("</Skip><After>done</After></Root>");

        var r = new FastXmlReader(Utf8(sb.ToString()));
        _ = r.SkipRootOpenTag();
        Assert.True(r.NextTag(out var t1));
        Assert.True(FastXmlReader.IsName(t1, "Skip"));
        r.SkipElement();
        Assert.False(r.StructuralError);
        Assert.True(r.NextTag(out var t2));
        Assert.True(FastXmlReader.IsName(t2, "After"));
        Assert.Equal("done", r.ReadText());
        Assert.False(r.NextTag(out var closeRoot));
        Assert.True(FastXmlReader.IsName(closeRoot, "Root"));
        Assert.True(r.AtDocumentEnd());

        var badComment = new FastXmlReader(Utf8("<Root><Skip><!-- a -- b --></Skip></Root>"));
        _ = badComment.SkipRootOpenTag();
        Assert.True(badComment.NextTag(out _));
        badComment.SkipElement();
        Assert.True(badComment.StructuralError);

        var badPi = new FastXmlReader(Utf8("<Root><Skip><?pi a>b</Skip></Root>"));
        _ = badPi.SkipRootOpenTag();
        Assert.True(badPi.NextTag(out _));
        badPi.SkipElement();
        Assert.True(badPi.StructuralError);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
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
        Assert.Equal(Encoding.UTF8.GetString(refl), Encoding.UTF8.GetString(fast));
        Assert.Equal(refl, fast);

        var back = S.Deserialize<S1ArrayAndMultiBag>(fast, ctx);
        Assert.NotNull(back);
        Assert.Equal(model.ArrNames, back!.ArrNames);
        Assert.Equal(3, back.ArrItems.Length);
        Assert.Null(back.ArrItems[0]);
        Assert.Equal(1, back.ArrItems[1]!.Id);
        Assert.Null(back.ArrItems[2]);
        Assert.Empty(back.EmptyList);
        Assert.Equal(model.SubNames, back.SubNames);
    }

    [Fact]
    public void Gate2_AttributedNilRootSelfClosingAndFalseNil_AndFourthEditionCompileTime()
    {
        byte[] selfClosingNil = Utf8("<S1AttrRoot xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />");
        Assert.False(Ctx.TryDeserialize(typeof(S1AttrRoot), selfClosingNil, out _));
        Assert.Null(S.Deserialize<S1AttrRoot>(selfClosingNil, Ctx));

        byte[] falseNil = Utf8("<S1AttrRoot xsi:nil=\"false\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" Flag=\"ok\"><Value>42</Value></S1AttrRoot>");
        Assert.True(Ctx.TryDeserialize(typeof(S1AttrRoot), falseNil, out object? obj));
        var typed = Assert.IsType<S1AttrRoot>(obj);
        Assert.Equal("ok", typed.Flag);
        Assert.Equal(42, typed.Value);

        var fifthModel = new S1FifthEditionModel { Value = 5 };
        Assert.False(S1FourthCompiledContext.Default.TrySerialize(typeof(S1FifthEditionModel), fifthModel, out _));
        Assert.Throws<XmlProcessingException>(() => S.SerializeToUtf8Bytes(fifthModel, S1FourthCompiledContext.Default));
        byte[] wire = Utf8("<\u037F><\u037FMember>5</\u037FMember></\u037F>");
        Assert.False(S1FourthCompiledContext.Default.TryDeserialize(typeof(S1FifthEditionModel), wire, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<S1FifthEditionModel>(wire, S1FourthCompiledContext.Default));

        var fourthSimpleCtx = new S1FastContext(new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth });
        byte[] unknownFifthElem = Utf8("<S1Simple><\u037F>1</\u037F></S1Simple>");
        Assert.False(fourthSimpleCtx.TryDeserialize(typeof(S1Simple), unknownFifthElem, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<S1Simple>(unknownFifthElem, fourthSimpleCtx));
        byte[] unknownFifthAttr = Utf8("<S1AttrModel \u037F=\"1\"><Value>1</Value></S1AttrModel>");
        Assert.False(fourthSimpleCtx.TryDeserialize(typeof(S1AttrModel), unknownFifthAttr, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<S1AttrModel>(unknownFifthAttr, fourthSimpleCtx));
    }

    [Fact]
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
        Assert.True(Ctx.TryDeserialize(typeof(S1AllScalars), Utf8(xml), out object? fastObj));
        var fast = Assert.IsType<S1AllScalars>(fastObj);
        Assert.Equal(refl.Flag, fast.Flag);
        Assert.True(float.IsNaN(fast.F));
        Assert.True(double.IsNegative(fast.D) && fast.D == 0);
        Assert.Equal(refl.M, fast.M);
        Assert.Equal(dt, fast.Dt);
        Assert.Equal(dto, fast.Dto);
        Assert.Equal(TimeSpan.FromMinutes(30), fast.Ts);
        Assert.Equal(g, fast.G);
        Assert.Equal(float.PositiveInfinity, fast.AttrF);
        Assert.Equal(double.NegativeInfinity, fast.AttrD);
        Assert.Equal(ts, fast.AttrTs);
        Assert.Equal(g, fast.AttrG);

        Assert.Throws<XmlProcessingException>(() => S.Deserialize<S1AttrModel>(Utf8("<S1AttrModel A=\"&bogus;\"><Value>1</Value></S1AttrModel>"), Ctx));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<S1Simple>(Utf8("<S1Simple><Note>&#0;</Note></S1Simple>"), Ctx));
    }

    [Fact]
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
        Assert.True(fast.Length > 10000);
        Assert.Equal(refl, fast);
        Assert.Contains("<Empty />", Encoding.UTF8.GetString(fast));

        var bad = new S1OuterBufferModel { Big = new string('Z', 5000) + "\u0002" };
        Assert.Throws<ArgumentException>(() => S.SerializeToUtf8Bytes(bad, ctx));

        byte[] fast2 = S.SerializeToUtf8Bytes(model, ctx);
        Assert.Equal(refl, fast2);
    }

    [Fact]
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
                var expected = Assert.Throws<ArgumentException>(() => Utf8XmlWriter.ValidateCharacters(s.AsSpan()));
                var actual = Assert.Throws<ArgumentException>(() => FastWriteValidation.Validate(s));
                Assert.Equal(expected.ParamName, actual.ParamName);
                Assert.Equal(expected.Message, actual.Message);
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
        var expHigh = Assert.Throws<ArgumentException>(() => Utf8XmlWriter.ValidateCharacters(unpairedHigh));
        var actHigh = Assert.Throws<ArgumentException>(() => FastWriteValidation.Validate(new string(unpairedHigh)));
        Assert.Equal(expHigh.Message, actHigh.Message);

        char[] unpairedLow = new string('a', 2 * w).ToCharArray();
        unpairedLow[w] = '\uDE00';
        var expLow = Assert.Throws<ArgumentException>(() => Utf8XmlWriter.ValidateCharacters(unpairedLow));
        var actLow = Assert.Throws<ArgumentException>(() => FastWriteValidation.Validate(new string(unpairedLow)));
        Assert.Equal(expLow.Message, actLow.Message);

        char[] splitPlusBad = new string('a', w + 2).ToCharArray();
        splitPlusBad[w - 1] = '\uD83D';
        splitPlusBad[w] = '\uDE00';
        splitPlusBad[w + 1] = '\uFFFE';
        var expTail = Assert.Throws<ArgumentException>(() => Utf8XmlWriter.ValidateCharacters(splitPlusBad));
        var actTail = Assert.Throws<ArgumentException>(() => FastWriteValidation.Validate(new string(splitPlusBad)));
        Assert.Equal(expTail.Message, actTail.Message);
    }

    [Fact]
    public void Gate2_IncrementalGenerator_OptionsOnlyDiagnosticStabilityAcrossUnrelatedEdits()
    {
        string corePath = typeof(XmlSerializerOptions).Assembly.Location;
        var refs = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Distinct(StringComparer.Ordinal)
            .Where(p => !string.Equals(p, corePath, StringComparison.Ordinal)).Select(p => MetadataReference.CreateFromFile(p))
            .Append(MetadataReference.CreateFromFile(corePath)).ToArray();

        const string optsOnlyCs = """
            #nullable enable
            using System.Text.Xml.Serialization;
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
        var d1 = Assert.Single(driver.GetRunResult().Diagnostics);
        Assert.Equal("STXG005", d1.Id);

        var comp2 = comp1.ReplaceSyntaxTree(helperV1, helperV2);
        driver = driver.RunGenerators(comp2);
        var res2 = Assert.Single(driver.GetRunResult().Results);
        var d2 = Assert.Single(res2.Diagnostics);
        Assert.Equal(d1.Id, d2.Id);
        Assert.Equal(d1.GetMessage(System.Globalization.CultureInfo.InvariantCulture), d2.GetMessage(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(d1.Location.GetLineSpan().Span, d2.Location.GetLineSpan().Span);
    }

    [Fact]
    public void Gate2_MoreThan32AttributesAndSingleQuotedGt_MatchReflection()
    {
        var sb = new StringBuilder("<S1AttrModel A='x>y' ");
        for (int i = 0; i < 35; i++) sb.Append('u').Append(i).Append("='v").Append(i).Append("' ");
        sb.Append("><Value>99</Value></S1AttrModel>");
        byte[] okBytes = Utf8(sb.ToString());
        Assert.True(Ctx.TryDeserialize(typeof(S1AttrModel), okBytes, out object? okObj));
        var ok = Assert.IsType<S1AttrModel>(okObj);
        Assert.Equal("x>y", ok.A);
        Assert.Equal(99, ok.Value);

        // Duplicate attribute at index 34 (beyond PairwiseDuplicateCap = 32)
        sb.Insert(sb.Length - "><Value>99</Value></S1AttrModel>".Length, "u0='dup' ");
        byte[] dupBytes = Utf8(sb.ToString());
        Assert.False(Ctx.TryDeserialize(typeof(S1AttrModel), dupBytes, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<S1AttrModel>(dupBytes, Ctx));
    }

    [Fact]
    public void Gate2_XsiNilOneAndFifthEditionAttrModelAndLongNonAsciiWrite()
    {
        byte[] nilOne = Utf8("<S1AttrRoot xsi:nil=\"1\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"></S1AttrRoot>");
        Assert.False(Ctx.TryDeserialize(typeof(S1AttrRoot), nilOne, out _));
        Assert.Null(S.Deserialize<S1AttrRoot>(nilOne, Ctx));

        var fifthCtx = new S1FastContext(new XmlSerializerOptions { XmlEdition = Xml10Edition.Fifth });
        var fourthCtx = new S1FastContext(new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth });
        var attrModel = new S1FifthAttrModel { Attr = "ok", Value = 3 };
        Assert.True(fifthCtx.TrySerialize(typeof(S1FifthAttrModel), attrModel, out byte[]? attrWire));
        var fifthBack = S.Deserialize<S1FifthAttrModel>(attrWire!, fifthCtx);
        Assert.Equal("ok", fifthBack!.Attr);
        Assert.Equal(3, fifthBack.Value);
        Assert.False(fourthCtx.TrySerialize(typeof(S1FifthAttrModel), attrModel, out _));
        Assert.False(fourthCtx.TryDeserialize(typeof(S1FifthAttrModel), attrWire!, out _));
        Assert.Throws<XmlProcessingException>(() => S.SerializeToUtf8Bytes(attrModel, fourthCtx));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<S1FifthAttrModel>(attrWire!, fourthCtx));

        // >256 non-ASCII chars + astral surrogate pairs + escapes exercises WriteUnescaped >256 branch
        string nonAscii = new string('Ł', 300) + "&" + string.Concat(Enumerable.Repeat("😀", 300));
        var m = new S1Simple { Value = 1, Note = nonAscii };
        byte[] refl = S.SerializeToUtf8Bytes(m, new XmlSerializerOptions());
        byte[] fast = S.SerializeToUtf8Bytes(m, Ctx);
        Assert.Equal(refl, fast);
        var back = S.Deserialize<S1Simple>(fast, Ctx);
        Assert.Equal(nonAscii, back!.Note);
    }
}
