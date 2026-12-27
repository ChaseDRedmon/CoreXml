using System.Text;
using CoreXml;
using System.Xml;
using XmlTools.Shared.HistoricalNativeReader;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class PublicReaderNamespaceTests
{
    [TestCase(false)] [TestCase(true)]
    public void Both_public_factories_preserve_native_scope_queries_through_navigation(bool bytes)
    {
        const string xml = "<r xmlns='urn:root' xmlns:p='urn:p' xmlns:q='urn:p'><c xmlns='' xmlns:p='urn:child' p:a='v'>text<e/></c><p:s/></r>";
        using var text = new StringReader(xml); using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        var options = new XmlSerializerOptions();
        using var reader = bytes ? HistoricalNativeReaderFactory.CreateReader(stream, options) : HistoricalNativeReaderFactory.CreateReader(text, options);
        using var native = Native(xml);
        options.IsReadOnly.ShouldBeTrue(); Compare(reader, native);
        while (reader.Read())
        {
            native.Read().ShouldBeTrue(); reader.NodeType.ShouldBe((CoreXmlNodeType)(int)native.NodeType); reader.Name.ShouldBe(native.Name);
            Compare(reader, native);
            if (reader.MoveToFirstAttribute())
            {
                native.MoveToFirstAttribute().ShouldBeTrue();
                do
                {
                    Compare(reader, native);
                    reader.ReadAttributeValue().ShouldBeTrue(); native.ReadAttributeValue().ShouldBeTrue(); Compare(reader, native);
                    bool next = reader.MoveToNextAttribute(); native.MoveToNextAttribute().ShouldBe(next);
                    if (!next) break;
                } while (true);
                reader.MoveToElement().ShouldBeTrue(); native.MoveToElement().ShouldBeTrue();
            }
        }
        native.Read().ShouldBeFalse(); Compare(reader, native);
        reader.Close(); native.Close(); Compare(reader, native);
    }
    [TestCase(false)] [TestCase(true)]
    public void Scope_snapshots_are_isolated_and_queries_do_not_read_or_move_the_cursor(bool bytes)
    {
        const string xml = "<r xmlns:p='https://never-request.invalid/' a='value'><p:c/></r>";
        using var text = new RecordingReader(xml, 1); using var stream = new TrackingStream(Encoding.UTF8.GetBytes(xml));
        using var reader = bytes ? HistoricalNativeReaderFactory.CreateReader(stream, new XmlSerializerOptions()) : HistoricalNativeReaderFactory.CreateReader(text, new XmlSerializerOptions());
        reader.Read().ShouldBeTrue(); reader.MoveToAttribute("a").ShouldBeTrue();
        var resolver = Resolver(reader);
        int calls = bytes ? stream.Calls : text.Requests.Count;
        (calls > 0).ShouldBeTrue(); // Establish that the native synchronous read path is instrumented.
        var position = (reader.NodeType, reader.Name, reader.Value, reader.Depth, reader.ReadState);
        foreach (var scope in Enum.GetValues<CoreXmlNamespaceScope>())
        {
            var first = resolver.GetNamespacesInScope(scope); var saved = resolver.GetNamespacesInScope(scope);
            saved.ShouldNotBeSameAs(first); first.IsReadOnly.ShouldBeFalse();
            string[] original = Sorted(saved);
            first["p"] = "file:///never-open"; first.Clear();
            Sorted(resolver.GetNamespacesInScope(scope)).ShouldBe(original);
            resolver.LookupPrefix("https://never-request.invalid/").ShouldBe("p");
            resolver.LookupNamespace("p").ShouldBe("https://never-request.invalid/");
        }
        ((reader.NodeType, reader.Name, reader.Value, reader.Depth, reader.ReadState)).ShouldBe(position);
        (bytes ? stream.Calls : text.Requests.Count).ShouldBe(calls);
        reader.Close(); reader.Close(); text.IsDisposed.ShouldBeFalse(); stream.IsDisposed.ShouldBeFalse();
    }
    [TestCase(false)] [TestCase(true)]
    public void DTD_defaulted_namespace_binding_and_normalization_remain_native(bool bytes)
    {
        const string xml = "<!DOCTYPE p:r [<!ENTITY uri 'urn:default'><!ATTLIST p:r xmlns:p NMTOKENS ' &uri; '>]><p:r/>";
        using var text = new StringReader(xml); using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        var options = new XmlSerializerOptions { AllowDtd = true };
        using var reader = bytes ? HistoricalNativeReaderFactory.CreateReader(stream, options) : HistoricalNativeReaderFactory.CreateReader(text, options);
        using var native = Native(xml, true);
        reader.Read().ShouldBeTrue(); native.Read().ShouldBeTrue(); Compare(reader, native);
        reader.Read().ShouldBeTrue(); native.Read().ShouldBeTrue(); Compare(reader, native);
        reader.NamespaceURI.ShouldBe("urn:default"); Resolver(reader).LookupPrefix("urn:default").ShouldBe("p");
        reader.MoveToAttribute("xmlns:p").ShouldBeTrue(); native.MoveToAttribute("xmlns:p").ShouldBeTrue();
        reader.IsDefault.ShouldBeTrue(); reader.IsDefault.ShouldBe(native.IsDefault);
        reader.Value.ShouldBe("urn:default");
        reader.ReadAttributeValue().ShouldBeTrue(); reader.IsDefault.ShouldBeFalse();
    }
    [TestCase(false,"p:name","name","urn:inner")]
    [TestCase(true,"p:name","name","urn:inner")]
    [TestCase(false,"plain","plain","urn:default")]
    [TestCase(true,"plain","plain","urn:default")]
    public void Public_reader_QName_conversion_uses_current_scope(bool bytes, string value, string local, string uri)
    {
        string xml = "<r xmlns:p='urn:outer'><v xmlns='urn:default' xmlns:p='urn:inner'>" + value + "</v><e/></r>";
        using var text = new StringReader(xml); using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        using var reader = bytes ? new XmlSerializerOptions().CreateReader(stream) : new XmlSerializerOptions().CreateReader(text);
        reader.Read(); reader.Read();
        reader.ReadElementContentAs(typeof(XmlExpandedName), Resolver(reader)).ShouldBeOfType<XmlExpandedName>().ShouldBe(new XmlExpandedName(local, uri));
        reader.Name.ShouldBe("e"); Resolver(reader).LookupNamespace("p").ShouldBe("urn:outer");
    }
    [TestCase(false)] [TestCase(true)]
    public void Unknown_QName_prefix_is_not_silently_substituted(bool bytes)
    {
        const string xml = "<r>missing:name</r>";
        using var text = new StringReader(xml); using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        using var reader = bytes ? new XmlSerializerOptions().CreateReader(stream) : new XmlSerializerOptions().CreateReader(text);
        reader.Read(); ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => reader.ReadElementContentAs(typeof(XmlExpandedName), Resolver(reader)));
    }
    [TestCase(false)] [TestCase(true)]
    public void Wrapper_depth_failure_is_still_terminal_while_namespace_metadata_is_forwarded(bool bytes)
    {
        const string xml = "<r xmlns:p='urn:root'><c xmlns:p='urn:child'/></r>";
        using var text = new RecordingReader(xml, 1); using var stream = new TrackingStream(Encoding.UTF8.GetBytes(xml));
        var options = new XmlSerializerOptions { MaxDepth = 1 };
        using var reader = bytes ? HistoricalNativeReaderFactory.CreateReader(stream, options) : HistoricalNativeReaderFactory.CreateReader(text, options);
        reader.Read(); var resolver = Resolver(reader); var root = resolver.GetNamespacesInScope(CoreXmlNamespaceScope.All);
        ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => reader.Read()); reader.ReadState.ShouldBe(CoreXmlReadState.Error);
        int calls = bytes ? stream.Calls : text.Requests.Count;
        (calls > 0).ShouldBeTrue();
        resolver.LookupNamespace("p").ShouldBe("urn:child"); resolver.LookupPrefix("urn:child").ShouldBe("p");
        resolver.GetNamespacesInScope(CoreXmlNamespaceScope.Local)["p"].ShouldBe("urn:child");
        root["p"].ShouldBe("urn:root");
        reader.Read().ShouldBeFalse(); reader.Read().ShouldBeFalse();
        (bytes ? stream.Calls : text.Requests.Count).ShouldBe(calls);
        reader.Close(); reader.Close(); reader.ReadState.ShouldBe(CoreXmlReadState.Closed);
        text.IsDisposed.ShouldBeFalse(); stream.IsDisposed.ShouldBeFalse();
    }
    [TestCase(false)] [TestCase(true)]
    public void Native_syntax_failure_context_is_forwarded_without_inventing_a_namespace_reset(bool bytes)
    {
        const string xml = "<r xmlns:p='urn:root'><c xmlns:p='urn:child'></r>";
        using var text = new StringReader(xml); using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        using var reader = bytes ? HistoricalNativeReaderFactory.CreateReader(stream, new XmlSerializerOptions()) : HistoricalNativeReaderFactory.CreateReader(text, new XmlSerializerOptions());
        using var native = Native(xml);
        ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => Drain(reader)); ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => Drain(native));
        reader.ReadState.ShouldBe(CoreXmlReadState.Error); Compare(reader, native);
        reader.Read().ShouldBeFalse(); reader.Close(); native.Close(); Compare(reader, native);
    }
    [TestCase(false,"depth")] [TestCase(true,"depth")]
    [TestCase(false,"entity")] [TestCase(true,"entity")]
    [TestCase(false,"external")] [TestCase(true,"external")]
    [TestCase(false,"prefix")] [TestCase(true,"prefix")]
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
        ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => { while (reader.Read()) { resolver.GetNamespacesInScope(CoreXmlNamespaceScope.All).Clear(); } });
        reader.ReadState.ShouldBe(CoreXmlReadState.Error); reader.Read().ShouldBeFalse(); reader.Read().ShouldBeFalse();
    }
    [TestCase(false)] [TestCase(true)]
    public void Native_document_quota_can_reject_during_factory_initialization_without_closing_input(bool bytes)
    {
        string xml = "<r>" + new string('x', 64) + "</r>";
        using var text = new StringReader(xml); using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        var options = new XmlSerializerOptions { AllowDtd = true, MaxCharactersInDocument = 32 };
        var error = ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() =>
        {
            using var reader = bytes ? HistoricalNativeReaderFactory.CreateReader(stream, options) : HistoricalNativeReaderFactory.CreateReader(text, options);
        });
        error.Message.ShouldContain("MaxCharactersInDocument",Shouldly.Case.Sensitive);
        options.IsReadOnly.ShouldBeTrue(); stream.CanRead.ShouldBeTrue();
        text.Read(Array.Empty<char>(), 0, 0).ShouldBe(0);
        using var nativeText = new StringReader(xml); using var nativeStream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Parse, MaxCharactersInDocument = 32 };
        var nativeError = ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() =>
        {
            using var native = bytes ? XmlReader.Create(nativeStream, settings) : XmlReader.Create(nativeText, settings);
        });
        error.Message.ShouldBe(nativeError.Message);
    }
    [TestCase(-1)] [TestCase(3)] [TestCase(int.MaxValue)]
    public void Resolver_enum_and_null_reverse_lookup_behavior_is_native(int scope)
    {
        const string xml = "<r xmlns:p='urn:p'/>";
        using var source = new StringReader(xml); using var reader = HistoricalNativeReaderFactory.CreateReader(source, new XmlSerializerOptions()); using var native = Native(xml);
        reader.Read(); native.Read();
        var actual = TestRecord.Exception(() => Resolver(reader).GetNamespacesInScope((CoreXmlNamespaceScope)scope));
        var expected = TestRecord.Exception(() => Resolver(native).GetNamespacesInScope((XmlNamespaceScope)scope));
        (actual?.GetType()).ShouldBe(expected?.GetType());
        Resolver(reader).LookupPrefix(null!).ShouldBe(Resolver(native).LookupPrefix(null!));
        reader.ReadState.ShouldBe(CoreXmlReadState.Interactive);
    }

    private static void Compare(CoreXmlReader actual, XmlReader expected)
    {
        var a = Resolver(actual); var e = Resolver(expected);
        foreach (var scope in Enum.GetValues<CoreXmlNamespaceScope>()) Sorted(a.GetNamespacesInScope(scope)).ShouldBe(Sorted(e.GetNamespacesInScope((XmlNamespaceScope)(int)scope)));
        foreach (string prefix in new[] { "", "xml", "xmlns", "p", "q", "missing" }) a.LookupNamespace(prefix).ShouldBe(e.LookupNamespace(prefix));
        foreach (string uri in new[] { "", "urn:root", "urn:p", "urn:child", "urn:default", "urn:missing", "http://www.w3.org/XML/1998/namespace", "http://www.w3.org/2000/xmlns/" })
            a.LookupPrefix(uri).ShouldBe(e.LookupPrefix(uri));
    }
    private static ICoreXmlNamespaceResolver Resolver(CoreXmlReader reader) => reader.ShouldBeAssignableTo<ICoreXmlNamespaceResolver>();
    private static IXmlNamespaceResolver Resolver(XmlReader reader) => reader.ShouldBeAssignableTo<IXmlNamespaceResolver>();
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
