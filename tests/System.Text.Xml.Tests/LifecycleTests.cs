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

public sealed class LifecycleTests
{
    [Fact]
    public void Lifecycle_slots_are_nullable_immutable_and_new_constructor_arguments_are_required()
    {
        var baseCtors = typeof(XmlTypeInfo).GetConstructors().OrderBy(c => c.GetParameters().Length).ToArray(); Assert.Equal(new[] { 5, 9, 10, 13, 14 }, baseCtors.Select(c => c.GetParameters().Length));
        var typedCtors = typeof(XmlTypeInfo<Model>).GetConstructors().OrderBy(c => c.GetParameters().Length).ToArray(); Assert.Equal(new[] { 4, 5, 8, 9, 12, 13 }, typedCtors.Select(c => c.GetParameters().Length));
        var lifecycle = new[] { typeof(string), typeof(Func<Model>), typeof(IEnumerable<XmlPropertyInfo>), typeof(string), typeof(Action<object>), typeof(Action<object>), typeof(Action<object>), typeof(Action<object>) };
        var baseLifecycle = typeof(XmlTypeInfo).GetConstructor(new[] { typeof(Type), typeof(string), typeof(Func<object>) }.Concat(lifecycle.Skip(2)).ToArray());
        var typedLifecycle = typeof(XmlTypeInfo<Model>).GetConstructor(lifecycle);
        Assert.NotNull(baseLifecycle); Assert.NotNull(typedLifecycle);
        Assert.All(baseLifecycle.GetParameters(), p => Assert.False(p.IsOptional)); Assert.All(typedLifecycle.GetParameters(), p => Assert.False(p.IsOptional));
        Action<object> action = _ => throw new Exception("not during construction"); Action<object> after = _ => throw new Exception("after"); Action<object> beforeRead = _ => throw new Exception("before-read"); Action<object> afterRead = _ => throw new Exception("after-read"); var info = new XmlTypeInfo<Model>("m", null, [], "", action, after, beforeRead, afterRead);
        Assert.Same(action, info.OnSerializing); Assert.Same(after, info.OnSerialized); Assert.Same(beforeRead, info.OnDeserializing); Assert.Same(afterRead, info.OnDeserialized);
        foreach (var name in new[] { "OnSerializing", "OnSerialized", "OnDeserializing", "OnDeserialized" }) {
            var p = typeof(XmlTypeInfo).GetProperty(name)!; Assert.False(p.CanWrite); Assert.Equal(NullabilityState.Nullable, new NullabilityInfoContext().Create(p).ReadState); Assert.Equal(typeof(Action<object>), p.PropertyType); Assert.Null(p.GetValue(new XmlTypeInfo<Model>("m", null, [])));
        }
        Assert.Null(new XmlTypeInfo<int>("i", null, [], "", null, null, null, null).OnSerializing);
        Assert.Throws<ArgumentNullException>(() => new XmlTypeInfo(null!, "m", null, [], "", action, null, null, null));
        Assert.Throws<ArgumentException>(() => new XmlTypeInfo(typeof(Model), "m", null, [null!], "", action, null, null, null));
    }

    [Theory]
    [InlineData(typeof(int))] [InlineData(typeof(string))] [InlineData(typeof(Uri))] [InlineData(typeof(List<int>))]
    [InlineData(typeof(Dictionary<string, int>))] [InlineData(typeof(int[]))] [InlineData(typeof(Span<int>))]
    [InlineData(typeof(IEnumerable<int>))] [InlineData(typeof(void))] [InlineData(typeof(ValueTuple<int>))]
    public void Every_nonnull_callback_slot_rejects_unadmitted_kinds_but_all_null_keeps_legacy_metadata(Type type)
    {
        for (int slot = 0; slot < 4; slot++) {
            Action<object>?[] callbacks = new Action<object>?[4]; callbacks[slot] = _ => throw new Exception("not called");
            Assert.Equal("Lifecycle callbacks require a non-scalar, non-enumerable class contract.", Assert.Throws<NotSupportedException>(() => new XmlTypeInfo(type, "m", null, [], "", callbacks[0], callbacks[1], callbacks[2], callbacks[3])).Message);
        }
        Assert.Equal(type, new XmlTypeInfo(type, "m", null, [], "", null, null, null, null).Type);
    }

    [Theory]
    [InlineData(0, false, false)] [InlineData(0, false, true)] [InlineData(1, false, false)] [InlineData(1, false, true)] [InlineData(2, false, false)] [InlineData(2, false, true)]
    [InlineData(0, true, false)] [InlineData(0, true, true)] [InlineData(1, true, false)] [InlineData(1, true, true)] [InlineData(2, true, false)] [InlineData(2, true, true)]
    public void Twelve_explicit_routes_use_instance_local_lifecycle_order_and_real_values(int route, bool read, bool typed)
    {
        var value = new Model { A = 1, V = 2 }; Model? created = null;
        var info = new XmlTypeInfo<Model>("m", () => { created = new Model(); created.Trace.Add("factory"); return created; }, Members(), "",
            o => { Assert.Same(value, o); var m = (Model)o; m.Trace.Add("before-write"); m.A = 7; m.V = 9; },
            o => { Assert.Same(value, o); ((Model)o).Trace.Add("after-write"); ((Model)o).V = 99; },
            o => { Assert.Same(created, o); ((Model)o).Trace.Add("before-read"); ((Model)o).V = 100; },
            o => { Assert.Same(created, o); var m = (Model)o; m.Trace.Add("after-read"); Assert.Equal(11, m.V); m.V++; });
        Assert.Empty(value.Trace); Assert.Null(created); var options = new XmlSerializerOptions { TypeInfoResolver = XmlTypeInfoResolver.Combine() };
        if (!read) {
            Assert.Equal("<m a=\"7\"><v>9</v></m>", Write(route, typed, value, options, info));
            Assert.Equal(new[] { "before-write", "get-a", "predicate-a", "get-v", "predicate-v", "after-write" }, value.Trace, StringComparer.Ordinal); Assert.Equal(99, value.V); Assert.Null(created);
        }
        else {
            var copy = Read(route, typed, "<m a='12'><v>11</v></m>", options, info)!; Assert.Same(created, copy); Assert.Equal(12, copy.A); Assert.Equal(12, copy.V);
            Assert.Equal(new[] { "factory", "before-read", "set-a", "set-v", "after-read" }, copy.Trace, StringComparer.Ordinal); Assert.Empty(value.Trace);
        }
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)]
    public void Writer_visits_sorted_attributes_before_content_and_each_predicate_once(int route)
    {
        var value = new Model();
        XmlPropertyInfo Member(string name, XmlMemberKind kind, int order, int number, bool include = true) =>
            new(name, typeof(int), o => { ((Model)o).Trace.Add("get-" + name); return number; },
                (o, v) => ((Model)o).V = (int)v!, kind, "", false, order,
                (o, v) => { Assert.Equal(number, Assert.IsType<int>(v)); ((Model)o).Trace.Add("predicate-" + name); return include; });
        var info = new XmlTypeInfo<Model>("m", () => new Model(), [
            Member("last", XmlMemberKind.Element, 0, 3),
            Member("b", XmlMemberKind.Attribute, 20, 2),
            Member("skip", XmlMemberKind.Element, -5, 9, false),
            Member("a", XmlMemberKind.Attribute, 10, 1),
            Member("first", XmlMemberKind.Element, -10, 4)], "",
            o => ((Model)o).Trace.Add("before"), o => ((Model)o).Trace.Add("after"), null, null);
        var options = new XmlSerializerOptions { TypeInfoResolver = XmlTypeInfoResolver.Combine() };
        for (int i = 0; i < 2; i++)
        {
            value.Trace.Clear();
            Assert.Equal("<m a=\"1\" b=\"2\"><first>4</first><last>3</last></m>", Write(route, true, value, options, info));
            Assert.Equal(new[] { "before", "get-a", "predicate-a", "get-b", "predicate-b", "get-first", "predicate-first",
                "get-skip", "predicate-skip", "get-last", "predicate-last", "after" }, value.Trace, StringComparer.Ordinal);
        }
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public void Callback_faults_and_cancellation_keep_identity_and_never_retry_or_run_later_hooks(int slot)
    {
        foreach (bool cancellation in new[] { false, true }) {
            Exception failure = cancellation ? new OperationCanceledException(new CancellationToken(true)) : new IOException("callback"); int[] calls = new int[4]; Action<object>[] actions = Enumerable.Range(0, 4).Select(i => new Action<object>(_ => { calls[i]++; if (i == slot) throw failure; })).ToArray();
            var info = new XmlTypeInfo<Model>("m", () => new Model(), Members(), "", actions[0], actions[1], actions[2], actions[3]);
            var error = slot < 2 ? Xunit.Record.Exception(() => S.Serialize(new Model(), new XmlSerializerOptions(), info)) : Xunit.Record.Exception(() => S.Deserialize("<m a='7'><v>9</v></m>", new XmlSerializerOptions(), info));
            Assert.Same(failure, error); Assert.Equal(1, calls[slot]); Assert.Equal(slot < 2 ? 1 : 0, calls[0]); Assert.Equal(slot == 1 ? 1 : 0, calls[1]); Assert.Equal(slot >= 2 ? 1 : 0, calls[2]); Assert.Equal(slot == 3 ? 1 : 0, calls[3]);
        }
    }

    [Theory]
    [InlineData("getter")] [InlineData("setter")] [InlineData("required")]
    public void Failed_binding_or_member_access_never_runs_the_after_hook(string kind)
    {
        int before = 0, after = 0; var failure = new IOException("member");
        var member = new XmlPropertyInfo("v", typeof(int), _ => throw failure, (_, _) => throw failure, XmlMemberKind.Element, "", true);
        var info = new XmlTypeInfo<Model>("m", () => new Model(), [member], "", _ => before++, _ => after++, o => { before++; ((Model)o).V = 900; }, _ => after++);
        if (string.Equals(kind, "getter", StringComparison.Ordinal)) Assert.Same(failure, Assert.Throws<IOException>(() => S.Serialize(new Model(), new XmlSerializerOptions(), info)));
        else if (string.Equals(kind, "setter", StringComparison.Ordinal)) Assert.Same(failure, Assert.Throws<IOException>(() => S.Deserialize("<m><v>9</v></m>", new XmlSerializerOptions(), info)));
        else Assert.Throws<XmlProcessingException>(() => S.Deserialize("<m/>", new XmlSerializerOptions(), info));
        Assert.Equal(1, before); Assert.Equal(0, after);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Explicit_converter_conflicts_reject_all_slots_transports_and_null_nil_before_payload(bool typed)
    {
        for (int slot = 0; slot < 4; slot++) for (int route = 0; route < 3; route++) foreach (bool nil in new[] { false, true }) {
            int calls = 0, factories = 0; Action<object>?[] actions = new Action<object>?[4]; actions[slot] = _ => calls++;
            var info = new XmlTypeInfo<Model>("m", () => { factories++; return new Model(); }, Members(), "", actions[0], actions[1], actions[2], actions[3]); var converter = new Converter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
            string xml = nil ? "<m xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>" : "<m>opaque</m>";
            Assert.Equal("Lifecycle callbacks cannot be combined with an opaque converter.", Assert.Throws<NotSupportedException>(() => Write(route, typed, nil ? null : new Model(), options, info)).Message);
            Assert.Equal("Lifecycle callbacks cannot be combined with an opaque converter.", Assert.Throws<NotSupportedException>(() => Read(route, typed, xml, options, info)).Message);
            Assert.Equal(0, calls); Assert.Equal(0, factories); Assert.Equal(0, converter.Writes); Assert.Equal(0, converter.Reads);
        }
    }

    [Fact]
    public void Nil_and_empty_contracts_do_not_invent_payload_and_converter_first_paths_do_not_resolve_callbacks()
    {
        int calls = 0, factories = 0; var info = new XmlTypeInfo<Model>("m", () => { factories++; return new Model(); }, [], "", _ => calls++, _ => calls++, _ => calls++, _ => calls++);
        Assert.Contains("nil=\"true\"", S.Serialize<Model>(null!, new XmlSerializerOptions(), info)); Assert.Null(S.Deserialize("<m xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>", new XmlSerializerOptions(), info)); Assert.Equal(0, calls); Assert.Equal(0, factories);
        Assert.Empty(XElement.Parse(S.Serialize(new Model(), new XmlSerializerOptions(), info)).Nodes()); Assert.NotNull(S.Deserialize("<m/>", new XmlSerializerOptions(), info)); Assert.Equal(4, calls); Assert.Equal(1, factories);
        var resolver = new FixedResolver(info); var options = new XmlSerializerOptions { TypeInfoResolver = resolver }; var converter = new Converter(); options.Converters.Add(converter);
        Assert.Equal("<Model>opaque</Model>", S.Serialize(new Model(), options)); Assert.NotNull(S.Deserialize<Model>("<Model>opaque</Model>", options)); Assert.Equal(0, resolver.Calls); Assert.Equal(4, calls); Assert.Equal(1, converter.Writes); Assert.Equal(1, converter.Reads);
        var allNull = new XmlTypeInfo<Model>("m", null, [], "", null, null, null, null); Assert.Equal("<m>opaque</m>", S.Serialize(new Model(), options, allNull)); Assert.NotNull(S.Deserialize("<m>opaque</m>", options, allNull));
    }

    [Fact]
    public void Callback_definition_propagates_through_self_foreign_list_and_dictionary_without_cache_insertion()
    {
        var trace = new List<string>(); int factories = 0;
        var info = new XmlTypeInfo<Node>("n", () => { factories++; return new Node(); }, [
            new XmlPropertyInfo("v", typeof(int), o => ((Node)o).V, (o,v) => ((Node)o).V = (int)v!),
            new XmlPropertyInfo("Next", typeof(Node), o => ((Node)o).Next, (o,v) => ((Node)o).Next = (Node?)v),
            new XmlPropertyInfo("Items", typeof(List<Node>), o => ((Node)o).Items, (o,v) => ((Node)o).Items = (List<Node>)v!),
            new XmlPropertyInfo("Map", typeof(Dictionary<string, Node>), o => ((Node)o).Map, (o,v) => ((Node)o).Map = (Dictionary<string, Node>)v!),
            new XmlPropertyInfo("Foreign", typeof(Holder), o => ((Node)o).Foreign, (o,v) => ((Node)o).Foreign = (Holder?)v)], "",
            o => trace.Add("bw:" + ((Node)o).V), o => trace.Add("aw:" + ((Node)o).V), _ => trace.Add("br"), o => trace.Add("ar:" + ((Node)o).V));
        var holder = new XmlTypeInfo<Holder>("h", () => new Holder(), [new XmlPropertyInfo("Inner", typeof(Node), o => ((Holder)o).Inner, (o,v) => ((Holder)o).Inner = (Node?)v)]); var resolver = new FixedResolver(holder); var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        var root = new Node { V = 1, Next = new Node { V = 2 }, Items = [new Node { V = 3 }], Map = new(StringComparer.Ordinal) { ["k"] = new Node { V = 4 } }, Foreign = new Holder { Inner = new Node { V = 5 } } };
        string xml = S.Serialize(root, options, info); Assert.Equal(new[] { "bw:1", "bw:2", "aw:2", "bw:3", "aw:3", "bw:4", "aw:4", "bw:5", "aw:5", "aw:1" }, trace, StringComparer.Ordinal); trace.Clear();
        var copy = S.Deserialize(xml, options, info)!; Assert.Equal(2, copy.Next!.V); Assert.Equal(3, copy.Items.Single().V); Assert.Equal(4, copy.Map["k"].V); Assert.Equal(5, copy.Foreign!.Inner!.V); Assert.Equal(5, factories); Assert.Equal(5, trace.Count(s => string.Equals(s, "br", StringComparison.Ordinal))); Assert.Equal(new[] { "ar:2", "ar:3", "ar:4", "ar:5", "ar:1" }, trace.Where(s => s.StartsWith("ar:", StringComparison.Ordinal)), StringComparer.Ordinal);
        Assert.Equal(1, resolver.Calls); Assert.Throws<NotSupportedException>(() => S.Serialize(root, options)); Assert.Equal(2, resolver.Calls); Assert.Throws<NotSupportedException>(() => S.Serialize(root, options)); Assert.Equal(2, resolver.Calls);
    }

    [Fact]
    public void Nonpublic_and_abstract_manual_read_factories_keep_identity_and_subtype_write_rejection()
    {
        PrivateModel? created = null; object? receiver = null;
        var privateInfo = new XmlTypeInfo<PrivateModel>("p", () => created = new PrivateModel(), [new XmlPropertyInfo("v", typeof(int), o => ((PrivateModel)o).V, (o,v) => ((PrivateModel)o).V = (int)v!)], "", null, null, o => receiver = o, null);
        Assert.Equal(7, S.Deserialize("<p><v>7</v></p>", new XmlSerializerOptions(), privateInfo)!.V); Assert.Same(created, receiver);
        int writes = 0; var abstractInfo = new XmlTypeInfo<AbstractModel>("a", () => new Derived(), [new XmlPropertyInfo("v", typeof(int), o => ((AbstractModel)o).V, (o,v) => ((AbstractModel)o).V = (int)v!)], "", _ => writes++, null, o => Assert.IsType<Derived>(o), null);
        Assert.Equal(9, S.Deserialize("<a><v>9</v></a>", new XmlSerializerOptions(), abstractInfo)!.V); Assert.Throws<NotSupportedException>(() => S.Serialize<AbstractModel>(new Derived(), new XmlSerializerOptions(), abstractInfo)); Assert.Equal(0, writes);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Invalid_factory_results_never_reach_read_callbacks(bool wrongType)
    {
        int calls = 0; var info = new XmlTypeInfo(typeof(Model), "m", () => wrongType ? new object() : null!, [], "", null, null, _ => calls++, _ => calls++);
        if (wrongType) Assert.Throws<InvalidOperationException>(() => S.Deserialize("<m/>", new XmlSerializerOptions(), info)); else Assert.Throws<NotSupportedException>(() => S.Deserialize("<m/>", new XmlSerializerOptions(), info)); Assert.Equal(0, calls);
    }

    [Fact]
    public void After_read_is_object_local_not_document_completion_and_prefetch_can_fail_first()
    {
        int before = 0, after = 0; var info = new XmlTypeInfo<Model>("m", () => new Model(), [], "", null, null, _ => before++, _ => after++);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize("<m><!--", new XmlSerializerOptions(), info)); Assert.Equal(1, before); Assert.Equal(0, after);
        before = after = 0; Assert.Throws<XmlProcessingException>(() => S.Deserialize("<m/><!--ok--><m/>", new XmlSerializerOptions(), info)); Assert.Equal(1, before); Assert.Equal(1, after);
    }

    [Fact]
    public void Definitions_and_modifier_owners_remain_isolated_and_callbacks_allow_bounded_public_reentry()
    {
        int a = 0, b = 0, modifiers = 0; var source = new XmlTypeInfo<Model>("m", () => new Model(), []); var resolver = new FixedResolver(source);
        var left = new XmlSerializerOptions { TypeInfoResolver = resolver.WithAddedModifier(i => new XmlTypeInfo(i.Type, "left", i.CreateObject, i.Properties, "", _ => Interlocked.Increment(ref a), null, null, null)) };
        var right = new XmlSerializerOptions { TypeInfoResolver = resolver.WithAddedModifier(i => { Interlocked.Increment(ref modifiers); return new XmlTypeInfo(i.Type, "right", i.CreateObject, i.Properties, "", _ => Interlocked.Increment(ref b), null, null, null); }) };
        left.MakeReadOnly(); right.MakeReadOnly(); Parallel.For(0, 32, n => Assert.Equal(n % 2 == 0 ? "left" : "right", XElement.Parse(S.Serialize(new Model(), n % 2 == 0 ? left : right)).Name.LocalName));
        Assert.Equal(16, a); Assert.Equal(16, b); Assert.Equal(1, modifiers); Assert.Null(source.OnSerializing);
        var info = new XmlTypeInfo<Model>("m", null, [], "", _ => Assert.Equal("<inner>7</inner>", S.Serialize(7, left, new XmlTypeInfo<int>("inner", null, []))), null, null, null); Assert.Empty(XElement.Parse(S.Serialize(new Model(), left, info)).Nodes()); Assert.Equal(16, a);
    }

    [Fact]
    public void Text_binding_and_output_flush_have_object_local_completion()
    {
        var info = new XmlTypeInfo<Model>("m", () => new Model(), [new XmlPropertyInfo("text", typeof(string), o => ((Model)o).Text, (o,v) => ((Model)o).Text = (string)v!, XmlMemberKind.Text)], "", o => ((Model)o).Text = "body", null, o => ((Model)o).Text = "seed", o => ((Model)o).Text += "!");
        Assert.Equal("<m>body</m>", S.Serialize(new Model(), new XmlSerializerOptions(), info)); Assert.Equal("bound!", S.Deserialize("<m>bound</m>", new XmlSerializerOptions(), info)!.Text);
        int after = 0; var empty = new XmlTypeInfo<Model>("m", null, [], "", null, _ => after++, null, null); using var output = new FailingOutput();
        Assert.Throws<IOException>(() => S.Serialize(output, new Model(), new XmlSerializerOptions(), empty)); Assert.Equal(1, after); Assert.True(output.CanWrite);
    }

    private static XmlPropertyInfo[] Members() => [
        new("a", typeof(int), o => { var m = (Model)o; m.Trace.Add("get-a"); return m.A; }, (o,v) => { var m = (Model)o; m.Trace.Add("set-a"); m.A = (int)v!; }, XmlMemberKind.Attribute, "", false, 0, (o,_) => { ((Model)o).Trace.Add("predicate-a"); return true; }),
        new("v", typeof(int), o => { var m = (Model)o; m.Trace.Add("get-v"); return m.V; }, (o,v) => { var m = (Model)o; m.Trace.Add("set-v"); m.V = (int)v!; }, XmlMemberKind.Element, "", true, 0, (o,_) => { ((Model)o).Trace.Add("predicate-v"); return true; })];
    private static string Write(int route, bool typed, Model? value, XmlSerializerOptions options, XmlTypeInfo<Model> info) {
        XmlTypeInfo untyped = info; if (route == 0) return typed ? S.Serialize(value!, options, info) : S.Serialize((object?)value, options, untyped);
        if (route == 1) return Encoding.UTF8.GetString(typed ? S.SerializeToUtf8Bytes(value!, options, info) : S.SerializeToUtf8Bytes((object?)value, options, untyped));
        using var stream = new MemoryStream(); if (typed) S.Serialize(stream, value!, options, info); else S.Serialize(stream, (object?)value, options, untyped); Assert.True(stream.CanWrite); return Encoding.UTF8.GetString(stream.ToArray());
    }
    private static Model? Read(int route, bool typed, string xml, XmlSerializerOptions options, XmlTypeInfo<Model> info) {
        XmlTypeInfo untyped = info; if (route == 0) return typed ? S.Deserialize(xml, options, info) : (Model?)S.Deserialize(xml, options, untyped);
        byte[] bytes = Encoding.UTF8.GetBytes(xml); if (route == 2) return typed ? S.Deserialize(bytes.AsSpan(), options, info) : (Model?)S.Deserialize(bytes.AsSpan(), options, untyped);
        using var stream = new MemoryStream(bytes); var result = typed ? S.Deserialize(stream, options, info) : (Model?)S.Deserialize(stream, options, untyped); Assert.True(stream.CanRead); return result;
    }
    public sealed class Model { public int A; public int V; public string Text = ""; public List<string> Trace { get; } = []; }
    public sealed class Node { public int V; public Node? Next; public List<Node> Items = []; public Dictionary<string, Node> Map = new(StringComparer.Ordinal); public Holder? Foreign; }
    public sealed class Holder { public Node? Inner; }
    private sealed class PrivateModel { public int V; }
    public abstract class AbstractModel { public int V; }
    public sealed class Derived : AbstractModel { }
    private sealed class FixedResolver(XmlTypeInfo info) : IXmlTypeInfoResolver { public int Calls; public XmlTypeInfo? GetTypeInfo(Type type) { Calls++; return type == info.Type ? info : null; } }
    private sealed class FailingOutput : MemoryStream { public override void Write(byte[] buffer, int offset, int count) => throw new IOException("flush"); public override void Write(ReadOnlySpan<byte> buffer) => throw new IOException("flush"); }
    private sealed class Converter : XmlConverter<Model> { public int Writes, Reads; public override Model Read(CoreXmlReader reader, XmlSerializerOptions options) { Reads++; Assert.Equal("opaque", reader.ReadElementContentAsString()); return new Model(); } public override void Write(global::System.Text.Xml.CoreXmlWriter writer, Model value, XmlSerializerOptions options) { Writes++; writer.WriteString("opaque"); } }
}
