using System.Text;
using System.Text.Xml;
using System.Text.Xml.Experimental.Reader;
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

    private static string Copy(string value) => new(value.ToCharArray());

    private static CoreXmlReader Open(string xml, Xml10Edition edition, bool bytes, bool raw)
    {
        // Keep the route explicit: the ordinary public candidate factory, never UseNativeReader.
        var options = new XmlSerializerOptions { XmlEdition = edition };
        if (raw)
            return bytes
                ? new CandidateXmlReader(new MemoryStream(Encoding.UTF8.GetBytes(xml)),
                    fourthEdition: edition == Xml10Edition.Fourth)
                : new CandidateXmlReader(new StringReader(xml), fourthEdition: edition == Xml10Edition.Fourth);
        return bytes ? options.CreateReader(new MemoryStream(Encoding.UTF8.GetBytes(xml)))
            : options.CreateReader(new StringReader(xml));
    }
}
