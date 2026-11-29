using System.Collections;
using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using System.Xml.Linq;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class ImmutableArrayCollectionTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private const string Root = "ImmutableArray";
    private static Type Target(bool nullable) => nullable ? typeof(ImmutableArray<int>?) : typeof(ImmutableArray<int>);
    private static ImmutableArray<int> Values(object? value)
    {
        var array = Assert.IsType<ImmutableArray<int>>(value);
        Assert.False(array.IsDefault); return array;
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Initialized_nullable_and_nonnullable_arrays_use_ordered_owned_Item_values(bool nullable)
    {
        const string items = "<Item>1</Item><Item>2</Item><Item>1</Item>";
        string xml = $"<{Root}>{items}</{Root}>";
        Type type = Target(nullable);
        Assert.Equal(new[] { 1, 2, 1 }, Values(S.Deserialize(xml, type)).ToArray());
        Assert.Equal(new[] { 1, 2, 1 }, S.Deserialize<ImmutableArray<int>>(xml).ToArray());
        Assert.Equal(new[] { 1, 2, 1 }, S.Deserialize<ImmutableArray<int>?>(xml)!.Value.ToArray());
        var read = Values(S.Deserialize(xml, type));
        Assert.Equal(new[] { 1, 2, 1 }, XElement.Parse(S.Serialize(read, type)).Elements("Item").Select(e => (int)e));
        Assert.Equal(new[] { 1, 2, 1, 9 }, read.Add(9).ToArray());
        Assert.Equal(new[] { 1, 2, 1 }, read.ToArray());
        Assert.Throws<NotSupportedException>(() => ((IList<int>)read).Add(9));
        foreach (string empty in new[] { $"<{Root}/>", $"<{Root}></{Root}>" }) Assert.Empty(Values(S.Deserialize(empty, type)));
        string member = nullable ? "Maybe" : "Values";
        string wrapper = $"<Envelope><{member}>{items}</{member}></Envelope>";
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(ImmutableArrayEnvelope))!;
        var manual = new XmlTypeInfo<ImmutableArrayEnvelope>("Envelope", static () => new(), reflection.Properties);
        foreach (var info in new XmlTypeInfo[] { reflection, manual, ImmutableArrayDefaultContext.Default.ImmutableArrayEnvelope, ImmutableArrayMetadataContext.Default.ImmutableArrayEnvelope })
        {
            var options = new XmlSerializerOptions();
            ImmutableArray<int> Get(ImmutableArrayEnvelope v) { if (nullable) Assert.True(v.Maybe.HasValue); return nullable ? v.Maybe!.Value : v.Values; }
            var a = Get(Assert.IsType<ImmutableArrayEnvelope>(S.Deserialize(wrapper, options, info)));
            var b = Get(Assert.IsType<ImmutableArrayEnvelope>(S.Deserialize(wrapper.AsSpan(), options, info)));
            Assert.Equal(new[] { 1, 2, 1 }, a.ToArray()); Assert.Equal(new[] { 1, 2, 1 }, b.ToArray());
            Assert.NotSame(ImmutableCollectionsMarshal.AsArray(a), ImmutableCollectionsMarshal.AsArray(b));
            Assert.Equal(new[] { 1, 2, 1 }, Get(Assert.IsType<ImmutableArrayEnvelope>(S.Deserialize(Encoding.UTF8.GetBytes(wrapper).AsSpan(), options, info))).ToArray());
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(wrapper));
            var value = Assert.IsType<ImmutableArrayEnvelope>(S.Deserialize(input, options, info)); Assert.True(input.CanRead);
            using var output = new MemoryStream(); S.Serialize(output, value, options, info); Assert.True(output.CanWrite);
            Assert.Equal(new[] { 1, 2, 1 }, XElement.Parse(Encoding.UTF8.GetString(output.ToArray())).Element(member)!.Elements("Item").Select(e => (int)e));
            foreach (string empty in new[] { $"<{member}/>", $"<{member}></{member}>" })
            {
                var initialized = Get(Assert.IsType<ImmutableArrayEnvelope>(S.Deserialize("<Envelope>" + empty + "</Envelope>", options, info)));
                Assert.False(initialized.IsDefault); Assert.Empty(initialized);
            }
        }
        foreach (XmlSerializerContext context in new XmlSerializerContext[] { ImmutableArrayDefaultContext.Default, ImmutableArrayMetadataContext.Default })
        {
            const string fixture = "<Envelope xmlns:i='http://www.w3.org/2001/XMLSchema-instance'><Values><Item>1</Item><Item>2</Item><Item>1</Item></Values><Maybe><Item>3</Item></Maybe><Text><Item>a</Item><Item i:nil='true'/><Item/><Item>a</Item></Text><Numbers><Item>4</Item><Item i:nil='true'/><Item>4</Item></Numbers><Leaves><Item><N>7</N></Item></Leaves><Nested><Item><Item>8</Item><Item>9</Item></Item><Item i:nil='true'/><Item/></Nested><Bytes><Item>0</Item><Item>255</Item></Bytes></Envelope>";
            var value = S.Deserialize<ImmutableArrayEnvelope>(fixture, context)!;
            Assert.Equal(new[] { 1, 2, 1 }, value.Values.ToArray()); Assert.Equal(new[] { 3 }, value.Maybe!.Value.ToArray());
            Assert.Equal(new string?[] { "a", null, "", "a" }, value.Text.ToArray()); Assert.Equal(new int?[] { 4, null, 4 }, value.Numbers.ToArray());
            Assert.Equal(7, Assert.Single(value.Leaves).N); Assert.NotNull(context.GetTypeInfo(typeof(ImmutableArrayLeaf)));
            Assert.Equal(new[] { 8, 9 }, value.Nested[0]!.Value.ToArray()); Assert.Null(value.Nested[1]); Assert.False(value.Nested[2]!.Value.IsDefault); Assert.Empty(value.Nested[2]!.Value);
            Assert.Equal(new byte[] { 0, 255 }, value.Bytes.ToArray());
            var wire = XElement.Parse(S.Serialize(value, context)); Assert.Equal(new[] { 0, 255 }, wire.Element("Bytes")!.Elements("Item").Select(e => (int)e));
            var again = S.Deserialize<ImmutableArrayEnvelope>(S.SerializeToUtf8Bytes(value, context).AsSpan(), context)!;
            Assert.Equal(new[] { 1, 2, 1 }, again.Values.ToArray()); Assert.Equal(new[] { 8, 9 }, again.Nested[0]!.Value.ToArray());
            var absent = S.Deserialize<ImmutableArrayDefaults>("<Defaults/>", context)!;
            Assert.True(absent.Values.IsDefault); Assert.True(absent.Maybe.HasValue); Assert.True(absent.Maybe!.Value.IsDefault);
            Assert.Throws<InvalidOperationException>(() => S.Serialize(absent, context));
            var missing = S.Deserialize<ImmutableArrayEnvelope>("<Envelope/>", context)!;
            Assert.Equal(new[] { 42 }, missing.Values.ToArray()); Assert.Equal(new[] { 43 }, missing.Maybe!.Value.ToArray());
        }
        var shared = new XmlSerializerOptions(); shared.MakeReadOnly(); var results = new ImmutableArray<int>[12];
        Parallel.For(0, results.Length, i => results[i] = Values(S.Deserialize($"<{Root}><Item>{i}</Item></{Root}>", type, shared)));
        for (int i = 0; i < results.Length; i++) Assert.Equal(new[] { i }, results[i].ToArray());
        Assert.Equal(12, results.Select(a => ImmutableCollectionsMarshal.AsArray(a)).Distinct(ReferenceEqualityComparer.Instance).Count());
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Presence_converters_staging_effects_and_security_are_not_simplified(bool nullable)
    {
        Type type = Target(nullable); string nil = $"<{Root} xmlns:i='{Xsi}' i:nil='true'/>";
        if (nullable) Assert.Null(S.Deserialize(nil, type)); else Assert.Throws<XmlProcessingException>(() => S.Deserialize(nil, type));
        Assert.Throws<InvalidOperationException>(() => S.Serialize(default(ImmutableArray<int>), type));
        if (nullable) Assert.True(XElement.Parse(S.Serialize((object?)null, type)).Attribute(XName.Get("nil", Xsi))!.Value == "true");
        else Assert.Throws<InvalidOperationException>(() => S.Serialize((object?)null, type));
        var whole = new WholeConverter<ImmutableArray<int>>(ImmutableArray.Create(99));
        var maybe = new WholeConverter<ImmutableArray<int>?>(ImmutableArray.Create(98));
        var options = new XmlSerializerOptions(); options.Converters.Add(whole); options.Converters.Add(maybe);
        string opaque = $"<{Root}>opaque</{Root}>";
        Assert.Equal(new[] { nullable ? 98 : 99 }, Values(S.Deserialize(opaque, type, options)).ToArray());
        Assert.Equal(opaque, S.Serialize(ImmutableArray.Create(1), type, options));
        Assert.Equal(nullable ? 0 : 1, whole.Reads); Assert.Equal(nullable ? 1 : 0, maybe.Reads);
        if (nullable) { Assert.Null(S.Deserialize(nil, type, options)); Assert.Equal(1, maybe.Reads); }
        // Declared nullable converter lookup is exact, not implicit reuse of an underlying converter.
        var underlyingOnly = new XmlSerializerOptions(); var unused = new WholeConverter<ImmutableArray<int>>(ImmutableArray.Create(97)); underlyingOnly.Converters.Add(unused);
        Assert.Equal(new[] { 5 }, Values(S.Deserialize($"<{Root}><Item>5</Item></{Root}>", typeof(ImmutableArray<int>?), underlyingOnly)).ToArray()); Assert.Equal(0, unused.Reads);
        string member = nullable ? "Maybe" : "Values";
        var child = new IntConverter(); var itemOptions = new XmlSerializerOptions(); itemOptions.Converters.Add(child);
        var assigned = new List<object>();
        var info = new XmlTypeInfo<ImmutableArrayEnvelope>("Envelope", static () => new(), [new XmlPropertyInfo(member, type, o => ((ImmutableArrayEnvelope)o).Values, (o, v) => { Assert.Equal(3, child.Reads); assigned.Add(v!); })]);
        string prefix = $"<Envelope><{member}><Item>1</Item><Item>2</Item><Item>1</Item>";
        S.Deserialize(prefix + $"</{member}></Envelope>", itemOptions, info); Assert.Equal(new[] { 1, 2, 1 }, Values(Assert.Single(assigned)).ToArray());
        assigned.Clear(); child.Reads = 0; child.FailAt = 2;
        Assert.Same(child.Failure, Assert.Throws<InvalidOperationException>(() => S.Deserialize(prefix + $"</{member}></Envelope>", itemOptions, info))); Assert.Empty(assigned);
        child.FailAt = 0; child.Reads = 0; Assert.Throws<XmlProcessingException>(() => S.Deserialize(prefix, itemOptions, info)); Assert.Empty(assigned);
        child.Reads = 0; Assert.Throws<XmlProcessingException>(() => S.Deserialize(prefix + $"</{member}></Envelope><extra/>", itemOptions, info)); Assert.Single(assigned);
        var getter = new ImmutableArrayEnvelope();
        var getterInfo = new XmlTypeInfo<ImmutableArrayEnvelope>("Envelope", () => getter, [new XmlPropertyInfo(member, type, o => getter.Values, null)]);
        Assert.Throws<NotSupportedException>(() => S.Deserialize(prefix + $"</{member}></Envelope>", new XmlSerializerOptions(), getterInfo)); Assert.Equal(new[] { 42 }, getter.Values.ToArray());
        var leaves = ImmutableArray.Create(new ImmutableArrayLeaf { N = 1 }, new ImmutableArrayLeaf { N = 2 });
        var leafOptions = new XmlSerializerOptions(); leafOptions.Converters.Add(new LeafConverter(() => leaves[1].N = 9));
        Assert.Equal(new[] { 1, 9 }, XElement.Parse(S.Serialize(leaves, leafOptions)).Elements("Item").Select(e => (int)e.Element("N")!));
        var source = ImmutableArray.Create(1, 2); var original = source; var changing = new IntConverter { OnWrite = () => source = ImmutableArray.Create(99) };
        var changingOptions = new XmlSerializerOptions(); changingOptions.Converters.Add(changing);
        Assert.Equal(new[] { 1, 2 }, XElement.Parse(S.Serialize(source, changingOptions)).Elements("Item").Select(e => (int)e)); Assert.Equal(new[] { 99 }, source.ToArray()); Assert.Equal(new[] { 1, 2 }, original.ToArray());
        string wire = $"<{Root}><Item>1</Item></{Root}>";
        Assert.Equal(new[] { 1 }, Values(S.Deserialize(wire, type, new XmlSerializerOptions { MaxCharactersInDocument = wire.Length })).ToArray());
        Assert.Throws<XmlProcessingException>(() => S.Deserialize(wire, type, new XmlSerializerOptions { MaxCharactersInDocument = wire.Length - 1 }));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize($"<{Root}><Item><Item>1</Item></Item></{Root}>", typeof(ImmutableArray<ImmutableArray<int>>), new XmlSerializerOptions { MaxDepth = 2 }));
        foreach (string bad in new[] { $"<{Root} xmlns='urn:wrong'/>", $"<{Root} bad='1'/>", $"<{Root}><x:Item xmlns:x='urn:wrong'>1</x:Item></{Root}>", $"<{Root}><Item>&#0;</Item></{Root}>", wire + "<extra/>", $"<{Root}><Item>1</Item>", $"<{Root} xmlns:i='{Xsi}' i:nil='true'>bad</{Root}>" })
        {
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(bad)); Assert.Throws<XmlProcessingException>(() => S.Deserialize(input, type, new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow })); Assert.True(input.CanRead);
        }
        string dtd = $"<!DOCTYPE {Root} [<!ENTITY e '3'>]><{Root}><Item>&e;</Item></{Root}>";
        Assert.Throws<XmlProcessingException>(() => S.Deserialize(dtd, type)); Assert.Equal(new[] { 3 }, Values(S.Deserialize(dtd, type, new XmlSerializerOptions { AllowDtd = true })).ToArray());
        foreach (string external in new[] { $"<!DOCTYPE {Root} SYSTEM 'urn:blocked'><{Root}/>", $"<!DOCTYPE {Root} [<!ENTITY e SYSTEM 'urn:blocked'>]><{Root}><Item>&e;</Item></{Root}>" })
            Assert.Contains("External XML entities and DTDs are not permitted.", Assert.Throws<XmlProcessingException>(() => S.Deserialize(external, type, new XmlSerializerOptions { AllowDtd = true })).ToString());
        Assert.Throws<XmlProcessingException>(() => S.Deserialize($"<!DOCTYPE {Root} [<!ENTITY e 'abc'>]><{Root}><Item>&e;</Item></{Root}>", typeof(ImmutableArray<string>), new XmlSerializerOptions { AllowDtd = true, MaxCharactersFromEntities = 2 }));
        // Inspect owned stage/finalization for nullable and nonnullable closed roots, without publishing the stage.
        var inspect = typeof(S).Assembly.GetType("System.Text.Xml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
        var shape = inspect.Invoke(null, [type])!;
        var create = (Func<object>)shape.GetType().GetProperty("Create", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(shape)!;
        var complete = (Func<object, object>)shape.GetType().GetProperty("Complete", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(shape)!;
        object a = create(); Assert.IsType<List<int>>(a); Assert.NotSame(a, create()); ((IList)a).Add(7);
        var completed = Values(complete(a)); ((IList)a).Add(8); Assert.Equal(new[] { 7 }, completed.ToArray());
    }

    private sealed class IntConverter : XmlConverter<int>
    {
        internal int Reads, FailAt; internal Action? OnWrite; internal readonly InvalidOperationException Failure = new("child conversion");
        public override int Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; if (Reads == FailAt) throw Failure; return reader.ReadElementContentAsInt(); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) { OnWrite?.Invoke(); writer.WriteValue(value); }
    }
    private sealed class WholeConverter<T>(T result) : XmlConverter<T>
    {
        internal int Reads;
        public override T Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; Assert.Equal("opaque", reader.ReadElementContentAsString()); return result; }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, T value, XmlSerializerOptions options) => writer.WriteString("opaque");
    }
    private sealed class LeafConverter(Action mutate) : XmlConverter<ImmutableArrayLeaf>
    {
        public override ImmutableArrayLeaf Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) => throw new NotSupportedException();
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, ImmutableArrayLeaf value, XmlSerializerOptions options) { writer.WriteElementString("N", value.N.ToString(System.Globalization.CultureInfo.InvariantCulture)); mutate(); }
    }
}

[XmlRoot("Envelope")]
public sealed class ImmutableArrayEnvelope
{
    public ImmutableArray<int> Values { get; set; } = ImmutableArray.Create(42);
    public ImmutableArray<int>? Maybe { get; set; } = ImmutableArray.Create(43);
    public ImmutableArray<string?> Text { get; set; } = [];
    public ImmutableArray<int?> Numbers { get; set; } = [];
    public ImmutableArray<ImmutableArrayLeaf> Leaves { get; set; } = [];
    public ImmutableArray<ImmutableArray<int>?> Nested { get; set; } = [];
    public ImmutableArray<byte> Bytes { get; set; } = [];
}
[XmlRoot("Defaults")]
public sealed class ImmutableArrayDefaults
{
    public ImmutableArray<int> Values { get; set; }
    public ImmutableArray<int>? Maybe { get; set; } = default(ImmutableArray<int>);
}
public sealed class ImmutableArrayLeaf { public int N { get; set; } }
[XmlSerializable(typeof(ImmutableArrayEnvelope))] [XmlSerializable(typeof(ImmutableArrayDefaults))]
public partial class ImmutableArrayDefaultContext : XmlSerializerContext;
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(ImmutableArrayEnvelope))] [XmlSerializable(typeof(ImmutableArrayDefaults))]
public partial class ImmutableArrayMetadataContext : XmlSerializerContext;
