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

public sealed class LifecycleTests
{
    [Test]
    public void Lifecycle_slots_are_nullable_immutable_and_new_constructor_arguments_are_required()
    {
        var baseCtors = typeof(XmlTypeInfo).GetConstructors().OrderBy(c => c.GetParameters().Length).ToArray(); baseCtors.Select(c => c.GetParameters().Length).ShouldBe(new[] { 5, 9, 10, 13, 14 });
        var typedCtors = typeof(XmlTypeInfo<Model>).GetConstructors().OrderBy(c => c.GetParameters().Length).ToArray(); typedCtors.Select(c => c.GetParameters().Length).ShouldBe(new[] { 4, 5, 8, 9, 12, 13 });
        var lifecycle = new[] { typeof(string), typeof(Func<Model>), typeof(IEnumerable<XmlPropertyInfo>), typeof(string), typeof(Action<object>), typeof(Action<object>), typeof(Action<object>), typeof(Action<object>) };
        var baseLifecycle = typeof(XmlTypeInfo).GetConstructor(new[] { typeof(Type), typeof(string), typeof(Func<object>) }.Concat(lifecycle.Skip(2)).ToArray());
        var typedLifecycle = typeof(XmlTypeInfo<Model>).GetConstructor(lifecycle);
        baseLifecycle.ShouldNotBeNull(); typedLifecycle.ShouldNotBeNull();
        baseLifecycle.GetParameters().ShouldAllMatch(p => p.IsOptional.ShouldBeFalse()); typedLifecycle.GetParameters().ShouldAllMatch(p => p.IsOptional.ShouldBeFalse());
        Action<object> action = _ => throw new Exception("not during construction"); Action<object> after = _ => throw new Exception("after"); Action<object> beforeRead = _ => throw new Exception("before-read"); Action<object> afterRead = _ => throw new Exception("after-read"); var info = new XmlTypeInfo<Model>("m", null, [], "", action, after, beforeRead, afterRead);
        info.OnSerializing.ShouldBeSameAs(action); info.OnSerialized.ShouldBeSameAs(after); info.OnDeserializing.ShouldBeSameAs(beforeRead); info.OnDeserialized.ShouldBeSameAs(afterRead);
        foreach (var name in new[] { "OnSerializing", "OnSerialized", "OnDeserializing", "OnDeserialized" }) {
            var p = typeof(XmlTypeInfo).GetProperty(name)!; p.CanWrite.ShouldBeFalse(); new NullabilityInfoContext().Create(p).ReadState.ShouldBe(NullabilityState.Nullable); p.PropertyType.ShouldBe(typeof(Action<object>)); p.GetValue(new XmlTypeInfo<Model>("m", null, [])).ShouldBeNull();
        }
        new XmlTypeInfo<int>("i", null, [], "", null, null, null, null).OnSerializing.ShouldBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => new XmlTypeInfo(null!, "m", null, [], "", action, null, null, null));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlTypeInfo(typeof(Model), "m", null, [null!], "", action, null, null, null));
    }
    [TestCase(typeof(int))] [TestCase(typeof(string))] [TestCase(typeof(Uri))] [TestCase(typeof(List<int>))]
    [TestCase(typeof(Dictionary<string, int>))] [TestCase(typeof(int[]))] [TestCase(typeof(Span<int>))]
    [TestCase(typeof(IEnumerable<int>))] [TestCase(typeof(void))] [TestCase(typeof(ValueTuple<int>))]
    public void Every_nonnull_callback_slot_rejects_unadmitted_kinds_but_all_null_keeps_legacy_metadata(Type type)
    {
        for (int slot = 0; slot < 4; slot++) {
            Action<object>?[] callbacks = new Action<object>?[4]; callbacks[slot] = _ => throw new Exception("not called");
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => new XmlTypeInfo(type, "m", null, [], "", callbacks[0], callbacks[1], callbacks[2], callbacks[3])).Message.ShouldBe("Lifecycle callbacks require a non-scalar, non-enumerable class contract.");
        }
        new XmlTypeInfo(type, "m", null, [], "", null, null, null, null).Type.ShouldBe(type);
    }
    [TestCase(0,false,false)] [TestCase(0,false,true)] [TestCase(1,false,false)] [TestCase(1,false,true)] [TestCase(2,false,false)] [TestCase(2,false,true)]
    [TestCase(0,true,false)] [TestCase(0,true,true)] [TestCase(1,true,false)] [TestCase(1,true,true)] [TestCase(2,true,false)] [TestCase(2,true,true)]
    public void Twelve_explicit_routes_use_instance_local_lifecycle_order_and_real_values(int route, bool read, bool typed)
    {
        var value = new Model { A = 1, V = 2 }; Model? created = null;
        var info = new XmlTypeInfo<Model>("m", () => { created = new Model(); created.Trace.Add("factory"); return created; }, Members(), "",
            o => { o.ShouldBeSameAs(value); var m = (Model)o; m.Trace.Add("before-write"); m.A = 7; m.V = 9; },
            o => { o.ShouldBeSameAs(value); ((Model)o).Trace.Add("after-write"); ((Model)o).V = 99; },
            o => { o.ShouldBeSameAs(created); ((Model)o).Trace.Add("before-read"); ((Model)o).V = 100; },
            o => { o.ShouldBeSameAs(created); var m = (Model)o; m.Trace.Add("after-read"); m.V.ShouldBe(11); m.V++; });
        value.Trace.ShouldBeEmpty(); created.ShouldBeNull(); var options = new XmlSerializerOptions { TypeInfoResolver = XmlTypeInfoResolver.Combine() };
        if (!read) {
            Write(route, typed, value, options, info).ShouldBe("<m a=\"7\"><v>9</v></m>");
            NUnit.Framework.Assert.That(value.Trace, Is.EqualTo(new[] { "before-write", "get-a", "predicate-a", "get-v", "predicate-v", "after-write" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal)); value.V.ShouldBe(99); created.ShouldBeNull();
        }
        else {
            var copy = Read(route, typed, "<m a='12'><v>11</v></m>", options, info)!; copy.ShouldBeSameAs(created); copy.A.ShouldBe(12); copy.V.ShouldBe(12);
            NUnit.Framework.Assert.That(copy.Trace, Is.EqualTo(new[] { "factory", "before-read", "set-a", "set-v", "after-read" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal)); value.Trace.ShouldBeEmpty();
        }
    }
    [TestCase(0)] [TestCase(1)] [TestCase(2)]
    public void Writer_visits_sorted_attributes_before_content_and_each_predicate_once(int route)
    {
        var value = new Model();
        XmlPropertyInfo Member(string name, XmlMemberKind kind, int order, int number, bool include = true) =>
            new(name, typeof(int), o => { ((Model)o).Trace.Add("get-" + name); return number; },
                (o, v) => ((Model)o).V = (int)v!, kind, "", false, order,
                (o, v) => { v.ShouldBeOfType<int>().ShouldBe(number); ((Model)o).Trace.Add("predicate-" + name); return include; });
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
            Write(route, true, value, options, info).ShouldBe("<m a=\"1\" b=\"2\"><first>4</first><last>3</last></m>");
            NUnit.Framework.Assert.That(value.Trace, Is.EqualTo(new[] { "before", "get-a", "predicate-a", "get-b", "predicate-b", "get-first", "predicate-first",
                "get-skip", "predicate-skip", "get-last", "predicate-last", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        }
    }
    [TestCase(0)] [TestCase(1)] [TestCase(2)] [TestCase(3)]
    public void Callback_faults_and_cancellation_keep_identity_and_never_retry_or_run_later_hooks(int slot)
    {
        foreach (bool cancellation in new[] { false, true }) {
            Exception failure = cancellation ? new OperationCanceledException(new CancellationToken(true)) : new IOException("callback"); int[] calls = new int[4]; Action<object>[] actions = Enumerable.Range(0, 4).Select(i => new Action<object>(_ => { calls[i]++; if (i == slot) throw failure; })).ToArray();
            var info = new XmlTypeInfo<Model>("m", () => new Model(), Members(), "", actions[0], actions[1], actions[2], actions[3]);
            var error = slot < 2 ? TestRecord.Exception(() => S.Serialize(new Model(), new XmlSerializerOptions(), info)) : TestRecord.Exception(() => S.Deserialize("<m a='7'><v>9</v></m>", new XmlSerializerOptions(), info));
            error.ShouldBeSameAs(failure); calls[slot].ShouldBe(1); calls[0].ShouldBe(slot < 2 ? 1 : 0); calls[1].ShouldBe(slot == 1 ? 1 : 0); calls[2].ShouldBe(slot >= 2 ? 1 : 0); calls[3].ShouldBe(slot == 3 ? 1 : 0);
        }
    }
    [TestCase("getter")] [TestCase("setter")] [TestCase("required")]
    public void Failed_binding_or_member_access_never_runs_the_after_hook(string kind)
    {
        int before = 0, after = 0; var failure = new IOException("member");
        var member = new XmlPropertyInfo("v", typeof(int), _ => throw failure, (_, _) => throw failure, XmlMemberKind.Element, "", true);
        var info = new XmlTypeInfo<Model>("m", () => new Model(), [member], "", _ => before++, _ => after++, o => { before++; ((Model)o).V = 900; }, _ => after++);
        if (string.Equals(kind, "getter", StringComparison.Ordinal)) ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => S.Serialize(new Model(), new XmlSerializerOptions(), info)).ShouldBeSameAs(failure);
        else if (string.Equals(kind, "setter", StringComparison.Ordinal)) ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => S.Deserialize("<m><v>9</v></m>", new XmlSerializerOptions(), info)).ShouldBeSameAs(failure);
        else ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize("<m/>", new XmlSerializerOptions(), info));
        before.ShouldBe(1); after.ShouldBe(0);
    }
    [TestCase(false)] [TestCase(true)]
    public void Explicit_converter_conflicts_reject_all_slots_transports_and_null_nil_before_payload(bool typed)
    {
        for (int slot = 0; slot < 4; slot++) for (int route = 0; route < 3; route++) foreach (bool nil in new[] { false, true }) {
            int calls = 0, factories = 0; Action<object>?[] actions = new Action<object>?[4]; actions[slot] = _ => calls++;
            var info = new XmlTypeInfo<Model>("m", () => { factories++; return new Model(); }, Members(), "", actions[0], actions[1], actions[2], actions[3]); var converter = new Converter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
            string xml = nil ? "<m xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>" : "<m>opaque</m>";
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Write(route, typed, nil ? null : new Model(), options, info)).Message.ShouldBe("Lifecycle callbacks cannot be combined with an opaque converter.");
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Read(route, typed, xml, options, info)).Message.ShouldBe("Lifecycle callbacks cannot be combined with an opaque converter.");
            calls.ShouldBe(0); factories.ShouldBe(0); converter.Writes.ShouldBe(0); converter.Reads.ShouldBe(0);
        }
    }

    [Test]
    public void Nil_and_empty_contracts_do_not_invent_payload_and_converter_first_paths_do_not_resolve_callbacks()
    {
        int calls = 0, factories = 0; var info = new XmlTypeInfo<Model>("m", () => { factories++; return new Model(); }, [], "", _ => calls++, _ => calls++, _ => calls++, _ => calls++);
        S.Serialize<Model>(null!, new XmlSerializerOptions(), info).ShouldContain("nil=\"true\"",Shouldly.Case.Sensitive); S.Deserialize("<m xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>", new XmlSerializerOptions(), info).ShouldBeNull(); calls.ShouldBe(0); factories.ShouldBe(0);
        XElement.Parse(S.Serialize(new Model(), new XmlSerializerOptions(), info)).Nodes().ShouldBeEmpty(); S.Deserialize("<m/>", new XmlSerializerOptions(), info).ShouldNotBeNull(); calls.ShouldBe(4); factories.ShouldBe(1);
        var resolver = new FixedResolver(info); var options = new XmlSerializerOptions { TypeInfoResolver = resolver }; var converter = new Converter(); options.Converters.Add(converter);
        S.Serialize(new Model(), options).ShouldBe("<Model>opaque</Model>"); S.Deserialize<Model>("<Model>opaque</Model>", options).ShouldNotBeNull(); resolver.Calls.ShouldBe(0); calls.ShouldBe(4); converter.Writes.ShouldBe(1); converter.Reads.ShouldBe(1);
        var allNull = new XmlTypeInfo<Model>("m", null, [], "", null, null, null, null); S.Serialize(new Model(), options, allNull).ShouldBe("<m>opaque</m>"); S.Deserialize("<m>opaque</m>", options, allNull).ShouldNotBeNull();
    }

    [Test]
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
        string xml = S.Serialize(root, options, info); NUnit.Framework.Assert.That(trace, Is.EqualTo(new[] { "bw:1", "bw:2", "aw:2", "bw:3", "aw:3", "bw:4", "aw:4", "bw:5", "aw:5", "aw:1" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal)); trace.Clear();
        var copy = S.Deserialize(xml, options, info)!; copy.Next!.V.ShouldBe(2); copy.Items.Single().V.ShouldBe(3); copy.Map["k"].V.ShouldBe(4); copy.Foreign!.Inner!.V.ShouldBe(5); factories.ShouldBe(5); trace.Count(s => string.Equals(s, "br", StringComparison.Ordinal)).ShouldBe(5); NUnit.Framework.Assert.That(trace.Where(s => s.StartsWith("ar:", StringComparison.Ordinal)), Is.EqualTo(new[] { "ar:2", "ar:3", "ar:4", "ar:5", "ar:1" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        resolver.Calls.ShouldBe(1); ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(root, options)); resolver.Calls.ShouldBe(2); ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(root, options)); resolver.Calls.ShouldBe(2);
    }

    [Test]
    public void Nonpublic_and_abstract_manual_read_factories_keep_identity_and_subtype_write_rejection()
    {
        PrivateModel? created = null; object? receiver = null;
        var privateInfo = new XmlTypeInfo<PrivateModel>("p", () => created = new PrivateModel(), [new XmlPropertyInfo("v", typeof(int), o => ((PrivateModel)o).V, (o,v) => ((PrivateModel)o).V = (int)v!)], "", null, null, o => receiver = o, null);
        S.Deserialize("<p><v>7</v></p>", new XmlSerializerOptions(), privateInfo)!.V.ShouldBe(7); receiver.ShouldBeSameAs(created);
        int writes = 0; var abstractInfo = new XmlTypeInfo<AbstractModel>("a", () => new Derived(), [new XmlPropertyInfo("v", typeof(int), o => ((AbstractModel)o).V, (o,v) => ((AbstractModel)o).V = (int)v!)], "", _ => writes++, null, o => o.ShouldBeOfType<Derived>(), null);
        S.Deserialize("<a><v>9</v></a>", new XmlSerializerOptions(), abstractInfo)!.V.ShouldBe(9); ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize<AbstractModel>(new Derived(), new XmlSerializerOptions(), abstractInfo)); writes.ShouldBe(0);
    }
    [TestCase(false)] [TestCase(true)]
    public void Invalid_factory_results_never_reach_read_callbacks(bool wrongType)
    {
        int calls = 0; var info = new XmlTypeInfo(typeof(Model), "m", () => wrongType ? new object() : null!, [], "", null, null, _ => calls++, _ => calls++);
        if (wrongType) ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Deserialize("<m/>", new XmlSerializerOptions(), info)); else ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize("<m/>", new XmlSerializerOptions(), info)); calls.ShouldBe(0);
    }

    [Test]
    public void After_read_is_object_local_not_document_completion_and_prefetch_can_fail_first()
    {
        int before = 0, after = 0; var info = new XmlTypeInfo<Model>("m", () => new Model(), [], "", null, null, _ => before++, _ => after++);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize("<m><!--", new XmlSerializerOptions(), info)); before.ShouldBe(1); after.ShouldBe(0);
        before = after = 0; ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize("<m/><!--ok--><m/>", new XmlSerializerOptions(), info)); before.ShouldBe(1); after.ShouldBe(1);
    }

    [Test]
    public void Definitions_and_modifier_owners_remain_isolated_and_callbacks_allow_bounded_public_reentry()
    {
        int a = 0, b = 0, modifiers = 0; var source = new XmlTypeInfo<Model>("m", () => new Model(), []); var resolver = new FixedResolver(source);
        var left = new XmlSerializerOptions { TypeInfoResolver = resolver.WithAddedModifier(i => new XmlTypeInfo(i.Type, "left", i.CreateObject, i.Properties, "", _ => Interlocked.Increment(ref a), null, null, null)) };
        var right = new XmlSerializerOptions { TypeInfoResolver = resolver.WithAddedModifier(i => { Interlocked.Increment(ref modifiers); return new XmlTypeInfo(i.Type, "right", i.CreateObject, i.Properties, "", _ => Interlocked.Increment(ref b), null, null, null); }) };
        left.MakeReadOnly(); right.MakeReadOnly(); Parallel.For(0, 32, n => XElement.Parse(S.Serialize(new Model(), n % 2 == 0 ? left : right)).Name.LocalName.ShouldBe(n % 2 == 0 ? "left" : "right"));
        a.ShouldBe(16); b.ShouldBe(16); modifiers.ShouldBe(1); source.OnSerializing.ShouldBeNull();
        var info = new XmlTypeInfo<Model>("m", null, [], "", _ => S.Serialize(7, left, new XmlTypeInfo<int>("inner", null, [])).ShouldBe("<inner>7</inner>"), null, null, null); XElement.Parse(S.Serialize(new Model(), left, info)).Nodes().ShouldBeEmpty(); a.ShouldBe(16);
    }

    [Test]
    public void Text_binding_and_output_flush_have_object_local_completion()
    {
        var info = new XmlTypeInfo<Model>("m", () => new Model(), [new XmlPropertyInfo("text", typeof(string), o => ((Model)o).Text, (o,v) => ((Model)o).Text = (string)v!, XmlMemberKind.Text)], "", o => ((Model)o).Text = "body", null, o => ((Model)o).Text = "seed", o => ((Model)o).Text += "!");
        S.Serialize(new Model(), new XmlSerializerOptions(), info).ShouldBe("<m>body</m>"); S.Deserialize("<m>bound</m>", new XmlSerializerOptions(), info)!.Text.ShouldBe("bound!");
        int after = 0; var empty = new XmlTypeInfo<Model>("m", null, [], "", null, _ => after++, null, null); using var output = new FailingOutput();
        ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => S.Serialize(output, new Model(), new XmlSerializerOptions(), empty)); after.ShouldBe(1); output.CanWrite.ShouldBeTrue();
    }

    private static XmlPropertyInfo[] Members() => [
        new("a", typeof(int), o => { var m = (Model)o; m.Trace.Add("get-a"); return m.A; }, (o,v) => { var m = (Model)o; m.Trace.Add("set-a"); m.A = (int)v!; }, XmlMemberKind.Attribute, "", false, 0, (o,_) => { ((Model)o).Trace.Add("predicate-a"); return true; }),
        new("v", typeof(int), o => { var m = (Model)o; m.Trace.Add("get-v"); return m.V; }, (o,v) => { var m = (Model)o; m.Trace.Add("set-v"); m.V = (int)v!; }, XmlMemberKind.Element, "", true, 0, (o,_) => { ((Model)o).Trace.Add("predicate-v"); return true; })];
    private static string Write(int route, bool typed, Model? value, XmlSerializerOptions options, XmlTypeInfo<Model> info) {
        XmlTypeInfo untyped = info; if (route == 0) return typed ? S.Serialize(value!, options, info) : S.Serialize((object?)value, options, untyped);
        if (route == 1) return Encoding.UTF8.GetString(typed ? S.SerializeToUtf8Bytes(value!, options, info) : S.SerializeToUtf8Bytes((object?)value, options, untyped));
        using var stream = new MemoryStream(); if (typed) S.Serialize(stream, value!, options, info); else S.Serialize(stream, (object?)value, options, untyped); stream.CanWrite.ShouldBeTrue(); return Encoding.UTF8.GetString(stream.ToArray());
    }
    private static Model? Read(int route, bool typed, string xml, XmlSerializerOptions options, XmlTypeInfo<Model> info) {
        XmlTypeInfo untyped = info; if (route == 0) return typed ? S.Deserialize(xml, options, info) : (Model?)S.Deserialize(xml, options, untyped);
        byte[] bytes = Encoding.UTF8.GetBytes(xml); if (route == 2) return typed ? S.Deserialize(bytes.AsSpan(), options, info) : (Model?)S.Deserialize(bytes.AsSpan(), options, untyped);
        using var stream = new MemoryStream(bytes); var result = typed ? S.Deserialize(stream, options, info) : (Model?)S.Deserialize(stream, options, untyped); stream.CanRead.ShouldBeTrue(); return result;
    }
    public sealed class Model { public int A; public int V; public string Text = ""; public List<string> Trace { get; } = []; }
    public sealed class Node { public int V; public Node? Next; public List<Node> Items = []; public Dictionary<string, Node> Map = new(StringComparer.Ordinal); public Holder? Foreign; }
    public sealed class Holder { public Node? Inner; }
    private sealed class PrivateModel { public int V; }
    public abstract class AbstractModel { public int V; }
    public sealed class Derived : AbstractModel { }
    private sealed class FixedResolver(XmlTypeInfo info) : IXmlTypeInfoResolver { public int Calls; public XmlTypeInfo? GetTypeInfo(Type type) { Calls++; return type == info.Type ? info : null; } }
    private sealed class FailingOutput : MemoryStream { public override void Write(byte[] buffer, int offset, int count) => throw new IOException("flush"); public override void Write(ReadOnlySpan<byte> buffer) => throw new IOException("flush"); }
    private sealed class Converter : XmlConverter<Model> { public int Writes, Reads; public override Model Read(CoreXmlReader reader, XmlSerializerOptions options) { Reads++; reader.ReadElementContentAsString().ShouldBe("opaque"); return new Model(); } public override void Write(global::CoreXml.CoreXmlWriter writer, Model value, XmlSerializerOptions options) { Writes++; writer.WriteString("opaque"); } }
}
