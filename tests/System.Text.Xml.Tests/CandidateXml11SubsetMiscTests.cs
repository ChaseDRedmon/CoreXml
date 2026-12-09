using System.Security.Cryptography;
using System.Text;
using System.Text.Xml.Internal.Reader;
using System.Text.Xml;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class CandidateXml11SubsetMiscTests
{
    private static string Document(string subset) => "<?xml version='1.1'?><!DOCTYPE r [" + subset + "]><r/>";

    [Fact]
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
            Assert.Equal(new[] { CoreXmlNodeType.XmlDeclaration, CoreXmlNodeType.DocumentType, CoreXmlNodeType.Element }, nodes);
            Assert.NotNull(reader.Dtd);
            Assert.Equal(CoreXmlReadState.EndOfFile, reader.ReadState);
            if (capture) Assert.Equal(new[] { ("empty", ""), ("p", "a\nb\nc\nd\ne") }, pis);
            else Assert.Empty(pis);
        }
    }

    [Theory]
    [InlineData(" \t\r\n\u0085\u2028")]
    [InlineData("<!--only--><?p?>")]
    public void Whitespace_and_misc_need_no_declaration(string subset)
    {
        foreach (bool bytes in new[] { false, true })
        using (var reader = Open(Document(subset), bytes))
        {
            while (reader.Read()) { }
            Assert.NotNull(reader.Dtd);
            Assert.Empty(reader.Dtd!.Elements);
        }
    }

    [Theory]
    [InlineData("text", "MalformedSubset")]
    [InlineData("&#32;", "MalformedSubset")]
    [InlineData("<!--a--b-->", "MalformedSubset")]
    [InlineData("<!--a--->", "MalformedSubset")]
    [InlineData("<!--\0-->", "MalformedSubset")]
    [InlineData("<!--\u0001-->", "MalformedSubset")]
    [InlineData("<?p \u007f?>", "MalformedSubset")]
    [InlineData("<?p \u009f?>", "MalformedSubset")]
    [InlineData("<?p \0?>", "MalformedSubset")]
    [InlineData("<?XmL?>", "MalformedSubset")]
    [InlineData("<?1bad?>", "MalformedSubset")]
    [InlineData("<![IGNORE[x]]>", "UnsupportedDtdProfile")]
    [InlineData("%p;", "UnsupportedDtdProfile")]
    [InlineData("<!ENTITY % p 'x'>", "UnsupportedDtdProfile")]
    [InlineData("<!ENTITY e SYSTEM 'urn:never'>", "UnsupportedDtdProfile")]
    public void Rejection_is_atomic_before_document_type(string misc, string error)
    {
        foreach (bool bytes in new[] { false, true })
        foreach (int buffer in new[] { 1, 7 })
        {
            using var reader = Open(Document("<!ELEMENT r EMPTY><!--ok--><?ok?>" + misc), bytes, buffer, entities: true);
            Assert.Equal(Enum.Parse<ParserErrorCode>(error), Assert.Throws<ParserFailure>(() =>
            {
                while (reader.Read()) Assert.NotEqual(CoreXmlNodeType.DocumentType, reader.NodeType);
            }).Code);
            Assert.Null(reader.Dtd);
            Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
        }
    }

    [Fact]
    public void Comment_and_pi_callbacks_receive_normalized_eols()
    {
        using var input = new ParserInput(new StringReader("<!--a\r\nb\r\u0085c\u0085d\u2028e--><?p a\r\nb\r\u0085c\u0085d\u2028e?>"), xml11: true, bufferSize: 1);
        // Isolated subset scanner starts after the enclosing document declaration.
        input.Xml11DeclarationComplete = true;
        var comments = new List<string>();
        var pis = new List<string>();
        var subset = new InternalSubsetReader(input, (value, _) => comments.Add(value),
            (_, value, _) => pis.Add(value), xml11ElementDeclarations: true);
        subset.ReadModel();
        Assert.Equal(new[] { "a\nb\nc\nd\ne" }, comments, StringComparer.Ordinal);
        Assert.Equal(comments, pis);
    }

    [Fact]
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
                Assert.Equal(CoreXmlReadState.EndOfFile, reader.ReadState);
            }
            else
            {
                Assert.Equal(ParserErrorCode.DocumentLimit, Assert.Throws<ParserFailure>(() =>
                {
                    while (reader.Read()) Assert.NotEqual(CoreXmlNodeType.DocumentType, reader.NodeType);
                }).Code);
                Assert.Null(reader.Dtd);
            }
        }
    }

    [Fact]
    public void Default_xml11_profile_still_prohibits_doctype()
    {
        foreach (bool bytes in new[] { false, true })
        {
            string xml = Document("<!--ok--><?p?><!ELEMENT r EMPTY>");
            using var reader = bytes
                ? new CandidateXmlReader(new MemoryStream(Encoding.UTF8.GetBytes(xml)), xml11: true, historicalExperimentalSemantics: true)
                : new CandidateXmlReader(new StringReader(xml), xml11: true, historicalExperimentalSemantics: true);
            Assert.Equal(ParserErrorCode.DtdProhibited, Assert.Throws<ParserFailure>(() =>
            {
                while (reader.Read()) Assert.NotEqual(CoreXmlNodeType.DocumentType, reader.NodeType);
            }).Code);
            Assert.Null(reader.Dtd);
        }
    }

    [CorpusFact, Trait("Category", "Corpus")]
    public void Pinned_IBM_unused_entity_is_admitted_not_included()
    {
        string root = CorpusRepository.CorpusRoot;
        Assert.True(Path.IsPathFullyQualified(root));
        byte[] original = File.ReadAllBytes(Path.Combine(root, "ibm", "xml-1.1", "valid", "P02", "ibm02v03.xml"));
        Assert.Equal(656, original.Length);
        Assert.Equal("d6fc7082792a3b2e7f89c3bf07397ebe0d2618616e2b58e233c93f2454e90590",
            Convert.ToHexString(SHA256.HashData(original)).ToLowerInvariant());
        Assert.DoesNotContain("&data;", Encoding.UTF8.GetString(original));
        foreach (int buffer in new[] { 1, 7 })
        using (var reader = new CandidateXmlReader(new MemoryStream(original), xml11: true,
            xml11ElementDeclarations: true, xml11TextEntities: true, bufferSize: buffer, entityLimit: 1, historicalExperimentalSemantics: true))
        {
            while (reader.Read())
                Assert.DoesNotContain(reader.NodeType, new[] { CoreXmlNodeType.Text, CoreXmlNodeType.EntityReference, CoreXmlNodeType.Comment, CoreXmlNodeType.ProcessingInstruction });
            Assert.NotNull(reader.Dtd);
            Assert.True(reader.Dtd!.Entities.ContainsKey(("data", false)));
            Assert.Equal(CoreXmlReadState.EndOfFile, reader.ReadState);
        }
    }

    private static CandidateXmlReader Open(string xml, bool bytes, int buffer = 1, bool attributes = false,
        bool models = false, bool entities = false, long documentLimit = 16 * 1024 * 1024)
        => bytes
            ? new CandidateXmlReader(new MemoryStream(Encoding.UTF8.GetBytes(xml)), xml11: true,
                xml11ElementDeclarations: true, xml11SimpleAttributes: attributes, xml11ContentModels: models,
                xml11TextEntities: entities, bufferSize: buffer, documentLimit: documentLimit, entityLimit: 1, historicalExperimentalSemantics: true)
            : new CandidateXmlReader(new StringReader(xml), xml11: true,
                xml11ElementDeclarations: true, xml11SimpleAttributes: attributes, xml11ContentModels: models,
                xml11TextEntities: entities, bufferSize: buffer, documentLimit: documentLimit, entityLimit: 1, historicalExperimentalSemantics: true);
}
