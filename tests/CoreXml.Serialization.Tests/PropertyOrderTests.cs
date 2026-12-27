using System.Reflection;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml.Linq;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

[NonParallelizable]
public sealed class PropertyOrderTests
{
    [TestCase(int.MinValue)] [TestCase(-1)] [TestCase(0)] [TestCase(1)] [TestCase(int.MaxValue)]
    public void Attribute_is_property_only_inherited_single_and_preserves_every_signed_value(int value)
    {
        var type = typeof(XmlPropertyOrderAttribute); new XmlPropertyOrderAttribute(value).Order.ShouldBe(value);
        type.IsSealed.ShouldBeTrue(); type.BaseType.ShouldBe(typeof(Attribute));
        var usage = type.GetCustomAttribute<AttributeUsageAttribute>()!;
        usage.ValidOn.ShouldBe(AttributeTargets.Property); usage.Inherited.ShouldBeTrue(); usage.AllowMultiple.ShouldBeFalse();
        type.GetConstructors().ShouldHaveSingleItem(); type.GetConstructors()[0].GetParameters().ShouldHaveSingleItem().ParameterType.ShouldBe(typeof(int));
        type.GetProperty(nameof(XmlPropertyOrderAttribute.Order))!.CanWrite.ShouldBeFalse();
    }
    [TestCase(false)] [TestCase(true)]
    public void Ordered_metadata_controls_phase_local_wire_and_single_getter_order_but_not_read_sequence(bool explicitInfo)
    {
        var info = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(OrderedModel))!;
        NUnit.Framework.Assert.That(info.Properties.Select(p => p.Name), Is.EqualTo(new[] { "first", "a-first", "n1", "n1", "zero", "explicit-zero", "zero-last", "tail", "a-last" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        var value = new OrderedModel(); var options = new XmlSerializerOptions();
        string xml = explicitInfo ? S.Serialize((object)value, options, info) : S.Serialize(value, options);
        NUnit.Framework.Assert.That(value.Trace, Is.EqualTo(new[] { "a-first", "a-ns", "a-last", "first", "e-ns", "zero", "explicit-zero", "zero-last", "tail" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        var tree = XElement.Parse(xml);
        NUnit.Framework.Assert.That(tree.Attributes().Where(a => !a.IsNamespaceDeclaration).Select(a => a.Name.ToString()), Is.EqualTo(new[] { "a-first", "{urn:b}n1", "a-last" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        NUnit.Framework.Assert.That(tree.Elements().Select(e => e.Name.ToString()), Is.EqualTo(new[] { "first", "{urn:a}n1", "zero", "explicit-zero", "zero-last", "tail" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        var reversed = new XElement(tree.Name, tree.Attributes().Reverse(), tree.Elements().Reverse()).ToString(SaveOptions.DisableFormatting);
        var copy = explicitInfo ? (OrderedModel)S.Deserialize(reversed, options, info)! : S.Deserialize<OrderedModel>(reversed, options)!;
        copy.Seen.Count.ShouldBe(9); copy.Seen["tail"].ShouldBe(1); copy.Seen["first"].ShouldBe(3); copy.Seen["e-ns"].ShouldBe(7);
        copy.Trace.ShouldBeEmpty(); // binding uses setters, not serialization getters
    }

    [Test]
    public void All_zero_orders_retain_definition_ties_and_contract_creation_runs_no_model_code()
    {
        var expected = typeof(ZeroModel).GetProperties().Select(p => p.Name);
        NUnit.Framework.Assert.That(ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(ZeroModel))!.Properties.Select(p => p.Name), Is.EqualTo(expected).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        AdmissionModel.Constructors.ShouldBe(0); AdmissionModel.Getters.ShouldBe(0);
        var info = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(AdmissionModel))!;
        AdmissionModel.Constructors.ShouldBe(0); AdmissionModel.Getters.ShouldBe(0);
        var value = info.CreateObject!().ShouldBeOfType<AdmissionModel>(); AdmissionModel.Constructors.ShouldBe(1);
        S.Serialize((object)value, new XmlSerializerOptions(), info).ShouldContain("<Value>1</Value>",Shouldly.Case.Sensitive); AdmissionModel.Getters.ShouldBe(1);
    }

    [Test]
    public void Attribute_phase_and_required_null_failure_precede_even_minimum_content_order()
    {
        var value = new RequiredFailure(); var options = new XmlSerializerOptions(); using var output = new MemoryStream();
        var error = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(output, value, options));
        error.Message.ShouldContain("Required attribute 'required' is null",Shouldly.Case.Sensitive); NUnit.Framework.Assert.That(value.Trace, Is.EqualTo(new[] { "early", "required" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        options.IsReadOnly.ShouldBeTrue(); output.CanWrite.ShouldBeTrue(); // partial output/effects are not rolled back
    }
    [TestCase(false)] [TestCase(true)]
    public void Order_does_not_turn_required_nil_into_omission(bool ignoreNulls)
    {
        var options = new XmlSerializerOptions { IgnoreNullValues = ignoreNulls }; var value = new NilModel();
        var tree = XElement.Parse(S.Serialize(value, options));
        NUnit.Framework.Assert.That(tree.Elements().Select(e => e.Name.LocalName), Is.EqualTo(ignoreNulls ? new[] { "Required", "Tail" } : new[] { "Required", "Optional", "Tail" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        tree.Element("Required")!.Attribute(XName.Get("nil", "http://www.w3.org/2001/XMLSchema-instance"))!.Value.ShouldBe("true");
        S.Deserialize<NilModel>(tree.ToString(SaveOptions.DisableFormatting), options)!.Required.ShouldBeNull();
    }
    [TestCase("duplicate")] [TestCase("unknown")] [TestCase("required")] [TestCase("dtd")]
    public void Ordering_preserves_duplicate_unknown_required_and_native_DTD_checks(string kind)
    {
        string xml = kind switch {
            "duplicate" => "<ordered><first>2</first><first>3</first></ordered>",
            "unknown" => "<ordered><first>2</first><foreign/></ordered>",
            "required" => "<ordered/>",
            _ => "<!DOCTYPE ordered [<!ENTITY n '2'>]><ordered><first>&n;</first></ordered>"
        };
        var error = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<OrderedModel>(xml, new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }));
        if (string.Equals(kind, "duplicate", StringComparison.Ordinal)) error.Message.ShouldContain("Duplicate member",Shouldly.Case.Sensitive);
        else if (string.Equals(kind, "unknown", StringComparison.Ordinal)) error.Message.ShouldContain("Unmapped XML member",Shouldly.Case.Sensitive);
        else if (string.Equals(kind, "required", StringComparison.Ordinal)) error.Message.ShouldContain("Required member",Shouldly.Case.Sensitive);
        if (kind is "unknown" or "dtd") {
            var allowed = S.Deserialize<OrderedModel>(xml, new XmlSerializerOptions { AllowDtd = string.Equals(kind, "dtd", StringComparison.Ordinal) })!;
            allowed.Seen["first"].ShouldBe(2);
        }
    }
    [TestCase("inherited")] [TestCase("zero")] [TestCase("hidden")] [TestCase("interface")]
    public void Existing_property_lookup_inherits_override_order_but_not_hidden_or_interface_markers(string kind)
    {
        Type type = kind switch { "inherited" => typeof(Inherited), "zero" => typeof(OverrideZero), "hidden" => typeof(Hidden), _ => typeof(InterfaceModel) };
        var info = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(type)!;
        NUnit.Framework.Assert.That(info.Properties.Select(p => p.Name), Is.EqualTo(string.Equals(kind, "interface", StringComparison.Ordinal) ? new[] { "Middle", "Late" } : new[] { "Extra", "Late", "Middle" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        if (kind is "zero" or "hidden") (type.GetProperty("Late")!.GetCustomAttribute<XmlPropertyOrderAttribute>()?.Order ?? 0).ShouldBe(0);
    }
    [TestCase("explicit")] [TestCase("replacement")] [TestCase("converter")]
    public void Manual_replacement_and_converter_paths_are_not_reinterpreted_from_CLR_order_markers(string kind)
    {
        var value = new OrderedModel(); var manual = new XmlTypeInfo<OrderedModel>("manual", () => new OrderedModel(), [
            new XmlPropertyInfo("manual-tail", typeof(int), o => ((OrderedModel)o).Tail, null),
            new XmlPropertyInfo("manual-first", typeof(int), o => ((OrderedModel)o).First, null)]);
        int calls = 0; var options = new XmlSerializerOptions(); string xml;
        if (string.Equals(kind, "explicit", StringComparison.Ordinal)) xml = S.Serialize(value, options, manual);
        else if (string.Equals(kind, "replacement", StringComparison.Ordinal)) {
            options.TypeInfoResolver = ReflectionXmlTypeInfoResolver.Instance.WithAddedModifier(_ => { calls++; return manual; });
            xml = S.Serialize(value, options); calls.ShouldBe(1);
        }
        else {
            options.TypeInfoResolver = XmlTypeInfoResolver.Combine(); options.Converters.Add(new OpaqueConverter());
            xml = S.Serialize(value, options); value.Trace.ShouldBeEmpty(); XElement.Parse(xml).Value.ShouldBe("opaque");
            S.Deserialize<OrderedModel>(xml, options).ShouldNotBeNull(); return;
        }
        NUnit.Framework.Assert.That(XElement.Parse(xml).Elements().Select(e => e.Name.LocalName), Is.EqualTo(new[] { "manual-tail", "manual-first" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal)); NUnit.Framework.Assert.That(value.Trace, Is.EqualTo(new[] { "tail", "first" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
    }

    [Test]
    public void Shared_frozen_options_publish_ordered_definitions_without_sharing_model_trace_state()
    {
        var resolver = new CountingResolver(); var options = new XmlSerializerOptions { TypeInfoResolver = resolver }; options.MakeReadOnly();
        Parallel.For(0, 32, _ => {
            var value = new OrderedModel(); var tree = XElement.Parse(S.Serialize(value, options));
            tree.Elements().First().Name.LocalName.ShouldBe("first"); tree.Elements().Last().Name.LocalName.ShouldBe("tail"); value.Trace.Count.ShouldBe(9);
        });
        resolver.Calls.ShouldBe(1);
    }

    [XmlRoot("ordered")]
    public sealed class OrderedModel
    {
        [XmlIgnore] public List<string> Trace { get; } = [];
        [XmlIgnore] public Dictionary<string, int> Seen { get; } = new(StringComparer.Ordinal);
        private int Get(string name, int value) { Trace.Add(name); return value; }
        [XmlElement("tail"), XmlPropertyOrder(int.MaxValue)] public int Tail { get => Get("tail", 1); set => Seen["tail"] = value; }
        [XmlAttribute("a-last"), XmlPropertyOrder(int.MaxValue)] public int ALast { get => Get("a-last", 2); set => Seen["a-last"] = value; }
        [XmlElement("first"), XmlPropertyOrder(int.MinValue), XmlRequired] public int First { get => Get("first", 3); set => Seen["first"] = value; }
        [XmlAttribute("a-first"), XmlPropertyOrder(int.MinValue)] public int AFirst { get => Get("a-first", 4); set => Seen["a-first"] = value; }
        [XmlElement("zero")] public int Zero { get => Get("zero", 5); set => Seen["zero"] = value; }
        [XmlElement("explicit-zero"), XmlPropertyOrder(0)] public int ExplicitZero { get => Get("explicit-zero", 6); set => Seen["explicit-zero"] = value; }
        [XmlElement("n1", Namespace = "urn:a"), XmlPropertyOrder(-1)] public int ENs { get => Get("e-ns", 7); set => Seen["e-ns"] = value; }
        [XmlAttribute("n1", Namespace = "urn:b"), XmlPropertyOrder(-1)] public int ANs { get => Get("a-ns", 8); set => Seen["a-ns"] = value; }
        [XmlElement("zero-last")] public int ZeroLast { get => Get("zero-last", 9); set => Seen["zero-last"] = value; }
        [XmlIgnore, XmlPropertyOrder(int.MinValue)] public Dictionary<int, int> Ignored { get => throw new InvalidOperationException("ignored"); set => throw new InvalidOperationException("ignored"); }
        [XmlPropertyOrder(int.MinValue)] public int this[int index] { get => throw new InvalidOperationException("indexer"); set => throw new InvalidOperationException("indexer"); }
        [XmlPropertyOrder(int.MinValue)] public static int Static { get => throw new InvalidOperationException("static"); set => throw new InvalidOperationException("static"); }
        [XmlPropertyOrder(int.MinValue)] public int SetterOnly { set => throw new InvalidOperationException("setter only"); }
    }
    public sealed class ZeroModel { public int C { get; set; } [XmlPropertyOrder(0)] public int B { get; set; } public int A { get; set; } }
    public sealed class AdmissionModel
    {
        public static int Constructors, Getters;
        public AdmissionModel() { Constructors++; }
        [XmlPropertyOrder(int.MinValue)] public int Value { get { Getters++; return 1; } set { } }
    }
    public sealed class RequiredFailure
    {
        [XmlIgnore] public List<string> Trace { get; } = [];
        [XmlElement("content"), XmlPropertyOrder(int.MinValue)] public int Content { get { Trace.Add("content"); return 1; } set { } }
        [XmlAttribute("last"), XmlPropertyOrder(int.MaxValue)] public int Last { get { Trace.Add("last"); return 1; } set { } }
        [XmlAttribute("required"), XmlRequired] public string? Required { get { Trace.Add("required"); return null; } set { } }
        [XmlAttribute("early"), XmlPropertyOrder(int.MinValue)] public int Early { get { Trace.Add("early"); return 1; } set { } }
    }
    public sealed class NilModel
    {
        [XmlPropertyOrder(int.MaxValue)] public string Tail { get; set; } = "tail";
        [XmlPropertyOrder(int.MinValue), XmlRequired] public string? Required { get; set; }
        public string? Optional { get; set; }
    }
    public class Base { [XmlPropertyOrder(-5)] public virtual int Late { get; set; } public int Middle { get; set; } }
    public sealed class Inherited : Base { public override int Late { get; set; } [XmlPropertyOrder(-10)] public int Extra { get; set; } }
    public sealed class OverrideZero : Base { [XmlPropertyOrder(0)] public override int Late { get; set; } [XmlPropertyOrder(-1)] public int Extra { get; set; } }
    public sealed class Hidden : Base { public new int Late { get; set; } [XmlPropertyOrder(-1)] public int Extra { get; set; } }
    public interface IOrder { [XmlPropertyOrder(int.MinValue)] int Late { get; set; } }
    public sealed class InterfaceModel : IOrder { public int Middle { get; set; } public int Late { get; set; } }
    private sealed class OpaqueConverter : XmlConverter<OrderedModel>
    {
        public override OrderedModel Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { reader.ReadElementContentAsString().ShouldBe("opaque"); return new OrderedModel(); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, OrderedModel value, XmlSerializerOptions options) => writer.WriteString("opaque");
    }
    private sealed class CountingResolver : IXmlTypeInfoResolver
    {
        public int Calls;
        public XmlTypeInfo? GetTypeInfo(Type type) { Interlocked.Increment(ref Calls); return ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(type); }
    }
}
