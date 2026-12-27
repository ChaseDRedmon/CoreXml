using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using CoreXml;
using CoreXml.Internal;
using CoreXml.Serialization;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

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
        Ctx.TryDeserialize(typeof(T), bytes, out object? fastObj).ShouldBeTrue($"Expected fast path to accept: {xml}");
        var fast = fastObj.ShouldBeOfType<T>();
        var viaPublicCtx = S.Deserialize(bytes, typeof(T), Ctx).ShouldBeOfType<T>();
        var refl = S.Deserialize(bytes, typeof(T), ReflOptions).ShouldBeOfType<T>();
        assertExtra?.Invoke(fast, refl);
        assertExtra?.Invoke(viaPublicCtx, refl);
    }

    private static void AssertDeclinesAndRejectsIdentically(Type targetType, byte[] bytes)
    {
        Ctx.TryDeserialize(targetType, bytes, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(bytes, targetType, Ctx));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(bytes, targetType, ReflOptions));
    }
    [TestCase("<CommentPiOrderModel><!-- lead --><First>1</First><!-- mid --><?pi data?><Note>hi</Note><!-- tail --></CommentPiOrderModel>",1,"hi",0)]
    [TestCase("<CommentPiOrderModel><!----><First>2</First><?target?><Note>ok</Note><?target   ?><Last>9</Last><!----></CommentPiOrderModel>",2,"ok",9)]
    [TestCase("<CommentPiOrderModel><!--<At A=\"evil\"--><?pi <At A=\"evil\"?><First>3</First><!-- </CommentPiOrderModel> --><?pi </CommentPiOrderModel> ?><Last>4</Last></CommentPiOrderModel>",3,null,4)]
    [TestCase("<CommentPiOrderModel><Empty /><!-- after self-close --><?pi after?><First>5</First></CommentPiOrderModel>",5,null,0)]
    [TestCase("<CommentPiOrderModel><Empty xmlns=\"\" /><!-- after ns self-close --><First>6</First></CommentPiOrderModel>",6,null,0)]
    [TestCase("<CommentPiOrderModel><Note xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" /><!-- after nil --><First>7</First></CommentPiOrderModel>",7,null,0)]
    public void C1_C9_C2b_PI2_CommentsAndPisBetweenElements_AcceptedOnFastPath(string xml, int expectedFirst, string? expectedNote, int expectedLast)
    {
        AssertFastAcceptsAndMatchesReflection<CommentPiOrderModel>(xml, (fast, refl) =>
        {
            fast.First.ShouldBe(refl.First);
            fast.Note.ShouldBe(refl.Note);
            fast.Empty.ShouldBe(refl.Empty);
            fast.Last.ShouldBe(refl.Last);
            fast.First.ShouldBe(expectedFirst);
            fast.Note.ShouldBe(expectedNote);
            fast.Last.ShouldBe(expectedLast);
        });
    }
    [TestCase("<CommentPiAttrModel A=\"v1\"><!-- c --><Value>42</Value><?pi ok?></CommentPiAttrModel>","v1",42)]
    [TestCase("<CommentPiAttrModel A=\"v2\"><?pi?><!----><Value>9<!-- c -->9</Value></CommentPiAttrModel>","v2",99)]
    public void U8_U8b_AttributedElementContent_WithCommentsAndPis_AcceptedOnFastPath(string xml, string expectedA, int expectedValue)
    {
        AssertFastAcceptsAndMatchesReflection<CommentPiAttrModel>(xml, (fast, refl) =>
        {
            fast.A.ShouldBe(refl.A);
            fast.Value.ShouldBe(refl.Value);
            fast.A.ShouldBe(expectedA);
            fast.Value.ShouldBe(expectedValue);
        });
    }

    // C13: PI with xmlns pseudo-attribute does not affect namespace state; later prefixed use still declines/rejects
    [Test]
    public void C13_PiWithXmlnsPseudoAttributes_IsInertAndPreservesUndeclaredPrefixReject()
    {
        const string inertXml = "<CommentPiOrderModel><?pi xmlns=\"urn:evil\" xmlns:p=\"urn:p\"?><First>11</First></CommentPiOrderModel>";
        AssertFastAcceptsAndMatchesReflection<CommentPiOrderModel>(inertXml, (fast, refl) =>
        {
            fast.First.ShouldBe(refl.First);
            fast.First.ShouldBe(11);
        });

        const string prefixedElement = "<CommentPiOrderModel><?pi xmlns:p=\"urn:p\"?><p:First>11</p:First></CommentPiOrderModel>";
        AssertDeclinesAndRejectsIdentically(typeof(CommentPiOrderModel), Utf8(prefixedElement));

        const string prefixedAttr = "<CommentPiOrderModel><?pi xmlns:p=\"urn:p\"?><First p:x=\"1\">11</First></CommentPiOrderModel>";
        AssertDeclinesAndRejectsIdentically(typeof(CommentPiOrderModel), Utf8(prefixedAttr));
    }

    // Collection item-loop coverage
    [Test]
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
            fast.Names.ShouldBe(refl.Names);
            fast.Names.ShouldBe(["alice", "bob", ""]);
            fast.Items.Count.ShouldBe(refl.Items.Count);
            fast.Items.Count.ShouldBe(2);
            fast.Items[0].Id.ShouldBe(1);
            fast.Items[0].Label.ShouldBe("one");
            fast.Items[1].Id.ShouldBe(0);
            fast.Items[1].Label.ShouldBeNull();
        });
    }
    [TestCase("<CommentPiTextLeaf>al<!-- c -->ice</CommentPiTextLeaf>","alice")]
    [TestCase("<CommentPiTextLeaf>al<?pi data?>ice</CommentPiTextLeaf>","alice")]
    [TestCase("<CommentPiTextLeaf><?pi?> </CommentPiTextLeaf>"," ")]
    [TestCase("<CommentPiTextLeaf><!-- c --><?pi?><!----></CommentPiTextLeaf>","")]
    [TestCase("<CommentPiTextLeaf>a&amp;<!-- c -->&lt;b</CommentPiTextLeaf>","a&<b")]
    [TestCase("<CommentPiTextLeaf>a<![CDATA[x]]><!-- c --><?pi?>b</CommentPiTextLeaf>","axb")]
    [TestCase("<CommentPiTextLeaf>a]]<!-- c -->>b</CommentPiTextLeaf>","a]]>b")]
    [TestCase("<CommentPiTextLeaf>a<!-- ? > ?> -->b</CommentPiTextLeaf>","ab")]
    [TestCase("<CommentPiTextLeaf>a<?pi -- --> ?>b</CommentPiTextLeaf>","ab")]
    [TestCase("<CommentPiTextLeaf>a<?pi ??></CommentPiTextLeaf>","a")]
    [TestCase("<CommentPiTextLeaf>a&#x1F600;<!-- c -->&#x41;b</CommentPiTextLeaf>","a\U0001F600Ab")]
    [TestCase("<CommentPiTextLeaf><![CDATA[<!--not-comment-->]]><!--real--><![CDATA[<?not-pi?>]]></CommentPiTextLeaf>","<!--not-comment--><?not-pi?>")]
    public void C12_C21_LeafText_JoinsSegmentsAcrossCommentsPisAndCdata(string xml, string expected)
    {
        AssertFastAcceptsAndMatchesReflection<CommentPiTextLeaf>(xml, (fast, refl) =>
        {
            fast.Text.ShouldBe(refl.Text);
            fast.Text.ShouldBe(expected);
        });
    }

    [Test]
    public void LeafIntText_JoinsSegmentsAcrossCommentsAndPis_AndRejectsInvalidScalarParity()
    {
        AssertFastAcceptsAndMatchesReflection<CommentPiIntTextLeaf>("<CommentPiIntTextLeaf>4<!-- c --><?pi?>2</CommentPiIntTextLeaf>", (fast, refl) =>
        {
            fast.Value.ShouldBe(refl.Value);
            fast.Value.ShouldBe(42);
        });

        byte[] badScalar = Utf8("<CommentPiIntTextLeaf>4<!-- c -->x</CommentPiIntTextLeaf>");
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize<CommentPiIntTextLeaf>(badScalar, Ctx));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize<CommentPiIntTextLeaf>(badScalar, ReflOptions));
    }
    [TestCase("<!-- prolog --><CommentPiOrderModel><First>12</First></CommentPiOrderModel>",12)]
    [TestCase("<?pi prolog?><CommentPiOrderModel><First>13</First></CommentPiOrderModel>",13)]
    [TestCase("<!-- c1 --><?pi?>  <CommentPiOrderModel><First>14</First></CommentPiOrderModel>",14)]
    public void C5_ValidPrologCommentsAndPis_DeclineFastPathAndSucceedViaReflection(string xml, int expectedFirst)
    {
        byte[] bytes = Utf8(xml);
        Ctx.TryDeserialize(typeof(CommentPiOrderModel), bytes, out _).ShouldBeFalse();
        var viaCtx = S.Deserialize<CommentPiOrderModel>(bytes, Ctx)!;
        var viaRefl = S.Deserialize<CommentPiOrderModel>(bytes, ReflOptions)!;
        viaCtx.First.ShouldBe(viaRefl.First);
        viaCtx.First.ShouldBe(expectedFirst);
    }
    [TestCase("<!----><CommentPiOrderModel><First>1</First></CommentPiOrderModel>")]
    [TestCase("<!-- a--b --><CommentPiOrderModel><First>1</First></CommentPiOrderModel>")]
    [TestCase("<?xml?><CommentPiOrderModel><First>1</First></CommentPiOrderModel>")]
    [TestCase("<?1bad ?><CommentPiOrderModel><First>1</First></CommentPiOrderModel>")]
    public void C5_PrologCommentsAndXmlDeclErrors_DeclineAndRejectIdentically(string xml)
    {
        byte[] bytes = Utf8(xml);
        var reader = new FastXmlReader(bytes);
        _ = reader.SkipRootOpenTag();
        reader.StructuralError.ShouldBeTrue();
        if (xml.StartsWith("<!---->", StringComparison.Ordinal))
        {
            Ctx.TryDeserialize(typeof(CommentPiOrderModel), bytes, out _).ShouldBeFalse();
            S.Deserialize<CommentPiOrderModel>(bytes, Ctx)!.First.ShouldBe(1);
            S.Deserialize<CommentPiOrderModel>(bytes, ReflOptions)!.First.ShouldBe(1);
            return;
        }
        AssertDeclinesAndRejectsIdentically(typeof(CommentPiOrderModel), bytes);
    }
    [TestCase("<CommentPiOrderModel><First>21</First></CommentPiOrderModel><!-- epilog -->",21)]
    [TestCase("<CommentPiOrderModel><First>22</First></CommentPiOrderModel><?pi epilog?>",22)]
    [TestCase("<CommentPiOrderModel><First>23</First></CommentPiOrderModel>  <!----> <!-- c --> <?pi?> \n",23)]
    public void C6_ValidEpilogCommentsAndPis_AcceptedOnFastPath(string xml, int expectedFirst)
    {
        AssertFastAcceptsAndMatchesReflection<CommentPiOrderModel>(xml, (fast, refl) =>
        {
            fast.First.ShouldBe(refl.First);
            fast.First.ShouldBe(expectedFirst);
        });
    }
    [TestCase("<CommentPiOrderModel><First>1</First></CommentPiOrderModel><!-- a--b -->")]
    [TestCase("<CommentPiOrderModel><First>1</First></CommentPiOrderModel><!--a--->")]
    [TestCase("<CommentPiOrderModel><First>1</First></CommentPiOrderModel><!-- unclosed")]
    [TestCase("<CommentPiOrderModel><First>1</First></CommentPiOrderModel><!--->")]
    [TestCase("<CommentPiOrderModel><First>1</First></CommentPiOrderModel><? ?>")]
    [TestCase("<CommentPiOrderModel><First>1</First></CommentPiOrderModel><?xml version=\"1.0\"?>")]
    [TestCase("<CommentPiOrderModel><First>1</First></CommentPiOrderModel><?XML ?>")]
    [TestCase("<CommentPiOrderModel><First>1</First></CommentPiOrderModel><?1bad ?>")]
    [TestCase("<CommentPiOrderModel><First>1</First></CommentPiOrderModel><?a:b ?>")]
    [TestCase("<CommentPiOrderModel><First>1</First></CommentPiOrderModel><?pi?x?>")]
    [TestCase("<CommentPiOrderModel><First>1</First></CommentPiOrderModel><?pi unclosed")]
    [TestCase("<CommentPiOrderModel><First>1</First></CommentPiOrderModel><![CDATA[x]]>")]
    [TestCase("<CommentPiOrderModel><First>1</First></CommentPiOrderModel><Extra/>")]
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
    [TestCaseSource(nameof(MalformedCommentAndPiFragments))]
    public void MalformedCommentsAndPis_InNextTag_DeclineAndRejectIdentically(string badMarkup)
    {
        string xml = $"<CommentPiOrderModel>{badMarkup}<First>1</First></CommentPiOrderModel>";
        AssertDeclinesAndRejectsIdentically(typeof(CommentPiOrderModel), Utf8(xml));
    }
    [TestCaseSource(nameof(MalformedCommentAndPiFragments))]
    public void MalformedCommentsAndPis_InReadText_DeclineAndRejectIdentically(string badMarkup)
    {
        string xml = $"<CommentPiTextLeaf>before{badMarkup}after</CommentPiTextLeaf>";
        AssertDeclinesAndRejectsIdentically(typeof(CommentPiTextLeaf), Utf8(xml));
    }
    [TestCaseSource(nameof(MalformedCommentAndPiFragments))]
    public void MalformedCommentsAndPis_InCollectionLoop_DeclineAndRejectIdentically(string badMarkup)
    {
        string xml = $"<CommentPiCollectionModel><Names><Item>a</Item>{badMarkup}<Item>b</Item></Names></CommentPiCollectionModel>";
        AssertDeclinesAndRejectsIdentically(typeof(CommentPiCollectionModel), Utf8(xml));
    }
    [TestCase("<CommentPiTextLeaf>a]]>b<!-- c --></CommentPiTextLeaf>")]
    [TestCase("<CommentPiTextLeaf>a<!-- c -->b]]>d</CommentPiTextLeaf>")]
    [TestCase("<CommentPiTextLeaf>a<!-- c --><![CDATA[\u0001]]></CommentPiTextLeaf>")]
    [TestCase("<CommentPiTextLeaf>a&<!-- c -->amp;b</CommentPiTextLeaf>")]
    public void ReadText_WithCommentsAndOtherViolations_DeclinesAndRejectsIdentically(string xml) =>
        AssertDeclinesAndRejectsIdentically(typeof(CommentPiTextLeaf), Utf8(xml));

    [Test]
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
    [TestCaseSource(nameof(MalformedCommentAndPiFragments))]
    public void SkipElement_ValidatesCommentsAndPisWithSameFailClosedRules(string badMarkup)
    {
        byte[] bytes = Utf8($"<Root><Skip>{badMarkup}</Skip></Root>");
        AssertSkipElementStructuralError(bytes);
    }

    [Test]
    public void SkipElement_ValidCommentsAndPis_SucceedsWithoutStructuralError()
    {
        byte[] bytes = Utf8("<Root><Skip><!----><!-- ok --><?pi?><?pi a=\"b\"?></Skip><After>7</After></Root>");
        var r = new FastXmlReader(bytes);
        _ = r.SkipRootOpenTag();
        r.NextTag(out var skip).ShouldBeTrue();
        FastXmlReader.IsName(skip, "Skip").ShouldBeTrue();
        r.SkipElement();
        r.StructuralError.ShouldBeFalse();
        r.NextTag(out var after).ShouldBeTrue();
        FastXmlReader.IsName(after, "After").ShouldBeTrue();
        r.ReadText().ShouldBe("7");
        r.NextTag(out var rootClose).ShouldBeFalse();
        FastXmlReader.IsName(rootClose, "Root").ShouldBeTrue();
        r.StructuralError.ShouldBeFalse();
        r.AtDocumentEnd().ShouldBeTrue();
    }

    private static void AssertSkipElementStructuralError(byte[] bytes)
    {
        var r = new FastXmlReader(bytes);
        _ = r.SkipRootOpenTag();
        r.NextTag(out _).ShouldBeTrue();
        r.SkipElement();
        r.StructuralError.ShouldBeTrue();
    }

    // --- Gate 2 Adversarial Differential Probes ---

    [Test]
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
            fast.Child.ShouldNotBeNull();
            refl.Child.ShouldNotBeNull();
            fast.Child!.Code.ShouldBe(refl.Child!.Code);
            fast.Child.Title.ShouldBe(refl.Child.Title);
            fast.Count.ShouldBe(42);
            fast.Count.ShouldBe(refl.Count);
            fast.OptCount.ShouldBe(-7);
            fast.OptCount.ShouldBe(refl.OptCount);
            fast.Flag.ShouldBeTrue();
            fast.Flag.ShouldBe(refl.Flag);
            fast.When.ToUniversalTime().ShouldBe(new DateTime(2026, 1, 1, 12, 30, 0, DateTimeKind.Utc));
            fast.When.ShouldBe(refl.When);
            fast.Name.ShouldBe("abc");
            fast.Name.ShouldBe(refl.Name);
            fast.Numbers.ShouldBe([10, 20]);
            fast.Numbers.ShouldBe(refl.Numbers);
            fast.Items.Count.ShouldBe(2);
            fast.Items.Count.ShouldBe(refl.Items.Count);
            fast.Items[0].Id.ShouldBe(5);
            fast.Items[0].Label.ShouldBe("");
            fast.Items[0].Label.ShouldBe(refl.Items[0].Label);
            fast.Items[1].Id.ShouldBe(0);
            fast.Items[1].Label.ShouldBeNull();
        });
    }

    [Test]
    public void EmptyAndSelfClosingElements_WithCommentsAndPis_MatchReflection()
    {
        // <Name><!-- c --></Name> -> "" vs <Name/><!-- c --> -> "" vs nil + comment -> null
        const string nameWithComment = "<CommentPiRichModel><Name><!-- c --></Name><Count>1</Count></CommentPiRichModel>";
        AssertFastAcceptsAndMatchesReflection<CommentPiRichModel>(nameWithComment, (fast, refl) =>
        {
            fast.Name.ShouldBe("");
            fast.Name.ShouldBe(refl.Name);
            fast.Count.ShouldBe(1);
        });

        const string selfClosingNameBeforeComment = "<CommentPiRichModel><Name/><!-- c --><Count>2</Count></CommentPiRichModel>";
        AssertFastAcceptsAndMatchesReflection<CommentPiRichModel>(selfClosingNameBeforeComment, (fast, refl) =>
        {
            fast.Name.ShouldBe("");
            fast.Name.ShouldBe(refl.Name);
            fast.Count.ShouldBe(2);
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
            fast.Child.ShouldNotBeNull();
            (fast.Child is not null).ShouldBe(refl.Child is not null);
            fast.Numbers.ShouldBeEmpty();
            fast.Numbers.ShouldBe(refl.Numbers);
            fast.Items.ShouldBeEmpty();
            fast.Items.Count.ShouldBe(refl.Items.Count);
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
        viaCtx.Name.ShouldBeNull();
        viaRefl.Name.ShouldBeNull();
        viaCtx.OptCount.ShouldBeNull();
        viaRefl.OptCount.ShouldBeNull();
    }
    [TestCase("<CommentPiRichModel><Count><!-- c --></Count></CommentPiRichModel>")]
    [TestCase("<CommentPiRichModel><Count>4 <!-- c --> 2</Count></CommentPiRichModel>")]
    [TestCase("<CommentPiRichModel><OptCount><!-- c --></OptCount></CommentPiRichModel>")]
    [TestCase("<CommentPiRichModel><OptCount>  <!-- c -->  </OptCount></CommentPiRichModel>")]
    [TestCase("<CommentPiRichModel><Flag><!-- c --></Flag></CommentPiRichModel>")]
    [TestCase("<CommentPiRichModel><When><!-- c --></When></CommentPiRichModel>")]
    public void EmptyOrBrokenScalarsWithComments_ThrowFormatExceptionIdentically(string xml)
    {
        byte[] bytes = Utf8(xml);
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize<CommentPiRichModel>(bytes, Ctx));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize<CommentPiRichModel>(bytes, ReflOptions));
    }
    [TestCase("<CommentPiTextLeaf>]]<!-- c -->></CommentPiTextLeaf>","]]>")]
    [TestCase("<CommentPiTextLeaf>]]<?pi?>></CommentPiTextLeaf>","]]>")]
    [TestCase("<CommentPiTextLeaf>a]]<!-- c -->>b</CommentPiTextLeaf>","a]]>b")]
    [TestCase("<CommentPiTextLeaf>a]<!-- c -->]>b</CommentPiTextLeaf>","a]]>b")]
    [TestCase("<CommentPiTextLeaf>]]<!-- c -->><!-- d -->]]<?pi?>></CommentPiTextLeaf>","]]>]]>")]
    [TestCase("<CommentPiTextLeaf>a\r\n<!-- c -->b\r<?pi?>c</CommentPiTextLeaf>","a\nb\nc")]
    [TestCase("<CommentPiTextLeaf>a\r<!-- c -->\nb</CommentPiTextLeaf>","a\n\nb")]
    [TestCase("<CommentPiTextLeaf>a<?xml-stylesheet href=\"x\"?>b</CommentPiTextLeaf>","ab")]
    [TestCase("<CommentPiTextLeaf>a<!-- ]]> -->b<?pi ]]>?>c</CommentPiTextLeaf>","abc")]
    [TestCase("<CommentPiTextLeaf>a<!-- &bad; <tag/> -->b<?pi &bad; <tag/>?>c</CommentPiTextLeaf>","abc")]
    public void SplitCdataEndAndEdgeCases_ValidXml10_AcceptedOnFastPathAndMatchesReflection(string xml, string expected)
    {
        AssertFastAcceptsAndMatchesReflection<CommentPiTextLeaf>(xml, (fast, refl) =>
        {
            fast.Text.ShouldBe(refl.Text);
            fast.Text.ShouldBe(expected);
        });
    }
    [TestCase("<CommentPiTextLeaf>]]><!-- c --></CommentPiTextLeaf>")]
    [TestCase("<CommentPiTextLeaf><!-- c -->]]></CommentPiTextLeaf>")]
    [TestCase("<CommentPiTextLeaf>]]<!-- c -->>]]>x</CommentPiTextLeaf>")]
    [TestCase("<CommentPiTextLeaf>a<![CDATA[ok]]>b]]>c<!-- d --></CommentPiTextLeaf>")]
    [TestCase("<CommentPiRichModel><Name>a]]>b<!-- c --></Name></CommentPiRichModel>")]
    public void LiteralCdataEndWithComments_RejectsWithXmlProcessingException(string xml)
    {
        byte[] bytes = Utf8(xml);
        Type targetType = xml.Contains("CommentPiRichModel", StringComparison.Ordinal)
            ? typeof(CommentPiRichModel)
            : typeof(CommentPiTextLeaf);
        AssertDeclinesAndRejectsIdentically(targetType, bytes);
    }
    [TestCase("<CommentPiOrderModel><First>1</First></CommentPiOrderModel><!-- epilog --><extra/>")]
    [TestCase("<CommentPiOrderModel><First>1</First></CommentPiOrderModel><!-- epilog -->garbage")]
    [TestCase("<CommentPiOrderModel><First>1</First></CommentPiOrderModel><?pi ok?><extra/>")]
    [TestCase("<CommentPiOrderModel><First>1</First></CommentPiOrderModel><?pi ok?>garbage")]
    [TestCase("<CommentPiOrderModel><First>1</First></CommentPiOrderModel><!-- epilog --><")]
    [TestCase("<?xml version=\"1.0\"?><?XML bad?><CommentPiOrderModel><First>1</First></CommentPiOrderModel>")]
    [TestCase("<!-- prolog --><!-- bad--c --><CommentPiOrderModel><First>1</First></CommentPiOrderModel>")]
    public void EpilogAndPrologCommentsFollowedByTrailingOrBadMarkup_RejectWithXmlProcessingException(string xml) =>
        AssertDeclinesAndRejectsIdentically(typeof(CommentPiOrderModel), Utf8(xml));

    [Test]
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
                fourthCtx.TryDeserialize(typeof(CommentPiOrderModel), bytes, out object? f4).ShouldBeTrue($"Expected 4e fast accept: {xml}");
                fifthCtx.TryDeserialize(typeof(CommentPiOrderModel), bytes, out object? f5).ShouldBeTrue($"Expected 5e fast accept: {xml}");
                f4.ShouldBeOfType<CommentPiOrderModel>().First.ShouldBe(9);
                f5.ShouldBeOfType<CommentPiOrderModel>().First.ShouldBe(9);
                S.Deserialize<CommentPiOrderModel>(bytes, fourthOpts)!.First.ShouldBe(9);
                S.Deserialize<CommentPiOrderModel>(bytes, fifthOpts)!.First.ShouldBe(9);
            }

            byte[] textBytes = Utf8($"<CommentPiTextLeaf>a{pi}b</CommentPiTextLeaf>");
            fourthCtx.TryDeserialize(typeof(CommentPiTextLeaf), textBytes, out object? t4).ShouldBeTrue();
            fifthCtx.TryDeserialize(typeof(CommentPiTextLeaf), textBytes, out object? t5).ShouldBeTrue();
            t4.ShouldBeOfType<CommentPiTextLeaf>().Text.ShouldBe("ab");
            t5.ShouldBeOfType<CommentPiTextLeaf>().Text.ShouldBe("ab");

            var skipReader = new FastXmlReader(Utf8($"<Root><Skip>{pi}</Skip><After>1</After></Root>"));
            _ = skipReader.SkipRootOpenTag();
            skipReader.NextTag(out _).ShouldBeTrue();
            skipReader.SkipElement();
            skipReader.StructuralError.ShouldBeFalse();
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
                fourthCtx.TryDeserialize(typeof(CommentPiOrderModel), bytes, out _).ShouldBeFalse();
                fifthCtx.TryDeserialize(typeof(CommentPiOrderModel), bytes, out _).ShouldBeFalse();

                // Under Fifth Edition, fallback reflection accepts; under Fourth Edition, fallback reflection rejects:
                S.Deserialize<CommentPiOrderModel>(bytes, fifthCtx)!.First.ShouldBe(9);
                S.Deserialize<CommentPiOrderModel>(bytes, fifthOpts)!.First.ShouldBe(9);
                ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<CommentPiOrderModel>(bytes, fourthCtx));
                ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<CommentPiOrderModel>(bytes, fourthOpts));
            }

            byte[] textBytes = Utf8($"<CommentPiTextLeaf>a{fifthPi}b</CommentPiTextLeaf>");
            fourthCtx.TryDeserialize(typeof(CommentPiTextLeaf), textBytes, out _).ShouldBeFalse();
            fifthCtx.TryDeserialize(typeof(CommentPiTextLeaf), textBytes, out _).ShouldBeFalse();
            S.Deserialize<CommentPiTextLeaf>(textBytes, fifthCtx)!.Text.ShouldBe("ab");
            S.Deserialize<CommentPiTextLeaf>(textBytes, fifthOpts)!.Text.ShouldBe("ab");
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<CommentPiTextLeaf>(textBytes, fourthCtx));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<CommentPiTextLeaf>(textBytes, fourthOpts));

            AssertSkipElementStructuralError(Utf8($"<Root><Skip>{fifthPi}</Skip></Root>"));
        }
    }

    [Test]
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
                Ctx.TryDeserialize(typeof(CommentPiTextLeaf), manySegBytes, out object? obj).ShouldBeTrue();
                obj.ShouldBeOfType<CommentPiTextLeaf>().Text.ShouldBe(expectedStr);
            }
            else if (i % 3 == 1)
            {
                Ctx.TryDeserialize(typeof(CommentPiOrderModel), orderBytes, out object? obj).ShouldBeTrue();
                var m = obj.ShouldBeOfType<CommentPiOrderModel>();
                m.First.ShouldBe(77);
                m.Note.ShouldBe("n");
            }
            else
            {
                Ctx.TryDeserialize(typeof(CommentPiTextLeaf), invalidBytes, out _).ShouldBeFalse();
                ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<CommentPiTextLeaf>(invalidBytes, Ctx));
            }
        });
    }
}
