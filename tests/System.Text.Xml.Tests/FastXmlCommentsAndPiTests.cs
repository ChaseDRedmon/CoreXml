using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal;
using System.Text.Xml.Serialization;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

// Issue #408: FastXmlReader accepts and skips well-formed XML comments and processing instructions
// inside element content, leaf text (joining segments), epilog, and SkipElement, while failing
// closed on every malformed comment/PI (matching CoreXmlReader / reflection parity).

public class CommentPiOrderModel
{
    public int First { get; set; }
    public string? Note { get; set; }
    public string Empty { get; set; } = "default";
    public int Last { get; set; }
}

public class CommentPiAttrModel
{
    [XmlAttribute("A")] public string A { get; set; } = "";
    public int Value { get; set; }
}

public class CommentPiTextLeaf
{
    [XmlText] public string Text { get; set; } = "";
}

public class CommentPiIntTextLeaf
{
    [XmlText] public int Value { get; set; }
}

public class CommentPiItemModel
{
    public int Id { get; set; }
    public string? Label { get; set; }
}

public class CommentPiCollectionModel
{
    public List<string> Names { get; set; } = new();
    public List<CommentPiItemModel> Items { get; set; } = new();
}

public class CommentPiNestedChild
{
    public int Code { get; set; }
    public string? Title { get; set; }
}

public class CommentPiRichModel
{
    public int Count { get; set; }
    public int? OptCount { get; set; }
    public bool Flag { get; set; }
    public DateTime When { get; set; }
    public string? Name { get; set; }
    public CommentPiNestedChild? Child { get; set; }
    public List<int> Numbers { get; set; } = new();
    public List<CommentPiItemModel> Items { get; set; } = new();
}

[XmlSerializable(typeof(CommentPiOrderModel))]
[XmlSerializable(typeof(CommentPiAttrModel))]
[XmlSerializable(typeof(CommentPiTextLeaf))]
[XmlSerializable(typeof(CommentPiIntTextLeaf))]
[XmlSerializable(typeof(CommentPiCollectionModel))]
[XmlSerializable(typeof(CommentPiNestedChild))]
[XmlSerializable(typeof(CommentPiRichModel))]
public partial class CommentPiContext : XmlSerializerContext;

public sealed class FastXmlCommentsAndPiTests
{
    private static readonly CommentPiContext Ctx = new(new XmlSerializerOptions());
    private static readonly XmlSerializerOptions ReflOptions = new();

    private static byte[] Utf8(string xml) => Encoding.UTF8.GetBytes(xml);

    private static byte[] InjectBytes(string prefix, byte[] badBytes, string suffix) =>
        Encoding.UTF8.GetBytes(prefix).Concat(badBytes).Concat(Encoding.UTF8.GetBytes(suffix)).ToArray();

    private static void AssertFastAcceptsAndMatchesReflection<T>(string xml, Action<T, T>? assertExtra = null)
    {
        byte[] bytes = Utf8(xml);
        Assert.True(Ctx.TryDeserialize(typeof(T), bytes, out object? fastObj), $"Expected fast path to accept: {xml}");
        var fast = Assert.IsType<T>(fastObj);
        var viaPublicCtx = Assert.IsType<T>(S.Deserialize(bytes, typeof(T), Ctx));
        var refl = Assert.IsType<T>(S.Deserialize(bytes, typeof(T), ReflOptions));
        assertExtra?.Invoke(fast, refl);
        assertExtra?.Invoke(viaPublicCtx, refl);
    }

    private static void AssertDeclinesAndRejectsIdentically(Type targetType, byte[] bytes)
    {
        Assert.False(Ctx.TryDeserialize(targetType, bytes, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize(bytes, targetType, Ctx));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize(bytes, targetType, ReflOptions));
    }

    // C1, U8, U8b, PI2, PI3, C9, C2b
    [Theory]
    [InlineData("<CommentPiOrderModel><!-- lead --><First>1</First><!-- mid --><?pi data?><Note>hi</Note><!-- tail --></CommentPiOrderModel>", 1, "hi", 0)]
    [InlineData("<CommentPiOrderModel><!----><First>2</First><?target?><Note>ok</Note><?target   ?><Last>9</Last><!----></CommentPiOrderModel>", 2, "ok", 9)]
    [InlineData("<CommentPiOrderModel><!--<At A=\"evil\"--><?pi <At A=\"evil\"?><First>3</First><!-- </CommentPiOrderModel> --><?pi </CommentPiOrderModel> ?><Last>4</Last></CommentPiOrderModel>", 3, null, 4)]
    [InlineData("<CommentPiOrderModel><Empty /><!-- after self-close --><?pi after?><First>5</First></CommentPiOrderModel>", 5, null, 0)]
    [InlineData("<CommentPiOrderModel><Empty xmlns=\"\" /><!-- after ns self-close --><First>6</First></CommentPiOrderModel>", 6, null, 0)]
    [InlineData("<CommentPiOrderModel><Note xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" /><!-- after nil --><First>7</First></CommentPiOrderModel>", 7, null, 0)]
    public void C1_C9_C2b_PI2_CommentsAndPisBetweenElements_AcceptedOnFastPath(string xml, int expectedFirst, string? expectedNote, int expectedLast)
    {
        AssertFastAcceptsAndMatchesReflection<CommentPiOrderModel>(xml, (fast, refl) =>
        {
            Assert.Equal(refl.First, fast.First);
            Assert.Equal(refl.Note, fast.Note);
            Assert.Equal(refl.Empty, fast.Empty);
            Assert.Equal(refl.Last, fast.Last);
            Assert.Equal(expectedFirst, fast.First);
            Assert.Equal(expectedNote, fast.Note);
            Assert.Equal(expectedLast, fast.Last);
        });
    }

    // U8 / U8b: attributed element content with comments & PIs
    [Theory]
    [InlineData("<CommentPiAttrModel A=\"v1\"><!-- c --><Value>42</Value><?pi ok?></CommentPiAttrModel>", "v1", 42)]
    [InlineData("<CommentPiAttrModel A=\"v2\"><?pi?><!----><Value>9<!-- c -->9</Value></CommentPiAttrModel>", "v2", 99)]
    public void U8_U8b_AttributedElementContent_WithCommentsAndPis_AcceptedOnFastPath(string xml, string expectedA, int expectedValue)
    {
        AssertFastAcceptsAndMatchesReflection<CommentPiAttrModel>(xml, (fast, refl) =>
        {
            Assert.Equal(refl.A, fast.A);
            Assert.Equal(refl.Value, fast.Value);
            Assert.Equal(expectedA, fast.A);
            Assert.Equal(expectedValue, fast.Value);
        });
    }

    // C13: PI with xmlns pseudo-attribute does not affect namespace state; later prefixed use still declines/rejects
    [Fact]
    public void C13_PiWithXmlnsPseudoAttributes_IsInertAndPreservesUndeclaredPrefixReject()
    {
        const string inertXml = "<CommentPiOrderModel><?pi xmlns=\"urn:evil\" xmlns:p=\"urn:p\"?><First>11</First></CommentPiOrderModel>";
        AssertFastAcceptsAndMatchesReflection<CommentPiOrderModel>(inertXml, (fast, refl) =>
        {
            Assert.Equal(refl.First, fast.First);
            Assert.Equal(11, fast.First);
        });

        const string prefixedElement = "<CommentPiOrderModel><?pi xmlns:p=\"urn:p\"?><p:First>11</p:First></CommentPiOrderModel>";
        AssertDeclinesAndRejectsIdentically(typeof(CommentPiOrderModel), Utf8(prefixedElement));

        const string prefixedAttr = "<CommentPiOrderModel><?pi xmlns:p=\"urn:p\"?><First p:x=\"1\">11</First></CommentPiOrderModel>";
        AssertDeclinesAndRejectsIdentically(typeof(CommentPiOrderModel), Utf8(prefixedAttr));
    }

    // Collection item-loop coverage
    [Fact]
    public void CollectionItemLoop_WithCommentsAndPis_AcceptedOnFastPath()
    {
        const string xml =
            "<CommentPiCollectionModel>" +
            "<!-- before wrapper -->" +
            "<Names><!-- c1 --><Item>al<!-- c -->ice</Item><?pi?><Item>b<?p?>ob</Item><!-- c2 --><Item><!-- empty --></Item></Names>" +
            "<?pi between wrappers?>" +
            "<Items><!-- c3 --><Item><Id>1</Id><!-- mid --><Label>one</Label></Item><?pi2 ok?><Item /><!-- c4 --></Items>" +
            "</CommentPiCollectionModel>";

        AssertFastAcceptsAndMatchesReflection<CommentPiCollectionModel>(xml, (fast, refl) =>
        {
            Assert.Equal(refl.Names, fast.Names);
            Assert.Equal(["alice", "bob", ""], fast.Names);
            Assert.Equal(refl.Items.Count, fast.Items.Count);
            Assert.Equal(2, fast.Items.Count);
            Assert.Equal(1, fast.Items[0].Id);
            Assert.Equal("one", fast.Items[0].Label);
            Assert.Equal(0, fast.Items[1].Id);
            Assert.Null(fast.Items[1].Label);
        });
    }

    // C12 / C21: multi-segment leaf text joining across comments, PIs, CDATA, and entity references
    [Theory]
    [InlineData("<CommentPiTextLeaf>al<!-- c -->ice</CommentPiTextLeaf>", "alice")]
    [InlineData("<CommentPiTextLeaf>al<?pi data?>ice</CommentPiTextLeaf>", "alice")]
    [InlineData("<CommentPiTextLeaf><?pi?> </CommentPiTextLeaf>", " ")]
    [InlineData("<CommentPiTextLeaf><!-- c --><?pi?><!----></CommentPiTextLeaf>", "")]
    [InlineData("<CommentPiTextLeaf>a&amp;<!-- c -->&lt;b</CommentPiTextLeaf>", "a&<b")]
    [InlineData("<CommentPiTextLeaf>a<![CDATA[x]]><!-- c --><?pi?>b</CommentPiTextLeaf>", "axb")]
    [InlineData("<CommentPiTextLeaf>a]]<!-- c -->>b</CommentPiTextLeaf>", "a]]>b")]
    [InlineData("<CommentPiTextLeaf>a<!-- ? > ?> -->b</CommentPiTextLeaf>", "ab")]
    [InlineData("<CommentPiTextLeaf>a<?pi -- --> ?>b</CommentPiTextLeaf>", "ab")]
    [InlineData("<CommentPiTextLeaf>a<?pi ??></CommentPiTextLeaf>", "a")]
    [InlineData("<CommentPiTextLeaf>a&#x1F600;<!-- c -->&#x41;b</CommentPiTextLeaf>", "a\U0001F600Ab")]
    [InlineData("<CommentPiTextLeaf><![CDATA[<!--not-comment-->]]><!--real--><![CDATA[<?not-pi?>]]></CommentPiTextLeaf>", "<!--not-comment--><?not-pi?>")]
    public void C12_C21_LeafText_JoinsSegmentsAcrossCommentsPisAndCdata(string xml, string expected)
    {
        AssertFastAcceptsAndMatchesReflection<CommentPiTextLeaf>(xml, (fast, refl) =>
        {
            Assert.Equal(refl.Text, fast.Text);
            Assert.Equal(expected, fast.Text);
        });
    }

    [Fact]
    public void LeafIntText_JoinsSegmentsAcrossCommentsAndPis_AndRejectsInvalidScalarParity()
    {
        AssertFastAcceptsAndMatchesReflection<CommentPiIntTextLeaf>("<CommentPiIntTextLeaf>4<!-- c --><?pi?>2</CommentPiIntTextLeaf>", (fast, refl) =>
        {
            Assert.Equal(refl.Value, fast.Value);
            Assert.Equal(42, fast.Value);
        });

        byte[] badScalar = Utf8("<CommentPiIntTextLeaf>4<!-- c -->x</CommentPiIntTextLeaf>");
        Assert.Throws<FormatException>(() => S.Deserialize<CommentPiIntTextLeaf>(badScalar, Ctx));
        Assert.Throws<FormatException>(() => S.Deserialize<CommentPiIntTextLeaf>(badScalar, ReflOptions));
    }

    // C5: prolog comments/PIs decline fast path (#409) and match reflection via fallback; malformed prolog rejects
    [Theory]
    [InlineData("<!-- prolog --><CommentPiOrderModel><First>12</First></CommentPiOrderModel>", 12)]
    [InlineData("<?pi prolog?><CommentPiOrderModel><First>13</First></CommentPiOrderModel>", 13)]
    [InlineData("<!-- c1 --><?pi?>  <CommentPiOrderModel><First>14</First></CommentPiOrderModel>", 14)]
    public void C5_ValidPrologCommentsAndPis_DeclineFastPathAndSucceedViaReflection(string xml, int expectedFirst)
    {
        byte[] bytes = Utf8(xml);
        Assert.False(Ctx.TryDeserialize(typeof(CommentPiOrderModel), bytes, out _));
        var viaCtx = S.Deserialize<CommentPiOrderModel>(bytes, Ctx)!;
        var viaRefl = S.Deserialize<CommentPiOrderModel>(bytes, ReflOptions)!;
        Assert.Equal(viaRefl.First, viaCtx.First);
        Assert.Equal(expectedFirst, viaCtx.First);
    }

    [Theory]
    [InlineData("<!----><CommentPiOrderModel><First>1</First></CommentPiOrderModel>")]
    [InlineData("<!-- a--b --><CommentPiOrderModel><First>1</First></CommentPiOrderModel>")]
    [InlineData("<?xml?><CommentPiOrderModel><First>1</First></CommentPiOrderModel>")]
    [InlineData("<?1bad ?><CommentPiOrderModel><First>1</First></CommentPiOrderModel>")]
    public void C5_PrologCommentsAndXmlDeclErrors_DeclineAndRejectIdentically(string xml)
    {
        byte[] bytes = Utf8(xml);
        var reader = new FastXmlReader(bytes);
        _ = reader.SkipRootOpenTag();
        Assert.True(reader.StructuralError);
        if (xml.StartsWith("<!---->", StringComparison.Ordinal))
        {
            Assert.False(Ctx.TryDeserialize(typeof(CommentPiOrderModel), bytes, out _));
            Assert.Equal(1, S.Deserialize<CommentPiOrderModel>(bytes, Ctx)!.First);
            Assert.Equal(1, S.Deserialize<CommentPiOrderModel>(bytes, ReflOptions)!.First);
            return;
        }
        AssertDeclinesAndRejectsIdentically(typeof(CommentPiOrderModel), bytes);
    }

    // C6: epilog comments/PIs accepted on fast path; malformed epilog rejected
    [Theory]
    [InlineData("<CommentPiOrderModel><First>21</First></CommentPiOrderModel><!-- epilog -->", 21)]
    [InlineData("<CommentPiOrderModel><First>22</First></CommentPiOrderModel><?pi epilog?>", 22)]
    [InlineData("<CommentPiOrderModel><First>23</First></CommentPiOrderModel>  <!----> <!-- c --> <?pi?> \n", 23)]
    public void C6_ValidEpilogCommentsAndPis_AcceptedOnFastPath(string xml, int expectedFirst)
    {
        AssertFastAcceptsAndMatchesReflection<CommentPiOrderModel>(xml, (fast, refl) =>
        {
            Assert.Equal(refl.First, fast.First);
            Assert.Equal(expectedFirst, fast.First);
        });
    }

    [Theory]
    [InlineData("<CommentPiOrderModel><First>1</First></CommentPiOrderModel><!-- a--b -->")]
    [InlineData("<CommentPiOrderModel><First>1</First></CommentPiOrderModel><!--a--->")]
    [InlineData("<CommentPiOrderModel><First>1</First></CommentPiOrderModel><!-- unclosed")]
    [InlineData("<CommentPiOrderModel><First>1</First></CommentPiOrderModel><!--->")]
    [InlineData("<CommentPiOrderModel><First>1</First></CommentPiOrderModel><? ?>")]
    [InlineData("<CommentPiOrderModel><First>1</First></CommentPiOrderModel><?xml version=\"1.0\"?>")]
    [InlineData("<CommentPiOrderModel><First>1</First></CommentPiOrderModel><?XML ?>")]
    [InlineData("<CommentPiOrderModel><First>1</First></CommentPiOrderModel><?1bad ?>")]
    [InlineData("<CommentPiOrderModel><First>1</First></CommentPiOrderModel><?a:b ?>")]
    [InlineData("<CommentPiOrderModel><First>1</First></CommentPiOrderModel><?pi?x?>")]
    [InlineData("<CommentPiOrderModel><First>1</First></CommentPiOrderModel><?pi unclosed")]
    [InlineData("<CommentPiOrderModel><First>1</First></CommentPiOrderModel><![CDATA[x]]>")]
    [InlineData("<CommentPiOrderModel><First>1</First></CommentPiOrderModel><Extra/>")]
    public void C6_MalformedEpilog_DeclinesAndRejectsIdentically(string xml) =>
        AssertDeclinesAndRejectsIdentically(typeof(CommentPiOrderModel), Utf8(xml));

    // Malformed comment & PI rejection matrix across NextTag, ReadText, and Collection loop:
    // C2 (-- in comment), C14 (straddling --->), C3/C10 (unterminated / <!--->),
    // C4a (empty PI target), C4b/c (xml target in body), C19 (invalid PI target), missing space, illegal chars
    public static IEnumerable<object[]> MalformedCommentAndPiFragments() =>
    [
        ["<!-- a--b -->"],               // C2
        ["<!--a--->"],                   // C14
        ["<!----->"],                    // C14 variant
        ["<!-- -- -->"],                 // C2 whitespace around --
        ["<!-- unterminated"],           // C3
        ["<!-->"],                       // C10 short comment
        ["<!--->"],                      // C10
        ["<? ?>"],                       // C4a
        ["<??>"],                        // C4a
        ["<?xml?>"],                     // C4b
        ["<?XML ?>"],                    // C4c
        ["<?XML foo?>"],                 // C4c
        ["<?xMl version=\"1.0\"?>"],     // C4c
        ["<?:bad?>"],                    // C19 leading colon
        ["<?1bad ?>"],                   // C19
        ["<?1bad?>"],                    // C19 no space
        ["<?a:b ?>"],                    // C19 colon in PI target
        ["<?a:b?>"],                     // C19 colon without body
        ["<?-bad ?>"],                   // C19
        ["<?\u0300 data?>"],             // C19 combining mark at start of target
        ["<?pi?x?>"],                    // missing whitespace after target
        ["<?pi\0?>"],                    // NUL in PI target
        ["<?pi \0?>"],                   // NUL in PI body
        ["<?pi unterminated"],           // unterminated PI
        ["<?pi ?"],                      // truncated PI terminator
        ["<!-- a\u0001b -->"],           // C0 control in comment
        ["<?pi a\u0001b?>"],             // C0 control in PI
        ["<!-- \uFFFE -->"],             // non-char U+FFFE in comment
        ["<?pi \uFFFF?>"],               // non-char U+FFFF in PI
    ];

    [Theory]
    [MemberData(nameof(MalformedCommentAndPiFragments))]
    public void MalformedCommentsAndPis_InNextTag_DeclineAndRejectIdentically(string badMarkup)
    {
        string xml = $"<CommentPiOrderModel>{badMarkup}<First>1</First></CommentPiOrderModel>";
        AssertDeclinesAndRejectsIdentically(typeof(CommentPiOrderModel), Utf8(xml));
    }

    [Theory]
    [MemberData(nameof(MalformedCommentAndPiFragments))]
    public void MalformedCommentsAndPis_InReadText_DeclineAndRejectIdentically(string badMarkup)
    {
        string xml = $"<CommentPiTextLeaf>before{badMarkup}after</CommentPiTextLeaf>";
        AssertDeclinesAndRejectsIdentically(typeof(CommentPiTextLeaf), Utf8(xml));
    }

    [Theory]
    [MemberData(nameof(MalformedCommentAndPiFragments))]
    public void MalformedCommentsAndPis_InCollectionLoop_DeclineAndRejectIdentically(string badMarkup)
    {
        string xml = $"<CommentPiCollectionModel><Names><Item>a</Item>{badMarkup}<Item>b</Item></Names></CommentPiCollectionModel>";
        AssertDeclinesAndRejectsIdentically(typeof(CommentPiCollectionModel), Utf8(xml));
    }

    [Theory]
    [InlineData("<CommentPiTextLeaf>a]]>b<!-- c --></CommentPiTextLeaf>")]
    [InlineData("<CommentPiTextLeaf>a<!-- c -->b]]>d</CommentPiTextLeaf>")]
    [InlineData("<CommentPiTextLeaf>a<!-- c --><![CDATA[\u0001]]></CommentPiTextLeaf>")]
    [InlineData("<CommentPiTextLeaf>a&<!-- c -->amp;b</CommentPiTextLeaf>")]
    public void ReadText_WithCommentsAndOtherViolations_DeclinesAndRejectsIdentically(string xml) =>
        AssertDeclinesAndRejectsIdentically(typeof(CommentPiTextLeaf), Utf8(xml));

    [Fact]
    public void InvalidUtf8InCommentsAndPis_DeclinesAndRejectsAcrossAllPositions()
    {
        byte[][] invalidSeqs =
        [
            [0xFF],
            [0xC3, 0x28],
            [0xED, 0xA0, 0x80],
            [0xEF, 0xBF, 0xBE], // U+FFFE
            [0xEF, 0xBF, 0xBF], // U+FFFF
            [0x00],             // NUL
        ];

        foreach (byte[] bad in invalidSeqs)
        {
            // NextTag comment & PI
            AssertDeclinesAndRejectsIdentically(typeof(CommentPiOrderModel),
                InjectBytes("<CommentPiOrderModel><!-- ", bad, " --><First>1</First></CommentPiOrderModel>"));
            AssertDeclinesAndRejectsIdentically(typeof(CommentPiOrderModel),
                InjectBytes("<CommentPiOrderModel><?pi ", bad, "?><First>1</First></CommentPiOrderModel>"));

            // ReadText comment & PI
            AssertDeclinesAndRejectsIdentically(typeof(CommentPiTextLeaf),
                InjectBytes("<CommentPiTextLeaf>a<!-- ", bad, " -->b</CommentPiTextLeaf>"));
            AssertDeclinesAndRejectsIdentically(typeof(CommentPiTextLeaf),
                InjectBytes("<CommentPiTextLeaf>a<?pi ", bad, "?>b</CommentPiTextLeaf>"));

            // Epilog comment & PI
            AssertDeclinesAndRejectsIdentically(typeof(CommentPiOrderModel),
                InjectBytes("<CommentPiOrderModel><First>1</First></CommentPiOrderModel><!-- ", bad, " -->"));
            AssertDeclinesAndRejectsIdentically(typeof(CommentPiOrderModel),
                InjectBytes("<CommentPiOrderModel><First>1</First></CommentPiOrderModel><?pi ", bad, "?>"));

            // SkipElement comment & PI
            AssertSkipElementStructuralError(InjectBytes("<Root><Skip><!-- ", bad, " --></Skip></Root>"));
            AssertSkipElementStructuralError(InjectBytes("<Root><Skip><?pi ", bad, "?></Skip></Root>"));
        }
    }

    [Theory]
    [MemberData(nameof(MalformedCommentAndPiFragments))]
    public void SkipElement_ValidatesCommentsAndPisWithSameFailClosedRules(string badMarkup)
    {
        byte[] bytes = Utf8($"<Root><Skip>{badMarkup}</Skip></Root>");
        AssertSkipElementStructuralError(bytes);
    }

    [Fact]
    public void SkipElement_ValidCommentsAndPis_SucceedsWithoutStructuralError()
    {
        byte[] bytes = Utf8("<Root><Skip><!----><!-- ok --><?pi?><?pi a=\"b\"?></Skip><After>7</After></Root>");
        var r = new FastXmlReader(bytes);
        _ = r.SkipRootOpenTag();
        Assert.True(r.NextTag(out var skip));
        Assert.True(FastXmlReader.IsName(skip, "Skip"));
        r.SkipElement();
        Assert.False(r.StructuralError);
        Assert.True(r.NextTag(out var after));
        Assert.True(FastXmlReader.IsName(after, "After"));
        Assert.Equal("7", r.ReadText());
        Assert.False(r.NextTag(out var rootClose));
        Assert.True(FastXmlReader.IsName(rootClose, "Root"));
        Assert.False(r.StructuralError);
        Assert.True(r.AtDocumentEnd());
    }

    private static void AssertSkipElementStructuralError(byte[] bytes)
    {
        var r = new FastXmlReader(bytes);
        _ = r.SkipRootOpenTag();
        Assert.True(r.NextTag(out _));
        r.SkipElement();
        Assert.True(r.StructuralError);
    }

    // --- Gate 2 Adversarial Differential Probes ---

    [Fact]
    public void RichModel_SelfClosing_NestedElements_AndScalarWhitespaceWithCommentsPis_MatchReflection()
    {
        const string xml =
            "<CommentPiRichModel>" +
            "<!-- lead -->" +
            "<Child/><!-- after self-closing child --><?pi c?>" +
            "<Count><!-- c --> 42 <?pi?></Count>" +
            "<?pi2?>" +
            "<OptCount><!-- c --> -7 <?pi?></OptCount>" +
            "<Flag><!-- c --> true <?pi?></Flag>" +
            "<When><!-- c --> 2026-01-01T12:30:00Z <?pi?></When>" +
            "<Name>a<!-- c -->b<?pi x?>c</Name>" +
            "<Numbers><!-- c1 --><Item><!-- c --> 10 <?pi?></Item><?pi?><Item>2<!-- c -->0</Item><!-- c2 --></Numbers>" +
            "<Items><!-- c3 --><Item><!-- a --><Id>5</Id><?p?><Label><!-- c --></Label></Item><?p2?><Item/><!-- c4 --></Items>" +
            "</CommentPiRichModel><!-- epilog -->";

        AssertFastAcceptsAndMatchesReflection<CommentPiRichModel>(xml, (fast, refl) =>
        {
            Assert.NotNull(fast.Child);
            Assert.NotNull(refl.Child);
            Assert.Equal(refl.Child!.Code, fast.Child!.Code);
            Assert.Equal(refl.Child.Title, fast.Child.Title);
            Assert.Equal(42, fast.Count);
            Assert.Equal(refl.Count, fast.Count);
            Assert.Equal(-7, fast.OptCount);
            Assert.Equal(refl.OptCount, fast.OptCount);
            Assert.True(fast.Flag);
            Assert.Equal(refl.Flag, fast.Flag);
            Assert.Equal(new DateTime(2026, 1, 1, 12, 30, 0, DateTimeKind.Utc), fast.When.ToUniversalTime());
            Assert.Equal(refl.When, fast.When);
            Assert.Equal("abc", fast.Name);
            Assert.Equal(refl.Name, fast.Name);
            Assert.Equal([10, 20], fast.Numbers);
            Assert.Equal(refl.Numbers, fast.Numbers);
            Assert.Equal(2, fast.Items.Count);
            Assert.Equal(refl.Items.Count, fast.Items.Count);
            Assert.Equal(5, fast.Items[0].Id);
            Assert.Equal("", fast.Items[0].Label);
            Assert.Equal(refl.Items[0].Label, fast.Items[0].Label);
            Assert.Equal(0, fast.Items[1].Id);
            Assert.Null(fast.Items[1].Label);
        });
    }

    [Fact]
    public void EmptyAndSelfClosingElements_WithCommentsAndPis_MatchReflection()
    {
        // <Name><!-- c --></Name> -> "" vs <Name/><!-- c --> -> "" vs nil + comment -> null
        const string nameWithComment = "<CommentPiRichModel><Name><!-- c --></Name><Count>1</Count></CommentPiRichModel>";
        AssertFastAcceptsAndMatchesReflection<CommentPiRichModel>(nameWithComment, (fast, refl) =>
        {
            Assert.Equal("", fast.Name);
            Assert.Equal(refl.Name, fast.Name);
            Assert.Equal(1, fast.Count);
        });

        const string selfClosingNameBeforeComment = "<CommentPiRichModel><Name/><!-- c --><Count>2</Count></CommentPiRichModel>";
        AssertFastAcceptsAndMatchesReflection<CommentPiRichModel>(selfClosingNameBeforeComment, (fast, refl) =>
        {
            Assert.Equal("", fast.Name);
            Assert.Equal(refl.Name, fast.Name);
            Assert.Equal(2, fast.Count);
        });

        // Empty nested object and empty collections containing only comments/PIs or self-closing before comments
        const string emptyNestedAndCollections =
            "<CommentPiRichModel>" +
            "<Child><!-- only comment --><?only pi?></Child><?pi?>" +
            "<Numbers><!-- empty --></Numbers><!-- after numbers -->" +
            "<Items/><?after empty items?>" +
            "</CommentPiRichModel>";
        AssertFastAcceptsAndMatchesReflection<CommentPiRichModel>(emptyNestedAndCollections, (fast, refl) =>
        {
            Assert.NotNull(fast.Child);
            Assert.Equal(refl.Child is not null, fast.Child is not null);
            Assert.Empty(fast.Numbers);
            Assert.Equal(refl.Numbers, fast.Numbers);
            Assert.Empty(fast.Items);
            Assert.Equal(refl.Items.Count, fast.Items.Count);
        });

        // xsi:nil with comments inside declines cleanly and matches reflection (null)
        const string nilWithComment =
            "<CommentPiRichModel>" +
            "<Name xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><!-- c --></Name>" +
            "<OptCount xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><!-- c --> <?pi?> </OptCount>" +
            "</CommentPiRichModel>";
        byte[] nilBytes = Utf8(nilWithComment);
        var viaCtx = S.Deserialize<CommentPiRichModel>(nilBytes, Ctx)!;
        var viaRefl = S.Deserialize<CommentPiRichModel>(nilBytes, ReflOptions)!;
        Assert.Null(viaCtx.Name);
        Assert.Null(viaRefl.Name);
        Assert.Null(viaCtx.OptCount);
        Assert.Null(viaRefl.OptCount);
    }

    [Theory]
    [InlineData("<CommentPiRichModel><Count><!-- c --></Count></CommentPiRichModel>")]
    [InlineData("<CommentPiRichModel><Count>4 <!-- c --> 2</Count></CommentPiRichModel>")]
    [InlineData("<CommentPiRichModel><OptCount><!-- c --></OptCount></CommentPiRichModel>")]
    [InlineData("<CommentPiRichModel><OptCount>  <!-- c -->  </OptCount></CommentPiRichModel>")]
    [InlineData("<CommentPiRichModel><Flag><!-- c --></Flag></CommentPiRichModel>")]
    [InlineData("<CommentPiRichModel><When><!-- c --></When></CommentPiRichModel>")]
    public void EmptyOrBrokenScalarsWithComments_ThrowFormatExceptionIdentically(string xml)
    {
        byte[] bytes = Utf8(xml);
        Assert.Throws<FormatException>(() => S.Deserialize<CommentPiRichModel>(bytes, Ctx));
        Assert.Throws<FormatException>(() => S.Deserialize<CommentPiRichModel>(bytes, ReflOptions));
    }

    [Theory]
    [InlineData("<CommentPiTextLeaf>]]<!-- c -->></CommentPiTextLeaf>", "]]>")]
    [InlineData("<CommentPiTextLeaf>]]<?pi?>></CommentPiTextLeaf>", "]]>")]
    [InlineData("<CommentPiTextLeaf>a]]<!-- c -->>b</CommentPiTextLeaf>", "a]]>b")]
    [InlineData("<CommentPiTextLeaf>a]<!-- c -->]>b</CommentPiTextLeaf>", "a]]>b")]
    [InlineData("<CommentPiTextLeaf>]]<!-- c -->><!-- d -->]]<?pi?>></CommentPiTextLeaf>", "]]>]]>")]
    [InlineData("<CommentPiTextLeaf>a\r\n<!-- c -->b\r<?pi?>c</CommentPiTextLeaf>", "a\nb\nc")]
    [InlineData("<CommentPiTextLeaf>a\r<!-- c -->\nb</CommentPiTextLeaf>", "a\n\nb")]
    [InlineData("<CommentPiTextLeaf>a<?xml-stylesheet href=\"x\"?>b</CommentPiTextLeaf>", "ab")]
    [InlineData("<CommentPiTextLeaf>a<!-- ]]> -->b<?pi ]]>?>c</CommentPiTextLeaf>", "abc")]
    [InlineData("<CommentPiTextLeaf>a<!-- &bad; <tag/> -->b<?pi &bad; <tag/>?>c</CommentPiTextLeaf>", "abc")]
    public void SplitCdataEndAndEdgeCases_ValidXml10_AcceptedOnFastPathAndMatchesReflection(string xml, string expected)
    {
        AssertFastAcceptsAndMatchesReflection<CommentPiTextLeaf>(xml, (fast, refl) =>
        {
            Assert.Equal(refl.Text, fast.Text);
            Assert.Equal(expected, fast.Text);
        });
    }

    [Theory]
    [InlineData("<CommentPiTextLeaf>]]><!-- c --></CommentPiTextLeaf>")]
    [InlineData("<CommentPiTextLeaf><!-- c -->]]></CommentPiTextLeaf>")]
    [InlineData("<CommentPiTextLeaf>]]<!-- c -->>]]>x</CommentPiTextLeaf>")]
    [InlineData("<CommentPiTextLeaf>a<![CDATA[ok]]>b]]>c<!-- d --></CommentPiTextLeaf>")]
    [InlineData("<CommentPiRichModel><Name>a]]>b<!-- c --></Name></CommentPiRichModel>")]
    public void LiteralCdataEndWithComments_RejectsWithXmlProcessingException(string xml)
    {
        byte[] bytes = Utf8(xml);
        Type targetType = xml.Contains("CommentPiRichModel", StringComparison.Ordinal)
            ? typeof(CommentPiRichModel)
            : typeof(CommentPiTextLeaf);
        AssertDeclinesAndRejectsIdentically(targetType, bytes);
    }

    [Theory]
    [InlineData("<CommentPiOrderModel><First>1</First></CommentPiOrderModel><!-- epilog --><extra/>")]
    [InlineData("<CommentPiOrderModel><First>1</First></CommentPiOrderModel><!-- epilog -->garbage")]
    [InlineData("<CommentPiOrderModel><First>1</First></CommentPiOrderModel><?pi ok?><extra/>")]
    [InlineData("<CommentPiOrderModel><First>1</First></CommentPiOrderModel><?pi ok?>garbage")]
    [InlineData("<CommentPiOrderModel><First>1</First></CommentPiOrderModel><!-- epilog --><")]
    [InlineData("<?xml version=\"1.0\"?><?XML bad?><CommentPiOrderModel><First>1</First></CommentPiOrderModel>")]
    [InlineData("<!-- prolog --><!-- bad--c --><CommentPiOrderModel><First>1</First></CommentPiOrderModel>")]
    public void EpilogAndPrologCommentsFollowedByTrailingOrBadMarkup_RejectWithXmlProcessingException(string xml) =>
        AssertDeclinesAndRejectsIdentically(typeof(CommentPiOrderModel), Utf8(xml));

    [Fact]
    public void NonAsciiPiTargets_FourthVsFifthEdition_MatchReflectionAcrossAllPositions()
    {
        var fourthOpts = new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth };
        var fifthOpts = new XmlSerializerOptions { XmlEdition = Xml10Edition.Fifth };
        var fourthCtx = new CommentPiContext(fourthOpts);
        var fifthCtx = new CommentPiContext(fifthOpts);

        // U+0141 (Latin Capital L with stroke) is a valid XML 1.0 Fourth Edition NCNameStartChar
        // U+0300 (Combining grave accent) is a valid Fourth Edition NCNameChar (non-start)
        foreach (string pi in new[] { "<?\u0141 data?>", "<?a\u0300 data?>", "<?\u0141?>" })
        {
            foreach (string xml in new[]
            {
                $"<CommentPiOrderModel>{pi}<First>9</First></CommentPiOrderModel>",
                $"<CommentPiOrderModel><First>9</First></CommentPiOrderModel>{pi}",
            })
            {
                byte[] bytes = Utf8(xml);
                Assert.True(fourthCtx.TryDeserialize(typeof(CommentPiOrderModel), bytes, out object? f4), $"Expected 4e fast accept: {xml}");
                Assert.True(fifthCtx.TryDeserialize(typeof(CommentPiOrderModel), bytes, out object? f5), $"Expected 5e fast accept: {xml}");
                Assert.Equal(9, Assert.IsType<CommentPiOrderModel>(f4).First);
                Assert.Equal(9, Assert.IsType<CommentPiOrderModel>(f5).First);
                Assert.Equal(9, S.Deserialize<CommentPiOrderModel>(bytes, fourthOpts)!.First);
                Assert.Equal(9, S.Deserialize<CommentPiOrderModel>(bytes, fifthOpts)!.First);
            }

            byte[] textBytes = Utf8($"<CommentPiTextLeaf>a{pi}b</CommentPiTextLeaf>");
            Assert.True(fourthCtx.TryDeserialize(typeof(CommentPiTextLeaf), textBytes, out object? t4));
            Assert.True(fifthCtx.TryDeserialize(typeof(CommentPiTextLeaf), textBytes, out object? t5));
            Assert.Equal("ab", Assert.IsType<CommentPiTextLeaf>(t4).Text);
            Assert.Equal("ab", Assert.IsType<CommentPiTextLeaf>(t5).Text);

            var skipReader = new FastXmlReader(Utf8($"<Root><Skip>{pi}</Skip><After>1</After></Root>"));
            _ = skipReader.SkipRootOpenTag();
            Assert.True(skipReader.NextTag(out _));
            skipReader.SkipElement();
            Assert.False(skipReader.StructuralError);
        }

        // U+037F (Greek Capital Letter Yot) is Fifth-Edition-only (invalid in Fourth Edition, valid in Fifth Edition)
        foreach (string fifthPi in new[] { "<?\u037F data?>", "<?a\u037F data?>" })
        {
            foreach (string xml in new[]
            {
                $"<CommentPiOrderModel>{fifthPi}<First>9</First></CommentPiOrderModel>",
                $"<CommentPiOrderModel><First>9</First></CommentPiOrderModel>{fifthPi}",
            })
            {
                byte[] bytes = Utf8(xml);
                // FastXmlReader uses Fourth Edition NCName checks (fail-closed), so it declines cleanly:
                Assert.False(fourthCtx.TryDeserialize(typeof(CommentPiOrderModel), bytes, out _));
                Assert.False(fifthCtx.TryDeserialize(typeof(CommentPiOrderModel), bytes, out _));

                // Under Fifth Edition, fallback reflection accepts; under Fourth Edition, fallback reflection rejects:
                Assert.Equal(9, S.Deserialize<CommentPiOrderModel>(bytes, fifthCtx)!.First);
                Assert.Equal(9, S.Deserialize<CommentPiOrderModel>(bytes, fifthOpts)!.First);
                Assert.Throws<XmlProcessingException>(() => S.Deserialize<CommentPiOrderModel>(bytes, fourthCtx));
                Assert.Throws<XmlProcessingException>(() => S.Deserialize<CommentPiOrderModel>(bytes, fourthOpts));
            }

            byte[] textBytes = Utf8($"<CommentPiTextLeaf>a{fifthPi}b</CommentPiTextLeaf>");
            Assert.False(fourthCtx.TryDeserialize(typeof(CommentPiTextLeaf), textBytes, out _));
            Assert.False(fifthCtx.TryDeserialize(typeof(CommentPiTextLeaf), textBytes, out _));
            Assert.Equal("ab", S.Deserialize<CommentPiTextLeaf>(textBytes, fifthCtx)!.Text);
            Assert.Equal("ab", S.Deserialize<CommentPiTextLeaf>(textBytes, fifthOpts)!.Text);
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<CommentPiTextLeaf>(textBytes, fourthCtx));
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<CommentPiTextLeaf>(textBytes, fourthOpts));

            AssertSkipElementStructuralError(Utf8($"<Root><Skip>{fifthPi}</Skip></Root>"));
        }
    }

    [Fact]
    public void ParallelAndManySegmentStress_CommentsAndPis_DeterministicAndBounded()
    {
        var sb = new StringBuilder("<CommentPiTextLeaf>");
        var expected = new StringBuilder();
        for (int i = 0; i < 200; i++)
        {
            sb.Append('x').Append(i).Append("<!-- c").Append(i).Append(" --><?pi ").Append(i).Append("?>");
            expected.Append('x').Append(i);
        }
        sb.Append("</CommentPiTextLeaf>");
        byte[] manySegBytes = Utf8(sb.ToString());
        string expectedStr = expected.ToString();

        byte[] invalidBytes = Utf8("<CommentPiTextLeaf>a<!-- b--c -->d</CommentPiTextLeaf>");
        byte[] orderBytes = Utf8("<CommentPiOrderModel><!-- a --><First>77</First><?pi?><Note>n</Note></CommentPiOrderModel><!-- z -->");

        System.Threading.Tasks.Parallel.For(0, 64, i =>
        {
            if (i % 3 == 0)
            {
                Assert.True(Ctx.TryDeserialize(typeof(CommentPiTextLeaf), manySegBytes, out object? obj));
                Assert.Equal(expectedStr, Assert.IsType<CommentPiTextLeaf>(obj).Text);
            }
            else if (i % 3 == 1)
            {
                Assert.True(Ctx.TryDeserialize(typeof(CommentPiOrderModel), orderBytes, out object? obj));
                var m = Assert.IsType<CommentPiOrderModel>(obj);
                Assert.Equal(77, m.First);
                Assert.Equal("n", m.Note);
            }
            else
            {
                Assert.False(Ctx.TryDeserialize(typeof(CommentPiTextLeaf), invalidBytes, out _));
                Assert.Throws<XmlProcessingException>(() => S.Deserialize<CommentPiTextLeaf>(invalidBytes, Ctx));
            }
        });
    }
}
