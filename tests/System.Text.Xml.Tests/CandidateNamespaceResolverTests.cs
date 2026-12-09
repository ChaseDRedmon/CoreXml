using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using System.Xml;
using Xunit;
using Xunit.Abstractions;
using RecordingReader = SystemTextXml.Tests.CandidateReaderTests.RecordingReader;

namespace SystemTextXml.Tests;

public sealed class CandidateNamespaceResolverTests(ITestOutputHelper output)
{
    private const string XmlUri = "http://www.w3.org/XML/1998/namespace";
    private const string XmlnsUri = "http://www.w3.org/2000/xmlns/";

    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(7)] [InlineData(64)]
    public void Scope_and_reverse_lookup_traces_match_native_through_all_visible_cursors(int buffer)
    {
        const string xml = "<?xml version='1.0'?><r xmlns='urn:root' xmlns:p='urn:p' xmlns:q='urn:p' a='v'>" +
            "<p:c xmlns='' xmlns:p='urn:shadow' p:a='v'>text<e xmlns:q='urn:q'/></p:c>" +
            "<p:s/><!--m--><?pi data?></r>";
        using var candidate = Candidate(xml, buffer); using var native = Native(xml);
        AssertEquivalent(candidate, native);
        while (candidate.Read())
        {
            Assert.True(native.Read());
            Assert.Equal((CoreXmlNodeType)(int)native.NodeType, candidate.NodeType); Assert.Equal(native.Name, candidate.Name);
            AssertEquivalent(candidate, native);
            if (candidate.MoveToFirstAttribute())
            {
                Assert.True(native.MoveToFirstAttribute());
                do
                {
                    AssertEquivalent(candidate, native);
                    Assert.True(candidate.ReadAttributeValue()); Assert.True(native.ReadAttributeValue());
                    AssertEquivalent(candidate, native);
                    Assert.False(candidate.ReadAttributeValue()); Assert.False(native.ReadAttributeValue());
                    bool next = candidate.MoveToNextAttribute(); Assert.Equal(next, native.MoveToNextAttribute());
                    if (!next) break;
                } while (true);
                Assert.True(candidate.MoveToElement()); Assert.True(native.MoveToElement());
            }
        }
        Assert.False(native.Read()); AssertEquivalent(candidate, native);
    }

    [Theory]
    [InlineData(XmlNamespaceScope.All)] [InlineData(XmlNamespaceScope.ExcludeXml)] [InlineData(XmlNamespaceScope.Local)]
    public void Scope_results_are_fresh_mutable_snapshots_not_manager_views(XmlNamespaceScope scope)
    {
        const string xml = "<r xmlns='urn:root' xmlns:p='urn:p'><child xmlns:p='urn:child'/></r>";
        using var candidate = Candidate(xml); using var native = Native(xml);
        CheckActual(candidate); CheckNative(native);

        void CheckActual(CoreXmlReader reader)
        {
            Assert.True(reader.Read()); var resolver = Resolver(reader);
            var snapshot = resolver.GetNamespacesInScope((CoreXmlNamespaceScope)(int)scope);
            var retained = resolver.GetNamespacesInScope((CoreXmlNamespaceScope)(int)scope);
            Assert.NotSame(snapshot, retained); Assert.False(snapshot.IsReadOnly);
            string[] original = Sorted(retained);
            snapshot["p"] = "https://never-resolve.invalid/"; snapshot["fake"] = "file:///never-read"; snapshot.Clear();
            Assert.Equal("urn:p", resolver.LookupNamespace("p"));
            Assert.Equal(original, Sorted(resolver.GetNamespacesInScope((CoreXmlNamespaceScope)(int)scope)));
            Assert.True(reader.Read()); Assert.Equal("urn:child", resolver.LookupNamespace("p"));
            Assert.Equal(original, Sorted(retained));
            reader.Close(); Assert.Equal(original, Sorted(retained));
        }
        void CheckNative(XmlReader reader)
        {
            Assert.True(reader.Read()); var resolver = Resolver(reader);
            var snapshot = resolver.GetNamespacesInScope(scope);
            var retained = resolver.GetNamespacesInScope(scope);
            Assert.NotSame(snapshot, retained); Assert.False(snapshot.IsReadOnly);
            string[] original = Sorted(retained);
            snapshot["p"] = "https://never-resolve.invalid/"; snapshot["fake"] = "file:///never-read"; snapshot.Clear();
            Assert.Equal("urn:p", resolver.LookupNamespace("p"));
            Assert.Equal(original, Sorted(resolver.GetNamespacesInScope(scope)));
            Assert.True(reader.Read()); Assert.Equal("urn:child", resolver.LookupNamespace("p"));
            Assert.Equal(original, Sorted(retained));
            reader.Close(); Assert.Equal(original, Sorted(retained));
        }
    }

    [Theory]
    [InlineData(-1)] [InlineData(3)] [InlineData(int.MinValue)] [InlineData(int.MaxValue)]
    public void Scope_enum_edges_delegate_to_the_same_native_manager_contract(int scope)
    {
        const string xml = "<r xmlns:p='urn:p'/>";
        using var candidate = Candidate(xml); using var native = Native(xml);
        candidate.Read(); native.Read();
        IDictionary<string, string>? actual = null, expected = null;
        var actualError = Xunit.Record.Exception(() => actual = Resolver(candidate).GetNamespacesInScope((CoreXmlNamespaceScope)scope));
        var expectedError = Xunit.Record.Exception(() => expected = Resolver(native).GetNamespacesInScope((XmlNamespaceScope)scope));
        Assert.Equal(expectedError?.GetType(), actualError?.GetType());
        if (expectedError is null) Assert.Equal(Sorted(expected!), Sorted(actual!));
        Assert.Equal(CoreXmlReadState.Interactive, candidate.ReadState);
        Assert.Equal("urn:p", candidate.LookupNamespace("p"));
    }

    [Theory]
    [InlineData("")] [InlineData("urn:p")] [InlineData("urn:missing")]
    [InlineData(XmlUri)] [InlineData(XmlnsUri)] [InlineData(null)]
    public void Reverse_lookup_including_null_matches_native(string? uri)
    {
        const string xml = "<r xmlns='urn:default' xmlns:p='urn:p' xmlns:q='urn:p'><child xmlns:p='urn:other'/></r>";
        using var candidate = Candidate(xml); using var native = Native(xml);
        while (candidate.Read())
        {
            Assert.True(native.Read());
            Assert.Equal(Resolver(native).LookupPrefix(uri!), Resolver(candidate).LookupPrefix(uri!));
        }
    }

    [Fact]
    public void Existing_forward_lookup_null_validation_is_preserved()
    {
        using var reader = Candidate("<r/>");
        Assert.Throws<ArgumentNullException>(() => reader.LookupNamespace(null!));
        Assert.Throws<ArgumentNullException>(() => Resolver(reader).LookupNamespace(null!));
        Assert.Equal(CoreXmlReadState.Initial, reader.ReadState);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void DTD_defaulted_namespace_attributes_bind_before_resolver_publication(bool bytes)
    {
        const string xml = "<!DOCTYPE p:r [<!ENTITY uri 'urn:default'><!ATTLIST p:r xmlns:p NMTOKENS '  &uri;  '>]><p:r/>";
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        using var candidate = bytes ? new CandidateXmlReader(stream, true, bufferSize: 1, historicalExperimentalSemantics: true) : Candidate(xml, 1, true);
        using var native = Native(xml);
        Assert.True(candidate.Read()); Assert.True(native.Read()); AssertEquivalent(candidate, native);
        Assert.True(candidate.Read()); Assert.True(native.Read()); AssertEquivalent(candidate, native);
        Assert.Equal("urn:default", candidate.NamespaceURI);
        Assert.Equal("p", Resolver(candidate).LookupPrefix("urn:default"));
        Assert.True(candidate.MoveToAttribute("xmlns:p")); Assert.True(candidate.IsDefault);
        Assert.True(native.MoveToAttribute("xmlns:p")); AssertEquivalent(candidate, native);
    }

    [Fact]
    public void Queries_do_not_consume_chunk_offsets_or_rebind_trimmed_namespace_attributes()
    {
        const string xml = "<r xmlns:p='urn:p'><p:c/></r>";
        using var candidate = Candidate(xml); using var native = Native(xml);
        CheckActual(candidate); CheckNative(native);

        void CheckActual(CoreXmlReader reader)
        {
            reader.Read(); reader.MoveToAttribute("xmlns:p");
            var chunk = new char[2]; Assert.Equal(2, reader.ReadValueChunk(chunk, 0, 2)); Assert.Equal("ur", new string(chunk));
            var resolver = Resolver(reader);
            foreach (var scope in Enum.GetValues<CoreXmlNamespaceScope>()) resolver.GetNamespacesInScope(scope);
            Assert.Equal("p", resolver.LookupPrefix("urn:p")); Assert.Equal("urn:p", resolver.LookupNamespace("p"));
            Assert.Equal(2, reader.ReadValueChunk(chunk, 0, 2)); Assert.Equal("n:", new string(chunk));
            // #419 keeps _node.Attributes immutable so GetAttribute returns "urn:p" (CheckNative retains System.Xml's destructive trim quirk).
            Assert.Equal("p", reader.Value); Assert.Equal("urn:p", reader.GetAttribute("xmlns:p"));
            Assert.Equal("urn:p", resolver.LookupNamespace("p")); Assert.Equal("p", resolver.LookupPrefix("urn:p"));
            reader.Read(); Assert.Equal("urn:p", reader.NamespaceURI);
        }
        void CheckNative(XmlReader reader)
        {
            reader.Read(); reader.MoveToAttribute("xmlns:p");
            var chunk = new char[2]; Assert.Equal(2, reader.ReadValueChunk(chunk, 0, 2)); Assert.Equal("ur", new string(chunk));
            var resolver = Resolver(reader);
            foreach (var scope in Enum.GetValues<XmlNamespaceScope>()) resolver.GetNamespacesInScope(scope);
            Assert.Equal("p", resolver.LookupPrefix("urn:p")); Assert.Equal("urn:p", resolver.LookupNamespace("p"));
            Assert.Equal(2, reader.ReadValueChunk(chunk, 0, 2)); Assert.Equal("n:", new string(chunk));
            Assert.Equal("p", reader.Value); Assert.Equal("p", reader.GetAttribute("xmlns:p"));
            Assert.Equal("urn:p", resolver.LookupNamespace("p")); Assert.Equal("p", resolver.LookupPrefix("urn:p"));
            reader.Read(); Assert.Equal("urn:p", reader.NamespaceURI);
        }
    }

    [Theory]
    [InlineData("p:name", "name", "urn:inner")]
    [InlineData("plain", "plain", "urn:default")]
    public void Inherited_QName_conversion_uses_the_new_resolver_before_leaving_element_scope(string text, string local, string uri)
    {
        string xml = "<r xmlns:p='urn:outer'><v xmlns='urn:default' xmlns:p='urn:inner'>" + text + "</v><e/></r>";
        using var candidate = Candidate(xml); using var native = Native(xml);
        CheckActual(candidate); CheckNative(native);

        void CheckActual(CoreXmlReader reader)
        {
            reader.Read(); reader.Read();
            var value = Assert.IsType<XmlExpandedName>(reader.ReadElementContentAs(typeof(XmlExpandedName), Resolver(reader)));
            Assert.Equal(new XmlExpandedName(local, uri), value);
            Assert.Equal("e", reader.Name); Assert.Equal("urn:outer", Resolver(reader).LookupNamespace("p"));
        }
        void CheckNative(XmlReader reader)
        {
            reader.Read(); reader.Read();
            var value = Assert.IsType<XmlQualifiedName>(reader.ReadElementContentAs(typeof(XmlQualifiedName), Resolver(reader)));
            Assert.Equal(new XmlQualifiedName(local, uri), value);
            Assert.Equal("e", reader.Name); Assert.Equal("urn:outer", resolverPrefix(reader));
        }
        static string? resolverPrefix(XmlReader reader) => Resolver(reader).LookupNamespace("p");
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Framework_subtree_reconstructs_namespace_scope_like_native_and_restores_parent(bool earlyClose)
    {
        const string xml = "<r xmlns:p='urn:outer'><sub xmlns:q='urn:inner'><p:c/></sub><e/></r>";
        using var candidate = Candidate(xml); using var native = Native(xml);
        // Capture BOTH complete traces before asserting: the old assertion stopped before native ran.
        var expected = TraceNative(native); var actual = TraceActual(candidate);
        output.WriteLine("Native parent type: " + native.GetType().FullName);
        output.WriteLine("Candidate parent type: " + candidate.GetType().FullName);
        output.WriteLine("Native trace:\n" + string.Join('\n', expected));
        output.WriteLine("Candidate trace:\n" + string.Join('\n', actual));
        Assert.Equal(expected, actual);
        Assert.Contains(actual, x => x.StartsWith("root|", StringComparison.Ordinal) && x.Contains("|p=<null>|q=urn:inner|", StringComparison.Ordinal));
        Assert.Contains(actual, x => x.StartsWith("child|", StringComparison.Ordinal) && x.Contains("|p=urn:outer|q=urn:inner|", StringComparison.Ordinal));
        Assert.Contains(actual, x => x.StartsWith("after-close|Interactive|EndElement|sub|p=urn:outer|q=urn:inner|", StringComparison.Ordinal));
        Assert.Contains(actual, x => x.StartsWith("next|Interactive|Element|e|p=urn:outer|q=<null>|", StringComparison.Ordinal));

        List<string> TraceActual(CoreXmlReader reader)
        {
            var trace = new List<string>();
            reader.Read(); reader.Read(); trace.Add(SnapshotActual("parent", reader));
            using (var subtree = reader.ReadSubtree())
            {
                trace.Add(SnapshotActual("initial", subtree));
                subtree.Read(); trace.Add(SnapshotActual("root", subtree));
                subtree.Read(); trace.Add(SnapshotActual("child", subtree));
                if (!earlyClose)
                {
                    while (subtree.Read()) trace.Add(SnapshotActual("later", subtree));
                    trace.Add(SnapshotActual("eof", subtree));
                }
            }
            trace.Add(SnapshotActual("after-close", reader));
            reader.Read(); trace.Add(SnapshotActual("next", reader));
            return trace;
        }
        static string SnapshotActual(string stage, CoreXmlReader reader)
        {
            var resolver = Resolver(reader);
            return $"{stage}|{reader.ReadState}|{reader.NodeType}|{reader.Name}|p={resolver.LookupNamespace("p") ?? "<null>"}|q={resolver.LookupNamespace("q") ?? "<null>"}|" +
                $"reverse={resolver.LookupPrefix("urn:outer") ?? "<null>"},{resolver.LookupPrefix("urn:inner") ?? "<null>"}|" +
                string.Join('|', Enum.GetValues<CoreXmlNamespaceScope>().Select(scope => scope + ":" + string.Join(';', Sorted(resolver.GetNamespacesInScope(scope)))));
        }
        List<string> TraceNative(XmlReader reader)
        {
            var trace = new List<string>();
            reader.Read(); reader.Read(); trace.Add(SnapshotNative("parent", reader));
            using (var subtree = reader.ReadSubtree())
            {
                trace.Add(SnapshotNative("initial", subtree));
                subtree.Read(); trace.Add(SnapshotNative("root", subtree));
                subtree.Read(); trace.Add(SnapshotNative("child", subtree));
                if (!earlyClose)
                {
                    while (subtree.Read()) trace.Add(SnapshotNative("later", subtree));
                    trace.Add(SnapshotNative("eof", subtree));
                }
            }
            trace.Add(SnapshotNative("after-close", reader));
            reader.Read(); trace.Add(SnapshotNative("next", reader));
            return trace;
        }
        static string SnapshotNative(string stage, XmlReader reader)
        {
            var resolver = Resolver(reader);
            return $"{stage}|{reader.ReadState}|{reader.NodeType}|{reader.Name}|p={resolver.LookupNamespace("p") ?? "<null>"}|q={resolver.LookupNamespace("q") ?? "<null>"}|" +
                $"reverse={resolver.LookupPrefix("urn:outer") ?? "<null>"},{resolver.LookupPrefix("urn:inner") ?? "<null>"}|" +
                string.Join('|', Enum.GetValues<XmlNamespaceScope>().Select(scope => scope + ":" + string.Join(';', Sorted(resolver.GetNamespacesInScope(scope)))));
        }
    }

    [Theory]
    [InlineData(0x037F)] [InlineData(0x200C)] [InlineData(0x10000)] [InlineData(0xEFFFF)]
    public void Fifth_edition_prefixes_use_existing_candidate_bindings_without_native_name_checks(int scalar)
    {
        string prefix = char.ConvertFromUtf32(scalar);
        using var reader = Candidate("<" + prefix + ":r xmlns:" + prefix + "='urn:unicode'/>", 1);
        Assert.True(reader.Read()); var resolver = Resolver(reader);
        Assert.Equal("urn:unicode", resolver.LookupNamespace(prefix)); Assert.Equal(prefix, resolver.LookupPrefix("urn:unicode"));
        Assert.Equal("urn:unicode", resolver.GetNamespacesInScope(CoreXmlNamespaceScope.Local)[prefix]);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Readonly_resolution_has_no_input_budget_cursor_or_entity_frame_effects(bool bytes)
    {
        const string xml = "<!DOCTYPE r [<!ENTITY e 'text<p:c/>'>]><r xmlns:p='https://never-request.invalid/'>&e;</r>";
        foreach (int buffer in new[] { 1, 7, 64 })
        {
            using var text = new RecordingReader(xml, 1); using var stream = new TrackingStream(Encoding.UTF8.GetBytes(xml));
            using var reader = bytes ? new CandidateXmlReader(stream, true, bufferSize: buffer, historicalExperimentalSemantics: true) : new CandidateXmlReader(text, true, bufferSize: buffer, historicalExperimentalSemantics: true);
            reader.Read(); reader.Read(); reader.Read();
            Assert.Equal(CoreXmlNodeType.Text, reader.NodeType); Assert.Equal(1, reader.Input.EntityDepth);
            var location = reader.Input.Location;
            long document = reader.Input.Budget.DocumentCharacters, entity = reader.Input.Budget.EntityCharacters;
            int calls = bytes ? stream.Calls : text.Requests.Count;
            var resolver = Resolver(reader);
            for (int i = 0; i < 10; i++)
            {
                foreach (var scope in Enum.GetValues<CoreXmlNamespaceScope>()) resolver.GetNamespacesInScope(scope).Clear();
                Assert.Equal("p", resolver.LookupPrefix("https://never-request.invalid/"));
                Assert.Equal("https://never-request.invalid/", resolver.LookupNamespace("p"));
            }
            Assert.Equal(location, reader.Input.Location); Assert.Equal(1, reader.Input.EntityDepth);
            Assert.Equal(document, reader.Input.Budget.DocumentCharacters); Assert.Equal(entity, reader.Input.Budget.EntityCharacters);
            Assert.Equal(calls, bytes ? stream.Calls : text.Requests.Count); Assert.Equal("text", reader.Value);
            Assert.True(reader.Read()); Assert.Equal("p:c", reader.Name);
            reader.Close(); reader.Close(); Assert.False(text.IsDisposed); Assert.False(stream.IsDisposed);
        }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Candidate_terminal_cleanup_clears_live_context_but_keeps_detached_snapshots(bool fault)
    {
        using var source = new RecordingReader("<r xmlns:p='urn:p'><p:c></r>", 1);
        using var reader = new CandidateXmlReader(source, bufferSize: 1, historicalExperimentalSemantics: true);
        reader.Read(); var resolver = Resolver(reader);
        var snapshot = resolver.GetNamespacesInScope(CoreXmlNamespaceScope.All);
        if (fault)
        {
            reader.Read(); Assert.Throws<ParserFailure>(() => reader.Read()); Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
        }
        else { reader.Close(); Assert.Equal(CoreXmlReadState.Closed, reader.ReadState); }
        var empty = new XmlNamespaceManager(new NameTable());
        foreach (var scope in Enum.GetValues<CoreXmlNamespaceScope>())
            Assert.Equal(Sorted(empty.GetNamespacesInScope((XmlNamespaceScope)(int)scope)), Sorted(resolver.GetNamespacesInScope(scope)));
        Assert.Equal(empty.LookupPrefix("urn:p"), resolver.LookupPrefix("urn:p")); Assert.Null(resolver.LookupNamespace("p"));
        Assert.Equal("urn:p", snapshot["p"]);
        int calls = source.Requests.Count;
        Assert.False(reader.Read()); reader.Close(); reader.Close();
        Assert.Equal(calls, source.Requests.Count); Assert.False(source.IsDisposed);
    }

    private static void AssertEquivalent(CoreXmlReader actual, XmlReader expected)
    {
        var a = Resolver(actual); var e = Resolver(expected);
        foreach (var scope in Enum.GetValues<XmlNamespaceScope>())
            Assert.Equal(Sorted(e.GetNamespacesInScope(scope)), Sorted(a.GetNamespacesInScope((CoreXmlNamespaceScope)(int)scope)));
        foreach (string prefix in new[] { "", "xml", "xmlns", "p", "q", "missing" })
            Assert.Equal(e.LookupNamespace(prefix), a.LookupNamespace(prefix));
        foreach (string uri in new[] { "", XmlUri, XmlnsUri, "urn:root", "urn:p", "urn:q", "urn:shadow", "urn:default", "urn:missing" })
            Assert.Equal(e.LookupPrefix(uri), a.LookupPrefix(uri));
    }
    private static string[] Sorted(IDictionary<string, string> namespaces) => namespaces.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => x.Key + "=" + x.Value).ToArray();
    private static ICoreXmlNamespaceResolver Resolver(CoreXmlReader reader) => Assert.IsAssignableFrom<ICoreXmlNamespaceResolver>(reader);
    private static IXmlNamespaceResolver Resolver(XmlReader reader) => Assert.IsAssignableFrom<IXmlNamespaceResolver>(reader);
    private static CandidateXmlReader Candidate(string xml, int buffer = 4096, bool allowDtd = false) => new(new StringReader(xml), allowDtd, bufferSize: buffer, historicalExperimentalSemantics: true);
    private static XmlReader Native(string xml) => XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Parse, XmlResolver = null });
    private sealed class TrackingStream(byte[] bytes) : MemoryStream(bytes)
    {
        internal int Calls { get; private set; }
        internal bool IsDisposed { get; private set; }
        public override int Read(byte[] buffer, int offset, int count) { Calls++; return base.Read(buffer, offset, Math.Min(1, count)); }
        protected override void Dispose(bool disposing) { IsDisposed = true; base.Dispose(disposing); }
    }
}
