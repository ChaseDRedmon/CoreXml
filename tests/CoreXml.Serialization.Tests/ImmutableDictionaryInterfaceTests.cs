#pragma warning disable MA0002, MA0024 // Tests explicitly verify native BCL default comparer semantics.
using System.Collections;
using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using System.Xml.Linq;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class ImmutableDictionaryInterfaceTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";

    [Test]
    public void Exact_interface_values_use_native_maps_across_metadata_and_transports()
    {
        const string xml = "<Root><Values><Entry key='b'><Value>2</Value></Entry><Entry key='a'><Value>1</Value></Entry></Values></Root>";
        var first = Serializer.Deserialize<ImmutableDictionaryInterfaceRoot>(xml)!;
        Numbers(first.Values!);
        var second = Serializer.Deserialize<ImmutableDictionaryInterfaceRoot>(xml)!;
        Numbers(second.Values!); second.Values.ShouldNotBeSameAs(first.Values);
        const string rootXml = "<IImmutableDictionary><Entry key='b'><Value>2</Value></Entry><Entry key='a'><Value>1</Value></Entry></IImmutableDictionary>";
        Numbers(Serializer.Deserialize<IImmutableDictionary<string, int>>(rootXml)!);
        Numbers(Serializer.Deserialize(rootXml, typeof(IImmutableDictionary<string, int>)).ShouldBeOfType<ImmutableDictionary<string, int>>());
        Wire(rootXml, Serializer.Serialize(first.Values)); Wire(rootXml, Serializer.Serialize(first.Values, typeof(IImmutableDictionary<string, int>)));
        var dictionary = (IDictionary)first.Values!;
        dictionary.IsReadOnly.ShouldBeTrue(); dictionary.IsFixedSize.ShouldBeTrue();
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => dictionary.Add("c", 3));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => dictionary["a"] = 9);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => dictionary.Clear());
        var added = first.Values!.Add("c", 3); added.ShouldNotBeSameAs(first.Values); added["c"].ShouldBe(3); Numbers(first.Values);

        // Source comparers are not wire metadata; default equality is ordinal, not culture collation.
        var culture = CultureInfo.CurrentCulture; var uiCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US"); CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            var insensitive = ImmutableDictionary.Create<string, int>(StringComparer.OrdinalIgnoreCase).Add("A", 1);
            var copied = Serializer.Deserialize<IImmutableDictionary<string, int>>(Serializer.Serialize<IImmutableDictionary<string, int>>(insensitive)).ShouldBeOfType<ImmutableDictionary<string, int>>();
            copied.ContainsKey("a").ShouldBeFalse(); copied.Add("a", 2).Count.ShouldBe(2); copied.KeyComparer.ShouldBeSameAs(EqualityComparer<string>.Default);
            var distinct = Serializer.Deserialize<IImmutableDictionary<string, int>>("<IImmutableDictionary><Entry key='A'><Value>1</Value></Entry><Entry key='a'><Value>2</Value></Entry><Entry key='é'><Value>3</Value></Entry><Entry key='é'><Value>4</Value></Entry></IImmutableDictionary>")!;
            distinct.Count.ShouldBe(4); distinct["A"].ShouldBe(1); distinct["a"].ShouldBe(2); distinct["é"].ShouldBe(3); distinct["e\u0301"].ShouldBe(4);
        }
        finally { CultureInfo.CurrentCulture = culture; CultureInfo.CurrentUICulture = uiCulture; }

        const string fixture = "<fixture><Numbers><Entry key='b'><Value>2</Value></Entry><Entry key='a'><Value>1</Value></Entry></Numbers><Text><Entry key='a&lt;&amp;é'><Value>a&lt;&amp;é</Value></Entry><Entry key='nil'><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></Entry><Entry key='empty'><Value/></Entry></Text><Nullable><Entry key='before'><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></Entry><Entry key='middle'><Value>4</Value></Entry><Entry key='after'><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></Entry></Nullable><Leaves xmlns='urn:leaves'><Entry xmlns='' key='leaf'><Value><N>7</N></Value></Entry></Leaves><Nested><Entry key='full'><Value><Entry key='inner'><Value>8</Value></Entry></Value></Entry><Entry key='empty'><Value/></Entry></Nested></fixture>";
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(ImmutableDictionaryInterfaceFixture))!;
        var manual = new XmlTypeInfo<ImmutableDictionaryInterfaceFixture>("fixture", static () => new(), reflection.Properties);
        foreach (var info in new XmlTypeInfo[] { reflection, manual, ImmutableDictionaryInterfaceDefaultContext.Default.ImmutableDictionaryInterfaceFixture, ImmutableDictionaryInterfaceMetadataContext.Default.ImmutableDictionaryInterfaceFixture })
        {
            var options = new XmlSerializerOptions(); options.MakeReadOnly();
            var value = Serializer.Deserialize(fixture, options, info).ShouldBeOfType<ImmutableDictionaryInterfaceFixture>();
            Fixture(value); Wire(fixture, Serializer.Serialize(value, options, info));
            Fixture(Serializer.Deserialize(fixture.AsSpan(), options, info).ShouldBeOfType<ImmutableDictionaryInterfaceFixture>());
            byte[] bytes = Serializer.SerializeToUtf8Bytes(value, options, info); Wire(fixture, Encoding.UTF8.GetString(bytes));
            Fixture(Serializer.Deserialize(bytes.AsSpan(), options, info).ShouldBeOfType<ImmutableDictionaryInterfaceFixture>());
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(fixture));
            Fixture(Serializer.Deserialize(input, options, info).ShouldBeOfType<ImmutableDictionaryInterfaceFixture>()); input.CanRead.ShouldBeTrue();
            using var output = new MemoryStream(); Serializer.Serialize(output, value, options, info); output.CanWrite.ShouldBeTrue(); Wire(fixture, Encoding.UTF8.GetString(output.ToArray()));
        }
        foreach (XmlSerializerContext context in new XmlSerializerContext[] { ImmutableDictionaryInterfaceDefaultContext.Default, ImmutableDictionaryInterfaceMetadataContext.Default })
        {
            context.Options.IsReadOnly.ShouldBeTrue(); context.GetTypeInfo(typeof(ImmutableDictionaryInterfaceLeaf)).ShouldNotBeNull();
            var value = Serializer.Deserialize<ImmutableDictionaryInterfaceFixture>(fixture, context)!; Fixture(value); Wire(fixture, Serializer.Serialize(value, context));
            Fixture(Serializer.Deserialize<ImmutableDictionaryInterfaceFixture>(fixture.AsSpan(), context)!);
            var bytes = Serializer.SerializeToUtf8Bytes(value, context); Wire(fixture, Encoding.UTF8.GetString(bytes)); Fixture(Serializer.Deserialize<ImmutableDictionaryInterfaceFixture>(bytes.AsSpan(), context)!);
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(fixture)); Fixture(Serializer.Deserialize<ImmutableDictionaryInterfaceFixture>(input, context)!); input.CanRead.ShouldBeTrue();
            using var output = new MemoryStream(); Serializer.Serialize(output, value, context); output.CanWrite.ShouldBeTrue(); Wire(fixture, Encoding.UTF8.GetString(output.ToArray()));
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
            Fixture(Serializer.Deserialize<ImmutableDictionaryInterfaceFixture>(input, frozen, manual)!); input.CanRead.ShouldBeTrue();
            Serializer.Serialize(output, typed, frozen, manual); output.CanWrite.ShouldBeTrue(); Wire(fixture, Encoding.UTF8.GetString(output.ToArray()));
        }
        Serializer.Deserialize<ImmutableDictionaryInterfaceRoot>("<Root/>")!.Values!["initial"].ShouldBe(42);
        foreach (string empty in new[] { "<Values/>", "<Values></Values>" })
            Serializer.Deserialize<ImmutableDictionaryInterfaceRoot>("<Root>" + empty + "</Root>")!.Values.ShouldBeOfType<ImmutableDictionary<string, int>>().ShouldBeSameAs(ImmutableDictionary<string, int>.Empty);
        foreach (string empty in new[] { "<IImmutableDictionary/>", "<IImmutableDictionary></IImmutableDictionary>" })
            Serializer.Deserialize<IImmutableDictionary<string, int>>(empty).ShouldBeOfType<ImmutableDictionary<string, int>>().ShouldBeSameAs(ImmutableDictionary<string, int>.Empty);
        Serializer.Deserialize<ImmutableDictionaryInterfaceRoot>($"<Root><Values xmlns:i='{Xsi}' i:nil='true'/></Root>")!.Values.ShouldBeNull();
        Serializer.Deserialize<IImmutableDictionary<string, int>>($"<IImmutableDictionary xmlns:i='{Xsi}' i:nil='true'/>").ShouldBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<IImmutableDictionary<string, int>>($"<IImmutableDictionary xmlns:i='{Xsi}'><Entry key='a'><Value i:nil='true'/></Entry></IImmutableDictionary>"));
        var getter = new GetterOnly();
        var getterInfo = new XmlTypeInfo(typeof(GetterOnly), "GetterOnly", () => getter, new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(GetterOnly))!.Properties);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Deserialize("<GetterOnly><Values><Entry key='a'><Value>1</Value></Entry></Values></GetterOnly>", frozen, getterInfo));
        getter.Values["initial"].ShouldBe(42); Serializer.Serialize(getter).ShouldContain("42",Shouldly.Case.Sensitive);

        var inspect = typeof(Serializer).Assembly.GetType("CoreXml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
        foreach (var item in new[] { typeof(int), typeof(string), typeof(int?), typeof(ImmutableDictionaryInterfaceLeaf), typeof(IImmutableDictionary<string, int>) })
        {
            var shape = inspect.Invoke(null, [typeof(IImmutableDictionary<,>).MakeGenericType(typeof(string), item)])!;
            ((bool)shape.GetType().GetProperty("IsDictionary", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(shape)!).ShouldBeTrue();
            shape.GetType().GetProperty("ItemType", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(shape).ShouldBe(item);
            var create = (Func<object>)shape.GetType().GetProperty("Create", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(shape)!;
            var complete = (Func<object, object>)shape.GetType().GetProperty("Complete", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(shape)!;
            var a = create(); var b = create(); a.GetType().ShouldBe(typeof(Dictionary<,>).MakeGenericType(typeof(string), item)); b.ShouldNotBeSameAs(a);
            var comparer = a.GetType().GetProperty("Comparer")!.GetValue(a).ShouldBeAssignableTo<IEqualityComparer<string>>()!;
            comparer.Equals("A", "a").ShouldBeFalse(); comparer.Equals("é", "e\u0301").ShouldBeFalse();
            complete(a).GetType().ShouldBe(typeof(ImmutableDictionary<,>).MakeGenericType(typeof(string), item));
        }
        ShouldlyTestExtensions.ShouldThrowExact<TargetInvocationException>(() => inspect.Invoke(null, [typeof(IImmutableDictionary<int, int>)])).InnerException.ShouldBeOfType<NotSupportedException>();
        // Bounded reuse probe, not a claim about all schedules or deep-freezing collaborators.
        var results = new IImmutableDictionary<string, int>[16];
        Parallel.For(0, results.Length, i => results[i] = Serializer.Deserialize<IImmutableDictionary<string, int>>($"<IImmutableDictionary><Entry key='a'><Value>{i}</Value></Entry></IImmutableDictionary>", frozen)!);
        for (int i = 0; i < results.Length; i++) { results[i].ShouldHaveSingleItem(); results[i]["a"].ShouldBe(i); }
        results.Distinct(ReferenceEqualityComparer.Instance).Count().ShouldBe(results.Length);
    }

    [Test]
    public void Interface_strict_duplicates_completion_effects_and_inherited_limits_are_bounded()
    {
        // Native equal-key/equal-value coalescing must never weaken the XML duplicate protocol.
        ImmutableDictionary.CreateRange(new[] { KeyValuePair.Create("a", 1), KeyValuePair.Create("a", 1) }).ShouldHaveSingleItem();
        var converter = new IntConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        var assigned = new List<IImmutableDictionary<string, int>>();
        var info = new XmlTypeInfo<ImmutableDictionaryInterfaceRoot>("Root", static () => new(),
            [new XmlPropertyInfo("Values", typeof(IImmutableDictionary<string, int>), o => ((ImmutableDictionaryInterfaceRoot)o).Values, (o, v) => { var values = v.ShouldBeOfType<ImmutableDictionary<string, int>>(); assigned.Add(values); ((ImmutableDictionaryInterfaceRoot)o).Values = values; })]);
        const string prefix = "<Root><Values><Entry key='a'><Value>1</Value></Entry>";
        foreach (string duplicate in new[] { "1", "2", "bad", "<broken/>" })
        {
            converter.Reads = 0; assigned.Clear();
            var error = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize(prefix + "<Entry key='a'><Value>" + duplicate + "</Value></Entry></Values></Root>", options, info));
            error.Message.ShouldContain("Duplicate dictionary key",Shouldly.Case.Sensitive); converter.Reads.ShouldBe(1); assigned.ShouldBeEmpty();
        }
        converter.Reads = 0;
        var good = Serializer.Deserialize(prefix + "<Entry key='b'><Value>2</Value></Entry></Values></Root>", options, info)!;
        Numbers(good.Values!); converter.Reads.ShouldBe(2); Numbers(assigned.ShouldHaveSingleItem());
        assigned.Clear(); converter.Reads = 0; converter.FailAt = 2;
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Serializer.Deserialize(prefix + "<Entry key='b'><Value>2</Value></Entry></Values></Root>", options, info)).ShouldBeSameAs(converter.Failure);
        converter.Reads.ShouldBe(2); assigned.ShouldBeEmpty(); converter.FailAt = 0;
        foreach (string suffix in new[] { "<Entry key='b'><Value>bad</Value></Entry></Values></Root>", "<Entry key='b'><Value>2", "<Entry key='b'><Value>2</Value><Value>3</Value></Entry></Values></Root>", "<Entry key='b'><Value>2</Value></Wrong></Values></Root>", "<Entry key='b'><Value>2</Value></Entry>", "</Wrong></Root>" })
        {
            converter.Reads = 0; assigned.Clear();
            // Subtree typed reads delegate integer conversion to the owned candidate reader.
            if (suffix.Contains("bad", StringComparison.Ordinal))
                ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize(prefix + suffix, options, info)).InnerException.ShouldBeOfType<FormatException>();
            else
                ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize(prefix + suffix, options, info));
            assigned.ShouldBeEmpty();
            converter.Reads.ShouldBe(suffix.StartsWith("<Entry", StringComparison.Ordinal) ? 2 : 1);
        }
        var partial = new PartialIntConverter(); var partialOptions = new XmlSerializerOptions(); partialOptions.Converters.Add(partial);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize(prefix + "</Values></Root>", partialOptions, info)); partial.Reads.ShouldBe(1); assigned.ShouldBeEmpty();
        // Collection-local staging is not document rollback: completed child assignment can survive later faults.
        foreach (string suffix in new[] { "<Later>", "</Root><extra/>", "</Root><" })
        {
            assigned.Clear(); converter.Reads = 0;
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize(prefix + "</Values>" + suffix, options, info));
            assigned.ShouldHaveSingleItem()["a"].ShouldBe(1); converter.Reads.ShouldBe(1);
        }
        var setterFailure = new InvalidOperationException("setter fault"); var setterValues = new List<IImmutableDictionary<string, int>>();
        var failingInfo = new XmlTypeInfo<ImmutableDictionaryInterfaceRoot>("Root", static () => new(),
            [new XmlPropertyInfo("Values", typeof(IImmutableDictionary<string, int>), o => ((ImmutableDictionaryInterfaceRoot)o).Values, (_, v) => { setterValues.Add(v.ShouldBeOfType<ImmutableDictionary<string, int>>()); throw setterFailure; })]);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Serializer.Deserialize(prefix + "</Values></Root>", options, failingInfo)).ShouldBeSameAs(setterFailure); setterValues.ShouldHaveSingleItem()["a"].ShouldBe(1);
        var opaque = new WholeConverter(); var opaqueOptions = new XmlSerializerOptions(); opaqueOptions.Converters.Add(opaque);
        Serializer.Deserialize<IImmutableDictionary<string, int>>("<IImmutableDictionary>opaque</IImmutableDictionary>", opaqueOptions)!["opaque"].ShouldBe(99);
        Wire("<IImmutableDictionary>opaque</IImmutableDictionary>", Serializer.Serialize<IImmutableDictionary<string, int>>(ImmutableDictionary<string, int>.Empty.Add("a", 1), opaqueOptions));
        Serializer.Deserialize<IImmutableDictionary<string, int>>($"<IImmutableDictionary xmlns:i='{Xsi}' i:nil='true'/>", opaqueOptions).ShouldBeNull();
        Wire($"<IImmutableDictionary xmlns:i='{Xsi}' i:nil='true'/>", Serializer.Serialize<IImmutableDictionary<string, int>?>(null, opaqueOptions));
        opaque.Reads.ShouldBe(1); opaque.Writes.ShouldBe(1);
        var policyConverter = new IntConverter(); var policyOptions = new XmlSerializerOptions { DictionaryKeyPolicy = XmlNamingPolicy.CamelCase }; policyOptions.Converters.Add(policyConverter);
        IImmutableDictionary<string, int> collision = ImmutableDictionary<string, int>.Empty.Add("A", 1).Add("a", 2);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Serialize(collision, policyOptions)); policyConverter.Writes.ShouldBe(1); // no first-key/order promise
        var literal = Serializer.Deserialize<IImmutableDictionary<string, int>>("<IImmutableDictionary><Entry key='A'><Value>1</Value></Entry><Entry key='a'><Value>2</Value></Entry></IImmutableDictionary>", policyOptions)!;
        literal["A"].ShouldBe(1); literal["a"].ShouldBe(2);

        IImmutableDictionary<string, int> source = ImmutableDictionary<string, int>.Empty.Add("a", 1).Add("b", 2); var original = source;
        var mutation = new IntConverter { OnWrite = () => source = source.Clear().Add("changed", 99) }; var mutationOptions = new XmlSerializerOptions(); mutationOptions.Converters.Add(mutation);
        Wire("<IImmutableDictionary><Entry key='a'><Value>1</Value></Entry><Entry key='b'><Value>2</Value></Entry></IImmutableDictionary>", Serializer.Serialize(source, mutationOptions));
        Numbers(original); source["changed"].ShouldBe(99); source.ShouldHaveSingleItem(); mutation.Writes.ShouldBe(2);
        var leaf = new ImmutableDictionaryInterfaceLeaf { N = 1 }; IImmutableDictionary<string, ImmutableDictionaryInterfaceLeaf> leaves = ImmutableDictionary<string, ImmutableDictionaryInterfaceLeaf>.Empty.Add("leaf", leaf);
        var leafOptions = new XmlSerializerOptions(); leafOptions.Converters.Add(new LeafConverter(() => leaf.N = 9));
        Wire("<IImmutableDictionary><Entry key='leaf'><Value><N>9</N></Value></Entry></IImmutableDictionary>", Serializer.Serialize(leaves, leafOptions)); leaves["leaf"].ShouldBeSameAs(leaf); leaf.N.ShouldBe(9);

        const string wire = "<IImmutableDictionary><Entry key='a'><Value>1</Value></Entry><Entry key='b'><Value>2</Value></Entry></IImmutableDictionary>";
        Numbers(Serializer.Deserialize<IImmutableDictionary<string, int>>(wire, new XmlSerializerOptions { MaxCharactersInDocument = wire.Length })!);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<IImmutableDictionary<string, int>>(wire, new XmlSerializerOptions { MaxCharactersInDocument = wire.Length - 1 }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<IImmutableDictionary<string, IImmutableDictionary<string, int>>>("<IImmutableDictionary><Entry key='a'><Value><Entry key='b'><Value>1</Value></Entry></Value></Entry></IImmutableDictionary>", new XmlSerializerOptions { MaxDepth = 3 }));
        foreach (string bad in new[] { "<IImmutableDictionary xmlns='urn:wrong'/>", "<IImmutableDictionary><x:Entry xmlns:x='urn:wrong' key='a'><Value>1</Value></x:Entry></IImmutableDictionary>", "<IImmutableDictionary><Entry key='a'><x:Value xmlns:x='urn:wrong'>1</x:Value></Entry></IImmutableDictionary>", "<IImmutableDictionary><Entry xmlns:x='urn:wrong' x:key='a'><Value>1</Value></Entry></IImmutableDictionary>", "<IImmutableDictionary bad='1'/>", "<IImmutableDictionary><Entry key='a'><Value>&#0;</Value></Entry></IImmutableDictionary>", "<IImmutableDictionary><Entry key='a'><Value>1</Value></Entry>" })
        {
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(bad));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<IImmutableDictionary<string, int>>(input, new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow })); input.CanRead.ShouldBeTrue();
        }
        const string dtd = "<!DOCTYPE IImmutableDictionary [<!ENTITY e '1'>]><IImmutableDictionary><Entry key='a'><Value>&e;</Value></Entry></IImmutableDictionary>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<IImmutableDictionary<string, int>>(dtd));
        Serializer.Deserialize<IImmutableDictionary<string, int>>(dtd, new XmlSerializerOptions { AllowDtd = true })!["a"].ShouldBe(1);
        foreach (string external in new[] { "<!DOCTYPE IImmutableDictionary SYSTEM 'urn:blocked'><IImmutableDictionary/>", "<!DOCTYPE IImmutableDictionary [<!ENTITY e SYSTEM 'urn:blocked'>]><IImmutableDictionary><Entry key='a'><Value>&e;</Value></Entry></IImmutableDictionary>" })
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<IImmutableDictionary<string, int>>(external, new XmlSerializerOptions { AllowDtd = true })).ToString().ShouldContain("External XML entities and DTDs are not permitted.",Shouldly.Case.Sensitive);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<IImmutableDictionary<string, string>>("<!DOCTYPE IImmutableDictionary [<!ENTITY e 'abc'>]><IImmutableDictionary><Entry key='a'><Value>&e;</Value></Entry></IImmutableDictionary>", new XmlSerializerOptions { AllowDtd = true, MaxCharactersFromEntities = 2 }));
    }

    [Test]
    public void Supplied_interface_writes_retain_IDictionary_bridge_and_failure_policy()
    {
        var genericOnly = new ProbeMap(); var options = new XmlSerializerOptions(); using var rejected = new MemoryStream();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Serializer.Serialize<IImmutableDictionary<string, int>>(rejected, genericOnly, options)).ShouldBeSameAs(genericOnly.Primary);
        rejected.CanWrite.ShouldBeTrue(); options.IsReadOnly.ShouldBeTrue(); genericOnly.Acquires.ShouldBe(1);
        var supplied = new BridgeMap(); using var output = new MemoryStream();
        Serializer.Serialize<IImmutableDictionary<string, int>>(output, supplied); output.CanWrite.ShouldBeTrue();
        var wire = XElement.Parse(Encoding.UTF8.GetString(output.ToArray())); wire.Name.ShouldBe(XName.Get("IImmutableDictionary"));
        wire.Elements("Entry").Select(e => (string)e.Attribute("key")!).ShouldBe(new[] { "b", "a" });
        wire.Elements("Entry").Select(e => (int)e.Element("Value")!).ShouldBe(new[] { 2, 1 });
        ((supplied.Acquires, supplied.Moves, supplied.Currents, supplied.Disposes)).ShouldBe((1, 3, 2, 1));
        var acquisition = new BridgeMap { FailAcquire = true };
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Serializer.Serialize<IImmutableDictionary<string, int>>(acquisition)).ShouldBeSameAs(acquisition.Primary); acquisition.Disposes.ShouldBe(0);
        foreach (bool current in new[] { false, true })
        {
            var failed = new BridgeMap { FailCurrent = current, FailMove = !current }; using var sink = new MemoryStream(); var opts = new XmlSerializerOptions();
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Serializer.Serialize<IImmutableDictionary<string, int>>(sink, failed, opts)).ShouldBeSameAs(failed.Primary);
            sink.CanWrite.ShouldBeTrue(); opts.IsReadOnly.ShouldBeTrue(); failed.Disposes.ShouldBe(1);
        }
        foreach (bool primary in new[] { false, true })
        {
            var failed = new BridgeMap { FailCurrent = primary, FailDispose = true };
            // Existing foreach finally can mask Current's failure, distinct from facade-created writer cleanup.
            ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => Serializer.Serialize<IImmutableDictionary<string, int>>(failed)).ShouldBeSameAs(failed.Cleanup); failed.Disposes.ShouldBe(1);
        }
        var childFault = new IOException("child"); var child = new IntConverter { OnWrite = () => throw childFault }; var childOptions = new XmlSerializerOptions(); childOptions.Converters.Add(child); var childMap = new BridgeMap();
        ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => Serializer.Serialize<IImmutableDictionary<string, int>>(childMap, childOptions)).ShouldBeSameAs(childFault); childMap.Disposes.ShouldBe(1);
        IImmutableDictionary<string, int> sorted = ImmutableSortedDictionary<string, int>.Empty.WithComparers(Comparer<string>.Create((a, b) => StringComparer.Ordinal.Compare(b, a))).Add("a", 1).Add("b", 2);
        string sortedWire = Serializer.Serialize(sorted); XElement.Parse(sortedWire).Elements().Select(e => (string)e.Attribute("key")!).ShouldBe(new[] { "b", "a" }); Numbers(Serializer.Deserialize<IImmutableDictionary<string, int>>(sortedWire)!);
        var resolver = new RejectResolver(); var builtins = new XmlSerializerOptions { TypeInfoResolver = resolver }; var concreteOnly = new ConcreteConverter(); builtins.Converters.Add(concreteOnly);
        Numbers(Serializer.Deserialize<IImmutableDictionary<string, int>>(sortedWire, builtins)!); Wire(sortedWire, Serializer.Serialize(sorted, builtins));
        Serializer.Deserialize<IImmutableDictionary<string, int>>($"<IImmutableDictionary xmlns:i='{Xsi}' i:nil='true'/>", builtins).ShouldBeNull(); resolver.Calls.ShouldBe(0); concreteOnly.Calls.ShouldBe(0);
        foreach (string empty in new[] { "<IImmutableDictionary/>", $"<IImmutableDictionary xmlns:i='{Xsi}' i:nil='true'/>" }) ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Deserialize<IImmutableDictionary<int, int>>(empty));
        Serializer.Deserialize<IImmutableDictionary<string, int>>("<IImmutableDictionary><Entry key=''><Value>3</Value></Entry></IImmutableDictionary>")![""].ShouldBe(3);
        IImmutableDictionary<string, string> insensitive = ImmutableDictionary.Create<string, string>(StringComparer.OrdinalIgnoreCase, StringComparer.OrdinalIgnoreCase).Add("A", "VALUE");
        var copied = Serializer.Deserialize<IImmutableDictionary<string, string>>(Serializer.Serialize(insensitive)).ShouldBeOfType<ImmutableDictionary<string, string>>();
        copied.ValueComparer.ShouldBeSameAs(EqualityComparer<string>.Default); insensitive.Add("A", "value").ShouldBeSameAs(insensitive); ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => _ = copied.Add("A", "value"));
        var map = Serializer.Deserialize<IImmutableDictionary<string, int>>(sortedWire)!; map.SetItem("a", 9)["a"].ShouldBe(9); map["a"].ShouldBe(1);
        var shape = typeof(Serializer).Assembly.GetType("CoreXml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [typeof(IImmutableDictionary<string, int>)])!;
        var complete = (Func<object, object>)shape.GetType().GetProperty("Complete", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(shape)!;
        var fault = new IOException("private factory enumeration"); ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => complete(new ThrowingPairs(fault))).ShouldBeSameAs(fault); // private backend, not public staging
        var stage = new Dictionary<string, int> { ["a"] = 1 }; var finished = complete(stage).ShouldBeOfType<ImmutableDictionary<string, int>>(); stage["a"] = 9; finished["a"].ShouldBe(1);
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
        public override ImmutableDictionary<string, int> Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Calls++; throw new NotSupportedException(); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, ImmutableDictionary<string, int> value, XmlSerializerOptions options) { Calls++; throw new NotSupportedException(); }
    }
    private sealed class ThrowingPairs(IOException failure) : IEnumerable<KeyValuePair<string, int>>
    {
        public IEnumerator<KeyValuePair<string, int>> GetEnumerator() => throw failure; IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static void Numbers(IImmutableDictionary<string, int> value)
    {
        value.ShouldBeOfType<ImmutableDictionary<string, int>>(); NUnit.Framework.Assert.That(value.Keys.Order(StringComparer.Ordinal), Is.EqualTo(new[] { "a", "b" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal)); value["a"].ShouldBe(1); value["b"].ShouldBe(2);
    }
    private static void Fixture(ImmutableDictionaryInterfaceFixture value)
    {
        Numbers(value.Numbers); value.Text.ShouldBeOfType<ImmutableDictionary<string, string?>>(); value.Text.Count.ShouldBe(3); value.Text["a<&é"].ShouldBe("a<&é"); value.Text["nil"].ShouldBeNull(); value.Text["empty"].ShouldBe("");
        value.Nullable.ShouldBeOfType<ImmutableDictionary<string, int?>>(); value.Nullable.Count.ShouldBe(3); value.Nullable["before"].ShouldBeNull(); value.Nullable["middle"].ShouldBe(4); value.Nullable["after"].ShouldBeNull();
        value.Leaves.ShouldBeOfType<ImmutableDictionary<string, ImmutableDictionaryInterfaceLeaf>>(); value.Leaves.ShouldHaveSingleItem(); value.Leaves["leaf"].N.ShouldBe(7);
        value.Nested.ShouldBeOfType<ImmutableDictionary<string, IImmutableDictionary<string, int>>>(); value.Nested.Count.ShouldBe(2); value.Nested["full"].ShouldHaveSingleItem(); value.Nested["full"]["inner"].ShouldBe(8); value.Nested["empty"].ShouldBeEmpty();
    }
    // Element-only fixtures, not mixed-content C14N. Only known dictionary hosts permit unordered Entry siblings.
    private static void Wire(string expected, string actual) => Element(XElement.Parse(expected), XElement.Parse(actual));
    private static void Element(XElement expected, XElement actual)
    {
        actual.Name.ShouldBe(expected.Name);
        actual.Attributes().Where(a => !a.IsNamespaceDeclaration).OrderBy(a => a.Name.ToString(), StringComparer.Ordinal).Select(a => (a.Name, a.Value)).ShouldBe(expected.Attributes().Where(a => !a.IsNamespaceDeclaration).OrderBy(a => a.Name.ToString(), StringComparer.Ordinal).Select(a => (a.Name, a.Value)));
        var children = expected.Elements().ToArray(); var other = actual.Elements().ToArray(); other.Length.ShouldBe(children.Length);
        if (children.Length == 0) actual.Value.ShouldBe(expected.Value);
        bool dictionary = expected.Name == XName.Get("IImmutableDictionary") || expected.Name == XName.Get("Values") || expected.Name == XName.Get("Numbers") || expected.Name == XName.Get("Text") || expected.Name == XName.Get("Nullable") || expected.Name == XName.Get("Leaves", "urn:leaves") || expected.Name == XName.Get("Nested") || (expected.Name == XName.Get("Value") && expected.Parent?.Parent?.Name == XName.Get("Nested"));
        if (dictionary && children.Length != 0)
        {
            children.ShouldAllMatch(e => { e.Name.ShouldBe(XName.Get("Entry")); e.Attribute("key").ShouldNotBeNull(); });
            other.ShouldAllMatch(e => { e.Name.ShouldBe(XName.Get("Entry")); e.Attribute("key").ShouldNotBeNull(); });
            // Only actual unqualified Entry siblings are sorted; the literal oracle is matched by key.
            other = other.OrderBy(e => (string)e.Attribute("key")!, StringComparer.Ordinal).ToArray();
            foreach (var entry in other) Element(children.Where(e => string.Equals((string?)e.Attribute("key"), (string?)entry.Attribute("key"), StringComparison.Ordinal)).ShouldHaveSingleItem(), entry);
            NUnit.Framework.Assert.That(other.Select(e => (string)e.Attribute("key")!), Is.EqualTo(children.Select(e => (string)e.Attribute("key")!).Order(StringComparer.Ordinal)).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            return;
        }
        for (int i = 0; i < children.Length; i++) Element(children[i], other[i]);
    }
    public sealed class GetterOnly { public IImmutableDictionary<string, int> Values { get; } = ImmutableDictionary<string, int>.Empty.Add("initial", 42); }
    private sealed class IntConverter : XmlConverter<int>
    {
        internal int Reads, Writes, FailAt; internal Action? OnWrite; internal readonly InvalidOperationException Failure = new("value fault");
        public override int Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; int value = reader.ReadElementContentAsInt(); if (Reads == FailAt) throw Failure; return value; }
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) { if (Writes++ == 0) OnWrite?.Invoke(); writer.WriteValue(value); }
    }
    private sealed class PartialIntConverter : XmlConverter<int>
    {
        internal int Reads;
        public override int Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; reader.ReadStartElement(); return 1; }
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => throw new NotSupportedException();
    }
    private sealed class WholeConverter : XmlConverter<IImmutableDictionary<string, int>>
    {
        internal int Reads, Writes;
        public override IImmutableDictionary<string, int> Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; reader.ReadElementContentAsString().ShouldBe("opaque"); return ImmutableDictionary<string, int>.Empty.Add("opaque", 99); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, IImmutableDictionary<string, int> value, XmlSerializerOptions options) { Writes++; writer.WriteString("opaque"); }
    }
    private sealed class LeafConverter(Action mutate) : XmlConverter<ImmutableDictionaryInterfaceLeaf>
    {
        public override ImmutableDictionaryInterfaceLeaf Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) => throw new NotSupportedException();
        public override void Write(global::CoreXml.CoreXmlWriter writer, ImmutableDictionaryInterfaceLeaf value, XmlSerializerOptions options) { mutate(); writer.WriteElementString("N", XmlConvert.ToString(value.N)); }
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
