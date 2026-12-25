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

public sealed class ConstructorMarkerTests
{
    private const string Wire = "<m:marked xmlns:m='urn:marked' n='3'><v:label xmlns:v='urn:values'>A&amp;B</v:label></m:marked>";
    private static void Value(MarkedRoot? value) { Assert.NotNull(value); Assert.Equal(3, value.Value); Assert.Equal("A&B", value.Label); }
    [Fact]
    public void Marker_API_is_sealed_stateless_constructor_only_with_one_public_empty_constructor()
    {
        var type = typeof(XmlConstructorAttribute); Assert.True(type.IsPublic); Assert.True(type.IsSealed); Assert.Equal(typeof(Attribute), type.BaseType);
        Assert.Empty(Assert.Single(type.GetConstructors()).GetParameters()); Assert.Empty(type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly));
        var usage = type.GetCustomAttribute<AttributeUsageAttribute>()!; Assert.Equal(AttributeTargets.Constructor, usage.ValidOn); Assert.False(usage.AllowMultiple); Assert.True(usage.Inherited);
    }
    [Fact]
    public void Marked_public_constructor_beats_zero_and_other_public_overloads_without_probing_or_replaying_setters()
    {
        int before = MarkedRoot.Created; var options = new XmlSerializerOptions(); var info = options.GetTypeInfo(typeof(MarkedRoot));
        Assert.Equal(before, MarkedRoot.Created); Assert.Null(info.CreateObject); Assert.NotNull(info.CreateObjectWithArgs); Assert.All(info.Properties, p => Assert.Null(p.Set));
        Value(S.Deserialize<MarkedRoot>(Wire, options)); Value(Assert.IsType<MarkedRoot>(S.Deserialize(Wire, typeof(MarkedRoot), options))); Value(S.Deserialize<MarkedRoot>(Wire.AsSpan(), options));
        var bytes = Encoding.UTF8.GetBytes(Wire); Value(S.Deserialize<MarkedRoot>(bytes.AsSpan(), options)); using var input = new MemoryStream(bytes); Value(S.Deserialize<MarkedRoot>(input, options)); Assert.True(input.CanRead);
        Value(Assert.IsType<MarkedRoot>(S.Deserialize(Wire, options, info))); Assert.Equal(before + 6, MarkedRoot.Created);
        var root = XElement.Parse(S.Serialize(S.Deserialize<MarkedRoot>(Wire), options)); Assert.Equal(XName.Get("marked", "urn:marked"), root.Name); Assert.Equal("3", (string?)root.Attribute("n")); Assert.Equal("A&B", root.Element(XName.Get("label", "urn:values"))!.Value);
        var defaults = S.Deserialize<MarkedRoot>("<marked xmlns='urn:marked'/>")!; Assert.Equal(7, defaults.Value); Assert.Equal("fallback", defaults.Label);
    }
    [Fact]
    public void Public_zero_marker_keeps_legacy_assignment_and_lifecycle_timing()
    {
        var info = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(MarkedZero))!; Assert.NotNull(info.CreateObject); Assert.Null(info.CreateObjectWithArgs);
        var value = S.Deserialize<MarkedZero>("<MarkedZero><Value>9</Value></MarkedZero>")!; Assert.Equal(9, value.Value); Assert.Equal(new[] { "ctor", "before", "set", "after" }, value.Trace, StringComparer.Ordinal);
        Assert.Equal(7, S.Deserialize<MarkedRecord>("<MarkedRecord/>")!.Value); Assert.Equal("fallback", S.Deserialize<MarkedRecord>("<MarkedRecord/>")!.Label);
    }
    [Fact]
    public void Invalid_instance_marker_selection_is_terminal_before_any_fallback_or_model_effect()
    {
        int beforePrivate = MarkedPrivate.Zero, beforeMismatch = MarkedMismatch.Zero, beforeCollection = MarkedCollection.Zero;
        Assert.Throws<InvalidOperationException>(() => ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(MarkedDuplicate)));
        // P7E (#135): attributed inaccessible [XmlConstructor] is selected and invoked rather than falling back to the public zero-arg constructor.
        Assert.Equal("private", Assert.Throws<Exception>(() => S.Deserialize<MarkedPrivate>("<MarkedPrivate><Value>1</Value></MarkedPrivate>")).Message);
        Assert.Throws<NotSupportedException>(() => ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(MarkedMismatch)));
        Assert.Throws<NotSupportedException>(() => S.Deserialize("<MarkedMismatch/>", typeof(MarkedMismatch)));
        // #1355: collection constructor parameter is admitted and selects [XmlConstructor] without falling back to the zero-arg constructor.
        Assert.NotNull(ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(MarkedCollection))!.CreateObjectWithArgs);
        Assert.Equal("not scalar", Assert.Throws<Exception>(() => S.Deserialize<MarkedCollection>("<MarkedCollection/>")).Message);
        Assert.Equal(beforePrivate, MarkedPrivate.Zero); Assert.Equal(beforeMismatch, MarkedMismatch.Zero); Assert.Equal(beforeCollection, MarkedCollection.Zero);
        Assert.Same(MarkedFault.Failure, Assert.Throws<ApplicationException>(() => S.Deserialize<MarkedFault>("<MarkedFault/>")));
    }
    [Fact]
    public void Foreign_and_static_markers_do_not_replace_existing_instance_precedence()
    {
        var foreign = S.Deserialize<ForeignMarked>("<ForeignMarked><Value>9</Value></ForeignMarked>")!; Assert.True(foreign.UsedZero); Assert.Equal(9, foreign.Value);
        var plain = S.Deserialize<AutoPreferZero>("<AutoPreferZero><Value>3</Value></AutoPreferZero>")!; Assert.True(plain.UsedZero);
        var info = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(StaticMarked))!; Assert.NotNull(info.CreateObject); Assert.Null(info.CreateObjectWithArgs); Assert.Equal(23, S.Deserialize<StaticMarked>("<StaticMarked/>")!.Value);
    }
    [Fact]
    public void Explicit_metadata_and_opaque_converters_keep_authority_over_unselected_bad_marker_contracts()
    {
        var p = new XmlPropertyInfo("Value", typeof(int), o => ((MarkedPrivate)o).Value, (o, v) => ((MarkedPrivate)o).Value = (int)v!);
        var info = new XmlTypeInfo<MarkedPrivate>("manual", () => new MarkedPrivate(), [p]); int before = MarkedPrivate.Zero;
        Assert.Equal(9, S.Deserialize<MarkedPrivate>("<manual><Value>9</Value></manual>", new(), info)!.Value); Assert.Equal(before + 1, MarkedPrivate.Zero);
        var options = new XmlSerializerOptions(); options.Converters.Add(new Opaque()); Assert.Equal(8, S.Deserialize<MarkedMismatch>("<MarkedMismatch/>", options)!.Value);
    }
    [Fact]
    public void Marked_argument_children_are_constructed_as_nested_plans()
    {
        int before = MarkedRoot.Created; MarkedParent.Created = 0;
        var parent = S.Deserialize<MarkedParent>("<MarkedParent><Child n='3'><label xmlns='urn:values'>A</label></Child></MarkedParent>")!;
        Assert.Equal(1, MarkedParent.Created); Assert.Equal(before + 1, MarkedRoot.Created);
        Assert.NotNull(parent.Child); Assert.Equal(3, parent.Child.Value); Assert.Equal("A", parent.Child.Label);
    }
    private sealed class Opaque : XmlConverter<MarkedMismatch>
    {
        public override MarkedMismatch Read(global::CoreXml.CoreXmlReader r, XmlSerializerOptions o) { r.ReadElementContentAsString(); return new MarkedMismatch { Value = 8 }; }
        public override void Write(global::CoreXml.CoreXmlWriter w, MarkedMismatch v, XmlSerializerOptions o) => w.WriteString("opaque");
    }
}

[XmlRoot("marked", Namespace = "urn:marked")]
public sealed class MarkedRoot
{
    public static int Created; private readonly int value;
    public MarkedRoot() => throw new Exception("unselected zero"); public MarkedRoot(Guid unused) => throw new Exception("unselected overload");
    [global::CoreXml.Serialization.XmlConstructor] public MarkedRoot(int value = 7, string? label = "fallback") { this.value = value; Label = label; Interlocked.Increment(ref Created); }
    [XmlAttribute("n")] public int Value { get => value; set => throw new Exception("bound setter"); }
    [XmlElement("label", Namespace = "urn:values")] public string? Label { get; }
}
public sealed class MarkedZero : IXmlOnDeserializing, IXmlOnDeserialized
{
    private int value; [XmlIgnore] public List<string> Trace { get; } = [];
    [XmlConstructor] public MarkedZero() => Trace.Add("ctor"); public MarkedZero(int value) => throw new Exception("unselected overload");
    public int Value { get => value; set { this.value = value; Trace.Add("set"); } }
    public void OnDeserializing() => Trace.Add("before"); public void OnDeserialized() => Trace.Add("after");
}
[method: XmlConstructor] public sealed record MarkedRecord(int Value = 7, string? Label = "fallback") { public MarkedRecord() : this(-1, "zero") { } }
public sealed class MarkedDuplicate { [XmlConstructor] public MarkedDuplicate() { } [XmlConstructor] public MarkedDuplicate(int value) { } public int Value { get; } }
public sealed class MarkedPrivate { public static int Zero; public MarkedPrivate() => Zero++; [XmlConstructor] private MarkedPrivate(int value) => throw new Exception("private"); public int Value { get; set; } }
public sealed class MarkedMismatch { public static int Zero; public MarkedMismatch() => Zero++; [XmlConstructor] public MarkedMismatch(string unused) => throw new Exception("mismatch"); public int Value { get; set; } }
public sealed class MarkedCollection { public static int Zero; public MarkedCollection() => Zero++; [XmlConstructor] public MarkedCollection(List<int> values) => throw new Exception("not scalar"); public List<int> Values { get; } = []; }
public sealed class MarkedFault { public static readonly ApplicationException Failure = new("owned marked"); public MarkedFault() => throw new Exception("wrong zero"); [XmlConstructor] public MarkedFault(int value = 7) => throw Failure; public int Value { get; } }
public sealed class ForeignMarked { public ForeignMarked() => UsedZero = true; [System.Text.Json.Serialization.JsonConstructor] public ForeignMarked(int value) => throw new Exception("foreign marker"); public int Value { get; set; } [XmlIgnore] public bool UsedZero { get; } }
public sealed class StaticMarked { [XmlConstructor] static StaticMarked() { } public StaticMarked() => Value = 23; public int Value { get; set; } }
public sealed class MarkedParent { public static int Created; public MarkedParent() => Created++; public MarkedRoot? Child { get; set; } }
