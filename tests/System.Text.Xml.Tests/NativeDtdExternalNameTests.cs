using System.Text;
using System.Text.Xml;
using System.Xml;
using XmlTools.Shared.HistoricalNativeReader;
using Xunit;

namespace SystemTextXml.Tests;

// Finite public-factory boundary witnesses, not corpus or namespaces conformance tallies.
public sealed class NativeDtdExternalNameTests
{
    public static IEnumerable<object[]> ExternalDeclarations()
    {
        foreach (string id in new[] { "SYSTEM 'urn:unused:a>b'", "SYSTEM \"urn:unused:a>b\"", "PUBLIC 'public id' 'urn:unused:a>b'", "PUBLIC \"public id\" \"urn:unused:a>b\"" })
        foreach (string space in new[] { " ", "\t", "\r", "\n", "\r\n" })
        {
            yield return new object[] { $"<!ENTITY{space}good{space}{id}>", false };
            yield return new object[] { $"<!ENTITY{space}bad:name{space}{id}>", true };
            yield return new object[] { $"<!NOTATION note PUBLIC 'public only'><!ENTITY{space}good{space}{id}{space}NDATA{space}note>", false };
            yield return new object[] { $"<!NOTATION note PUBLIC 'public only'><!ENTITY{space}bad:name{space}{id}{space}NDATA{space}note>", true };
            // Deliberately undefined: isolates the NDATA token from a colon-bearing
            // NOTATION declaration. Nonvalidating native acceptance is not validity.
            yield return new object[] { $"<!ENTITY{space}good{space}{id}{space}NDATA{space}missing:name>", true };
        }
    }

    [Theory]
    [MemberData(nameof(ExternalDeclarations))]
    public void Unused_external_declarations_have_native_controls_and_finite_name_policy(string subset, bool refused)
    {
        CheckSubset(subset, refused);
    }

    [Theory]
    [InlineData("<!ENTITY good SYSTEM 'urn:a>b'><!NOTATION bad:name PUBLIC 'public only'>", true)]
    [InlineData("<!NOTATION bad:name PUBLIC 'public only'><!ENTITY good PUBLIC 'id' 'urn:a>b'>", true)]
    [InlineData("<!ENTITY good SYSTEM 'urn:x' NDATA undeclared>", false)]
    [InlineData("<!ENTITY bad:name SYSTEM 'urn:x' NDATA also:bad>", true)]
    [InlineData("<!ENTITY good SYSTEM \"urn:a'b>c\">", false)]
    [InlineData("<!ENTITY good SYSTEM 'urn:a\"b>c'>", false)]
    [InlineData("<!-- <!ENTITY bad:name SYSTEM 'urn:x'> --><?probe <!ENTITY bad:name SYSTEM 'urn:x'> ?>", false)]
    [InlineData("<!ENTITY good \"<!ENTITY bad:name SYSTEM 'urn:x'>\">", false)]
    [InlineData("<!NOTATION good PUBLIC 'public only'><!ENTITY good SYSTEM 'urn:x' NDATA good>", false)]
    public void Quoted_boundaries_and_existing_PUBLIC_only_notation_are_not_naively_scanned(string subset, bool refused)
    {
        CheckSubset(subset, refused);
    }

    [Theory]
    [InlineData("<!-- % -->")]
    [InlineData("<?probe % ?>")]
    [InlineData("<!ENTITY opaque SYSTEM 'urn:100%25'>")]
    public void Unsupported_or_percent_prefix_and_suffix_delegate_the_entire_subset(string unsupported)
    {
        foreach (string colon in new[]
        {
            "<!ENTITY bad:name SYSTEM 'urn:unused'>",
            "<!ENTITY good PUBLIC 'id' 'urn:unused' NDATA missing:name>"
        })
        {
            CheckSubset(unsupported + colon, refused: false);
            CheckSubset(colon + unsupported, refused: false);
        }
        // These native-accepted normative negatives document the guard ceiling;
        // they must not be counted as namespace standards passes.
    }

    [Theory]
    [InlineData("<!ELEMENT r (child*)>")]
    [InlineData("<!ATTLIST r a CDATA #IMPLIED>")]
    public void Supported_prefix_and_suffix_do_not_hide_external_declaration_or_NDATA_names(string supported)
    {
        // These are the original supported inputs formerly classified as fallback.
        foreach (string colon in new[]
        {
            "<!ENTITY bad:name SYSTEM 'urn:unused'>",
            "<!ENTITY good PUBLIC 'id' 'urn:unused' NDATA missing:name>"
        })
        {
            CheckSubset(supported + colon, refused: true);
            CheckSubset(colon + supported, refused: true);
        }
    }

    [Theory]
    [InlineData("<!ENTITY good PUBLIC 'public-id'>")]
    [InlineData("<!ENTITY good PUBLIC 'public-id' NDATA note>")]
    [InlineData("<!ENTITY good 'literal' NDATA note>")]
    [InlineData("<!ENTITY bad:name 'literal' NDATA note>")]
    [InlineData("<!ENTITY good 'literal' NDATA missing:name>")]
    public void Malformed_external_entity_syntax_is_rejected_by_native_grammar_not_the_name_guard(string subset)
    {
        // Historical "production" denotes the nonshipping guarded native reader.
        foreach (int route in new[] { 0, 1, 2 })
        foreach (bool production in new[] { false, true })
        {
            using var source = new Source(Document(subset), route);
            using var reader = production ? source.Create() : null;
            using var native = production ? null : source.CreateNative();
            var error = Assert.Throws<XmlException>(() =>
            {
                if (production)
                    while (reader!.Read()) Assert.NotEqual(CoreXmlNodeType.DocumentType, reader.NodeType);
                else
                    while (native!.Read()) Assert.NotEqual(XmlNodeType.DocumentType, native.NodeType);
            });
            Assert.False(error.Message.StartsWith(ColonError, StringComparison.Ordinal));
            if (production) AssertTerminal(reader!, source);
        }
    }

    [Theory]
    [InlineData("SYSTEM 'https://never-request.invalid/entity'")]
    [InlineData("PUBLIC 'id' 'https://never-request.invalid/entity'")]
    public void Actual_content_reference_is_denied_without_resolving_external_resources(string identifier)
    {
        foreach (int route in new[] { 0, 1, 2 })
        {
            string xml = Document($"<!ENTITY good {identifier}>", "<r>&good;</r>");
            // Null native resolver skips external expansion and cannot perform I/O.
            using (var control = new Source(xml, route))
            using (var native = control.CreateNative())
                while (native.Read()) { }
            using var source = new Source(xml, route);
            using var reader = source.Create();
            Assert.True(reader.Read());
            Assert.Equal(CoreXmlNodeType.DocumentType, reader.NodeType);
            Assert.True(reader.Read());
            Assert.Equal(CoreXmlNodeType.Element, reader.NodeType);
            var error = Assert.Throws<XmlException>(() => { while (reader.Read()) { } });
            Assert.Contains("External XML entities and DTDs are not permitted.", error.Message);
            AssertTerminal(reader, source);
        }
    }

    private const string ColonError = "DTD entity and notation declaration names must not contain a colon.";
    private static string Document(string subset, string body = "<r/>") => "<!DOCTYPE r [" + subset + "]>" + body;

    private static void CheckSubset(string subset, bool refused)
    {
        foreach (int route in new[] { 0, 1, 2 })
        {
            using (var control = new Source(Document(subset), route))
            using (var native = control.CreateNative())
                AssertSubset(native, subset);
            using var source = new Source(Document(subset), route);
            using var reader = source.Create();
            Assert.Equal(CoreXmlReadState.Initial, reader.ReadState);
            if (refused)
            {
                // First Read must throw: no DocumentType or root was returned.
                var error = Assert.Throws<XmlException>(() => reader.Read());
                Assert.StartsWith(subset.Contains("missing:name", StringComparison.Ordinal)
                    ? "DTD unparsed entity notation references must not contain a colon." : ColonError, error.Message);
                Assert.True(error.LineNumber > 0);
                Assert.True(error.LinePosition > 0);
                AssertTerminal(reader, source);
            }
            else
            {
                AssertSubset(reader, subset);
                reader.Close();
                Assert.False(source.Disposed);
            }
        }
    }

    private static void AssertSubset(XmlReader reader, string subset)
    {
        Assert.True(reader.Read());
        Assert.Equal(XmlNodeType.DocumentType, reader.NodeType);
        Assert.Equal(subset.Replace("\r\n", "\n").Replace('\r', '\n'), reader.Value); // XML EOL normalization; not structured declarations.
        Assert.True(reader.Read());
        Assert.Equal(XmlNodeType.Element, reader.NodeType);
        Assert.Equal("r", reader.Name);
        Assert.False(reader.Read());
    }

    private static void AssertSubset(CoreXmlReader reader, string subset)
    {
        Assert.True(reader.Read());
        Assert.Equal(CoreXmlNodeType.DocumentType, reader.NodeType);
        Assert.Equal(subset.Replace("\r\n", "\n").Replace('\r', '\n'), reader.Value); // XML EOL normalization; not structured declarations.
        Assert.True(reader.Read());
        Assert.Equal(CoreXmlNodeType.Element, reader.NodeType);
        Assert.Equal("r", reader.Name);
        Assert.False(reader.Read());
    }

    private static void AssertTerminal(CoreXmlReader reader, Source source)
    {
        Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
        int calls = source.Calls;
        Assert.False(reader.Read());
        Assert.False(reader.Read());
        reader.Close();
        reader.Close();
        Assert.Equal(calls, source.Calls);
        Assert.Equal(CoreXmlReadState.Closed, reader.ReadState);
        Assert.False(source.Disposed);
    }

    // 0: TextReader, 1: ordinary Stream, 2: one-byte short-read Stream.
    private sealed class Source(string xml, int route) : IDisposable
    {
        private readonly TrackedText text = new(xml);
        private readonly TrackedStream stream = new(Encoding.UTF8.GetBytes(xml), route == 2);
        internal int Calls => route == 0 ? text.Calls : stream.Calls;
        internal bool Disposed => text.Disposed || stream.Disposed;
        internal CoreXmlReader Create()
        {
            var options = new XmlSerializerOptions { AllowDtd = true, MaxCharactersInDocument = 4096, MaxCharactersFromEntities = 128, MaxDepth = 8 };
            return route == 0 ? HistoricalNativeReaderFactory.CreateReader(text, options) : HistoricalNativeReaderFactory.CreateReader(stream, options);
        }
        internal XmlReader CreateNative()
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Parse, XmlResolver = null, CloseInput = false, MaxCharactersInDocument = 4096, MaxCharactersFromEntities = 128 };
            return route == 0 ? XmlReader.Create(text, settings) : XmlReader.Create(stream, settings);
        }
        public void Dispose() { text.Dispose(); stream.Dispose(); }
    }

    private sealed class TrackedText(string xml) : StringReader(xml)
    {
        internal int Calls { get; private set; }
        internal bool Disposed { get; private set; }
        public override int Read(char[] buffer, int index, int count) { Calls++; return base.Read(buffer, index, count); }
        public override int Read(Span<char> buffer) { Calls++; return base.Read(buffer); }
        protected override void Dispose(bool disposing) { Disposed = true; base.Dispose(disposing); }
    }

    private sealed class TrackedStream(byte[] bytes, bool shortReads) : MemoryStream(bytes)
    {
        internal int Calls { get; private set; }
        internal bool Disposed { get; private set; }
        public override int Read(byte[] buffer, int offset, int count) { Calls++; return base.Read(buffer, offset, shortReads ? Math.Min(1, count) : count); }
        public override int Read(Span<byte> buffer) { Calls++; return base.Read(shortReads ? buffer[..Math.Min(1, buffer.Length)] : buffer); }
        protected override void Dispose(bool disposing) { Disposed = true; base.Dispose(disposing); }
    }
}
