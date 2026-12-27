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
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class ImmutableSortedDictionaryCollectionTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private const string Root = "ImmutableSortedDictionary";
    private static void Numbers(ImmutableSortedDictionary<string, int> value)
    {
        value.Count.ShouldBe(2); value["a"].ShouldBe(1); value["b"].ShouldBe(2);
        value.KeyComparer.ShouldBeSameAs(Comparer<string>.Default);
    }
    private static void Wire(string xml)
    {
        var entries = XElement.Parse(xml).Elements("Entry").ToArray(); entries.Length.ShouldBe(2);
        ((int)entries.Where(e => string.Equals((string?)e.Attribute("key"), "a", StringComparison.Ordinal)).ShouldHaveSingleItem().Element("Value")!).ShouldBe(1);
        ((int)entries.Where(e => string.Equals((string?)e.Attribute("key"), "b", StringComparison.Ordinal)).ShouldHaveSingleItem().Element("Value")!).ShouldBe(2);
    }

    [Test]
    public void Exact_sorted_maps_preserve_values_presence_persistence_and_recursive_metadata()
    {
        const string entries = "<Entry key='b'><Value>2</Value></Entry><Entry key='a'><Value>1</Value></Entry>";
        string xml = $"<{Root}>{entries}</{Root}>";
        var value = S.Deserialize<ImmutableSortedDictionary<string, int>>(xml)!;
        value.ShouldBeOfType<ImmutableSortedDictionary<string, int>>(); Numbers(value); Wire(S.Serialize(value));
        value.Add("c", 3).Count.ShouldBe(3); Numbers(value); value.Remove("a").ContainsKey("a").ShouldBeFalse();
        var reverse = ImmutableSortedDictionary.Create<string, int>(Comparer<string>.Create((a, b) => StringComparer.Ordinal.Compare(b, a))).Add("a", 1).Add("b", 2);
        XElement.Parse(S.Serialize(reverse)).Elements("Entry").Select(e => (string)e.Attribute("key")!).ShouldBe(new[] { "b", "a" });
        Numbers(S.Deserialize<ImmutableSortedDictionary<string, int>>(S.Serialize(reverse))!);
        foreach (string empty in new[] { $"<{Root}/>", $"<{Root}></{Root}>" }) S.Deserialize<ImmutableSortedDictionary<string, int>>(empty).ShouldBeSameAs(ImmutableSortedDictionary<string, int>.Empty);
        S.Deserialize<ImmutableSortedDictionary<string, int>>($"<{Root} xmlns:i='{Xsi}' i:nil='true'/>").ShouldBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ImmutableSortedDictionary<string, int>>($"<{Root} xmlns:i='{Xsi}'><Entry key='a'><Value i:nil='true'/></Entry></{Root}>"));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize<ImmutableSortedDictionary<int, int>>($"<{Root}/>"));
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(ImmutableSortedDictionaryEnvelope))!;
        var manual = new XmlTypeInfo<ImmutableSortedDictionaryEnvelope>("Envelope", static () => new(), reflection.Properties);
        string wrapper = "<Envelope><Values>" + entries + "</Values></Envelope>";
        foreach (var info in new XmlTypeInfo[] { reflection, manual, ImmutableSortedDictionaryDefaultContext.Default.ImmutableSortedDictionaryEnvelope, ImmutableSortedDictionaryMetadataContext.Default.ImmutableSortedDictionaryEnvelope })
        {
            var options = new XmlSerializerOptions();
            var a = S.Deserialize(wrapper, options, info).ShouldBeOfType<ImmutableSortedDictionaryEnvelope>();
            var b = S.Deserialize(wrapper.AsSpan(), options, info).ShouldBeOfType<ImmutableSortedDictionaryEnvelope>();
            Numbers(a.Values!); Numbers(b.Values!); b.Values.ShouldNotBeSameAs(a.Values);
            Numbers(S.Deserialize(Encoding.UTF8.GetBytes(wrapper).AsSpan(), options, info).ShouldBeOfType<ImmutableSortedDictionaryEnvelope>().Values!);
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(wrapper));
            var fromStream = S.Deserialize(input, options, info).ShouldBeOfType<ImmutableSortedDictionaryEnvelope>(); Numbers(fromStream.Values!); input.CanRead.ShouldBeTrue();
            using var output = new MemoryStream(); S.Serialize(output, fromStream, options, info); output.CanWrite.ShouldBeTrue();
            Wire(XElement.Parse(Encoding.UTF8.GetString(output.ToArray())).Element("Values")!.ToString());
        }
        foreach (XmlSerializerContext context in new XmlSerializerContext[] { ImmutableSortedDictionaryDefaultContext.Default, ImmutableSortedDictionaryMetadataContext.Default })
        {
            const string fixture = "<Envelope xmlns:i='http://www.w3.org/2001/XMLSchema-instance'><Values><Entry key='b'><Value>2</Value></Entry><Entry key='a'><Value>1</Value></Entry></Values><Text><Entry key='a&lt;&amp;é'><Value>x&amp;y</Value></Entry><Entry key='nil'><Value i:nil='true'/></Entry><Entry key='empty'><Value/></Entry></Text><Numbers><Entry key='nil'><Value i:nil='true'/></Entry><Entry key='some'><Value>4</Value></Entry></Numbers><Leaves><Entry key='leaf'><Value><N>7</N></Value></Entry></Leaves><Nested><Entry key='outer'><Value><Entry key='inner'><Value>8</Value></Entry></Value></Entry><Entry key='empty'><Value/></Entry></Nested></Envelope>";
            var model = S.Deserialize<ImmutableSortedDictionaryEnvelope>(fixture, context)!;
            Numbers(model.Values!); model.Text!["a<&é"].ShouldBe("x&y"); model.Text["nil"].ShouldBeNull(); model.Text["empty"].ShouldBe("");
            model.Numbers!.ContainsKey("nil").ShouldBeTrue(); model.Numbers["nil"].ShouldBeNull(); model.Numbers["some"].ShouldBe(4);
            model.Leaves!["leaf"].N.ShouldBe(7); context.GetTypeInfo(typeof(ImmutableSortedDictionaryLeaf)).ShouldNotBeNull();
            model.Nested!["outer"]["inner"].ShouldBe(8); model.Nested["empty"].ShouldBeEmpty();
            var again = S.Deserialize<ImmutableSortedDictionaryEnvelope>(S.SerializeToUtf8Bytes(model, context).AsSpan(), context)!; Numbers(again.Values!); again.Text!["a<&é"].ShouldBe("x&y");
            S.Deserialize<ImmutableSortedDictionaryEnvelope>("<Envelope/>", context)!.Values!["initial"].ShouldBe(42);
            foreach (string empty in new[] { "<Values/>", "<Values></Values>" }) S.Deserialize<ImmutableSortedDictionaryEnvelope>("<Envelope>" + empty + "</Envelope>", context)!.Values.ShouldBeSameAs(ImmutableSortedDictionary<string, int>.Empty);
            S.Deserialize<ImmutableSortedDictionaryEnvelope>($"<Envelope xmlns:i='{Xsi}'><Values i:nil='true'/></Envelope>", context)!.Values.ShouldBeNull();
        }
        var inspect = typeof(S).Assembly.GetType("CoreXml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
        foreach (Type item in new[] { typeof(int), typeof(string), typeof(int?), typeof(ImmutableSortedDictionaryLeaf), typeof(ImmutableSortedDictionary<string, int>) })
        {
            var shape = inspect.Invoke(null, [typeof(ImmutableSortedDictionary<,>).MakeGenericType(typeof(string), item)])!;
            var create = (Func<object>)shape.GetType().GetProperty("Create", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(shape)!;
            var complete = (Func<object, object>)shape.GetType().GetProperty("Complete", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(shape)!;
            object stage = create(); stage.ShouldBeOfType(typeof(SortedDictionary<,>).MakeGenericType(typeof(string), item)); create().ShouldNotBeSameAs(stage);
            stage.GetType().GetProperty("Comparer")!.GetValue(stage).ShouldBeSameAs(Comparer<string>.Default);
            complete(stage).ShouldBeOfType(typeof(ImmutableSortedDictionary<,>).MakeGenericType(typeof(string), item));
        }
        var shared = new XmlSerializerOptions(); shared.MakeReadOnly(); var results = new ImmutableSortedDictionary<string, int>[12];
        Parallel.For(0, results.Length, i => results[i] = S.Deserialize<ImmutableSortedDictionary<string, int>>($"<{Root}><Entry key='a'><Value>{i}</Value></Entry></{Root}>", shared)!);
        for (int i = 0; i < results.Length; i++) { results[i].ShouldHaveSingleItem(); results[i]["a"].ShouldBe(i); }
        results.Distinct(ReferenceEqualityComparer.Instance).Count().ShouldBe(12);
    }

    [Test]
    public void Comparison_equal_duplicates_reject_before_repeated_Value_and_effects_are_not_rolled_back()
    {
        var converter = new IntConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        var assigned = new List<ImmutableSortedDictionary<string, int>>();
        var info = new XmlTypeInfo<ImmutableSortedDictionaryEnvelope>("Envelope", static () => new(), [new XmlPropertyInfo("Values", typeof(ImmutableSortedDictionary<string, int>), _ => null, (_, v) => assigned.Add(v.ShouldBeOfType<ImmutableSortedDictionary<string, int>>()))]);
        const string prefix = "<Envelope><Values><Entry key='a'><Value>1</Value></Entry>";
        foreach (string payload in new[] { "1", "2", "bad", "<broken/>" })
        {
            converter.Reads = 0; assigned.Clear();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(prefix + "<Entry key='a'><Value>" + payload + "</Value></Entry></Values></Envelope>", options, info)).Message.ShouldContain("Duplicate dictionary key",Shouldly.Case.Sensitive);
            converter.Reads.ShouldBe(1); assigned.ShouldBeEmpty();
        }
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US"); Comparer<string>.Default.Compare("é", "e\u0301").ShouldBe(0);
            Console.WriteLine($"ImmutableSortedDictionary finite culture={CultureInfo.CurrentCulture.Name} sortversion={CultureInfo.CurrentCulture.CompareInfo.Version.FullVersion} runtime={Environment.Version} invariantEnv={Environment.GetEnvironmentVariable("DOTNET_SYSTEM_GLOBALIZATION_INVARIANT") ?? "unset"}");
            converter.Reads = 0; assigned.Clear();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize("<Envelope><Values><Entry key='é'><Value>1</Value></Entry><Entry key='e&#x301;'><Value>bad</Value></Entry></Values></Envelope>", options, info));
            converter.Reads.ShouldBe(1); assigned.ShouldBeEmpty();
            var nativePairs = new[] { KeyValuePair.Create("é", 1), KeyValuePair.Create("e\u0301", 1) };
            ImmutableSortedDictionary.CreateRange(nativePairs).ShouldHaveSingleItem(); // separate native sequence profile
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => ImmutableSortedDictionary.CreateRange(new Dictionary<string, int>(StringComparer.Ordinal) { ["é"] = 1, ["e\u0301"] = 1 }));
            var map = S.Deserialize<ImmutableSortedDictionary<string, int>>($"<{Root}><Entry key='b'><Value>2</Value></Entry><Entry key='a'><Value>1</Value></Entry></{Root}>")!;
            map.Keys.ShouldBe(new[] { "a", "b" }); Numbers(map);
        }
        finally { CultureInfo.CurrentCulture = culture; }
        converter.Reads = 0; assigned.Clear();
        S.Deserialize(prefix + "<Entry key='b'><Value>2</Value></Entry></Values></Envelope>", options, info); Numbers(assigned.ShouldHaveSingleItem()); converter.Reads.ShouldBe(2);
        assigned.Clear(); converter.Reads = 0; converter.FailAt = 2;
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Deserialize(prefix + "<Entry key='b'><Value>2</Value></Entry></Values></Envelope>", options, info)).ShouldBeSameAs(converter.Failure); assigned.ShouldBeEmpty();
        converter.FailAt = 0;
        foreach (string suffix in new[] { "<Entry key='b'><Value>2</Value><Value>3</Value></Entry></Values></Envelope>", "<Entry key='b'><Value>2", "<Entry key='b'><Value>2</Value></Wrong></Values></Envelope>", "<Entry key='b'><Value>2</Value></Entry>" })
        {
            converter.Reads = 0; assigned.Clear(); ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(prefix + suffix, options, info)); assigned.ShouldBeEmpty();
        }
        converter.Reads = 0; assigned.Clear(); ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(prefix + "</Values></Envelope><extra/>", options, info)); assigned.ShouldHaveSingleItem()["a"].ShouldBe(1);
        var getter = new ImmutableSortedDictionaryEnvelope();
        var getterInfo = new XmlTypeInfo<ImmutableSortedDictionaryEnvelope>("Envelope", () => getter, [new XmlPropertyInfo("Values", typeof(ImmutableSortedDictionary<string, int>), o => getter.Values, null)]);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize(prefix + "</Values></Envelope>", new XmlSerializerOptions(), getterInfo)); getter.Values!["initial"].ShouldBe(42);
        var whole = new WholeConverter(); var wholeOptions = new XmlSerializerOptions(); wholeOptions.Converters.Add(whole);
        S.Deserialize<ImmutableSortedDictionary<string, int>>($"<{Root}>opaque</{Root}>", wholeOptions)!["opaque"].ShouldBe(99);
        S.Serialize(ImmutableSortedDictionary<string, int>.Empty, wholeOptions).ShouldBe($"<{Root}>opaque</{Root}>");
        S.Deserialize<ImmutableSortedDictionary<string, int>>($"<{Root} xmlns:i='{Xsi}' i:nil='true'/>", wholeOptions).ShouldBeNull(); whole.Reads.ShouldBe(1);
        var collisionOptions = new XmlSerializerOptions { DictionaryKeyPolicy = XmlNamingPolicy.CamelCase };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(ImmutableSortedDictionary<string, int>.Empty.Add("A", 1).Add("a", 2), collisionOptions));
        var source = ImmutableSortedDictionary<string, int>.Empty.Add("a", 1).Add("b", 2); var original = source;
        var changingOptions = new XmlSerializerOptions(); changingOptions.Converters.Add(new IntConverter { OnWrite = () => source = source.Clear().Add("changed", 99) });
        Wire(S.Serialize(source, changingOptions)); Numbers(original); source["changed"].ShouldBe(99);
        var leaf = new ImmutableSortedDictionaryLeaf { N = 1 }; var leafOptions = new XmlSerializerOptions(); leafOptions.Converters.Add(new LeafConverter(() => leaf.N = 9));
        ((int)XElement.Parse(S.Serialize(ImmutableSortedDictionary<string, ImmutableSortedDictionaryLeaf>.Empty.Add("leaf", leaf), leafOptions)).Element("Entry")!.Element("Value")!.Element("N")!).ShouldBe(9);
        string wire = $"<{Root}><Entry key='a'><Value>1</Value></Entry><Entry key='b'><Value>2</Value></Entry></{Root}>";
        Numbers(S.Deserialize<ImmutableSortedDictionary<string, int>>(wire, new XmlSerializerOptions { MaxCharactersInDocument = wire.Length })!);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ImmutableSortedDictionary<string, int>>(wire, new XmlSerializerOptions { MaxCharactersInDocument = wire.Length - 1 }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ImmutableSortedDictionary<string, ImmutableSortedDictionary<string, int>>>($"<{Root}><Entry key='a'><Value><Entry key='b'><Value>1</Value></Entry></Value></Entry></{Root}>", new XmlSerializerOptions { MaxDepth = 3 }));
        foreach (string bad in new[] { $"<{Root} xmlns='urn:wrong'/>", $"<{Root} bad='1'/>", $"<{Root}><Entry key='a' xmlns:i='{Xsi}' i:nil='false'><Value>1</Value></Entry></{Root}>", $"<{Root}><x:Entry xmlns:x='urn:wrong' key='a'><Value>1</Value></x:Entry></{Root}>", $"<{Root}><Entry><Value>1</Value></Entry></{Root}>", $"<{Root}><Entry key='a'><Value>1</Value><Value>2</Value></Entry></{Root}>", $"<{Root}><Entry key='a'><x:Value xmlns:x='urn:wrong'>1</x:Value></Entry></{Root}>", $"<{Root}><Entry xmlns:x='urn:wrong' x:key='a'><Value>1</Value></Entry></{Root}>", $"<{Root}><Entry key='a'><Value>&#0;</Value></Entry></{Root}>", wire + "<extra/>", $"<{Root}><Entry key='a'><Value>1</Value></Entry>", $"<{Root} xmlns:i='{Xsi}' i:nil='true'>bad</{Root}>" })
        {
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(bad)); ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ImmutableSortedDictionary<string, int>>(input, new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow })); input.CanRead.ShouldBeTrue();
        }
        string dtd = $"<!DOCTYPE {Root} [<!ENTITY e '3'>]><{Root}><Entry key='a'><Value>&e;</Value></Entry></{Root}>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ImmutableSortedDictionary<string, int>>(dtd)); S.Deserialize<ImmutableSortedDictionary<string, int>>(dtd, new XmlSerializerOptions { AllowDtd = true })!["a"].ShouldBe(3);
        foreach (string external in new[] { $"<!DOCTYPE {Root} SYSTEM 'urn:blocked'><{Root}/>", $"<!DOCTYPE {Root} [<!ENTITY e SYSTEM 'urn:blocked'>]><{Root}><Entry key='a'><Value>&e;</Value></Entry></{Root}>" })
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ImmutableSortedDictionary<string, int>>(external, new XmlSerializerOptions { AllowDtd = true })).ToString().ShouldContain("External XML entities and DTDs are not permitted.",Shouldly.Case.Sensitive);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ImmutableSortedDictionary<string, string>>($"<!DOCTYPE {Root} [<!ENTITY e 'abc'>]><{Root}><Entry key='a'><Value>&e;</Value></Entry></{Root}>", new XmlSerializerOptions { AllowDtd = true, MaxCharactersFromEntities = 2 }));
        // Private backend characterization: this input is NOT the operation's normal SortedDictionary stage.
        var inspect = typeof(S).Assembly.GetType("CoreXml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
        var shape = inspect.Invoke(null, [typeof(ImmutableSortedDictionary<string, int>)])!;
        var complete = (Func<object, object>)shape.GetType().GetProperty("Complete", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(shape)!;
        var failure = new IOException("private factory enumerable");
        TestRecord.Exception(() => complete(new ThrowingPairs(failure))).ShouldBeSameAs(failure); // actual MethodInvoker, not MethodInfo.Invoke wrapper
    }

    private sealed class IntConverter : XmlConverter<int>
    {
        internal int Reads, FailAt; internal Action? OnWrite; internal readonly InvalidOperationException Failure = new("child conversion");
        public override int Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; if (Reads == FailAt) throw Failure; return reader.ReadElementContentAsInt(); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) { OnWrite?.Invoke(); writer.WriteValue(value); }
    }
    private sealed class WholeConverter : XmlConverter<ImmutableSortedDictionary<string, int>>
    {
        internal int Reads;
        public override ImmutableSortedDictionary<string, int> Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; reader.ReadElementContentAsString().ShouldBe("opaque"); return ImmutableSortedDictionary<string, int>.Empty.Add("opaque", 99); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, ImmutableSortedDictionary<string, int> value, XmlSerializerOptions options) => writer.WriteString("opaque");
    }
    private sealed class LeafConverter(Action mutate) : XmlConverter<ImmutableSortedDictionaryLeaf>
    {
        public override ImmutableSortedDictionaryLeaf Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) => throw new NotSupportedException();
        public override void Write(global::CoreXml.CoreXmlWriter writer, ImmutableSortedDictionaryLeaf value, XmlSerializerOptions options) { mutate(); writer.WriteElementString("N", value.N.ToString(CultureInfo.InvariantCulture)); }
    }
    private sealed class ThrowingPairs(Exception failure) : IEnumerable<KeyValuePair<string, int>>
    {
        public IEnumerator<KeyValuePair<string, int>> GetEnumerator() => throw failure;
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}

[XmlRoot("Envelope")]
public sealed class ImmutableSortedDictionaryEnvelope
{
    public ImmutableSortedDictionary<string, int>? Values { get; set; } = ImmutableSortedDictionary<string, int>.Empty.Add("initial", 42);
    public ImmutableSortedDictionary<string, string?>? Text { get; set; }
    public ImmutableSortedDictionary<string, int?>? Numbers { get; set; }
    public ImmutableSortedDictionary<string, ImmutableSortedDictionaryLeaf>? Leaves { get; set; }
    public ImmutableSortedDictionary<string, ImmutableSortedDictionary<string, int>>? Nested { get; set; }
}
public sealed class ImmutableSortedDictionaryLeaf { public int N { get; set; } }
[XmlSerializable(typeof(ImmutableSortedDictionaryEnvelope))]
public partial class ImmutableSortedDictionaryDefaultContext : XmlSerializerContext;
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)] [XmlSerializable(typeof(ImmutableSortedDictionaryEnvelope))]
public partial class ImmutableSortedDictionaryMetadataContext : XmlSerializerContext;
