using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using System.Xml;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class OwnedReaderSupportTests
{
    private const string XmlUri = "http://www.w3.org/XML/1998/namespace";
    private const string XmlnsUri = "http://www.w3.org/2000/xmlns/";

    public static IEnumerable<object[]> Routes()
    {
        foreach (Xml10Edition edition in new[] { Xml10Edition.Fourth, Xml10Edition.Fifth })
        foreach (bool bytes in new[] { false, true })
        foreach (bool raw in new[] { false, true })
            yield return new object[] { edition, bytes, raw };
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public void Caller_atoms_are_used_by_nodes_and_outlive_scope_and_context_reset(
        Xml10Edition edition, bool bytes, bool raw)
    {
        const string xml = "<outer><support:entry xmlns:support='urn:owned-support'>" +
            "<support:entry/></support:entry><tail/></outer>";
        using var first = Open(xml, edition, bytes, raw);
        using var second = Open(xml, edition, bytes, raw);
        Assert.Equal(CoreXmlReadState.Initial, first.ReadState);
        Assert.Equal(CoreXmlReadState.Initial, second.ReadState);
        Assert.NotSame(first.NameTable, second.NameTable);
        var firstAtoms = Seed(first.NameTable);
        var secondAtoms = Seed(second.NameTable);
        for (int i = 0; i < firstAtoms.Length; i++) Assert.NotSame(firstAtoms[i], secondAtoms[i]);

        Check(first, firstAtoms);
        Check(second, secondAtoms);

        static string[] Seed(CoreXmlNameTable table)
        {
            string[] atoms = { Copy("support:entry"), Copy("support"), Copy("entry"), Copy("urn:owned-support") };
            foreach (string atom in atoms)
            {
                Assert.NotSame(string.IsInterned(atom), atom);
                Assert.Null(table.Get(atom));
                Assert.Null(table.Get(atom.ToCharArray(), 0, atom.Length));
                Assert.Same(atom, table.Add(atom));
                Assert.Same(atom, table.Add(Copy(atom)));
                Assert.Same(atom, table.Get(Copy(atom)));
                char[] range = ("_" + atom + "_").ToCharArray();
                Assert.Same(atom, table.Add(range, 1, atom.Length));
                Assert.Same(atom, table.Get(range, 1, atom.Length));
            }
            // Get must not silently create an atom before the caller supplies it.
            string unknown = Copy("notYetAnAtom");
            Assert.Null(table.Get(unknown));
            Assert.Null(table.Get(unknown.ToCharArray(), 0, unknown.Length));
            Assert.Same(unknown, table.Add(unknown));
            char[] fresh = "_rangeFirst_".ToCharArray();
            string fromRange = table.Add(fresh, 1, 10);
            Assert.Equal("rangeFirst", fromRange);
            Assert.Same(fromRange, table.Add(fresh, 1, 10));
            Assert.Same(fromRange, table.Add(Copy("rangeFirst")));
            Assert.Same(fromRange, table.Get(fresh, 1, 10));
            Assert.Same(fromRange, table.Get("rangeFirst"));
            return atoms;
        }

        static void Check(CoreXmlReader reader, string[] atoms)
        {
            CoreXmlNameTable table = reader.NameTable;
            Assert.True(reader.Read()); Assert.Equal("outer", reader.Name);
            for (int i = 0; i < 3; i++)
            {
                Assert.True(reader.Read());
                Assert.Same(atoms[0], reader.Name);
                Assert.Same(atoms[1], reader.Prefix);
                Assert.Same(atoms[2], reader.LocalName);
                Assert.Same(atoms[3], reader.NamespaceURI);
            }
            Assert.Equal(CoreXmlNodeType.EndElement, reader.NodeType);
            Assert.True(reader.Read()); Assert.Equal("tail", reader.Name);
            Assert.Null(reader.LookupNamespace("support"));
            foreach (string atom in atoms) Assert.Same(atom, table.Get(atom));
            while (reader.Read()) { }
            Assert.Equal(string.Empty, reader.Name); // Normal node reset at EOF.
            foreach (string atom in atoms) Assert.Same(atom, table.Get(atom));
            reader.Close(); // Clears live namespace context, not the reader's atoms.
            Assert.Same(table, reader.NameTable);
            Assert.Null(reader.LookupNamespace("support"));
            foreach (string atom in atoms) Assert.Same(atom, reader.NameTable.Get(atom));
        }
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public void Name_table_ordinary_argument_precedence_matches_independent_native_tables(
        Xml10Edition edition, bool bytes, bool raw)
    {
        using var reader = Open("<r/>", edition, bytes, raw);
        CoreXmlNameTable actual = reader.NameTable;
        var native = new NameTable(); // Independent storage, receiving the same operation sequence.
        Compare(t => t.Add((string)null!), t => t.Add((string)null!));
        Compare(t => t.Get((string)null!), t => t.Get((string)null!));
        Compare(t => t.Add(string.Empty), t => t.Add(string.Empty));
        Compare(t => t.Get(string.Empty), t => t.Get(string.Empty));
        char[] data = "ordinary".ToCharArray();
        foreach (var (chars, start, length) in new (char[]?, int, int)[]
        {
            (null, 0, 0), (null, -1, 0), (null, 0, 1), (null, -1, -1),
            (data, -1, 0), (data, 9, 0), (data, 0, 1), (data, 2, 3),
            (data, 1, -1), (data, -1, -1), (data, 8, -1),
            (data, -1, 1), (data, 8, 1), (data, 7, 2)
        })
        {
            Compare(t => t.Add(chars!, start, length), t => t.Add(chars!, start, length));
            Compare(t => t.Get(chars!, start, length), t => t.Get(chars!, start, length));
        }
        Assert.Equal(CoreXmlReadState.Initial, reader.ReadState);
        Assert.True(reader.Read()); Assert.Equal("r", reader.Name);

        void Compare(Func<CoreXmlNameTable, string?> ownedOperation, Func<XmlNameTable, string?> nativeOperation)
        {
            string? expected = null, result = null;
            Exception? expectedError = Xunit.Record.Exception(() => { expected = nativeOperation(native); });
            Exception? actualError = Xunit.Record.Exception(() => { result = ownedOperation(actual); });
            Assert.Equal(expectedError?.GetType(), actualError?.GetType());
            Assert.Equal((expectedError as ArgumentException)?.ParamName,
                (actualError as ArgumentException)?.ParamName);
            Assert.Equal(expected, result);
        }
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public void Wide_legal_scopes_restore_newest_active_bindings_and_detached_ordered_snapshots(
        Xml10Edition edition, bool bytes, bool raw)
    {
        string declarations = string.Concat(Enumerable.Range(0, 18).Select(i =>
            $" xmlns:p{i}='{(i is 0 or 17 ? "urn:tie" : "urn:n" + i)}'"));
        string xml = "<root xmlns='urn:root'" + declarations + " xmlns:xml='" + XmlUri + "'>" +
            "<child xmlns='' xmlns:p17='urn:inner' xmlns:p0='urn:inner'>" +
            "<leaf xmlns:p0='urn:leaf'/></child><sibling/></root>";
        using var reader = Open(xml, edition, bytes, raw);
        using var native = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { XmlResolver = null });
        var resolver = Assert.IsAssignableFrom<ICoreXmlNamespaceResolver>(reader);
        var nativeResolver = Assert.IsAssignableFrom<IXmlNamespaceResolver>(native);
        var manager = new XmlNamespaceManager(new NameTable()); // Independent declaration witness.
        manager.PushScope();
        manager.AddNamespace("", "urn:root");
        for (int i = 0; i < 18; i++)
            manager.AddNamespace("p" + i, i is 0 or 17 ? "urn:tie" : "urn:n" + i);
        manager.AddNamespace("xml", XmlUri);
        Assert.True(reader.Read()); Assert.True(native.Read()); Compare();
        var root = resolver.GetNamespacesInScope(CoreXmlNamespaceScope.Local);
        string[] rootOrder = new[] { "" }.Concat(Enumerable.Range(0, 18).Select(i => "p" + i))
            .Append("xml").ToArray();
        Assert.Equal(rootOrder, root.Keys.ToArray());
        Assert.Equal("p17", resolver.LookupPrefix("urn:tie"));
        Assert.Equal(XmlUri, resolver.GetNamespacesInScope(CoreXmlNamespaceScope.ExcludeXml)["xml"]);
        Assert.Equal(XmlnsUri, resolver.GetNamespacesInScope((CoreXmlNamespaceScope)3)["xmlns"]);

        manager.PushScope();
        manager.AddNamespace("", "");
        manager.AddNamespace("p17", "urn:inner");
        manager.AddNamespace("p0", "urn:inner");
        Assert.True(reader.Read()); Assert.True(native.Read()); Compare();
        var child = resolver.GetNamespacesInScope(CoreXmlNamespaceScope.Local);
        Assert.Equal(new[] { "", "p17", "p0" }, child.Keys.ToArray());
        Assert.Equal(string.Empty, child[""]);
        Assert.Equal(string.Empty, reader.NamespaceURI);
        Assert.False(resolver.GetNamespacesInScope(CoreXmlNamespaceScope.All).ContainsKey(""));
        Assert.Equal("p0", resolver.LookupPrefix("urn:inner"));
        Assert.Null(resolver.LookupPrefix("urn:tie"));
        Assert.Equal("urn:inner", resolver.LookupNamespace("p17"));

        manager.PushScope();
        manager.AddNamespace("p0", "urn:leaf");
        Assert.True(reader.Read()); Assert.True(native.Read()); Compare();
        Assert.Equal("p17", resolver.LookupPrefix("urn:inner"));
        Assert.Equal("p0", resolver.LookupPrefix("urn:leaf"));
        var detached = resolver.GetNamespacesInScope(CoreXmlNamespaceScope.All);
        var retained = resolver.GetNamespacesInScope(CoreXmlNamespaceScope.All);
        Assert.NotSame(detached, retained);
        var retainedOrder = retained.ToArray();
        detached.Clear(); detached["p0"] = "urn:caller";
        Assert.Equal("urn:leaf", resolver.LookupNamespace("p0"));

        Assert.True(manager.PopScope());
        Assert.True(reader.Read()); Assert.True(native.Read()); Compare(); // child end: leaf popped
        Assert.Equal("p0", resolver.LookupPrefix("urn:inner"));
        Assert.True(manager.PopScope());
        manager.PushScope(); // The empty sibling has its own local scope.
        Assert.True(reader.Read()); Assert.True(native.Read()); Compare(); // sibling: child popped
        Assert.Equal("urn:root", reader.NamespaceURI);
        Assert.Equal("p17", resolver.LookupPrefix("urn:tie"));
        Assert.Null(resolver.LookupPrefix("urn:inner"));
        Assert.Empty(resolver.GetNamespacesInScope(CoreXmlNamespaceScope.Local));
        Assert.Equal(rootOrder, root.Keys.ToArray());
        Assert.Equal("urn:tie", root["p0"]);
        Assert.Equal("urn:inner", child["p0"]);
        while (reader.Read())
        {
            Assert.True(native.Read());
            Assert.True(manager.PopScope()); // root end: sibling popped
            Compare();
        }
        Assert.True(manager.PopScope());
        Assert.False(native.Read()); Compare(compareManager: false);
        reader.Close();
        Assert.Null(resolver.LookupNamespace("p0"));
        Assert.Equal(retainedOrder, retained.ToArray());
        Assert.Equal("urn:leaf", retained["p0"]);
        Assert.Equal("urn:caller", detached["p0"]);
        Assert.Equal(rootOrder, root.Keys.ToArray());

        void Compare(bool compareManager = true)
        {
            Assert.Equal((CoreXmlNodeType)native.NodeType, reader.NodeType);
            Assert.Equal(native.Name, reader.Name);
            foreach (XmlNamespaceScope scope in new[] { XmlNamespaceScope.All,
                XmlNamespaceScope.Local, XmlNamespaceScope.ExcludeXml, (XmlNamespaceScope)(-1), (XmlNamespaceScope)3 })
            {
                Assert.Equal(nativeResolver.GetNamespacesInScope(scope).ToArray(),
                    resolver.GetNamespacesInScope((CoreXmlNamespaceScope)scope).ToArray());
                // Invalid scopes remain native-reader controls, not manager contract cases.
                if (compareManager && scope is XmlNamespaceScope.All or
                    XmlNamespaceScope.Local or XmlNamespaceScope.ExcludeXml)
                    Assert.Equal(manager.GetNamespacesInScope(scope).ToArray(),
                        resolver.GetNamespacesInScope((CoreXmlNamespaceScope)scope).ToArray());
            }
            foreach (string prefix in new[] { "", "xml", "xmlns", "p0", "p1", "p17", "missing" })
            {
                Assert.Equal(nativeResolver.LookupNamespace(prefix), resolver.LookupNamespace(prefix));
                if (compareManager)
                    Assert.Equal(manager.LookupNamespace(prefix), resolver.LookupNamespace(prefix));
            }
            foreach (string uri in new[] { "", XmlUri, XmlnsUri, "urn:root", "urn:tie", "urn:inner", "urn:leaf" })
            {
                Assert.Equal(nativeResolver.LookupPrefix(uri), resolver.LookupPrefix(uri));
                if (compareManager)
                    Assert.Equal(manager.LookupPrefix(uri), resolver.LookupPrefix(uri));
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Public_subtree_has_relative_depth_synthetic_namespace_and_detached_scope(bool bytes)
    {
        const string xml = "<doc xmlns:p=\"urn:p\"><p:sub p:a=\"v\"><leaf/></p:sub><after/></doc>";
        using var parent = Open(xml, Xml10Edition.Fifth, bytes, raw: false);
        using var nativeParent = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { XmlResolver = null });
        Assert.True(parent.Read()); Assert.True(nativeParent.Read());
        Assert.True(parent.Read()); Assert.True(nativeParent.Read());
        using var actual = parent.ReadSubtree();
        using var native = nativeParent.ReadSubtree();
        Assert.Equal(CoreXmlReadState.Initial, actual.ReadState);
        Check(CoreXmlNodeType.None, "", "", 0);
        Assert.Same(parent.NameTable, actual.NameTable);
        Assert.Same(parent.Settings, actual.Settings);
        Assert.True(actual.Read()); Assert.True(native.Read());
        Check(CoreXmlNodeType.Element, "p:sub", "", 0);
        Assert.Same(actual.NameTable.Get("p:sub"), actual.Name);
        Assert.Equal("urn:p", actual.NamespaceURI);
        Assert.Equal(2, actual.AttributeCount); Assert.Equal(native.AttributeCount, actual.AttributeCount);
        Assert.Equal("v", actual.GetAttribute("p:a"));
        Assert.Equal("v", actual.GetAttribute("a", "urn:p"));
        Assert.Equal("v", actual.GetAttribute(0));
        Assert.Equal("urn:p", actual.GetAttribute("xmlns:p"));
        Assert.Equal("urn:p", actual.GetAttribute("p", XmlnsUri));
        Assert.Equal("urn:p", actual.GetAttribute(1));
        for (int i = 0; i < 2; i++)
        {
            actual.MoveToAttribute(i); native.MoveToAttribute(i);
            Check(CoreXmlNodeType.Attribute, i == 0 ? "p:a" : "xmlns:p", i == 0 ? "v" : "urn:p", 1);
            Assert.Equal(i == 0 ? "urn:p" : XmlnsUri, actual.NamespaceURI);
            Assert.True(actual.ReadAttributeValue()); Assert.True(native.ReadAttributeValue());
            Check(CoreXmlNodeType.Text, "", i == 0 ? "v" : "urn:p", 2);
            Assert.False(actual.ReadAttributeValue()); Assert.False(native.ReadAttributeValue());
            Assert.True(actual.MoveToElement()); Assert.True(native.MoveToElement());
            Check(CoreXmlNodeType.Element, "p:sub", "", 0);
        }
        var resolver = Assert.IsAssignableFrom<ICoreXmlNamespaceResolver>(actual);
        var nativeResolver = Assert.IsAssignableFrom<IXmlNamespaceResolver>(native);
        foreach (var scope in new[] { CoreXmlNamespaceScope.All, CoreXmlNamespaceScope.Local, CoreXmlNamespaceScope.ExcludeXml })
            Assert.Equal(nativeResolver.GetNamespacesInScope((XmlNamespaceScope)scope).OrderBy(p => p.Key, StringComparer.Ordinal).ToArray(),
                resolver.GetNamespacesInScope(scope).OrderBy(p => p.Key, StringComparer.Ordinal).ToArray());
        Assert.Equal("urn:p", resolver.LookupNamespace("p"));
        Assert.Equal("p", resolver.LookupPrefix("urn:p"));
        Assert.Equal(nativeResolver.LookupNamespace("p"), resolver.LookupNamespace("p"));
        Assert.Equal(nativeResolver.LookupPrefix("urn:p"), resolver.LookupPrefix("urn:p"));
        var retained = resolver.GetNamespacesInScope(CoreXmlNamespaceScope.Local);
        var detached = resolver.GetNamespacesInScope(CoreXmlNamespaceScope.Local);
        Assert.NotSame(retained, detached);
        Assert.Equal("urn:p", Assert.Single(retained).Value);
        detached.Clear(); detached["p"] = "urn:caller";
        Assert.Equal("urn:p", resolver.LookupNamespace("p"));
        Check(CoreXmlNodeType.Element, "p:sub", "", 0); // Resolver observations did not advance.
        Assert.True(actual.Read()); Assert.True(native.Read());
        Check(CoreXmlNodeType.Element, "leaf", "", 1);
        Assert.True(actual.Read()); Assert.True(native.Read());
        Check(CoreXmlNodeType.EndElement, "p:sub", "", 0);
        Assert.False(actual.Read()); Assert.False(native.Read());
        Assert.True(actual.EOF); Assert.True(native.EOF);
        Assert.Equal(CoreXmlReadState.EndOfFile, actual.ReadState);
        Assert.Equal(CoreXmlNodeType.None, actual.NodeType);
        Assert.Equal("urn:p", retained["p"]); Assert.Equal("urn:caller", detached["p"]);
        Assert.Equal((CoreXmlNodeType.EndElement, "p:sub", 1), (parent.NodeType, parent.Name, parent.Depth));
        Assert.Equal((XmlNodeType.EndElement, "p:sub", 1), (nativeParent.NodeType, nativeParent.Name, nativeParent.Depth));
        actual.Close(); native.Close();
        Assert.True(parent.Read()); Assert.True(nativeParent.Read());
        Assert.Equal((CoreXmlNodeType.Element, "after", 1), (parent.NodeType, parent.Name, parent.Depth));
        Assert.Equal((XmlNodeType.Element, "after", 1), (nativeParent.NodeType, nativeParent.Name, nativeParent.Depth));

        void Check(CoreXmlNodeType kind, string name, string value, int depth)
        {
            Assert.Equal((kind, name, value, depth), (actual.NodeType, actual.Name, actual.Value, actual.Depth));
            Assert.Equal(((CoreXmlNodeType)native.NodeType, native.Name, native.Value, native.Depth),
                (actual.NodeType, actual.Name, actual.Value, actual.Depth));
            Assert.Equal((CoreXmlReadState)native.ReadState, actual.ReadState);
            Assert.Equal(native.NamespaceURI, actual.NamespaceURI);
        }
    }

    private static string Copy(string value) => new(value.ToCharArray());

    private static CoreXmlReader Open(string xml, Xml10Edition edition, bool bytes, bool raw)
    {
        var options = new XmlSerializerOptions { XmlEdition = edition };
        if (raw)
            return bytes
                ? new CandidateXmlReader(new MemoryStream(Encoding.UTF8.GetBytes(xml)),
                    fourthEdition: edition == Xml10Edition.Fourth, historicalExperimentalSemantics: true)
                : new CandidateXmlReader(new StringReader(xml), fourthEdition: edition == Xml10Edition.Fourth, historicalExperimentalSemantics: true);
        return bytes ? options.CreateReader(new MemoryStream(Encoding.UTF8.GetBytes(xml)))
            : options.CreateReader(new StringReader(xml));
    }
}
