using System.Reflection;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using System.Xml.Linq;
using Xunit;
using S = CoreXml.XmlSerializer;

namespace CoreXml.Tests;

public sealed class AutomaticConstructorTests
{
    private const string Wire = "<s:sample xmlns:s='urn:root' count='7'><v:wire-label xmlns:v='urn:values'>A&amp;B</v:wire-label></s:sample>";
    private static void Value(AutoScalarRoot? v) { Assert.NotNull(v); Assert.Equal(7, v.Count); Assert.Equal("A&B", v.Label); Assert.Equal(new[] { "ctor", "before", "after" }, v.Trace, StringComparer.Ordinal); Assert.Same(v, v.Receiver); }
    private static void Inspect(string wire)
    {
        var r = XElement.Parse(wire); Assert.Equal(XName.Get("sample", "urn:root"), r.Name); Assert.Equal("7", (string?)r.Attribute("count"));
        var value = Assert.Single(r.Elements()); Assert.Equal(XName.Get("wire-label", "urn:values"), value.Name); Assert.Equal("A&B", value.Value);
    }
    [Fact]
    public void Reflection_definition_retains_CLR_association_not_wire_names_or_output_sort_and_does_not_probe_models()
    {
        int before = AutoScalarRoot.Created; var info = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(AutoScalarRoot))!;
        Assert.Equal(before, AutoScalarRoot.Created); Assert.Null(info.CreateObject); Assert.NotNull(info.CreateObjectWithArgs);
        Assert.Equal(new[] { "wire-label", "count" }, info.ConstructorParameters.Select(p => p.Name), StringComparer.Ordinal); Assert.Equal(new object?[] { null, 0 }, info.ConstructorParameterDefaults);
        Assert.All(info.Properties, p => Assert.Null(p.Set)); Assert.Same(info.Properties[0], info.ConstructorParameters[0]);
        Value(S.Deserialize<AutoScalarRoot>(Wire)); Assert.Equal(before + 1, AutoScalarRoot.Created);
    }
    [Fact]
    public void Normal_and_explicit_typed_untyped_transports_share_the_selected_root_and_borrowed_IO()
    {
        var options = new XmlSerializerOptions(); var bytes = Encoding.UTF8.GetBytes(Wire); var info = options.GetTypeInfo(typeof(AutoScalarRoot));
        Value(S.Deserialize<AutoScalarRoot>(Wire, options)); Value(Assert.IsType<AutoScalarRoot>(S.Deserialize(Wire, typeof(AutoScalarRoot), options)));
        Value(S.Deserialize<AutoScalarRoot>(Wire.AsSpan(), options)); Value(Assert.IsType<AutoScalarRoot>(S.Deserialize(Wire.AsSpan(), typeof(AutoScalarRoot), options)));
        Value(S.Deserialize<AutoScalarRoot>(bytes.AsSpan(), options)); Value(Assert.IsType<AutoScalarRoot>(S.Deserialize(bytes.AsSpan(), typeof(AutoScalarRoot), options)));
        using var input = new MemoryStream(bytes); Value(S.Deserialize<AutoScalarRoot>(input, options)); Assert.True(input.CanRead);
        using var typedInput = new MemoryStream(bytes); Value(Assert.IsType<AutoScalarRoot>(S.Deserialize(typedInput, typeof(AutoScalarRoot), options))); Assert.True(typedInput.CanRead);
        Value(Assert.IsType<AutoScalarRoot>(S.Deserialize(Wire, options, info))); Value(Assert.IsType<AutoScalarRoot>(S.Deserialize(Wire.AsSpan(), options, info)));
        Value(Assert.IsType<AutoScalarRoot>(S.Deserialize(bytes.AsSpan(), options, info)));
        using var explicitInput = new MemoryStream(bytes); Value(Assert.IsType<AutoScalarRoot>(S.Deserialize(explicitInput, options, info))); Assert.True(explicitInput.CanRead);
        var v = S.Deserialize<AutoScalarRoot>(Wire, options)!; int count = AutoScalarRoot.Created;
        Inspect(S.Serialize(v, options)); Inspect(Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(v, options)));
        using var sink = new MemoryStream(); S.Serialize(sink, v, options); Assert.True(sink.CanWrite); Inspect(Encoding.UTF8.GetString(sink.ToArray())); Assert.Equal(count, AutoScalarRoot.Created);
    }
    [Fact]
    public void Record_init_properties_defaults_nil_empty_text_and_case_option_retain_independent_presence()
    {
        var info = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(AutoRecord))!; Assert.NotNull(info.CreateObjectWithArgs); Assert.All(info.Properties, p => Assert.Null(p.Set));
        var row = S.Deserialize<AutoRecord>("<AutoRecord n='3'><name>x</name></AutoRecord>")!; Assert.Equal(3, row.Count); Assert.Equal("x", row.Name);
        var empty = S.Deserialize<AutoDefaults>("<AutoDefaults/>")!; Assert.Equal(0, empty.N); Assert.False(empty.B); Assert.Null(empty.M); Assert.Equal(AutoState.None, empty.Mode); Assert.True(empty.Buffer.IsEmpty); Assert.True(empty.ReadOnly.IsEmpty); Assert.Null(empty.Label);
        Assert.Null(S.Deserialize<AutoRecord>("<AutoRecord xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/>"));
        Assert.Equal("", S.Deserialize<AutoText>("<AutoText/>")!.Value);
        var nil = S.Deserialize<AutoRecord>("<AutoRecord n='0'><name xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></AutoRecord>")!; Assert.Null(nil.Name);
        Value(S.Deserialize<AutoScalarRoot>(Wire.Replace("wire-label", "WIRE-LABEL", StringComparison.Ordinal), new XmlSerializerOptions { PropertyNameCaseInsensitive = true }));
    }
    [Fact]
    public void Required_duplicate_converter_malformed_security_and_tail_failure_phases_are_explicit()
    {
        int before = AutoScalarRoot.Created; var converter = new AutoTextConverter(); var options = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }; options.Converters.Add(converter);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<AutoScalarRoot>("<sample xmlns='urn:root'/>", options)); Assert.Equal(before, AutoScalarRoot.Created);
        const string duplicate = "<sample xmlns='urn:root' count='7'><wire-label xmlns='urn:values'>a</wire-label><wire-label xmlns='urn:values'>b</wire-label></sample>";
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<AutoScalarRoot>(duplicate, options)); Assert.Equal(1, converter.Reads); Assert.Equal(before, AutoScalarRoot.Created);
        var owned = new ApplicationException("owned scalar"); converter.Failure = owned; Assert.Same(owned, Assert.Throws<ApplicationException>(() => S.Deserialize<AutoScalarRoot>(Wire, options))); Assert.Equal(before, AutoScalarRoot.Created);
        foreach (string xml in new[] { "<sample xmlns='urn:root' count='7'><unknown/></sample>", "<sample xmlns='urn:root' count='7'><wire-label xmlns='urn:values'>unfinished", "<!DOCTYPE sample [<!ENTITY x 'x'>]><sample xmlns='urn:root' count='7'/>" }) Assert.Throws<XmlProcessingException>(() => S.Deserialize<AutoScalarRoot>(xml, new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<AutoScalarRoot>(Wire, new XmlSerializerOptions { MaxCharactersInDocument = 16 })); Assert.Equal(before, AutoScalarRoot.Created);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<AutoScalarRoot>("<sample xmlns='urn:root' count='7'/><!--ok--><extra/>")); Assert.Equal(before + 1, AutoScalarRoot.Created);
        using var fault = new FailedRead(); Assert.Same(fault.Failure, Assert.Throws<IOException>(() => S.Deserialize<AutoScalarRoot>(fault))); Assert.False(fault.Disposed);
    }
    [Fact]
    public void Parameterized_constructor_and_hook_faults_are_unwrapped_but_legacy_zero_arg_wrapping_is_unchanged()
    {
        Assert.Same(AutoThrowing.Failure, Assert.Throws<ApplicationException>(() => S.Deserialize<AutoThrowing>("<AutoThrowing><Value>7</Value></AutoThrowing>")));
        Assert.Same(AutoHookFault.Failure, Assert.Throws<ApplicationException>(() => S.Deserialize<AutoHookFault>("<AutoHookFault><Value>7</Value></AutoHookFault>"))); Assert.Equal(0, AutoHookFault.After);
        Assert.Same(AutoZeroFault.Failure, Assert.Throws<TargetInvocationException>(() => S.Deserialize<AutoZeroFault>("<AutoZeroFault/>" )).InnerException);
    }
    [Fact]
    public void Public_zero_argument_precedence_and_unadmitted_get_only_write_capability_remain()
    {
        var info = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(AutoPreferZero))!; Assert.NotNull(info.CreateObject); Assert.Null(info.CreateObjectWithArgs);
        Assert.True(S.Deserialize<AutoPreferZero>("<AutoPreferZero><Value>7</Value></AutoPreferZero>")!.UsedZero);
        var unbound = new AutoMismatch(12); InspectUnbound(S.Serialize(unbound));
        static void InspectUnbound(string xml) { var r = XElement.Parse(xml); Assert.Equal("12", r.Element("Value")!.Value); }
    }
    [Fact]
    public void Unsupported_automatic_shapes_do_not_probe_or_choose_a_different_constructor()
    {
        foreach (var type in new[] { typeof(AutoOptionalMissing), typeof(AutoMismatch), typeof(AutoMany), typeof(AutoComputed), typeof(AutoCaseCollision), typeof(AutoWireAlias) })
        {
            var info = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(type)!; Assert.Null(info.CreateObjectWithArgs); Assert.Null(info.CreateObject);
            Assert.Throws<NotSupportedException>(() => S.Deserialize("<" + type.Name + "/>", type));
        }
        Assert.Equal(5, S.Deserialize<InheritedGenericRejected>("<InheritedGenericRejected><Value>5</Value></InheritedGenericRejected>")!.Value);
        Assert.Equal(0, AutoOptional.Created); Assert.Equal(0, AutoMany.Created);
        Assert.Equal(8, S.Deserialize<AutoOptional>("<AutoOptional/>")!.Value); Assert.Equal(1, AutoOptional.Created);
        Assert.Equal(42, S.Deserialize<AutoRef>("<AutoRef><Value>42</Value></AutoRef>")!.Value); Assert.Equal(1, AutoRef.Created);
    }
    [Fact]
    public void Nested_parameterized_plans_construct_children_under_both_reflection_and_manual_parents()
    {
        int before = AutoScalarRoot.Created; AutoParent.Created = 0;
        const string xml = "<AutoParent><Child count='7'><wire-label xmlns='urn:values'>A&amp;B</wire-label></Child></AutoParent>";
        var parent = S.Deserialize<AutoParent>(xml)!; Assert.Equal(1, AutoParent.Created); Assert.Equal(before + 1, AutoScalarRoot.Created); Value(parent.Child);
        var p = new XmlPropertyInfo("Child", typeof(AutoScalarRoot), o => ((AutoParent)o).Child, (o, v) => ((AutoParent)o).Child = (AutoScalarRoot?)v); int creates = 0;
        var manual = new XmlTypeInfo<AutoParent>("parent", () => { creates++; return new AutoParent(); }, [p]);
        var manualParent = S.Deserialize<AutoParent>(xml.Replace("AutoParent", "parent", StringComparison.Ordinal), new(), manual)!;
        Assert.Equal(1, creates); Assert.Equal(before + 2, AutoScalarRoot.Created); Value(manualParent.Child);
    }
    [Fact]
    public void Explicit_replacement_stays_authoritative_and_opaque_converters_do_not_discover_unselected_constructors()
    {
        var source = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(AutoRecord))!;
        var replacement = new XmlTypeInfo<AutoRecord>("replacement", null, source.Properties, "", null, null, null, null, null,
            _ => new AutoRecord(99, "factory"), source.ConstructorParameters, source.ConstructorParameterDefaults);
        var options = new XmlSerializerOptions { TypeInfoResolver = new PoisonResolver() };
        var value = S.Deserialize<AutoRecord>("<replacement/>", options, replacement)!; Assert.Equal(99, value.Count); Assert.Equal("factory", value.Name);
        var opaque = new XmlSerializerOptions { TypeInfoResolver = new PoisonResolver() }; opaque.Converters.Add(new Opaque());
        Assert.Equal(9, S.Deserialize<AutoMismatch>("<AutoMismatch/>", opaque)!.Value);
    }
    [Fact]
    public void Cached_definitions_allow_concurrent_operations_without_sharing_model_state()
    {
        var options = new XmlSerializerOptions(); options.MakeReadOnly(); var info = options.GetTypeInfo(typeof(AutoScalarRoot));
        Parallel.For(0, 16, _ => { Value(S.Deserialize<AutoScalarRoot>(Wire, options)); Assert.Same(info, options.GetTypeInfo(typeof(AutoScalarRoot))); });
    }
    private sealed class PoisonResolver : IXmlTypeInfoResolver { public XmlTypeInfo? GetTypeInfo(Type type) => throw new Exception("unselected resolver"); }
    private sealed class Opaque : XmlConverter<AutoMismatch> { public override AutoMismatch Read(global::CoreXml.CoreXmlReader r, XmlSerializerOptions o) { r.ReadElementContentAsString(); return new(9); } public override void Write(global::CoreXml.CoreXmlWriter w, AutoMismatch v, XmlSerializerOptions o) => w.WriteString("opaque"); }
    private sealed class AutoTextConverter : XmlConverter<string> { public int Reads; public Exception? Failure; public override string Read(global::CoreXml.CoreXmlReader r, XmlSerializerOptions o) { Reads++; if (Failure is not null) throw Failure; return r.ReadElementContentAsString(); } public override void Write(global::CoreXml.CoreXmlWriter w, string v, XmlSerializerOptions o) => w.WriteString(v); }
    private sealed class FailedRead : Stream
    {
        public readonly IOException Failure = new("owned source"); public bool Disposed; public override bool CanRead => !Disposed; public override bool CanSeek => false; public override bool CanWrite => false;
        public override int Read(byte[] b, int o, int c) => throw Failure; public override int Read(Span<byte> b) => throw Failure;
        public override long Length => throw new NotSupportedException(); public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException(); public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException(); public override void SetLength(long v) => throw new NotSupportedException(); public override void Write(byte[] b, int o, int c) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { Disposed = true; base.Dispose(disposing); }
    }
}

[XmlRoot("sample", Namespace = "urn:root")]
public sealed class AutoScalarRoot : IXmlOnDeserializing, IXmlOnDeserialized
{
    public static int Created; private int count;
    public AutoScalarRoot(string? label, int count) { Label = label; this.count = count; Interlocked.Increment(ref Created); Trace.Add("ctor"); }
    [XmlElement("wire-label", Namespace = "urn:values"), XmlPropertyOrder(-5)] public string? Label { get; }
    [XmlAttribute("count"), XmlRequired, XmlPropertyOrder(7)] public int Count { get => count; set => throw new Exception("bound setter"); }
    [XmlIgnore] public List<string> Trace { get; } = [];
    [XmlIgnore] public object? Receiver { get; private set; }
    public void OnDeserializing() { Receiver = this; Trace.Add("before"); }
    public void OnDeserialized() { Receiver = this; Trace.Add("after"); }
}
public sealed record AutoRecord([property: XmlAttribute("n")] int Count, [property: XmlElement("name")] string? Name);
public enum AutoState { None, Ready }
public sealed record AutoDefaults(int N, bool B, int? M, AutoState Mode, Memory<byte> Buffer, ReadOnlyMemory<byte> ReadOnly, string? Label);
public sealed record AutoText([property: XmlText] string Value);
public sealed class AutoThrowing { public static readonly ApplicationException Failure = new("owned ctor"); public AutoThrowing(int value) => throw Failure; public int Value { get; } }
public sealed class AutoHookFault(int value) : IXmlOnDeserializing, IXmlOnDeserialized { public static readonly ApplicationException Failure = new("owned hook"); public static int After; public int Value { get; } = value; public void OnDeserializing() => throw Failure; public void OnDeserialized() => After++; }
public sealed class AutoZeroFault { public static readonly ApplicationException Failure = new("old zero ctor"); public AutoZeroFault() => throw Failure; }
public sealed class AutoPreferZero { public AutoPreferZero() => UsedZero = true; public AutoPreferZero(int value) => throw new Exception("must not choose parameterized alternative"); public int Value { get; set; } [XmlIgnore] public bool UsedZero { get; } }
public sealed class AutoOptional(int value = 7) { public static int Created; public int Value { get; } = value + Interlocked.Increment(ref Created); }
public sealed class AutoMismatch(int unused) { public int Value { get; } = unused; }
public sealed class AutoMany { public static int Created; public AutoMany(int value) { Value = value; Created++; } public AutoMany(string value) { Value = value.Length; Created++; } public int Value { get; } }
public sealed class AutoComputed(int value) { public int Value { get; } = value; public int Extra => Value + 1; }
public class AutoBase { }
public sealed class AutoDerived(int value) : AutoBase { public int Value { get; } = value; }
public sealed class AutoRef { public static int Created; public AutoRef(ref int value) { Value = value; Created++; } public int Value { get; } }
public sealed class AutoCaseCollision(int VALUE, int value) { public int Value { get; } = VALUE; public int value { get; } = value; }
public sealed class AutoWireAlias(string alias) { [XmlElement("alias")] public string Value { get; } = alias; }
public sealed class AutoParent { public static int Created; public AutoParent() => Created++; public AutoScalarRoot? Child { get; set; } }
