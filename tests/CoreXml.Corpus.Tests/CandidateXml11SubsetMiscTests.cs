using System.Security.Cryptography;
using System.Text;
using CoreXml.Internal.Reader;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class CandidateXml11SubsetMiscTests
{
    private static string Document(string subset) => "<?xml version='1.1'?><!DOCTYPE r [" + subset + "]><r/>";

    [Test]
    public void Misc_between_declarations_is_not_published_as_reader_nodes()
    {
        foreach (bool bytes in new[] { false, true })
        foreach (int buffer in new[] { 1, 7 })
        foreach (bool capture in new[] { false, true })
        foreach (bool attributes in new[] { false, true })
        foreach (bool models in new[] { false, true })
        foreach (bool entities in new[] { false, true })
        {
            string subset = "<!--before--><?empty?><!ELEMENT r EMPTY>" +
                "<!--a\r\nb\r\u0085c\u0085d\u2028e--><?p a\r\nb\r\u0085c\u0085d\u2028e?>" +
                (attributes ? "<!ATTLIST r a CDATA #IMPLIED>" : "") +
                (entities ? "<!ENTITY e 'unused'>" : "") + "<!--after-->";
            using var reader = Open(Document(subset), bytes, buffer, attributes, models, entities);
            var pis = new List<(string, string)>();
            if (capture) reader.InternalSubsetProcessingInstruction = (target, value) => pis.Add((target, value));
            var nodes = new List<CoreXmlNodeType>();
            while (reader.Read()) nodes.Add(reader.NodeType);
            nodes.ShouldBe(new[] { CoreXmlNodeType.XmlDeclaration, CoreXmlNodeType.DocumentType, CoreXmlNodeType.Element });
            reader.Dtd.ShouldNotBeNull();
            reader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
            if (capture) pis.ShouldBe(new[] { ("empty", ""), ("p", "a\nb\nc\nd\ne") });
            else pis.ShouldBeEmpty();
        }
    }
    [TestCase(" \t\r\n\u0085\u2028")]
    [TestCase("<!--only--><?p?>")]
    public void Whitespace_and_misc_need_no_declaration(string subset)
    {
        foreach (bool bytes in new[] { false, true })
        using (var reader = Open(Document(subset), bytes))
        {
            while (reader.Read()) { }
            reader.Dtd.ShouldNotBeNull();
            reader.Dtd!.Elements.ShouldBeEmpty();
        }
    }
    [TestCase("text","MalformedSubset")]
    [TestCase("&#32;","MalformedSubset")]
    [TestCase("<!--a--b-->","MalformedSubset")]
    [TestCase("<!--a--->","MalformedSubset")]
    [TestCase("<!--\0-->","MalformedSubset")]
    [TestCase("<!--\u0001-->","MalformedSubset")]
    [TestCase("<?p \u007f?>","MalformedSubset")]
    [TestCase("<?p \u009f?>","MalformedSubset")]
    [TestCase("<?p \0?>","MalformedSubset")]
    [TestCase("<?XmL?>","MalformedSubset")]
    [TestCase("<?1bad?>","MalformedSubset")]
    [TestCase("<![IGNORE[x]]>","UnsupportedDtdProfile")]
    [TestCase("%p;","UnsupportedDtdProfile")]
    [TestCase("<!ENTITY % p 'x'>","UnsupportedDtdProfile")]
    [TestCase("<!ENTITY e SYSTEM 'urn:never'>","UnsupportedDtdProfile")]
    public void Rejection_is_atomic_before_document_type(string misc, string error)
    {
        foreach (bool bytes in new[] { false, true })
        foreach (int buffer in new[] { 1, 7 })
        {
            using var reader = Open(Document("<!ELEMENT r EMPTY><!--ok--><?ok?>" + misc), bytes, buffer, entities: true);
            ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() =>
            {
                while (reader.Read()) reader.NodeType.ShouldNotBe(CoreXmlNodeType.DocumentType);
            }).Code.ShouldBe(Enum.Parse<ParserErrorCode>(error));
            reader.Dtd.ShouldBeNull();
            reader.ReadState.ShouldBe(CoreXmlReadState.Error);
        }
    }

    [Test]
    public void Comment_and_pi_callbacks_receive_normalized_eols()
    {
        using var input = new Utf16ParserInput(new StringReader("<!--a\r\nb\r\u0085c\u0085d\u2028e--><?p a\r\nb\r\u0085c\u0085d\u2028e?>"), xml11: true, bufferSize: 1);
        // Isolated subset scanner starts after the enclosing document declaration.
        input.Xml11DeclarationComplete = true;
        var comments = new List<string>();
        var pis = new List<string>();
        var subset = new InternalSubsetReader(input, (value, _) => comments.Add(value),
            (_, value, _) => pis.Add(value), xml11ElementDeclarations: true);
        subset.ReadModel();
        (comments).ToArray().ShouldBe((new[] { "a\nb\nc\nd\ne" }).ToArray());
        pis.ShouldBe(comments);
    }

    [Test]
    public void Misc_counts_toward_document_quota_but_not_entity_expansion()
    {
        string xml = Document("<!--" + new string('x', 100) + "--><?p data?><!ELEMENT r EMPTY>");
        foreach (bool bytes in new[] { false, true })
        foreach (int buffer in new[] { 1, 7 })
        foreach (long limit in new[] { (long)xml.Length, xml.IndexOf("]>", StringComparison.Ordinal) - 1L })
        {
            using var reader = Open(xml, bytes, buffer, documentLimit: limit);
            if (limit == xml.Length)
            {
                while (reader.Read()) { }
                reader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
            }
            else
            {
                ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() =>
                {
                    while (reader.Read()) reader.NodeType.ShouldNotBe(CoreXmlNodeType.DocumentType);
                }).Code.ShouldBe(ParserErrorCode.DocumentLimit);
                reader.Dtd.ShouldBeNull();
            }
        }
    }

    [Test]
    public void Default_xml11_profile_still_prohibits_doctype()
    {
        foreach (bool bytes in new[] { false, true })
        {
            string xml = Document("<!--ok--><?p?><!ELEMENT r EMPTY>");
            using var reader = bytes
                ? new Utf16ConformanceXmlReader(new MemoryStream(Encoding.UTF8.GetBytes(xml)), xml11: true, historicalExperimentalSemantics: true)
                : new Utf16ConformanceXmlReader(new StringReader(xml), xml11: true, historicalExperimentalSemantics: true);
            ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() =>
            {
                while (reader.Read()) reader.NodeType.ShouldNotBe(CoreXmlNodeType.DocumentType);
            }).Code.ShouldBe(ParserErrorCode.DtdProhibited);
            reader.Dtd.ShouldBeNull();
        }
    }

    [CorpusFact, Category("Corpus")]
    public void Pinned_IBM_unused_entity_is_admitted_not_included()
    {
        string root = CorpusRepository.CorpusRoot;
        Path.IsPathFullyQualified(root).ShouldBeTrue();
        byte[] original = File.ReadAllBytes(Path.Combine(root, "ibm", "xml-1.1", "valid", "P02", "ibm02v03.xml"));
        original.Length.ShouldBe(656);
        Convert.ToHexString(SHA256.HashData(original)).ToLowerInvariant().ShouldBe("d6fc7082792a3b2e7f89c3bf07397ebe0d2618616e2b58e233c93f2454e90590");
        Encoding.UTF8.GetString(original).ShouldNotContain("&data;",Shouldly.Case.Sensitive);
        foreach (int buffer in new[] { 1, 7 })
        using (var reader = new Utf16ConformanceXmlReader(new MemoryStream(original), xml11: true,
            xml11ElementDeclarations: true, xml11TextEntities: true, bufferSize: buffer, entityLimit: 1, historicalExperimentalSemantics: true))
        {
            while (reader.Read())
                (new[] { CoreXmlNodeType.Text, CoreXmlNodeType.EntityReference, CoreXmlNodeType.Comment, CoreXmlNodeType.ProcessingInstruction }).ShouldNotContain(reader.NodeType);
            reader.Dtd.ShouldNotBeNull();
            reader.Dtd!.Entities.ContainsKey(("data", false)).ShouldBeTrue();
            reader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
        }
    }

    private static Utf16ConformanceXmlReader Open(string xml, bool bytes, int buffer = 1, bool attributes = false,
        bool models = false, bool entities = false, long documentLimit = 16 * 1024 * 1024)
        => bytes
            ? new Utf16ConformanceXmlReader(new MemoryStream(Encoding.UTF8.GetBytes(xml)), xml11: true,
                xml11ElementDeclarations: true, xml11SimpleAttributes: attributes, xml11ContentModels: models,
                xml11TextEntities: entities, bufferSize: buffer, documentLimit: documentLimit, entityLimit: 1, historicalExperimentalSemantics: true)
            : new Utf16ConformanceXmlReader(new StringReader(xml), xml11: true,
                xml11ElementDeclarations: true, xml11SimpleAttributes: attributes, xml11ContentModels: models,
                xml11TextEntities: entities, bufferSize: buffer, documentLimit: documentLimit, entityLimit: 1, historicalExperimentalSemantics: true);
}
