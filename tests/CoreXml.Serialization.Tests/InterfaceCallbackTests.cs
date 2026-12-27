using System.Collections;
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

public sealed class InterfaceCallbackTests
{
    [Test]
    public void Four_interfaces_have_exact_parameterless_void_contracts()
    {
        foreach (var type in new[] { typeof(IXmlOnSerializing), typeof(IXmlOnSerialized), typeof(IXmlOnDeserializing), typeof(IXmlOnDeserialized) }) {
            (type.IsPublic && type.IsInterface).ShouldBeTrue(); type.GetInterfaces().ShouldBeEmpty(); var method = type.GetMethods().ShouldHaveSingleItem();
            method.Name.ShouldBe(type.Name[4..]); method.ReturnType.ShouldBe(typeof(void)); method.GetParameters().ShouldBeEmpty(); method.IsAbstract.ShouldBeTrue(); (method.IsGenericMethod || method.IsStatic).ShouldBeFalse(); type.Namespace.ShouldBe("CoreXml.Serialization");
        }
    }
    [TestCase(typeof(BeforeWrite),0)] [TestCase(typeof(AfterWrite),1)] [TestCase(typeof(BeforeRead),2)] [TestCase(typeof(AfterRead),3)]
    public void Reflection_maps_only_the_implemented_slot(Type type, int slot)
    {
        var info = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(type)!; var value = (Counter)info.CreateObject!(); var actions = Slots(info);
        for (int i = 0; i < 4; i++) { (actions[i] is not null).ShouldBe(i == slot); actions[i]?.Invoke(value); }
        value.Calls.ShouldBe(1);
    }
    [TestCase(typeof(Inherited),1)] [TestCase(typeof(Overridden),10)] [TestCase(typeof(Reimplemented),20)] [TestCase(typeof(Explicit),30)] [TestCase(typeof(Convention),0)]
    public void Interface_dispatch_not_method_names_controls_single_invocation(Type type, int expected)
    {
        var value = (Counter)Activator.CreateInstance(type)!; S.Serialize((object)value, type, new XmlSerializerOptions()); value.Calls.ShouldBe(expected);
    }
    [TestCase(0,false)] [TestCase(1,false)] [TestCase(2,false)] [TestCase(0,true)] [TestCase(1,true)] [TestCase(2,true)]
    public void Reflection_and_generated_owners_execute_real_lifecycle_in_every_transport(int route, bool generated)
    {
        var (options, info) = Owner(generated); Slots(info).ShouldAllMatch(a => a.ShouldNotBeNull()); var value = new InterfaceLifecycleModel { A = 1, V = 2 }; value.Trace.Clear();
        string xml = Write(route, value, options); var tree = XElement.Parse(xml); tree.Attribute("a")!.Value.ShouldBe("7"); tree.Element("V")!.Value.ShouldBe("9"); value.RawV.ShouldBe(99); value.Receiver.ShouldBeSameAs(value);
        NUnit.Framework.Assert.That(value.Trace, Is.EqualTo(new[] { "before-write", "get-a", "get-v", "after-write" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        var copy = Read(route, "<m a='12'><V>11</V></m>", options)!; copy.RawA.ShouldBe(12); copy.RawV.ShouldBe(12); copy.Receiver.ShouldBeSameAs(copy);
        NUnit.Framework.Assert.That(copy.Trace, Is.EqualTo(new[] { "ctor", "before-read", "set-a", "set-v", "after-read" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
    }
    [TestCase(false,0)] [TestCase(false,1)] [TestCase(false,2)] [TestCase(true,0)] [TestCase(true,1)] [TestCase(true,2)]
    public void Replacement_slots_alone_are_authoritative_even_on_interface_models(bool generated, int form)
    {
        var (_, source) = Owner(generated); int custom = 0, modifiers = 0;
        XmlTypeInfo Replacement(XmlTypeInfo i) => form switch {
            0 => new XmlTypeInfo(i.Type, "m", i.CreateObject, i.Properties),
            1 => new XmlTypeInfo<InterfaceLifecycleModel>("m", () => (InterfaceLifecycleModel)i.CreateObject!(), i.Properties),
            _ => new XmlTypeInfo(i.Type, "m", i.CreateObject, i.Properties, "", o => { custom++; ((InterfaceLifecycleModel)o).V = 23; }, null, null, o => { custom++; ((InterfaceLifecycleModel)o).V = 16; }) };
        var options = new XmlSerializerOptions { TypeInfoResolver = new FixedResolver(source).WithAddedModifier(i => { modifiers++; return Replacement(i); }) }; var value = new InterfaceLifecycleModel { A = 1, V = 2 }; value.Trace.Clear();
        XElement.Parse(S.Serialize(value, options)).Element("V")!.Value.ShouldBe(form == 2 ? "23" : "2"); value.Trace.Contains("before-write", StringComparer.Ordinal).ShouldBeFalse(); value.Trace.Contains("after-write", StringComparer.Ordinal).ShouldBeFalse();
        var copy = S.Deserialize<InterfaceLifecycleModel>("<m a='12'><V>11</V></m>", options)!; copy.RawV.ShouldBe(form == 2 ? 16 : 11); copy.RawA.ShouldBe(12); copy.Trace.Contains("before-read", StringComparer.Ordinal).ShouldBeFalse(); copy.Trace.Contains("after-read", StringComparer.Ordinal).ShouldBeFalse(); modifiers.ShouldBe(1); custom.ShouldBe(form == 2 ? 2 : 0); Slots(source).ShouldAllMatch(a => a.ShouldNotBeNull());
        var manual = Replacement(source); (manual.OnSerializing is not null).ShouldBe(form == 2);
    }
    [TestCase(false)] [TestCase(true)]
    public void Converter_first_paths_stay_opaque_and_explicit_discovered_slots_conflict_even_for_nil(bool generated)
    {
        var (_, info) = Owner(generated); var resolver = new FixedResolver(info); var converter = new Converter(); var options = new XmlSerializerOptions { TypeInfoResolver = resolver }; options.Converters.Add(converter); var value = new InterfaceLifecycleModel(); value.Trace.Clear();
        S.Serialize(value, options).ShouldBe("<InterfaceLifecycleModel>opaque</InterfaceLifecycleModel>"); var opaque = S.Deserialize<InterfaceLifecycleModel>("<InterfaceLifecycleModel>opaque</InterfaceLifecycleModel>", options)!; NUnit.Framework.Assert.That(opaque.Trace, Is.EqualTo(new[] { "ctor" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal)); opaque.Receiver.ShouldBeNull(); resolver.Calls.ShouldBe(0); value.Trace.ShouldBeEmpty(); converter.Reads.ShouldBe(1); converter.Writes.ShouldBe(1);
        for (int route = 0; route < 3; route++) foreach (bool nil in new[] { false, true }) {
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Write(route, nil ? null : value, options, info)).Message.ShouldBe("Lifecycle callbacks cannot be combined with an opaque converter.");
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Read(route, nil ? "<m xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>" : "<m>opaque</m>", options, info));
        }
        converter.Reads.ShouldBe(1); converter.Writes.ShouldBe(1); resolver.Calls.ShouldBe(0); value.Trace.ShouldBeEmpty();
        int factories = 0; var tracked = new XmlTypeInfo(info.Type, "m", () => { factories++; return info.CreateObject!(); }, info.Properties, "", info.OnSerializing, info.OnSerialized, info.OnDeserializing, info.OnDeserialized);
        Write(0, null, new XmlSerializerOptions(), tracked).ShouldContain("nil=\"true\"",Shouldly.Case.Sensitive); Read(0, "<m xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>", new XmlSerializerOptions(), tracked).ShouldBeNull(); factories.ShouldBe(0);
    }

    [Test]
    public void Default_scalar_enumerable_and_struct_profiles_do_not_discover_callbacks()
    {
        foreach (var type in new[] { typeof(string), typeof(Uri), typeof(byte[]), typeof(GenericEnumerable), typeof(NongenericEnumerable), typeof(ListHook) }) Slots(ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(type)!).ShouldAllMatch(a => a.ShouldBeNull());
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(StructHook)));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => new XmlTypeInfo<StructHook>("s", null, [], "", _ => { }, null, null, null));
    }
    [TestCase(false,0)] [TestCase(false,1)] [TestCase(false,2)] [TestCase(false,3)] [TestCase(true,0)] [TestCase(true,1)] [TestCase(true,2)] [TestCase(true,3)]
    public void Interface_failures_and_cancellation_are_not_wrapped_retried_or_followed_by_after_hooks(bool generated, int slot)
    {
        var (_, source) = Owner(generated); string[] names = ["before-write", "after-write", "before-read", "after-read"];
        foreach (bool cancel in new[] { false, true }) {
            Exception failure = cancel ? new OperationCanceledException(new CancellationToken(true)) : new IOException("hook"); var value = new InterfaceLifecycleModel { Fault = names[slot], Failure = failure }; value.Trace.Clear();
            var info = new XmlTypeInfo(source.Type, "m", () => value, source.Properties, "", source.OnSerializing, source.OnSerialized, source.OnDeserializing, source.OnDeserialized);
            Exception? error = slot < 2 ? TestRecord.Exception(() => S.Serialize((object)value, new XmlSerializerOptions(), info)) : TestRecord.Exception(() => S.Deserialize("<m a='12'><V>11</V></m>", new XmlSerializerOptions(), info));
            error.ShouldBeSameAs(failure); value.Trace.Count(s => string.Equals(s, names[slot], StringComparison.Ordinal)).ShouldBe(1); if (slot == 0) value.Trace.Contains("after-write", StringComparer.Ordinal).ShouldBeFalse(); if (slot == 2) value.Trace.Contains("after-read", StringComparer.Ordinal).ShouldBeFalse(); value.Receiver.ShouldBeSameAs(value);
        }
    }
    [TestCase(false)] [TestCase(true)]
    public void Callback_initializers_do_not_satisfy_required_presence(bool generated)
    {
        var (_, source) = Owner(generated); var value = new InterfaceLifecycleModel(); value.Trace.Clear(); var info = new XmlTypeInfo(source.Type, "m", () => value, source.Properties, "", source.OnSerializing, source.OnSerialized, source.OnDeserializing, source.OnDeserialized);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize("<m a='12'/>", new XmlSerializerOptions(), info)); value.RawV.ShouldBe(100); value.Trace.Contains("before-read", StringComparer.Ordinal).ShouldBeTrue(); value.Trace.Contains("after-read", StringComparer.Ordinal).ShouldBeFalse();
    }
    [TestCase(false)] [TestCase(true)]
    public void Nested_direct_list_and_dictionary_objects_each_receive_their_own_hooks(bool generated)
    {
        var (options, _) = Owner(generated); var root = new InterfaceEnvelope { Direct = new(), Items = [new()], Map = new(StringComparer.Ordinal) { ["k"] = new() } }; var originals = new[] { root.Direct, root.Items[0], root.Map["k"] };
        var xml = S.Serialize(root, options); foreach (var model in originals) { model.RawV.ShouldBe(99); model.Trace.Count(s => string.Equals(s, "before-write", StringComparison.Ordinal)).ShouldBe(1); model.Trace.Count(s => string.Equals(s, "after-write", StringComparison.Ordinal)).ShouldBe(1); model.Receiver.ShouldBeSameAs(model); }
        var copy = S.Deserialize<InterfaceEnvelope>(xml, options)!; foreach (var model in new[] { copy.Direct, copy.Items[0], copy.Map["k"] }) { model.RawV.ShouldBe(10); model.RawA.ShouldBe(7); model.Trace.Count(s => string.Equals(s, "ctor", StringComparison.Ordinal)).ShouldBe(1); model.Trace.Count(s => string.Equals(s, "before-read", StringComparison.Ordinal)).ShouldBe(1); model.Trace.Count(s => string.Equals(s, "after-read", StringComparison.Ordinal)).ShouldBe(1); model.Receiver.ShouldBeSameAs(model); }
    }
    [TestCase(false)] [TestCase(true)]
    public void Callback_public_reentry_uses_an_independent_operation(bool generated)
    {
        var (options, _) = Owner(generated); var value = new InterfaceLifecycleModel { ReentryOptions = options }; S.Serialize(value, options); value.InnerWire.ShouldBe("<inner>7</inner>"); value.Trace.Count(s => string.Equals(s, "before-write", StringComparison.Ordinal)).ShouldBe(1); value.Trace.Count(s => string.Equals(s, "after-write", StringComparison.Ordinal)).ShouldBe(1);
    }
    [TestCase(false)] [TestCase(true)]
    public void Shared_definitions_do_not_share_per_instance_execution_state(bool generated)
    {
        var (options, info) = Owner(generated); options.MakeReadOnly(); Parallel.For(0, 32, _ => { var value = new InterfaceLifecycleModel(); value.Trace.Clear(); string xml = S.Serialize(value, options); value.RawV.ShouldBe(99); value.Trace.Count(s => string.Equals(s, "before-write", StringComparison.Ordinal)).ShouldBe(1); value.Trace.Count(s => string.Equals(s, "after-write", StringComparison.Ordinal)).ShouldBe(1); var copy = S.Deserialize<InterfaceLifecycleModel>(xml, options)!; copy.RawV.ShouldBe(10); copy.Trace.Count(s => string.Equals(s, "before-read", StringComparison.Ordinal)).ShouldBe(1); copy.Trace.Count(s => string.Equals(s, "after-read", StringComparison.Ordinal)).ShouldBe(1); copy.Receiver.ShouldBeSameAs(copy); }); Slots(info).ShouldAllMatch(a => a.ShouldNotBeNull());
    }

    private static (XmlSerializerOptions Options, XmlTypeInfo Info) Owner(bool generated) { if (generated) { var c = new TestContext(); return (c.Options, c.GetTypeInfo(typeof(InterfaceLifecycleModel))!); } return (new XmlSerializerOptions(), ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(InterfaceLifecycleModel))!); }
    private static Action<object>?[] Slots(XmlTypeInfo i) => [i.OnSerializing, i.OnSerialized, i.OnDeserializing, i.OnDeserialized];
    private static string Write(int route, InterfaceLifecycleModel? value, XmlSerializerOptions options, XmlTypeInfo? info = null) {
        if (route == 0) return info is null ? S.Serialize(value!, options) : S.Serialize((object?)value, options, info);
        if (route == 1) return Encoding.UTF8.GetString(info is null ? S.SerializeToUtf8Bytes(value!, options) : S.SerializeToUtf8Bytes((object?)value, options, info));
        using var stream = new MemoryStream(); if (info is null) S.Serialize(stream, value!, options); else S.Serialize(stream, (object?)value, options, info); stream.CanWrite.ShouldBeTrue(); return Encoding.UTF8.GetString(stream.ToArray());
    }
    private static InterfaceLifecycleModel? Read(int route, string xml, XmlSerializerOptions options, XmlTypeInfo? info = null) {
        if (route == 0) return info is null ? S.Deserialize<InterfaceLifecycleModel>(xml, options) : (InterfaceLifecycleModel?)S.Deserialize(xml, options, info);
        byte[] bytes = Encoding.UTF8.GetBytes(xml); if (route == 1) return info is null ? S.Deserialize<InterfaceLifecycleModel>(bytes.AsSpan(), options) : (InterfaceLifecycleModel?)S.Deserialize(bytes.AsSpan(), options, info);
        using var stream = new MemoryStream(bytes); var result = info is null ? S.Deserialize<InterfaceLifecycleModel>(stream, options) : (InterfaceLifecycleModel?)S.Deserialize(stream, options, info); stream.CanRead.ShouldBeTrue(); return result;
    }
    public class Counter { [XmlIgnore] public int Calls { get; set; } }
    public sealed class BeforeWrite : Counter, IXmlOnSerializing { public void OnSerializing() => Calls++; }
    public sealed class AfterWrite : Counter, IXmlOnSerialized { public void OnSerialized() => Calls++; }
    public sealed class BeforeRead : Counter, IXmlOnDeserializing { public void OnDeserializing() => Calls++; }
    public sealed class AfterRead : Counter, IXmlOnDeserialized { public void OnDeserialized() => Calls++; }
    public class HookBase : Counter, IXmlOnSerializing { public virtual void OnSerializing() => Calls++; }
    public sealed class Inherited : HookBase;
    public sealed class Overridden : HookBase { public override void OnSerializing() => Calls += 10; }
    public sealed class Reimplemented : HookBase, IXmlOnSerializing { void IXmlOnSerializing.OnSerializing() => Calls += 20; }
    public sealed class Explicit : Counter, IXmlOnSerializing { void IXmlOnSerializing.OnSerializing() => Calls += 30; public void OnSerializing() => Calls += 1000; }
    public sealed class Convention : Counter { public void OnSerializing() => Calls += 1000; }
    public sealed class GenericEnumerable : Counter, IEnumerable<int>, IXmlOnSerializing { public IEnumerator<int> GetEnumerator() => Enumerable.Empty<int>().GetEnumerator(); IEnumerator IEnumerable.GetEnumerator() => GetEnumerator(); public void OnSerializing() => Calls++; }
    public sealed class NongenericEnumerable : Counter, IEnumerable, IXmlOnSerialized { public IEnumerator GetEnumerator() => Array.Empty<int>().GetEnumerator(); public void OnSerialized() => Calls++; }
    public sealed class ListHook : List<int>, IXmlOnSerializing { public void OnSerializing() => throw new Exception("collection callback"); }
    public struct StructHook : IXmlOnSerializing { public void OnSerializing() => throw new Exception("struct callback"); }
    private sealed class FixedResolver(XmlTypeInfo info) : IXmlTypeInfoResolver { public int Calls; public XmlTypeInfo? GetTypeInfo(Type type) { Calls++; return type == info.Type ? info : null; } }
    private sealed class Converter : XmlConverter<InterfaceLifecycleModel> { public int Reads, Writes; public override InterfaceLifecycleModel Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; reader.ReadElementContentAsString().ShouldBe("opaque"); return new(); } public override void Write(global::CoreXml.CoreXmlWriter writer, InterfaceLifecycleModel value, XmlSerializerOptions options) { Writes++; writer.WriteString("opaque"); } }
}

[XmlRoot("m")]
public sealed class InterfaceLifecycleModel : IXmlOnSerializing, IXmlOnSerialized, IXmlOnDeserializing, IXmlOnDeserialized
{
    private int _a, _v;
    public InterfaceLifecycleModel() => Trace.Add("ctor");
    [XmlAttribute("a")] public int A { get { Trace.Add("get-a"); return _a; } set { Trace.Add("set-a"); _a = value; } }
    [XmlRequired] public int V { get { Trace.Add("get-v"); return _v; } set { Trace.Add("set-v"); _v = value; } }
    [XmlIgnore] public int RawA => _a;
    [XmlIgnore] public int RawV => _v;
    [XmlIgnore] public List<string> Trace { get; } = [];
    [XmlIgnore] public object? Receiver { get; private set; }
    [XmlIgnore] public Exception? Failure { get; set; }
    [XmlIgnore] public string Fault { get; set; } = "";
    [XmlIgnore] public XmlSerializerOptions? ReentryOptions { get; set; }
    [XmlIgnore] public string? InnerWire { get; private set; }
    private void Call(string name) { Receiver = this; Trace.Add(name); if (string.Equals(Fault, name, StringComparison.Ordinal)) throw Failure!; }
    public void OnSerializing() { Call("before-write"); _a = 7; _v = 9; if (ReentryOptions is not null) InnerWire = S.Serialize(7, ReentryOptions, new XmlTypeInfo<int>("inner", null, [])); }
    public void OnSerialized() { Call("after-write"); _v = 99; }
    public void OnDeserializing() { Call("before-read"); _v = 100; }
    public void OnDeserialized() { Call("after-read"); _v++; }
}
public sealed class InterfaceEnvelope { public InterfaceLifecycleModel Direct { get; set; } = null!; public List<InterfaceLifecycleModel> Items { get; set; } = []; public Dictionary<string, InterfaceLifecycleModel> Map { get; set; } = new(StringComparer.Ordinal); }
[XmlSerializable(typeof(InterfaceLifecycleModel))] [XmlSerializable(typeof(InterfaceEnvelope))]
public partial class TestContext;
