using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

[NonParallelizable]
public sealed class IgnoreRequiredTests
{
    private const string Conflict = "Conflicting XmlIgnore and XmlRequired on property 'Value'.";
    private static int Factories, Gets, Sets, ConverterReads, ConverterWrites;
    private static void Reset() => Factories = Gets = Sets = ConverterReads = ConverterWrites = 0;
    private static string? Get() { Gets++; throw new InvalidOperationException("getter must not run"); }
    private static void Set() { Sets++; throw new InvalidOperationException("setter must not run"); }
    [TestCase(typeof(Direct))] [TestCase(typeof(Inherited))] [TestCase(typeof(Override))]
    [TestCase(typeof(RequiredOverride))] [TestCase(typeof(IgnoreOverride))]
    [TestCase(typeof(DerivedMarkers))] [TestCase(typeof(Unsupported))] [TestCase(typeof(GetterOnly))]
    public void Admitted_effective_conflict_fails_before_factory_accessors_or_member_converter(Type type)
    {
        Reset();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(type)).Message.ShouldBe(Conflict);
        Factories.ShouldBe(0);
        object value = Activator.CreateInstance(type)!; Reset(); // caller construction is outside serializer admission.
        var options = new XmlSerializerOptions(); options.Converters.Add(new MemberConverter());
        var read = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Serializer.Deserialize("<" + type.Name + "/>", type, options));
        var write = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Serializer.Serialize(value, type, options));
        read.Message.ShouldBe(Conflict); write.ShouldBeSameAs(read); options.IsReadOnly.ShouldBeTrue();
        Factories.ShouldBe(0); Gets.ShouldBe(0); Sets.ShouldBe(0);
        ConverterReads.ShouldBe(0); ConverterWrites.ShouldBe(0);
        var fresh = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Serializer.Deserialize("<" + type.Name + "/>", type, new XmlSerializerOptions()));
        fresh.ShouldNotBeSameAs(read); fresh.Message.ShouldBe(Conflict);
    }
    [TestCase(typeof(Good))] [TestCase(typeof(InheritedGood))]
    [TestCase(typeof(HidingGood))] [TestCase(typeof(ExcludedShapes))]
    public void Ordinary_ignore_keeps_unsupported_members_excluded_and_required_presence_nil(Type type)
    {
        Reset();
        var info = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(type)!;
        var property = info.Properties.ShouldHaveSingleItem(); property.IsRequired.ShouldBeTrue();
        property.Name.ShouldBe("required"); property.NamespaceUri.ShouldBe("urn:member"); Factories.ShouldBe(0);
        object value = info.CreateObject!(); Factories.ShouldBe(1);
        var options = new XmlSerializerOptions { IgnoreNullValues = true };
        string xml = Serializer.Serialize(value, type, options);
        xml.ShouldContain("nil=\"true\"",Shouldly.Case.Sensitive);
        Serializer.Deserialize(xml, type, options).ShouldNotBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize("<wire xmlns='urn:root'/>", type, options));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize("<wire xmlns='urn:root'><required xmlns='urn:member'>a</required><required xmlns='urn:member'>b</required></wire>", type, options));
        var populated = Serializer.Deserialize("<wire xmlns='urn:root'><required xmlns='urn:member'>ok</required></wire>", type, options)!;
        type.GetProperty("Value")!.GetValue(populated).ShouldBe("ok");
        Gets.ShouldBe(0); Sets.ShouldBe(0); // only ignored/nonadmitted throwing accessors use these counters.
    }

    [Test]
    public void CSharp_required_keeps_earlier_distinct_rejection_even_when_ignored()
    {
        var failure = ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(LanguageRequired)));
        failure.Message.ShouldContain("C# required members",Shouldly.Case.Sensitive); failure.Message.ShouldNotContain("Conflicting XmlIgnore",Shouldly.Case.Sensitive);
    }

    [Test]
    public void Nested_runtime_validation_is_local_prior_parent_effects_and_null_bypass_are_not_changed()
    {
        Reset();
        var parentInfo = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(Parent))!;
        parentInfo.Properties.ShouldHaveSingleItem(); Factories.ShouldBe(0);
        var options = new XmlSerializerOptions();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Serializer.Deserialize<Parent>("<Parent><Child/></Parent>", options)).Message.ShouldBe(Conflict);
        Factories.ShouldBe(1); // parent constructed before the nested contract was reached.
        Gets.ShouldBe(0); Sets.ShouldBe(0);
        var missing = Serializer.Deserialize<Parent>("<Parent/>", new XmlSerializerOptions());
        missing.ShouldNotBeNull(); missing.Child.ShouldBeNull();
        var nil = Serializer.Deserialize<Parent>("<Parent><Child xmlns:p='http://www.w3.org/2001/XMLSchema-instance' p:nil='true'/></Parent>", new XmlSerializerOptions());
        nil.ShouldNotBeNull(); nil.Child.ShouldBeNull();
        Serializer.Serialize(new Parent(), new XmlSerializerOptions()).ShouldContain("nil=\"true\"",Shouldly.Case.Sensitive);
    }

    [Test]
    public void Root_converters_and_explicit_metadata_still_own_their_contracts()
    {
        Reset(); var converter = new RootConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        var value = Serializer.Deserialize<Direct>("<Direct>handled</Direct>", options);
        value.ShouldNotBeNull(); Serializer.Serialize(value, options).ShouldContain("handled",Shouldly.Case.Sensitive);
        converter.Reads.ShouldBe(1); converter.Writes.ShouldBe(1); Gets.ShouldBe(0); Sets.ShouldBe(0);
        var manual = new XmlSerializerOptions { TypeInfoResolver = new ManualResolver() };
        Serializer.Deserialize<Direct>("<Manual/>", manual).ShouldNotBeNull();
        Serializer.Serialize(new Direct(), manual).ShouldContain("Manual",Shouldly.Case.Sensitive);
        Gets.ShouldBe(0); Sets.ShouldBe(0);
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
        public override string Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { ConverterReads++; throw new Exception("member read"); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, string value, XmlSerializerOptions options) { ConverterWrites++; throw new Exception("member write"); }
    }
    private sealed class RootConverter : XmlConverter<Direct>
    {
        internal int Reads, Writes;
        public override Direct Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; reader.ReadElementContentAsString().ShouldBe("handled"); return new Direct(); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, Direct value, XmlSerializerOptions options) { Writes++; writer.WriteString("handled"); }
    }
    private sealed class ManualResolver : IXmlTypeInfoResolver
    { public XmlTypeInfo? GetTypeInfo(Type type) => new XmlTypeInfo<Direct>("Manual", () => new Direct(), []); }
}
