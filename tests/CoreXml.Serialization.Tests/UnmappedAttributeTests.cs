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

public sealed class UnmappedAttributeTests
{
    [Test]
    public void Attribute_has_exact_class_only_declared_only_immutable_api()
    {
        var type = typeof(XmlUnmappedMemberHandlingAttribute); type.IsSealed.ShouldBeTrue(); type.BaseType.ShouldBe(typeof(Attribute));
        var parameter = type.GetConstructors().ShouldHaveSingleItem().GetParameters().ShouldHaveSingleItem(); parameter.ParameterType.ShouldBe(typeof(XmlUnmappedMemberHandling)); parameter.Name.ShouldBe("unmappedMemberHandling"); parameter.IsOptional.ShouldBeFalse();
        var p = type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).ShouldHaveSingleItem(); p.Name.ShouldBe("UnmappedMemberHandling"); p.PropertyType.ShouldBe(typeof(XmlUnmappedMemberHandling)); p.CanWrite.ShouldBeFalse();
        var usage = type.GetCustomAttribute<AttributeUsageAttribute>()!; usage.ValidOn.ShouldBe(AttributeTargets.Class); usage.AllowMultiple.ShouldBeFalse(); usage.Inherited.ShouldBeFalse();
        ((int)new XmlUnmappedMemberHandlingAttribute(XmlUnmappedMemberHandling.Skip).UnmappedMemberHandling).ShouldBe(0);
        ((int)new XmlUnmappedMemberHandlingAttribute(XmlUnmappedMemberHandling.Disallow).UnmappedMemberHandling).ShouldBe(1);
    }
    [TestCase(-1)] [TestCase(2)] [TestCase(int.MinValue)]
    public void Direct_attribute_construction_rejects_undefined_values(int value) =>
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XmlUnmappedMemberHandlingAttribute((XmlUnmappedMemberHandling)value)).ParamName.ShouldBe("unmappedMemberHandling");
    [TestCase(false)] [TestCase(true)]
    public void Discovered_definition_keeps_order_callbacks_and_absent_policy_defaults(bool generated)
    {
        var source = Source(generated); var skip = source.GetTypeInfo(typeof(UnmappedAttributeSkip))!;
        skip.UnmappedMemberHandling.ShouldBe(XmlUnmappedMemberHandling.Skip); source.GetTypeInfo(typeof(UnmappedAttributeStrict))!.UnmappedMemberHandling.ShouldBe(XmlUnmappedMemberHandling.Disallow);
        source.GetTypeInfo(typeof(UnmappedAttributePlain))!.UnmappedMemberHandling.ShouldBeNull(); NUnit.Framework.Assert.That(skip.Properties.Select(p => p.Name), Is.EqualTo(new[] { "a", "V" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal)); skip.Properties.Select(p => p.Order).ShouldBe(new[] { -3, 7 });
        skip.OnSerializing.ShouldBeNull(); skip.OnSerialized.ShouldBeNull(); skip.OnDeserializing.ShouldBeNull(); skip.OnDeserialized.ShouldNotBeNull();
        var target = new UnmappedAttributeSkip(); skip.OnDeserialized!(target); target.Hooks.ShouldBe(1);
    }
    [TestCase(false,0)] [TestCase(false,1)] [TestCase(false,2)]
    [TestCase(true,0)] [TestCase(true,1)] [TestCase(true,2)]
    public void Actual_producers_drive_normal_and_explicit_reads_with_real_values_and_one_factory(bool generated, int route)
    {
        var source = Source(generated);
        foreach (var type in new[] { typeof(UnmappedAttributeSkip), typeof(UnmappedAttributeStrict), typeof(UnmappedAttributePlain) })
        foreach (var global in new[] { XmlUnmappedMemberHandling.Skip, XmlUnmappedMemberHandling.Disallow })
        foreach (var xml in new[] { "<m a='11' extra='x'><V>17</V></m>", "<m a='11'><V>17</V><Noise>not an int</Noise></m>" })
        {
            var info = source.GetTypeInfo(type)!; int factories = 0; object? created = null;
            var tracked = new XmlTypeInfo(type, "m", () => { factories++; return created = info.CreateObject!(); }, info.Properties, "", info.OnSerializing, info.OnSerialized, info.OnDeserializing, info.OnDeserialized, info.UnmappedMemberHandling);
            var options = new XmlSerializerOptions { TypeInfoResolver = source, UnmappedMemberHandling = global };
            bool disallow = (info.UnmappedMemberHandling ?? global) == XmlUnmappedMemberHandling.Disallow;
            if (disallow) ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Read(xml, options, tracked, route)).Message.ShouldContain("Unmapped XML member",Shouldly.Case.Sensitive);
            else { var copy = Read(xml, options, tracked, route).ShouldBeAssignableTo<UnmappedAttributePlain>()!; copy.ShouldBeSameAs(created); Bound(copy); }
            factories.ShouldBe(1); options.UnmappedMemberHandling.ShouldBe(global);
            if (route == 0) { if (disallow) ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(xml, type, options)); else Bound(S.Deserialize(xml, type, options).ShouldBeAssignableTo<UnmappedAttributePlain>()!); }
        }
    }
    [TestCase(false,typeof(UnmappedAttributeStrictDerived),null)] [TestCase(true,typeof(UnmappedAttributeStrictDerived),null)]
    [TestCase(false,typeof(UnmappedAttributeOwnSkip),XmlUnmappedMemberHandling.Skip)] [TestCase(true,typeof(UnmappedAttributeOwnSkip),XmlUnmappedMemberHandling.Skip)]
    [TestCase(false,typeof(UnmappedAttributeInvalidDerived),null)] [TestCase(true,typeof(UnmappedAttributeInvalidDerived),null)]
    public void Only_own_declaration_sets_policy_and_invalid_base_attribute_is_not_constructed(bool generated, Type type, XmlUnmappedMemberHandling? policy)
    {
        var source = Source(generated); source.GetTypeInfo(type)!.UnmappedMemberHandling.ShouldBe(policy);
        var options = new XmlSerializerOptions { TypeInfoResolver = source };
        var copy = S.Deserialize("<m a='11'><V>17</V><Noise/></m>", type, options).ShouldBeAssignableTo<UnmappedAttributePlain>()!; copy.A.ShouldBe(11); copy.V.ShouldBe(17);
    }

    [Test]
    public void Reflection_invalid_attribute_fails_configuration_and_options_cache_retains_failure()
    {
        var error = TestRecord.Exception(() => ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(UnmappedAttributeInvalidBase)));
        error.ShouldNotBeNull(); error.GetBaseException().ShouldBeOfType<ArgumentOutOfRangeException>().ParamName.ShouldBe("unmappedMemberHandling");
        var options = new XmlSerializerOptions(); var first = TestRecord.Exception(() => S.Deserialize<UnmappedAttributeInvalidBase>("<m/>", options)); first.ShouldNotBeNull();
        TestRecord.Exception(() => S.Deserialize<UnmappedAttributeInvalidBase>("<m/>", options)).ShouldBeSameAs(first); options.IsReadOnly.ShouldBeTrue();
        first.GetBaseException().ShouldBeOfType<ArgumentOutOfRangeException>().ParamName.ShouldBe("unmappedMemberHandling");
    }

    [Test]
    public void Annotated_collection_metadata_rejects_but_collection_execution_does_not_discover_object_metadata()
    {
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(UnmappedAttributeList))).Message.ShouldBe("Unmapped-member handling requires a non-scalar, non-enumerable class contract.");
        int queries = 0; var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { queries++; throw new Exception("unselected object metadata"); }) };
        var value = new UnmappedAttributeList { 17 }; string wire = S.Serialize(value, options); XElement.Parse(wire).Name.LocalName.ShouldBe(nameof(UnmappedAttributeList));
        var copy = S.Deserialize<UnmappedAttributeList>("<UnmappedAttributeList extra='x'><Item>17</Item><Noise/></UnmappedAttributeList>", options)!; copy.ShouldHaveSingleItem().ShouldBe(17); queries.ShouldBe(0);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<UnmappedAttributeList>("<UnmappedAttributeList extra='x'><Item>17</Item></UnmappedAttributeList>", new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }));
    }
    [TestCase(false)] [TestCase(true)]
    public void Replacements_are_authoritative_and_cleared_policy_uses_actual_options_without_clr_rediscovery(bool generated)
    {
        var source = Source(generated); var original = source.GetTypeInfo(typeof(UnmappedAttributeStrict))!;
        const string xml = "<m a='11'><V>17</V><Noise/></m>";
        var options = new XmlSerializerOptions { TypeInfoResolver = source };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<UnmappedAttributeStrict>(xml, options));
        var legacy = new XmlTypeInfo(original.Type, "m", original.CreateObject, original.Properties);
        Bound(S.Deserialize(xml, options, legacy).ShouldBeAssignableTo<UnmappedAttributePlain>()!);
        var skip = new XmlTypeInfo(original.Type, "m", original.CreateObject, original.Properties, "", original.OnSerializing, original.OnSerialized, original.OnDeserializing, original.OnDeserialized, XmlUnmappedMemberHandling.Skip);
        Bound(S.Deserialize(xml, new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }, skip).ShouldBeAssignableTo<UnmappedAttributePlain>()!);
        int calls = 0; var modified = new XmlSerializerOptions { TypeInfoResolver = source.WithAddedModifier(i => { calls++; return new XmlTypeInfo(i.Type, i.RootName.Name, i.CreateObject, i.Properties, i.RootName.Namespace, i.OnSerializing, i.OnSerialized, i.OnDeserializing, i.OnDeserialized, null); }) };
        for (int i = 0; i < 2; i++) Bound(S.Deserialize<UnmappedAttributeStrict>(xml, modified)!);
        calls.ShouldBe(1); original.UnmappedMemberHandling.ShouldBe(XmlUnmappedMemberHandling.Disallow);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<UnmappedAttributeStrict>(xml, options));
    }
    [TestCase(false)] [TestCase(true)]
    public void Discovered_child_contract_owns_policy_without_parent_cascade(bool generated)
    {
        var options = new XmlSerializerOptions { TypeInfoResolver = Source(generated), UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        var copy = S.Deserialize<UnmappedAttributeEnvelope>("<e><Noise/><Skip a='11' extra='x'><V>17</V><Noise/></Skip></e>", options)!; Bound(copy.Skip!);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<UnmappedAttributeEnvelope>("<e><Strict><Noise/></Strict></e>", options));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<UnmappedAttributeEnvelope>("<e><Plain><Noise/></Plain></e>", options));
    }
    [TestCase(false)] [TestCase(true)]
    public void Nil_host_uses_global_policy_not_the_discovered_class_override(bool generated)
    {
        var source = Source(generated);
        foreach (var type in new[] { typeof(UnmappedAttributeSkip), typeof(UnmappedAttributeStrict) }) {
            var info = source.GetTypeInfo(type)!; int factories = 0, hooks = 0;
            var tracked = new XmlTypeInfo(type, "m", () => { factories++; return info.CreateObject!(); }, info.Properties, "", _ => hooks++, _ => hooks++, _ => hooks++, _ => hooks++, info.UnmappedMemberHandling);
            const string xml = "<m xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true' a='11'/>";
            Read(xml, new XmlSerializerOptions(), tracked, 1).ShouldBeNull();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Read(xml, new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }, tracked, 2));
            factories.ShouldBe(0); hooks.ShouldBe(0);
        }
    }
    [TestCase(false)] [TestCase(true)]
    public void Converter_selection_remains_opaque_but_explicit_discovered_metadata_rejects_even_nil_null(bool generated)
    {
        var source = Source(generated); var info = source.GetTypeInfo(typeof(UnmappedAttributeStrict))!; int queries = 0;
        var converter = new Converter<UnmappedAttributeStrict>(); var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { queries++; throw new Exception("opaque metadata"); }) }; options.Converters.Add(converter);
        S.Serialize(new UnmappedAttributeStrict(), options).ShouldContain("converted=\"yes\"",Shouldly.Case.Sensitive);
        S.Deserialize<UnmappedAttributeStrict>("<UnmappedAttributeStrict/>", options)!.V.ShouldBe(22); queries.ShouldBe(0);
        for (int route = 0; route < 3; route++) {
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Read("<m xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>", options, info, route)).Message.ShouldBe("Unmapped-member handling cannot be combined with an opaque converter.");
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize((object?)null, options, info)).Message.ShouldBe("Unmapped-member handling cannot be combined with an opaque converter.");
        }
        converter.Reads.ShouldBe(1); converter.Writes.ShouldBe(1); queries.ShouldBe(0);
        var invalid = new Converter<UnmappedAttributeInvalidBase>(); var invalidOptions = new XmlSerializerOptions(); invalidOptions.Converters.Add(invalid);
        S.Deserialize<UnmappedAttributeInvalidBase>("<UnmappedAttributeInvalidBase/>", invalidOptions)!.V.ShouldBe(22); invalid.Reads.ShouldBe(1);
    }
    [TestCase("depth")] [TestCase("document")] [TestCase("entity")] [TestCase("dtd")]
    public void Discovered_skip_still_enforces_native_limits_on_identical_input(string policy)
    {
        string xml = policy switch { "depth" => "<m><Noise><x><y/></x></Noise><V>17</V></m>", "document" => "<m><Noise>" + new string('x', 200) + "</Noise><V>17</V></m>", _ => "<!DOCTYPE m [<!ENTITY e 'abcdefghij'>]><m><Noise>&e;</Noise><V>17</V></m>" };
        var strict = new XmlSerializerOptions { AllowDtd = !string.Equals(policy, "dtd", StringComparison.Ordinal), UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        if (string.Equals(policy, "depth", StringComparison.Ordinal)) strict.MaxDepth = 2; if (string.Equals(policy, "document", StringComparison.Ordinal)) strict.MaxCharactersInDocument = 32; if (string.Equals(policy, "entity", StringComparison.Ordinal)) strict.MaxCharactersFromEntities = 1;
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<UnmappedAttributeSkip>(xml, strict));
        var copy = S.Deserialize<UnmappedAttributeSkip>(xml, new XmlSerializerOptions { AllowDtd = true, MaxDepth = 8, MaxCharactersInDocument = 4096, MaxCharactersFromEntities = 128, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow })!;
        copy.V.ShouldBe(17); copy.Assignments.ShouldBe(1); copy.Hooks.ShouldBe(1);
    }

    private static void Bound(UnmappedAttributePlain copy) { copy.A.ShouldBe(11); copy.V.ShouldBe(17); copy.Assignments.ShouldBe(2); if (copy is UnmappedAttributeSkip skip) skip.Hooks.ShouldBe(1); }
    private static IXmlTypeInfoResolver Source(bool generated) => generated ? new TestContext() : ReflectionXmlTypeInfoResolver.Instance;
    private static object? Read(string xml, XmlSerializerOptions options, XmlTypeInfo info, int route)
    {
        if (route == 0) return S.Deserialize(xml, options, info); byte[] bytes = Encoding.UTF8.GetBytes(xml);
        if (route == 2) return S.Deserialize(bytes.AsSpan(), options, info);
        using var stream = new MemoryStream(bytes); try { return S.Deserialize(stream, options, info); } finally { stream.CanRead.ShouldBeTrue(); }
    }
    private sealed class Resolver(Func<Type, XmlTypeInfo?> resolve) : IXmlTypeInfoResolver { public XmlTypeInfo? GetTypeInfo(Type type) => resolve(type); }
    private sealed class Converter<T> : XmlConverter<T> where T : UnmappedAttributePlain, new()
    {
        public int Reads, Writes;
        public override T Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; reader.Skip(); return new T { V = 22 }; }
        public override void Write(global::CoreXml.CoreXmlWriter writer, T value, XmlSerializerOptions options) { Writes++; writer.WriteAttributeString("converted", "yes"); }
    }
}

[XmlRoot("m")]
public class UnmappedAttributePlain
{
    private int _a, _v;
    [XmlAttribute("a"), XmlPropertyOrder(-3)] public int A { get => _a; set { _a = value; Assignments++; } }
    [XmlPropertyOrder(7)] public int V { get => _v; set { _v = value; Assignments++; } }
    [XmlIgnore] public int Assignments { get; private set; }
}
[XmlUnmappedMemberHandling(XmlUnmappedMemberHandling.Skip)]
public sealed class UnmappedAttributeSkip : UnmappedAttributePlain, IXmlOnDeserialized
{
    [XmlIgnore] public int Hooks { get; private set; }
    public void OnDeserialized() => Hooks++;
}
[XmlUnmappedMemberHandling(XmlUnmappedMemberHandling.Disallow)] public class UnmappedAttributeStrict : UnmappedAttributePlain;
public sealed class UnmappedAttributeStrictDerived : UnmappedAttributeStrict;
[XmlUnmappedMemberHandling(XmlUnmappedMemberHandling.Skip)] public sealed class UnmappedAttributeOwnSkip : UnmappedAttributeStrict;
[XmlUnmappedMemberHandling((XmlUnmappedMemberHandling)2)] public class UnmappedAttributeInvalidBase : UnmappedAttributePlain;
public sealed class UnmappedAttributeInvalidDerived : UnmappedAttributeInvalidBase;
[XmlUnmappedMemberHandling(XmlUnmappedMemberHandling.Disallow)] public sealed class UnmappedAttributeList : List<int>;
[XmlRoot("e"), XmlUnmappedMemberHandling(XmlUnmappedMemberHandling.Skip)]
public sealed class UnmappedAttributeEnvelope { public UnmappedAttributeSkip? Skip { get; set; } public UnmappedAttributeStrict? Strict { get; set; } public UnmappedAttributePlain? Plain { get; set; } }
[XmlSerializable(typeof(UnmappedAttributeSkip))] [XmlSerializable(typeof(UnmappedAttributeStrict))]
[XmlSerializable(typeof(UnmappedAttributeStrictDerived))] [XmlSerializable(typeof(UnmappedAttributeOwnSkip))]
[XmlSerializable(typeof(UnmappedAttributeInvalidDerived))] [XmlSerializable(typeof(UnmappedAttributeEnvelope))]
public partial class TestContext;
