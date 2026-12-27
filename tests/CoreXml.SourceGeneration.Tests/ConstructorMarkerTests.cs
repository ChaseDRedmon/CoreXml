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

// Mutates and asserts static constructor-invocation counters (MarkedRoot.Created, MarkedPrivate.Zero, MarkedParent.Created, etc.).
[NonParallelizable]
public sealed class ConstructorMarkerTests
{
    private const string Wire = "<m:marked xmlns:m='urn:marked' n='3'><v:label xmlns:v='urn:values'>A&amp;B</v:label></m:marked>";
    private static void Value(MarkedRoot? value) { value.ShouldNotBeNull(); value.Value.ShouldBe(3); value.Label.ShouldBe("A&B"); }
    [Test]
    public void Marker_API_is_sealed_stateless_constructor_only_with_one_public_empty_constructor()
    {
        var type = typeof(XmlConstructorAttribute); type.IsPublic.ShouldBeTrue(); type.IsSealed.ShouldBeTrue(); type.BaseType.ShouldBe(typeof(Attribute));
        type.GetConstructors().ShouldHaveSingleItem().GetParameters().ShouldBeEmpty(); type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).ShouldBeEmpty();
        var usage = type.GetCustomAttribute<AttributeUsageAttribute>()!; usage.ValidOn.ShouldBe(AttributeTargets.Constructor); usage.AllowMultiple.ShouldBeFalse(); usage.Inherited.ShouldBeTrue();
    }
    [Test]
    public void Marked_public_constructor_beats_zero_and_other_public_overloads_without_probing_or_replaying_setters()
    {
        int before = MarkedRoot.Created; var options = new XmlSerializerOptions(); var info = options.GetTypeInfo(typeof(MarkedRoot));
        MarkedRoot.Created.ShouldBe(before); info.CreateObject.ShouldBeNull(); info.CreateObjectWithArgs.ShouldNotBeNull(); info.Properties.ShouldAllMatch(p => p.Set.ShouldBeNull());
        Value(S.Deserialize<MarkedRoot>(Wire, options)); Value(S.Deserialize(Wire, typeof(MarkedRoot), options).ShouldBeOfType<MarkedRoot>()); Value(S.Deserialize<MarkedRoot>(Wire.AsSpan(), options));
        var bytes = Encoding.UTF8.GetBytes(Wire); Value(S.Deserialize<MarkedRoot>(bytes.AsSpan(), options)); using var input = new MemoryStream(bytes); Value(S.Deserialize<MarkedRoot>(input, options)); input.CanRead.ShouldBeTrue();
        Value(S.Deserialize(Wire, options, info).ShouldBeOfType<MarkedRoot>()); MarkedRoot.Created.ShouldBe(before + 6);
        var root = XElement.Parse(S.Serialize(S.Deserialize<MarkedRoot>(Wire), options)); root.Name.ShouldBe(XName.Get("marked", "urn:marked")); ((string?)root.Attribute("n")).ShouldBe("3"); root.Element(XName.Get("label", "urn:values"))!.Value.ShouldBe("A&B");
        var defaults = S.Deserialize<MarkedRoot>("<marked xmlns='urn:marked'/>")!; defaults.Value.ShouldBe(7); defaults.Label.ShouldBe("fallback");
    }
    [Test]
    public void Public_zero_marker_keeps_legacy_assignment_and_lifecycle_timing()
    {
        var info = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(MarkedZero))!; info.CreateObject.ShouldNotBeNull(); info.CreateObjectWithArgs.ShouldBeNull();
        var value = S.Deserialize<MarkedZero>("<MarkedZero><Value>9</Value></MarkedZero>")!; value.Value.ShouldBe(9); NUnit.Framework.Assert.That(value.Trace, Is.EqualTo(new[] { "ctor", "before", "set", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        S.Deserialize<MarkedRecord>("<MarkedRecord/>")!.Value.ShouldBe(7); S.Deserialize<MarkedRecord>("<MarkedRecord/>")!.Label.ShouldBe("fallback");
    }
    [Test]
    public void Invalid_instance_marker_selection_is_terminal_before_any_fallback_or_model_effect()
    {
        int beforePrivate = MarkedPrivate.Zero, beforeMismatch = MarkedMismatch.Zero, beforeCollection = MarkedCollection.Zero;
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(MarkedDuplicate)));
        // P7E (#135): attributed inaccessible [XmlConstructor] is selected and invoked rather than falling back to the public zero-arg constructor.
        ShouldlyTestExtensions.ShouldThrowExact<Exception>(() => S.Deserialize<MarkedPrivate>("<MarkedPrivate><Value>1</Value></MarkedPrivate>")).Message.ShouldBe("private");
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(MarkedMismatch)));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize("<MarkedMismatch/>", typeof(MarkedMismatch)));
        // #1355: collection constructor parameter is admitted and selects [XmlConstructor] without falling back to the zero-arg constructor.
        ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(MarkedCollection))!.CreateObjectWithArgs.ShouldNotBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<Exception>(() => S.Deserialize<MarkedCollection>("<MarkedCollection/>")).Message.ShouldBe("not scalar");
        MarkedPrivate.Zero.ShouldBe(beforePrivate); MarkedMismatch.Zero.ShouldBe(beforeMismatch); MarkedCollection.Zero.ShouldBe(beforeCollection);
        ShouldlyTestExtensions.ShouldThrowExact<ApplicationException>(() => S.Deserialize<MarkedFault>("<MarkedFault/>")).ShouldBeSameAs(MarkedFault.Failure);
    }
    [Test]
    public void Foreign_and_static_markers_do_not_replace_existing_instance_precedence()
    {
        var foreign = S.Deserialize<ForeignMarked>("<ForeignMarked><Value>9</Value></ForeignMarked>")!; foreign.UsedZero.ShouldBeTrue(); foreign.Value.ShouldBe(9);
        var plain = S.Deserialize<AutoPreferZero>("<AutoPreferZero><Value>3</Value></AutoPreferZero>")!; plain.UsedZero.ShouldBeTrue();
        var info = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(StaticMarked))!; info.CreateObject.ShouldNotBeNull(); info.CreateObjectWithArgs.ShouldBeNull(); S.Deserialize<StaticMarked>("<StaticMarked/>")!.Value.ShouldBe(23);
    }
    [Test]
    public void Explicit_metadata_and_opaque_converters_keep_authority_over_unselected_bad_marker_contracts()
    {
        var p = new XmlPropertyInfo("Value", typeof(int), o => ((MarkedPrivate)o).Value, (o, v) => ((MarkedPrivate)o).Value = (int)v!);
        var info = new XmlTypeInfo<MarkedPrivate>("manual", () => new MarkedPrivate(), [p]); int before = MarkedPrivate.Zero;
        S.Deserialize<MarkedPrivate>("<manual><Value>9</Value></manual>", new(), info)!.Value.ShouldBe(9); MarkedPrivate.Zero.ShouldBe(before + 1);
        var options = new XmlSerializerOptions(); options.Converters.Add(new Opaque()); S.Deserialize<MarkedMismatch>("<MarkedMismatch/>", options)!.Value.ShouldBe(8);
    }
    [Test]
    public void Marked_argument_children_are_constructed_as_nested_plans()
    {
        int before = MarkedRoot.Created; MarkedParent.Created = 0;
        var parent = S.Deserialize<MarkedParent>("<MarkedParent><Child n='3'><label xmlns='urn:values'>A</label></Child></MarkedParent>")!;
        MarkedParent.Created.ShouldBe(1); MarkedRoot.Created.ShouldBe(before + 1);
        parent.Child.ShouldNotBeNull(); parent.Child.Value.ShouldBe(3); parent.Child.Label.ShouldBe("A");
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
