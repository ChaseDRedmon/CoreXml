using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Xml;
using W = CoreXml.Utf8XmlWriter;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class Utf8LexicalBoundaryTests
{
    private static PullToken T(PullTokenKind kind, string value = "", string name = "") => new(kind, name, value);
    [TestCase(false)]
    [TestCase(true)]
    public void Lexical_mode_is_independent_of_namespaces_and_preserves_literal_entities_and_normalizes_CR(bool ns)
    {
        const string xml = "\uFEFF<?xml version='1.0' encoding='uTf-8' standalone='yes'?><!--&amp;\r\nx--><?p \t a&#13;\rb?><r><![CDATA[&lt;\r\nz\r]]><!--c--><?q?></r><!--end--><?e done?>";
        var expected = new[] { T(PullTokenKind.XmlDeclaration, "version='1.0' encoding='uTf-8' standalone='yes'", "xml"),
            T(PullTokenKind.Comment, "&amp;\nx"), T(PullTokenKind.ProcessingInstruction, "a&#13;\nb", "p"),
            T(PullTokenKind.StartElement, name: "r"), T(PullTokenKind.CData, "&lt;\nz\n"), T(PullTokenKind.Comment, "c"),
            T(PullTokenKind.ProcessingInstruction, name: "q"), T(PullTokenKind.EndElement, name: "r"),
            T(PullTokenKind.Comment, "end"), T(PullTokenKind.ProcessingInstruction, "done", "e") };
        EverySplit(xml, expected, ns);
        // Use a byte stream so the independent parser observes an encoding BOM, not a text character.
        using var native = XmlReader.Create(new MemoryStream(Encoding.UTF8.GetBytes(xml)));
        var values = new List<string>();
        while (native.Read())
            if (native.NodeType is XmlNodeType.Comment or XmlNodeType.ProcessingInstruction or XmlNodeType.CDATA)
                values.Add(native.Name + "|" + native.Value);
        NUnit.Framework.Assert.That(values, Is.EqualTo(new[] { "|&amp;\nx", "p|a&#13;\nb", "|&lt;\nz\n", "|c", "q|", "|end", "e|done" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
    }
    [TestCase(false,null,"<?xml version=\"1.0\"?>")]
    [TestCase(true,true,"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>")]
    [TestCase(false,false,"<?xml version=\"1.0\" standalone=\"no\"?>")]
    public void Writer_canonical_declaration_and_all_placements_have_independent_oracles(bool encoding, bool? standalone, string declaration)
    {
        var sink = new ArrayBufferWriter<byte>();
        var w = Writer(sink);
        w.XmlDeclaration(encoding, standalone); w.Comment("&amp;"); w.ProcessingInstruction("p", "data");
        w.StartElement("r"); w.CData("<&amp;"); w.Comment("c"); w.ProcessingInstruction("q", ""); w.EndElement();
        w.Comment("end"); w.ProcessingInstruction("e", "done"); w.Complete();
        string xml = declaration + "<!--&amp;--><?p data?><r><![CDATA[<&amp;]]><!--c--><?q?></r><!--end--><?e done?>";
        Encoding.UTF8.GetString(sink.WrittenSpan).ShouldBe(xml);
        EverySplit(xml, new[] { T(PullTokenKind.XmlDeclaration, declaration.Substring(6, declaration.Length - 8), "xml"),
            T(PullTokenKind.Comment, "&amp;"), T(PullTokenKind.ProcessingInstruction, "data", "p"), T(PullTokenKind.StartElement, name: "r"),
            T(PullTokenKind.CData, "<&amp;"), T(PullTokenKind.Comment, "c"), T(PullTokenKind.ProcessingInstruction, name: "q"),
            T(PullTokenKind.EndElement, name: "r"), T(PullTokenKind.Comment, "end"), T(PullTokenKind.ProcessingInstruction, "done", "e") });
        using var native = XmlReader.Create(new StringReader(xml));
        var lexical = new List<string>();
        while (native.Read())
            if (native.NodeType is XmlNodeType.Comment or XmlNodeType.ProcessingInstruction or XmlNodeType.CDATA)
                lexical.Add(native.Value);
        NUnit.Framework.Assert.That(lexical, Is.EqualTo(new[] { "&amp;", "data", "<&amp;", "c", "", "end", "done" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
    }
    [TestCase("comment","x\ry")]
    [TestCase("pi","x\ry")]
    [TestCase("cdata","x\ry")]
    [TestCase("comment","x--y")]
    [TestCase("comment","x-")]
    [TestCase("pi","x?>y")]
    [TestCase("pi"," data")]
    [TestCase("pi","\tdata")]
    [TestCase("pi","\ndata")]
    [TestCase("cdata","x]]>y")]
    public void Writer_rejects_value_changes_and_delimiter_injection_before_lexical_bytes(string operation, string value)
    {
        var sink = new ArrayBufferWriter<byte>(); var w = Writer(sink);
        w.StartElement("r"); w.Text("");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => { if (string.Equals(operation, "comment", StringComparison.Ordinal)) w.Comment(value); else if (string.Equals(operation, "pi", StringComparison.Ordinal)) w.ProcessingInstruction("p", value); else w.CData(value); });
        Encoding.UTF8.GetString(sink.WrittenSpan).ShouldBe("<r>");
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => w.EndElement());
    }
    [TestCase("xml")]
    [TestCase("XML")]
    [TestCase("xMl")]
    [TestCase("p:q")]
    public void Writer_rejects_reserved_or_non_NCName_PI_target(string target)
    {
        var sink = new ArrayBufferWriter<byte>(); var w = Writer(sink);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => w.ProcessingInstruction(target, "")); sink.WrittenSpan.ToArray().ShouldBeEmpty();
    }

    [Test]
    public void Lexical_quotas_have_exact_byte_edges_in_writer()
    {
        const string xml = "<!--é--><r/>";
        byte[] bytes = Encoding.UTF8.GetBytes(xml);
        bytes.Length.ShouldBe(13);
        var sink = new ArrayBufferWriter<byte>(); var w = Writer(sink, 13);
        w.Comment("é"); w.StartElement("r"); w.EndElement(); w.Complete(); sink.WrittenSpan.ToArray().ShouldBe(bytes);
        sink = new(); w = Writer(sink, 12); w.Comment("é"); w.StartElement("r");
        ShouldlyTestExtensions.ShouldThrowExact<CoreXml.XmlProcessingException>(() => w.EndElement());
    }

    [Test]
    public void Defaults_and_writer_placement_remain_strict()
    {
        var sink = new ArrayBufferWriter<byte>(); var strict = new W(sink, 8, 64, 8, 4096);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => strict.Comment("c")); sink.WrittenSpan.ToArray().ShouldBeEmpty();
        var w = Writer(new()); ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => w.CData("x"));
        w = Writer(new()); w.Comment("c"); ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => w.XmlDeclaration(false, null));
        w = Writer(new()); w.XmlDeclaration(false, null); ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => w.XmlDeclaration(false, null));
    }

    [Test]
    public void Writer_CDATA_after_root_is_rejected_without_appending_bytes()
    {
        var sink = new ArrayBufferWriter<byte>(); var w = Writer(sink);
        w.StartElement("r"); w.EndElement();
        Encoding.UTF8.GetString(sink.WrittenSpan).ShouldBe("<r/>");
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => w.CData("x"));
        Encoding.UTF8.GetString(sink.WrittenSpan).ShouldBe("<r/>");
    }

    private static W Writer(ArrayBufferWriter<byte> sink, long quota = 4096) => new(sink, 8, 64, 8, quota, lexicalMode: true);
    private static void EverySplit(string xml, PullToken[] expected, bool ns = false)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(xml);
        for (int split = 0; split <= bytes.Length; split++)
            PullTokenTestHelper.ReadSplit(bytes, split, resolveNamespaces: ns).ShouldBe(expected);
    }
}
