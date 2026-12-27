using System.Security.Cryptography;
using System.Text;
using CoreXml.Internal.Reader;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class CandidateXml11ContentModelTests
{
    private const string Declaration = "<?xml version='1.1'?>";

    [CorpusFact, Category("Corpus")]
    public void Original_grouped_models_normalize_only_the_document_element_text()
    {
        string root = CorpusRepository.CorpusRoot;
        Path.IsPathFullyQualified(root).ShouldBeTrue();
        foreach (var pin in new[]
        {
            (Id: "047", Length: 222, Hash: "9e6886b86a851e27f15585c89c2d9b7f8f4930e2d63e37c1d83c0883e812669c", Latin1: true),
            (Id: "049", Length: 205, Hash: "3fa42937929757eb49e04642b857f194bf204d232ac94ad0f4f2990ffacbca97", Latin1: false)
        })
        {
            byte[] original = File.ReadAllBytes(Path.Combine(root, "eduni", "xml-1.1", pin.Id + ".xml"));
            original.Length.ShouldBe(pin.Length);
            Convert.ToHexString(SHA256.HashData(original)).ToLowerInvariant().ShouldBe(pin.Hash);
            string decoded = (pin.Latin1 ? Encoding.Latin1 : new UTF8Encoding(false, true)).GetString(original);
            decoded.ShouldStartWith("<?xml version=\"1.1\"",Shouldly.Case.Sensitive);
            decoded.ShouldContain("<foo>" + (pin.Latin1 ? "\u0085" : "\u2028") + "</foo>",Shouldly.Case.Sensitive);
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
                        reader.Dtd!.Elements["foo"].ContentKind.ShouldBe(DtdContentKind.Children);
                        reader.Dtd.Elements["foo"].ContentModel.ShouldBe("(foo*)");
                    }
                    if (reader.NodeType == CoreXmlNodeType.Element) { reader.Name.ShouldBe("foo"); inside = true; }
                    else if (reader.NodeType == CoreXmlNodeType.EndElement) inside = false;
                    else if (inside) text.Append(reader.Value);
                }
                dtd.ShouldBeTrue();
                text.ToString().ShouldBe("\n"); // Excludes prolog and trailing document whitespace.
                reader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
            }
        }
    }
    [TestCase("(a)","Children")]
    [TestCase("(a?,b*,c+)","Children")]
    [TestCase("((a|b)+,(c,d?)*)?","Children")]
    [TestCase("(#PCDATA)","Mixed")]
    [TestCase("(#PCDATA)*","Mixed")]
    [TestCase("(#PCDATA|a|b)*","Mixed")]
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
                    reader.Dtd!.Elements["r"].ContentKind.ToString().ShouldBe(kind);
                    reader.Dtd.Elements["r"].ContentModel.ShouldBe(model);
                }
                if (reader.NodeType == CoreXmlNodeType.Text) text.Append(reader.Value);
                if (reader.NodeType == CoreXmlNodeType.Element && string.Equals(reader.Name, "r", StringComparison.Ordinal))
                    reader.GetAttribute("a").ShouldBe(attributes ? "default" : null);
                child |= reader.NodeType == CoreXmlNodeType.Element && string.Equals(reader.Name, "unexpected", StringComparison.Ordinal);
            }
            text.ToString().ShouldBe("retained");
            child.ShouldBeTrue();
        }
    }
    [TestCase("()")][TestCase("(a,)")][TestCase("(a|)")]
    [TestCase("(a,b|c)")][TestCase("(a**)")][TestCase("(#PCDATA|a)")]
    [TestCase("(#PCDATA,a)*")][TestCase("(a b)")]
    public void Invalid_models_never_publish_partial_dtd(string model)
        => Reject("<!ELEMENT r " + model + ">", ParserErrorCode.MalformedSubset);

    [Test]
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
    [TestCase("<!ENTITY e 'value'>")][TestCase("<!ENTITY % p 'value'>")]
    [TestCase("<!NOTATION n SYSTEM 'urn:n'>")][TestCase("%p;")]
    [TestCase("<!ATTLIST r a CDATA #IMPLIED>")]
    public void Other_declarations_remain_excluded(string subset)
        => Reject(subset, ParserErrorCode.UnsupportedDtdProfile);

    [Test]
    public void External_identifiers_remain_denied()
    {
        foreach (bool bytes in new[] { false, true })
        {
            using var reader = Open(Declaration + "<!DOCTYPE r SYSTEM 'urn:never-opened'><r/>", bytes);
            ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() =>
            {
                while (reader.Read()) reader.NodeType.ShouldNotBe(CoreXmlNodeType.DocumentType);
            }).Code.ShouldBe(ParserErrorCode.ExternalResource);
            reader.Dtd.ShouldBeNull();
            reader.ReadState.ShouldBe(CoreXmlReadState.Error);
        }
    }

    [Test]
    public void Default_element_profile_still_excludes_groups()
    {
        foreach (bool bytes in new[] { false, true })
        {
            using var reader = Open(Declaration + "<!DOCTYPE r [<!ELEMENT r (a)>]><r/>", bytes, models: false);
            ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => { while (reader.Read()) { } }).Code.ShouldBe(ParserErrorCode.UnsupportedDtdProfile);
            reader.Dtd.ShouldBeNull();
        }
    }
    [TestCase(false,false,false)][TestCase(true,false,false)][TestCase(false,true,false)]
    [TestCase(true,true,true)]
    public void Invalid_flag_combinations_fail_before_read(bool xml11, bool elements, bool allowDtd)
    {
        using var stream = new UnreadStream();
        using var text = new UnreadText();
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new Utf16ConformanceXmlReader(stream, xml11: xml11,
            xml11ElementDeclarations: elements, allowDtd: allowDtd, xml11ContentModels: true, historicalExperimentalSemantics: true));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new Utf16ConformanceXmlReader(text, xml11: xml11,
            xml11ElementDeclarations: elements, allowDtd: allowDtd, xml11ContentModels: true, historicalExperimentalSemantics: true));
        stream.Reads.ShouldBe(0);
        text.Reads.ShouldBe(0);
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
            var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() =>
            {
                while (reader.Read()) reader.NodeType.ShouldNotBe(CoreXmlNodeType.DocumentType);
            });
            error.Code.ShouldBe(code);
            reader.Dtd.ShouldBeNull();
            reader.ReadState.ShouldBe(CoreXmlReadState.Error);
        }
    }

    private static Utf16ConformanceXmlReader Open(string xml, bool bytes, int buffer = 1, int depth = 64,
        bool attributes = false, bool models = true, byte[]? original = null)
        => bytes
            ? new Utf16ConformanceXmlReader(new MemoryStream(original ?? Encoding.UTF8.GetBytes(xml)), allowDtd: false,
                xml11: true, xml11ElementDeclarations: true, xml11ContentModels: models,
                xml11SimpleAttributes: attributes, bufferSize: buffer, contentModelDepthLimit: depth, historicalExperimentalSemantics: true)
            : new Utf16ConformanceXmlReader(new StringReader(xml), allowDtd: false,
                xml11: true, xml11ElementDeclarations: true, xml11ContentModels: models,
                xml11SimpleAttributes: attributes, bufferSize: buffer, contentModelDepthLimit: depth, historicalExperimentalSemantics: true);
}
