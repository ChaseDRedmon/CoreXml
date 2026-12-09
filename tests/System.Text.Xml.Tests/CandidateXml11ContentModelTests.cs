using System.Security.Cryptography;
using System.Text;
using System.Text.Xml.Internal.Reader;
using System.Text.Xml;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class CandidateXml11ContentModelTests
{
    private const string Declaration = "<?xml version='1.1'?>";

    [CorpusFact, Trait("Category", "Corpus")]
    public void Original_grouped_models_normalize_only_the_document_element_text()
    {
        string root = CorpusRepository.CorpusRoot;
        Assert.True(Path.IsPathFullyQualified(root));
        foreach (var pin in new[]
        {
            (Id: "047", Length: 222, Hash: "9e6886b86a851e27f15585c89c2d9b7f8f4930e2d63e37c1d83c0883e812669c", Latin1: true),
            (Id: "049", Length: 205, Hash: "3fa42937929757eb49e04642b857f194bf204d232ac94ad0f4f2990ffacbca97", Latin1: false)
        })
        {
            byte[] original = File.ReadAllBytes(Path.Combine(root, "eduni", "xml-1.1", pin.Id + ".xml"));
            Assert.Equal(pin.Length, original.Length);
            Assert.Equal(pin.Hash, Convert.ToHexString(SHA256.HashData(original)).ToLowerInvariant());
            string decoded = (pin.Latin1 ? Encoding.Latin1 : new UTF8Encoding(false, true)).GetString(original);
            Assert.StartsWith("<?xml version=\"1.1\"", decoded);
            Assert.Contains("<foo>" + (pin.Latin1 ? "\u0085" : "\u2028") + "</foo>", decoded);
            foreach (bool bytes in new[] { false, true })
            foreach (int buffer in new[] { 1, 7 })
            {
                using var reader = Open(decoded, bytes, buffer, original: original);
                bool inside = false, dtd = false;
                var text = new StringBuilder();
                while (reader.Read())
                {
                    if (reader.NodeType == CoreXmlNodeType.DocumentType)
                    {
                        dtd = true;
                        Assert.Equal(DtdContentKind.Children, reader.Dtd!.Elements["foo"].ContentKind);
                        Assert.Equal("(foo*)", reader.Dtd.Elements["foo"].ContentModel);
                    }
                    if (reader.NodeType == CoreXmlNodeType.Element) { Assert.Equal("foo", reader.Name); inside = true; }
                    else if (reader.NodeType == CoreXmlNodeType.EndElement) inside = false;
                    else if (inside) text.Append(reader.Value);
                }
                Assert.True(dtd);
                Assert.Equal("\n", text.ToString()); // Excludes prolog and trailing document whitespace.
                Assert.Equal(CoreXmlReadState.EndOfFile, reader.ReadState);
            }
        }
    }

    [Theory]
    [InlineData("(a)", "Children")]
    [InlineData("(a?,b*,c+)", "Children")]
    [InlineData("((a|b)+,(c,d?)*)?", "Children")]
    [InlineData("(#PCDATA)", "Mixed")]
    [InlineData("(#PCDATA)*", "Mixed")]
    [InlineData("(#PCDATA|a|b)*", "Mixed")]
    public void Grammar_is_retained_without_validating_instance_content(string model, string kind)
    {
        foreach (bool bytes in new[] { false, true })
        foreach (bool attributes in new[] { false, true })
        foreach (int buffer in new[] { 1, 7 })
        {
            using var reader = Open(Declaration + "<!DOCTYPE r [<!ELEMENT r " + model + ">" +
                (attributes ? "<!ATTLIST r a CDATA 'default'>" : "") + "]><r>retained<unexpected/></r>", bytes, buffer, attributes: attributes);
            var text = new StringBuilder();
            bool child = false;
            while (reader.Read())
            {
                if (reader.NodeType == CoreXmlNodeType.DocumentType)
                {
                    Assert.Equal(kind, reader.Dtd!.Elements["r"].ContentKind.ToString());
                    Assert.Equal(model, reader.Dtd.Elements["r"].ContentModel);
                }
                if (reader.NodeType == CoreXmlNodeType.Text) text.Append(reader.Value);
                if (reader.NodeType == CoreXmlNodeType.Element && string.Equals(reader.Name, "r", StringComparison.Ordinal))
                    Assert.Equal(attributes ? "default" : null, reader.GetAttribute("a"));
                child |= reader.NodeType == CoreXmlNodeType.Element && string.Equals(reader.Name, "unexpected", StringComparison.Ordinal);
            }
            Assert.Equal("retained", text.ToString());
            Assert.True(child);
        }
    }

    [Theory]
    [InlineData("()")][InlineData("(a,)")][InlineData("(a|)")]
    [InlineData("(a,b|c)")][InlineData("(a**)")][InlineData("(#PCDATA|a)")]
    [InlineData("(#PCDATA,a)*")][InlineData("(a b)")]
    public void Invalid_models_never_publish_partial_dtd(string model)
        => Reject("<!ELEMENT r " + model + ">", ParserErrorCode.MalformedSubset);

    [Fact]
    public void Depth_is_exact_and_overflow_has_a_distinct_failure()
    {
        foreach (bool bytes in new[] { false, true })
        foreach (int buffer in new[] { 1, 7 })
        {
            using var reader = Open(Declaration + "<!DOCTYPE r [<!ELEMENT r ((a))>]><r/>", bytes, buffer, depth: 2);
            while (reader.Read()) { }
        }
        Reject("<!ELEMENT r (((a)))>", ParserErrorCode.ContentModelNestingLimit, depth: 2);
    }

    [Theory]
    [InlineData("<!ENTITY e 'value'>")][InlineData("<!ENTITY % p 'value'>")]
    [InlineData("<!NOTATION n SYSTEM 'urn:n'>")][InlineData("%p;")]
    [InlineData("<!ATTLIST r a CDATA #IMPLIED>")]
    public void Other_declarations_remain_excluded(string subset)
        => Reject(subset, ParserErrorCode.UnsupportedDtdProfile);

    [Fact]
    public void External_identifiers_remain_denied()
    {
        foreach (bool bytes in new[] { false, true })
        {
            using var reader = Open(Declaration + "<!DOCTYPE r SYSTEM 'urn:never-opened'><r/>", bytes);
            Assert.Equal(ParserErrorCode.ExternalResource, Assert.Throws<ParserFailure>(() =>
            {
                while (reader.Read()) Assert.NotEqual(CoreXmlNodeType.DocumentType, reader.NodeType);
            }).Code);
            Assert.Null(reader.Dtd);
            Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
        }
    }

    [Fact]
    public void Default_element_profile_still_excludes_groups()
    {
        foreach (bool bytes in new[] { false, true })
        {
            using var reader = Open(Declaration + "<!DOCTYPE r [<!ELEMENT r (a)>]><r/>", bytes, models: false);
            Assert.Equal(ParserErrorCode.UnsupportedDtdProfile, Assert.Throws<ParserFailure>(() => { while (reader.Read()) { } }).Code);
            Assert.Null(reader.Dtd);
        }
    }

    [Theory]
    [InlineData(false, false, false)][InlineData(true, false, false)][InlineData(false, true, false)]
    [InlineData(true, true, true)]
    public void Invalid_flag_combinations_fail_before_read(bool xml11, bool elements, bool allowDtd)
    {
        using var stream = new UnreadStream();
        using var text = new UnreadText();
        Assert.Throws<ArgumentException>(() => new CandidateXmlReader(stream, xml11: xml11,
            xml11ElementDeclarations: elements, allowDtd: allowDtd, xml11ContentModels: true, historicalExperimentalSemantics: true));
        Assert.Throws<ArgumentException>(() => new CandidateXmlReader(text, xml11: xml11,
            xml11ElementDeclarations: elements, allowDtd: allowDtd, xml11ContentModels: true, historicalExperimentalSemantics: true));
        Assert.Equal(0, stream.Reads);
        Assert.Equal(0, text.Reads);
    }

    private sealed class UnreadStream : MemoryStream
    {
        internal int Reads;
        public override int Read(byte[] buffer, int offset, int count) { Reads++; throw new InvalidOperationException("Unexpected read"); }
        public override int Read(Span<byte> buffer) { Reads++; throw new InvalidOperationException("Unexpected read"); }
        public override int ReadByte() { Reads++; throw new InvalidOperationException("Unexpected read"); }
    }

    private sealed class UnreadText : StringReader
    {
        internal int Reads;
        internal UnreadText() : base("") { }
        public override int Read(char[] buffer, int index, int count) { Reads++; throw new InvalidOperationException("Unexpected read"); }
        public override int Read(Span<char> buffer) { Reads++; throw new InvalidOperationException("Unexpected read"); }
        public override int Read() { Reads++; throw new InvalidOperationException("Unexpected read"); }
        public override int Peek() { Reads++; throw new InvalidOperationException("Unexpected read"); }
    }

    private static void Reject(string subset, ParserErrorCode code, int depth = 64)
    {
        foreach (bool bytes in new[] { false, true })
        foreach (int buffer in new[] { 1, 7 })
        {
            using var reader = Open(Declaration + "<!DOCTYPE r [<!ELEMENT before ANY>" + subset + "]><r/>", bytes, buffer, depth);
            var error = Assert.Throws<ParserFailure>(() =>
            {
                while (reader.Read()) Assert.NotEqual(CoreXmlNodeType.DocumentType, reader.NodeType);
            });
            Assert.Equal(code, error.Code);
            Assert.Null(reader.Dtd);
            Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
        }
    }

    private static CandidateXmlReader Open(string xml, bool bytes, int buffer = 1, int depth = 64,
        bool attributes = false, bool models = true, byte[]? original = null)
        => bytes
            ? new CandidateXmlReader(new MemoryStream(original ?? Encoding.UTF8.GetBytes(xml)), allowDtd: false,
                xml11: true, xml11ElementDeclarations: true, xml11ContentModels: models,
                xml11SimpleAttributes: attributes, bufferSize: buffer, contentModelDepthLimit: depth, historicalExperimentalSemantics: true)
            : new CandidateXmlReader(new StringReader(xml), allowDtd: false,
                xml11: true, xml11ElementDeclarations: true, xml11ContentModels: models,
                xml11SimpleAttributes: attributes, bufferSize: buffer, contentModelDepthLimit: depth, historicalExperimentalSemantics: true);
}
