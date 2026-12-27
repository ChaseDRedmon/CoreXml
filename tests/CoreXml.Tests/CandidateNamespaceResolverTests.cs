using System.Text;
using CoreXml.Internal.Reader;
using System.Xml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class CandidateNamespaceResolverTests
{
    private const string XmlUri = "http://www.w3.org/XML/1998/namespace";
    private const string XmlnsUri = "http://www.w3.org/2000/xmlns/";
    [TestCase(1)] [TestCase(2)] [TestCase(7)] [TestCase(64)]
    public void Scope_and_reverse_lookup_traces_match_native_through_all_visible_cursors(int buffer)
    {
        const string xml = "<?xml version='1.0'?><r xmlns='urn:root' xmlns:p='urn:p' xmlns:q='urn:p' a='v'>" +
            "<p:c xmlns='' xmlns:p='urn:shadow' p:a='v'>text<e xmlns:q='urn:q'/></p:c>" +
            "<p:s/><!--m--><?pi data?></r>";
        using var candidate = Candidate(xml, buffer); using var native = Native(xml);
        AssertEquivalent(candidate, native);
        while (candidate.Read())
        {
            native.Read().ShouldBeTrue();
            candidate.NodeType.ShouldBe((CoreXmlNodeType)(int)native.NodeType); candidate.Name.ShouldBe(native.Name);
            AssertEquivalent(candidate, native);
            if (candidate.MoveToFirstAttribute())
            {
                native.MoveToFirstAttribute().ShouldBeTrue();
                do
                {
                    AssertEquivalent(candidate, native);
                    candidate.ReadAttributeValue().ShouldBeTrue(); native.ReadAttributeValue().ShouldBeTrue();
                    AssertEquivalent(candidate, native);
                    candidate.ReadAttributeValue().ShouldBeFalse(); native.ReadAttributeValue().ShouldBeFalse();
                    bool next = candidate.MoveToNextAttribute(); native.MoveToNextAttribute().ShouldBe(next);
                    if (!next) break;
                } while (true);
                candidate.MoveToElement().ShouldBeTrue(); native.MoveToElement().ShouldBeTrue();
            }
        }
        native.Read().ShouldBeFalse(); AssertEquivalent(candidate, native);
    }
    [TestCase(XmlNamespaceScope.All)] [TestCase(XmlNamespaceScope.ExcludeXml)] [TestCase(XmlNamespaceScope.Local)]
    public void Scope_results_are_fresh_mutable_snapshots_not_manager_views(XmlNamespaceScope scope)
    {
        const string xml = "<r xmlns='urn:root' xmlns:p='urn:p'><child xmlns:p='urn:child'/></r>";
        using var candidate = Candidate(xml); using var native = Native(xml);
        CheckActual(candidate); CheckNative(native);

        void CheckActual(CoreXmlReader reader)
        {
            reader.Read().ShouldBeTrue(); var resolver = Resolver(reader);
            var snapshot = resolver.GetNamespacesInScope((CoreXmlNamespaceScope)(int)scope);
            var retained = resolver.GetNamespacesInScope((CoreXmlNamespaceScope)(int)scope);
            retained.ShouldNotBeSameAs(snapshot); snapshot.IsReadOnly.ShouldBeFalse();
            string[] original = Sorted(retained);
            snapshot["p"] = "https://never-resolve.invalid/"; snapshot["fake"] = "file:///never-read"; snapshot.Clear();
            resolver.LookupNamespace("p").ShouldBe("urn:p");
            Sorted(resolver.GetNamespacesInScope((CoreXmlNamespaceScope)(int)scope)).ShouldBe(original);
            reader.Read().ShouldBeTrue(); resolver.LookupNamespace("p").ShouldBe("urn:child");
            Sorted(retained).ShouldBe(original);
            reader.Close(); Sorted(retained).ShouldBe(original);
        }
        void CheckNative(XmlReader reader)
        {
            reader.Read().ShouldBeTrue(); var resolver = Resolver(reader);
            var snapshot = resolver.GetNamespacesInScope(scope);
            var retained = resolver.GetNamespacesInScope(scope);
            retained.ShouldNotBeSameAs(snapshot); snapshot.IsReadOnly.ShouldBeFalse();
            string[] original = Sorted(retained);
            snapshot["p"] = "https://never-resolve.invalid/"; snapshot["fake"] = "file:///never-read"; snapshot.Clear();
            resolver.LookupNamespace("p").ShouldBe("urn:p");
            Sorted(resolver.GetNamespacesInScope(scope)).ShouldBe(original);
            reader.Read().ShouldBeTrue(); resolver.LookupNamespace("p").ShouldBe("urn:child");
            Sorted(retained).ShouldBe(original);
            reader.Close(); Sorted(retained).ShouldBe(original);
        }
    }
    [TestCase(-1)] [TestCase(3)] [TestCase(int.MinValue)] [TestCase(int.MaxValue)]
    public void Scope_enum_edges_delegate_to_the_same_native_manager_contract(int scope)
    {
        const string xml = "<r xmlns:p='urn:p'/>";
        using var candidate = Candidate(xml); using var native = Native(xml);
        candidate.Read(); native.Read();
        IDictionary<string, string>? actual = null, expected = null;
        var actualError = TestRecord.Exception(() => actual = Resolver(candidate).GetNamespacesInScope((CoreXmlNamespaceScope)scope));
        var expectedError = TestRecord.Exception(() => expected = Resolver(native).GetNamespacesInScope((XmlNamespaceScope)scope));
        (actualError?.GetType()).ShouldBe(expectedError?.GetType());
        if (expectedError is null) Sorted(actual!).ShouldBe(Sorted(expected!));
        candidate.ReadState.ShouldBe(CoreXmlReadState.Interactive);
        candidate.LookupNamespace("p").ShouldBe("urn:p");
    }
    [TestCase("")] [TestCase("urn:p")] [TestCase("urn:missing")]
    [TestCase(XmlUri)] [TestCase(XmlnsUri)] [TestCase(null)]
    public void Reverse_lookup_including_null_matches_native(string? uri)
    {
        const string xml = "<r xmlns='urn:default' xmlns:p='urn:p' xmlns:q='urn:p'><child xmlns:p='urn:other'/></r>";
        using var candidate = Candidate(xml); using var native = Native(xml);
        while (candidate.Read())
        {
            native.Read().ShouldBeTrue();
            Resolver(candidate).LookupPrefix(uri!).ShouldBe(Resolver(native).LookupPrefix(uri!));
        }
    }

    [Test]
    public void Existing_forward_lookup_null_validation_is_preserved()
    {
        using var reader = Candidate("<r/>");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => reader.LookupNamespace(null!));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => Resolver(reader).LookupNamespace(null!));
        reader.ReadState.ShouldBe(CoreXmlReadState.Initial);
    }
    [TestCase(false)] [TestCase(true)]
    public void DTD_defaulted_namespace_attributes_bind_before_resolver_publication(bool bytes)
    {
        const string xml = "<!DOCTYPE p:r [<!ENTITY uri 'urn:default'><!ATTLIST p:r xmlns:p NMTOKENS '  &uri;  '>]><p:r/>";
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        using var candidate = bytes ? new Utf16ConformanceXmlReader(stream, true, bufferSize: 1, historicalExperimentalSemantics: true) : Candidate(xml, 1, true);
        using var native = Native(xml);
        candidate.Read().ShouldBeTrue(); native.Read().ShouldBeTrue(); AssertEquivalent(candidate, native);
        candidate.Read().ShouldBeTrue(); native.Read().ShouldBeTrue(); AssertEquivalent(candidate, native);
        candidate.NamespaceURI.ShouldBe("urn:default");
        Resolver(candidate).LookupPrefix("urn:default").ShouldBe("p");
        candidate.MoveToAttribute("xmlns:p").ShouldBeTrue(); candidate.IsDefault.ShouldBeTrue();
        native.MoveToAttribute("xmlns:p").ShouldBeTrue(); AssertEquivalent(candidate, native);
    }

    [Test]
    public void Queries_do_not_consume_chunk_offsets_or_rebind_trimmed_namespace_attributes()
    {
        const string xml = "<r xmlns:p='urn:p'><p:c/></r>";
        using var candidate = Candidate(xml); using var native = Native(xml);
        CheckActual(candidate); CheckNative(native);

        void CheckActual(CoreXmlReader reader)
        {
            reader.Read(); reader.MoveToAttribute("xmlns:p");
            var chunk = new char[2]; reader.ReadValueChunk(chunk, 0, 2).ShouldBe(2); new string(chunk).ShouldBe("ur");
            var resolver = Resolver(reader);
            foreach (var scope in Enum.GetValues<CoreXmlNamespaceScope>()) resolver.GetNamespacesInScope(scope);
            resolver.LookupPrefix("urn:p").ShouldBe("p"); resolver.LookupNamespace("p").ShouldBe("urn:p");
            reader.ReadValueChunk(chunk, 0, 2).ShouldBe(2); new string(chunk).ShouldBe("n:");
            // #419 keeps _node.Attributes immutable so GetAttribute returns "urn:p" (CheckNative retains System.Xml's destructive trim quirk).
            reader.Value.ShouldBe("p"); reader.GetAttribute("xmlns:p").ShouldBe("urn:p");
            resolver.LookupNamespace("p").ShouldBe("urn:p"); resolver.LookupPrefix("urn:p").ShouldBe("p");
            reader.Read(); reader.NamespaceURI.ShouldBe("urn:p");
        }
        void CheckNative(XmlReader reader)
        {
            reader.Read(); reader.MoveToAttribute("xmlns:p");
            var chunk = new char[2]; reader.ReadValueChunk(chunk, 0, 2).ShouldBe(2); new string(chunk).ShouldBe("ur");
            var resolver = Resolver(reader);
            foreach (var scope in Enum.GetValues<XmlNamespaceScope>()) resolver.GetNamespacesInScope(scope);
            resolver.LookupPrefix("urn:p").ShouldBe("p"); resolver.LookupNamespace("p").ShouldBe("urn:p");
            reader.ReadValueChunk(chunk, 0, 2).ShouldBe(2); new string(chunk).ShouldBe("n:");
            reader.Value.ShouldBe("p"); reader.GetAttribute("xmlns:p").ShouldBe("p");
            resolver.LookupNamespace("p").ShouldBe("urn:p"); resolver.LookupPrefix("urn:p").ShouldBe("p");
            reader.Read(); reader.NamespaceURI.ShouldBe("urn:p");
        }
    }
    [TestCase("p:name","name","urn:inner")]
    [TestCase("plain","plain","urn:default")]
    public void Inherited_QName_conversion_uses_the_new_resolver_before_leaving_element_scope(string text, string local, string uri)
    {
        string xml = "<r xmlns:p='urn:outer'><v xmlns='urn:default' xmlns:p='urn:inner'>" + text + "</v><e/></r>";
        using var candidate = Candidate(xml); using var native = Native(xml);
        CheckActual(candidate); CheckNative(native);

        void CheckActual(CoreXmlReader reader)
        {
            reader.Read(); reader.Read();
            var value = reader.ReadElementContentAs(typeof(XmlExpandedName), Resolver(reader)).ShouldBeOfType<XmlExpandedName>();
            value.ShouldBe(new XmlExpandedName(local, uri));
            reader.Name.ShouldBe("e"); Resolver(reader).LookupNamespace("p").ShouldBe("urn:outer");
        }
        void CheckNative(XmlReader reader)
        {
            reader.Read(); reader.Read();
            var value = reader.ReadElementContentAs(typeof(XmlQualifiedName), Resolver(reader)).ShouldBeOfType<XmlQualifiedName>();
            value.ShouldBe(new XmlQualifiedName(local, uri));
            reader.Name.ShouldBe("e"); resolverPrefix(reader).ShouldBe("urn:outer");
        }
        static string? resolverPrefix(XmlReader reader) => Resolver(reader).LookupNamespace("p");
    }
    [TestCase(false)] [TestCase(true)]
    public void Framework_subtree_reconstructs_namespace_scope_like_native_and_restores_parent(bool earlyClose)
    {
        const string xml = "<r xmlns:p='urn:outer'><sub xmlns:q='urn:inner'><p:c/></sub><e/></r>";
        using var candidate = Candidate(xml); using var native = Native(xml);
        // Capture BOTH complete traces before asserting: the old assertion stopped before native ran.
        var expected = TraceNative(native); var actual = TraceActual(candidate);
        global::NUnit.Framework.TestContext.Out.WriteLine("Native parent type: " + native.GetType().FullName);
        global::NUnit.Framework.TestContext.Out.WriteLine("Candidate parent type: " + candidate.GetType().FullName);
        global::NUnit.Framework.TestContext.Out.WriteLine("Native trace:\n" + string.Join('\n', expected));
        global::NUnit.Framework.TestContext.Out.WriteLine("Candidate trace:\n" + string.Join('\n', actual));
        actual.ShouldBe(expected);
        actual.Any(x => x.StartsWith("root|", StringComparison.Ordinal) && x.Contains("|p=<null>|q=urn:inner|", StringComparison.Ordinal)).ShouldBeTrue();
        actual.Any(x => x.StartsWith("child|", StringComparison.Ordinal) && x.Contains("|p=urn:outer|q=urn:inner|", StringComparison.Ordinal)).ShouldBeTrue();
        actual.Any(x => x.StartsWith("after-close|Interactive|EndElement|sub|p=urn:outer|q=urn:inner|", StringComparison.Ordinal)).ShouldBeTrue();
        actual.Any(x => x.StartsWith("next|Interactive|Element|e|p=urn:outer|q=<null>|", StringComparison.Ordinal)).ShouldBeTrue();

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
    [TestCase(0x037F)] [TestCase(0x200C)] [TestCase(0x10000)] [TestCase(0xEFFFF)]
    public void Fifth_edition_prefixes_use_existing_candidate_bindings_without_native_name_checks(int scalar)
    {
        string prefix = char.ConvertFromUtf32(scalar);
        using var reader = Candidate("<" + prefix + ":r xmlns:" + prefix + "='urn:unicode'/>", 1);
        reader.Read().ShouldBeTrue(); var resolver = Resolver(reader);
        resolver.LookupNamespace(prefix).ShouldBe("urn:unicode"); resolver.LookupPrefix("urn:unicode").ShouldBe(prefix);
        resolver.GetNamespacesInScope(CoreXmlNamespaceScope.Local)[prefix].ShouldBe("urn:unicode");
    }
    [TestCase(false)] [TestCase(true)]
    public void Readonly_resolution_has_no_input_budget_cursor_or_entity_frame_effects(bool bytes)
    {
        const string xml = "<!DOCTYPE r [<!ENTITY e 'text<p:c/>'>]><r xmlns:p='https://never-request.invalid/'>&e;</r>";
        foreach (int buffer in new[] { 1, 7, 64 })
        {
            using var text = new RecordingReader(xml, 1); using var stream = new TrackingStream(Encoding.UTF8.GetBytes(xml));
            using var reader = bytes ? new Utf16ConformanceXmlReader(stream, true, bufferSize: buffer, historicalExperimentalSemantics: true) : new Utf16ConformanceXmlReader(text, true, bufferSize: buffer, historicalExperimentalSemantics: true);
            reader.Read(); reader.Read(); reader.Read();
            reader.NodeType.ShouldBe(CoreXmlNodeType.Text); reader.Input.EntityDepth.ShouldBe(1);
            var location = reader.Input.Location;
            long document = reader.Input.Budget.DocumentCharacters, entity = reader.Input.Budget.EntityCharacters;
            int calls = bytes ? stream.Calls : text.Requests.Count;
            var resolver = Resolver(reader);
            for (int i = 0; i < 10; i++)
            {
                foreach (var scope in Enum.GetValues<CoreXmlNamespaceScope>()) resolver.GetNamespacesInScope(scope).Clear();
                resolver.LookupPrefix("https://never-request.invalid/").ShouldBe("p");
                resolver.LookupNamespace("p").ShouldBe("https://never-request.invalid/");
            }
            reader.Input.Location.ShouldBe(location); reader.Input.EntityDepth.ShouldBe(1);
            reader.Input.Budget.DocumentCharacters.ShouldBe(document); reader.Input.Budget.EntityCharacters.ShouldBe(entity);
            (bytes ? stream.Calls : text.Requests.Count).ShouldBe(calls); reader.Value.ShouldBe("text");
            reader.Read().ShouldBeTrue(); reader.Name.ShouldBe("p:c");
            reader.Close(); reader.Close(); text.IsDisposed.ShouldBeFalse(); stream.IsDisposed.ShouldBeFalse();
        }
    }
    [TestCase(false)] [TestCase(true)]
    public void Candidate_terminal_cleanup_clears_live_context_but_keeps_detached_snapshots(bool fault)
    {
        using var source = new RecordingReader("<r xmlns:p='urn:p'><p:c></r>", 1);
        using var reader = new Utf16ConformanceXmlReader(source, bufferSize: 1, historicalExperimentalSemantics: true);
        reader.Read(); var resolver = Resolver(reader);
        var snapshot = resolver.GetNamespacesInScope(CoreXmlNamespaceScope.All);
        if (fault)
        {
            reader.Read(); ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => reader.Read()); reader.ReadState.ShouldBe(CoreXmlReadState.Error);
        }
        else { reader.Close(); reader.ReadState.ShouldBe(CoreXmlReadState.Closed); }
        var empty = new XmlNamespaceManager(new NameTable());
        foreach (var scope in Enum.GetValues<CoreXmlNamespaceScope>())
            Sorted(resolver.GetNamespacesInScope(scope)).ShouldBe(Sorted(empty.GetNamespacesInScope((XmlNamespaceScope)(int)scope)));
        resolver.LookupPrefix("urn:p").ShouldBe(empty.LookupPrefix("urn:p")); resolver.LookupNamespace("p").ShouldBeNull();
        snapshot["p"].ShouldBe("urn:p");
        int calls = source.Requests.Count;
        reader.Read().ShouldBeFalse(); reader.Close(); reader.Close();
        source.Requests.Count.ShouldBe(calls); source.IsDisposed.ShouldBeFalse();
    }

    private static void AssertEquivalent(CoreXmlReader actual, XmlReader expected)
    {
        var a = Resolver(actual); var e = Resolver(expected);
        foreach (var scope in Enum.GetValues<XmlNamespaceScope>())
            Sorted(a.GetNamespacesInScope((CoreXmlNamespaceScope)(int)scope)).ShouldBe(Sorted(e.GetNamespacesInScope(scope)));
        foreach (string prefix in new[] { "", "xml", "xmlns", "p", "q", "missing" })
            a.LookupNamespace(prefix).ShouldBe(e.LookupNamespace(prefix));
        foreach (string uri in new[] { "", XmlUri, XmlnsUri, "urn:root", "urn:p", "urn:q", "urn:shadow", "urn:default", "urn:missing" })
            a.LookupPrefix(uri).ShouldBe(e.LookupPrefix(uri));
    }
    private static string[] Sorted(IDictionary<string, string> namespaces) => namespaces.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => x.Key + "=" + x.Value).ToArray();
    private static ICoreXmlNamespaceResolver Resolver(CoreXmlReader reader) => reader.ShouldBeAssignableTo<ICoreXmlNamespaceResolver>();
    private static IXmlNamespaceResolver Resolver(XmlReader reader) => reader.ShouldBeAssignableTo<IXmlNamespaceResolver>();
    private static Utf16ConformanceXmlReader Candidate(string xml, int buffer = 4096, bool allowDtd = false) => new(new StringReader(xml), allowDtd, bufferSize: buffer, historicalExperimentalSemantics: true);
    private static XmlReader Native(string xml) => XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Parse, XmlResolver = null });
    private sealed class TrackingStream(byte[] bytes) : MemoryStream(bytes)
    {
        internal int Calls { get; private set; }
        internal bool IsDisposed { get; private set; }
        public override int Read(byte[] buffer, int offset, int count) { Calls++; return base.Read(buffer, offset, Math.Min(1, count)); }
        protected override void Dispose(bool disposing) { IsDisposed = true; base.Dispose(disposing); }
    }
}
