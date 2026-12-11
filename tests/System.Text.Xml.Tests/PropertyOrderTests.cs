using System.Reflection;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml.Linq;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class PropertyOrderTests
{
    [Theory]
    [InlineData(int.MinValue)] [InlineData(-1)] [InlineData(0)] [InlineData(1)] [InlineData(int.MaxValue)]
    public void Attribute_is_property_only_inherited_single_and_preserves_every_signed_value(int value)
    {
        var type = typeof(XmlPropertyOrderAttribute); Assert.Equal(value, new XmlPropertyOrderAttribute(value).Order);
        Assert.True(type.IsSealed); Assert.Equal(typeof(Attribute), type.BaseType);
        var usage = type.GetCustomAttribute<AttributeUsageAttribute>()!;
        Assert.Equal(AttributeTargets.Property, usage.ValidOn); Assert.True(usage.Inherited); Assert.False(usage.AllowMultiple);
        Assert.Single(type.GetConstructors()); Assert.Equal(typeof(int), Assert.Single(type.GetConstructors()[0].GetParameters()).ParameterType);
        Assert.False(type.GetProperty(nameof(XmlPropertyOrderAttribute.Order))!.CanWrite);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Ordered_metadata_controls_phase_local_wire_and_single_getter_order_but_not_read_sequence(bool explicitInfo)
    {
        var info = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(OrderedModel))!;
        Assert.Equal(new[] { "first", "a-first", "n1", "n1", "zero", "explicit-zero", "zero-last", "tail", "a-last" }, info.Properties.Select(p => p.Name), StringComparer.Ordinal);
        var value = new OrderedModel(); var options = new XmlSerializerOptions();
        string xml = explicitInfo ? S.Serialize((object)value, options, info) : S.Serialize(value, options);
        Assert.Equal(new[] { "a-first", "a-ns", "a-last", "first", "e-ns", "zero", "explicit-zero", "zero-last", "tail" }, value.Trace, StringComparer.Ordinal);
        var tree = XElement.Parse(xml);
        Assert.Equal(new[] { "a-first", "{urn:b}n1", "a-last" }, tree.Attributes().Where(a => !a.IsNamespaceDeclaration).Select(a => a.Name.ToString()), StringComparer.Ordinal);
        Assert.Equal(new[] { "first", "{urn:a}n1", "zero", "explicit-zero", "zero-last", "tail" }, tree.Elements().Select(e => e.Name.ToString()), StringComparer.Ordinal);
        var reversed = new XElement(tree.Name, tree.Attributes().Reverse(), tree.Elements().Reverse()).ToString(SaveOptions.DisableFormatting);
        var copy = explicitInfo ? (OrderedModel)S.Deserialize(reversed, options, info)! : S.Deserialize<OrderedModel>(reversed, options)!;
        Assert.Equal(9, copy.Seen.Count); Assert.Equal(1, copy.Seen["tail"]); Assert.Equal(3, copy.Seen["first"]); Assert.Equal(7, copy.Seen["e-ns"]);
        Assert.Empty(copy.Trace); // binding uses setters, not serialization getters
    }

    [Fact]
    public void All_zero_orders_retain_definition_ties_and_contract_creation_runs_no_model_code()
    {
        var expected = typeof(ZeroModel).GetProperties().Select(p => p.Name);
        Assert.Equal(expected, ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(ZeroModel))!.Properties.Select(p => p.Name), StringComparer.Ordinal);
        Assert.Equal(0, AdmissionModel.Constructors); Assert.Equal(0, AdmissionModel.Getters);
        var info = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(AdmissionModel))!;
        Assert.Equal(0, AdmissionModel.Constructors); Assert.Equal(0, AdmissionModel.Getters);
        var value = Assert.IsType<AdmissionModel>(info.CreateObject!()); Assert.Equal(1, AdmissionModel.Constructors);
        Assert.Contains("<Value>1</Value>", S.Serialize((object)value, new XmlSerializerOptions(), info)); Assert.Equal(1, AdmissionModel.Getters);
    }

    [Fact]
    public void Attribute_phase_and_required_null_failure_precede_even_minimum_content_order()
    {
        var value = new RequiredFailure(); var options = new XmlSerializerOptions(); using var output = new MemoryStream();
        var error = Assert.Throws<XmlProcessingException>(() => S.Serialize(output, value, options));
        Assert.Contains("Required attribute 'required' is null", error.Message); Assert.Equal(new[] { "early", "required" }, value.Trace, StringComparer.Ordinal);
        Assert.True(options.IsReadOnly); Assert.True(output.CanWrite); // partial output/effects are not rolled back
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Order_does_not_turn_required_nil_into_omission(bool ignoreNulls)
    {
        var options = new XmlSerializerOptions { IgnoreNullValues = ignoreNulls }; var value = new NilModel();
        var tree = XElement.Parse(S.Serialize(value, options));
        Assert.Equal(ignoreNulls ? new[] { "Required", "Tail" } : new[] { "Required", "Optional", "Tail" }, tree.Elements().Select(e => e.Name.LocalName), StringComparer.Ordinal);
        Assert.Equal("true", tree.Element("Required")!.Attribute(XName.Get("nil", "http://www.w3.org/2001/XMLSchema-instance"))!.Value);
        Assert.Null(S.Deserialize<NilModel>(tree.ToString(SaveOptions.DisableFormatting), options)!.Required);
    }

    [Theory]
    [InlineData("duplicate")] [InlineData("unknown")] [InlineData("required")] [InlineData("dtd")]
    public void Ordering_preserves_duplicate_unknown_required_and_native_DTD_checks(string kind)
    {
        string xml = kind switch {
            "duplicate" => "<ordered><first>2</first><first>3</first></ordered>",
            "unknown" => "<ordered><first>2</first><foreign/></ordered>",
            "required" => "<ordered/>",
            _ => "<!DOCTYPE ordered [<!ENTITY n '2'>]><ordered><first>&n;</first></ordered>"
        };
        var error = Assert.Throws<XmlProcessingException>(() => S.Deserialize<OrderedModel>(xml, new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }));
        if (string.Equals(kind, "duplicate", StringComparison.Ordinal)) Assert.Contains("Duplicate member", error.Message);
        else if (string.Equals(kind, "unknown", StringComparison.Ordinal)) Assert.Contains("Unmapped XML member", error.Message);
        else if (string.Equals(kind, "required", StringComparison.Ordinal)) Assert.Contains("Required member", error.Message);
        if (kind is "unknown" or "dtd") {
            var allowed = S.Deserialize<OrderedModel>(xml, new XmlSerializerOptions { AllowDtd = string.Equals(kind, "dtd", StringComparison.Ordinal) })!;
            Assert.Equal(2, allowed.Seen["first"]);
        }
    }

    [Theory]
    [InlineData("inherited")] [InlineData("zero")] [InlineData("hidden")] [InlineData("interface")]
    public void Existing_property_lookup_inherits_override_order_but_not_hidden_or_interface_markers(string kind)
    {
        Type type = kind switch { "inherited" => typeof(Inherited), "zero" => typeof(OverrideZero), "hidden" => typeof(Hidden), _ => typeof(InterfaceModel) };
        var info = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(type)!;
        Assert.Equal(string.Equals(kind, "interface", StringComparison.Ordinal) ? new[] { "Middle", "Late" } : new[] { "Extra", "Late", "Middle" }, info.Properties.Select(p => p.Name), StringComparer.Ordinal);
        if (kind is "zero" or "hidden") Assert.Equal(0, type.GetProperty("Late")!.GetCustomAttribute<XmlPropertyOrderAttribute>()?.Order ?? 0);
    }

    [Theory]
    [InlineData("explicit")] [InlineData("replacement")] [InlineData("converter")]
    public void Manual_replacement_and_converter_paths_are_not_reinterpreted_from_CLR_order_markers(string kind)
    {
        var value = new OrderedModel(); var manual = new XmlTypeInfo<OrderedModel>("manual", () => new OrderedModel(), [
            new XmlPropertyInfo("manual-tail", typeof(int), o => ((OrderedModel)o).Tail, null),
            new XmlPropertyInfo("manual-first", typeof(int), o => ((OrderedModel)o).First, null)]);
        int calls = 0; var options = new XmlSerializerOptions(); string xml;
        if (string.Equals(kind, "explicit", StringComparison.Ordinal)) xml = S.Serialize(value, options, manual);
        else if (string.Equals(kind, "replacement", StringComparison.Ordinal)) {
            options.TypeInfoResolver = ReflectionXmlTypeInfoResolver.Instance.WithAddedModifier(_ => { calls++; return manual; });
            xml = S.Serialize(value, options); Assert.Equal(1, calls);
        }
        else {
            options.TypeInfoResolver = XmlTypeInfoResolver.Combine(); options.Converters.Add(new OpaqueConverter());
            xml = S.Serialize(value, options); Assert.Empty(value.Trace); Assert.Equal("opaque", XElement.Parse(xml).Value);
            Assert.NotNull(S.Deserialize<OrderedModel>(xml, options)); return;
        }
        Assert.Equal(new[] { "manual-tail", "manual-first" }, XElement.Parse(xml).Elements().Select(e => e.Name.LocalName), StringComparer.Ordinal); Assert.Equal(new[] { "tail", "first" }, value.Trace, StringComparer.Ordinal);
    }

    [Fact]
    public void Shared_frozen_options_publish_ordered_definitions_without_sharing_model_trace_state()
    {
        var resolver = new CountingResolver(); var options = new XmlSerializerOptions { TypeInfoResolver = resolver }; options.MakeReadOnly();
        Parallel.For(0, 32, _ => {
            var value = new OrderedModel(); var tree = XElement.Parse(S.Serialize(value, options));
            Assert.Equal("first", tree.Elements().First().Name.LocalName); Assert.Equal("tail", tree.Elements().Last().Name.LocalName); Assert.Equal(9, value.Trace.Count);
        });
        Assert.Equal(1, resolver.Calls);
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
        public override OrderedModel Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { Assert.Equal("opaque", reader.ReadElementContentAsString()); return new OrderedModel(); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, OrderedModel value, XmlSerializerOptions options) => writer.WriteString("opaque");
    }
    private sealed class CountingResolver : IXmlTypeInfoResolver
    {
        public int Calls;
        public XmlTypeInfo? GetTypeInfo(Type type) { Interlocked.Increment(ref Calls); return ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(type); }
    }
}
