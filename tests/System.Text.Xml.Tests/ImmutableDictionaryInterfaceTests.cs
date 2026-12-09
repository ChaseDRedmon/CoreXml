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

public sealed class ImmutableDictionaryInterfaceTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";

    [Fact]
    public void Exact_interface_values_use_native_maps_across_metadata_and_transports()
    {
        const string xml = "<Root><Values><Entry key='b'><Value>2</Value></Entry><Entry key='a'><Value>1</Value></Entry></Values></Root>";
        var first = Serializer.Deserialize<ImmutableDictionaryInterfaceRoot>(xml)!;
        Numbers(first.Values!);
        var second = Serializer.Deserialize<ImmutableDictionaryInterfaceRoot>(xml)!;
        Numbers(second.Values!); Assert.NotSame(first.Values, second.Values);
        const string rootXml = "<IImmutableDictionary><Entry key='b'><Value>2</Value></Entry><Entry key='a'><Value>1</Value></Entry></IImmutableDictionary>";
        Numbers(Serializer.Deserialize<IImmutableDictionary<string, int>>(rootXml)!);
        Numbers(Assert.IsType<ImmutableDictionary<string, int>>(Serializer.Deserialize(rootXml, typeof(IImmutableDictionary<string, int>))));
        Wire(rootXml, Serializer.Serialize(first.Values)); Wire(rootXml, Serializer.Serialize(first.Values, typeof(IImmutableDictionary<string, int>)));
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
            var copied = Assert.IsType<ImmutableDictionary<string, int>>(Serializer.Deserialize<IImmutableDictionary<string, int>>(Serializer.Serialize<IImmutableDictionary<string, int>>(insensitive)));
            Assert.False(copied.ContainsKey("a")); Assert.Equal(2, copied.Add("a", 2).Count); Assert.Same(EqualityComparer<string>.Default, copied.KeyComparer);
            var distinct = Serializer.Deserialize<IImmutableDictionary<string, int>>("<IImmutableDictionary><Entry key='A'><Value>1</Value></Entry><Entry key='a'><Value>2</Value></Entry><Entry key='é'><Value>3</Value></Entry><Entry key='é'><Value>4</Value></Entry></IImmutableDictionary>")!;
            Assert.Equal(4, distinct.Count); Assert.Equal(1, distinct["A"]); Assert.Equal(2, distinct["a"]); Assert.Equal(3, distinct["é"]); Assert.Equal(4, distinct["e\u0301"]);
        }
        finally { CultureInfo.CurrentCulture = culture; CultureInfo.CurrentUICulture = uiCulture; }

        const string fixture = "<fixture><Numbers><Entry key='b'><Value>2</Value></Entry><Entry key='a'><Value>1</Value></Entry></Numbers><Text><Entry key='a&lt;&amp;é'><Value>a&lt;&amp;é</Value></Entry><Entry key='nil'><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></Entry><Entry key='empty'><Value/></Entry></Text><Nullable><Entry key='before'><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></Entry><Entry key='middle'><Value>4</Value></Entry><Entry key='after'><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></Entry></Nullable><Leaves xmlns='urn:leaves'><Entry xmlns='' key='leaf'><Value><N>7</N></Value></Entry></Leaves><Nested><Entry key='full'><Value><Entry key='inner'><Value>8</Value></Entry></Value></Entry><Entry key='empty'><Value/></Entry></Nested></fixture>";
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(ImmutableDictionaryInterfaceFixture))!;
        var manual = new XmlTypeInfo<ImmutableDictionaryInterfaceFixture>("fixture", static () => new(), reflection.Properties);
        foreach (var info in new XmlTypeInfo[] { reflection, manual, ImmutableDictionaryInterfaceDefaultContext.Default.ImmutableDictionaryInterfaceFixture, ImmutableDictionaryInterfaceMetadataContext.Default.ImmutableDictionaryInterfaceFixture })
        {
            var options = new XmlSerializerOptions(); options.MakeReadOnly();
            var value = Assert.IsType<ImmutableDictionaryInterfaceFixture>(Serializer.Deserialize(fixture, options, info));
            Fixture(value); Wire(fixture, Serializer.Serialize(value, options, info));
            Fixture(Assert.IsType<ImmutableDictionaryInterfaceFixture>(Serializer.Deserialize(fixture.AsSpan(), options, info)));
            byte[] bytes = Serializer.SerializeToUtf8Bytes(value, options, info); Wire(fixture, Encoding.UTF8.GetString(bytes));
            Fixture(Assert.IsType<ImmutableDictionaryInterfaceFixture>(Serializer.Deserialize(bytes.AsSpan(), options, info)));
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(fixture));
            Fixture(Assert.IsType<ImmutableDictionaryInterfaceFixture>(Serializer.Deserialize(input, options, info))); Assert.True(input.CanRead);
            using var output = new MemoryStream(); Serializer.Serialize(output, value, options, info); Assert.True(output.CanWrite); Wire(fixture, Encoding.UTF8.GetString(output.ToArray()));
        }
        foreach (XmlSerializerContext context in new XmlSerializerContext[] { ImmutableDictionaryInterfaceDefaultContext.Default, ImmutableDictionaryInterfaceMetadataContext.Default })
        {
            Assert.True(context.Options.IsReadOnly); Assert.NotNull(context.GetTypeInfo(typeof(ImmutableDictionaryInterfaceLeaf)));
            var value = Serializer.Deserialize<ImmutableDictionaryInterfaceFixture>(fixture, context)!; Fixture(value); Wire(fixture, Serializer.Serialize(value, context));
            Fixture(Serializer.Deserialize<ImmutableDictionaryInterfaceFixture>(fixture.AsSpan(), context)!);
            var bytes = Serializer.SerializeToUtf8Bytes(value, context); Wire(fixture, Encoding.UTF8.GetString(bytes)); Fixture(Serializer.Deserialize<ImmutableDictionaryInterfaceFixture>(bytes.AsSpan(), context)!);
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(fixture)); Fixture(Serializer.Deserialize<ImmutableDictionaryInterfaceFixture>(input, context)!); Assert.True(input.CanRead);
            using var output = new MemoryStream(); Serializer.Serialize(output, value, context); Assert.True(output.CanWrite); Wire(fixture, Encoding.UTF8.GetString(output.ToArray()));
        }
        Fixture(Serializer.Deserialize<ImmutableDictionaryInterfaceFixture>(fixture)!); Fixture(Serializer.Deserialize<ImmutableDictionaryInterfaceFixture>(fixture.AsSpan())!);
        Fixture(Serializer.Deserialize<ImmutableDictionaryInterfaceFixture>(Encoding.UTF8.GetBytes(fixture).AsSpan())!);
        var frozen = new XmlSerializerOptions(); frozen.MakeReadOnly();
        Fixture(Serializer.Deserialize<ImmutableDictionaryInterfaceFixture>(fixture.AsSpan(), frozen, manual)!);
        Wire(fixture, Serializer.Serialize(Serializer.Deserialize<ImmutableDictionaryInterfaceFixture>(fixture, frozen, manual)!, frozen, manual));
        var typed = Serializer.Deserialize<ImmutableDictionaryInterfaceFixture>(Encoding.UTF8.GetBytes(fixture).AsSpan(), frozen, manual)!;
        Fixture(typed); Wire(fixture, Encoding.UTF8.GetString(Serializer.SerializeToUtf8Bytes(typed, frozen, manual)));
        using (var input = new MemoryStream(Encoding.UTF8.GetBytes(fixture)))
        using (var output = new MemoryStream())
        {
            Fixture(Serializer.Deserialize<ImmutableDictionaryInterfaceFixture>(input, frozen, manual)!); Assert.True(input.CanRead);
            Serializer.Serialize(output, typed, frozen, manual); Assert.True(output.CanWrite); Wire(fixture, Encoding.UTF8.GetString(output.ToArray()));
        }
        Assert.Equal(42, Serializer.Deserialize<ImmutableDictionaryInterfaceRoot>("<Root/>")!.Values!["initial"]);
        foreach (string empty in new[] { "<Values/>", "<Values></Values>" })
            Assert.Same(ImmutableDictionary<string, int>.Empty, Assert.IsType<ImmutableDictionary<string, int>>(Serializer.Deserialize<ImmutableDictionaryInterfaceRoot>("<Root>" + empty + "</Root>")!.Values));
        foreach (string empty in new[] { "<IImmutableDictionary/>", "<IImmutableDictionary></IImmutableDictionary>" })
            Assert.Same(ImmutableDictionary<string, int>.Empty, Assert.IsType<ImmutableDictionary<string, int>>(Serializer.Deserialize<IImmutableDictionary<string, int>>(empty)));
        Assert.Null(Serializer.Deserialize<ImmutableDictionaryInterfaceRoot>($"<Root><Values xmlns:i='{Xsi}' i:nil='true'/></Root>")!.Values);
        Assert.Null(Serializer.Deserialize<IImmutableDictionary<string, int>>($"<IImmutableDictionary xmlns:i='{Xsi}' i:nil='true'/>"));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<IImmutableDictionary<string, int>>($"<IImmutableDictionary xmlns:i='{Xsi}'><Entry key='a'><Value i:nil='true'/></Entry></IImmutableDictionary>"));
        var getter = new GetterOnly();
        var getterInfo = new XmlTypeInfo(typeof(GetterOnly), "GetterOnly", () => getter, new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(GetterOnly))!.Properties);
        Assert.Throws<NotSupportedException>(() => Serializer.Deserialize("<GetterOnly><Values><Entry key='a'><Value>1</Value></Entry></Values></GetterOnly>", frozen, getterInfo));
        Assert.Equal(42, getter.Values["initial"]); Assert.Contains("42", Serializer.Serialize(getter));

        var inspect = typeof(Serializer).Assembly.GetType("System.Text.Xml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
        foreach (var item in new[] { typeof(int), typeof(string), typeof(int?), typeof(ImmutableDictionaryInterfaceLeaf), typeof(IImmutableDictionary<string, int>) })
        {
            var shape = inspect.Invoke(null, [typeof(IImmutableDictionary<,>).MakeGenericType(typeof(string), item)])!;
            Assert.True((bool)shape.GetType().GetProperty("IsDictionary", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(shape)!);
            Assert.Equal(item, shape.GetType().GetProperty("ItemType", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(shape));
            var create = (Func<object>)shape.GetType().GetProperty("Create", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(shape)!;
            var complete = (Func<object, object>)shape.GetType().GetProperty("Complete", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(shape)!;
            var a = create(); var b = create(); Assert.Equal(typeof(Dictionary<,>).MakeGenericType(typeof(string), item), a.GetType()); Assert.NotSame(a, b);
            var comparer = Assert.IsAssignableFrom<IEqualityComparer<string>>(a.GetType().GetProperty("Comparer")!.GetValue(a));
            Assert.False(comparer.Equals("A", "a")); Assert.False(comparer.Equals("é", "e\u0301"));
            Assert.Equal(typeof(ImmutableDictionary<,>).MakeGenericType(typeof(string), item), complete(a).GetType());
        }
        Assert.IsType<NotSupportedException>(Assert.Throws<TargetInvocationException>(() => inspect.Invoke(null, [typeof(IImmutableDictionary<int, int>)])).InnerException);
        // Bounded reuse probe, not a claim about all schedules or deep-freezing collaborators.
        var results = new IImmutableDictionary<string, int>[16];
        Parallel.For(0, results.Length, i => results[i] = Serializer.Deserialize<IImmutableDictionary<string, int>>($"<IImmutableDictionary><Entry key='a'><Value>{i}</Value></Entry></IImmutableDictionary>", frozen)!);
        for (int i = 0; i < results.Length; i++) { Assert.Single(results[i]); Assert.Equal(i, results[i]["a"]); }
        Assert.Equal(results.Length, results.Distinct(ReferenceEqualityComparer.Instance).Count());
    }

    [Fact]
    public void Interface_strict_duplicates_completion_effects_and_inherited_limits_are_bounded()
    {
        // Native equal-key/equal-value coalescing must never weaken the XML duplicate protocol.
        Assert.Single(ImmutableDictionary.CreateRange(new[] { KeyValuePair.Create("a", 1), KeyValuePair.Create("a", 1) }));
        var converter = new IntConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        var assigned = new List<IImmutableDictionary<string, int>>();
        var info = new XmlTypeInfo<ImmutableDictionaryInterfaceRoot>("Root", static () => new(),
            [new XmlPropertyInfo("Values", typeof(IImmutableDictionary<string, int>), o => ((ImmutableDictionaryInterfaceRoot)o).Values, (o, v) => { var values = Assert.IsType<ImmutableDictionary<string, int>>(v); assigned.Add(values); ((ImmutableDictionaryInterfaceRoot)o).Values = values; })]);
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
        var setterFailure = new InvalidOperationException("setter fault"); var setterValues = new List<IImmutableDictionary<string, int>>();
        var failingInfo = new XmlTypeInfo<ImmutableDictionaryInterfaceRoot>("Root", static () => new(),
            [new XmlPropertyInfo("Values", typeof(IImmutableDictionary<string, int>), o => ((ImmutableDictionaryInterfaceRoot)o).Values, (_, v) => { setterValues.Add(Assert.IsType<ImmutableDictionary<string, int>>(v)); throw setterFailure; })]);
        Assert.Same(setterFailure, Assert.Throws<InvalidOperationException>(() => Serializer.Deserialize(prefix + "</Values></Root>", options, failingInfo))); Assert.Equal(1, Assert.Single(setterValues)["a"]);
        var opaque = new WholeConverter(); var opaqueOptions = new XmlSerializerOptions(); opaqueOptions.Converters.Add(opaque);
        Assert.Equal(99, Serializer.Deserialize<IImmutableDictionary<string, int>>("<IImmutableDictionary>opaque</IImmutableDictionary>", opaqueOptions)!["opaque"]);
        Wire("<IImmutableDictionary>opaque</IImmutableDictionary>", Serializer.Serialize<IImmutableDictionary<string, int>>(ImmutableDictionary<string, int>.Empty.Add("a", 1), opaqueOptions));
        Assert.Null(Serializer.Deserialize<IImmutableDictionary<string, int>>($"<IImmutableDictionary xmlns:i='{Xsi}' i:nil='true'/>", opaqueOptions));
        Wire($"<IImmutableDictionary xmlns:i='{Xsi}' i:nil='true'/>", Serializer.Serialize<IImmutableDictionary<string, int>?>(null, opaqueOptions));
        Assert.Equal(1, opaque.Reads); Assert.Equal(1, opaque.Writes);
        var policyConverter = new IntConverter(); var policyOptions = new XmlSerializerOptions { DictionaryKeyPolicy = XmlNamingPolicy.CamelCase }; policyOptions.Converters.Add(policyConverter);
        IImmutableDictionary<string, int> collision = ImmutableDictionary<string, int>.Empty.Add("A", 1).Add("a", 2);
        Assert.Throws<XmlProcessingException>(() => Serializer.Serialize(collision, policyOptions)); Assert.Equal(1, policyConverter.Writes); // no first-key/order promise
        var literal = Serializer.Deserialize<IImmutableDictionary<string, int>>("<IImmutableDictionary><Entry key='A'><Value>1</Value></Entry><Entry key='a'><Value>2</Value></Entry></IImmutableDictionary>", policyOptions)!;
        Assert.Equal(1, literal["A"]); Assert.Equal(2, literal["a"]);

        IImmutableDictionary<string, int> source = ImmutableDictionary<string, int>.Empty.Add("a", 1).Add("b", 2); var original = source;
        var mutation = new IntConverter { OnWrite = () => source = source.Clear().Add("changed", 99) }; var mutationOptions = new XmlSerializerOptions(); mutationOptions.Converters.Add(mutation);
        Wire("<IImmutableDictionary><Entry key='a'><Value>1</Value></Entry><Entry key='b'><Value>2</Value></Entry></IImmutableDictionary>", Serializer.Serialize(source, mutationOptions));
        Numbers(original); Assert.Equal(99, source["changed"]); Assert.Single(source); Assert.Equal(2, mutation.Writes);
        var leaf = new ImmutableDictionaryInterfaceLeaf { N = 1 }; IImmutableDictionary<string, ImmutableDictionaryInterfaceLeaf> leaves = ImmutableDictionary<string, ImmutableDictionaryInterfaceLeaf>.Empty.Add("leaf", leaf);
        var leafOptions = new XmlSerializerOptions(); leafOptions.Converters.Add(new LeafConverter(() => leaf.N = 9));
        Wire("<IImmutableDictionary><Entry key='leaf'><Value><N>9</N></Value></Entry></IImmutableDictionary>", Serializer.Serialize(leaves, leafOptions)); Assert.Same(leaf, leaves["leaf"]); Assert.Equal(9, leaf.N);

        const string wire = "<IImmutableDictionary><Entry key='a'><Value>1</Value></Entry><Entry key='b'><Value>2</Value></Entry></IImmutableDictionary>";
        Numbers(Serializer.Deserialize<IImmutableDictionary<string, int>>(wire, new XmlSerializerOptions { MaxCharactersInDocument = wire.Length })!);
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<IImmutableDictionary<string, int>>(wire, new XmlSerializerOptions { MaxCharactersInDocument = wire.Length - 1 }));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<IImmutableDictionary<string, IImmutableDictionary<string, int>>>("<IImmutableDictionary><Entry key='a'><Value><Entry key='b'><Value>1</Value></Entry></Value></Entry></IImmutableDictionary>", new XmlSerializerOptions { MaxDepth = 3 }));
        foreach (string bad in new[] { "<IImmutableDictionary xmlns='urn:wrong'/>", "<IImmutableDictionary><x:Entry xmlns:x='urn:wrong' key='a'><Value>1</Value></x:Entry></IImmutableDictionary>", "<IImmutableDictionary><Entry key='a'><x:Value xmlns:x='urn:wrong'>1</x:Value></Entry></IImmutableDictionary>", "<IImmutableDictionary><Entry xmlns:x='urn:wrong' x:key='a'><Value>1</Value></Entry></IImmutableDictionary>", "<IImmutableDictionary bad='1'/>", "<IImmutableDictionary><Entry key='a'><Value>&#0;</Value></Entry></IImmutableDictionary>", "<IImmutableDictionary><Entry key='a'><Value>1</Value></Entry>" })
        {
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(bad));
            Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<IImmutableDictionary<string, int>>(input, new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow })); Assert.True(input.CanRead);
        }
        const string dtd = "<!DOCTYPE IImmutableDictionary [<!ENTITY e '1'>]><IImmutableDictionary><Entry key='a'><Value>&e;</Value></Entry></IImmutableDictionary>";
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<IImmutableDictionary<string, int>>(dtd));
        Assert.Equal(1, Serializer.Deserialize<IImmutableDictionary<string, int>>(dtd, new XmlSerializerOptions { AllowDtd = true })!["a"]);
        foreach (string external in new[] { "<!DOCTYPE IImmutableDictionary SYSTEM 'urn:blocked'><IImmutableDictionary/>", "<!DOCTYPE IImmutableDictionary [<!ENTITY e SYSTEM 'urn:blocked'>]><IImmutableDictionary><Entry key='a'><Value>&e;</Value></Entry></IImmutableDictionary>" })
            Assert.Contains("External XML entities and DTDs are not permitted.", Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<IImmutableDictionary<string, int>>(external, new XmlSerializerOptions { AllowDtd = true })).ToString());
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<IImmutableDictionary<string, string>>("<!DOCTYPE IImmutableDictionary [<!ENTITY e 'abc'>]><IImmutableDictionary><Entry key='a'><Value>&e;</Value></Entry></IImmutableDictionary>", new XmlSerializerOptions { AllowDtd = true, MaxCharactersFromEntities = 2 }));
    }

    [Fact]
    public void Supplied_interface_writes_retain_IDictionary_bridge_and_failure_policy()
    {
        var genericOnly = new ProbeMap(); var options = new XmlSerializerOptions(); using var rejected = new MemoryStream();
        Assert.Same(genericOnly.Primary, Assert.Throws<InvalidOperationException>(() => Serializer.Serialize<IImmutableDictionary<string, int>>(rejected, genericOnly, options)));
        Assert.True(rejected.CanWrite); Assert.True(options.IsReadOnly); Assert.Equal(1, genericOnly.Acquires);
        var supplied = new BridgeMap(); using var output = new MemoryStream();
        Serializer.Serialize<IImmutableDictionary<string, int>>(output, supplied); Assert.True(output.CanWrite);
        var wire = XElement.Parse(Encoding.UTF8.GetString(output.ToArray())); Assert.Equal(XName.Get("IImmutableDictionary"), wire.Name);
        Assert.Equal(new[] { "b", "a" }, wire.Elements("Entry").Select(e => (string)e.Attribute("key")!));
        Assert.Equal(new[] { 2, 1 }, wire.Elements("Entry").Select(e => (int)e.Element("Value")!));
        Assert.Equal((1, 3, 2, 1), (supplied.Acquires, supplied.Moves, supplied.Currents, supplied.Disposes));
        var acquisition = new BridgeMap { FailAcquire = true };
        Assert.Same(acquisition.Primary, Assert.Throws<InvalidOperationException>(() => Serializer.Serialize<IImmutableDictionary<string, int>>(acquisition))); Assert.Equal(0, acquisition.Disposes);
        foreach (bool current in new[] { false, true })
        {
            var failed = new BridgeMap { FailCurrent = current, FailMove = !current }; using var sink = new MemoryStream(); var opts = new XmlSerializerOptions();
            Assert.Same(failed.Primary, Assert.Throws<InvalidOperationException>(() => Serializer.Serialize<IImmutableDictionary<string, int>>(sink, failed, opts)));
            Assert.True(sink.CanWrite); Assert.True(opts.IsReadOnly); Assert.Equal(1, failed.Disposes);
        }
        foreach (bool primary in new[] { false, true })
        {
            var failed = new BridgeMap { FailCurrent = primary, FailDispose = true };
            // Existing foreach finally can mask Current's failure, distinct from facade-created writer cleanup.
            Assert.Same(failed.Cleanup, Assert.Throws<IOException>(() => Serializer.Serialize<IImmutableDictionary<string, int>>(failed))); Assert.Equal(1, failed.Disposes);
        }
        var childFault = new IOException("child"); var child = new IntConverter { OnWrite = () => throw childFault }; var childOptions = new XmlSerializerOptions(); childOptions.Converters.Add(child); var childMap = new BridgeMap();
        Assert.Same(childFault, Assert.Throws<IOException>(() => Serializer.Serialize<IImmutableDictionary<string, int>>(childMap, childOptions))); Assert.Equal(1, childMap.Disposes);
        IImmutableDictionary<string, int> sorted = ImmutableSortedDictionary<string, int>.Empty.WithComparers(Comparer<string>.Create((a, b) => StringComparer.Ordinal.Compare(b, a))).Add("a", 1).Add("b", 2);
        string sortedWire = Serializer.Serialize(sorted); Assert.Equal(new[] { "b", "a" }, XElement.Parse(sortedWire).Elements().Select(e => (string)e.Attribute("key")!)); Numbers(Serializer.Deserialize<IImmutableDictionary<string, int>>(sortedWire)!);
        var resolver = new RejectResolver(); var builtins = new XmlSerializerOptions { TypeInfoResolver = resolver }; var concreteOnly = new ConcreteConverter(); builtins.Converters.Add(concreteOnly);
        Numbers(Serializer.Deserialize<IImmutableDictionary<string, int>>(sortedWire, builtins)!); Wire(sortedWire, Serializer.Serialize(sorted, builtins));
        Assert.Null(Serializer.Deserialize<IImmutableDictionary<string, int>>($"<IImmutableDictionary xmlns:i='{Xsi}' i:nil='true'/>", builtins)); Assert.Equal(0, resolver.Calls); Assert.Equal(0, concreteOnly.Calls);
        foreach (string empty in new[] { "<IImmutableDictionary/>", $"<IImmutableDictionary xmlns:i='{Xsi}' i:nil='true'/>" }) Assert.Throws<NotSupportedException>(() => Serializer.Deserialize<IImmutableDictionary<int, int>>(empty));
        Assert.Equal(3, Serializer.Deserialize<IImmutableDictionary<string, int>>("<IImmutableDictionary><Entry key=''><Value>3</Value></Entry></IImmutableDictionary>")![""]);
        IImmutableDictionary<string, string> insensitive = ImmutableDictionary.Create<string, string>(StringComparer.OrdinalIgnoreCase, StringComparer.OrdinalIgnoreCase).Add("A", "VALUE");
        var copied = Assert.IsType<ImmutableDictionary<string, string>>(Serializer.Deserialize<IImmutableDictionary<string, string>>(Serializer.Serialize(insensitive)));
        Assert.Same(EqualityComparer<string>.Default, copied.ValueComparer); Assert.Same(insensitive, insensitive.Add("A", "value")); Assert.Throws<ArgumentException>(() => copied.Add("A", "value"));
        var map = Serializer.Deserialize<IImmutableDictionary<string, int>>(sortedWire)!; Assert.Equal(9, map.SetItem("a", 9)["a"]); Assert.Equal(1, map["a"]);
        var shape = typeof(Serializer).Assembly.GetType("System.Text.Xml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [typeof(IImmutableDictionary<string, int>)])!;
        var complete = (Func<object, object>)shape.GetType().GetProperty("Complete", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(shape)!;
        var fault = new IOException("private factory enumeration"); Assert.Same(fault, Assert.Throws<IOException>(() => complete(new ThrowingPairs(fault)))); // private backend, not public staging
        var stage = new Dictionary<string, int> { ["a"] = 1 }; var finished = Assert.IsType<ImmutableDictionary<string, int>>(complete(stage)); stage["a"] = 9; Assert.Equal(1, finished["a"]);
    }

    private class ProbeMap : IImmutableDictionary<string, int>
    {
        internal int Acquires, Moves, Currents, Disposes;
        internal bool FailAcquire, FailMove, FailCurrent, FailDispose;
        internal readonly InvalidOperationException Primary = new("dictionary enumeration"); internal readonly IOException Cleanup = new("dictionary dispose");
        public int Count => throw new NotSupportedException(); public int this[string key] => throw new NotSupportedException();
        public IEnumerable<string> Keys => throw new NotSupportedException(); public IEnumerable<int> Values => throw new NotSupportedException();
        public bool ContainsKey(string key) => throw new NotSupportedException(); public bool TryGetValue(string key, out int value) => throw new NotSupportedException();
        public bool TryGetKey(string key, out string actualKey) => throw new NotSupportedException(); public bool Contains(KeyValuePair<string, int> pair) => throw new NotSupportedException();
        public IImmutableDictionary<string, int> Add(string key, int value) => throw new NotSupportedException(); public IImmutableDictionary<string, int> AddRange(IEnumerable<KeyValuePair<string, int>> pairs) => throw new NotSupportedException();
        public IImmutableDictionary<string, int> SetItem(string key, int value) => throw new NotSupportedException(); public IImmutableDictionary<string, int> SetItems(IEnumerable<KeyValuePair<string, int>> items) => throw new NotSupportedException();
        public IImmutableDictionary<string, int> Clear() => throw new NotSupportedException(); public IImmutableDictionary<string, int> Remove(string key) => throw new NotSupportedException(); public IImmutableDictionary<string, int> RemoveRange(IEnumerable<string> keys) => throw new NotSupportedException();
        public IEnumerator<KeyValuePair<string, int>> GetEnumerator() { Acquires++; throw Primary; }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
    private sealed class BridgeMap : ProbeMap, IDictionary
    {
        object? IDictionary.this[object key] { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        ICollection IDictionary.Keys => throw new NotSupportedException(); ICollection IDictionary.Values => throw new NotSupportedException();
        bool IDictionary.IsReadOnly => throw new NotSupportedException(); bool IDictionary.IsFixedSize => throw new NotSupportedException();
        bool ICollection.IsSynchronized => throw new NotSupportedException(); object ICollection.SyncRoot => throw new NotSupportedException();
        void ICollection.CopyTo(Array array, int index) => throw new NotSupportedException(); bool IDictionary.Contains(object key) => throw new NotSupportedException();
        void IDictionary.Add(object key, object? value) => throw new NotSupportedException(); void IDictionary.Clear() => throw new NotSupportedException(); void IDictionary.Remove(object key) => throw new NotSupportedException();
        IDictionaryEnumerator IDictionary.GetEnumerator() { Acquires++; if (FailAcquire) throw Primary; return new Entries(this); }
        private sealed class Entries(BridgeMap owner) : IDictionaryEnumerator, IDisposable
        {
            private int index = -1;
            public bool MoveNext() { owner.Moves++; if (owner.FailMove && owner.Moves == 2) throw owner.Primary; return ++index < 2; }
            public object Current { get { owner.Currents++; if (owner.FailCurrent && index == 1) throw owner.Primary; return index == 0 ? new DictionaryEntry("b", 2) : new DictionaryEntry("a", 1); } }
            public DictionaryEntry Entry => throw new NotSupportedException(); public object Key => throw new NotSupportedException(); public object? Value => throw new NotSupportedException();
            public void Reset() => throw new NotSupportedException(); public void Dispose() { owner.Disposes++; if (owner.FailDispose) throw owner.Cleanup; }
        }
    }
    private sealed class RejectResolver : IXmlTypeInfoResolver { internal int Calls; public XmlTypeInfo? GetTypeInfo(Type type) { Calls++; throw new NotSupportedException(); } }
    private sealed class ConcreteConverter : XmlConverter<ImmutableDictionary<string, int>>
    {
        internal int Calls;
        public override ImmutableDictionary<string, int> Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { Calls++; throw new NotSupportedException(); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, ImmutableDictionary<string, int> value, XmlSerializerOptions options) { Calls++; throw new NotSupportedException(); }
    }
    private sealed class ThrowingPairs(IOException failure) : IEnumerable<KeyValuePair<string, int>>
    {
        public IEnumerator<KeyValuePair<string, int>> GetEnumerator() => throw failure; IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static void Numbers(IImmutableDictionary<string, int> value)
    {
        Assert.IsType<ImmutableDictionary<string, int>>(value); Assert.Equal(new[] { "a", "b" }, value.Keys.Order(StringComparer.Ordinal), StringComparer.Ordinal); Assert.Equal(1, value["a"]); Assert.Equal(2, value["b"]);
    }
    private static void Fixture(ImmutableDictionaryInterfaceFixture value)
    {
        Numbers(value.Numbers); Assert.IsType<ImmutableDictionary<string, string?>>(value.Text); Assert.Equal(3, value.Text.Count); Assert.Equal("a<&é", value.Text["a<&é"]); Assert.Null(value.Text["nil"]); Assert.Equal("", value.Text["empty"]);
        Assert.IsType<ImmutableDictionary<string, int?>>(value.Nullable); Assert.Equal(3, value.Nullable.Count); Assert.Null(value.Nullable["before"]); Assert.Equal(4, value.Nullable["middle"]); Assert.Null(value.Nullable["after"]);
        Assert.IsType<ImmutableDictionary<string, ImmutableDictionaryInterfaceLeaf>>(value.Leaves); Assert.Single(value.Leaves); Assert.Equal(7, value.Leaves["leaf"].N);
        Assert.IsType<ImmutableDictionary<string, IImmutableDictionary<string, int>>>(value.Nested); Assert.Equal(2, value.Nested.Count); Assert.Single(value.Nested["full"]); Assert.Equal(8, value.Nested["full"]["inner"]); Assert.Empty(value.Nested["empty"]);
    }
    // Element-only fixtures, not mixed-content C14N. Only known dictionary hosts permit unordered Entry siblings.
    private static void Wire(string expected, string actual) => Element(XElement.Parse(expected), XElement.Parse(actual));
    private static void Element(XElement expected, XElement actual)
    {
        Assert.Equal(expected.Name, actual.Name);
        Assert.Equal(expected.Attributes().Where(a => !a.IsNamespaceDeclaration).OrderBy(a => a.Name.ToString(), StringComparer.Ordinal).Select(a => (a.Name, a.Value)), actual.Attributes().Where(a => !a.IsNamespaceDeclaration).OrderBy(a => a.Name.ToString(), StringComparer.Ordinal).Select(a => (a.Name, a.Value)));
        var children = expected.Elements().ToArray(); var other = actual.Elements().ToArray(); Assert.Equal(children.Length, other.Length);
        if (children.Length == 0) Assert.Equal(expected.Value, actual.Value);
        bool dictionary = expected.Name == XName.Get("IImmutableDictionary") || expected.Name == XName.Get("Values") || expected.Name == XName.Get("Numbers") || expected.Name == XName.Get("Text") || expected.Name == XName.Get("Nullable") || expected.Name == XName.Get("Leaves", "urn:leaves") || expected.Name == XName.Get("Nested") || (expected.Name == XName.Get("Value") && expected.Parent?.Parent?.Name == XName.Get("Nested"));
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
    public sealed class GetterOnly { public IImmutableDictionary<string, int> Values { get; } = ImmutableDictionary<string, int>.Empty.Add("initial", 42); }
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
    private sealed class WholeConverter : XmlConverter<IImmutableDictionary<string, int>>
    {
        internal int Reads, Writes;
        public override IImmutableDictionary<string, int> Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; Assert.Equal("opaque", reader.ReadElementContentAsString()); return ImmutableDictionary<string, int>.Empty.Add("opaque", 99); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, IImmutableDictionary<string, int> value, XmlSerializerOptions options) { Writes++; writer.WriteString("opaque"); }
    }
    private sealed class LeafConverter(Action mutate) : XmlConverter<ImmutableDictionaryInterfaceLeaf>
    {
        public override ImmutableDictionaryInterfaceLeaf Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) => throw new NotSupportedException();
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, ImmutableDictionaryInterfaceLeaf value, XmlSerializerOptions options) { mutate(); writer.WriteElementString("N", XmlConvert.ToString(value.N)); }
    }
}

[XmlRoot("Root")]
public sealed class ImmutableDictionaryInterfaceRoot { public IImmutableDictionary<string, int>? Values { get; set; } = ImmutableDictionary<string, int>.Empty.Add("initial", 42); }
public sealed class ImmutableDictionaryInterfaceLeaf { public int N { get; set; } }
[XmlRoot("fixture")]
public sealed class ImmutableDictionaryInterfaceFixture
{
    public IImmutableDictionary<string, int> Numbers { get; set; } = ImmutableDictionary<string, int>.Empty;
    public IImmutableDictionary<string, string?> Text { get; set; } = ImmutableDictionary<string, string?>.Empty;
    public IImmutableDictionary<string, int?> Nullable { get; set; } = ImmutableDictionary<string, int?>.Empty;
    [XmlElement("Leaves", Namespace = "urn:leaves")] public IImmutableDictionary<string, ImmutableDictionaryInterfaceLeaf> Leaves { get; set; } = ImmutableDictionary<string, ImmutableDictionaryInterfaceLeaf>.Empty;
    public IImmutableDictionary<string, IImmutableDictionary<string, int>> Nested { get; set; } = ImmutableDictionary<string, IImmutableDictionary<string, int>>.Empty;
}
[XmlSerializable(typeof(ImmutableDictionaryInterfaceFixture))]
public partial class ImmutableDictionaryInterfaceDefaultContext : XmlSerializerContext { }
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(ImmutableDictionaryInterfaceFixture))]
public partial class ImmutableDictionaryInterfaceMetadataContext : XmlSerializerContext { }
