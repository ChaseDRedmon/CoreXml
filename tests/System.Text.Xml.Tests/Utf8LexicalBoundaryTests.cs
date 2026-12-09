using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Xml;
using Xunit;
using R = System.Text.Xml.Utf8XmlReader;
using W = System.Text.Xml.Utf8XmlWriter;

namespace SystemTextXml.Tests;

public sealed class Utf8LexicalBoundaryTests
{
    private static R.Token T(R.TokenKind kind, string value = "", string name = "") => new(kind, name, value);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Lexical_mode_is_independent_of_namespaces_and_preserves_literal_entities_and_normalizes_CR(bool ns)
    {
        const string xml = "\uFEFF<?xml version='1.0' encoding='uTf-8' standalone='yes'?><!--&amp;\r\nx--><?p \t a&#13;\rb?><r><![CDATA[&lt;\r\nz\r]]><!--c--><?q?></r><!--end--><?e done?>";
        var expected = new[] { T(R.TokenKind.XmlDeclaration,"version='1.0' encoding='uTf-8' standalone='yes'","xml"),
            T(R.TokenKind.Comment,"&amp;\nx"), T(R.TokenKind.ProcessingInstruction,"a&#13;\nb","p"),
            T(R.TokenKind.StartElement,name:"r"), T(R.TokenKind.CData,"&lt;\nz\n"), T(R.TokenKind.Comment,"c"),
            T(R.TokenKind.ProcessingInstruction,name:"q"), T(R.TokenKind.EndElement,name:"r"),
            T(R.TokenKind.Comment,"end"), T(R.TokenKind.ProcessingInstruction,"done","e") };
        EverySplit(xml, expected, ns);
        // Use a byte stream so the independent parser observes an encoding BOM, not a text character.
        using var native = XmlReader.Create(new MemoryStream(Encoding.UTF8.GetBytes(xml)));
        var values = new List<string>();
        while (native.Read())
            if (native.NodeType is XmlNodeType.Comment or XmlNodeType.ProcessingInstruction or XmlNodeType.CDATA)
                values.Add(native.Name + "|" + native.Value);
        Assert.Equal(new[] { "|&amp;\nx", "p|a&#13;\nb", "|&lt;\nz\n", "|c", "q|", "|end", "e|done" }, values, StringComparer.Ordinal);
    }

    [Theory]
    [InlineData(" <?xml version='1.0'?><r/>")]
    [InlineData("<!--c--><?xml version='1.0'?><r/>")]
    [InlineData("<?xml version='1.0'?><?xml version='1.0'?><r/>")]
    [InlineData("<r><?xml version='1.0'?></r>")]
    [InlineData("<r/><?xml version='1.0'?>")]
    [InlineData("<?xml encoding='UTF-8' version='1.0'?><r/>")]
    [InlineData("<?xml version='1.0' standalone='yes' encoding='UTF-8'?><r/>")]
    [InlineData("<?xml version='1.0' standalone='YES'?><r/>")]
    [InlineData("<?xml version='1.0' standalone='maybe'?><r/>")]
    [InlineData("<?xml version='1.0' standalone='no' standalone='yes'?><r/>")]
    [InlineData("<?xml version='1.0'encoding='UTF-8'?><r/>")]
    [InlineData("<?xml version='1.0' unexpected='x'?><r/>")]
    [InlineData("<?xml version='1.x'?><r/>")]
    [InlineData("<?xml version='1.0' encoding='8UTF'?><r/>")]
    [InlineData("<?xml version='1.1' standalone='maybe'?><r/>")]
    [InlineData("<r><?xml version='1.1'?></r>")]
    [InlineData("<r/><?xml version='1.1'?>")]
    [InlineData("<r><?xml version='1.0' encoding='UTF-16'?></r>")]
    [InlineData("<r/><?xml version='1.0' encoding='UTF-16'?>")]
    [InlineData("<?xml?><r/>")]
    [InlineData("<?XML version='1.0'?><r/>")]
    [InlineData("<?xMl?><r/>")]
    [InlineData("<?p:q?><r/>")]
    [InlineData("<?1p?><r/>")]
    [InlineData("<![CDATA[x]]><r/>")]
    [InlineData("<r/><![CDATA[x]]>")]
    [InlineData("<!--x--y--><r/>")]
    [InlineData("<!--x---><r/>")]
    [InlineData("<?p?x><r/>")]
    [InlineData("<r><!--\u0001--></r>")]
    [InlineData("<r><?p \u0000?></r>")]
    public void Malformed_placement_and_grammar_fail_every_split(string xml) => InvalidEverySplit(xml);

    [Theory]
    [InlineData("<r><!")]
    [InlineData("<r><!-")]
    [InlineData("<r><!--")]
    [InlineData("<r><!--x-")]
    [InlineData("<r><!--x--")]
    [InlineData("<r><?")]
    [InlineData("<r><?p")]
    [InlineData("<r><?p?")]
    [InlineData("<r><?p x?")]
    [InlineData("<r><![")]
    [InlineData("<r><![CDATA[")]
    [InlineData("<r><![CDATA[x]")]
    [InlineData("<r><![CDATA[x]]")]
    [InlineData("<?xml version='1.0'?")]
    public void Truncated_delimiters_fail_at_EOF_every_split(string xml) => InvalidEverySplit(xml);

    [Theory]
    [InlineData(false, null, "<?xml version=\"1.0\"?>")]
    [InlineData(true, true, "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>")]
    [InlineData(false, false, "<?xml version=\"1.0\" standalone=\"no\"?>")]
    public void Writer_canonical_declaration_and_all_placements_have_independent_oracles(bool encoding, bool? standalone, string declaration)
    {
        var sink = new ArrayBufferWriter<byte>();
        var w = Writer(sink);
        w.XmlDeclaration(encoding, standalone); w.Comment("&amp;"); w.ProcessingInstruction("p", "data");
        w.StartElement("r"); w.CData("<&amp;"); w.Comment("c"); w.ProcessingInstruction("q", ""); w.EndElement();
        w.Comment("end"); w.ProcessingInstruction("e", "done"); w.Complete();
        string xml = declaration + "<!--&amp;--><?p data?><r><![CDATA[<&amp;]]><!--c--><?q?></r><!--end--><?e done?>";
        Assert.Equal(xml, Encoding.UTF8.GetString(sink.WrittenSpan));
        EverySplit(xml, new[] { T(R.TokenKind.XmlDeclaration, declaration.Substring(6, declaration.Length - 8), "xml"),
            T(R.TokenKind.Comment,"&amp;"), T(R.TokenKind.ProcessingInstruction,"data","p"), T(R.TokenKind.StartElement,name:"r"),
            T(R.TokenKind.CData,"<&amp;"), T(R.TokenKind.Comment,"c"), T(R.TokenKind.ProcessingInstruction,name:"q"),
            T(R.TokenKind.EndElement,name:"r"), T(R.TokenKind.Comment,"end"), T(R.TokenKind.ProcessingInstruction,"done","e") });
        using var native = XmlReader.Create(new StringReader(xml));
        var lexical = new List<string>();
        while (native.Read())
            if (native.NodeType is XmlNodeType.Comment or XmlNodeType.ProcessingInstruction or XmlNodeType.CDATA)
                lexical.Add(native.Value);
        Assert.Equal(new[] { "&amp;", "data", "<&amp;", "c", "", "end", "done" }, lexical, StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("comment", "x\ry")]
    [InlineData("pi", "x\ry")]
    [InlineData("cdata", "x\ry")]
    [InlineData("comment", "x--y")]
    [InlineData("comment", "x-")]
    [InlineData("pi", "x?>y")]
    [InlineData("pi", " data")]
    [InlineData("pi", "\tdata")]
    [InlineData("pi", "\ndata")]
    [InlineData("cdata", "x]]>y")]
    public void Writer_rejects_value_changes_and_delimiter_injection_before_lexical_bytes(string operation, string value)
    {
        var sink = new ArrayBufferWriter<byte>(); var w = Writer(sink);
        w.StartElement("r"); w.Text("");
        Assert.Throws<ArgumentException>(() => { if (string.Equals(operation, "comment", StringComparison.Ordinal)) w.Comment(value); else if (string.Equals(operation, "pi", StringComparison.Ordinal)) w.ProcessingInstruction("p", value); else w.CData(value); });
        Assert.Equal("<r>", Encoding.UTF8.GetString(sink.WrittenSpan));
        Assert.Throws<InvalidOperationException>(() => w.EndElement());
    }

    [Theory]
    [InlineData("xml")]
    [InlineData("XML")]
    [InlineData("xMl")]
    [InlineData("p:q")]
    public void Writer_rejects_reserved_or_non_NCName_PI_target(string target)
    {
        var sink = new ArrayBufferWriter<byte>(); var w = Writer(sink);
        Assert.Throws<ArgumentException>(() => w.ProcessingInstruction(target, "")); Assert.Empty(sink.WrittenSpan.ToArray());
    }

    [Fact]
    public void Lexical_quotas_have_exact_scalar_output_token_and_byte_edges()
    {
        const string xml = "<!--é--><r/>";
        byte[] bytes = Encoding.UTF8.GetBytes(xml);
        Assert.Equal(13, bytes.Length);
        foreach (var limits in new[] { new R.Limits(MaxDocumentBytes: 13), new R.Limits(MaxTokenScalars: 8), new R.Limits(MaxOutputCharacters: 3), new R.Limits(MaxTokens: 3) })
            Assert.Equal(3, new R(limits, lexicalMode: true).Feed(bytes, true, out _).Length);
        foreach (var limits in new[] { new R.Limits(MaxDocumentBytes: 12), new R.Limits(MaxTokenScalars: 7), new R.Limits(MaxOutputCharacters: 2), new R.Limits(MaxTokens: 2) })
            Assert.Equal(R.FailureKind.ResourceLimit, Assert.Throws<R.PolicyException>(() => new R(limits, lexicalMode: true).Feed(bytes, true, out _)).Kind);
        var sink = new ArrayBufferWriter<byte>(); var w = Writer(sink, 13);
        w.Comment("é"); w.StartElement("r"); w.EndElement(); w.Complete(); Assert.Equal(bytes, sink.WrittenSpan.ToArray());
        sink = new(); w = Writer(sink, 12); w.Comment("é"); w.StartElement("r");
        Assert.Throws<InvalidOperationException>(() => w.EndElement());
    }

    [Theory]
    [InlineData("<?p x?><r/>", 7, 4, 3)]
    [InlineData("<r><![CDATA[x]]></r>", 13, 3, 3)]
    [InlineData("<?xml version='1.0'?><r/>", 21, 18, 3)]
    public void Each_lexical_kind_has_exact_scalar_and_output_edges(string xml, int scalars, int output, int tokens)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(xml);
        Assert.Equal(tokens, new R(new(MaxTokenScalars: scalars, MaxOutputCharacters: output), lexicalMode: true).Feed(bytes, true, out _).Length);
        Assert.Equal(R.FailureKind.ResourceLimit, Assert.Throws<R.PolicyException>(() => new R(new(MaxTokenScalars: scalars - 1), lexicalMode: true).Feed(bytes, true, out _)).Kind);
        Assert.Equal(R.FailureKind.ResourceLimit, Assert.Throws<R.PolicyException>(() => new R(new(MaxOutputCharacters: output - 1), lexicalMode: true).Feed(bytes, true, out _)).Kind);
    }

    [Fact]
    public void Defaults_and_writer_placement_remain_strict()
    {
        Assert.ThrowsAny<FormatException>(() => new R().Feed("<!--c--><r/>"u8, true, out _));
        var sink = new ArrayBufferWriter<byte>(); var strict = new W(sink, 8, 64, 8, 4096);
        Assert.Throws<InvalidOperationException>(() => strict.Comment("c")); Assert.Empty(sink.WrittenSpan.ToArray());
        var w = Writer(new()); Assert.Throws<InvalidOperationException>(() => w.CData("x"));
        w = Writer(new()); w.Comment("c"); Assert.Throws<InvalidOperationException>(() => w.XmlDeclaration(false, null));
        w = Writer(new()); w.XmlDeclaration(false, null); Assert.Throws<InvalidOperationException>(() => w.XmlDeclaration(false, null));
    }

    [Theory]
    [InlineData("<?xml version='1.1'?><r/>")]
    [InlineData("<?xml version='1.0' encoding='UTF-16'?><r/>")]
    [InlineData("<!DOCTYPE r><r/>")]
    public void Well_formed_but_unsupported_features_have_exact_policy_category_every_split(string xml)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(xml);
        for (int split = 0; split <= bytes.Length; split++)
        {
            var r = new R(lexicalMode: true);
            var error = Assert.Throws<R.PolicyException>(() => {
                r.Feed(bytes.AsSpan(0, split), false, out _);
                r.Feed(bytes.AsSpan(split), true, out _);
            });
            Assert.Equal(R.FailureKind.Unsupported, error.Kind);
            Assert.Throws<InvalidOperationException>(() => r.Feed(ReadOnlySpan<byte>.Empty, true, out _));
        }
    }

    [Fact]
    public void Writer_CDATA_after_root_is_rejected_without_appending_bytes()
    {
        var sink = new ArrayBufferWriter<byte>(); var w = Writer(sink);
        w.StartElement("r"); w.EndElement();
        Assert.Equal("<r/>", Encoding.UTF8.GetString(sink.WrittenSpan));
        Assert.Throws<InvalidOperationException>(() => w.CData("x"));
        Assert.Equal("<r/>", Encoding.UTF8.GetString(sink.WrittenSpan));
    }

    private static W Writer(ArrayBufferWriter<byte> sink, long quota = 4096) => new(sink, 8, 64, 8, quota, lexicalMode: true);
    private static void EverySplit(string xml, R.Token[] expected, bool ns = false)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(xml);
        for (int split = 0; split <= bytes.Length; split++)
        {
            var r = new R(namespaceAware: ns, lexicalMode: true);
            var actual = new List<R.Token>(r.Feed(bytes.AsSpan(0, split), false, out int consumed)); Assert.Equal(split, consumed);
            actual.AddRange(r.Feed(bytes.AsSpan(split), true, out consumed)); Assert.Equal(bytes.Length - split, consumed);
            Assert.Equal(expected, actual.ToArray());
        }
    }
    private static void InvalidEverySplit(string xml)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(xml);
        for (int split = 0; split <= bytes.Length; split++)
        {
            var r = new R(lexicalMode: true);
            // Exact syntax exception: a policy rejection (also a FormatException) is not equivalent.
            Assert.Throws<FormatException>(() => { r.Feed(bytes.AsSpan(0, split), false, out _); r.Feed(bytes.AsSpan(split), true, out _); });
            Assert.Throws<InvalidOperationException>(() => r.Feed(ReadOnlySpan<byte>.Empty, true, out _));
        }
    }
}
