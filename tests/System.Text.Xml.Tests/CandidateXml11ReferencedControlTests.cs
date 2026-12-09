using System.Security.Cryptography;
using System.Text;
using System.Text.Xml.Internal.Reader;
using System.Text.Xml;
using System.Xml.Linq;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class CandidateXml11ReferencedControlTests
{
    private const string Declaration = "<?xml version='1.1'?>";

    [CorpusFact, Trait("Category", "Corpus")]
    public void Original_rmt_054_includes_actual_form_feed_not_reference_spelling()
    {
        string root = CorpusRepository.CorpusRoot;
        Assert.True(Path.IsPathFullyQualified(root));
        byte[] Pin(string path, int length, string hash)
        {
            byte[] data = File.ReadAllBytes(Path.Combine(root, "eduni", "xml-1.1", path));
            Assert.Equal(length, data.Length);
            Assert.Equal(hash, Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant());
            return data;
        }
        var catalog = XElement.Parse(Encoding.UTF8.GetString(Pin("xml11.xml", 13748,
            "b37e310e974b07b0084215932dfe591b969035da84787af122a9877a85923d96")));
        var entry = Assert.Single(catalog.Elements("TEST"), e => string.Equals((string?)e.Attribute("ID"), "rmt-054", StringComparison.Ordinal));
        foreach (var pair in new[] { ("URI", "054.xml"), ("OUTPUT", "out/054.xml"), ("TYPE", "valid"),
            ("VERSION", "1.1"), ("RECOMMENDATION", "XML1.1"), ("SECTIONS", "4.3.2") })
            Assert.Equal(pair.Item2, (string?)entry.Attribute(pair.Item1));
        Assert.Null(entry.Attribute("EDITION"));
        byte[] original = Pin("054.xml", 497, "cafc882dbe72d95c4eb76694c862dfb23ec3fcf1a80eee3fa3b75ddad3675bfd");
        Assert.Equal("<?xml version=\"1.1\"?><foo>&#12;</foo>", Encoding.UTF8.GetString(Pin("out/054.xml", 37,
            "5d710d2abb208abdbdbfc46a7f38c8f6792701fc208cbefcdd9a81b29d4ce0fd")));
        foreach (bool bytes in new[] { false, true })
        foreach (int buffer in new[] { 1, 7 })
        {
            using var reader = Open(Encoding.Latin1.GetString(original), bytes, buffer, original: original);
            Assert.Equal("\u000c", Content(reader));
            Assert.Equal(CoreXmlReadState.EndOfFile, reader.ReadState);
        }
    }

    // XML 1.1 ed2 §2.2 [2]/[2a], §4.4.2 and §4.5; dated normative capture:
    // /var/tmp/stx-xml11-ed2-evidence-loop11.html. These are value, not canonical-output or validity oracles.
    [Fact]
    public void Referenced_C0_C1_boundaries_survive_direct_and_replacement_paths()
    {
        foreach (int scalar in Enumerable.Range(1, 32).Concat(Enumerable.Range(0x7e, 35)))
        foreach (bool bytes in new[] { false, true })
        foreach (int buffer in new[] { 1, 7 })
        {
            string reference = "&#x" + scalar.ToString("X", System.Globalization.CultureInfo.InvariantCulture) + ";";
            string value = char.ConvertFromUtf32(scalar);
            string xml = Declaration + "<!DOCTYPE r [<!ENTITY e '" + reference + "'>]>" +
                "<r direct='" + reference + "' expanded='&e;'>" + reference + "&e;</r>";
            using var reader = Open(xml, bytes, buffer);
            Assert.Equal(value + value, Content(reader, value, scalar is 9 or 10 or 13 ? " " : value));
        }
    }

    [Fact]
    public void Raw_restricted_characters_and_numeric_NUL_remain_syntax_failures()
    {
        foreach (int scalar in Enumerable.Range(0, 32).Concat(Enumerable.Range(0x7f, 33)))
        {
            bool restricted = scalar is >= 1 and <= 8 or 11 or 12 or >= 14 and <= 31
                or >= 0x7f and <= 0x84 or >= 0x86 and <= 0x9f;
            if (scalar != 0 && !restricted) continue;
            foreach (string body in new[] { "<r>" + (char)scalar + "</r>", "<r a='" + (char)scalar + "'/>",
                "<!DOCTYPE r [<!ENTITY e '" + (char)scalar + "'>]><r>&e;</r>" })
            foreach (bool bytes in new[] { false, true })
            {
                using var reader = Open(Declaration + body, bytes, 1);
                Assert.Equal(ParserErrorCode.MalformedSubset,
                    Assert.Throws<ParserFailure>(() => Content(reader)).Code);
                Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
            }
        }
        foreach (string body in new[] { "<r>&#0;</r>", "<r a='&#x0;'/>",
            "<!DOCTYPE r [<!ENTITY e '&#0;'>]><r>&e;</r>" })
        foreach (bool bytes in new[] { false, true })
        {
            using var reader = Open(Declaration + body, bytes, 1);
            Assert.Equal(ParserErrorCode.MalformedSubset, Assert.Throws<ParserFailure>(() => Content(reader)).Code);
        }
    }

    [Theory]
    [InlineData("<r>unchecked</r>")]
    [InlineData("<r>\u000c</r>")]
    [InlineData("<!DOCTYPE r [<!ENTITY e '&#12;'>]><r>&e;</r>")]
    public void Unchecked_preloaded_frames_are_not_profile_authority(string fragment)
    {
        using var reader = Open(Declaration + "<r/>", false, 1);
        reader.Input.PushEntity(new EntityDefinition("unchecked", false, fragment));
        Assert.Equal(ParserErrorCode.UnsupportedDtdProfile, Assert.Throws<ParserFailure>(() => Content(reader)).Code);
        Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
        Assert.Null(reader.Dtd);
    }

    [CorpusFact, Trait("Category", "Corpus")]
    public void Original_IBM_comment_after_unused_entity_is_admitted()
    {
        string root = CorpusRepository.CorpusRoot;
        Assert.True(Path.IsPathFullyQualified(root));
        byte[] original = File.ReadAllBytes(Path.Combine(root, "ibm", "xml-1.1", "valid", "P02", "ibm02v03.xml"));
        Assert.Equal(656, original.Length);
        Assert.Equal("d6fc7082792a3b2e7f89c3bf07397ebe0d2618616e2b58e233c93f2454e90590",
            Convert.ToHexString(SHA256.HashData(original)).ToLowerInvariant());
        string xml = Encoding.UTF8.GetString(original);
        Assert.Contains("<!-- This test case", xml);
        Assert.Contains("<root/>", xml); // Entity is unused; do not claim this witnesses inclusion.
        foreach (bool bytes in new[] { false, true })
        foreach (int buffer in new[] { 1, 7 })
        {
            using var reader = Open(xml, bytes, buffer, original: original);
            Assert.Equal("", Content(reader));
            Assert.NotNull(reader.Dtd);
            Assert.Equal(CoreXmlReadState.EndOfFile, reader.ReadState);
        }
    }

    [Theory]
    [InlineData(0x20, " ", " ")]
    [InlineData(0x7e, "~", "~")]
    [InlineData(0x85, "\n", " ")]
    [InlineData(0xa0, "\u00a0", "\u00a0")]
    public void Raw_nonrestricted_boundary_neighbors_remain_legal(int scalar, string content, string attribute)
    {
        foreach (bool bytes in new[] { false, true })
        foreach (int buffer in new[] { 1, 7 })
        {
            string raw = char.ConvertFromUtf32(scalar);
            using var reader = Open(Declaration + "<!DOCTYPE r [<!ENTITY e '" + raw + "'>]>" +
                "<r direct='" + raw + "' expanded='&e;'>" + raw + "&e;</r>", bytes, buffer);
            Assert.Equal(content + content, Content(reader, attribute, attribute));
        }
    }

    [Fact]
    public void Non_text_profile_still_excludes_referenced_control_entity()
    {
        foreach (bool bytes in new[] { false, true })
        {
            using var reader = Open(Declaration + "<!DOCTYPE r [<!ENTITY e '&#12;'>]><r>&e;</r>", bytes, 1, entities: false);
            Assert.Equal(ParserErrorCode.UnsupportedDtdProfile, Assert.Throws<ParserFailure>(() => Content(reader)).Code);
            Assert.Null(reader.Dtd);
        }
    }

    private static CandidateXmlReader Open(string xml, bool bytes, int buffer, bool entities = true, byte[]? original = null)
        => bytes ? new CandidateXmlReader(new MemoryStream(original ?? Encoding.UTF8.GetBytes(xml)),
            xml11: true, xml11ElementDeclarations: true, xml11TextEntities: entities, bufferSize: buffer, historicalExperimentalSemantics: true)
        : new CandidateXmlReader(new StringReader(xml), xml11: true, xml11ElementDeclarations: true,
            xml11TextEntities: entities, bufferSize: buffer, historicalExperimentalSemantics: true);

    private static string Content(CandidateXmlReader reader, string? direct = null, string? expanded = null)
    {
        var value = new StringBuilder();
        while (reader.Read())
        {
            if (reader.NodeType == CoreXmlNodeType.Element && direct is not null)
            {
                Assert.Equal(direct, reader.GetAttribute("direct"));
                Assert.Equal(expanded, reader.GetAttribute("expanded"));
            }
            if (reader.Depth > 0 && reader.NodeType is CoreXmlNodeType.Text or CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace)
                value.Append(reader.Value);
        }
        return value.ToString();
    }
}
