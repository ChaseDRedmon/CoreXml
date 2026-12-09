using System.Security.Cryptography;
using System.Text;
using System.Text.Xml.Internal.Reader;
using System.Text.Xml;
using System.Xml.Linq;
using Xunit;

namespace SystemTextXml.Tests;

// Independent literal oracles: System.Xml is not an XML 1.1 oracle.
public sealed class CandidateXml11ProfileTests
{
    private const string Declaration = "<?xml version='1.1'?>";

    [Theory]
    [InlineData(false, 1)] [InlineData(true, 1)]
    [InlineData(false, 7)] [InlineData(true, 7)]
    public void Restricted_characters_require_references(bool bytes, int buffer)
    {
        // XML 1.1 REC second edition [2a], including every range endpoint/interior.
        foreach (int scalar in Enumerable.Range(1, 8).Concat(Enumerable.Range(0xB, 2))
            .Concat(Enumerable.Range(0xE, 0x12)).Concat(Enumerable.Range(0x7F, 6))
            .Concat(Enumerable.Range(0x86, 0x1A)))
        {
            string value = char.ConvertFromUtf32(scalar);
            foreach (string body in new[] { $"<r>{value}</r>", $"<r a='{value}'/>",
                $"<r><![CDATA[{value}]]></r>", $"<r><?p {value}?></r>", $"<r><!--{value}--></r>" })
                Reject(Declaration + body, bytes, buffer);
            foreach (string reference in new[] { $"&#{scalar};", $"&#x{scalar:X};" })
            {
                using var reader = Open(Declaration + $"<r a='{reference}'>{reference}</r>", bytes, buffer);
                Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.XmlDeclaration, reader.NodeType);
                Assert.True(reader.Read()); Assert.Equal(value, reader.GetAttribute("a"));
                Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.Text, reader.NodeType); Assert.Equal(value, reader.Value);
                Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.EndElement, reader.NodeType);
                Assert.False(reader.Read());
            }
        }
        foreach (string reference in new[] { "&#0;", "&#xD800;", "&#xFFFE;", "&#xFFFF;", "&#x110000;" })
            Reject(Declaration + $"<r>{reference}</r>", bytes, buffer);
        foreach (string value in new[] { "\0", "\uFFFE", "\uFFFF" })
            Reject(Declaration + $"<r>{value}</r>", bytes, buffer);
    }

    [Theory]
    [InlineData(false, 1)] [InlineData(true, 1)]
    [InlineData(false, 7)] [InlineData(true, 7)]
    public void Physical_line_endings_normalize_before_parsing_but_references_do_not(bool bytes, int buffer)
    {
        foreach (string lineEnd in new[] { "\u0085", "\u2028", "\r\u0085", "\r\n", "\r" })
        {
            using var reader = Open(Declaration + $"<r{lineEnd}a='x{lineEnd}y'>x{lineEnd}y" +
                $"<![CDATA[x{lineEnd}y]]><?p x{lineEnd}y?></r>", bytes, buffer);
            Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.XmlDeclaration, reader.NodeType);
            Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.Element, reader.NodeType);
            Assert.Equal("x y", reader.GetAttribute("a"));
            foreach (var type in new[] { CoreXmlNodeType.Text, CoreXmlNodeType.CDATA, CoreXmlNodeType.ProcessingInstruction })
            {
                Assert.True(reader.Read()); Assert.Equal(type, reader.NodeType); Assert.Equal("x\ny", reader.Value);
            }
            Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.EndElement, reader.NodeType);
            Assert.False(reader.Read());
        }
        using (var crLs = Open(Declaration + "<r>x\r\u2028y</r>", bytes, buffer))
        {
            Assert.True(crLs.Read()); Assert.True(crLs.Read()); Assert.True(crLs.Read());
            Assert.Equal("x\n\ny", crLs.Value); // CR+LS is two line ends, unlike CR+NEL.
            Assert.True(crLs.Read()); Assert.False(crLs.Read());
        }
        // References are not expanded into markup whitespace.
        Reject(Declaration + "<r&#x85;a='v'/>", bytes, buffer);
        const string references = "&#xD;&#x85;&#x2028;&#xA;&#x9;";
        using var referenced = Open(Declaration + $"<r a='{references}'>{references}</r>", bytes, buffer);
        Assert.True(referenced.Read()); Assert.True(referenced.Read());
        Assert.Equal("\r\u0085\u2028\n\t", referenced.GetAttribute("a"));
        Assert.True(referenced.Read()); Assert.Equal("\r\u0085\u2028\n\t", referenced.Value);
        Assert.True(referenced.Read()); Assert.False(referenced.Read());
    }

    [Theory]
    [InlineData(false, 1)] [InlineData(true, 1)]
    [InlineData(false, 7)] [InlineData(true, 7)]
    public void Explicit_profile_requires_initial_11_declaration_and_does_not_change_xml10(bool bytes, int buffer)
    {
        foreach (string xml in new[] { "<r/>", "<?xml version='1.0'?><r/>",
            " <?xml version='1.1'?><r/>", "<!--c-->" + Declaration + "<r/>",
            "<?xml version='1.2'?><r/>", "<?xml\u0085version='1.1'?><r/>",
            "<?xml\u2028version='1.1'?><r/>", "<?xml version\u0085='1.1'?><r/>",
            "<?xml version='1.1'\u0085encoding='utf-8'?><r/>",
            "<?xml version='1.1'\u2028encoding='utf-8'?><r/>", "<?xml version='1.99'?><r/>",
            "\u0085" + Declaration + "<r/>", "\u2028" + Declaration + "<r/>" })
        {
            using var excluded = Open(xml, bytes, buffer);
            Assert.False(excluded.Xml11VersionEstablished);
            Assert.Equal(ParserErrorCode.UnsupportedXml11Profile,
                Assert.Throws<ParserFailure>(() => Drain(excluded)).Code);
            Assert.False(excluded.Xml11VersionEstablished);
            Assert.Equal(CoreXmlReadState.Error, excluded.ReadState);
        }
        // Malformed version/declaration grammar is not a profile selection exclusion.
        foreach (string xml in new[] { "<?xml version='2.0'?><r/>", "<?xml version='1.x'?><r/>",
            "<?xml version='1.'?><r/>", "<?xml version='1.0' extra='x'?><r/>",
            "<?xml encoding='utf-8' version='1.0'?><r/>", "<?xml version='1.0' standalone='maybe'?><r/>" })
            Reject(xml, bytes, buffer);
        using (var reader = Open("<r>\u0085\u2028</r>", bytes, buffer, xml11: false))
        {
            Assert.True(reader.Read()); Assert.True(reader.Read());
            Assert.Equal("\u0085\u2028", reader.Value); Assert.True(reader.Read()); Assert.False(reader.Read());
        }
        // XML10 Fifth §2.8 permits numeric 1.* without selecting XML11 semantics.
        foreach (string version in new[] { "1.0", "1.1", "1.2", "1.99" })
        {
            string declaration = $"<?xml version='{version}'?>";
            using var reader = Open(declaration + "<r a='\u0085\u2028'>\u0085\u2028</r>", bytes, buffer, xml11: false);
            Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.XmlDeclaration, reader.NodeType);
            Assert.False(reader.Xml11VersionEstablished);
            Assert.True(reader.Read()); Assert.Equal("\u0085\u2028", reader.GetAttribute("a"));
            Assert.True(reader.Read()); Assert.Equal("\u0085\u2028", reader.Value);
            Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.EndElement, reader.NodeType);
            Assert.False(reader.Read());
            Reject(declaration + "<r>&#x1;</r>", bytes, buffer, xml11: false);
            Reject(declaration + "<r xmlns:p='urn:p'><c xmlns:p=''/></r>", bytes, buffer, xml11: false);
        }
        Reject("<r>&#x1;</r>", bytes, buffer, xml11: false);
        Reject("<r xmlns:p='urn:p'><c xmlns:p=''/></r>", bytes, buffer, xml11: false);
    }

    [Theory]
    [InlineData(false, 1)] [InlineData(true, 1)]
    [InlineData(false, 7)] [InlineData(true, 7)]
    public void Version_establishment_requires_declaration_and_encoding_commit(bool bytes, int buffer)
    {
        using (var reader = Open(Declaration + "<r><c></r>", bytes, buffer))
        {
            Assert.False(reader.Xml11VersionEstablished);
            Assert.True(reader.Read());
            Assert.Equal(CoreXmlNodeType.XmlDeclaration, reader.NodeType);
            Assert.True(reader.Xml11VersionEstablished);
            Assert.Equal(ParserErrorCode.MalformedDocument,
                Assert.Throws<ParserFailure>(() => Drain(reader)).Code);
            Assert.True(reader.Xml11VersionEstablished);
        }
        foreach (string xml in new[] { "<?xml version='1.1'", "<?xml version='1.1' standalone='maybe'?>" })
        {
            using var reader = Open(xml, bytes, buffer);
            Assert.Throws<ParserFailure>(() => Drain(reader));
            Assert.False(reader.Xml11VersionEstablished);
        }
        if (bytes)
        {
            using var reader = Open("<?xml version='1.1' encoding='utf-16'?><r/>", true, buffer);
            Assert.Equal(ParserErrorCode.InvalidEncoding, Assert.Throws<ParserFailure>(() => Drain(reader)).Code);
            Assert.False(reader.Xml11VersionEstablished);
        }
    }

    [Theory]
    [InlineData(false, 1)] [InlineData(true, 1)]
    [InlineData(false, 7)] [InlineData(true, 7)]
    public void Prefix_undeclaration_masks_mapping_then_restores_parent_scope(bool bytes, int buffer)
    {
        using var reader = Open(Declaration + "<r xmlns:p='urn:p'><c xmlns:p=''><e/></c><p:s/></r>", bytes, buffer);
        var resolver = (ICoreXmlNamespaceResolver)reader;
        Assert.True(reader.Read()); Assert.True(reader.Read());
        Assert.Equal("urn:p", reader.LookupNamespace("p"));
        Assert.True(reader.Read()); Assert.Equal("c", reader.Name);
        // An undeclared named prefix is absent, not bound to the empty URI.
        Assert.Null(reader.LookupNamespace("p"));
        foreach (var scope in new[] { CoreXmlNamespaceScope.Local, CoreXmlNamespaceScope.All, CoreXmlNamespaceScope.ExcludeXml })
            Assert.False(resolver.GetNamespacesInScope(scope).ContainsKey("p"));
        Assert.Null(resolver.LookupPrefix("urn:p")); Assert.Null(reader.LookupNamespace("unknown"));
        Assert.True(reader.Read()); Assert.Equal("e", reader.Name); Assert.Null(reader.LookupNamespace("p"));
        Assert.Null(resolver.LookupPrefix("urn:p"));
        Assert.False(resolver.GetNamespacesInScope(CoreXmlNamespaceScope.All).ContainsKey("p"));
        Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.EndElement, reader.NodeType);
        Assert.Null(reader.LookupNamespace("p"));
        Assert.True(reader.Read()); Assert.Equal("p:s", reader.Name); Assert.Equal("urn:p", reader.NamespaceURI);
        Assert.Equal("urn:p", reader.LookupNamespace("p"));
        Assert.True(reader.Read()); Assert.False(reader.Read());
        Reject(Declaration + "<r xmlns:p='urn:p'><c xmlns:p=''><p:e/></c></r>", bytes, buffer);
        Reject(Declaration + "<p:r/>", bytes, buffer);
        Reject(Declaration + "<r xmlns:xml=''/>", bytes, buffer);
        Reject(Declaration + "<r xmlns:xmlns=''/>", bytes, buffer);
        Reject(Declaration + "<r xmlns:p='urn:p'><c xmlns:p='' p:a='v'/></r>", bytes, buffer);
    }

    [Theory]
    [InlineData(false, 1)] [InlineData(true, 1)]
    [InlineData(false, 7)] [InlineData(true, 7)]
    public void Policy_failures_are_not_syntax_oracles_and_sources_remain_borrowed(bool bytes, int buffer)
    {
        foreach (string dtd in new[] { "<!DOCTYPE r>", "<!DOCTYPE r [<!ENTITY e 'v'>]>",
            "<!DOCTYPE r SYSTEM 'https://never-resolve.invalid/no'>", "<!DOCTYPE r SYSTEM 'file:///never-read'>" })
        {
            using var reader = Open(Declaration + dtd + "<r/>", bytes, buffer);
            Assert.Equal(ParserErrorCode.DtdProhibited, Assert.Throws<ParserFailure>(() => Drain(reader)).Code);
        }
        using (var reader = Open(Declaration + "<r>123456789</r>", bytes, buffer, documentLimit: 24))
            Assert.Equal(ParserErrorCode.DocumentLimit, Assert.Throws<ParserFailure>(() => Drain(reader)).Code);
        using (var reader = Open(Declaration + "<r><c/></r>", bytes, buffer, depth: 1))
            Assert.Equal(ParserErrorCode.ElementNestingLimit, Assert.Throws<ParserFailure>(() => Drain(reader)).Code);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(Declaration + "<r/>"));
        using var text = new StringReader(Declaration + "<r/>");
        var borrowed = bytes ? new CandidateXmlReader(stream, allowDtd: false, xml11: true, historicalExperimentalSemantics: true)
            : new CandidateXmlReader(text, allowDtd: false, xml11: true, historicalExperimentalSemantics: true);
        Drain(borrowed); borrowed.Dispose();
        if (bytes) { Assert.True(stream.CanRead); stream.Position = 0; Assert.Equal('<', stream.ReadByte()); }
        else Assert.Equal(-1, text.Read());
    }

    [CorpusFact, Trait("Category", "Corpus")]
    public void Original_dtd_free_xml11_names_and_ns11_negatives_keep_byte_pins()
    {
        string root = CorpusRepository.CorpusRoot;
        Assert.True(Path.IsPathFullyQualified(root));
        var catalogs = new Dictionary<string, XElement>(StringComparer.Ordinal);
        foreach (var catalog in new[]
        {
            (Path: "eduni/xml-1.1/xml11.xml", Length: 13748,
                Hash: "b37e310e974b07b0084215932dfe591b969035da84787af122a9877a85923d96"),
            (Path: "eduni/namespaces/1.1/rmt-ns11.xml", Length: 1405,
                Hash: "db8718f72429caf857485107ef08d7d7176ae776e7c9852b1c7ded52d7512827")
        })
        {
            byte[] data = File.ReadAllBytes(Path.Combine(root, catalog.Path));
            Assert.Equal(catalog.Length, data.Length);
            Assert.Equal(catalog.Hash, Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant());
            catalogs.Add(Path.GetDirectoryName(catalog.Path)!, XElement.Parse(new UTF8Encoding(false, true).GetString(data)));
        }
        // XML1.1/NS1.1, VERSION=1.1, EDITION absent means all editions, not XML 1.0 edition 5.
        // TYPE=invalid is accepted nonvalidating; not-wf must fail on syntax, not policy.
        (string Path, int Length, string Hash, string? Name)[] pins =
        [
            ("eduni/xml-1.1/015.xml", 120, "3fae5be0331768cf55264fc467198f7d1c5cadd06b5870cb45f8ff50eae11959", "egg\u017F"),
            ("eduni/xml-1.1/017.xml", 133, "19bb46518b18b007cdf2592eed7a5135b986e807f2df9307c564cba1efcbce25", "\U0001D032"),
            ("eduni/xml-1.1/018.xml", 98, "3b33d59d0813128db1e35dd0c64dfa736b89eb6bb8c028ac8c84356c8e9e8e77", "\U000EFFFF"),
            ("eduni/xml-1.1/021.xml", 142, "12a2593b28a92d72af76f6eea891bbcfdfdfaa8bce6f1a0e7185dbd7d14e9e35", null),
            ("eduni/namespaces/1.1/005.xml", 148, "451b46ee52eac4855449d0e9902338f70a1290201db8a84c6cfaf198e6ce3949", null),
            ("eduni/namespaces/1.1/007.xml", 44, "f631bcbaee1fa38ae582dc24d4eb7a57600d4f9aeae61e0d68aa772cf579cdc3", null),
            ("eduni/namespaces/1.1/008.xml", 42, "2eb7b523be5a0ed53d3746bc8a3b02ae1f212c478ed58df5b5af7ab6c93fac91", null)
        ];
        foreach (var pin in pins)
        {
            var entry = Assert.Single(catalogs[Path.GetDirectoryName(pin.Path)!].Elements("TEST"),
                e => string.Equals((string?)e.Attribute("URI"), Path.GetFileName(pin.Path), StringComparison.Ordinal));
            Assert.Equal("1.1", (string?)entry.Attribute("VERSION"));
            Assert.Null(entry.Attribute("EDITION"));
            bool ns11 = pin.Path.Contains("namespaces");
            Assert.Equal(ns11 ? "NS1.1" : "XML1.1", (string?)entry.Attribute("RECOMMENDATION"));
            Assert.Equal(pin.Name is null ? "not-wf" : "invalid", (string?)entry.Attribute("TYPE"));
            string number = Path.GetFileNameWithoutExtension(pin.Path);
            Assert.Equal(ns11 ? (string.Equals(number, "005", StringComparison.Ordinal) ? "rmt-ns11-005" : $"ht-bh-ns11-{number}") : $"rmt-{number}",
                (string?)entry.Attribute("ID"));
            byte[] original = File.ReadAllBytes(Path.Combine(root, pin.Path));
            Assert.Equal(pin.Length, original.Length);
            Assert.Equal(pin.Hash, Convert.ToHexString(SHA256.HashData(original)).ToLowerInvariant());
            string text = new UTF8Encoding(false, true).GetString(original);
            Assert.StartsWith("<?xml version=\"1.1\"", text);
            Assert.DoesNotContain("<!DOCTYPE", text);
            foreach (bool bytes in new[] { false, true })
            foreach (int buffer in new[] { 1, 7 })
            {
                using var reader = bytes
                    ? new CandidateXmlReader(new MemoryStream(original, writable: false), allowDtd: false,
                        bufferSize: buffer, xml11: true, historicalExperimentalSemantics: true)
                    : Open(text, false, buffer);
                if (pin.Name is null)
                {
                    var error = Assert.Throws<ParserFailure>(() => Drain(reader));
                    // rmt-021: lexical Name failure; NS1.1: resolved/reserved bindings.
                    // Implementation classes, not catalog diagnostic precision.
                    Assert.Equal(ns11 ? ParserErrorCode.MalformedDocument : ParserErrorCode.MalformedSubset, error.Code);
                    Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
                    continue;
                }
                var elements = new List<string>();
                var kinds = new List<CoreXmlNodeType>();
                while (reader.Read())
                {
                    if (reader.NodeType != CoreXmlNodeType.Whitespace) kinds.Add(reader.NodeType);
                    switch (reader.NodeType)
                    {
                        case CoreXmlNodeType.XmlDeclaration: break;
                        case CoreXmlNodeType.Comment: break;
                        case CoreXmlNodeType.Whitespace: Assert.Equal("\n", reader.Value); break;
                        case CoreXmlNodeType.Element:
                            Assert.True(reader.IsEmptyElement); Assert.Equal(0, reader.AttributeCount);
                            Assert.Equal("", reader.NamespaceURI); elements.Add(reader.Name); break;
                        default: Assert.Fail($"Unexpected original node {reader.NodeType}"); break;
                    }
                }
                Assert.Equal(new[] { CoreXmlNodeType.XmlDeclaration, CoreXmlNodeType.Comment, CoreXmlNodeType.Element }, kinds);
                Assert.Equal(new[] { pin.Name }, elements, StringComparer.Ordinal);
            }
        }
    }

    private static CandidateXmlReader Open(string xml, bool bytes, int buffer, bool xml11 = true,
        long documentLimit = 4096, int depth = 64) => bytes
        ? new CandidateXmlReader(new MemoryStream(Encoding.UTF8.GetBytes(xml)), allowDtd: false,
            documentLimit: documentLimit, elementDepthLimit: depth, bufferSize: buffer, xml11: xml11, historicalExperimentalSemantics: true)
        : new CandidateXmlReader(new StringReader(xml), allowDtd: false,
            documentLimit: documentLimit, elementDepthLimit: depth, bufferSize: buffer, xml11: xml11, historicalExperimentalSemantics: true);

    private static void Drain(CoreXmlReader reader) { while (reader.Read()) { } }

    private static void Reject(string xml, bool bytes, int buffer, bool xml11 = true)
    {
        using var reader = Open(xml, bytes, buffer, xml11);
        var error = Assert.Throws<ParserFailure>(() => Drain(reader));
        Assert.Contains(error.Code, new[] { ParserErrorCode.MalformedDocument, ParserErrorCode.MalformedSubset,
            ParserErrorCode.TruncatedToken });
        Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
    }
}
