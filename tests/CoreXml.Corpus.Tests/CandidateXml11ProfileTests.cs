using System.Security.Cryptography;
using System.Text;
using CoreXml.Internal.Reader;
using System.Xml.Linq;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

// Independent literal oracles: System.Xml is not an XML 1.1 oracle.
public sealed class CandidateXml11ProfileTests
{
    private const string Declaration = "<?xml version='1.1'?>";
    [TestCase(false,1)] [TestCase(true,1)]
    [TestCase(false,7)] [TestCase(true,7)]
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
                reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.XmlDeclaration);
                reader.Read().ShouldBeTrue(); reader.GetAttribute("a").ShouldBe(value);
                reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.Text); reader.Value.ShouldBe(value);
                reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.EndElement);
                reader.Read().ShouldBeFalse();
            }
        }
        foreach (string reference in new[] { "&#0;", "&#xD800;", "&#xFFFE;", "&#xFFFF;", "&#x110000;" })
            Reject(Declaration + $"<r>{reference}</r>", bytes, buffer);
        foreach (string value in new[] { "\0", "\uFFFE", "\uFFFF" })
            Reject(Declaration + $"<r>{value}</r>", bytes, buffer);
    }
    [TestCase(false,1)] [TestCase(true,1)]
    [TestCase(false,7)] [TestCase(true,7)]
    public void Physical_line_endings_normalize_before_parsing_but_references_do_not(bool bytes, int buffer)
    {
        foreach (string lineEnd in new[] { "\u0085", "\u2028", "\r\u0085", "\r\n", "\r" })
        {
            using var reader = Open(Declaration + $"<r{lineEnd}a='x{lineEnd}y'>x{lineEnd}y" +
                $"<![CDATA[x{lineEnd}y]]><?p x{lineEnd}y?></r>", bytes, buffer);
            reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.XmlDeclaration);
            reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.Element);
            reader.GetAttribute("a").ShouldBe("x y");
            foreach (var type in new[] { CoreXmlNodeType.Text, CoreXmlNodeType.CDATA, CoreXmlNodeType.ProcessingInstruction })
            {
                reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(type); reader.Value.ShouldBe("x\ny");
            }
            reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.EndElement);
            reader.Read().ShouldBeFalse();
        }
        using (var crLs = Open(Declaration + "<r>x\r\u2028y</r>", bytes, buffer))
        {
            crLs.Read().ShouldBeTrue(); crLs.Read().ShouldBeTrue(); crLs.Read().ShouldBeTrue();
            crLs.Value.ShouldBe("x\n\ny"); // CR+LS is two line ends, unlike CR+NEL.
            crLs.Read().ShouldBeTrue(); crLs.Read().ShouldBeFalse();
        }
        // References are not expanded into markup whitespace.
        Reject(Declaration + "<r&#x85;a='v'/>", bytes, buffer);
        const string references = "&#xD;&#x85;&#x2028;&#xA;&#x9;";
        using var referenced = Open(Declaration + $"<r a='{references}'>{references}</r>", bytes, buffer);
        referenced.Read().ShouldBeTrue(); referenced.Read().ShouldBeTrue();
        referenced.GetAttribute("a").ShouldBe("\r\u0085\u2028\n\t");
        referenced.Read().ShouldBeTrue(); referenced.Value.ShouldBe("\r\u0085\u2028\n\t");
        referenced.Read().ShouldBeTrue(); referenced.Read().ShouldBeFalse();
    }
    [TestCase(false,1)] [TestCase(true,1)]
    [TestCase(false,7)] [TestCase(true,7)]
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
            excluded.Xml11VersionEstablished.ShouldBeFalse();
            ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(excluded)).Code.ShouldBe(ParserErrorCode.UnsupportedXml11Profile);
            excluded.Xml11VersionEstablished.ShouldBeFalse();
            excluded.ReadState.ShouldBe(CoreXmlReadState.Error);
        }
        // Malformed version/declaration grammar is not a profile selection exclusion.
        foreach (string xml in new[] { "<?xml version='2.0'?><r/>", "<?xml version='1.x'?><r/>",
            "<?xml version='1.'?><r/>", "<?xml version='1.0' extra='x'?><r/>",
            "<?xml encoding='utf-8' version='1.0'?><r/>", "<?xml version='1.0' standalone='maybe'?><r/>" })
            Reject(xml, bytes, buffer);
        using (var reader = Open("<r>\u0085\u2028</r>", bytes, buffer, xml11: false))
        {
            reader.Read().ShouldBeTrue(); reader.Read().ShouldBeTrue();
            reader.Value.ShouldBe("\u0085\u2028"); reader.Read().ShouldBeTrue(); reader.Read().ShouldBeFalse();
        }
        // XML10 Fifth §2.8 permits numeric 1.* without selecting XML11 semantics.
        foreach (string version in new[] { "1.0", "1.1", "1.2", "1.99" })
        {
            string declaration = $"<?xml version='{version}'?>";
            using var reader = Open(declaration + "<r a='\u0085\u2028'>\u0085\u2028</r>", bytes, buffer, xml11: false);
            reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.XmlDeclaration);
            reader.Xml11VersionEstablished.ShouldBeFalse();
            reader.Read().ShouldBeTrue(); reader.GetAttribute("a").ShouldBe("\u0085\u2028");
            reader.Read().ShouldBeTrue(); reader.Value.ShouldBe("\u0085\u2028");
            reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.EndElement);
            reader.Read().ShouldBeFalse();
            Reject(declaration + "<r>&#x1;</r>", bytes, buffer, xml11: false);
            Reject(declaration + "<r xmlns:p='urn:p'><c xmlns:p=''/></r>", bytes, buffer, xml11: false);
        }
        Reject("<r>&#x1;</r>", bytes, buffer, xml11: false);
        Reject("<r xmlns:p='urn:p'><c xmlns:p=''/></r>", bytes, buffer, xml11: false);
    }
    [TestCase(false,1)] [TestCase(true,1)]
    [TestCase(false,7)] [TestCase(true,7)]
    public void Version_establishment_requires_declaration_and_encoding_commit(bool bytes, int buffer)
    {
        using (var reader = Open(Declaration + "<r><c></r>", bytes, buffer))
        {
            reader.Xml11VersionEstablished.ShouldBeFalse();
            reader.Read().ShouldBeTrue();
            reader.NodeType.ShouldBe(CoreXmlNodeType.XmlDeclaration);
            reader.Xml11VersionEstablished.ShouldBeTrue();
            ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(reader)).Code.ShouldBe(ParserErrorCode.MalformedDocument);
            reader.Xml11VersionEstablished.ShouldBeTrue();
        }
        foreach (string xml in new[] { "<?xml version='1.1'", "<?xml version='1.1' standalone='maybe'?>" })
        {
            using var reader = Open(xml, bytes, buffer);
            ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(reader));
            reader.Xml11VersionEstablished.ShouldBeFalse();
        }
        if (bytes)
        {
            using var reader = Open("<?xml version='1.1' encoding='utf-16'?><r/>", true, buffer);
            ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(reader)).Code.ShouldBe(ParserErrorCode.InvalidEncoding);
            reader.Xml11VersionEstablished.ShouldBeFalse();
        }
    }
    [TestCase(false,1)] [TestCase(true,1)]
    [TestCase(false,7)] [TestCase(true,7)]
    public void Prefix_undeclaration_masks_mapping_then_restores_parent_scope(bool bytes, int buffer)
    {
        using var reader = Open(Declaration + "<r xmlns:p='urn:p'><c xmlns:p=''><e/></c><p:s/></r>", bytes, buffer);
        var resolver = (ICoreXmlNamespaceResolver)reader;
        reader.Read().ShouldBeTrue(); reader.Read().ShouldBeTrue();
        reader.LookupNamespace("p").ShouldBe("urn:p");
        reader.Read().ShouldBeTrue(); reader.Name.ShouldBe("c");
        // An undeclared named prefix is absent, not bound to the empty URI.
        reader.LookupNamespace("p").ShouldBeNull();
        foreach (var scope in new[] { CoreXmlNamespaceScope.Local, CoreXmlNamespaceScope.All, CoreXmlNamespaceScope.ExcludeXml })
            resolver.GetNamespacesInScope(scope).ContainsKey("p").ShouldBeFalse();
        resolver.LookupPrefix("urn:p").ShouldBeNull(); reader.LookupNamespace("unknown").ShouldBeNull();
        reader.Read().ShouldBeTrue(); reader.Name.ShouldBe("e"); reader.LookupNamespace("p").ShouldBeNull();
        resolver.LookupPrefix("urn:p").ShouldBeNull();
        resolver.GetNamespacesInScope(CoreXmlNamespaceScope.All).ContainsKey("p").ShouldBeFalse();
        reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.EndElement);
        reader.LookupNamespace("p").ShouldBeNull();
        reader.Read().ShouldBeTrue(); reader.Name.ShouldBe("p:s"); reader.NamespaceURI.ShouldBe("urn:p");
        reader.LookupNamespace("p").ShouldBe("urn:p");
        reader.Read().ShouldBeTrue(); reader.Read().ShouldBeFalse();
        Reject(Declaration + "<r xmlns:p='urn:p'><c xmlns:p=''><p:e/></c></r>", bytes, buffer);
        Reject(Declaration + "<p:r/>", bytes, buffer);
        Reject(Declaration + "<r xmlns:xml=''/>", bytes, buffer);
        Reject(Declaration + "<r xmlns:xmlns=''/>", bytes, buffer);
        Reject(Declaration + "<r xmlns:p='urn:p'><c xmlns:p='' p:a='v'/></r>", bytes, buffer);
    }
    [TestCase(false,1)] [TestCase(true,1)]
    [TestCase(false,7)] [TestCase(true,7)]
    public void Policy_failures_are_not_syntax_oracles_and_sources_remain_borrowed(bool bytes, int buffer)
    {
        foreach (string dtd in new[] { "<!DOCTYPE r>", "<!DOCTYPE r [<!ENTITY e 'v'>]>",
            "<!DOCTYPE r SYSTEM 'https://never-resolve.invalid/no'>", "<!DOCTYPE r SYSTEM 'file:///never-read'>" })
        {
            using var reader = Open(Declaration + dtd + "<r/>", bytes, buffer);
            ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(reader)).Code.ShouldBe(ParserErrorCode.DtdProhibited);
        }
        using (var reader = Open(Declaration + "<r>123456789</r>", bytes, buffer, documentLimit: 24))
            ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(reader)).Code.ShouldBe(ParserErrorCode.DocumentLimit);
        using (var reader = Open(Declaration + "<r><c/></r>", bytes, buffer, depth: 1))
            ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(reader)).Code.ShouldBe(ParserErrorCode.ElementNestingLimit);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(Declaration + "<r/>"));
        using var text = new StringReader(Declaration + "<r/>");
        var borrowed = bytes ? new Utf16ConformanceXmlReader(stream, allowDtd: false, xml11: true, historicalExperimentalSemantics: true)
            : new Utf16ConformanceXmlReader(text, allowDtd: false, xml11: true, historicalExperimentalSemantics: true);
        Drain(borrowed); borrowed.Dispose();
        if (bytes) { stream.CanRead.ShouldBeTrue(); stream.Position = 0; stream.ReadByte().ShouldBe('<'); }
        else text.Read().ShouldBe(-1);
    }

    [CorpusFact, Category("Corpus")]
    public void Original_dtd_free_xml11_names_and_ns11_negatives_keep_byte_pins()
    {
        string root = CorpusRepository.CorpusRoot;
        Path.IsPathFullyQualified(root).ShouldBeTrue();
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
            data.Length.ShouldBe(catalog.Length);
            Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant().ShouldBe(catalog.Hash);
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
            var entry = catalogs[Path.GetDirectoryName(pin.Path)!].Elements("TEST").Where(e => string.Equals((string?)e.Attribute("URI"), Path.GetFileName(pin.Path), StringComparison.Ordinal)).ShouldHaveSingleItem();
            ((string?)entry.Attribute("VERSION")).ShouldBe("1.1");
            entry.Attribute("EDITION").ShouldBeNull();
            bool ns11 = pin.Path.Contains("namespaces");
            ((string?)entry.Attribute("RECOMMENDATION")).ShouldBe(ns11 ? "NS1.1" : "XML1.1");
            ((string?)entry.Attribute("TYPE")).ShouldBe(pin.Name is null ? "not-wf" : "invalid");
            string number = Path.GetFileNameWithoutExtension(pin.Path);
            ((string?)entry.Attribute("ID")).ShouldBe(ns11 ? (string.Equals(number, "005", StringComparison.Ordinal) ? "rmt-ns11-005" : $"ht-bh-ns11-{number}") : $"rmt-{number}");
            byte[] original = File.ReadAllBytes(Path.Combine(root, pin.Path));
            original.Length.ShouldBe(pin.Length);
            Convert.ToHexString(SHA256.HashData(original)).ToLowerInvariant().ShouldBe(pin.Hash);
            string text = new UTF8Encoding(false, true).GetString(original);
            text.ShouldStartWith("<?xml version=\"1.1\"",Shouldly.Case.Sensitive);
            text.ShouldNotContain("<!DOCTYPE",Shouldly.Case.Sensitive);
            foreach (bool bytes in new[] { false, true })
            foreach (int buffer in new[] { 1, 7 })
            {
                using var reader = bytes
                    ? new Utf16ConformanceXmlReader(new MemoryStream(original, writable: false), allowDtd: false,
                        bufferSize: buffer, xml11: true, historicalExperimentalSemantics: true)
                    : Open(text, false, buffer);
                if (pin.Name is null)
                {
                    var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(reader));
                    // rmt-021: lexical Name failure; NS1.1: resolved/reserved bindings.
                    // Implementation classes, not catalog diagnostic precision.
                    error.Code.ShouldBe(ns11 ? ParserErrorCode.MalformedDocument : ParserErrorCode.MalformedSubset);
                    reader.ReadState.ShouldBe(CoreXmlReadState.Error);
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
                        case CoreXmlNodeType.Whitespace: reader.Value.ShouldBe("\n"); break;
                        case CoreXmlNodeType.Element:
                            reader.IsEmptyElement.ShouldBeTrue(); reader.AttributeCount.ShouldBe(0);
                            reader.NamespaceURI.ShouldBe(""); elements.Add(reader.Name); break;
                        default: throw new ShouldAssertException($"Unexpected original node {reader.NodeType}");
                    }
                }
                kinds.ShouldBe(new[] { CoreXmlNodeType.XmlDeclaration, CoreXmlNodeType.Comment, CoreXmlNodeType.Element });
                (elements).ToArray().ShouldBe((new[] { pin.Name }).ToArray());
            }
        }
    }

    private static Utf16ConformanceXmlReader Open(string xml, bool bytes, int buffer, bool xml11 = true,
        long documentLimit = 4096, int depth = 64) => bytes
        ? new Utf16ConformanceXmlReader(new MemoryStream(Encoding.UTF8.GetBytes(xml)), allowDtd: false,
            documentLimit: documentLimit, elementDepthLimit: depth, bufferSize: buffer, xml11: xml11, historicalExperimentalSemantics: true)
        : new Utf16ConformanceXmlReader(new StringReader(xml), allowDtd: false,
            documentLimit: documentLimit, elementDepthLimit: depth, bufferSize: buffer, xml11: xml11, historicalExperimentalSemantics: true);

    private static void Drain(CoreXmlReader reader) { while (reader.Read()) { } }

    private static void Reject(string xml, bool bytes, int buffer, bool xml11 = true)
    {
        using var reader = Open(xml, bytes, buffer, xml11);
        var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(reader));
        new[] { ParserErrorCode.MalformedDocument, ParserErrorCode.MalformedSubset,
            ParserErrorCode.TruncatedToken }.ShouldContain(error.Code);
        reader.ReadState.ShouldBe(CoreXmlReadState.Error);
    }
}
