using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class IgnoreRequiredTests
{
    private const string Conflict = "Conflicting XmlIgnore and XmlRequired on property 'Value'.";
    private static int Factories, Gets, Sets, ConverterReads, ConverterWrites;
    private static void Reset() => Factories = Gets = Sets = ConverterReads = ConverterWrites = 0;
    private static string? Get() { Gets++; throw new InvalidOperationException("getter must not run"); }
    private static void Set() { Sets++; throw new InvalidOperationException("setter must not run"); }

    [Theory]
    [InlineData(typeof(Direct))] [InlineData(typeof(Inherited))] [InlineData(typeof(Override))]
    [InlineData(typeof(RequiredOverride))] [InlineData(typeof(IgnoreOverride))]
    [InlineData(typeof(DerivedMarkers))] [InlineData(typeof(Unsupported))] [InlineData(typeof(GetterOnly))]
    public void Admitted_effective_conflict_fails_before_factory_accessors_or_member_converter(Type type)
    {
        Reset();
        Assert.Equal(Conflict, Assert.Throws<InvalidOperationException>(() => ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(type)).Message);
        Assert.Equal(0, Factories);
        object value = Activator.CreateInstance(type)!; Reset(); // caller construction is outside serializer admission.
        var options = new XmlSerializerOptions(); options.Converters.Add(new MemberConverter());
        var read = Assert.Throws<InvalidOperationException>(() => Serializer.Deserialize("<" + type.Name + "/>", type, options));
        var write = Assert.Throws<InvalidOperationException>(() => Serializer.Serialize(value, type, options));
        Assert.Equal(Conflict, read.Message); Assert.Same(read, write); Assert.True(options.IsReadOnly);
        Assert.Equal(0, Factories); Assert.Equal(0, Gets); Assert.Equal(0, Sets);
        Assert.Equal(0, ConverterReads); Assert.Equal(0, ConverterWrites);
        var fresh = Assert.Throws<InvalidOperationException>(() => Serializer.Deserialize("<" + type.Name + "/>", type, new XmlSerializerOptions()));
        Assert.NotSame(read, fresh); Assert.Equal(Conflict, fresh.Message);
    }

    [Theory]
    [InlineData(typeof(Good))] [InlineData(typeof(InheritedGood))]
    [InlineData(typeof(HidingGood))] [InlineData(typeof(ExcludedShapes))]
    public void Ordinary_ignore_keeps_unsupported_members_excluded_and_required_presence_nil(Type type)
    {
        Reset();
        var info = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(type)!;
        var property = Assert.Single(info.Properties); Assert.True(property.IsRequired);
        Assert.Equal("required", property.Name); Assert.Equal("urn:member", property.NamespaceUri); Assert.Equal(0, Factories);
        object value = info.CreateObject!(); Assert.Equal(1, Factories);
        var options = new XmlSerializerOptions { IgnoreNullValues = true };
        string xml = Serializer.Serialize(value, type, options);
        Assert.Contains("nil=\"true\"", xml);
        Assert.NotNull(Serializer.Deserialize(xml, type, options));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize("<wire xmlns='urn:root'/>", type, options));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize("<wire xmlns='urn:root'><required xmlns='urn:member'>a</required><required xmlns='urn:member'>b</required></wire>", type, options));
        var populated = Serializer.Deserialize("<wire xmlns='urn:root'><required xmlns='urn:member'>ok</required></wire>", type, options)!;
        Assert.Equal("ok", type.GetProperty("Value")!.GetValue(populated));
        Assert.Equal(0, Gets); Assert.Equal(0, Sets); // only ignored/nonadmitted throwing accessors use these counters.
    }

    [Fact]
    public void CSharp_required_keeps_earlier_distinct_rejection_even_when_ignored()
    {
        var failure = Assert.Throws<NotSupportedException>(() => ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(LanguageRequired)));
        Assert.Contains("C# required members", failure.Message); Assert.DoesNotContain("Conflicting XmlIgnore", failure.Message);
    }

    [Fact]
    public void Nested_runtime_validation_is_local_prior_parent_effects_and_null_bypass_are_not_changed()
    {
        Reset();
        var parentInfo = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(Parent))!;
        Assert.Single(parentInfo.Properties); Assert.Equal(0, Factories);
        var options = new XmlSerializerOptions();
        Assert.Equal(Conflict, Assert.Throws<InvalidOperationException>(() => Serializer.Deserialize<Parent>("<Parent><Child/></Parent>", options)).Message);
        Assert.Equal(1, Factories); // parent constructed before the nested contract was reached.
        Assert.Equal(0, Gets); Assert.Equal(0, Sets);
        var missing = Serializer.Deserialize<Parent>("<Parent/>", new XmlSerializerOptions());
        Assert.NotNull(missing); Assert.Null(missing.Child);
        var nil = Serializer.Deserialize<Parent>("<Parent><Child xmlns:p='http://www.w3.org/2001/XMLSchema-instance' p:nil='true'/></Parent>", new XmlSerializerOptions());
        Assert.NotNull(nil); Assert.Null(nil.Child);
        Assert.Contains("nil=\"true\"", Serializer.Serialize(new Parent(), new XmlSerializerOptions()));
    }

    [Fact]
    public void Root_converters_and_explicit_metadata_still_own_their_contracts()
    {
        Reset(); var converter = new RootConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        var value = Serializer.Deserialize<Direct>("<Direct>handled</Direct>", options);
        Assert.NotNull(value); Assert.Contains("handled", Serializer.Serialize(value, options));
        Assert.Equal(1, converter.Reads); Assert.Equal(1, converter.Writes); Assert.Equal(0, Gets); Assert.Equal(0, Sets);
        var manual = new XmlSerializerOptions { TypeInfoResolver = new ManualResolver() };
        Assert.NotNull(Serializer.Deserialize<Direct>("<Manual/>", manual));
        Assert.Contains("Manual", Serializer.Serialize(new Direct(), manual));
        Assert.Equal(0, Gets); Assert.Equal(0, Sets);
    }

    public class Effects { public Effects() => Factories++; }
    public class Direct : Effects { [XmlIgnore, XmlRequired] public string? Value { get => Get(); set => Set(); } }
    public class Inherited : Direct;
    public class BothBase : Effects { [XmlIgnore, XmlRequired] public virtual string? Value { get => Get(); set => Set(); } }
    public class Override : BothBase { public override string? Value { get => Get(); set => Set(); } }
    public class IgnoreBase : Effects { [XmlIgnore] public virtual string? Value { get => Get(); set => Set(); } }
    public class RequiredOverride : IgnoreBase { [XmlRequired] public override string? Value { get => Get(); set => Set(); } }
    public class RequiredBase : Effects { [XmlRequired] public virtual string? Value { get => Get(); set => Set(); } }
    public class IgnoreOverride : RequiredBase { [XmlIgnore] public override string? Value { get => Get(); set => Set(); } }
    public class DerivedMarkers : RequiredBase { [XmlIgnore, XmlRequired] public override string? Value { get => Get(); set => Set(); } }
    public class Unsupported : Effects { [XmlIgnore, XmlRequired] public object? Value { get => Get(); init => Set(); } }
    public class GetterOnly : Effects { [XmlIgnore, XmlRequired] public string? Value => Get(); }
    public class LanguageRequired { [XmlIgnore, XmlRequired] public required string Value { get; set; } }
    public class Parent : Effects { public Direct? Child { get; set; } }

    [XmlRoot("wire", Namespace = "urn:root")]
    public class Good : Effects
    {
        [XmlElement("required", Namespace = "urn:member"), XmlRequired] public virtual string? Value { get; set; }
        [XmlIgnore] public object? Unsupported { get => Get(); init => Set(); }
        [XmlIgnore] public Dictionary<int, object>? BadDictionary { get => throw new Exception("ignored"); set => Set(); }
        [XmlIgnore] public int[,]? Matrix { get => throw new Exception("ignored"); set => Set(); }
        [XmlIgnore, XmlElement("bad:name"), XmlAttribute("xmlns")] public object? BadMapping { get => Get(); set => Set(); }
    }
    public class InheritedGood : Good { public override string? Value { get; set; } }
    public class HidingBase : Good { [XmlRequired] public string? Secret { get; set; } }
    public class HidingGood : HidingBase { [XmlIgnore] public new string? Secret { get => Get(); set => Set(); } }
    public class ExcludedShapes : Good
    {
        [XmlIgnore, XmlRequired] public static int Static { get => throw new Exception("static"); set => Set(); }
        [XmlIgnore, XmlRequired] public int this[int index] { get => throw new Exception("indexer"); set => Set(); }
        [XmlIgnore, XmlRequired] public string? PrivateGetter { private get => Get(); set => Set(); }
        [XmlIgnore, XmlRequired] private string? Private { get => Get(); set => Set(); }
    }

    private sealed class MemberConverter : XmlConverter<string>
    {
        public override string Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { ConverterReads++; throw new Exception("member read"); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, string value, XmlSerializerOptions options) { ConverterWrites++; throw new Exception("member write"); }
    }
    private sealed class RootConverter : XmlConverter<Direct>
    {
        internal int Reads, Writes;
        public override Direct Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; Assert.Equal("handled", reader.ReadElementContentAsString()); return new Direct(); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, Direct value, XmlSerializerOptions options) { Writes++; writer.WriteString("handled"); }
    }
    private sealed class ManualResolver : IXmlTypeInfoResolver
    { public XmlTypeInfo? GetTypeInfo(Type type) => new XmlTypeInfo<Direct>("Manual", () => new Direct(), []); }
}
