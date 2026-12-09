using System.Security.Cryptography;
using System.Text;
using System.Text.Xml.Internal.Reader;
using System.Text.Xml;
using System.Xml.Linq;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class CandidateXml11ElementProfileTests
{
    private const string Declaration = "<?xml version='1.1'?>";

    // Original archive xmlconf/eduni/xml-1.1 inputs, not transformed fixtures.
    [CorpusFact, Trait("Category", "Corpus")]
    public void Original_element_only_documents_have_independent_value_and_body_failure_oracles()
    {
        string root = CorpusRepository.CorpusRoot;
        Assert.True(Path.IsPathFullyQualified(root));
        byte[] catalogBytes = Pinned(root, "xml11.xml", 13748,
            "b37e310e974b07b0084215932dfe591b969035da84787af122a9877a85923d96");
        var catalog = XElement.Parse(new UTF8Encoding(false, true).GetString(catalogBytes));
        (string Id, int Length, string Hash, bool Latin1, string? Value)[] pins =
        [
            ("007", 103, "aad26bfbc3ad3d9c0623172624d23cba4072d859e5192ec8faf61b2fcad1fd88", false, ""),
            ("011", 164, "15815488e756b37987440eec1da0abab141390ce37c54404810fd49b64c9e5cb", true, null),
            ("013", 157, "6c0d54a77b715270492700edb1ba48a06a3acdcbe22c6a45b746d5d7eccd67e8", true, null),
            ("023", 224, "56496ddc63a8106123601695df8f933aed8ec4e48eece2eb3c901222cee9b6f8", true, "\n"),
            ("025", 206, "06668b02a09bc95e4c6472bd8524f3e882aede534a675342e1319f535d54940c", false, "\n"),
            ("027", 216, "bef0f26d2372d1fbbd6917c747edcbfa05f0eb0fdb461835f63654dd2d6d17da", true, "\n"),
            ("029", 197, "c2fd654e6cdd86ef1de32018b753e0c590fbc24e710f3bce1ba7f68908d15c67", false, "\n\n"),
            ("043", 213, "95d60ea746f92c946bec97082220be8c7bed22839e5fb5c8ea1d15da6280c8c5", true, "\f"),
            ("045", 248, "3fa252363c9c494438f34684725262bb8335a83020ec37e9baf858d69aa386ba", true, "\u008c")
        ];
        foreach (var pin in pins)
        {
            var entry = Assert.Single(catalog.Elements("TEST"), e => string.Equals((string?)e.Attribute("ID"), "rmt-" + pin.Id, StringComparison.Ordinal));
            Assert.Equal(pin.Id + ".xml", (string?)entry.Attribute("URI"));
            Assert.Equal("1.1", (string?)entry.Attribute("VERSION"));
            Assert.Equal("XML1.1", (string?)entry.Attribute("RECOMMENDATION"));
            Assert.Null(entry.Attribute("EDITION"));
            Assert.Equal(pin.Value is null ? "not-wf" : "valid", (string?)entry.Attribute("TYPE"));
            byte[] original = Pinned(root, pin.Id + ".xml", pin.Length, pin.Hash);
            // Independent decoding only for TextReader; Stream receives the untouched bytes.
            string decoded = (pin.Latin1 ? Encoding.Latin1 : new UTF8Encoding(false, true)).GetString(original);
            Assert.StartsWith("<?xml version=\"1.1\"", decoded);
            Assert.Contains("<!ELEMENT foo ANY>", decoded);
            foreach (bool bytes in new[] { false, true })
            foreach (int buffer in new[] { 1, 7 })
            {
                using var stream = new MemoryStream(original, writable: false);
                using var text = new StringReader(decoded);
                using var reader = bytes
                    ? new CandidateXmlReader(stream, allowDtd: false, xml11: true, xml11ElementDeclarations: true, bufferSize: buffer, historicalExperimentalSemantics: true)
                    : new CandidateXmlReader(text, allowDtd: false, xml11: true, xml11ElementDeclarations: true, bufferSize: buffer, historicalExperimentalSemantics: true);
                bool doctype = false, element = false;
                var value = new StringBuilder();
                void ReadAll()
                {
                    while (reader.Read())
                    {
                        if (reader.NodeType == CoreXmlNodeType.DocumentType)
                        {
                            Assert.Equal("foo", reader.Name);
                            Assert.NotNull(reader.Dtd);
                            doctype = true;
                        }
                        if (reader.NodeType == CoreXmlNodeType.Element)
                        {
                            Assert.True(doctype);
                            Assert.Equal("foo", reader.Name);
                            element = true;
                            if (reader.IsEmptyElement) break; // Trailing document whitespace is not root content.
                        }
                        if (element && reader.NodeType is (CoreXmlNodeType.Text or CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace))
                            value.Append(reader.Value);
                        if (reader.NodeType == CoreXmlNodeType.EndElement) break;
                    }
                }
                if (pin.Value is null)
                {
                    var error = Assert.Throws<ParserFailure>(ReadAll);
                    Assert.Equal(ParserErrorCode.MalformedSubset, error.Code); // Shared character lexer, here reading body text.
                    Assert.StartsWith("Invalid XML character.", error.Message);
                    Assert.True(doctype); Assert.True(element); // Body, not DTD policy or decoding rejection.
                    Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
                }
                else
                {
                    ReadAll();
                    Assert.True(doctype); Assert.True(element);
                    Assert.Equal(pin.Value, value.ToString());
                    Drain(reader);
                    Assert.Equal(CoreXmlReadState.EndOfFile, reader.ReadState);
                }
                reader.Dispose();
                Assert.True(stream.CanRead);
            }
        }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Empty_is_not_validation_and_sources_are_borrowed(bool bytes)
    {
        const string xml = Declaration + "<!DOCTYPE r [<!ELEMENT r EMPTY>]><r>text<c/></r>";
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        using var text = new StringReader(xml);
        var reader = bytes
            ? new CandidateXmlReader(stream, xml11: true, xml11ElementDeclarations: true, historicalExperimentalSemantics: true)
            : new CandidateXmlReader(text, xml11: true, xml11ElementDeclarations: true, historicalExperimentalSemantics: true);
        var names = new List<string>();
        var values = new List<string>();
        while (reader.Read())
        {
            if (reader.NodeType == CoreXmlNodeType.Element) names.Add(reader.Name);
            if (reader.NodeType == CoreXmlNodeType.Text) values.Add(reader.Value);
        }
        Assert.Equal(new[] { "r", "c" }, names, StringComparer.Ordinal);
        Assert.Equal(new[] { "text" }, values, StringComparer.Ordinal);
        reader.Dispose();
        Assert.True(stream.CanRead);
        Assert.Equal(bytes ? '<' : -1, text.Read()); // Throws if the borrowed TextReader was disposed.
    }

    [Theory]
    [InlineData("<!ENTITY e 'v'>")]
    [InlineData("<!ATTLIST r a CDATA #IMPLIED>")]
    [InlineData("<!NOTATION n SYSTEM 'urn:n'>")]
    [InlineData("<!ENTITY % p '<!ELEMENT r ANY>'>%p;")]
    [InlineData("%p;")]
    [InlineData("<!ELEMENT r (c*)>")]
    [InlineData("<!ELEMENT r (#PCDATA)>")]
    public void Unadmitted_subset_fails_before_model_publication(string subset)
    {
        foreach (bool bytes in new[] { false, true })
        {
            using var reader = Open(Declaration + "<!DOCTYPE r [<!ELEMENT r ANY>" + subset + "]><r/>", bytes);
            var error = Assert.Throws<ParserFailure>(() => Drain(reader));
            Assert.Equal(ParserErrorCode.UnsupportedDtdProfile, error.Code);
            Assert.Null(reader.Dtd);
            Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
        }
    }

    [Fact]
    public void Subset_misc_uses_shared_grammar_without_document_nodes()
    {
        foreach (bool bytes in new[] { false, true })
        {
            using var reader = Open(Declaration +
                "<!DOCTYPE r [<!-- &missing; %p; --><?note a\r\u0085b\u2028&#12;?>"
                + "<!ELEMENT r ANY><!--end--><?empty?>]><r/>", bytes);
            var instructions = new List<(string, string)>();
            reader.InternalSubsetProcessingInstruction = (target, value) => instructions.Add((target, value));
            while (reader.Read())
                Assert.DoesNotContain(reader.NodeType, new[] { CoreXmlNodeType.Comment, CoreXmlNodeType.ProcessingInstruction });
            Assert.NotNull(reader.Dtd);
            Assert.Equal(new[] { ("note", "a\nb\n&#12;"), ("empty", "") }, instructions);
            Assert.Equal(CoreXmlReadState.EndOfFile, reader.ReadState);
        }
    }

    [Theory]
    [InlineData("<!--a--b-->")]
    [InlineData("<!--a--->")]
    [InlineData("<?XmL data?>")]
    [InlineData("<?a:b data?>")]
    [InlineData("<!--\u000c-->")]
    [InlineData("<?note \u007f?>")]
    public void Malformed_subset_misc_is_not_a_policy_refusal(string subset)
    {
        foreach (bool bytes in new[] { false, true })
        {
            using var reader = Open(Declaration + "<!DOCTYPE r [" + subset + "]><r/>", bytes);
            Assert.Equal(string.Equals(subset, "<?a:b data?>", StringComparison.Ordinal) ? ParserErrorCode.ColonInProcessingInstructionTarget : ParserErrorCode.MalformedSubset,
                Assert.Throws<ParserFailure>(() => Drain(reader)).Code);
            Assert.Null(reader.Dtd);
            Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
        }
    }

    [Theory]
    [InlineData("SYSTEM 'urn:not-loaded'")]
    [InlineData("PUBLIC 'sample' 'urn:not-loaded'")]
    public void External_identifier_is_policy_exclusion_not_an_element_declaration(string identifier)
    {
        using var reader = Open(Declaration + "<!DOCTYPE r " + identifier + "><r/>", true);
        Assert.Equal(ParserErrorCode.ExternalResource, Assert.Throws<ParserFailure>(() => Drain(reader)).Code);
        Assert.True(reader.HasExternalSubset);
        Assert.Null(reader.Dtd);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Default_xml11_still_prohibits_dtd_and_opt_in_retains_quota(bool bytes)
    {
        string xml = Declaration + "<!DOCTYPE r [<!ELEMENT r ANY>]><r/>";
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        using var text = new StringReader(xml);
        using var reader = bytes ? new CandidateXmlReader(stream, xml11: true, historicalExperimentalSemantics: true)
            : new CandidateXmlReader(text, xml11: true, historicalExperimentalSemantics: true);
        Assert.Equal(ParserErrorCode.DtdProhibited, Assert.Throws<ParserFailure>(() => Drain(reader)).Code);
        Assert.Null(reader.Dtd);
        using var limited = Open(xml, bytes, 24);
        Assert.Equal(ParserErrorCode.DocumentLimit, Assert.Throws<ParserFailure>(() => Drain(limited)).Code);
    }

    [Theory]
    [InlineData(false, false)] [InlineData(false, true)] [InlineData(true, true)]
    public void Invalid_combinations_do_not_read_sources(bool xml11, bool allowDtd)
    {
        using var text = new UnreadText();
        using var stream = new UnreadStream();
        Assert.Throws<ArgumentException>(() => new CandidateXmlReader(text, xml11: xml11,
            allowDtd: allowDtd, xml11ElementDeclarations: true, historicalExperimentalSemantics: true));
        Assert.Throws<ArgumentException>(() => new CandidateXmlReader(stream, xml11: xml11,
            allowDtd: allowDtd, xml11ElementDeclarations: true, historicalExperimentalSemantics: true));
        Assert.Equal(0, text.Reads); Assert.Equal(0, stream.Reads);
    }

    private sealed class UnreadText : StringReader
    {
        internal int Reads;
        internal UnreadText() : base(Declaration + "<r/>") { }
        public override int Read(char[] buffer, int index, int count) { Reads++; throw new InvalidOperationException("Unexpected read"); }
        public override int Read(Span<char> buffer) { Reads++; throw new InvalidOperationException("Unexpected read"); }
        public override int Read() { Reads++; throw new InvalidOperationException("Unexpected read"); }
    }
    private sealed class UnreadStream : MemoryStream
    {
        internal int Reads;
        public override int Read(byte[] buffer, int offset, int count) { Reads++; throw new InvalidOperationException("Unexpected read"); }
        public override int Read(Span<byte> buffer) { Reads++; throw new InvalidOperationException("Unexpected read"); }
        public override int ReadByte() { Reads++; throw new InvalidOperationException("Unexpected read"); }
    }
    private static CandidateXmlReader Open(string xml, bool bytes, long limit = 4096) => bytes
        ? new CandidateXmlReader(new MemoryStream(Encoding.UTF8.GetBytes(xml)), documentLimit: limit,
            allowDtd: false, xml11: true, xml11ElementDeclarations: true, bufferSize: 1, historicalExperimentalSemantics: true)
        : new CandidateXmlReader(new StringReader(xml), documentLimit: limit,
            allowDtd: false, xml11: true, xml11ElementDeclarations: true, bufferSize: 1, historicalExperimentalSemantics: true);
    private static byte[] Pinned(string root, string name, int length, string hash)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(root, "eduni/xml-1.1", name));
        Assert.Equal(length, data.Length);
        Assert.Equal(hash, Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant());
        return data;
    }
    private static void Drain(CoreXmlReader reader) { while (reader.Read()) { } }
}
