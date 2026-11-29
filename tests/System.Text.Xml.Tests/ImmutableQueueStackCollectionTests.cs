using System.Collections;
using System.Collections.Immutable;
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

public sealed class ImmutableQueueStackCollectionTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private static Type Definition(bool stack) => stack ? typeof(ImmutableStack<>) : typeof(ImmutableQueue<>);
    private static string Root(bool stack) => stack ? "ImmutableStack" : "ImmutableQueue";
    private static int[] Expected(bool stack) => stack ? [3, 2, 1] : [1, 2, 3];
    private static void Sequence<T>(bool stack, object value, params T[] expected)
    {
        Assert.IsType(Definition(stack).MakeGenericType(typeof(T)), value);
        Assert.Equal(expected, ((IEnumerable<T>)value).ToArray());
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Native_order_and_persistence_are_explicit_across_metadata_and_transports(bool stack)
    {
        string root = Root(stack), member = stack ? "Stack" : "Queue";
        Type type = Definition(stack).MakeGenericType(typeof(int));
        string items = "<Item>1</Item><Item>2</Item><Item>3</Item>";
        string xml = $"<{root}>{items}</{root}>";
        var first = S.Deserialize(xml, type)!;
        if (!stack)
        {
            // Finite .NET10 native representation check: first enumeration initializes lazy reversal.
            var field = type.GetField("_backwardsReversed", BindingFlags.NonPublic | BindingFlags.Instance)!;
            Assert.Null(field.GetValue(first));
            var enumerator = ((IEnumerable<int>)first).GetEnumerator();
            using (enumerator) { Assert.True(enumerator.MoveNext()); Assert.NotNull(field.GetValue(first)); }
        }
        Sequence(stack, first, Expected(stack));
        if (stack)
        {
            var original = Assert.IsType<ImmutableStack<int>>(first);
            Assert.Equal(3, original.Peek()); Sequence(true, original.Pop(), 2, 1);
            Sequence(true, original.Push(9), 9, 3, 2, 1); Sequence(true, original, 3, 2, 1);
        }
        else
        {
            var original = Assert.IsType<ImmutableQueue<int>>(first);
            Assert.Equal(1, original.Peek()); Sequence(false, original.Dequeue(), 2, 3);
            Sequence(false, original.Enqueue(9), 1, 2, 3, 9); Sequence(false, original, 1, 2, 3);
        }
        var serialized = S.Serialize(first, type);
        Assert.Equal(Expected(stack), XElement.Parse(serialized).Elements("Item").Select(e => (int)e));
        Sequence(stack, S.Deserialize(serialized, type)!, 1, 2, 3); // Stack reverses again, not an order-preserving roundtrip.
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(ImmutableQueueStackEnvelope))!;
        var manual = new XmlTypeInfo<ImmutableQueueStackEnvelope>("Envelope", static () => new(), reflection.Properties);
        string wrapper = $"<Envelope><{member}>{items}</{member}></Envelope>";
        foreach (var info in new XmlTypeInfo[] { reflection, manual, ImmutableQueueStackDefaultContext.Default.ImmutableQueueStackEnvelope, ImmutableQueueStackMetadataContext.Default.ImmutableQueueStackEnvelope })
        {
            var options = new XmlSerializerOptions();
            object Get(ImmutableQueueStackEnvelope value) => stack ? value.Stack! : value.Queue!;
            var a = Assert.IsType<ImmutableQueueStackEnvelope>(S.Deserialize(wrapper, options, info));
            var b = Assert.IsType<ImmutableQueueStackEnvelope>(S.Deserialize(wrapper.AsSpan(), options, info));
            Sequence(stack, Get(a), Expected(stack)); Sequence(stack, Get(b), Expected(stack)); Assert.NotSame(Get(a), Get(b));
            Sequence(stack, Get(Assert.IsType<ImmutableQueueStackEnvelope>(S.Deserialize(Encoding.UTF8.GetBytes(wrapper).AsSpan(), options, info))), Expected(stack));
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(wrapper));
            Sequence(stack, Get(Assert.IsType<ImmutableQueueStackEnvelope>(S.Deserialize(input, options, info))), Expected(stack)); Assert.True(input.CanRead);
            using var output = new MemoryStream(); S.Serialize(output, a, options, info); Assert.True(output.CanWrite);
            Assert.Equal(Expected(stack), XElement.Parse(Encoding.UTF8.GetString(output.ToArray())).Element(member)!.Elements("Item").Select(e => (int)e));
        }
        foreach (XmlSerializerContext context in new XmlSerializerContext[] { ImmutableQueueStackDefaultContext.Default, ImmutableQueueStackMetadataContext.Default })
        {
            const string fixture = "<Envelope><Queue><Item>1</Item><Item>2</Item><Item>3</Item></Queue><Stack><Item>1</Item><Item>2</Item><Item>3</Item></Stack><QueueText><Item>a</Item><Item xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/><Item/><Item>a</Item></QueueText><StackText><Item>a</Item><Item xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/><Item/><Item>z</Item></StackText><QueueNullable><Item>4</Item><Item xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/><Item>4</Item></QueueNullable><StackNullable><Item>4</Item><Item xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/><Item>5</Item></StackNullable><QueueLeaves><Item><N>7</N></Item></QueueLeaves><StackLeaves><Item><N>8</N></Item></StackLeaves><QueueNested><Item><Item>6</Item><Item>7</Item></Item></QueueNested><StackNested><Item><Item>6</Item><Item>7</Item></Item></StackNested></Envelope>";
            var value = S.Deserialize<ImmutableQueueStackEnvelope>(fixture, context)!;
            Sequence(false, value.Queue!, 1, 2, 3); Sequence(true, value.Stack!, 3, 2, 1);
            Sequence<string?>(false, value.QueueText!, "a", null, "", "a"); Sequence<string?>(true, value.StackText!, "z", "", null, "a");
            Sequence<int?>(false, value.QueueNullable!, 4, null, 4); Sequence<int?>(true, value.StackNullable!, 5, null, 4);
            Assert.Equal(7, Assert.Single(value.QueueLeaves!).N); Assert.Equal(8, Assert.Single(value.StackLeaves!).N);
            Sequence(false, Assert.Single(value.QueueNested!), 6, 7); Sequence(true, Assert.Single(value.StackNested!), 7, 6);
            Assert.NotNull(context.GetTypeInfo(typeof(ImmutableQueueStackLeaf)));
            var copy = S.Deserialize<ImmutableQueueStackEnvelope>(S.SerializeToUtf8Bytes(value, context).AsSpan(), context)!;
            Sequence(false, copy.Queue!, 1, 2, 3); Sequence(true, copy.Stack!, 1, 2, 3);
        }
        foreach (string empty in new[] { $"<{root}/>", $"<{root}></{root}>" }) Sequence<int>(stack, S.Deserialize(empty, type)!);
        Assert.Null(S.Deserialize($"<{root} xmlns:i='{Xsi}' i:nil='true'/>", type));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize($"<{root} xmlns:i='{Xsi}'><Item i:nil='true'/></{root}>", type));
        var absent = S.Deserialize<ImmutableQueueStackEnvelope>("<Envelope/>")!;
        Sequence(false, absent.Queue!, 42); Sequence(true, absent.Stack!, 42);
        foreach (string empty in new[] { $"<{member}/>", $"<{member}></{member}>" })
        {
            var value = S.Deserialize<ImmutableQueueStackEnvelope>("<Envelope>" + empty + "</Envelope>")!;
            Sequence<int>(stack, stack ? value.Stack! : value.Queue!);
        }
        var inspect = typeof(S).Assembly.GetType("System.Text.Xml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
        foreach (Type item in new[] { typeof(int), typeof(string), typeof(int?), typeof(ImmutableQueueStackLeaf), Definition(stack).MakeGenericType(typeof(int)) })
        {
            var shape = inspect.Invoke(null, [Definition(stack).MakeGenericType(item)])!;
            var create = (Func<object>)shape.GetType().GetProperty("Create", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(shape)!;
            var complete = (Func<object, object>)shape.GetType().GetProperty("Complete", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(shape)!;
            object a = create(); Assert.IsType(typeof(List<>).MakeGenericType(item), a); Assert.NotSame(a, create());
            Assert.IsType(Definition(stack).MakeGenericType(item), complete(a));
        }
        var shared = new XmlSerializerOptions(); shared.MakeReadOnly(); var results = new object[12];
        Parallel.For(0, results.Length, i => results[i] = S.Deserialize($"<{root}><Item>{i}</Item></{root}>", type, shared)!);
        for (int i = 0; i < results.Length; i++) Sequence(stack, results[i], i);
        Assert.Equal(results.Length, results.Distinct(ReferenceEqualityComparer.Instance).Count());
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Staging_failures_effects_security_and_borrowed_ownership_remain_shared(bool stack)
    {
        string root = Root(stack), member = stack ? "Stack" : "Queue";
        Type type = Definition(stack).MakeGenericType(typeof(int));
        var converter = new IntConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        var assigned = new List<object>();
        var info = new XmlTypeInfo<ImmutableQueueStackEnvelope>("Envelope", static () => new(), [new XmlPropertyInfo(member, type,
            o => stack ? ((ImmutableQueueStackEnvelope)o).Stack : ((ImmutableQueueStackEnvelope)o).Queue,
            (o, v) => { Assert.Equal(3, converter.Reads); assigned.Add(v!); })]);
        string prefix = $"<Envelope><{member}><Item>1</Item><Item>2</Item><Item>3</Item>";
        S.Deserialize(prefix + $"</{member}></Envelope>", options, info); Sequence(stack, Assert.Single(assigned), Expected(stack));
        assigned.Clear(); converter.Reads = 0; converter.FailAt = 2;
        Assert.Same(converter.Failure, Assert.Throws<InvalidOperationException>(() => S.Deserialize(prefix + $"</{member}></Envelope>", options, info)));
        Assert.Equal(2, converter.Reads); Assert.Empty(assigned);
        converter.FailAt = 0; converter.Reads = 0;
        Assert.Throws<XmlProcessingException>(() => S.Deserialize(prefix, options, info)); Assert.Empty(assigned);
        converter.Reads = 0;
        Assert.Throws<XmlProcessingException>(() => S.Deserialize(prefix + $"</{member}></Envelope><extra/>", options, info));
        Sequence(stack, Assert.Single(assigned), Expected(stack));
        var getter = new ImmutableQueueStackEnvelope();
        var getterInfo = new XmlTypeInfo<ImmutableQueueStackEnvelope>("Envelope", () => getter, [new XmlPropertyInfo(member, type,
            o => stack ? ((ImmutableQueueStackEnvelope)o).Stack : ((ImmutableQueueStackEnvelope)o).Queue, null)]);
        Assert.Throws<NotSupportedException>(() => S.Deserialize(prefix + $"</{member}></Envelope>", new XmlSerializerOptions(), getterInfo));
        Sequence(stack, stack ? getter.Stack! : getter.Queue!, 42);
        XmlConverter opaque = stack ? new WholeConverter<ImmutableStack<int>>(ImmutableStack.Create(99)) : new WholeConverter<ImmutableQueue<int>>(ImmutableQueue.Create(99));
        var opaqueOptions = new XmlSerializerOptions(); opaqueOptions.Converters.Add(opaque);
        Sequence(stack, S.Deserialize($"<{root}>opaque</{root}>", type, opaqueOptions)!, 99);
        Assert.Equal($"<{root}>opaque</{root}>", S.Serialize(S.Deserialize($"<{root}>opaque</{root}>", type, opaqueOptions), type, opaqueOptions));
        Assert.Null(S.Deserialize($"<{root} xmlns:i='{Xsi}' i:nil='true'/>", type, opaqueOptions));
        string wire = $"<{root}><Item>1</Item><Item>2</Item><Item>3</Item></{root}>";
        object source = S.Deserialize(wire, type)!; object original = source;
        var changing = new IntConverter { OnWrite = () => source = stack ? ImmutableStack.Create(99) : ImmutableQueue.Create(99) };
        var changingOptions = new XmlSerializerOptions(); changingOptions.Converters.Add(changing);
        Assert.Equal(Expected(stack), XElement.Parse(S.Serialize(source, type, changingOptions)).Elements("Item").Select(e => (int)e));
        Sequence(stack, original, Expected(stack)); Sequence(stack, source, 99);
        var leaves = new[] { new ImmutableQueueStackLeaf { N = 1 }, new ImmutableQueueStackLeaf { N = 2 }, new ImmutableQueueStackLeaf { N = 3 } };
        object leafSource = stack ? ImmutableStack.CreateRange(leaves) : ImmutableQueue.CreateRange(leaves);
        var leafConverter = new LeafConverter(() => leaves[stack ? 0 : 2].N = 9);
        var leafOptions = new XmlSerializerOptions(); leafOptions.Converters.Add(leafConverter);
        Assert.Equal(stack ? new[] { 3, 2, 9 } : new[] { 1, 2, 9 }, XElement.Parse(S.Serialize(leafSource, Definition(stack).MakeGenericType(typeof(ImmutableQueueStackLeaf)), leafOptions)).Elements("Item").Select(e => (int)e.Element("N")!));
        Sequence(stack, S.Deserialize(wire, type, new XmlSerializerOptions { MaxCharactersInDocument = wire.Length })!, Expected(stack));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize(wire, type, new XmlSerializerOptions { MaxCharactersInDocument = wire.Length - 1 }));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize($"<{root}><Item><Item>1</Item></Item></{root}>", Definition(stack).MakeGenericType(type), new XmlSerializerOptions { MaxDepth = 2 }));
        foreach (string bad in new[] { $"<{root} xmlns='urn:wrong'/>", $"<{root} bad='1'/>", $"<{root}><x:Item xmlns:x='urn:wrong'>1</x:Item></{root}>", $"<{root}><Item>&#0;</Item></{root}>", wire + "<extra/>", $"<{root}><Item>1</Item>" })
        {
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(bad));
            Assert.Throws<XmlProcessingException>(() => S.Deserialize(input, type, new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow })); Assert.True(input.CanRead);
        }
        string dtd = $"<!DOCTYPE {root} [<!ENTITY e '3'>]><{root}><Item>&e;</Item></{root}>";
        Assert.Throws<XmlProcessingException>(() => S.Deserialize(dtd, type)); Sequence(stack, S.Deserialize(dtd, type, new XmlSerializerOptions { AllowDtd = true })!, 3);
        foreach (string external in new[] { $"<!DOCTYPE {root} SYSTEM 'urn:blocked'><{root}/>", $"<!DOCTYPE {root} [<!ENTITY e SYSTEM 'urn:blocked'>]><{root}><Item>&e;</Item></{root}>" })
            Assert.Contains("External XML entities and DTDs are not permitted.", Assert.Throws<XmlProcessingException>(() => S.Deserialize(external, type, new XmlSerializerOptions { AllowDtd = true })).ToString());
        Assert.Throws<XmlProcessingException>(() => S.Deserialize($"<!DOCTYPE {root} [<!ENTITY e 'abc'>]><{root}><Item>&e;</Item></{root}>", Definition(stack).MakeGenericType(typeof(string)), new XmlSerializerOptions { AllowDtd = true, MaxCharactersFromEntities = 2 }));
    }

    private sealed class IntConverter : XmlConverter<int>
    {
        internal int Reads, FailAt; internal Action? OnWrite; internal readonly InvalidOperationException Failure = new("child conversion");
        public override int Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; if (Reads == FailAt) throw Failure; return reader.ReadElementContentAsInt(); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) { OnWrite?.Invoke(); writer.WriteValue(value); }
    }
    private sealed class WholeConverter<T>(T result) : XmlConverter<T>
    {
        public override T Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { Assert.Equal("opaque", reader.ReadElementContentAsString()); return result; }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, T value, XmlSerializerOptions options) => writer.WriteString("opaque");
    }
    private sealed class LeafConverter(Action mutate) : XmlConverter<ImmutableQueueStackLeaf>
    {
        public override ImmutableQueueStackLeaf Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) => throw new NotSupportedException();
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, ImmutableQueueStackLeaf value, XmlSerializerOptions options) { writer.WriteElementString("N", value.N.ToString(System.Globalization.CultureInfo.InvariantCulture)); mutate(); }
    }
}

[XmlRoot("Envelope")]
public sealed class ImmutableQueueStackEnvelope
{
    public ImmutableQueue<int>? Queue { get; set; } = ImmutableQueue.Create(42);
    public ImmutableStack<int>? Stack { get; set; } = ImmutableStack.Create(42);
    public ImmutableQueue<string?>? QueueText { get; set; }
    public ImmutableStack<string?>? StackText { get; set; }
    public ImmutableQueue<int?>? QueueNullable { get; set; }
    public ImmutableStack<int?>? StackNullable { get; set; }
    public ImmutableQueue<ImmutableQueueStackLeaf>? QueueLeaves { get; set; }
    public ImmutableStack<ImmutableQueueStackLeaf>? StackLeaves { get; set; }
    public ImmutableQueue<ImmutableQueue<int>>? QueueNested { get; set; }
    public ImmutableStack<ImmutableStack<int>>? StackNested { get; set; }
}
public sealed class ImmutableQueueStackLeaf { public int N { get; set; } }
[XmlSerializable(typeof(ImmutableQueueStackEnvelope))]
public partial class ImmutableQueueStackDefaultContext : XmlSerializerContext;
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(ImmutableQueueStackEnvelope))]
public partial class ImmutableQueueStackMetadataContext : XmlSerializerContext;
