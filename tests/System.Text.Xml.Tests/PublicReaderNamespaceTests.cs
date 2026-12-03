using System.Text;
using System.Text.Xml;
using System.Xml;
using XmlTools.Shared.HistoricalNativeReader;
using Xunit;
using RecordingReader = SystemTextXml.Tests.CandidateReaderTests.RecordingReader;

namespace SystemTextXml.Tests;

public sealed class PublicReaderNamespaceTests
{
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Both_public_factories_preserve_native_scope_queries_through_navigation(bool bytes)
    {
        const string xml = "<r xmlns='urn:root' xmlns:p='urn:p' xmlns:q='urn:p'><c xmlns='' xmlns:p='urn:child' p:a='v'>text<e/></c><p:s/></r>";
        using var text = new StringReader(xml); using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        var options = new XmlSerializerOptions();
        using var reader = bytes ? HistoricalNativeReaderFactory.CreateReader(stream, options) : HistoricalNativeReaderFactory.CreateReader(text, options);
        using var native = Native(xml);
        Assert.True(options.IsReadOnly); Compare(reader, native);
        while (reader.Read())
        {
            Assert.True(native.Read()); Assert.Equal((CoreXmlNodeType)(int)native.NodeType, reader.NodeType); Assert.Equal(native.Name, reader.Name);
            Compare(reader, native);
            if (reader.MoveToFirstAttribute())
            {
                Assert.True(native.MoveToFirstAttribute());
                do
                {
                    Compare(reader, native);
                    Assert.True(reader.ReadAttributeValue()); Assert.True(native.ReadAttributeValue()); Compare(reader, native);
                    bool next = reader.MoveToNextAttribute(); Assert.Equal(next, native.MoveToNextAttribute());
                    if (!next) break;
                } while (true);
                Assert.True(reader.MoveToElement()); Assert.True(native.MoveToElement());
            }
        }
        Assert.False(native.Read()); Compare(reader, native);
        reader.Close(); native.Close(); Compare(reader, native);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Scope_snapshots_are_isolated_and_queries_do_not_read_or_move_the_cursor(bool bytes)
    {
        const string xml = "<r xmlns:p='https://never-request.invalid/' a='value'><p:c/></r>";
        using var text = new RecordingReader(xml, 1); using var stream = new TrackingStream(Encoding.UTF8.GetBytes(xml));
        using var reader = bytes ? HistoricalNativeReaderFactory.CreateReader(stream, new XmlSerializerOptions()) : HistoricalNativeReaderFactory.CreateReader(text, new XmlSerializerOptions());
        Assert.True(reader.Read()); Assert.True(reader.MoveToAttribute("a"));
        var resolver = Resolver(reader);
        int calls = bytes ? stream.Calls : text.Requests.Count;
        Assert.True(calls > 0); // Establish that the native synchronous read path is instrumented.
        var position = (reader.NodeType, reader.Name, reader.Value, reader.Depth, reader.ReadState);
        foreach (var scope in Enum.GetValues<CoreXmlNamespaceScope>())
        {
            var first = resolver.GetNamespacesInScope(scope); var saved = resolver.GetNamespacesInScope(scope);
            Assert.NotSame(first, saved); Assert.False(first.IsReadOnly);
            string[] original = Sorted(saved);
            first["p"] = "file:///never-open"; first.Clear();
            Assert.Equal(original, Sorted(resolver.GetNamespacesInScope(scope)));
            Assert.Equal("p", resolver.LookupPrefix("https://never-request.invalid/"));
            Assert.Equal("https://never-request.invalid/", resolver.LookupNamespace("p"));
        }
        Assert.Equal(position, (reader.NodeType, reader.Name, reader.Value, reader.Depth, reader.ReadState));
        Assert.Equal(calls, bytes ? stream.Calls : text.Requests.Count);
        reader.Close(); reader.Close(); Assert.False(text.IsDisposed); Assert.False(stream.IsDisposed);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void DTD_defaulted_namespace_binding_and_normalization_remain_native(bool bytes)
    {
        const string xml = "<!DOCTYPE p:r [<!ENTITY uri 'urn:default'><!ATTLIST p:r xmlns:p NMTOKENS ' &uri; '>]><p:r/>";
        using var text = new StringReader(xml); using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        var options = new XmlSerializerOptions { AllowDtd = true };
        using var reader = bytes ? HistoricalNativeReaderFactory.CreateReader(stream, options) : HistoricalNativeReaderFactory.CreateReader(text, options);
        using var native = Native(xml, true);
        Assert.True(reader.Read()); Assert.True(native.Read()); Compare(reader, native);
        Assert.True(reader.Read()); Assert.True(native.Read()); Compare(reader, native);
        Assert.Equal("urn:default", reader.NamespaceURI); Assert.Equal("p", Resolver(reader).LookupPrefix("urn:default"));
        Assert.True(reader.MoveToAttribute("xmlns:p")); Assert.True(native.MoveToAttribute("xmlns:p"));
        Assert.True(reader.IsDefault); Assert.Equal(native.IsDefault, reader.IsDefault);
        Assert.Equal("urn:default", reader.Value);
        Assert.True(reader.ReadAttributeValue()); Assert.False(reader.IsDefault);
    }

    [Theory]
    [InlineData(false, "p:name", "name", "urn:inner")]
    [InlineData(true, "p:name", "name", "urn:inner")]
    [InlineData(false, "plain", "plain", "urn:default")]
    [InlineData(true, "plain", "plain", "urn:default")]
    public void Public_reader_QName_conversion_uses_current_scope(bool bytes, string value, string local, string uri)
    {
        string xml = "<r xmlns:p='urn:outer'><v xmlns='urn:default' xmlns:p='urn:inner'>" + value + "</v><e/></r>";
        using var text = new StringReader(xml); using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        using var reader = bytes ? new XmlSerializerOptions().CreateReader(stream) : new XmlSerializerOptions().CreateReader(text);
        reader.Read(); reader.Read();
        Assert.Equal(new XmlExpandedName(local, uri), Assert.IsType<XmlExpandedName>(reader.ReadElementContentAs(typeof(XmlExpandedName), Resolver(reader))));
        Assert.Equal("e", reader.Name); Assert.Equal("urn:outer", Resolver(reader).LookupNamespace("p"));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Unknown_QName_prefix_is_not_silently_substituted(bool bytes)
    {
        const string xml = "<r>missing:name</r>";
        using var text = new StringReader(xml); using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        using var reader = bytes ? new XmlSerializerOptions().CreateReader(stream) : new XmlSerializerOptions().CreateReader(text);
        reader.Read(); Assert.Throws<XmlProcessingException>(() => reader.ReadElementContentAs(typeof(XmlExpandedName), Resolver(reader)));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Wrapper_depth_failure_is_still_terminal_while_namespace_metadata_is_forwarded(bool bytes)
    {
        const string xml = "<r xmlns:p='urn:root'><c xmlns:p='urn:child'/></r>";
        using var text = new RecordingReader(xml, 1); using var stream = new TrackingStream(Encoding.UTF8.GetBytes(xml));
        var options = new XmlSerializerOptions { MaxDepth = 1 };
        using var reader = bytes ? HistoricalNativeReaderFactory.CreateReader(stream, options) : HistoricalNativeReaderFactory.CreateReader(text, options);
        reader.Read(); var resolver = Resolver(reader); var root = resolver.GetNamespacesInScope(CoreXmlNamespaceScope.All);
        Assert.Throws<XmlException>(() => reader.Read()); Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
        int calls = bytes ? stream.Calls : text.Requests.Count;
        Assert.True(calls > 0);
        Assert.Equal("urn:child", resolver.LookupNamespace("p")); Assert.Equal("p", resolver.LookupPrefix("urn:child"));
        Assert.Equal("urn:child", resolver.GetNamespacesInScope(CoreXmlNamespaceScope.Local)["p"]);
        Assert.Equal("urn:root", root["p"]);
        Assert.False(reader.Read()); Assert.False(reader.Read());
        Assert.Equal(calls, bytes ? stream.Calls : text.Requests.Count);
        reader.Close(); reader.Close(); Assert.Equal(CoreXmlReadState.Closed, reader.ReadState);
        Assert.False(text.IsDisposed); Assert.False(stream.IsDisposed);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Native_syntax_failure_context_is_forwarded_without_inventing_a_namespace_reset(bool bytes)
    {
        const string xml = "<r xmlns:p='urn:root'><c xmlns:p='urn:child'></r>";
        using var text = new StringReader(xml); using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        using var reader = bytes ? HistoricalNativeReaderFactory.CreateReader(stream, new XmlSerializerOptions()) : HistoricalNativeReaderFactory.CreateReader(text, new XmlSerializerOptions());
        using var native = Native(xml);
        Assert.Throws<XmlException>(() => Drain(reader)); Assert.Throws<XmlException>(() => Drain(native));
        Assert.Equal(CoreXmlReadState.Error, reader.ReadState); Compare(reader, native);
        Assert.False(reader.Read()); reader.Close(); native.Close(); Compare(reader, native);
    }

    [Theory]
    [InlineData(false, "depth")] [InlineData(true, "depth")]
    [InlineData(false, "entity")] [InlineData(true, "entity")]
    [InlineData(false, "external")] [InlineData(true, "external")]
    [InlineData(false, "prefix")] [InlineData(true, "prefix")]
    public void Namespace_support_does_not_bypass_consuming_limits_or_external_denial(bool bytes, string failure)
    {
        var options = new XmlSerializerOptions { AllowDtd = true };
        string xml;
        switch (failure)
        {
            case "depth": options.MaxDepth = 1; xml = "<r xmlns:p='urn:p'><p:c/></r>"; break;
            case "entity": options.MaxCharactersFromEntities = 3; xml = "<!DOCTYPE r [<!ENTITY e '1234'>]><r>&e;</r>"; break;
            case "external": xml = "<!DOCTYPE r SYSTEM 'https://never-request.invalid/'><r/>"; break;
            default: xml = "<xmlns:r/>"; break;
        }
        using var text = new StringReader(xml); using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        using var reader = bytes ? HistoricalNativeReaderFactory.CreateReader(stream, options) : HistoricalNativeReaderFactory.CreateReader(text, options);
        var resolver = Resolver(reader);
        Assert.Throws<XmlException>(() => { while (reader.Read()) { resolver.GetNamespacesInScope(CoreXmlNamespaceScope.All).Clear(); } });
        Assert.Equal(CoreXmlReadState.Error, reader.ReadState); Assert.False(reader.Read()); Assert.False(reader.Read());
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Native_document_quota_can_reject_during_factory_initialization_without_closing_input(bool bytes)
    {
        string xml = "<r>" + new string('x', 64) + "</r>";
        using var text = new StringReader(xml); using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        var options = new XmlSerializerOptions { AllowDtd = true, MaxCharactersInDocument = 32 };
        var error = Assert.Throws<XmlException>(() =>
        {
            using var reader = bytes ? HistoricalNativeReaderFactory.CreateReader(stream, options) : HistoricalNativeReaderFactory.CreateReader(text, options);
        });
        Assert.Contains("MaxCharactersInDocument", error.Message);
        Assert.True(options.IsReadOnly); Assert.True(stream.CanRead);
        Assert.Equal(0, text.Read(Array.Empty<char>(), 0, 0));
        using var nativeText = new StringReader(xml); using var nativeStream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Parse, MaxCharactersInDocument = 32 };
        var nativeError = Assert.Throws<XmlException>(() =>
        {
            using var native = bytes ? XmlReader.Create(nativeStream, settings) : XmlReader.Create(nativeText, settings);
        });
        Assert.Equal(nativeError.Message, error.Message);
    }

    [Theory]
    [InlineData(-1)] [InlineData(3)] [InlineData(int.MaxValue)]
    public void Resolver_enum_and_null_reverse_lookup_behavior_is_native(int scope)
    {
        const string xml = "<r xmlns:p='urn:p'/>";
        using var source = new StringReader(xml); using var reader = HistoricalNativeReaderFactory.CreateReader(source, new XmlSerializerOptions()); using var native = Native(xml);
        reader.Read(); native.Read();
        var actual = Xunit.Record.Exception(() => Resolver(reader).GetNamespacesInScope((CoreXmlNamespaceScope)scope));
        var expected = Xunit.Record.Exception(() => Resolver(native).GetNamespacesInScope((XmlNamespaceScope)scope));
        Assert.Equal(expected?.GetType(), actual?.GetType());
        Assert.Equal(Resolver(native).LookupPrefix(null!), Resolver(reader).LookupPrefix(null!));
        Assert.Equal(CoreXmlReadState.Interactive, reader.ReadState);
    }

    private static void Compare(CoreXmlReader actual, XmlReader expected)
    {
        var a = Resolver(actual); var e = Resolver(expected);
        foreach (var scope in Enum.GetValues<CoreXmlNamespaceScope>()) Assert.Equal(Sorted(e.GetNamespacesInScope((XmlNamespaceScope)(int)scope)), Sorted(a.GetNamespacesInScope(scope)));
        foreach (string prefix in new[] { "", "xml", "xmlns", "p", "q", "missing" }) Assert.Equal(e.LookupNamespace(prefix), a.LookupNamespace(prefix));
        foreach (string uri in new[] { "", "urn:root", "urn:p", "urn:child", "urn:default", "urn:missing", "http://www.w3.org/XML/1998/namespace", "http://www.w3.org/2000/xmlns/" })
            Assert.Equal(e.LookupPrefix(uri), a.LookupPrefix(uri));
    }
    private static ICoreXmlNamespaceResolver Resolver(CoreXmlReader reader) => Assert.IsAssignableFrom<ICoreXmlNamespaceResolver>(reader);
    private static IXmlNamespaceResolver Resolver(XmlReader reader) => Assert.IsAssignableFrom<IXmlNamespaceResolver>(reader);
    private static string[] Sorted(IDictionary<string, string> values) => values.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => x.Key + "=" + x.Value).ToArray();
    private static XmlReader Native(string xml, bool dtd = false) => XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = dtd ? DtdProcessing.Parse : DtdProcessing.Prohibit, XmlResolver = null });
    private static void Drain(CoreXmlReader reader) { while (reader.Read()) { } }
    private static void Drain(XmlReader reader) { while (reader.Read()) { } }
    private sealed class TrackingStream(byte[] bytes) : MemoryStream(bytes)
    {
        internal int Calls { get; private set; }
        internal bool IsDisposed { get; private set; }
        public override int Read(byte[] buffer, int offset, int count) { Calls++; return base.Read(buffer, offset, Math.Min(1, count)); }
        protected override void Dispose(bool disposing) { IsDisposed = true; base.Dispose(disposing); }
    }
}
