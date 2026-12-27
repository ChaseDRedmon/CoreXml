using System.Collections;
using System.Collections.Immutable;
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

public sealed class ImmutableQueueStackCollectionTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private static Type Definition(bool stack) => stack ? typeof(ImmutableStack<>) : typeof(ImmutableQueue<>);
    private static string Root(bool stack) => stack ? "ImmutableStack" : "ImmutableQueue";
    private static int[] Expected(bool stack) => stack ? [3, 2, 1] : [1, 2, 3];
    private static void Sequence<T>(bool stack, object value, params T[] expected)
    {
        value.ShouldBeOfType(Definition(stack).MakeGenericType(typeof(T)));
        ((IEnumerable<T>)value).ToArray().ShouldBe(expected);
    }
    [TestCase(false)] [TestCase(true)]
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
            field.GetValue(first).ShouldBeNull();
            var enumerator = ((IEnumerable<int>)first).GetEnumerator();
            using (enumerator) { enumerator.MoveNext().ShouldBeTrue(); field.GetValue(first).ShouldNotBeNull(); }
        }
        Sequence(stack, first, Expected(stack));
        if (stack)
        {
            var original = first.ShouldBeOfType<ImmutableStack<int>>();
            original.Peek().ShouldBe(3); Sequence(true, original.Pop(), 2, 1);
            Sequence(true, original.Push(9), 9, 3, 2, 1); Sequence(true, original, 3, 2, 1);
        }
        else
        {
            var original = first.ShouldBeOfType<ImmutableQueue<int>>();
            original.Peek().ShouldBe(1); Sequence(false, original.Dequeue(), 2, 3);
            Sequence(false, original.Enqueue(9), 1, 2, 3, 9); Sequence(false, original, 1, 2, 3);
        }
        var serialized = S.Serialize(first, type);
        XElement.Parse(serialized).Elements("Item").Select(e => (int)e).ShouldBe(Expected(stack));
        Sequence(stack, S.Deserialize(serialized, type)!, 1, 2, 3); // Stack reverses again, not an order-preserving roundtrip.
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(ImmutableQueueStackEnvelope))!;
        var manual = new XmlTypeInfo<ImmutableQueueStackEnvelope>("Envelope", static () => new(), reflection.Properties);
        string wrapper = $"<Envelope><{member}>{items}</{member}></Envelope>";
        foreach (var info in new XmlTypeInfo[] { reflection, manual, ImmutableQueueStackDefaultContext.Default.ImmutableQueueStackEnvelope, ImmutableQueueStackMetadataContext.Default.ImmutableQueueStackEnvelope })
        {
            var options = new XmlSerializerOptions();
            object Get(ImmutableQueueStackEnvelope value) => stack ? value.Stack! : value.Queue!;
            var a = S.Deserialize(wrapper, options, info).ShouldBeOfType<ImmutableQueueStackEnvelope>();
            var b = S.Deserialize(wrapper.AsSpan(), options, info).ShouldBeOfType<ImmutableQueueStackEnvelope>();
            Sequence(stack, Get(a), Expected(stack)); Sequence(stack, Get(b), Expected(stack)); Get(b).ShouldNotBeSameAs(Get(a));
            Sequence(stack, Get(S.Deserialize(Encoding.UTF8.GetBytes(wrapper).AsSpan(), options, info).ShouldBeOfType<ImmutableQueueStackEnvelope>()), Expected(stack));
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(wrapper));
            Sequence(stack, Get(S.Deserialize(input, options, info).ShouldBeOfType<ImmutableQueueStackEnvelope>()), Expected(stack)); input.CanRead.ShouldBeTrue();
            using var output = new MemoryStream(); S.Serialize(output, a, options, info); output.CanWrite.ShouldBeTrue();
            XElement.Parse(Encoding.UTF8.GetString(output.ToArray())).Element(member)!.Elements("Item").Select(e => (int)e).ShouldBe(Expected(stack));
        }
        foreach (XmlSerializerContext context in new XmlSerializerContext[] { ImmutableQueueStackDefaultContext.Default, ImmutableQueueStackMetadataContext.Default })
        {
            const string fixture = "<Envelope><Queue><Item>1</Item><Item>2</Item><Item>3</Item></Queue><Stack><Item>1</Item><Item>2</Item><Item>3</Item></Stack><QueueText><Item>a</Item><Item xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/><Item/><Item>a</Item></QueueText><StackText><Item>a</Item><Item xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/><Item/><Item>z</Item></StackText><QueueNullable><Item>4</Item><Item xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/><Item>4</Item></QueueNullable><StackNullable><Item>4</Item><Item xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/><Item>5</Item></StackNullable><QueueLeaves><Item><N>7</N></Item></QueueLeaves><StackLeaves><Item><N>8</N></Item></StackLeaves><QueueNested><Item><Item>6</Item><Item>7</Item></Item></QueueNested><StackNested><Item><Item>6</Item><Item>7</Item></Item></StackNested></Envelope>";
            var value = S.Deserialize<ImmutableQueueStackEnvelope>(fixture, context)!;
            Sequence(false, value.Queue!, 1, 2, 3); Sequence(true, value.Stack!, 3, 2, 1);
            Sequence<string?>(false, value.QueueText!, "a", null, "", "a"); Sequence<string?>(true, value.StackText!, "z", "", null, "a");
            Sequence<int?>(false, value.QueueNullable!, 4, null, 4); Sequence<int?>(true, value.StackNullable!, 5, null, 4);
            (value.QueueLeaves!).ShouldHaveSingleItem().N.ShouldBe(7); (value.StackLeaves!).ShouldHaveSingleItem().N.ShouldBe(8);
            Sequence(false, (value.QueueNested!).ShouldHaveSingleItem(), 6, 7); Sequence(true, (value.StackNested!).ShouldHaveSingleItem(), 7, 6);
            context.GetTypeInfo(typeof(ImmutableQueueStackLeaf)).ShouldNotBeNull();
            var copy = S.Deserialize<ImmutableQueueStackEnvelope>(S.SerializeToUtf8Bytes(value, context).AsSpan(), context)!;
            Sequence(false, copy.Queue!, 1, 2, 3); Sequence(true, copy.Stack!, 1, 2, 3);
        }
        foreach (string empty in new[] { $"<{root}/>", $"<{root}></{root}>" }) Sequence<int>(stack, S.Deserialize(empty, type)!);
        S.Deserialize($"<{root} xmlns:i='{Xsi}' i:nil='true'/>", type).ShouldBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize($"<{root} xmlns:i='{Xsi}'><Item i:nil='true'/></{root}>", type));
        var absent = S.Deserialize<ImmutableQueueStackEnvelope>("<Envelope/>")!;
        Sequence(false, absent.Queue!, 42); Sequence(true, absent.Stack!, 42);
        foreach (string empty in new[] { $"<{member}/>", $"<{member}></{member}>" })
        {
            var value = S.Deserialize<ImmutableQueueStackEnvelope>("<Envelope>" + empty + "</Envelope>")!;
            Sequence<int>(stack, stack ? value.Stack! : value.Queue!);
        }
        var inspect = typeof(S).Assembly.GetType("CoreXml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
        foreach (Type item in new[] { typeof(int), typeof(string), typeof(int?), typeof(ImmutableQueueStackLeaf), Definition(stack).MakeGenericType(typeof(int)) })
        {
            var shape = inspect.Invoke(null, [Definition(stack).MakeGenericType(item)])!;
            var create = (Func<object>)shape.GetType().GetProperty("Create", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(shape)!;
            var complete = (Func<object, object>)shape.GetType().GetProperty("Complete", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(shape)!;
            object a = create(); a.ShouldBeOfType(typeof(List<>).MakeGenericType(item)); create().ShouldNotBeSameAs(a);
            complete(a).ShouldBeOfType(Definition(stack).MakeGenericType(item));
        }
        var shared = new XmlSerializerOptions(); shared.MakeReadOnly(); var results = new object[12];
        Parallel.For(0, results.Length, i => results[i] = S.Deserialize($"<{root}><Item>{i}</Item></{root}>", type, shared)!);
        for (int i = 0; i < results.Length; i++) Sequence(stack, results[i], i);
        results.Distinct(ReferenceEqualityComparer.Instance).Count().ShouldBe(results.Length);
    }
    [TestCase(false)] [TestCase(true)]
    public void Staging_failures_effects_security_and_borrowed_ownership_remain_shared(bool stack)
    {
        string root = Root(stack), member = stack ? "Stack" : "Queue";
        Type type = Definition(stack).MakeGenericType(typeof(int));
        var converter = new IntConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        var assigned = new List<object>();
        var info = new XmlTypeInfo<ImmutableQueueStackEnvelope>("Envelope", static () => new(), [new XmlPropertyInfo(member, type,
            o => stack ? ((ImmutableQueueStackEnvelope)o).Stack : ((ImmutableQueueStackEnvelope)o).Queue,
            (o, v) => { converter.Reads.ShouldBe(3); assigned.Add(v!); })]);
        string prefix = $"<Envelope><{member}><Item>1</Item><Item>2</Item><Item>3</Item>";
        S.Deserialize(prefix + $"</{member}></Envelope>", options, info); Sequence(stack, assigned.ShouldHaveSingleItem(), Expected(stack));
        assigned.Clear(); converter.Reads = 0; converter.FailAt = 2;
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Deserialize(prefix + $"</{member}></Envelope>", options, info)).ShouldBeSameAs(converter.Failure);
        converter.Reads.ShouldBe(2); assigned.ShouldBeEmpty();
        converter.FailAt = 0; converter.Reads = 0;
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(prefix, options, info)); assigned.ShouldBeEmpty();
        converter.Reads = 0;
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(prefix + $"</{member}></Envelope><extra/>", options, info));
        Sequence(stack, assigned.ShouldHaveSingleItem(), Expected(stack));
        var getter = new ImmutableQueueStackEnvelope();
        var getterInfo = new XmlTypeInfo<ImmutableQueueStackEnvelope>("Envelope", () => getter, [new XmlPropertyInfo(member, type,
            o => stack ? ((ImmutableQueueStackEnvelope)o).Stack : ((ImmutableQueueStackEnvelope)o).Queue, null)]);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize(prefix + $"</{member}></Envelope>", new XmlSerializerOptions(), getterInfo));
        Sequence(stack, stack ? getter.Stack! : getter.Queue!, 42);
        XmlConverter opaque = stack ? new WholeConverter<ImmutableStack<int>>(ImmutableStack.Create(99)) : new WholeConverter<ImmutableQueue<int>>(ImmutableQueue.Create(99));
        var opaqueOptions = new XmlSerializerOptions(); opaqueOptions.Converters.Add(opaque);
        Sequence(stack, S.Deserialize($"<{root}>opaque</{root}>", type, opaqueOptions)!, 99);
        S.Serialize(S.Deserialize($"<{root}>opaque</{root}>", type, opaqueOptions), type, opaqueOptions).ShouldBe($"<{root}>opaque</{root}>");
        S.Deserialize($"<{root} xmlns:i='{Xsi}' i:nil='true'/>", type, opaqueOptions).ShouldBeNull();
        string wire = $"<{root}><Item>1</Item><Item>2</Item><Item>3</Item></{root}>";
        object source = S.Deserialize(wire, type)!; object original = source;
        var changing = new IntConverter { OnWrite = () => source = stack ? ImmutableStack.Create(99) : ImmutableQueue.Create(99) };
        var changingOptions = new XmlSerializerOptions(); changingOptions.Converters.Add(changing);
        XElement.Parse(S.Serialize(source, type, changingOptions)).Elements("Item").Select(e => (int)e).ShouldBe(Expected(stack));
        Sequence(stack, original, Expected(stack)); Sequence(stack, source, 99);
        var leaves = new[] { new ImmutableQueueStackLeaf { N = 1 }, new ImmutableQueueStackLeaf { N = 2 }, new ImmutableQueueStackLeaf { N = 3 } };
        object leafSource = stack ? ImmutableStack.CreateRange(leaves) : ImmutableQueue.CreateRange(leaves);
        var leafConverter = new LeafConverter(() => leaves[stack ? 0 : 2].N = 9);
        var leafOptions = new XmlSerializerOptions(); leafOptions.Converters.Add(leafConverter);
        XElement.Parse(S.Serialize(leafSource, Definition(stack).MakeGenericType(typeof(ImmutableQueueStackLeaf)), leafOptions)).Elements("Item").Select(e => (int)e.Element("N")!).ShouldBe(stack ? new[] { 3, 2, 9 } : new[] { 1, 2, 9 });
        Sequence(stack, S.Deserialize(wire, type, new XmlSerializerOptions { MaxCharactersInDocument = wire.Length })!, Expected(stack));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(wire, type, new XmlSerializerOptions { MaxCharactersInDocument = wire.Length - 1 }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize($"<{root}><Item><Item>1</Item></Item></{root}>", Definition(stack).MakeGenericType(type), new XmlSerializerOptions { MaxDepth = 2 }));
        foreach (string bad in new[] { $"<{root} xmlns='urn:wrong'/>", $"<{root} bad='1'/>", $"<{root}><x:Item xmlns:x='urn:wrong'>1</x:Item></{root}>", $"<{root}><Item>&#0;</Item></{root}>", wire + "<extra/>", $"<{root}><Item>1</Item>" })
        {
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(bad));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(input, type, new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow })); input.CanRead.ShouldBeTrue();
        }
        string dtd = $"<!DOCTYPE {root} [<!ENTITY e '3'>]><{root}><Item>&e;</Item></{root}>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(dtd, type)); Sequence(stack, S.Deserialize(dtd, type, new XmlSerializerOptions { AllowDtd = true })!, 3);
        foreach (string external in new[] { $"<!DOCTYPE {root} SYSTEM 'urn:blocked'><{root}/>", $"<!DOCTYPE {root} [<!ENTITY e SYSTEM 'urn:blocked'>]><{root}><Item>&e;</Item></{root}>" })
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(external, type, new XmlSerializerOptions { AllowDtd = true })).ToString().ShouldContain("External XML entities and DTDs are not permitted.",Shouldly.Case.Sensitive);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize($"<!DOCTYPE {root} [<!ENTITY e 'abc'>]><{root}><Item>&e;</Item></{root}>", Definition(stack).MakeGenericType(typeof(string)), new XmlSerializerOptions { AllowDtd = true, MaxCharactersFromEntities = 2 }));
    }

    private sealed class IntConverter : XmlConverter<int>
    {
        internal int Reads, FailAt; internal Action? OnWrite; internal readonly InvalidOperationException Failure = new("child conversion");
        public override int Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; if (Reads == FailAt) throw Failure; return reader.ReadElementContentAsInt(); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) { OnWrite?.Invoke(); writer.WriteValue(value); }
    }
    private sealed class WholeConverter<T>(T result) : XmlConverter<T>
    {
        public override T Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { reader.ReadElementContentAsString().ShouldBe("opaque"); return result; }
        public override void Write(global::CoreXml.CoreXmlWriter writer, T value, XmlSerializerOptions options) => writer.WriteString("opaque");
    }
    private sealed class LeafConverter(Action mutate) : XmlConverter<ImmutableQueueStackLeaf>
    {
        public override ImmutableQueueStackLeaf Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) => throw new NotSupportedException();
        public override void Write(global::CoreXml.CoreXmlWriter writer, ImmutableQueueStackLeaf value, XmlSerializerOptions options) { writer.WriteElementString("N", value.N.ToString(System.Globalization.CultureInfo.InvariantCulture)); mutate(); }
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
