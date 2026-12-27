using System.Text;
using CoreXml.Internal.Reader;
using System.Xml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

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
    [TestCaseSource(nameof(Routes))]
    public void Caller_atoms_are_used_by_nodes_and_outlive_scope_and_context_reset(
        Xml10Edition edition, bool bytes, bool raw)
    {
        const string xml = "<outer><support:entry xmlns:support='urn:owned-support'>" +
            "<support:entry/></support:entry><tail/></outer>";
        using var first = Open(xml, edition, bytes, raw);
        using var second = Open(xml, edition, bytes, raw);
        first.ReadState.ShouldBe(CoreXmlReadState.Initial);
        second.ReadState.ShouldBe(CoreXmlReadState.Initial);
        second.NameTable.ShouldNotBeSameAs(first.NameTable);
        var firstAtoms = Seed(first.NameTable);
        var secondAtoms = Seed(second.NameTable);
        for (int i = 0; i < firstAtoms.Length; i++) secondAtoms[i].ShouldNotBeSameAs(firstAtoms[i]);

        Check(first, firstAtoms);
        Check(second, secondAtoms);

        static string[] Seed(CoreXmlNameTable table)
        {
            string[] atoms = { Copy("support:entry"), Copy("support"), Copy("entry"), Copy("urn:owned-support") };
            foreach (string atom in atoms)
            {
                atom.ShouldNotBeSameAs(string.IsInterned(atom));
                table.Get(atom).ShouldBeNull();
                table.Get(atom.ToCharArray(), 0, atom.Length).ShouldBeNull();
                table.Add(atom).ShouldBeSameAs(atom);
                table.Add(Copy(atom)).ShouldBeSameAs(atom);
                table.Get(Copy(atom)).ShouldBeSameAs(atom);
                char[] range = ("_" + atom + "_").ToCharArray();
                table.Add(range, 1, atom.Length).ShouldBeSameAs(atom);
                table.Get(range, 1, atom.Length).ShouldBeSameAs(atom);
            }
            // Get must not silently create an atom before the caller supplies it.
            string unknown = Copy("notYetAnAtom");
            table.Get(unknown).ShouldBeNull();
            table.Get(unknown.ToCharArray(), 0, unknown.Length).ShouldBeNull();
            table.Add(unknown).ShouldBeSameAs(unknown);
            char[] fresh = "_rangeFirst_".ToCharArray();
            string fromRange = table.Add(fresh, 1, 10);
            fromRange.ShouldBe("rangeFirst");
            table.Add(fresh, 1, 10).ShouldBeSameAs(fromRange);
            table.Add(Copy("rangeFirst")).ShouldBeSameAs(fromRange);
            table.Get(fresh, 1, 10).ShouldBeSameAs(fromRange);
            table.Get("rangeFirst").ShouldBeSameAs(fromRange);
            return atoms;
        }

        static void Check(CoreXmlReader reader, string[] atoms)
        {
            CoreXmlNameTable table = reader.NameTable;
            reader.Read().ShouldBeTrue(); reader.Name.ShouldBe("outer");
            for (int i = 0; i < 3; i++)
            {
                reader.Read().ShouldBeTrue();
                reader.Name.ShouldBeSameAs(atoms[0]);
                reader.Prefix.ShouldBeSameAs(atoms[1]);
                reader.LocalName.ShouldBeSameAs(atoms[2]);
                reader.NamespaceURI.ShouldBeSameAs(atoms[3]);
            }
            reader.NodeType.ShouldBe(CoreXmlNodeType.EndElement);
            reader.Read().ShouldBeTrue(); reader.Name.ShouldBe("tail");
            reader.LookupNamespace("support").ShouldBeNull();
            foreach (string atom in atoms) table.Get(atom).ShouldBeSameAs(atom);
            while (reader.Read()) { }
            reader.Name.ShouldBe(string.Empty); // Normal node reset at EOF.
            foreach (string atom in atoms) table.Get(atom).ShouldBeSameAs(atom);
            reader.Close(); // Clears live namespace context, not the reader's atoms.
            reader.NameTable.ShouldBeSameAs(table);
            reader.LookupNamespace("support").ShouldBeNull();
            foreach (string atom in atoms) reader.NameTable.Get(atom).ShouldBeSameAs(atom);
        }
    }
    [TestCaseSource(nameof(Routes))]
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
        reader.ReadState.ShouldBe(CoreXmlReadState.Initial);
        reader.Read().ShouldBeTrue(); reader.Name.ShouldBe("r");

        void Compare(Func<CoreXmlNameTable, string?> ownedOperation, Func<XmlNameTable, string?> nativeOperation)
        {
            string? expected = null, result = null;
            Exception? expectedError = TestRecord.Exception(() => { expected = nativeOperation(native); });
            Exception? actualError = TestRecord.Exception(() => { result = ownedOperation(actual); });
            (actualError?.GetType()).ShouldBe(expectedError?.GetType());
            ((actualError as ArgumentException)?.ParamName).ShouldBe((expectedError as ArgumentException)?.ParamName);
            result.ShouldBe(expected);
        }
    }
    [TestCaseSource(nameof(Routes))]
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
        var resolver = reader.ShouldBeAssignableTo<ICoreXmlNamespaceResolver>();
        var nativeResolver = native.ShouldBeAssignableTo<IXmlNamespaceResolver>();
        var manager = new XmlNamespaceManager(new NameTable()); // Independent declaration witness.
        manager.PushScope();
        manager.AddNamespace("", "urn:root");
        for (int i = 0; i < 18; i++)
            manager.AddNamespace("p" + i, i is 0 or 17 ? "urn:tie" : "urn:n" + i);
        manager.AddNamespace("xml", XmlUri);
        reader.Read().ShouldBeTrue(); native.Read().ShouldBeTrue(); Compare();
        var root = resolver.GetNamespacesInScope(CoreXmlNamespaceScope.Local);
        string[] rootOrder = new[] { "" }.Concat(Enumerable.Range(0, 18).Select(i => "p" + i))
            .Append("xml").ToArray();
        root.Keys.ToArray().ShouldBe(rootOrder);
        resolver.LookupPrefix("urn:tie").ShouldBe("p17");
        resolver.GetNamespacesInScope(CoreXmlNamespaceScope.ExcludeXml)["xml"].ShouldBe(XmlUri);
        resolver.GetNamespacesInScope((CoreXmlNamespaceScope)3)["xmlns"].ShouldBe(XmlnsUri);

        manager.PushScope();
        manager.AddNamespace("", "");
        manager.AddNamespace("p17", "urn:inner");
        manager.AddNamespace("p0", "urn:inner");
        reader.Read().ShouldBeTrue(); native.Read().ShouldBeTrue(); Compare();
        var child = resolver.GetNamespacesInScope(CoreXmlNamespaceScope.Local);
        child.Keys.ToArray().ShouldBe(new[] { "", "p17", "p0" });
        child[""].ShouldBe(string.Empty);
        reader.NamespaceURI.ShouldBe(string.Empty);
        resolver.GetNamespacesInScope(CoreXmlNamespaceScope.All).ContainsKey("").ShouldBeFalse();
        resolver.LookupPrefix("urn:inner").ShouldBe("p0");
        resolver.LookupPrefix("urn:tie").ShouldBeNull();
        resolver.LookupNamespace("p17").ShouldBe("urn:inner");

        manager.PushScope();
        manager.AddNamespace("p0", "urn:leaf");
        reader.Read().ShouldBeTrue(); native.Read().ShouldBeTrue(); Compare();
        resolver.LookupPrefix("urn:inner").ShouldBe("p17");
        resolver.LookupPrefix("urn:leaf").ShouldBe("p0");
        var detached = resolver.GetNamespacesInScope(CoreXmlNamespaceScope.All);
        var retained = resolver.GetNamespacesInScope(CoreXmlNamespaceScope.All);
        retained.ShouldNotBeSameAs(detached);
        var retainedOrder = retained.ToArray();
        detached.Clear(); detached["p0"] = "urn:caller";
        resolver.LookupNamespace("p0").ShouldBe("urn:leaf");

        manager.PopScope().ShouldBeTrue();
        reader.Read().ShouldBeTrue(); native.Read().ShouldBeTrue(); Compare(); // child end: leaf popped
        resolver.LookupPrefix("urn:inner").ShouldBe("p0");
        manager.PopScope().ShouldBeTrue();
        manager.PushScope(); // The empty sibling has its own local scope.
        reader.Read().ShouldBeTrue(); native.Read().ShouldBeTrue(); Compare(); // sibling: child popped
        reader.NamespaceURI.ShouldBe("urn:root");
        resolver.LookupPrefix("urn:tie").ShouldBe("p17");
        resolver.LookupPrefix("urn:inner").ShouldBeNull();
        resolver.GetNamespacesInScope(CoreXmlNamespaceScope.Local).ShouldBeEmpty();
        root.Keys.ToArray().ShouldBe(rootOrder);
        root["p0"].ShouldBe("urn:tie");
        child["p0"].ShouldBe("urn:inner");
        while (reader.Read())
        {
            native.Read().ShouldBeTrue();
            manager.PopScope().ShouldBeTrue(); // root end: sibling popped
            Compare();
        }
        manager.PopScope().ShouldBeTrue();
        native.Read().ShouldBeFalse(); Compare(compareManager: false);
        reader.Close();
        resolver.LookupNamespace("p0").ShouldBeNull();
        retained.ToArray().ShouldBe(retainedOrder);
        retained["p0"].ShouldBe("urn:leaf");
        detached["p0"].ShouldBe("urn:caller");
        root.Keys.ToArray().ShouldBe(rootOrder);

        void Compare(bool compareManager = true)
        {
            reader.NodeType.ShouldBe((CoreXmlNodeType)native.NodeType);
            reader.Name.ShouldBe(native.Name);
            foreach (XmlNamespaceScope scope in new[] { XmlNamespaceScope.All,
                XmlNamespaceScope.Local, XmlNamespaceScope.ExcludeXml, (XmlNamespaceScope)(-1), (XmlNamespaceScope)3 })
            {
                resolver.GetNamespacesInScope((CoreXmlNamespaceScope)scope).ToArray().ShouldBe(nativeResolver.GetNamespacesInScope(scope).ToArray());
                // Invalid scopes remain native-reader controls, not manager contract cases.
                if (compareManager && scope is XmlNamespaceScope.All or
                    XmlNamespaceScope.Local or XmlNamespaceScope.ExcludeXml)
                    resolver.GetNamespacesInScope((CoreXmlNamespaceScope)scope).ToArray().ShouldBe(manager.GetNamespacesInScope(scope).ToArray());
            }
            foreach (string prefix in new[] { "", "xml", "xmlns", "p0", "p1", "p17", "missing" })
            {
                resolver.LookupNamespace(prefix).ShouldBe(nativeResolver.LookupNamespace(prefix));
                if (compareManager)
                    resolver.LookupNamespace(prefix).ShouldBe(manager.LookupNamespace(prefix));
            }
            foreach (string uri in new[] { "", XmlUri, XmlnsUri, "urn:root", "urn:tie", "urn:inner", "urn:leaf" })
            {
                resolver.LookupPrefix(uri).ShouldBe(nativeResolver.LookupPrefix(uri));
                if (compareManager)
                    resolver.LookupPrefix(uri).ShouldBe(manager.LookupPrefix(uri));
            }
        }
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Public_subtree_has_relative_depth_synthetic_namespace_and_detached_scope(bool bytes)
    {
        const string xml = "<doc xmlns:p=\"urn:p\"><p:sub p:a=\"v\"><leaf/></p:sub><after/></doc>";
        using var parent = Open(xml, Xml10Edition.Fifth, bytes, raw: false);
        using var nativeParent = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { XmlResolver = null });
        parent.Read().ShouldBeTrue(); nativeParent.Read().ShouldBeTrue();
        parent.Read().ShouldBeTrue(); nativeParent.Read().ShouldBeTrue();
        using var actual = parent.ReadSubtree();
        using var native = nativeParent.ReadSubtree();
        actual.ReadState.ShouldBe(CoreXmlReadState.Initial);
        Check(CoreXmlNodeType.None, "", "", 0);
        actual.NameTable.ShouldBeSameAs(parent.NameTable);
        actual.Settings.ShouldBeSameAs(parent.Settings);
        actual.Read().ShouldBeTrue(); native.Read().ShouldBeTrue();
        Check(CoreXmlNodeType.Element, "p:sub", "", 0);
        actual.Name.ShouldBeSameAs(actual.NameTable.Get("p:sub"));
        actual.NamespaceURI.ShouldBe("urn:p");
        actual.AttributeCount.ShouldBe(2); actual.AttributeCount.ShouldBe(native.AttributeCount);
        actual.GetAttribute("p:a").ShouldBe("v");
        actual.GetAttribute("a", "urn:p").ShouldBe("v");
        actual.GetAttribute(0).ShouldBe("v");
        actual.GetAttribute("xmlns:p").ShouldBe("urn:p");
        actual.GetAttribute("p", XmlnsUri).ShouldBe("urn:p");
        actual.GetAttribute(1).ShouldBe("urn:p");
        for (int i = 0; i < 2; i++)
        {
            actual.MoveToAttribute(i); native.MoveToAttribute(i);
            Check(CoreXmlNodeType.Attribute, i == 0 ? "p:a" : "xmlns:p", i == 0 ? "v" : "urn:p", 1);
            actual.NamespaceURI.ShouldBe(i == 0 ? "urn:p" : XmlnsUri);
            actual.ReadAttributeValue().ShouldBeTrue(); native.ReadAttributeValue().ShouldBeTrue();
            Check(CoreXmlNodeType.Text, "", i == 0 ? "v" : "urn:p", 2);
            actual.ReadAttributeValue().ShouldBeFalse(); native.ReadAttributeValue().ShouldBeFalse();
            actual.MoveToElement().ShouldBeTrue(); native.MoveToElement().ShouldBeTrue();
            Check(CoreXmlNodeType.Element, "p:sub", "", 0);
        }
        var resolver = actual.ShouldBeAssignableTo<ICoreXmlNamespaceResolver>();
        var nativeResolver = native.ShouldBeAssignableTo<IXmlNamespaceResolver>();
        foreach (var scope in new[] { CoreXmlNamespaceScope.All, CoreXmlNamespaceScope.Local, CoreXmlNamespaceScope.ExcludeXml })
            resolver.GetNamespacesInScope(scope).OrderBy(p => p.Key, StringComparer.Ordinal).ToArray().ShouldBe(nativeResolver.GetNamespacesInScope((XmlNamespaceScope)scope).OrderBy(p => p.Key, StringComparer.Ordinal).ToArray());
        resolver.LookupNamespace("p").ShouldBe("urn:p");
        resolver.LookupPrefix("urn:p").ShouldBe("p");
        resolver.LookupNamespace("p").ShouldBe(nativeResolver.LookupNamespace("p"));
        resolver.LookupPrefix("urn:p").ShouldBe(nativeResolver.LookupPrefix("urn:p"));
        var retained = resolver.GetNamespacesInScope(CoreXmlNamespaceScope.Local);
        var detached = resolver.GetNamespacesInScope(CoreXmlNamespaceScope.Local);
        detached.ShouldNotBeSameAs(retained);
        retained.ShouldHaveSingleItem().Value.ShouldBe("urn:p");
        detached.Clear(); detached["p"] = "urn:caller";
        resolver.LookupNamespace("p").ShouldBe("urn:p");
        Check(CoreXmlNodeType.Element, "p:sub", "", 0); // Resolver observations did not advance.
        actual.Read().ShouldBeTrue(); native.Read().ShouldBeTrue();
        Check(CoreXmlNodeType.Element, "leaf", "", 1);
        actual.Read().ShouldBeTrue(); native.Read().ShouldBeTrue();
        Check(CoreXmlNodeType.EndElement, "p:sub", "", 0);
        actual.Read().ShouldBeFalse(); native.Read().ShouldBeFalse();
        actual.EOF.ShouldBeTrue(); native.EOF.ShouldBeTrue();
        actual.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
        actual.NodeType.ShouldBe(CoreXmlNodeType.None);
        retained["p"].ShouldBe("urn:p"); detached["p"].ShouldBe("urn:caller");
        ((parent.NodeType, parent.Name, parent.Depth)).ShouldBe((CoreXmlNodeType.EndElement, "p:sub", 1));
        ((nativeParent.NodeType, nativeParent.Name, nativeParent.Depth)).ShouldBe((XmlNodeType.EndElement, "p:sub", 1));
        actual.Close(); native.Close();
        parent.Read().ShouldBeTrue(); nativeParent.Read().ShouldBeTrue();
        ((parent.NodeType, parent.Name, parent.Depth)).ShouldBe((CoreXmlNodeType.Element, "after", 1));
        ((nativeParent.NodeType, nativeParent.Name, nativeParent.Depth)).ShouldBe((XmlNodeType.Element, "after", 1));

        void Check(CoreXmlNodeType kind, string name, string value, int depth)
        {
            ((actual.NodeType, actual.Name, actual.Value, actual.Depth)).ShouldBe((kind, name, value, depth));
            ((actual.NodeType, actual.Name, actual.Value, actual.Depth)).ShouldBe(((CoreXmlNodeType)native.NodeType, native.Name, native.Value, native.Depth));
            actual.ReadState.ShouldBe((CoreXmlReadState)native.ReadState);
            actual.NamespaceURI.ShouldBe(native.NamespaceURI);
        }
    }

    private static string Copy(string value) => new(value.ToCharArray());

    private static CoreXmlReader Open(string xml, Xml10Edition edition, bool bytes, bool raw)
    {
        var options = new XmlSerializerOptions { XmlEdition = edition };
        if (raw)
            return bytes
                ? new Utf16ConformanceXmlReader(new MemoryStream(Encoding.UTF8.GetBytes(xml)),
                    fourthEdition: edition == Xml10Edition.Fourth, historicalExperimentalSemantics: true)
                : new Utf16ConformanceXmlReader(new StringReader(xml), fourthEdition: edition == Xml10Edition.Fourth, historicalExperimentalSemantics: true);
        return bytes ? options.CreateReader(new MemoryStream(Encoding.UTF8.GetBytes(xml)))
            : options.CreateReader(new StringReader(xml));
    }
}
