#pragma warning disable MA0002, MA0024 // Tests explicitly verify native BCL default comparer semantics.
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

public sealed class ImmutableSortedSetCollectionTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private const string Root = "ImmutableSortedSet";

    [Test]
    public void Native_sorting_presence_persistence_and_generated_shapes_use_owned_staging()
    {
        const string items = "<Item>3</Item><Item>1</Item><Item>3</Item><Item>2</Item>";
        string xml = $"<{Root}>{items}</{Root}>";
        var value = S.Deserialize<ImmutableSortedSet<int>>(xml)!;
        value.ShouldBeOfType<ImmutableSortedSet<int>>(); value.ToArray().ShouldBe(new[] { 1, 2, 3 });
        value.KeyComparer.ShouldBeSameAs(Comparer<int>.Default);
        XElement.Parse(S.Serialize(value)).Elements("Item").Select(e => (int)e).ShouldBe(new[] { 1, 2, 3 });
        value.Add(9).ToArray().ShouldBe(new[] { 1, 2, 3, 9 }); value.Remove(2).ToArray().ShouldBe(new[] { 1, 3 }); value.ToArray().ShouldBe(new[] { 1, 2, 3 });
        var reverse = ImmutableSortedSet.CreateRange(Comparer<int>.Create((a, b) => b.CompareTo(a)), new[] { 1, 2, 3 });
        string descending = S.Serialize(reverse);
        XElement.Parse(descending).Elements("Item").Select(e => (int)e).ShouldBe(new[] { 3, 2, 1 });
        S.Deserialize<ImmutableSortedSet<int>>(descending)!.ToArray().ShouldBe(new[] { 1, 2, 3 }); // comparer not transported
        foreach (string empty in new[] { $"<{Root}/>", $"<{Root}></{Root}>" }) S.Deserialize<ImmutableSortedSet<int>>(empty).ShouldBeSameAs(ImmutableSortedSet<int>.Empty);
        S.Deserialize<ImmutableSortedSet<int>>($"<{Root} xmlns:i='{Xsi}' i:nil='true'/>").ShouldBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ImmutableSortedSet<int>>($"<{Root} xmlns:i='{Xsi}'><Item i:nil='true'/></{Root}>"));
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(ImmutableSortedSetEnvelope))!;
        var manual = new XmlTypeInfo<ImmutableSortedSetEnvelope>("Envelope", static () => new(), reflection.Properties);
        string wrapper = "<Envelope><Values>" + items + "</Values></Envelope>";
        foreach (var info in new XmlTypeInfo[] { reflection, manual, ImmutableSortedSetDefaultContext.Default.ImmutableSortedSetEnvelope, ImmutableSortedSetMetadataContext.Default.ImmutableSortedSetEnvelope })
        {
            var options = new XmlSerializerOptions();
            var a = S.Deserialize(wrapper, options, info).ShouldBeOfType<ImmutableSortedSetEnvelope>();
            var b = S.Deserialize(wrapper.AsSpan(), options, info).ShouldBeOfType<ImmutableSortedSetEnvelope>();
            a.Values!.ToArray().ShouldBe(new[] { 1, 2, 3 }); b.Values!.ToArray().ShouldBe(new[] { 1, 2, 3 }); b.Values.ShouldNotBeSameAs(a.Values);
            S.Deserialize(Encoding.UTF8.GetBytes(wrapper).AsSpan(), options, info).ShouldBeOfType<ImmutableSortedSetEnvelope>().Values!.ToArray().ShouldBe(new[] { 1, 2, 3 });
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(wrapper));
            var fromStream = S.Deserialize(input, options, info).ShouldBeOfType<ImmutableSortedSetEnvelope>(); input.CanRead.ShouldBeTrue();
            using var output = new MemoryStream(); S.Serialize(output, fromStream, options, info); output.CanWrite.ShouldBeTrue();
            XElement.Parse(Encoding.UTF8.GetString(output.ToArray())).Element("Values")!.Elements("Item").Select(e => (int)e).ShouldBe(new[] { 1, 2, 3 });
        }
        foreach (XmlSerializerContext context in new XmlSerializerContext[] { ImmutableSortedSetDefaultContext.Default, ImmutableSortedSetMetadataContext.Default })
        {
            const string fixture = "<Envelope xmlns:i='http://www.w3.org/2001/XMLSchema-instance'><Values><Item>3</Item><Item>1</Item><Item>3</Item><Item>2</Item></Values><Text><Item>z</Item><Item i:nil='true'/><Item/><Item>z</Item></Text><Numbers><Item>4</Item><Item i:nil='true'/><Item>4</Item></Numbers><Leaves><Item><N>7</N></Item><Item><N>6</N></Item></Leaves><Nested><Item><Item>9</Item><Item>8</Item></Item></Nested></Envelope>";
            var model = S.Deserialize<ImmutableSortedSetEnvelope>(fixture, context)!;
            model.Values!.ToArray().ShouldBe(new[] { 1, 2, 3 }); model.Text!.ToArray().ShouldBe(new string?[] { null, "", "z" }); model.Numbers!.ToArray().ShouldBe(new int?[] { null, 4 });
            model.Leaves!.Select(v => v.N).ShouldBe(new[] { 6, 7 }); context.GetTypeInfo(typeof(ImmutableSortedSetLeaf)).ShouldNotBeNull();
            (model.Nested!).ShouldHaveSingleItem().ToArray().ShouldBe(new[] { 8, 9 }); // one nested value needs no set-to-set comparison
            var again = S.Deserialize<ImmutableSortedSetEnvelope>(S.SerializeToUtf8Bytes(model, context).AsSpan(), context)!; again.Values!.ToArray().ShouldBe(new[] { 1, 2, 3 });
            S.Deserialize<ImmutableSortedSetEnvelope>("<Envelope/>", context)!.Values!.ToArray().ShouldBe(new[] { 42 });
            S.Deserialize<ImmutableSortedSetEnvelope>($"<Envelope xmlns:i='{Xsi}'><Values i:nil='true'/></Envelope>", context)!.Values.ShouldBeNull();
            foreach (string empty in new[] { "<Values/>", "<Values></Values>" }) S.Deserialize<ImmutableSortedSetEnvelope>("<Envelope>" + empty + "</Envelope>", context)!.Values.ShouldBeSameAs(ImmutableSortedSet<int>.Empty);
        }
        var oldCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            Comparer<string>.Default.Compare("é", "e\u0301").ShouldBe(0);
            Console.WriteLine($"ImmutableSortedSet finite culture={CultureInfo.CurrentCulture.Name} sortversion={CultureInfo.CurrentCulture.CompareInfo.Version.FullVersion} runtime={Environment.Version} invariantEnv={Environment.GetEnvironmentVariable("DOTNET_SYSTEM_GLOBALIZATION_INVARIANT") ?? "unset"}");
            var cultureSet = S.Deserialize<ImmutableSortedSet<string>>($"<{Root}><Item>é</Item><Item>e&#x301;</Item></{Root}>")!;
            cultureSet.ShouldHaveSingleItem(); (new[] { "é", "e\u0301" }).ShouldContain(cultureSet.ShouldHaveSingleItem());
            var ordinal = ImmutableSortedSet.CreateRange(StringComparer.Ordinal, new[] { "é", "e\u0301" }); ordinal.Count.ShouldBe(2);
            (S.Deserialize<ImmutableSortedSet<string>>(S.Serialize(ordinal))!).ShouldHaveSingleItem();
        }
        finally { CultureInfo.CurrentCulture = oldCulture; }
        var shared = new XmlSerializerOptions(); shared.MakeReadOnly(); var results = new ImmutableSortedSet<int>[12];
        Parallel.For(0, results.Length, i => results[i] = S.Deserialize<ImmutableSortedSet<int>>($"<{Root}><Item>{i}</Item><Item>{i}</Item></{Root}>", shared)!);
        for (int i = 0; i < results.Length; i++) results[i].ToArray().ShouldBe(new[] { i });
        results.Distinct(ReferenceEqualityComparer.Instance).Count().ShouldBe(12);
    }

    [Test]
    public void All_payloads_precede_comparison_and_faults_preserve_shared_security_and_ownership()
    {
        var converter = new RankedConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        converter.OnCompare = () => { converter.Reads.ShouldBe(3); converter.Compares++; };
        var assigned = new List<ImmutableSortedSet<Ranked>>();
        var info = new XmlTypeInfo<ImmutableSortedSetEnvelope>("Envelope", static () => new(), [new XmlPropertyInfo("Ranked", typeof(ImmutableSortedSet<Ranked>), _ => null,
            (_, v) => { converter.Reads.ShouldBe(3); assigned.Add(v.ShouldBeOfType<ImmutableSortedSet<Ranked>>()); })]);
        const string prefix = "<Envelope><Ranked><Item>2:high</Item><Item>1:left</Item><Item>1:right</Item>";
        S.Deserialize(prefix + "</Ranked></Envelope>", options, info);
        var complete = assigned.ShouldHaveSingleItem(); complete.Select(v => v.Rank).ShouldBe(new[] { 1, 2 });
        (new[] { "left", "right" }).ShouldContain(complete.First().Label); complete.Last().Label.ShouldBe("high"); (converter.Compares > 0).ShouldBeTrue();
        assigned.Clear(); converter.Reads = converter.Compares = 0;
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize(prefix.Replace("1:right", "1:bad", StringComparison.Ordinal) + "</Ranked></Envelope>", options, info)).ShouldBeSameAs(converter.BadPayload);
        converter.Reads.ShouldBe(3); converter.Compares.ShouldBe(0); assigned.ShouldBeEmpty(); // duplicate payload not skipped
        converter.Reads = converter.Compares = 0;
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(prefix, options, info)); converter.Compares.ShouldBe(0); assigned.ShouldBeEmpty();
        converter.Reads = converter.Compares = 0; converter.ThrowComparison = true;
        var sortedFailure = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Deserialize(prefix + "</Ranked></Envelope>", options, info));
        sortedFailure.InnerException.ShouldBeSameAs(converter.ComparisonFailure); (converter.Compares > 0).ShouldBeTrue(); assigned.ShouldBeEmpty();
        // Separate native incremental path: not an XML finalization/direct-throw promise.
        var seed = ImmutableSortedSet.Create(new Ranked { Rank = 1 });
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => _ = seed.Add(new Ranked { Rank = 2, OnCompare = () => throw converter.ComparisonFailure })).ShouldBeSameAs(converter.ComparisonFailure);
        converter.ThrowComparison = false; converter.Reads = converter.Compares = 0;
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(prefix + "</Ranked></Envelope><extra/>", options, info)); assigned.ShouldHaveSingleItem();
        var getter = new ImmutableSortedSetEnvelope();
        var getterInfo = new XmlTypeInfo<ImmutableSortedSetEnvelope>("Envelope", () => getter, [new XmlPropertyInfo("Values", typeof(ImmutableSortedSet<int>), o => getter.Values, null)]);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize("<Envelope><Values><Item>1</Item></Values></Envelope>", new XmlSerializerOptions(), getterInfo)); getter.Values!.ToArray().ShouldBe(new[] { 42 });
        var opaque = new WholeConverter(); var opaqueOptions = new XmlSerializerOptions(); opaqueOptions.Converters.Add(opaque);
        S.Deserialize<ImmutableSortedSet<int>>($"<{Root}>opaque</{Root}>", opaqueOptions)!.ToArray().ShouldBe(new[] { 99 });
        S.Serialize(ImmutableSortedSet.Create(1), opaqueOptions).ShouldBe($"<{Root}>opaque</{Root}>");
        S.Deserialize<ImmutableSortedSet<int>>($"<{Root} xmlns:i='{Xsi}' i:nil='true'/>", opaqueOptions).ShouldBeNull(); opaque.Reads.ShouldBe(1);
        // Discovery is not comparability validation: two plain leaves fail only during native sorting.
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Deserialize<ImmutableSortedSet<PlainLeaf>>($"<{Root}><Item><N>1</N></Item><Item><N>2</N></Item></{Root}>"));
        var source = ImmutableSortedSet.Create(1, 2); var original = source;
        var changing = new WriteIntConverter(() => source = ImmutableSortedSet.Create(99)); var changingOptions = new XmlSerializerOptions(); changingOptions.Converters.Add(changing);
        XElement.Parse(S.Serialize(source, changingOptions)).Elements("Item").Select(e => (int)e).ShouldBe(new[] { 1, 2 }); original.ToArray().ShouldBe(new[] { 1, 2 }); source.ToArray().ShouldBe(new[] { 99 });
        var leafA = new Ranked { Rank = 1, Label = "before" }; var leafB = new Ranked { Rank = 2, Label = "before" };
        var leaves = ImmutableSortedSet.Create(leafA, leafB); var leafOptions = new XmlSerializerOptions(); leafOptions.Converters.Add(new WriteRankedConverter(() => leafB.Label = "after"));
        XElement.Parse(S.Serialize(leaves, leafOptions)).Elements("Item").Select(e => e.Value).ShouldBe(new[] { "before", "after" }); // comparison-relevant Rank remains stable
        string wire = $"<{Root}><Item>1</Item></{Root}>";
        S.Deserialize<ImmutableSortedSet<int>>(wire, new XmlSerializerOptions { MaxCharactersInDocument = wire.Length })!.ToArray().ShouldBe(new[] { 1 });
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ImmutableSortedSet<int>>(wire, new XmlSerializerOptions { MaxCharactersInDocument = wire.Length - 1 }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ImmutableSortedSet<ImmutableSortedSet<int>>>($"<{Root}><Item><Item>1</Item></Item></{Root}>", new XmlSerializerOptions { MaxDepth = 2 }));
        foreach (string bad in new[] { $"<{Root} xmlns='urn:wrong'/>", $"<{Root} bad='1'/>", $"<{Root}><x:Item xmlns:x='urn:wrong'>1</x:Item></{Root}>", $"<{Root}><Item>&#0;</Item></{Root}>", wire + "<extra/>", $"<{Root}><Item>1</Item>", $"<{Root} xmlns:i='{Xsi}' i:nil='true'>bad</{Root}>" })
        {
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(bad)); ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ImmutableSortedSet<int>>(input, new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow })); input.CanRead.ShouldBeTrue();
        }
        string dtd = $"<!DOCTYPE {Root} [<!ENTITY e '3'>]><{Root}><Item>&e;</Item></{Root}>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ImmutableSortedSet<int>>(dtd)); S.Deserialize<ImmutableSortedSet<int>>(dtd, new XmlSerializerOptions { AllowDtd = true })!.ToArray().ShouldBe(new[] { 3 });
        foreach (string external in new[] { $"<!DOCTYPE {Root} SYSTEM 'urn:blocked'><{Root}/>", $"<!DOCTYPE {Root} [<!ENTITY e SYSTEM 'urn:blocked'>]><{Root}><Item>&e;</Item></{Root}>" })
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ImmutableSortedSet<int>>(external, new XmlSerializerOptions { AllowDtd = true })).ToString().ShouldContain("External XML entities and DTDs are not permitted.",Shouldly.Case.Sensitive);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ImmutableSortedSet<string>>($"<!DOCTYPE {Root} [<!ENTITY e 'abc'>]><{Root}><Item>&e;</Item></{Root}>", new XmlSerializerOptions { AllowDtd = true, MaxCharactersFromEntities = 2 }));
        var inspect = typeof(S).Assembly.GetType("CoreXml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
        var shape = inspect.Invoke(null, [typeof(ImmutableSortedSet<int>)])!;
        var create = (Func<object>)shape.GetType().GetProperty("Create", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(shape)!;
        var finalizer = (Func<object, object>)shape.GetType().GetProperty("Complete", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(shape)!;
        var stage = create().ShouldBeOfType<List<int>>(); create().ShouldNotBeSameAs(stage); stage.Add(7);
        var finished = finalizer(stage).ShouldBeOfType<ImmutableSortedSet<int>>(); stage.Add(8); finished.ToArray().ShouldBe(new[] { 7 });
    }

    private sealed class RankedConverter : XmlConverter<Ranked>
    {
        internal int Reads, Compares; internal bool ThrowComparison; internal Action? OnCompare;
        internal readonly FormatException BadPayload = new("bad ranked payload");
        internal readonly InvalidOperationException ComparisonFailure = new("native comparison");
        public override Ranked Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options)
        {
            Reads++; var parts = reader.ReadElementContentAsString().Split(':'); int rank = int.Parse(parts[0], CultureInfo.InvariantCulture);
            if (parts.Length != 2 || string.Equals(parts[1], "bad", StringComparison.Ordinal)) throw BadPayload;
            return new Ranked { Rank = rank, Label = parts[1], OnCompare = () => { OnCompare?.Invoke(); if (ThrowComparison) throw ComparisonFailure; } };
        }
        public override void Write(global::CoreXml.CoreXmlWriter writer, Ranked value, XmlSerializerOptions options) => throw new NotSupportedException();
    }
    public sealed class Ranked : IComparable<Ranked>
    {
        public int Rank { get; set; } public string Label { get; set; } = ""; internal Action? OnCompare;
        public int CompareTo(Ranked? other) { OnCompare?.Invoke(); return other is null ? 1 : Rank.CompareTo(other.Rank); }
        public override bool Equals(object? other) => throw new InvalidOperationException("not an equality set");
        public override int GetHashCode() => throw new InvalidOperationException("not a hash set");
    }
    public sealed class PlainLeaf { public int N { get; set; } }
    private sealed class WholeConverter : XmlConverter<ImmutableSortedSet<int>>
    {
        internal int Reads;
        public override ImmutableSortedSet<int> Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; reader.ReadElementContentAsString().ShouldBe("opaque"); return ImmutableSortedSet.Create(99); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, ImmutableSortedSet<int> value, XmlSerializerOptions options) => writer.WriteString("opaque");
    }
    private sealed class WriteIntConverter(Action mutate) : XmlConverter<int>
    {
        public override int Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) => throw new NotSupportedException();
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) { writer.WriteValue(value); mutate(); }
    }
    private sealed class WriteRankedConverter(Action mutate) : XmlConverter<Ranked>
    {
        public override Ranked Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) => throw new NotSupportedException();
        public override void Write(global::CoreXml.CoreXmlWriter writer, Ranked value, XmlSerializerOptions options) { writer.WriteString(value.Label); mutate(); }
    }
}

[XmlRoot("Envelope")]
public sealed class ImmutableSortedSetEnvelope
{
    public ImmutableSortedSet<int>? Values { get; set; } = ImmutableSortedSet.Create(42);
    public ImmutableSortedSet<string?>? Text { get; set; }
    public ImmutableSortedSet<int?>? Numbers { get; set; }
    public ImmutableSortedSet<ImmutableSortedSetLeaf>? Leaves { get; set; }
    public ImmutableSortedSet<ImmutableSortedSet<int>>? Nested { get; set; }
}
public sealed class ImmutableSortedSetLeaf : IComparable<ImmutableSortedSetLeaf>
{
    public int N { get; set; }
    public int CompareTo(ImmutableSortedSetLeaf? other) => other is null ? 1 : N.CompareTo(other.N);
}
[XmlSerializable(typeof(ImmutableSortedSetEnvelope))]
public partial class ImmutableSortedSetDefaultContext : XmlSerializerContext;
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)] [XmlSerializable(typeof(ImmutableSortedSetEnvelope))]
public partial class ImmutableSortedSetMetadataContext : XmlSerializerContext;
