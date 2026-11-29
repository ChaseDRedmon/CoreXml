using System.Text;
using System.Text.Xml;
using System.Xml;
using Xunit;
using Code = System.Text.Xml.Internal.Reader.ParserErrorCode;
using Failure = System.Text.Xml.Internal.Reader.ParserFailure;

namespace SystemTextXml.Tests;

// Finite public candidate witnesses; execution and broader parity remain separate gates.
public sealed class P3PublicReaderRemainingTests
{
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Public_settings_are_mutable_detached_observations_not_parser_policy(bool bytes)
    {
        const string xml = "<root><child>value</child></root>";
        using var text = new ObservedText(xml);
        using var stream = new ObservedStream(xml);
        var options = new XmlSerializerOptions { MaxDepth = 4, MaxCharactersInDocument = 128, MaxCharactersFromEntities = 32 };
        using var reader = bytes ? options.CreateReader(stream) : options.CreateReader(text);
        Assert.False(options.UseNativeReader);
        Assert.True(options.IsReadOnly);
        var snapshot = Assert.IsType<XmlReaderSettings>(reader.Settings);
        var next = Assert.IsType<XmlReaderSettings>(reader.Settings);
        Assert.NotSame(snapshot, next);
        Assert.True(snapshot.Async); Assert.True(snapshot.CheckCharacters);
        Assert.False(snapshot.CloseInput);
        Assert.Equal(ConformanceLevel.Document, snapshot.ConformanceLevel);
        Assert.Equal(DtdProcessing.Prohibit, snapshot.DtdProcessing);
        Assert.Equal(128L, snapshot.MaxCharactersInDocument);
        Assert.Equal(32L, snapshot.MaxCharactersFromEntities);
        snapshot.Async = false; snapshot.CheckCharacters = false; snapshot.CloseInput = true;
        snapshot.ConformanceLevel = ConformanceLevel.Fragment;
        snapshot.DtdProcessing = DtdProcessing.Parse;
        snapshot.MaxCharactersInDocument = 1; snapshot.MaxCharactersFromEntities = 1;
        Assert.True(next.Async); Assert.True(next.CheckCharacters); Assert.False(next.CloseInput);
        Assert.Equal(ConformanceLevel.Document, next.ConformanceLevel);
        Assert.Equal(DtdProcessing.Prohibit, next.DtdProcessing);
        Assert.Equal(128L, reader.Settings!.MaxCharactersInDocument);
        Assert.Equal(32L, reader.Settings!.MaxCharactersFromEntities);
        Assert.False(options.AllowDtd); Assert.Equal(128L, options.MaxCharactersInDocument);
        Assert.True(reader.Read()); Assert.Equal("root", reader.Name);
        Assert.True(reader.Read()); Assert.Equal("value", reader.ReadElementContentAsString());
        Assert.Equal(XmlNodeType.EndElement, reader.NodeType);
        Assert.False(reader.Read()); Assert.True(reader.EOF);
        reader.Close();
        Assert.Equal(0, text.Disposals); Assert.Equal(0, stream.Disposals);
        Assert.True(stream.CanRead);
        if (!bytes) Assert.Equal(-1, text.Peek());
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Standalone_empty_PE_is_supported_but_whitespace_is_a_distinct_profile(bool bytes)
    {
        foreach (string standalone in new[] { "yes", "no" })
        foreach (string replacement in new[] { "", " " })
        {
            string xml = "<?xml version='1.0' standalone='" + standalone + "'?><!DOCTYPE r [<!ENTITY % p '" + replacement + "'>%p;]><r/>";
            using var text = new ObservedText(xml);
            using var stream = new ObservedStream(xml);
            var options = new XmlSerializerOptions { AllowDtd = true };
            using var reader = bytes ? options.CreateReader(stream) : options.CreateReader(text);
            Assert.False(options.UseNativeReader);
            Assert.True(reader.Read()); Assert.Equal(XmlNodeType.XmlDeclaration, reader.NodeType);
            Assert.Equal(standalone, reader.GetAttribute("standalone"));
            if (standalone == "yes" && replacement.Length != 0)
            {
                var error = Assert.Throws<XmlProcessingException>(() => reader.Read());
                Assert.Equal(Code.UnsupportedDtdProfile, Assert.IsType<Failure>(error.InnerException).Code);
                Assert.Equal(ReadState.Error, reader.ReadState);
                int calls = bytes ? stream.Reads : text.Reads;
                Assert.False(reader.Read());
                Assert.Equal(calls, bytes ? stream.Reads : text.Reads);
            }
            else
            {
                Assert.True(reader.Read()); Assert.Equal(XmlNodeType.DocumentType, reader.NodeType);
                Assert.True(reader.Read()); Assert.Equal("r", reader.Name); Assert.True(reader.IsEmptyElement);
                Assert.False(reader.Read()); Assert.True(reader.EOF);
            }
            reader.Close();
            Assert.Equal(0, text.Disposals); Assert.Equal(0, stream.Disposals); Assert.True(stream.CanRead);
        }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Ordinary_initial_transport_fill_is_bounded_and_does_not_publish_a_node(bool bytes)
    {
        string value = new('a', 8192);
        string xml = "<r>" + value + "</r>";
        using var text = new ObservedText(xml);
        using var stream = new ObservedStream(xml);
        var options = new XmlSerializerOptions();
        using var reader = bytes ? options.CreateReader(stream) : options.CreateReader(text);
        Assert.False(options.UseNativeReader);
        Assert.NotNull(reader.Settings);
        Assert.InRange(bytes ? stream.Units : text.Units, 1, 4096);
        Assert.InRange(bytes ? stream.MaxRequest : text.MaxRequest, 1, 4096);
        Assert.Equal(ReadState.Initial, reader.ReadState); Assert.Equal(XmlNodeType.None, reader.NodeType);
        Assert.Empty(reader.Value); Assert.False(reader.EOF);
        Assert.True(reader.Read()); Assert.Equal("r", reader.Name);
        Assert.Equal(value, reader.ReadElementContentAsString());
        Assert.True(reader.EOF); Assert.False(reader.Read());
        reader.Close();
        Assert.Equal(0, text.Disposals); Assert.Equal(0, stream.Disposals); Assert.True(stream.CanRead);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Public_reader_materializes_ordinary_DOM_with_Fifth_Edition_names_and_PI(bool bytes)
    {
        foreach (string name in new[] { "root", "\u037F", "\U00010000" })
        {
            string xml = "<?probe data?><" + name + " " + name + "='a&amp;b'><child>text</child></" + name + ">";
            using var text = new ObservedText(xml);
            using var stream = new ObservedStream(xml);
            var options = new XmlSerializerOptions();
            using var reader = bytes ? options.CreateReader(stream) : options.CreateReader(text);
            Assert.False(options.UseNativeReader); Assert.NotNull(reader.Settings);
            var document = new XmlDocument();
            document.Load(reader);
            var pi = Assert.IsType<XmlProcessingInstruction>(document.FirstChild);
            Assert.Equal("probe", pi.Target); Assert.Equal("data", pi.Data);
            var root = Assert.IsType<XmlElement>(document.DocumentElement);
            Assert.Equal(name, root.Name); Assert.Equal(name, root.LocalName); Assert.Empty(root.NamespaceURI);
            Assert.Equal("a&b", root.GetAttribute(name));
            var attribute = Assert.IsType<XmlAttribute>(root.Attributes[0]);
            Assert.Equal(name, attribute.LocalName);
            var child = Assert.IsType<XmlElement>(root.FirstChild);
            Assert.Equal("child", child.Name); Assert.Equal("text", child.InnerText); Assert.Null(child.NextSibling);
            Assert.True(reader.EOF); Assert.False(reader.Read());
            reader.Close();
            Assert.Equal(0, text.Disposals); Assert.Equal(0, stream.Disposals); Assert.True(stream.CanRead);
        }
    }

    private sealed class ObservedText(string xml) : StringReader(xml)
    {
        internal int Reads, Units, MaxRequest, Disposals;
        public override int Read(char[] buffer, int index, int count)
        {
            Reads++; MaxRequest = Math.Max(MaxRequest, count);
            int read = base.Read(buffer, index, count); Units += read; return read;
        }
        protected override void Dispose(bool disposing) { Disposals++; base.Dispose(disposing); }
    }

    private sealed class ObservedStream(string xml) : MemoryStream(Encoding.UTF8.GetBytes(xml), writable: false)
    {
        internal int Reads, Units, MaxRequest, Disposals;
        public override int Read(byte[] buffer, int offset, int count)
        {
            Reads++; MaxRequest = Math.Max(MaxRequest, count);
            int read = base.Read(buffer, offset, count); Units += read; return read;
        }
        protected override void Dispose(bool disposing) { Disposals++; base.Dispose(disposing); }
    }
}
