#pragma warning disable MA0002, MA0024 // Tests explicitly verify native BCL default comparer semantics.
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
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class ImmutableSortedSetCollectionTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private const string Root = "ImmutableSortedSet";

    [Fact]
    public void Native_sorting_presence_persistence_and_generated_shapes_use_owned_staging()
    {
        const string items = "<Item>3</Item><Item>1</Item><Item>3</Item><Item>2</Item>";
        string xml = $"<{Root}>{items}</{Root}>";
        var value = S.Deserialize<ImmutableSortedSet<int>>(xml)!;
        Assert.IsType<ImmutableSortedSet<int>>(value); Assert.Equal(new[] { 1, 2, 3 }, value.ToArray());
        Assert.Same(Comparer<int>.Default, value.KeyComparer);
        Assert.Equal(new[] { 1, 2, 3 }, XElement.Parse(S.Serialize(value)).Elements("Item").Select(e => (int)e));
        Assert.Equal(new[] { 1, 2, 3, 9 }, value.Add(9).ToArray()); Assert.Equal(new[] { 1, 3 }, value.Remove(2).ToArray()); Assert.Equal(new[] { 1, 2, 3 }, value.ToArray());
        var reverse = ImmutableSortedSet.CreateRange(Comparer<int>.Create((a, b) => b.CompareTo(a)), new[] { 1, 2, 3 });
        string descending = S.Serialize(reverse);
        Assert.Equal(new[] { 3, 2, 1 }, XElement.Parse(descending).Elements("Item").Select(e => (int)e));
        Assert.Equal(new[] { 1, 2, 3 }, S.Deserialize<ImmutableSortedSet<int>>(descending)!.ToArray()); // comparer not transported
        foreach (string empty in new[] { $"<{Root}/>", $"<{Root}></{Root}>" }) Assert.Same(ImmutableSortedSet<int>.Empty, S.Deserialize<ImmutableSortedSet<int>>(empty));
        Assert.Null(S.Deserialize<ImmutableSortedSet<int>>($"<{Root} xmlns:i='{Xsi}' i:nil='true'/>"));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<ImmutableSortedSet<int>>($"<{Root} xmlns:i='{Xsi}'><Item i:nil='true'/></{Root}>"));
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(ImmutableSortedSetEnvelope))!;
        var manual = new XmlTypeInfo<ImmutableSortedSetEnvelope>("Envelope", static () => new(), reflection.Properties);
        string wrapper = "<Envelope><Values>" + items + "</Values></Envelope>";
        foreach (var info in new XmlTypeInfo[] { reflection, manual, ImmutableSortedSetDefaultContext.Default.ImmutableSortedSetEnvelope, ImmutableSortedSetMetadataContext.Default.ImmutableSortedSetEnvelope })
        {
            var options = new XmlSerializerOptions();
            var a = Assert.IsType<ImmutableSortedSetEnvelope>(S.Deserialize(wrapper, options, info));
            var b = Assert.IsType<ImmutableSortedSetEnvelope>(S.Deserialize(wrapper.AsSpan(), options, info));
            Assert.Equal(new[] { 1, 2, 3 }, a.Values!.ToArray()); Assert.Equal(new[] { 1, 2, 3 }, b.Values!.ToArray()); Assert.NotSame(a.Values, b.Values);
            Assert.Equal(new[] { 1, 2, 3 }, Assert.IsType<ImmutableSortedSetEnvelope>(S.Deserialize(Encoding.UTF8.GetBytes(wrapper).AsSpan(), options, info)).Values!.ToArray());
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(wrapper));
            var fromStream = Assert.IsType<ImmutableSortedSetEnvelope>(S.Deserialize(input, options, info)); Assert.True(input.CanRead);
            using var output = new MemoryStream(); S.Serialize(output, fromStream, options, info); Assert.True(output.CanWrite);
            Assert.Equal(new[] { 1, 2, 3 }, XElement.Parse(Encoding.UTF8.GetString(output.ToArray())).Element("Values")!.Elements("Item").Select(e => (int)e));
        }
        foreach (XmlSerializerContext context in new XmlSerializerContext[] { ImmutableSortedSetDefaultContext.Default, ImmutableSortedSetMetadataContext.Default })
        {
            const string fixture = "<Envelope xmlns:i='http://www.w3.org/2001/XMLSchema-instance'><Values><Item>3</Item><Item>1</Item><Item>3</Item><Item>2</Item></Values><Text><Item>z</Item><Item i:nil='true'/><Item/><Item>z</Item></Text><Numbers><Item>4</Item><Item i:nil='true'/><Item>4</Item></Numbers><Leaves><Item><N>7</N></Item><Item><N>6</N></Item></Leaves><Nested><Item><Item>9</Item><Item>8</Item></Item></Nested></Envelope>";
            var model = S.Deserialize<ImmutableSortedSetEnvelope>(fixture, context)!;
            Assert.Equal(new[] { 1, 2, 3 }, model.Values!.ToArray()); Assert.Equal(new string?[] { null, "", "z" }, model.Text!.ToArray()); Assert.Equal(new int?[] { null, 4 }, model.Numbers!.ToArray());
            Assert.Equal(new[] { 6, 7 }, model.Leaves!.Select(v => v.N)); Assert.NotNull(context.GetTypeInfo(typeof(ImmutableSortedSetLeaf)));
            Assert.Equal(new[] { 8, 9 }, Assert.Single(model.Nested!).ToArray()); // one nested value needs no set-to-set comparison
            var again = S.Deserialize<ImmutableSortedSetEnvelope>(S.SerializeToUtf8Bytes(model, context).AsSpan(), context)!; Assert.Equal(new[] { 1, 2, 3 }, again.Values!.ToArray());
            Assert.Equal(new[] { 42 }, S.Deserialize<ImmutableSortedSetEnvelope>("<Envelope/>", context)!.Values!.ToArray());
            Assert.Null(S.Deserialize<ImmutableSortedSetEnvelope>($"<Envelope xmlns:i='{Xsi}'><Values i:nil='true'/></Envelope>", context)!.Values);
            foreach (string empty in new[] { "<Values/>", "<Values></Values>" }) Assert.Same(ImmutableSortedSet<int>.Empty, S.Deserialize<ImmutableSortedSetEnvelope>("<Envelope>" + empty + "</Envelope>", context)!.Values);
        }
        var oldCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            Assert.Equal(0, Comparer<string>.Default.Compare("é", "e\u0301"));
            Console.WriteLine($"ImmutableSortedSet finite culture={CultureInfo.CurrentCulture.Name} sortversion={CultureInfo.CurrentCulture.CompareInfo.Version.FullVersion} runtime={Environment.Version} invariantEnv={Environment.GetEnvironmentVariable("DOTNET_SYSTEM_GLOBALIZATION_INVARIANT") ?? "unset"}");
            var cultureSet = S.Deserialize<ImmutableSortedSet<string>>($"<{Root}><Item>é</Item><Item>e&#x301;</Item></{Root}>")!;
            Assert.Single(cultureSet); Assert.Contains(Assert.Single(cultureSet), new[] { "é", "e\u0301" });
            var ordinal = ImmutableSortedSet.CreateRange(StringComparer.Ordinal, new[] { "é", "e\u0301" }); Assert.Equal(2, ordinal.Count);
            Assert.Single(S.Deserialize<ImmutableSortedSet<string>>(S.Serialize(ordinal))!);
        }
        finally { CultureInfo.CurrentCulture = oldCulture; }
        var shared = new XmlSerializerOptions(); shared.MakeReadOnly(); var results = new ImmutableSortedSet<int>[12];
        Parallel.For(0, results.Length, i => results[i] = S.Deserialize<ImmutableSortedSet<int>>($"<{Root}><Item>{i}</Item><Item>{i}</Item></{Root}>", shared)!);
        for (int i = 0; i < results.Length; i++) Assert.Equal(new[] { i }, results[i].ToArray());
        Assert.Equal(12, results.Distinct(ReferenceEqualityComparer.Instance).Count());
    }

    [Fact]
    public void All_payloads_precede_comparison_and_faults_preserve_shared_security_and_ownership()
    {
        var converter = new RankedConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        converter.OnCompare = () => { Assert.Equal(3, converter.Reads); converter.Compares++; };
        var assigned = new List<ImmutableSortedSet<Ranked>>();
        var info = new XmlTypeInfo<ImmutableSortedSetEnvelope>("Envelope", static () => new(), [new XmlPropertyInfo("Ranked", typeof(ImmutableSortedSet<Ranked>), _ => null,
            (_, v) => { Assert.Equal(3, converter.Reads); assigned.Add(Assert.IsType<ImmutableSortedSet<Ranked>>(v)); })]);
        const string prefix = "<Envelope><Ranked><Item>2:high</Item><Item>1:left</Item><Item>1:right</Item>";
        S.Deserialize(prefix + "</Ranked></Envelope>", options, info);
        var complete = Assert.Single(assigned); Assert.Equal(new[] { 1, 2 }, complete.Select(v => v.Rank));
        Assert.Contains(complete.First().Label, new[] { "left", "right" }); Assert.Equal("high", complete.Last().Label); Assert.True(converter.Compares > 0);
        assigned.Clear(); converter.Reads = converter.Compares = 0;
        Assert.Same(converter.BadPayload, Assert.Throws<FormatException>(() => S.Deserialize(prefix.Replace("1:right", "1:bad", StringComparison.Ordinal) + "</Ranked></Envelope>", options, info)));
        Assert.Equal(3, converter.Reads); Assert.Equal(0, converter.Compares); Assert.Empty(assigned); // duplicate payload not skipped
        converter.Reads = converter.Compares = 0;
        Assert.Throws<XmlProcessingException>(() => S.Deserialize(prefix, options, info)); Assert.Equal(0, converter.Compares); Assert.Empty(assigned);
        converter.Reads = converter.Compares = 0; converter.ThrowComparison = true;
        var sortedFailure = Assert.Throws<InvalidOperationException>(() => S.Deserialize(prefix + "</Ranked></Envelope>", options, info));
        Assert.Same(converter.ComparisonFailure, sortedFailure.InnerException); Assert.True(converter.Compares > 0); Assert.Empty(assigned);
        // Separate native incremental path: not an XML finalization/direct-throw promise.
        var seed = ImmutableSortedSet.Create(new Ranked { Rank = 1 });
        Assert.Same(converter.ComparisonFailure, Assert.Throws<InvalidOperationException>(() => seed.Add(new Ranked { Rank = 2, OnCompare = () => throw converter.ComparisonFailure })));
        converter.ThrowComparison = false; converter.Reads = converter.Compares = 0;
        Assert.Throws<XmlProcessingException>(() => S.Deserialize(prefix + "</Ranked></Envelope><extra/>", options, info)); Assert.Single(assigned);
        var getter = new ImmutableSortedSetEnvelope();
        var getterInfo = new XmlTypeInfo<ImmutableSortedSetEnvelope>("Envelope", () => getter, [new XmlPropertyInfo("Values", typeof(ImmutableSortedSet<int>), o => getter.Values, null)]);
        Assert.Throws<NotSupportedException>(() => S.Deserialize("<Envelope><Values><Item>1</Item></Values></Envelope>", new XmlSerializerOptions(), getterInfo)); Assert.Equal(new[] { 42 }, getter.Values!.ToArray());
        var opaque = new WholeConverter(); var opaqueOptions = new XmlSerializerOptions(); opaqueOptions.Converters.Add(opaque);
        Assert.Equal(new[] { 99 }, S.Deserialize<ImmutableSortedSet<int>>($"<{Root}>opaque</{Root}>", opaqueOptions)!.ToArray());
        Assert.Equal($"<{Root}>opaque</{Root}>", S.Serialize(ImmutableSortedSet.Create(1), opaqueOptions));
        Assert.Null(S.Deserialize<ImmutableSortedSet<int>>($"<{Root} xmlns:i='{Xsi}' i:nil='true'/>", opaqueOptions)); Assert.Equal(1, opaque.Reads);
        // Discovery is not comparability validation: two plain leaves fail only during native sorting.
        Assert.Throws<InvalidOperationException>(() => S.Deserialize<ImmutableSortedSet<PlainLeaf>>($"<{Root}><Item><N>1</N></Item><Item><N>2</N></Item></{Root}>"));
        var source = ImmutableSortedSet.Create(1, 2); var original = source;
        var changing = new WriteIntConverter(() => source = ImmutableSortedSet.Create(99)); var changingOptions = new XmlSerializerOptions(); changingOptions.Converters.Add(changing);
        Assert.Equal(new[] { 1, 2 }, XElement.Parse(S.Serialize(source, changingOptions)).Elements("Item").Select(e => (int)e)); Assert.Equal(new[] { 1, 2 }, original.ToArray()); Assert.Equal(new[] { 99 }, source.ToArray());
        var leafA = new Ranked { Rank = 1, Label = "before" }; var leafB = new Ranked { Rank = 2, Label = "before" };
        var leaves = ImmutableSortedSet.Create(leafA, leafB); var leafOptions = new XmlSerializerOptions(); leafOptions.Converters.Add(new WriteRankedConverter(() => leafB.Label = "after"));
        Assert.Equal(new[] { "before", "after" }, XElement.Parse(S.Serialize(leaves, leafOptions)).Elements("Item").Select(e => e.Value)); // comparison-relevant Rank remains stable
        string wire = $"<{Root}><Item>1</Item></{Root}>";
        Assert.Equal(new[] { 1 }, S.Deserialize<ImmutableSortedSet<int>>(wire, new XmlSerializerOptions { MaxCharactersInDocument = wire.Length })!.ToArray());
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<ImmutableSortedSet<int>>(wire, new XmlSerializerOptions { MaxCharactersInDocument = wire.Length - 1 }));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<ImmutableSortedSet<ImmutableSortedSet<int>>>($"<{Root}><Item><Item>1</Item></Item></{Root}>", new XmlSerializerOptions { MaxDepth = 2 }));
        foreach (string bad in new[] { $"<{Root} xmlns='urn:wrong'/>", $"<{Root} bad='1'/>", $"<{Root}><x:Item xmlns:x='urn:wrong'>1</x:Item></{Root}>", $"<{Root}><Item>&#0;</Item></{Root}>", wire + "<extra/>", $"<{Root}><Item>1</Item>", $"<{Root} xmlns:i='{Xsi}' i:nil='true'>bad</{Root}>" })
        {
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(bad)); Assert.Throws<XmlProcessingException>(() => S.Deserialize<ImmutableSortedSet<int>>(input, new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow })); Assert.True(input.CanRead);
        }
        string dtd = $"<!DOCTYPE {Root} [<!ENTITY e '3'>]><{Root}><Item>&e;</Item></{Root}>";
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<ImmutableSortedSet<int>>(dtd)); Assert.Equal(new[] { 3 }, S.Deserialize<ImmutableSortedSet<int>>(dtd, new XmlSerializerOptions { AllowDtd = true })!.ToArray());
        foreach (string external in new[] { $"<!DOCTYPE {Root} SYSTEM 'urn:blocked'><{Root}/>", $"<!DOCTYPE {Root} [<!ENTITY e SYSTEM 'urn:blocked'>]><{Root}><Item>&e;</Item></{Root}>" })
            Assert.Contains("External XML entities and DTDs are not permitted.", Assert.Throws<XmlProcessingException>(() => S.Deserialize<ImmutableSortedSet<int>>(external, new XmlSerializerOptions { AllowDtd = true })).ToString());
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<ImmutableSortedSet<string>>($"<!DOCTYPE {Root} [<!ENTITY e 'abc'>]><{Root}><Item>&e;</Item></{Root}>", new XmlSerializerOptions { AllowDtd = true, MaxCharactersFromEntities = 2 }));
        var inspect = typeof(S).Assembly.GetType("System.Text.Xml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
        var shape = inspect.Invoke(null, [typeof(ImmutableSortedSet<int>)])!;
        var create = (Func<object>)shape.GetType().GetProperty("Create", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(shape)!;
        var finalizer = (Func<object, object>)shape.GetType().GetProperty("Complete", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(shape)!;
        var stage = Assert.IsType<List<int>>(create()); Assert.NotSame(stage, create()); stage.Add(7);
        var finished = Assert.IsType<ImmutableSortedSet<int>>(finalizer(stage)); stage.Add(8); Assert.Equal(new[] { 7 }, finished.ToArray());
    }

    private sealed class RankedConverter : XmlConverter<Ranked>
    {
        internal int Reads, Compares; internal bool ThrowComparison; internal Action? OnCompare;
        internal readonly FormatException BadPayload = new("bad ranked payload");
        internal readonly InvalidOperationException ComparisonFailure = new("native comparison");
        public override Ranked Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options)
        {
            Reads++; var parts = reader.ReadElementContentAsString().Split(':'); int rank = int.Parse(parts[0], CultureInfo.InvariantCulture);
            if (parts.Length != 2 || string.Equals(parts[1], "bad", StringComparison.Ordinal)) throw BadPayload;
            return new Ranked { Rank = rank, Label = parts[1], OnCompare = () => { OnCompare?.Invoke(); if (ThrowComparison) throw ComparisonFailure; } };
        }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, Ranked value, XmlSerializerOptions options) => throw new NotSupportedException();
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
        public override ImmutableSortedSet<int> Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; Assert.Equal("opaque", reader.ReadElementContentAsString()); return ImmutableSortedSet.Create(99); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, ImmutableSortedSet<int> value, XmlSerializerOptions options) => writer.WriteString("opaque");
    }
    private sealed class WriteIntConverter(Action mutate) : XmlConverter<int>
    {
        public override int Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) => throw new NotSupportedException();
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) { writer.WriteValue(value); mutate(); }
    }
    private sealed class WriteRankedConverter(Action mutate) : XmlConverter<Ranked>
    {
        public override Ranked Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) => throw new NotSupportedException();
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, Ranked value, XmlSerializerOptions options) { writer.WriteString(value.Label); mutate(); }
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
