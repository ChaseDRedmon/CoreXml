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

public sealed class ImmutableDictionaryCollectionTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";

    [Test]
    public void Native_ImmutableDictionary_values_roundtrip_through_synchronous_metadata_and_transport_routes()
    {
        const string xml = "<Root><Values><Entry key='b'><Value>2</Value></Entry><Entry key='a'><Value>1</Value></Entry></Values></Root>";
        var first = Serializer.Deserialize<ImmutableDictionaryRoot>(xml)!;
        Numbers(first.Values!);
        var second = Serializer.Deserialize<ImmutableDictionaryRoot>(xml)!;
        Numbers(second.Values!); second.Values.ShouldNotBeSameAs(first.Values);
        const string rootXml = "<ImmutableDictionary><Entry key='b'><Value>2</Value></Entry><Entry key='a'><Value>1</Value></Entry></ImmutableDictionary>";
        Numbers(Serializer.Deserialize<ImmutableDictionary<string, int>>(rootXml)!);
        Numbers(Serializer.Deserialize(rootXml, typeof(ImmutableDictionary<string, int>)).ShouldBeOfType<ImmutableDictionary<string, int>>());
        Wire(rootXml, Serializer.Serialize(first.Values)); Wire(rootXml, Serializer.Serialize(first.Values, typeof(ImmutableDictionary<string, int>)));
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
            var copied = Serializer.Deserialize<ImmutableDictionary<string, int>>(Serializer.Serialize(insensitive))!;
            copied.ContainsKey("a").ShouldBeFalse(); copied.Add("a", 2).Count.ShouldBe(2); copied.KeyComparer.ShouldBeSameAs(EqualityComparer<string>.Default);
            var distinct = Serializer.Deserialize<ImmutableDictionary<string, int>>("<ImmutableDictionary><Entry key='A'><Value>1</Value></Entry><Entry key='a'><Value>2</Value></Entry><Entry key='é'><Value>3</Value></Entry><Entry key='é'><Value>4</Value></Entry></ImmutableDictionary>")!;
            distinct.Count.ShouldBe(4); distinct["A"].ShouldBe(1); distinct["a"].ShouldBe(2); distinct["é"].ShouldBe(3); distinct["e\u0301"].ShouldBe(4);
        }
        finally { CultureInfo.CurrentCulture = culture; CultureInfo.CurrentUICulture = uiCulture; }

        const string fixture = "<fixture><Numbers><Entry key='b'><Value>2</Value></Entry><Entry key='a'><Value>1</Value></Entry></Numbers><Text><Entry key='a&lt;&amp;é'><Value>a&lt;&amp;é</Value></Entry><Entry key='nil'><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></Entry><Entry key='empty'><Value/></Entry></Text><Nullable><Entry key='before'><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></Entry><Entry key='middle'><Value>4</Value></Entry><Entry key='after'><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></Entry></Nullable><Leaves xmlns='urn:leaves'><Entry xmlns='' key='leaf'><Value><N>7</N></Value></Entry></Leaves><Nested><Entry key='full'><Value><Entry key='inner'><Value>8</Value></Entry></Value></Entry><Entry key='empty'><Value/></Entry></Nested></fixture>";
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(ImmutableDictionaryFixture))!;
        var manual = new XmlTypeInfo<ImmutableDictionaryFixture>("fixture", static () => new(), reflection.Properties);
        foreach (var info in new XmlTypeInfo[] { reflection, manual, ImmutableDictionaryDefaultContext.Default.ImmutableDictionaryFixture, ImmutableDictionaryMetadataContext.Default.ImmutableDictionaryFixture })
        {
            var options = new XmlSerializerOptions(); options.MakeReadOnly();
            var value = Serializer.Deserialize(fixture, options, info).ShouldBeOfType<ImmutableDictionaryFixture>();
            Fixture(value); Wire(fixture, Serializer.Serialize(value, options, info));
            Fixture(Serializer.Deserialize(fixture.AsSpan(), options, info).ShouldBeOfType<ImmutableDictionaryFixture>());
            byte[] bytes = Serializer.SerializeToUtf8Bytes(value, options, info); Wire(fixture, Encoding.UTF8.GetString(bytes));
            Fixture(Serializer.Deserialize(bytes.AsSpan(), options, info).ShouldBeOfType<ImmutableDictionaryFixture>());
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(fixture));
            Fixture(Serializer.Deserialize(input, options, info).ShouldBeOfType<ImmutableDictionaryFixture>()); input.CanRead.ShouldBeTrue();
            using var output = new MemoryStream(); Serializer.Serialize(output, value, options, info); output.CanWrite.ShouldBeTrue(); Wire(fixture, Encoding.UTF8.GetString(output.ToArray()));
        }
        foreach (XmlSerializerContext context in new XmlSerializerContext[] { ImmutableDictionaryDefaultContext.Default, ImmutableDictionaryMetadataContext.Default })
        {
            context.Options.IsReadOnly.ShouldBeTrue(); context.GetTypeInfo(typeof(ImmutableDictionaryLeaf)).ShouldNotBeNull();
            var value = Serializer.Deserialize<ImmutableDictionaryFixture>(fixture, context)!; Fixture(value); Wire(fixture, Serializer.Serialize(value, context));
            Fixture(Serializer.Deserialize<ImmutableDictionaryFixture>(fixture.AsSpan(), context)!);
            var bytes = Serializer.SerializeToUtf8Bytes(value, context); Wire(fixture, Encoding.UTF8.GetString(bytes)); Fixture(Serializer.Deserialize<ImmutableDictionaryFixture>(bytes.AsSpan(), context)!);
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(fixture)); Fixture(Serializer.Deserialize<ImmutableDictionaryFixture>(input, context)!); input.CanRead.ShouldBeTrue();
            using var output = new MemoryStream(); Serializer.Serialize(output, value, context); output.CanWrite.ShouldBeTrue(); Wire(fixture, Encoding.UTF8.GetString(output.ToArray()));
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
            Fixture(Serializer.Deserialize<ImmutableDictionaryFixture>(input, frozen, manual)!); input.CanRead.ShouldBeTrue();
            Serializer.Serialize(output, typed, frozen, manual); output.CanWrite.ShouldBeTrue(); Wire(fixture, Encoding.UTF8.GetString(output.ToArray()));
        }
        Serializer.Deserialize<ImmutableDictionaryRoot>("<Root/>")!.Values!["initial"].ShouldBe(42);
        foreach (string empty in new[] { "<Values/>", "<Values></Values>" })
            Serializer.Deserialize<ImmutableDictionaryRoot>("<Root>" + empty + "</Root>")!.Values.ShouldBeOfType<ImmutableDictionary<string, int>>().ShouldBeEmpty();
        foreach (string empty in new[] { "<ImmutableDictionary/>", "<ImmutableDictionary></ImmutableDictionary>" })
            Serializer.Deserialize<ImmutableDictionary<string, int>>(empty).ShouldBeOfType<ImmutableDictionary<string, int>>().ShouldBeEmpty();
        Serializer.Deserialize<ImmutableDictionaryRoot>($"<Root><Values xmlns:i='{Xsi}' i:nil='true'/></Root>")!.Values.ShouldBeNull();
        Serializer.Deserialize<ImmutableDictionary<string, int>>($"<ImmutableDictionary xmlns:i='{Xsi}' i:nil='true'/>").ShouldBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<ImmutableDictionary<string, int>>($"<ImmutableDictionary xmlns:i='{Xsi}'><Entry key='a'><Value i:nil='true'/></Entry></ImmutableDictionary>"));
        var getter = new GetterOnly();
        var getterInfo = new XmlTypeInfo(typeof(GetterOnly), "GetterOnly", () => getter, new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(GetterOnly))!.Properties);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Deserialize("<GetterOnly><Values><Entry key='a'><Value>1</Value></Entry></Values></GetterOnly>", frozen, getterInfo));
        getter.Values["initial"].ShouldBe(42); Serializer.Serialize(getter).ShouldContain("42",Shouldly.Case.Sensitive);

        var inspect = typeof(Serializer).Assembly.GetType("CoreXml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
        foreach (var item in new[] { typeof(int), typeof(string), typeof(int?), typeof(ImmutableDictionaryLeaf), typeof(ImmutableDictionary<string, int>) })
        {
            var shape = inspect.Invoke(null, [typeof(ImmutableDictionary<,>).MakeGenericType(typeof(string), item)])!;
            ((bool)shape.GetType().GetProperty("IsDictionary", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(shape)!).ShouldBeTrue();
            shape.GetType().GetProperty("ItemType", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(shape).ShouldBe(item);
            var create = (Func<object>)shape.GetType().GetProperty("Create", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(shape)!;
            var complete = (Func<object, object>)shape.GetType().GetProperty("Complete", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(shape)!;
            var a = create(); var b = create(); a.GetType().ShouldBe(typeof(Dictionary<,>).MakeGenericType(typeof(string), item)); b.ShouldNotBeSameAs(a);
            var comparer = a.GetType().GetProperty("Comparer")!.GetValue(a).ShouldBeAssignableTo<IEqualityComparer<string>>()!;
            comparer.Equals("A", "a").ShouldBeFalse(); comparer.Equals("é", "e\u0301").ShouldBeFalse();
            complete(a).GetType().ShouldBe(typeof(ImmutableDictionary<,>).MakeGenericType(typeof(string), item));
        }
        ShouldlyTestExtensions.ShouldThrowExact<TargetInvocationException>(() => inspect.Invoke(null, [typeof(ImmutableDictionary<int, int>)])).InnerException.ShouldBeOfType<NotSupportedException>();
        // Bounded reuse probe, not a claim about all schedules or deep-freezing collaborators.
        var results = new ImmutableDictionary<string, int>[16];
        Parallel.For(0, results.Length, i => results[i] = Serializer.Deserialize<ImmutableDictionary<string, int>>($"<ImmutableDictionary><Entry key='a'><Value>{i}</Value></Entry></ImmutableDictionary>", frozen)!);
        for (int i = 0; i < results.Length; i++) { results[i].ShouldHaveSingleItem(); results[i]["a"].ShouldBe(i); }
        results.Distinct(ReferenceEqualityComparer.Instance).Count().ShouldBe(results.Length);
    }

    [Test]
    public void ImmutableDictionary_strict_duplicates_completion_effects_and_inherited_reader_limits_are_bounded()
    {
        // Native equal-key/equal-value coalescing must never weaken the XML duplicate protocol.
        ImmutableDictionary.CreateRange(new[] { KeyValuePair.Create("a", 1), KeyValuePair.Create("a", 1) }).ShouldHaveSingleItem();
        var converter = new IntConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        var assigned = new List<ImmutableDictionary<string, int>>();
        var info = new XmlTypeInfo<ImmutableDictionaryRoot>("Root", static () => new(),
            [new XmlPropertyInfo("Values", typeof(ImmutableDictionary<string, int>), o => ((ImmutableDictionaryRoot)o).Values, (o, v) => { var values = v.ShouldBeOfType<ImmutableDictionary<string, int>>(); assigned.Add(values); ((ImmutableDictionaryRoot)o).Values = values; })]);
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
        var setterFailure = new InvalidOperationException("setter fault"); var setterValues = new List<ImmutableDictionary<string, int>>();
        var failingInfo = new XmlTypeInfo<ImmutableDictionaryRoot>("Root", static () => new(),
            [new XmlPropertyInfo("Values", typeof(ImmutableDictionary<string, int>), o => ((ImmutableDictionaryRoot)o).Values, (_, v) => { setterValues.Add(v.ShouldBeOfType<ImmutableDictionary<string, int>>()); throw setterFailure; })]);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Serializer.Deserialize(prefix + "</Values></Root>", options, failingInfo)).ShouldBeSameAs(setterFailure); setterValues.ShouldHaveSingleItem()["a"].ShouldBe(1);
        var opaque = new WholeConverter(); var opaqueOptions = new XmlSerializerOptions(); opaqueOptions.Converters.Add(opaque);
        Serializer.Deserialize<ImmutableDictionary<string, int>>("<ImmutableDictionary>opaque</ImmutableDictionary>", opaqueOptions)!["opaque"].ShouldBe(99);
        Wire("<ImmutableDictionary>opaque</ImmutableDictionary>", Serializer.Serialize(ImmutableDictionary<string, int>.Empty.Add("a", 1), opaqueOptions));
        Serializer.Deserialize<ImmutableDictionary<string, int>>($"<ImmutableDictionary xmlns:i='{Xsi}' i:nil='true'/>", opaqueOptions).ShouldBeNull();
        Wire($"<ImmutableDictionary xmlns:i='{Xsi}' i:nil='true'/>", Serializer.Serialize<ImmutableDictionary<string, int>?>(null, opaqueOptions));
        opaque.Reads.ShouldBe(1); opaque.Writes.ShouldBe(1);
        var policyConverter = new IntConverter(); var policyOptions = new XmlSerializerOptions { DictionaryKeyPolicy = XmlNamingPolicy.CamelCase }; policyOptions.Converters.Add(policyConverter);
        var collision = ImmutableDictionary<string, int>.Empty.Add("A", 1).Add("a", 2);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Serialize(collision, policyOptions)); policyConverter.Writes.ShouldBe(1); // no first-key/order promise
        var literal = Serializer.Deserialize<ImmutableDictionary<string, int>>("<ImmutableDictionary><Entry key='A'><Value>1</Value></Entry><Entry key='a'><Value>2</Value></Entry></ImmutableDictionary>", policyOptions)!;
        literal["A"].ShouldBe(1); literal["a"].ShouldBe(2);

        var source = ImmutableDictionary<string, int>.Empty.Add("a", 1).Add("b", 2); var original = source;
        var mutation = new IntConverter { OnWrite = () => source = source.Clear().Add("changed", 99) }; var mutationOptions = new XmlSerializerOptions(); mutationOptions.Converters.Add(mutation);
        Wire("<ImmutableDictionary><Entry key='a'><Value>1</Value></Entry><Entry key='b'><Value>2</Value></Entry></ImmutableDictionary>", Serializer.Serialize(source, mutationOptions));
        Numbers(original); source["changed"].ShouldBe(99); source.ShouldHaveSingleItem(); mutation.Writes.ShouldBe(2);
        var leaf = new ImmutableDictionaryLeaf { N = 1 }; var leaves = ImmutableDictionary<string, ImmutableDictionaryLeaf>.Empty.Add("leaf", leaf);
        var leafOptions = new XmlSerializerOptions(); leafOptions.Converters.Add(new LeafConverter(() => leaf.N = 9));
        Wire("<ImmutableDictionary><Entry key='leaf'><Value><N>9</N></Value></Entry></ImmutableDictionary>", Serializer.Serialize(leaves, leafOptions)); leaves["leaf"].ShouldBeSameAs(leaf); leaf.N.ShouldBe(9);

        const string wire = "<ImmutableDictionary><Entry key='a'><Value>1</Value></Entry><Entry key='b'><Value>2</Value></Entry></ImmutableDictionary>";
        Numbers(Serializer.Deserialize<ImmutableDictionary<string, int>>(wire, new XmlSerializerOptions { MaxCharactersInDocument = wire.Length })!);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<ImmutableDictionary<string, int>>(wire, new XmlSerializerOptions { MaxCharactersInDocument = wire.Length - 1 }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<ImmutableDictionary<string, ImmutableDictionary<string, int>>>("<ImmutableDictionary><Entry key='a'><Value><Entry key='b'><Value>1</Value></Entry></Value></Entry></ImmutableDictionary>", new XmlSerializerOptions { MaxDepth = 3 }));
        foreach (string bad in new[] { "<ImmutableDictionary xmlns='urn:wrong'/>", "<ImmutableDictionary><x:Entry xmlns:x='urn:wrong' key='a'><Value>1</Value></x:Entry></ImmutableDictionary>", "<ImmutableDictionary><Entry key='a'><x:Value xmlns:x='urn:wrong'>1</x:Value></Entry></ImmutableDictionary>", "<ImmutableDictionary><Entry xmlns:x='urn:wrong' x:key='a'><Value>1</Value></Entry></ImmutableDictionary>", "<ImmutableDictionary bad='1'/>", "<ImmutableDictionary><Entry key='a'><Value>&#0;</Value></Entry></ImmutableDictionary>", "<ImmutableDictionary><Entry key='a'><Value>1</Value></Entry>" })
        {
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(bad));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<ImmutableDictionary<string, int>>(input, new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow })); input.CanRead.ShouldBeTrue();
        }
        const string dtd = "<!DOCTYPE ImmutableDictionary [<!ENTITY e '1'>]><ImmutableDictionary><Entry key='a'><Value>&e;</Value></Entry></ImmutableDictionary>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<ImmutableDictionary<string, int>>(dtd));
        Serializer.Deserialize<ImmutableDictionary<string, int>>(dtd, new XmlSerializerOptions { AllowDtd = true })!["a"].ShouldBe(1);
        foreach (string external in new[] { "<!DOCTYPE ImmutableDictionary SYSTEM 'urn:blocked'><ImmutableDictionary/>", "<!DOCTYPE ImmutableDictionary [<!ENTITY e SYSTEM 'urn:blocked'>]><ImmutableDictionary><Entry key='a'><Value>&e;</Value></Entry></ImmutableDictionary>" })
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<ImmutableDictionary<string, int>>(external, new XmlSerializerOptions { AllowDtd = true })).ToString().ShouldContain("External XML entities and DTDs are not permitted.",Shouldly.Case.Sensitive);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<ImmutableDictionary<string, string>>("<!DOCTYPE ImmutableDictionary [<!ENTITY e 'abc'>]><ImmutableDictionary><Entry key='a'><Value>&e;</Value></Entry></ImmutableDictionary>", new XmlSerializerOptions { AllowDtd = true, MaxCharactersFromEntities = 2 }));
    }

    private static void Numbers(ImmutableDictionary<string, int> value)
    {
        value.ShouldBeOfType<ImmutableDictionary<string, int>>(); NUnit.Framework.Assert.That(value.Keys.Order(StringComparer.Ordinal), Is.EqualTo(new[] { "a", "b" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal)); value["a"].ShouldBe(1); value["b"].ShouldBe(2);
    }
    private static void Fixture(ImmutableDictionaryFixture value)
    {
        Numbers(value.Numbers); value.Text.ShouldBeOfType<ImmutableDictionary<string, string?>>(); value.Text.Count.ShouldBe(3); value.Text["a<&é"].ShouldBe("a<&é"); value.Text["nil"].ShouldBeNull(); value.Text["empty"].ShouldBe("");
        value.Nullable.ShouldBeOfType<ImmutableDictionary<string, int?>>(); value.Nullable.Count.ShouldBe(3); value.Nullable["before"].ShouldBeNull(); value.Nullable["middle"].ShouldBe(4); value.Nullable["after"].ShouldBeNull();
        value.Leaves.ShouldBeOfType<ImmutableDictionary<string, ImmutableDictionaryLeaf>>(); value.Leaves.ShouldHaveSingleItem(); value.Leaves["leaf"].N.ShouldBe(7);
        value.Nested.ShouldBeOfType<ImmutableDictionary<string, ImmutableDictionary<string, int>>>(); value.Nested.Count.ShouldBe(2); value.Nested["full"].ShouldHaveSingleItem(); value.Nested["full"]["inner"].ShouldBe(8); value.Nested["empty"].ShouldBeEmpty();
    }
    // Element-only fixtures, not mixed-content C14N. Only known dictionary hosts permit unordered Entry siblings.
    private static void Wire(string expected, string actual) => Element(XElement.Parse(expected), XElement.Parse(actual));
    private static void Element(XElement expected, XElement actual)
    {
        actual.Name.ShouldBe(expected.Name);
        actual.Attributes().Where(a => !a.IsNamespaceDeclaration).OrderBy(a => a.Name.ToString(), StringComparer.Ordinal).Select(a => (a.Name, a.Value)).ShouldBe(expected.Attributes().Where(a => !a.IsNamespaceDeclaration).OrderBy(a => a.Name.ToString(), StringComparer.Ordinal).Select(a => (a.Name, a.Value)));
        var children = expected.Elements().ToArray(); var other = actual.Elements().ToArray(); other.Length.ShouldBe(children.Length);
        if (children.Length == 0) actual.Value.ShouldBe(expected.Value);
        bool dictionary = expected.Name == XName.Get("ImmutableDictionary") || expected.Name == XName.Get("Values") || expected.Name == XName.Get("Numbers") || expected.Name == XName.Get("Text") || expected.Name == XName.Get("Nullable") || expected.Name == XName.Get("Leaves", "urn:leaves") || expected.Name == XName.Get("Nested") || (expected.Name == XName.Get("Value") && expected.Parent?.Parent?.Name == XName.Get("Nested"));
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
    public sealed class GetterOnly { public ImmutableDictionary<string, int> Values { get; } = ImmutableDictionary<string, int>.Empty.Add("initial", 42); }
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
    private sealed class WholeConverter : XmlConverter<ImmutableDictionary<string, int>>
    {
        internal int Reads, Writes;
        public override ImmutableDictionary<string, int> Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; reader.ReadElementContentAsString().ShouldBe("opaque"); return ImmutableDictionary<string, int>.Empty.Add("opaque", 99); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, ImmutableDictionary<string, int> value, XmlSerializerOptions options) { Writes++; writer.WriteString("opaque"); }
    }
    private sealed class LeafConverter(Action mutate) : XmlConverter<ImmutableDictionaryLeaf>
    {
        public override ImmutableDictionaryLeaf Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) => throw new NotSupportedException();
        public override void Write(global::CoreXml.CoreXmlWriter writer, ImmutableDictionaryLeaf value, XmlSerializerOptions options) { mutate(); writer.WriteElementString("N", XmlConvert.ToString(value.N)); }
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
