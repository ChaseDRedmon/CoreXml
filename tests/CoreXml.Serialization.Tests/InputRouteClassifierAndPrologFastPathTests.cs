using System.IO.Pipelines;
using System.Text;
using CoreXml.Internal;
using CoreXml.Serialization;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

[XmlSerializable(typeof(PrologFastOrder))]
[XmlSerializable(typeof(PrologFastStruct))]
internal sealed partial class PrologFastContext : XmlSerializerContext;

public sealed class PrologFastOrder
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
}

public readonly record struct PrologFastStruct(int Id, string Name);

public sealed class InputRouteClassifierAndPrologFastPathTests
{
    private static readonly XmlSerializerOptions DefaultOpts = new();
    private static readonly XmlSerializerOptions Xml11Opts = new() { XmlVersion = XmlVersion.Xml11 };
    private static readonly XmlSerializerOptions FourthEdOpts = new() { XmlEdition = Xml10Edition.Fourth };
    private static readonly PrologFastContext Ctx = new();

    private static byte[] Utf8(string xml) => Encoding.UTF8.GetBytes(xml);

    private static byte[] WithUtf8Bom(string xml)
    {
        byte[] body = Encoding.UTF8.GetBytes(xml);
        byte[] result = new byte[3 + body.Length];
        result[0] = 0xEF;
        result[1] = 0xBB;
        result[2] = 0xBF;
        body.CopyTo(result, 3);
        return result;
    }

    [TestCase("<PrologFastOrder><Id>1</Id><Name>a</Name></PrologFastOrder>")]
    [TestCase("  \r\n\t <PrologFastOrder><Id>1</Id><Name>a</Name></PrologFastOrder>")]
    [TestCase("<?xml version=\"1.0\"?><PrologFastOrder><Id>1</Id><Name>a</Name></PrologFastOrder>")]
    [TestCase("<?xml version='1.0' encoding='utf-8'?><PrologFastOrder><Id>1</Id><Name>a</Name></PrologFastOrder>")]
    [TestCase("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\r\n  <PrologFastOrder><Id>1</Id><Name>a</Name></PrologFastOrder>")]
    [TestCase("<?xml version = \"1.0\" encoding = \"Utf-8\" standalone = 'no' ?>\n<PrologFastOrder><Id>1</Id><Name>a</Name></PrologFastOrder>")]
    public void ClassifyUtf8ByteHeader_FastEligibleCases_ReturnFastUtf8Eligible(string xml)
    {
        XmlInputRouteClassifier.ClassifyUtf8ByteHeader(Utf8(xml), DefaultOpts)
            .ShouldBe(XmlByteRouteKind.FastUtf8Eligible);
        XmlInputRouteClassifier.ClassifyUtf8ByteHeader(WithUtf8Bom(xml), DefaultOpts)
            .ShouldBe(XmlByteRouteKind.FastUtf8Eligible);
        XmlInputRouteClassifier.ClassifyUtf8ByteHeader(Utf8(xml), FourthEdOpts)
            .ShouldBe(XmlByteRouteKind.FastUtf8Eligible);
        XmlInputRouteClassifier.IsFastCharHeaderEligible(xml.AsSpan(), DefaultOpts)
            .ShouldBeTrue();
    }

    [TestCase("<!-- prolog --><PrologFastOrder><Id>1</Id><Name>a</Name></PrologFastOrder>")]
    [TestCase("<?pi target?><PrologFastOrder><Id>1</Id><Name>a</Name></PrologFastOrder>")]
    [TestCase("<?xml version=\"1.0\" encoding=\"utf-8\"?><!-- prolog --><PrologFastOrder><Id>1</Id><Name>a</Name></PrologFastOrder>")]
    [TestCase("<?xml version=\"1.0\" encoding=\"utf-8\"?><?pi target?><PrologFastOrder><Id>1</Id><Name>a</Name></PrologFastOrder>")]
    [TestCase("<?xml version=\"1.2\" encoding=\"utf-8\"?><PrologFastOrder><Id>1</Id><Name>a</Name></PrologFastOrder>")]
    public void ClassifyUtf8ByteHeader_PrologCommentsPisAndFifthEd12_ReturnGeneralUtf8Only(string xml)
    {
        XmlInputRouteClassifier.ClassifyUtf8ByteHeader(Utf8(xml), DefaultOpts)
            .ShouldBe(XmlByteRouteKind.GeneralUtf8Only);
        XmlInputRouteClassifier.IsFastCharHeaderEligible(xml.AsSpan(), DefaultOpts)
            .ShouldBeFalse();
    }

    [TestCase("")]
    [TestCase("   \r\n")]
    [TestCase("plain text")]
    [TestCase("<!DOCTYPE PrologFastOrder><PrologFastOrder><Id>1</Id><Name>a</Name></PrologFastOrder>")]
    [TestCase("<?xml version=\"1.0\"?><!DOCTYPE PrologFastOrder><PrologFastOrder><Id>1</Id><Name>a</Name></PrologFastOrder>")]
    [TestCase("<?xml version=\"1.1\"?><PrologFastOrder><Id>1</Id><Name>a</Name></PrologFastOrder>")]
    [TestCase("<?xml version=\"1.0\" encoding=\"utf-16\"?><PrologFastOrder><Id>1</Id><Name>a</Name></PrologFastOrder>")]
    [TestCase("<?xml version=\"1.0\" encoding=\"iso-8859-1\"?><PrologFastOrder><Id>1</Id><Name>a</Name></PrologFastOrder>")]
    [TestCase("<?xml version=\"1.0\" encoding=\"windows-1252\"?><PrologFastOrder><Id>1</Id><Name>a</Name></PrologFastOrder>")]
    [TestCase("<?XML version=\"1.0\"?><PrologFastOrder><Id>1</Id><Name>a</Name></PrologFastOrder>")]
    [TestCase("<?xml?><PrologFastOrder><Id>1</Id><Name>a</Name></PrologFastOrder>")]
    [TestCase(" <?xml version=\"1.0\"?><PrologFastOrder><Id>1</Id><Name>a</Name></PrologFastOrder>")]
    [TestCase("<?xml version=\"1.0\"?><?xml version=\"1.0\"?><PrologFastOrder><Id>1</Id><Name>a</Name></PrologFastOrder>")]
    [TestCase("<?xml version=\"1.0\" standalone=\"maybe\"?><PrologFastOrder><Id>1</Id><Name>a</Name></PrologFastOrder>")]
    [TestCase("<?xml version=\"1.0\" standalone=\"yes\" encoding=\"utf-8\"?><PrologFastOrder><Id>1</Id><Name>a</Name></PrologFastOrder>")]
    public void ClassifyUtf8ByteHeader_ConformanceCases_ReturnConformanceFallback(string xml)
    {
        XmlInputRouteClassifier.ClassifyUtf8ByteHeader(Utf8(xml), DefaultOpts)
            .ShouldBe(XmlByteRouteKind.ConformanceFallback);
        XmlInputRouteClassifier.IsFastCharHeaderEligible(xml.AsSpan(), DefaultOpts)
            .ShouldBeFalse();
    }

    [Test]
    public void ClassifyUtf8ByteHeader_NonUtf8WireSignaturesAndOptions_JumpToConformanceFallback()
    {
        byte[] utf16LeBom = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("<PrologFastOrder/>")).ToArray();
        byte[] utf16BeBom = Encoding.BigEndianUnicode.GetPreamble().Concat(Encoding.BigEndianUnicode.GetBytes("<PrologFastOrder/>")).ToArray();
        byte[] utf16LeNoBom = Encoding.Unicode.GetBytes("<PrologFastOrder/>");
        byte[] utf16BeNoBom = Encoding.BigEndianUnicode.GetBytes("<PrologFastOrder/>");
        byte[] utf32LeBom = Encoding.UTF32.GetPreamble().Concat(Encoding.UTF32.GetBytes("<PrologFastOrder/>")).ToArray();
        byte[] ebcdic = [0x4C, 0x6F, 0xA7, 0x94, 0x93];
        byte[] doubleBom = [0xEF, 0xBB, 0xBF, 0xEF, 0xBB, 0xBF, (byte)'<', (byte)'a', (byte)'/', (byte)'>'];

        XmlInputRouteClassifier.ClassifyUtf8ByteHeader(utf16LeBom, DefaultOpts).ShouldBe(XmlByteRouteKind.ConformanceFallback);
        XmlInputRouteClassifier.ClassifyUtf8ByteHeader(utf16BeBom, DefaultOpts).ShouldBe(XmlByteRouteKind.ConformanceFallback);
        XmlInputRouteClassifier.ClassifyUtf8ByteHeader(utf16LeNoBom, DefaultOpts).ShouldBe(XmlByteRouteKind.ConformanceFallback);
        XmlInputRouteClassifier.ClassifyUtf8ByteHeader(utf16BeNoBom, DefaultOpts).ShouldBe(XmlByteRouteKind.ConformanceFallback);
        XmlInputRouteClassifier.ClassifyUtf8ByteHeader(utf32LeBom, DefaultOpts).ShouldBe(XmlByteRouteKind.ConformanceFallback);
        XmlInputRouteClassifier.ClassifyUtf8ByteHeader(ebcdic, DefaultOpts).ShouldBe(XmlByteRouteKind.ConformanceFallback);
        XmlInputRouteClassifier.ClassifyUtf8ByteHeader(doubleBom, DefaultOpts).ShouldBe(XmlByteRouteKind.ConformanceFallback);

        // XML 1.1 option always skips Tier 1 and Tier 2.
        XmlInputRouteClassifier.ClassifyUtf8ByteHeader(Utf8("<PrologFastOrder/>"), Xml11Opts)
            .ShouldBe(XmlByteRouteKind.ConformanceFallback);
        XmlInputRouteClassifier.IsFastCharHeaderEligible("<PrologFastOrder/>".AsSpan(), Xml11Opts)
            .ShouldBeFalse();

        // Fourth Edition rejects version="1.2".
        XmlInputRouteClassifier.ClassifyUtf8ByteHeader(Utf8("<?xml version=\"1.2\"?><PrologFastOrder/>"), FourthEdOpts)
            .ShouldBe(XmlByteRouteKind.ConformanceFallback);

        // Leading U+FEFF on decoded char span is ineligible for Tier 1.
        XmlInputRouteClassifier.IsFastCharHeaderEligible("\uFEFF<PrologFastOrder/>".AsSpan(), DefaultOpts)
            .ShouldBeFalse();
    }

    [TestCase("<?xml version=\"1.0\"?><PrologFastOrder><Id>42</Id><Name>alpha</Name></PrologFastOrder>")]
    [TestCase("<?xml version=\"1.0\" encoding=\"utf-8\"?><PrologFastOrder><Id>42</Id><Name>alpha</Name></PrologFastOrder>")]
    [TestCase("<?xml version='1.0' encoding='UTF-8' standalone='yes'?>\r\n  <PrologFastOrder><Id>42</Id><Name>alpha</Name></PrologFastOrder>")]
    [TestCase("  \n\t <PrologFastOrder><Id>42</Id><Name>alpha</Name></PrologFastOrder>")]
    public async Task LeadingUtf8Xml10DeclarationAndBom_RunDirectlyOnTier1_AcrossSourceGenReflectionStringStreamAndPipe(string xml)
    {
        byte[] plain = Utf8(xml);
        byte[] bom = WithUtf8Bom(xml);

        // SourceGen Tier 1 accepts directly (both plain and with UTF-8 BOM).
        Ctx.TryDeserialize(typeof(PrologFastOrder), plain, out object? sgPlainObj).ShouldBeTrue();
        ((PrologFastOrder)sgPlainObj!).Id.ShouldBe(42);
        ((PrologFastOrder)sgPlainObj).Name.ShouldBe("alpha");

        Ctx.TryDeserialize(typeof(PrologFastOrder), bom, out object? sgBomObj).ShouldBeTrue();
        ((PrologFastOrder)sgBomObj!).Id.ShouldBe(42);
        ((PrologFastOrder)sgBomObj).Name.ShouldBe("alpha");

        // Reflection Tier 1 accepts directly (both plain and with UTF-8 BOM).
        ReflectionFastRead.TryDeserializeSpan(plain, typeof(PrologFastOrder), DefaultOpts, rootInfo: null, out object? refPlainObj).ShouldBeTrue();
        ((PrologFastOrder)refPlainObj!).Id.ShouldBe(42);
        ((PrologFastOrder)refPlainObj).Name.ShouldBe("alpha");

        ReflectionFastRead.TryDeserializeSpan(bom, typeof(PrologFastOrder), DefaultOpts, rootInfo: null, out object? refBomObj).ShouldBeTrue();
        ((PrologFastOrder)refBomObj!).Id.ShouldBe(42);
        ((PrologFastOrder)refBomObj).Name.ShouldBe("alpha");

        // String / ReadOnlySpan<char> Tier 1 accepts directly.
        ReflectionFastRead.TryDeserializeChars(xml.AsSpan(), typeof(PrologFastOrder), DefaultOpts, rootInfo: null, out object? charObj).ShouldBeTrue();
        ((PrologFastOrder)charObj!).Id.ShouldBe(42);
        ((PrologFastOrder)charObj).Name.ShouldBe("alpha");

        // Struct typed fast path accepts directly.
        string structXml = xml.Replace("PrologFastOrder", "PrologFastStruct", StringComparison.Ordinal);
        PrologFastStruct st = XmlSerializer.Deserialize<PrologFastStruct>(Utf8(structXml), Ctx);
        st.Id.ShouldBe(42);
        st.Name.ShouldBe("alpha");
        PrologFastStruct stBom = XmlSerializer.Deserialize<PrologFastStruct>(WithUtf8Bom(structXml), DefaultOpts);
        stBom.ShouldBe(st);

        // Stream (MemoryStream) & async PipeReader succeed identically.
        using var ms = new MemoryStream(bom);
        PrologFastOrder fromStream = XmlSerializer.Deserialize<PrologFastOrder>(ms, Ctx)!;
        fromStream.Id.ShouldBe(42);
        fromStream.Name.ShouldBe("alpha");

        Pipe pipe = new();
        await pipe.Writer.WriteAsync(bom);
        await pipe.Writer.CompleteAsync();
        PrologFastOrder fromPipe = (await XmlSerializer.DeserializeAsync<PrologFastOrder>(pipe.Reader, Ctx))!;
        fromPipe.Id.ShouldBe(42);
        fromPipe.Name.ShouldBe("alpha");
    }

    [TestCase(" <?xml version=\"1.0\"?><PrologFastOrder><Id>1</Id><Name>x</Name></PrologFastOrder>")]
    [TestCase("\n<?xml version=\"1.0\" encoding=\"utf-8\"?><PrologFastOrder><Id>1</Id><Name>x</Name></PrologFastOrder>")]
    [TestCase("<?xml version=\"1.0\"?><?xml version=\"1.0\"?><PrologFastOrder><Id>1</Id><Name>x</Name></PrologFastOrder>")]
    [TestCase("<?XML version=\"1.0\"?><PrologFastOrder><Id>1</Id><Name>x</Name></PrologFastOrder>")]
    [TestCase("<?xml?><PrologFastOrder><Id>1</Id><Name>x</Name></PrologFastOrder>")]
    [TestCase("<?xml version=\"1.0\" encoding=\"utf-16\"?><PrologFastOrder><Id>1</Id><Name>x</Name></PrologFastOrder>")]
    public void IllegalOrIncompatiblePrologDeclarations_DeclineTier1AndRejectIdenticallyOnBytes(string xml)
    {
        byte[] bytes = Utf8(xml);
        Ctx.TryDeserialize(typeof(PrologFastOrder), bytes, out _).ShouldBeFalse();
        ReflectionFastRead.TryDeserializeSpan(bytes, typeof(PrologFastOrder), DefaultOpts, rootInfo: null, out _).ShouldBeFalse();

        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<PrologFastOrder>(bytes, Ctx));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<PrologFastOrder>(bytes, DefaultOpts));
    }

    [Test]
    public void DecodedStringWithUtf16Declaration_DeclinesTier1AndSucceedsViaConformanceReader()
    {
        // Per XML spec, encoding declarations cannot re-decode an already-decoded string / TextReader.
        const string xml = "<?xml version=\"1.0\" encoding=\"utf-16\"?><PrologFastOrder><Id>7</Id><Name>str</Name></PrologFastOrder>";
        ReflectionFastRead.TryDeserializeChars(xml.AsSpan(), typeof(PrologFastOrder), DefaultOpts, rootInfo: null, out _).ShouldBeFalse();

        PrologFastOrder fromRefl = XmlSerializer.Deserialize<PrologFastOrder>(xml, DefaultOpts)!;
        PrologFastOrder fromCtx = XmlSerializer.Deserialize<PrologFastOrder>(xml, Ctx)!;
        fromRefl.Id.ShouldBe(7);
        fromRefl.Name.ShouldBe("str");
        fromCtx.Id.ShouldBe(7);
        fromCtx.Name.ShouldBe("str");
    }

    [Test]
    public void Utf16WireBytes_SkipTier1AndTier2_AndSucceedViaTier3AcrossAllEntryPoints()
    {
        const string xml = "<?xml version=\"1.0\" encoding=\"utf-16\"?><PrologFastOrder><Id>99</Id><Name>wide</Name></PrologFastOrder>";
        byte[] utf16LeBom = [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(xml)];

        XmlInputRouteClassifier.ClassifyUtf8ByteHeader(utf16LeBom, DefaultOpts).ShouldBe(XmlByteRouteKind.ConformanceFallback);
        Ctx.TryDeserialize(typeof(PrologFastOrder), utf16LeBom, out _).ShouldBeFalse();
        ReflectionFastRead.TryDeserializeSpan(utf16LeBom, typeof(PrologFastOrder), DefaultOpts, rootInfo: null, out _).ShouldBeFalse();

        PrologFastOrder fromSpan = XmlSerializer.Deserialize<PrologFastOrder>(utf16LeBom, DefaultOpts)!;
        PrologFastOrder fromCtx = XmlSerializer.Deserialize<PrologFastOrder>(utf16LeBom, Ctx)!;
        using var ms = new MemoryStream(utf16LeBom);
        PrologFastOrder fromStream = XmlSerializer.Deserialize<PrologFastOrder>(ms, DefaultOpts)!;

        fromSpan.Id.ShouldBe(99);
        fromSpan.Name.ShouldBe("wide");
        fromCtx.Id.ShouldBe(99);
        fromCtx.Name.ShouldBe("wide");
        fromStream.Id.ShouldBe(99);
        fromStream.Name.ShouldBe("wide");
    }
}
