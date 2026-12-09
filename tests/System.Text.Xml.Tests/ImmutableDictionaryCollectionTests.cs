#pragma warning disable MA0002, MA0024 // Tests explicitly verify native BCL default comparer semantics.
using System.Collections;
using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using System.Xml.Linq;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class ImmutableDictionaryCollectionTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";

    [Fact]
    public void Native_ImmutableDictionary_values_roundtrip_through_synchronous_metadata_and_transport_routes()
    {
        const string xml = "<Root><Values><Entry key='b'><Value>2</Value></Entry><Entry key='a'><Value>1</Value></Entry></Values></Root>";
        var first = Serializer.Deserialize<ImmutableDictionaryRoot>(xml)!;
        Numbers(first.Values!);
        var second = Serializer.Deserialize<ImmutableDictionaryRoot>(xml)!;
        Numbers(second.Values!); Assert.NotSame(first.Values, second.Values);
        const string rootXml = "<ImmutableDictionary><Entry key='b'><Value>2</Value></Entry><Entry key='a'><Value>1</Value></Entry></ImmutableDictionary>";
        Numbers(Serializer.Deserialize<ImmutableDictionary<string, int>>(rootXml)!);
        Numbers(Assert.IsType<ImmutableDictionary<string, int>>(Serializer.Deserialize(rootXml, typeof(ImmutableDictionary<string, int>))));
        Wire(rootXml, Serializer.Serialize(first.Values)); Wire(rootXml, Serializer.Serialize(first.Values, typeof(ImmutableDictionary<string, int>)));
        var dictionary = (IDictionary)first.Values!;
        Assert.True(dictionary.IsReadOnly); Assert.True(dictionary.IsFixedSize);
        Assert.Throws<NotSupportedException>(() => dictionary.Add("c", 3));
        Assert.Throws<NotSupportedException>(() => dictionary["a"] = 9);
        Assert.Throws<NotSupportedException>(() => dictionary.Clear());
        var added = first.Values!.Add("c", 3); Assert.NotSame(first.Values, added); Assert.Equal(3, added["c"]); Numbers(first.Values);

        // Source comparers are not wire metadata; default equality is ordinal, not culture collation.
        var culture = CultureInfo.CurrentCulture; var uiCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US"); CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            var insensitive = ImmutableDictionary.Create<string, int>(StringComparer.OrdinalIgnoreCase).Add("A", 1);
            var copied = Serializer.Deserialize<ImmutableDictionary<string, int>>(Serializer.Serialize(insensitive))!;
            Assert.False(copied.ContainsKey("a")); Assert.Equal(2, copied.Add("a", 2).Count); Assert.Same(EqualityComparer<string>.Default, copied.KeyComparer);
            var distinct = Serializer.Deserialize<ImmutableDictionary<string, int>>("<ImmutableDictionary><Entry key='A'><Value>1</Value></Entry><Entry key='a'><Value>2</Value></Entry><Entry key='é'><Value>3</Value></Entry><Entry key='é'><Value>4</Value></Entry></ImmutableDictionary>")!;
            Assert.Equal(4, distinct.Count); Assert.Equal(1, distinct["A"]); Assert.Equal(2, distinct["a"]); Assert.Equal(3, distinct["é"]); Assert.Equal(4, distinct["e\u0301"]);
        }
        finally { CultureInfo.CurrentCulture = culture; CultureInfo.CurrentUICulture = uiCulture; }

        const string fixture = "<fixture><Numbers><Entry key='b'><Value>2</Value></Entry><Entry key='a'><Value>1</Value></Entry></Numbers><Text><Entry key='a&lt;&amp;é'><Value>a&lt;&amp;é</Value></Entry><Entry key='nil'><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></Entry><Entry key='empty'><Value/></Entry></Text><Nullable><Entry key='before'><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></Entry><Entry key='middle'><Value>4</Value></Entry><Entry key='after'><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></Entry></Nullable><Leaves xmlns='urn:leaves'><Entry xmlns='' key='leaf'><Value><N>7</N></Value></Entry></Leaves><Nested><Entry key='full'><Value><Entry key='inner'><Value>8</Value></Entry></Value></Entry><Entry key='empty'><Value/></Entry></Nested></fixture>";
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(ImmutableDictionaryFixture))!;
        var manual = new XmlTypeInfo<ImmutableDictionaryFixture>("fixture", static () => new(), reflection.Properties);
        foreach (var info in new XmlTypeInfo[] { reflection, manual, ImmutableDictionaryDefaultContext.Default.ImmutableDictionaryFixture, ImmutableDictionaryMetadataContext.Default.ImmutableDictionaryFixture })
        {
            var options = new XmlSerializerOptions(); options.MakeReadOnly();
            var value = Assert.IsType<ImmutableDictionaryFixture>(Serializer.Deserialize(fixture, options, info));
            Fixture(value); Wire(fixture, Serializer.Serialize(value, options, info));
            Fixture(Assert.IsType<ImmutableDictionaryFixture>(Serializer.Deserialize(fixture.AsSpan(), options, info)));
            byte[] bytes = Serializer.SerializeToUtf8Bytes(value, options, info); Wire(fixture, Encoding.UTF8.GetString(bytes));
            Fixture(Assert.IsType<ImmutableDictionaryFixture>(Serializer.Deserialize(bytes.AsSpan(), options, info)));
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(fixture));
            Fixture(Assert.IsType<ImmutableDictionaryFixture>(Serializer.Deserialize(input, options, info))); Assert.True(input.CanRead);
            using var output = new MemoryStream(); Serializer.Serialize(output, value, options, info); Assert.True(output.CanWrite); Wire(fixture, Encoding.UTF8.GetString(output.ToArray()));
        }
        foreach (XmlSerializerContext context in new XmlSerializerContext[] { ImmutableDictionaryDefaultContext.Default, ImmutableDictionaryMetadataContext.Default })
        {
            Assert.True(context.Options.IsReadOnly); Assert.NotNull(context.GetTypeInfo(typeof(ImmutableDictionaryLeaf)));
            var value = Serializer.Deserialize<ImmutableDictionaryFixture>(fixture, context)!; Fixture(value); Wire(fixture, Serializer.Serialize(value, context));
            Fixture(Serializer.Deserialize<ImmutableDictionaryFixture>(fixture.AsSpan(), context)!);
            var bytes = Serializer.SerializeToUtf8Bytes(value, context); Wire(fixture, Encoding.UTF8.GetString(bytes)); Fixture(Serializer.Deserialize<ImmutableDictionaryFixture>(bytes.AsSpan(), context)!);
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(fixture)); Fixture(Serializer.Deserialize<ImmutableDictionaryFixture>(input, context)!); Assert.True(input.CanRead);
            using var output = new MemoryStream(); Serializer.Serialize(output, value, context); Assert.True(output.CanWrite); Wire(fixture, Encoding.UTF8.GetString(output.ToArray()));
        }
        Fixture(Serializer.Deserialize<ImmutableDictionaryFixture>(fixture)!); Fixture(Serializer.Deserialize<ImmutableDictionaryFixture>(fixture.AsSpan())!);
        Fixture(Serializer.Deserialize<ImmutableDictionaryFixture>(Encoding.UTF8.GetBytes(fixture).AsSpan())!);
        var frozen = new XmlSerializerOptions(); frozen.MakeReadOnly();
        Fixture(Serializer.Deserialize<ImmutableDictionaryFixture>(fixture.AsSpan(), frozen, manual)!);
        Wire(fixture, Serializer.Serialize(Serializer.Deserialize<ImmutableDictionaryFixture>(fixture, frozen, manual)!, frozen, manual));
        var typed = Serializer.Deserialize<ImmutableDictionaryFixture>(Encoding.UTF8.GetBytes(fixture).AsSpan(), frozen, manual)!;
        Fixture(typed); Wire(fixture, Encoding.UTF8.GetString(Serializer.SerializeToUtf8Bytes(typed, frozen, manual)));
        using (var input = new MemoryStream(Encoding.UTF8.GetBytes(fixture)))
        using (var output = new MemoryStream())
        {
            Fixture(Serializer.Deserialize<ImmutableDictionaryFixture>(input, frozen, manual)!); Assert.True(input.CanRead);
            Serializer.Serialize(output, typed, frozen, manual); Assert.True(output.CanWrite); Wire(fixture, Encoding.UTF8.GetString(output.ToArray()));
        }
        Assert.Equal(42, Serializer.Deserialize<ImmutableDictionaryRoot>("<Root/>")!.Values!["initial"]);
        foreach (string empty in new[] { "<Values/>", "<Values></Values>" })
            Assert.Empty(Assert.IsType<ImmutableDictionary<string, int>>(Serializer.Deserialize<ImmutableDictionaryRoot>("<Root>" + empty + "</Root>")!.Values));
        foreach (string empty in new[] { "<ImmutableDictionary/>", "<ImmutableDictionary></ImmutableDictionary>" })
            Assert.Empty(Assert.IsType<ImmutableDictionary<string, int>>(Serializer.Deserialize<ImmutableDictionary<string, int>>(empty)));
        Assert.Null(Serializer.Deserialize<ImmutableDictionaryRoot>($"<Root><Values xmlns:i='{Xsi}' i:nil='true'/></Root>")!.Values);
        Assert.Null(Serializer.Deserialize<ImmutableDictionary<string, int>>($"<ImmutableDictionary xmlns:i='{Xsi}' i:nil='true'/>"));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<ImmutableDictionary<string, int>>($"<ImmutableDictionary xmlns:i='{Xsi}'><Entry key='a'><Value i:nil='true'/></Entry></ImmutableDictionary>"));
        var getter = new GetterOnly();
        var getterInfo = new XmlTypeInfo(typeof(GetterOnly), "GetterOnly", () => getter, new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(GetterOnly))!.Properties);
        Assert.Throws<NotSupportedException>(() => Serializer.Deserialize("<GetterOnly><Values><Entry key='a'><Value>1</Value></Entry></Values></GetterOnly>", frozen, getterInfo));
        Assert.Equal(42, getter.Values["initial"]); Assert.Contains("42", Serializer.Serialize(getter));

        var inspect = typeof(Serializer).Assembly.GetType("System.Text.Xml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
        foreach (var item in new[] { typeof(int), typeof(string), typeof(int?), typeof(ImmutableDictionaryLeaf), typeof(ImmutableDictionary<string, int>) })
        {
            var shape = inspect.Invoke(null, [typeof(ImmutableDictionary<,>).MakeGenericType(typeof(string), item)])!;
            Assert.True((bool)shape.GetType().GetProperty("IsDictionary", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(shape)!);
            Assert.Equal(item, shape.GetType().GetProperty("ItemType", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(shape));
            var create = (Func<object>)shape.GetType().GetProperty("Create", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(shape)!;
            var complete = (Func<object, object>)shape.GetType().GetProperty("Complete", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(shape)!;
            var a = create(); var b = create(); Assert.Equal(typeof(Dictionary<,>).MakeGenericType(typeof(string), item), a.GetType()); Assert.NotSame(a, b);
            var comparer = Assert.IsAssignableFrom<IEqualityComparer<string>>(a.GetType().GetProperty("Comparer")!.GetValue(a));
            Assert.False(comparer.Equals("A", "a")); Assert.False(comparer.Equals("é", "e\u0301"));
            Assert.Equal(typeof(ImmutableDictionary<,>).MakeGenericType(typeof(string), item), complete(a).GetType());
        }
        Assert.IsType<NotSupportedException>(Assert.Throws<TargetInvocationException>(() => inspect.Invoke(null, [typeof(ImmutableDictionary<int, int>)])).InnerException);
        // Bounded reuse probe, not a claim about all schedules or deep-freezing collaborators.
        var results = new ImmutableDictionary<string, int>[16];
        Parallel.For(0, results.Length, i => results[i] = Serializer.Deserialize<ImmutableDictionary<string, int>>($"<ImmutableDictionary><Entry key='a'><Value>{i}</Value></Entry></ImmutableDictionary>", frozen)!);
        for (int i = 0; i < results.Length; i++) { Assert.Single(results[i]); Assert.Equal(i, results[i]["a"]); }
        Assert.Equal(results.Length, results.Distinct(ReferenceEqualityComparer.Instance).Count());
    }

    [Fact]
    public void ImmutableDictionary_strict_duplicates_completion_effects_and_inherited_reader_limits_are_bounded()
    {
        // Native equal-key/equal-value coalescing must never weaken the XML duplicate protocol.
        Assert.Single(ImmutableDictionary.CreateRange(new[] { KeyValuePair.Create("a", 1), KeyValuePair.Create("a", 1) }));
        var converter = new IntConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        var assigned = new List<ImmutableDictionary<string, int>>();
        var info = new XmlTypeInfo<ImmutableDictionaryRoot>("Root", static () => new(),
            [new XmlPropertyInfo("Values", typeof(ImmutableDictionary<string, int>), o => ((ImmutableDictionaryRoot)o).Values, (o, v) => { var values = Assert.IsType<ImmutableDictionary<string, int>>(v); assigned.Add(values); ((ImmutableDictionaryRoot)o).Values = values; })]);
        const string prefix = "<Root><Values><Entry key='a'><Value>1</Value></Entry>";
        foreach (string duplicate in new[] { "1", "2", "bad", "<broken/>" })
        {
            converter.Reads = 0; assigned.Clear();
            var error = Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize(prefix + "<Entry key='a'><Value>" + duplicate + "</Value></Entry></Values></Root>", options, info));
            Assert.Contains("Duplicate dictionary key", error.Message); Assert.Equal(1, converter.Reads); Assert.Empty(assigned);
        }
        converter.Reads = 0;
        var good = Serializer.Deserialize(prefix + "<Entry key='b'><Value>2</Value></Entry></Values></Root>", options, info)!;
        Numbers(good.Values!); Assert.Equal(2, converter.Reads); Numbers(Assert.Single(assigned));
        assigned.Clear(); converter.Reads = 0; converter.FailAt = 2;
        Assert.Same(converter.Failure, Assert.Throws<InvalidOperationException>(() => Serializer.Deserialize(prefix + "<Entry key='b'><Value>2</Value></Entry></Values></Root>", options, info)));
        Assert.Equal(2, converter.Reads); Assert.Empty(assigned); converter.FailAt = 0;
        foreach (string suffix in new[] { "<Entry key='b'><Value>bad</Value></Entry></Values></Root>", "<Entry key='b'><Value>2", "<Entry key='b'><Value>2</Value><Value>3</Value></Entry></Values></Root>", "<Entry key='b'><Value>2</Value></Wrong></Values></Root>", "<Entry key='b'><Value>2</Value></Entry>", "</Wrong></Root>" })
        {
            converter.Reads = 0; assigned.Clear();
            // Subtree typed reads delegate integer conversion to the owned candidate reader.
            if (suffix.Contains("bad", StringComparison.Ordinal))
                Assert.IsType<FormatException>(Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize(prefix + suffix, options, info)).InnerException);
            else
                Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize(prefix + suffix, options, info));
            Assert.Empty(assigned);
            Assert.Equal(suffix.StartsWith("<Entry", StringComparison.Ordinal) ? 2 : 1, converter.Reads);
        }
        var partial = new PartialIntConverter(); var partialOptions = new XmlSerializerOptions(); partialOptions.Converters.Add(partial);
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize(prefix + "</Values></Root>", partialOptions, info)); Assert.Equal(1, partial.Reads); Assert.Empty(assigned);
        // Collection-local staging is not document rollback: completed child assignment can survive later faults.
        foreach (string suffix in new[] { "<Later>", "</Root><extra/>", "</Root><" })
        {
            assigned.Clear(); converter.Reads = 0;
            Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize(prefix + "</Values>" + suffix, options, info));
            Assert.Equal(1, Assert.Single(assigned)["a"]); Assert.Equal(1, converter.Reads);
        }
        var setterFailure = new InvalidOperationException("setter fault"); var setterValues = new List<ImmutableDictionary<string, int>>();
        var failingInfo = new XmlTypeInfo<ImmutableDictionaryRoot>("Root", static () => new(),
            [new XmlPropertyInfo("Values", typeof(ImmutableDictionary<string, int>), o => ((ImmutableDictionaryRoot)o).Values, (_, v) => { setterValues.Add(Assert.IsType<ImmutableDictionary<string, int>>(v)); throw setterFailure; })]);
        Assert.Same(setterFailure, Assert.Throws<InvalidOperationException>(() => Serializer.Deserialize(prefix + "</Values></Root>", options, failingInfo))); Assert.Equal(1, Assert.Single(setterValues)["a"]);
        var opaque = new WholeConverter(); var opaqueOptions = new XmlSerializerOptions(); opaqueOptions.Converters.Add(opaque);
        Assert.Equal(99, Serializer.Deserialize<ImmutableDictionary<string, int>>("<ImmutableDictionary>opaque</ImmutableDictionary>", opaqueOptions)!["opaque"]);
        Wire("<ImmutableDictionary>opaque</ImmutableDictionary>", Serializer.Serialize(ImmutableDictionary<string, int>.Empty.Add("a", 1), opaqueOptions));
        Assert.Null(Serializer.Deserialize<ImmutableDictionary<string, int>>($"<ImmutableDictionary xmlns:i='{Xsi}' i:nil='true'/>", opaqueOptions));
        Wire($"<ImmutableDictionary xmlns:i='{Xsi}' i:nil='true'/>", Serializer.Serialize<ImmutableDictionary<string, int>?>(null, opaqueOptions));
        Assert.Equal(1, opaque.Reads); Assert.Equal(1, opaque.Writes);
        var policyConverter = new IntConverter(); var policyOptions = new XmlSerializerOptions { DictionaryKeyPolicy = XmlNamingPolicy.CamelCase }; policyOptions.Converters.Add(policyConverter);
        var collision = ImmutableDictionary<string, int>.Empty.Add("A", 1).Add("a", 2);
        Assert.Throws<XmlProcessingException>(() => Serializer.Serialize(collision, policyOptions)); Assert.Equal(1, policyConverter.Writes); // no first-key/order promise
        var literal = Serializer.Deserialize<ImmutableDictionary<string, int>>("<ImmutableDictionary><Entry key='A'><Value>1</Value></Entry><Entry key='a'><Value>2</Value></Entry></ImmutableDictionary>", policyOptions)!;
        Assert.Equal(1, literal["A"]); Assert.Equal(2, literal["a"]);

        var source = ImmutableDictionary<string, int>.Empty.Add("a", 1).Add("b", 2); var original = source;
        var mutation = new IntConverter { OnWrite = () => source = source.Clear().Add("changed", 99) }; var mutationOptions = new XmlSerializerOptions(); mutationOptions.Converters.Add(mutation);
        Wire("<ImmutableDictionary><Entry key='a'><Value>1</Value></Entry><Entry key='b'><Value>2</Value></Entry></ImmutableDictionary>", Serializer.Serialize(source, mutationOptions));
        Numbers(original); Assert.Equal(99, source["changed"]); Assert.Single(source); Assert.Equal(2, mutation.Writes);
        var leaf = new ImmutableDictionaryLeaf { N = 1 }; var leaves = ImmutableDictionary<string, ImmutableDictionaryLeaf>.Empty.Add("leaf", leaf);
        var leafOptions = new XmlSerializerOptions(); leafOptions.Converters.Add(new LeafConverter(() => leaf.N = 9));
        Wire("<ImmutableDictionary><Entry key='leaf'><Value><N>9</N></Value></Entry></ImmutableDictionary>", Serializer.Serialize(leaves, leafOptions)); Assert.Same(leaf, leaves["leaf"]); Assert.Equal(9, leaf.N);

        const string wire = "<ImmutableDictionary><Entry key='a'><Value>1</Value></Entry><Entry key='b'><Value>2</Value></Entry></ImmutableDictionary>";
        Numbers(Serializer.Deserialize<ImmutableDictionary<string, int>>(wire, new XmlSerializerOptions { MaxCharactersInDocument = wire.Length })!);
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<ImmutableDictionary<string, int>>(wire, new XmlSerializerOptions { MaxCharactersInDocument = wire.Length - 1 }));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<ImmutableDictionary<string, ImmutableDictionary<string, int>>>("<ImmutableDictionary><Entry key='a'><Value><Entry key='b'><Value>1</Value></Entry></Value></Entry></ImmutableDictionary>", new XmlSerializerOptions { MaxDepth = 3 }));
        foreach (string bad in new[] { "<ImmutableDictionary xmlns='urn:wrong'/>", "<ImmutableDictionary><x:Entry xmlns:x='urn:wrong' key='a'><Value>1</Value></x:Entry></ImmutableDictionary>", "<ImmutableDictionary><Entry key='a'><x:Value xmlns:x='urn:wrong'>1</x:Value></Entry></ImmutableDictionary>", "<ImmutableDictionary><Entry xmlns:x='urn:wrong' x:key='a'><Value>1</Value></Entry></ImmutableDictionary>", "<ImmutableDictionary bad='1'/>", "<ImmutableDictionary><Entry key='a'><Value>&#0;</Value></Entry></ImmutableDictionary>", "<ImmutableDictionary><Entry key='a'><Value>1</Value></Entry>" })
        {
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(bad));
            Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<ImmutableDictionary<string, int>>(input, new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow })); Assert.True(input.CanRead);
        }
        const string dtd = "<!DOCTYPE ImmutableDictionary [<!ENTITY e '1'>]><ImmutableDictionary><Entry key='a'><Value>&e;</Value></Entry></ImmutableDictionary>";
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<ImmutableDictionary<string, int>>(dtd));
        Assert.Equal(1, Serializer.Deserialize<ImmutableDictionary<string, int>>(dtd, new XmlSerializerOptions { AllowDtd = true })!["a"]);
        foreach (string external in new[] { "<!DOCTYPE ImmutableDictionary SYSTEM 'urn:blocked'><ImmutableDictionary/>", "<!DOCTYPE ImmutableDictionary [<!ENTITY e SYSTEM 'urn:blocked'>]><ImmutableDictionary><Entry key='a'><Value>&e;</Value></Entry></ImmutableDictionary>" })
            Assert.Contains("External XML entities and DTDs are not permitted.", Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<ImmutableDictionary<string, int>>(external, new XmlSerializerOptions { AllowDtd = true })).ToString());
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<ImmutableDictionary<string, string>>("<!DOCTYPE ImmutableDictionary [<!ENTITY e 'abc'>]><ImmutableDictionary><Entry key='a'><Value>&e;</Value></Entry></ImmutableDictionary>", new XmlSerializerOptions { AllowDtd = true, MaxCharactersFromEntities = 2 }));
    }

    private static void Numbers(ImmutableDictionary<string, int> value)
    {
        Assert.IsType<ImmutableDictionary<string, int>>(value); Assert.Equal(new[] { "a", "b" }, value.Keys.Order(StringComparer.Ordinal), StringComparer.Ordinal); Assert.Equal(1, value["a"]); Assert.Equal(2, value["b"]);
    }
    private static void Fixture(ImmutableDictionaryFixture value)
    {
        Numbers(value.Numbers); Assert.IsType<ImmutableDictionary<string, string?>>(value.Text); Assert.Equal(3, value.Text.Count); Assert.Equal("a<&é", value.Text["a<&é"]); Assert.Null(value.Text["nil"]); Assert.Equal("", value.Text["empty"]);
        Assert.IsType<ImmutableDictionary<string, int?>>(value.Nullable); Assert.Equal(3, value.Nullable.Count); Assert.Null(value.Nullable["before"]); Assert.Equal(4, value.Nullable["middle"]); Assert.Null(value.Nullable["after"]);
        Assert.IsType<ImmutableDictionary<string, ImmutableDictionaryLeaf>>(value.Leaves); Assert.Single(value.Leaves); Assert.Equal(7, value.Leaves["leaf"].N);
        Assert.IsType<ImmutableDictionary<string, ImmutableDictionary<string, int>>>(value.Nested); Assert.Equal(2, value.Nested.Count); Assert.Single(value.Nested["full"]); Assert.Equal(8, value.Nested["full"]["inner"]); Assert.Empty(value.Nested["empty"]);
    }
    // Element-only fixtures, not mixed-content C14N. Only known dictionary hosts permit unordered Entry siblings.
    private static void Wire(string expected, string actual) => Element(XElement.Parse(expected), XElement.Parse(actual));
    private static void Element(XElement expected, XElement actual)
    {
        Assert.Equal(expected.Name, actual.Name);
        Assert.Equal(expected.Attributes().Where(a => !a.IsNamespaceDeclaration).OrderBy(a => a.Name.ToString(), StringComparer.Ordinal).Select(a => (a.Name, a.Value)), actual.Attributes().Where(a => !a.IsNamespaceDeclaration).OrderBy(a => a.Name.ToString(), StringComparer.Ordinal).Select(a => (a.Name, a.Value)));
        var children = expected.Elements().ToArray(); var other = actual.Elements().ToArray(); Assert.Equal(children.Length, other.Length);
        if (children.Length == 0) Assert.Equal(expected.Value, actual.Value);
        bool dictionary = expected.Name == XName.Get("ImmutableDictionary") || expected.Name == XName.Get("Values") || expected.Name == XName.Get("Numbers") || expected.Name == XName.Get("Text") || expected.Name == XName.Get("Nullable") || expected.Name == XName.Get("Leaves", "urn:leaves") || expected.Name == XName.Get("Nested") || (expected.Name == XName.Get("Value") && expected.Parent?.Parent?.Name == XName.Get("Nested"));
        if (dictionary && children.Length != 0)
        {
            Assert.All(children, e => { Assert.Equal(XName.Get("Entry"), e.Name); Assert.NotNull(e.Attribute("key")); });
            Assert.All(other, e => { Assert.Equal(XName.Get("Entry"), e.Name); Assert.NotNull(e.Attribute("key")); });
            // Only actual unqualified Entry siblings are sorted; the literal oracle is matched by key.
            other = other.OrderBy(e => (string)e.Attribute("key")!, StringComparer.Ordinal).ToArray();
            foreach (var entry in other) Element(Assert.Single(children, e => string.Equals((string?)e.Attribute("key"), (string?)entry.Attribute("key"), StringComparison.Ordinal)), entry);
            Assert.Equal(children.Select(e => (string)e.Attribute("key")!).Order(StringComparer.Ordinal), other.Select(e => (string)e.Attribute("key")!), StringComparer.Ordinal);
            return;
        }
        for (int i = 0; i < children.Length; i++) Element(children[i], other[i]);
    }
    public sealed class GetterOnly { public ImmutableDictionary<string, int> Values { get; } = ImmutableDictionary<string, int>.Empty.Add("initial", 42); }
    private sealed class IntConverter : XmlConverter<int>
    {
        internal int Reads, Writes, FailAt; internal Action? OnWrite; internal readonly InvalidOperationException Failure = new("value fault");
        public override int Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; int value = reader.ReadElementContentAsInt(); if (Reads == FailAt) throw Failure; return value; }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) { if (Writes++ == 0) OnWrite?.Invoke(); writer.WriteValue(value); }
    }
    private sealed class PartialIntConverter : XmlConverter<int>
    {
        internal int Reads;
        public override int Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; reader.ReadStartElement(); return 1; }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => throw new NotSupportedException();
    }
    private sealed class WholeConverter : XmlConverter<ImmutableDictionary<string, int>>
    {
        internal int Reads, Writes;
        public override ImmutableDictionary<string, int> Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; Assert.Equal("opaque", reader.ReadElementContentAsString()); return ImmutableDictionary<string, int>.Empty.Add("opaque", 99); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, ImmutableDictionary<string, int> value, XmlSerializerOptions options) { Writes++; writer.WriteString("opaque"); }
    }
    private sealed class LeafConverter(Action mutate) : XmlConverter<ImmutableDictionaryLeaf>
    {
        public override ImmutableDictionaryLeaf Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) => throw new NotSupportedException();
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, ImmutableDictionaryLeaf value, XmlSerializerOptions options) { mutate(); writer.WriteElementString("N", XmlConvert.ToString(value.N)); }
    }
}

[XmlRoot("Root")]
public sealed class ImmutableDictionaryRoot { public ImmutableDictionary<string, int>? Values { get; set; } = ImmutableDictionary<string, int>.Empty.Add("initial", 42); }
public sealed class ImmutableDictionaryLeaf { public int N { get; set; } }
[XmlRoot("fixture")]
public sealed class ImmutableDictionaryFixture
{
    public ImmutableDictionary<string, int> Numbers { get; set; } = ImmutableDictionary<string, int>.Empty;
    public ImmutableDictionary<string, string?> Text { get; set; } = ImmutableDictionary<string, string?>.Empty;
    public ImmutableDictionary<string, int?> Nullable { get; set; } = ImmutableDictionary<string, int?>.Empty;
    [XmlElement("Leaves", Namespace = "urn:leaves")] public ImmutableDictionary<string, ImmutableDictionaryLeaf> Leaves { get; set; } = ImmutableDictionary<string, ImmutableDictionaryLeaf>.Empty;
    public ImmutableDictionary<string, ImmutableDictionary<string, int>> Nested { get; set; } = ImmutableDictionary<string, ImmutableDictionary<string, int>>.Empty;
}
[XmlSerializable(typeof(ImmutableDictionaryFixture))]
public partial class ImmutableDictionaryDefaultContext : XmlSerializerContext { }
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(ImmutableDictionaryFixture))]
public partial class ImmutableDictionaryMetadataContext : XmlSerializerContext { }
