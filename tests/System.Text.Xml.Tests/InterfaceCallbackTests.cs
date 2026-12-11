using System.Collections;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using System.Xml.Linq;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class InterfaceCallbackTests
{
    [Fact]
    public void Four_interfaces_have_exact_parameterless_void_contracts()
    {
        foreach (var type in new[] { typeof(IXmlOnSerializing), typeof(IXmlOnSerialized), typeof(IXmlOnDeserializing), typeof(IXmlOnDeserialized) }) {
            Assert.True(type.IsPublic && type.IsInterface); Assert.Empty(type.GetInterfaces()); var method = Assert.Single(type.GetMethods());
            Assert.Equal(type.Name[4..], method.Name); Assert.Equal(typeof(void), method.ReturnType); Assert.Empty(method.GetParameters()); Assert.True(method.IsAbstract); Assert.False(method.IsGenericMethod || method.IsStatic); Assert.Equal("System.Text.Xml.Serialization", type.Namespace);
        }
    }

    [Theory]
    [InlineData(typeof(BeforeWrite), 0)] [InlineData(typeof(AfterWrite), 1)] [InlineData(typeof(BeforeRead), 2)] [InlineData(typeof(AfterRead), 3)]
    public void Reflection_maps_only_the_implemented_slot(Type type, int slot)
    {
        var info = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(type)!; var value = (Counter)info.CreateObject!(); var actions = Slots(info);
        for (int i = 0; i < 4; i++) { Assert.Equal(i == slot, actions[i] is not null); actions[i]?.Invoke(value); }
        Assert.Equal(1, value.Calls);
    }

    [Theory]
    [InlineData(typeof(Inherited), 1)] [InlineData(typeof(Overridden), 10)] [InlineData(typeof(Reimplemented), 20)] [InlineData(typeof(Explicit), 30)] [InlineData(typeof(Convention), 0)]
    public void Interface_dispatch_not_method_names_controls_single_invocation(Type type, int expected)
    {
        var value = (Counter)Activator.CreateInstance(type)!; S.Serialize((object)value, type, new XmlSerializerOptions()); Assert.Equal(expected, value.Calls);
    }

    [Theory]
    [InlineData(0, false)] [InlineData(1, false)] [InlineData(2, false)] [InlineData(0, true)] [InlineData(1, true)] [InlineData(2, true)]
    public void Reflection_and_generated_owners_execute_real_lifecycle_in_every_transport(int route, bool generated)
    {
        var (options, info) = Owner(generated); Assert.All(Slots(info), a => Assert.NotNull(a)); var value = new InterfaceLifecycleModel { A = 1, V = 2 }; value.Trace.Clear();
        string xml = Write(route, value, options); var tree = XElement.Parse(xml); Assert.Equal("7", tree.Attribute("a")!.Value); Assert.Equal("9", tree.Element("V")!.Value); Assert.Equal(99, value.RawV); Assert.Same(value, value.Receiver);
        Assert.Equal(new[] { "before-write", "get-a", "get-v", "after-write" }, value.Trace, StringComparer.Ordinal);
        var copy = Read(route, "<m a='12'><V>11</V></m>", options)!; Assert.Equal(12, copy.RawA); Assert.Equal(12, copy.RawV); Assert.Same(copy, copy.Receiver);
        Assert.Equal(new[] { "ctor", "before-read", "set-a", "set-v", "after-read" }, copy.Trace, StringComparer.Ordinal);
    }

    [Theory]
    [InlineData(false, 0)] [InlineData(false, 1)] [InlineData(false, 2)] [InlineData(true, 0)] [InlineData(true, 1)] [InlineData(true, 2)]
    public void Replacement_slots_alone_are_authoritative_even_on_interface_models(bool generated, int form)
    {
        var (_, source) = Owner(generated); int custom = 0, modifiers = 0;
        XmlTypeInfo Replacement(XmlTypeInfo i) => form switch {
            0 => new XmlTypeInfo(i.Type, "m", i.CreateObject, i.Properties),
            1 => new XmlTypeInfo<InterfaceLifecycleModel>("m", () => (InterfaceLifecycleModel)i.CreateObject!(), i.Properties),
            _ => new XmlTypeInfo(i.Type, "m", i.CreateObject, i.Properties, "", o => { custom++; ((InterfaceLifecycleModel)o).V = 23; }, null, null, o => { custom++; ((InterfaceLifecycleModel)o).V = 16; }) };
        var options = new XmlSerializerOptions { TypeInfoResolver = new FixedResolver(source).WithAddedModifier(i => { modifiers++; return Replacement(i); }) }; var value = new InterfaceLifecycleModel { A = 1, V = 2 }; value.Trace.Clear();
        Assert.Equal(form == 2 ? "23" : "2", XElement.Parse(S.Serialize(value, options)).Element("V")!.Value); Assert.DoesNotContain("before-write", value.Trace, StringComparer.Ordinal); Assert.DoesNotContain("after-write", value.Trace, StringComparer.Ordinal);
        var copy = S.Deserialize<InterfaceLifecycleModel>("<m a='12'><V>11</V></m>", options)!; Assert.Equal(form == 2 ? 16 : 11, copy.RawV); Assert.Equal(12, copy.RawA); Assert.DoesNotContain("before-read", copy.Trace, StringComparer.Ordinal); Assert.DoesNotContain("after-read", copy.Trace, StringComparer.Ordinal); Assert.Equal(1, modifiers); Assert.Equal(form == 2 ? 2 : 0, custom); Assert.All(Slots(source), a => Assert.NotNull(a));
        var manual = Replacement(source); Assert.Equal(form == 2, manual.OnSerializing is not null);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Converter_first_paths_stay_opaque_and_explicit_discovered_slots_conflict_even_for_nil(bool generated)
    {
        var (_, info) = Owner(generated); var resolver = new FixedResolver(info); var converter = new Converter(); var options = new XmlSerializerOptions { TypeInfoResolver = resolver }; options.Converters.Add(converter); var value = new InterfaceLifecycleModel(); value.Trace.Clear();
        Assert.Equal("<InterfaceLifecycleModel>opaque</InterfaceLifecycleModel>", S.Serialize(value, options)); var opaque = S.Deserialize<InterfaceLifecycleModel>("<InterfaceLifecycleModel>opaque</InterfaceLifecycleModel>", options)!; Assert.Equal(new[] { "ctor" }, opaque.Trace, StringComparer.Ordinal); Assert.Null(opaque.Receiver); Assert.Equal(0, resolver.Calls); Assert.Empty(value.Trace); Assert.Equal(1, converter.Reads); Assert.Equal(1, converter.Writes);
        for (int route = 0; route < 3; route++) foreach (bool nil in new[] { false, true }) {
            Assert.Equal("Lifecycle callbacks cannot be combined with an opaque converter.", Assert.Throws<NotSupportedException>(() => Write(route, nil ? null : value, options, info)).Message);
            Assert.Throws<NotSupportedException>(() => Read(route, nil ? "<m xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>" : "<m>opaque</m>", options, info));
        }
        Assert.Equal(1, converter.Reads); Assert.Equal(1, converter.Writes); Assert.Equal(0, resolver.Calls); Assert.Empty(value.Trace);
        int factories = 0; var tracked = new XmlTypeInfo(info.Type, "m", () => { factories++; return info.CreateObject!(); }, info.Properties, "", info.OnSerializing, info.OnSerialized, info.OnDeserializing, info.OnDeserialized);
        Assert.Contains("nil=\"true\"", Write(0, null, new XmlSerializerOptions(), tracked)); Assert.Null(Read(0, "<m xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>", new XmlSerializerOptions(), tracked)); Assert.Equal(0, factories);
    }

    [Fact]
    public void Default_scalar_enumerable_and_struct_profiles_do_not_discover_callbacks()
    {
        foreach (var type in new[] { typeof(string), typeof(Uri), typeof(byte[]), typeof(GenericEnumerable), typeof(NongenericEnumerable), typeof(ListHook) }) Assert.All(Slots(ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(type)!), a => Assert.Null(a));
        Assert.Throws<NotSupportedException>(() => ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(StructHook)));
        Assert.Throws<NotSupportedException>(() => new XmlTypeInfo<StructHook>("s", null, [], "", _ => { }, null, null, null));
    }

    [Theory]
    [InlineData(false, 0)] [InlineData(false, 1)] [InlineData(false, 2)] [InlineData(false, 3)] [InlineData(true, 0)] [InlineData(true, 1)] [InlineData(true, 2)] [InlineData(true, 3)]
    public void Interface_failures_and_cancellation_are_not_wrapped_retried_or_followed_by_after_hooks(bool generated, int slot)
    {
        var (_, source) = Owner(generated); string[] names = ["before-write", "after-write", "before-read", "after-read"];
        foreach (bool cancel in new[] { false, true }) {
            Exception failure = cancel ? new OperationCanceledException(new CancellationToken(true)) : new IOException("hook"); var value = new InterfaceLifecycleModel { Fault = names[slot], Failure = failure }; value.Trace.Clear();
            var info = new XmlTypeInfo(source.Type, "m", () => value, source.Properties, "", source.OnSerializing, source.OnSerialized, source.OnDeserializing, source.OnDeserialized);
            Exception? error = slot < 2 ? Xunit.Record.Exception(() => S.Serialize((object)value, new XmlSerializerOptions(), info)) : Xunit.Record.Exception(() => S.Deserialize("<m a='12'><V>11</V></m>", new XmlSerializerOptions(), info));
            Assert.Same(failure, error); Assert.Equal(1, value.Trace.Count(s => string.Equals(s, names[slot], StringComparison.Ordinal))); if (slot == 0) Assert.DoesNotContain("after-write", value.Trace, StringComparer.Ordinal); if (slot == 2) Assert.DoesNotContain("after-read", value.Trace, StringComparer.Ordinal); Assert.Same(value, value.Receiver);
        }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Callback_initializers_do_not_satisfy_required_presence(bool generated)
    {
        var (_, source) = Owner(generated); var value = new InterfaceLifecycleModel(); value.Trace.Clear(); var info = new XmlTypeInfo(source.Type, "m", () => value, source.Properties, "", source.OnSerializing, source.OnSerialized, source.OnDeserializing, source.OnDeserialized);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize("<m a='12'/>", new XmlSerializerOptions(), info)); Assert.Equal(100, value.RawV); Assert.Contains("before-read", value.Trace, StringComparer.Ordinal); Assert.DoesNotContain("after-read", value.Trace, StringComparer.Ordinal);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Nested_direct_list_and_dictionary_objects_each_receive_their_own_hooks(bool generated)
    {
        var (options, _) = Owner(generated); var root = new InterfaceEnvelope { Direct = new(), Items = [new()], Map = new(StringComparer.Ordinal) { ["k"] = new() } }; var originals = new[] { root.Direct, root.Items[0], root.Map["k"] };
        var xml = S.Serialize(root, options); foreach (var model in originals) { Assert.Equal(99, model.RawV); Assert.Equal(1, model.Trace.Count(s => string.Equals(s, "before-write", StringComparison.Ordinal))); Assert.Equal(1, model.Trace.Count(s => string.Equals(s, "after-write", StringComparison.Ordinal))); Assert.Same(model, model.Receiver); }
        var copy = S.Deserialize<InterfaceEnvelope>(xml, options)!; foreach (var model in new[] { copy.Direct, copy.Items[0], copy.Map["k"] }) { Assert.Equal(10, model.RawV); Assert.Equal(7, model.RawA); Assert.Equal(1, model.Trace.Count(s => string.Equals(s, "ctor", StringComparison.Ordinal))); Assert.Equal(1, model.Trace.Count(s => string.Equals(s, "before-read", StringComparison.Ordinal))); Assert.Equal(1, model.Trace.Count(s => string.Equals(s, "after-read", StringComparison.Ordinal))); Assert.Same(model, model.Receiver); }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Callback_public_reentry_uses_an_independent_operation(bool generated)
    {
        var (options, _) = Owner(generated); var value = new InterfaceLifecycleModel { ReentryOptions = options }; S.Serialize(value, options); Assert.Equal("<inner>7</inner>", value.InnerWire); Assert.Equal(1, value.Trace.Count(s => string.Equals(s, "before-write", StringComparison.Ordinal))); Assert.Equal(1, value.Trace.Count(s => string.Equals(s, "after-write", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Shared_definitions_do_not_share_per_instance_execution_state(bool generated)
    {
        var (options, info) = Owner(generated); options.MakeReadOnly(); Parallel.For(0, 32, _ => { var value = new InterfaceLifecycleModel(); value.Trace.Clear(); string xml = S.Serialize(value, options); Assert.Equal(99, value.RawV); Assert.Equal(1, value.Trace.Count(s => string.Equals(s, "before-write", StringComparison.Ordinal))); Assert.Equal(1, value.Trace.Count(s => string.Equals(s, "after-write", StringComparison.Ordinal))); var copy = S.Deserialize<InterfaceLifecycleModel>(xml, options)!; Assert.Equal(10, copy.RawV); Assert.Equal(1, copy.Trace.Count(s => string.Equals(s, "before-read", StringComparison.Ordinal))); Assert.Equal(1, copy.Trace.Count(s => string.Equals(s, "after-read", StringComparison.Ordinal))); Assert.Same(copy, copy.Receiver); }); Assert.All(Slots(info), a => Assert.NotNull(a));
    }

    private static (XmlSerializerOptions Options, XmlTypeInfo Info) Owner(bool generated) { if (generated) { var c = new TestContext(); return (c.Options, c.GetTypeInfo(typeof(InterfaceLifecycleModel))!); } return (new XmlSerializerOptions(), ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(InterfaceLifecycleModel))!); }
    private static Action<object>?[] Slots(XmlTypeInfo i) => [i.OnSerializing, i.OnSerialized, i.OnDeserializing, i.OnDeserialized];
    private static string Write(int route, InterfaceLifecycleModel? value, XmlSerializerOptions options, XmlTypeInfo? info = null) {
        if (route == 0) return info is null ? S.Serialize(value!, options) : S.Serialize((object?)value, options, info);
        if (route == 1) return Encoding.UTF8.GetString(info is null ? S.SerializeToUtf8Bytes(value!, options) : S.SerializeToUtf8Bytes((object?)value, options, info));
        using var stream = new MemoryStream(); if (info is null) S.Serialize(stream, value!, options); else S.Serialize(stream, (object?)value, options, info); Assert.True(stream.CanWrite); return Encoding.UTF8.GetString(stream.ToArray());
    }
    private static InterfaceLifecycleModel? Read(int route, string xml, XmlSerializerOptions options, XmlTypeInfo? info = null) {
        if (route == 0) return info is null ? S.Deserialize<InterfaceLifecycleModel>(xml, options) : (InterfaceLifecycleModel?)S.Deserialize(xml, options, info);
        byte[] bytes = Encoding.UTF8.GetBytes(xml); if (route == 1) return info is null ? S.Deserialize<InterfaceLifecycleModel>(bytes.AsSpan(), options) : (InterfaceLifecycleModel?)S.Deserialize(bytes.AsSpan(), options, info);
        using var stream = new MemoryStream(bytes); var result = info is null ? S.Deserialize<InterfaceLifecycleModel>(stream, options) : (InterfaceLifecycleModel?)S.Deserialize(stream, options, info); Assert.True(stream.CanRead); return result;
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
    private sealed class Converter : XmlConverter<InterfaceLifecycleModel> { public int Reads, Writes; public override InterfaceLifecycleModel Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; Assert.Equal("opaque", reader.ReadElementContentAsString()); return new(); } public override void Write(global::System.Text.Xml.CoreXmlWriter writer, InterfaceLifecycleModel value, XmlSerializerOptions options) { Writes++; writer.WriteString("opaque"); } }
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
