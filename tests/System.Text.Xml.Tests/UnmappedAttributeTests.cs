using System.Reflection;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using System.Xml.Linq;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class UnmappedAttributeTests
{
    [Fact]
    public void Attribute_has_exact_class_only_declared_only_immutable_api()
    {
        var type = typeof(XmlUnmappedMemberHandlingAttribute); Assert.True(type.IsSealed); Assert.Equal(typeof(Attribute), type.BaseType);
        var parameter = Assert.Single(Assert.Single(type.GetConstructors()).GetParameters()); Assert.Equal(typeof(XmlUnmappedMemberHandling), parameter.ParameterType); Assert.Equal("unmappedMemberHandling", parameter.Name); Assert.False(parameter.IsOptional);
        var p = Assert.Single(type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)); Assert.Equal("UnmappedMemberHandling", p.Name); Assert.Equal(typeof(XmlUnmappedMemberHandling), p.PropertyType); Assert.False(p.CanWrite);
        var usage = type.GetCustomAttribute<AttributeUsageAttribute>()!; Assert.Equal(AttributeTargets.Class, usage.ValidOn); Assert.False(usage.AllowMultiple); Assert.False(usage.Inherited);
        Assert.Equal(0, (int)new XmlUnmappedMemberHandlingAttribute(XmlUnmappedMemberHandling.Skip).UnmappedMemberHandling);
        Assert.Equal(1, (int)new XmlUnmappedMemberHandlingAttribute(XmlUnmappedMemberHandling.Disallow).UnmappedMemberHandling);
    }

    [Theory]
    [InlineData(-1)] [InlineData(2)] [InlineData(int.MinValue)]
    public void Direct_attribute_construction_rejects_undefined_values(int value) =>
        Assert.Equal("unmappedMemberHandling", Assert.Throws<ArgumentOutOfRangeException>(() => new XmlUnmappedMemberHandlingAttribute((XmlUnmappedMemberHandling)value)).ParamName);

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Discovered_definition_keeps_order_callbacks_and_absent_policy_defaults(bool generated)
    {
        var source = Source(generated); var skip = source.GetTypeInfo(typeof(UnmappedAttributeSkip))!;
        Assert.Equal(XmlUnmappedMemberHandling.Skip, skip.UnmappedMemberHandling); Assert.Equal(XmlUnmappedMemberHandling.Disallow, source.GetTypeInfo(typeof(UnmappedAttributeStrict))!.UnmappedMemberHandling);
        Assert.Null(source.GetTypeInfo(typeof(UnmappedAttributePlain))!.UnmappedMemberHandling); Assert.Equal(new[] { "a", "V" }, skip.Properties.Select(p => p.Name), StringComparer.Ordinal); Assert.Equal(new[] { -3, 7 }, skip.Properties.Select(p => p.Order));
        Assert.Null(skip.OnSerializing); Assert.Null(skip.OnSerialized); Assert.Null(skip.OnDeserializing); Assert.NotNull(skip.OnDeserialized);
        var target = new UnmappedAttributeSkip(); skip.OnDeserialized!(target); Assert.Equal(1, target.Hooks);
    }

    [Theory]
    [InlineData(false, 0)] [InlineData(false, 1)] [InlineData(false, 2)]
    [InlineData(true, 0)] [InlineData(true, 1)] [InlineData(true, 2)]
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
            if (disallow) Assert.Contains("Unmapped XML member", Assert.Throws<XmlProcessingException>(() => Read(xml, options, tracked, route)).Message);
            else { var copy = Assert.IsAssignableFrom<UnmappedAttributePlain>(Read(xml, options, tracked, route)); Assert.Same(created, copy); Bound(copy); }
            Assert.Equal(1, factories); Assert.Equal(global, options.UnmappedMemberHandling);
            if (route == 0) { if (disallow) Assert.Throws<XmlProcessingException>(() => S.Deserialize(xml, type, options)); else Bound(Assert.IsAssignableFrom<UnmappedAttributePlain>(S.Deserialize(xml, type, options))); }
        }
    }

    [Theory]
    [InlineData(false, typeof(UnmappedAttributeStrictDerived), null)] [InlineData(true, typeof(UnmappedAttributeStrictDerived), null)]
    [InlineData(false, typeof(UnmappedAttributeOwnSkip), XmlUnmappedMemberHandling.Skip)] [InlineData(true, typeof(UnmappedAttributeOwnSkip), XmlUnmappedMemberHandling.Skip)]
    [InlineData(false, typeof(UnmappedAttributeInvalidDerived), null)] [InlineData(true, typeof(UnmappedAttributeInvalidDerived), null)]
    public void Only_own_declaration_sets_policy_and_invalid_base_attribute_is_not_constructed(bool generated, Type type, XmlUnmappedMemberHandling? policy)
    {
        var source = Source(generated); Assert.Equal(policy, source.GetTypeInfo(type)!.UnmappedMemberHandling);
        var options = new XmlSerializerOptions { TypeInfoResolver = source };
        var copy = Assert.IsAssignableFrom<UnmappedAttributePlain>(S.Deserialize("<m a='11'><V>17</V><Noise/></m>", type, options)); Assert.Equal(11, copy.A); Assert.Equal(17, copy.V);
    }

    [Fact]
    public void Reflection_invalid_attribute_fails_configuration_and_options_cache_retains_failure()
    {
        var error = Xunit.Record.Exception(() => ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(UnmappedAttributeInvalidBase)));
        Assert.NotNull(error); Assert.Equal("unmappedMemberHandling", Assert.IsType<ArgumentOutOfRangeException>(error.GetBaseException()).ParamName);
        var options = new XmlSerializerOptions(); var first = Xunit.Record.Exception(() => S.Deserialize<UnmappedAttributeInvalidBase>("<m/>", options)); Assert.NotNull(first);
        Assert.Same(first, Xunit.Record.Exception(() => S.Deserialize<UnmappedAttributeInvalidBase>("<m/>", options))); Assert.True(options.IsReadOnly);
        Assert.Equal("unmappedMemberHandling", Assert.IsType<ArgumentOutOfRangeException>(first.GetBaseException()).ParamName);
    }

    [Fact]
    public void Annotated_collection_metadata_rejects_but_collection_execution_does_not_discover_object_metadata()
    {
        Assert.Equal("Unmapped-member handling requires a non-scalar, non-enumerable class contract.", Assert.Throws<NotSupportedException>(() => ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(UnmappedAttributeList))).Message);
        int queries = 0; var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { queries++; throw new Exception("unselected object metadata"); }) };
        var value = new UnmappedAttributeList { 17 }; string wire = S.Serialize(value, options); Assert.Equal(nameof(UnmappedAttributeList), XElement.Parse(wire).Name.LocalName);
        var copy = S.Deserialize<UnmappedAttributeList>("<UnmappedAttributeList extra='x'><Item>17</Item><Noise/></UnmappedAttributeList>", options)!; Assert.Equal(17, Assert.Single(copy)); Assert.Equal(0, queries);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<UnmappedAttributeList>("<UnmappedAttributeList extra='x'><Item>17</Item></UnmappedAttributeList>", new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Replacements_are_authoritative_and_cleared_policy_uses_actual_options_without_clr_rediscovery(bool generated)
    {
        var source = Source(generated); var original = source.GetTypeInfo(typeof(UnmappedAttributeStrict))!;
        const string xml = "<m a='11'><V>17</V><Noise/></m>";
        var options = new XmlSerializerOptions { TypeInfoResolver = source };
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<UnmappedAttributeStrict>(xml, options));
        var legacy = new XmlTypeInfo(original.Type, "m", original.CreateObject, original.Properties);
        Bound(Assert.IsAssignableFrom<UnmappedAttributePlain>(S.Deserialize(xml, options, legacy)));
        var skip = new XmlTypeInfo(original.Type, "m", original.CreateObject, original.Properties, "", original.OnSerializing, original.OnSerialized, original.OnDeserializing, original.OnDeserialized, XmlUnmappedMemberHandling.Skip);
        Bound(Assert.IsAssignableFrom<UnmappedAttributePlain>(S.Deserialize(xml, new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }, skip)));
        int calls = 0; var modified = new XmlSerializerOptions { TypeInfoResolver = source.WithAddedModifier(i => { calls++; return new XmlTypeInfo(i.Type, i.RootName.Name, i.CreateObject, i.Properties, i.RootName.Namespace, i.OnSerializing, i.OnSerialized, i.OnDeserializing, i.OnDeserialized, null); }) };
        for (int i = 0; i < 2; i++) Bound(S.Deserialize<UnmappedAttributeStrict>(xml, modified)!);
        Assert.Equal(1, calls); Assert.Equal(XmlUnmappedMemberHandling.Disallow, original.UnmappedMemberHandling);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<UnmappedAttributeStrict>(xml, options));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Discovered_child_contract_owns_policy_without_parent_cascade(bool generated)
    {
        var options = new XmlSerializerOptions { TypeInfoResolver = Source(generated), UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        var copy = S.Deserialize<UnmappedAttributeEnvelope>("<e><Noise/><Skip a='11' extra='x'><V>17</V><Noise/></Skip></e>", options)!; Bound(copy.Skip!);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<UnmappedAttributeEnvelope>("<e><Strict><Noise/></Strict></e>", options));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<UnmappedAttributeEnvelope>("<e><Plain><Noise/></Plain></e>", options));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Nil_host_uses_global_policy_not_the_discovered_class_override(bool generated)
    {
        var source = Source(generated);
        foreach (var type in new[] { typeof(UnmappedAttributeSkip), typeof(UnmappedAttributeStrict) }) {
            var info = source.GetTypeInfo(type)!; int factories = 0, hooks = 0;
            var tracked = new XmlTypeInfo(type, "m", () => { factories++; return info.CreateObject!(); }, info.Properties, "", _ => hooks++, _ => hooks++, _ => hooks++, _ => hooks++, info.UnmappedMemberHandling);
            const string xml = "<m xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true' a='11'/>";
            Assert.Null(Read(xml, new XmlSerializerOptions(), tracked, 1));
            Assert.Throws<XmlProcessingException>(() => Read(xml, new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }, tracked, 2));
            Assert.Equal(0, factories); Assert.Equal(0, hooks);
        }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Converter_selection_remains_opaque_but_explicit_discovered_metadata_rejects_even_nil_null(bool generated)
    {
        var source = Source(generated); var info = source.GetTypeInfo(typeof(UnmappedAttributeStrict))!; int queries = 0;
        var converter = new Converter<UnmappedAttributeStrict>(); var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { queries++; throw new Exception("opaque metadata"); }) }; options.Converters.Add(converter);
        Assert.Contains("converted=\"yes\"", S.Serialize(new UnmappedAttributeStrict(), options));
        Assert.Equal(22, S.Deserialize<UnmappedAttributeStrict>("<UnmappedAttributeStrict/>", options)!.V); Assert.Equal(0, queries);
        for (int route = 0; route < 3; route++) {
            Assert.Equal("Unmapped-member handling cannot be combined with an opaque converter.", Assert.Throws<NotSupportedException>(() => Read("<m xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>", options, info, route)).Message);
            Assert.Equal("Unmapped-member handling cannot be combined with an opaque converter.", Assert.Throws<NotSupportedException>(() => S.Serialize((object?)null, options, info)).Message);
        }
        Assert.Equal(1, converter.Reads); Assert.Equal(1, converter.Writes); Assert.Equal(0, queries);
        var invalid = new Converter<UnmappedAttributeInvalidBase>(); var invalidOptions = new XmlSerializerOptions(); invalidOptions.Converters.Add(invalid);
        Assert.Equal(22, S.Deserialize<UnmappedAttributeInvalidBase>("<UnmappedAttributeInvalidBase/>", invalidOptions)!.V); Assert.Equal(1, invalid.Reads);
    }

    [Theory]
    [InlineData("depth")] [InlineData("document")] [InlineData("entity")] [InlineData("dtd")]
    public void Discovered_skip_still_enforces_native_limits_on_identical_input(string policy)
    {
        string xml = policy switch { "depth" => "<m><Noise><x><y/></x></Noise><V>17</V></m>", "document" => "<m><Noise>" + new string('x', 200) + "</Noise><V>17</V></m>", _ => "<!DOCTYPE m [<!ENTITY e 'abcdefghij'>]><m><Noise>&e;</Noise><V>17</V></m>" };
        var strict = new XmlSerializerOptions { AllowDtd = !string.Equals(policy, "dtd", StringComparison.Ordinal), UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        if (string.Equals(policy, "depth", StringComparison.Ordinal)) strict.MaxDepth = 2; if (string.Equals(policy, "document", StringComparison.Ordinal)) strict.MaxCharactersInDocument = 32; if (string.Equals(policy, "entity", StringComparison.Ordinal)) strict.MaxCharactersFromEntities = 1;
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<UnmappedAttributeSkip>(xml, strict));
        var copy = S.Deserialize<UnmappedAttributeSkip>(xml, new XmlSerializerOptions { AllowDtd = true, MaxDepth = 8, MaxCharactersInDocument = 4096, MaxCharactersFromEntities = 128, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow })!;
        Assert.Equal(17, copy.V); Assert.Equal(1, copy.Assignments); Assert.Equal(1, copy.Hooks);
    }

    private static void Bound(UnmappedAttributePlain copy) { Assert.Equal(11, copy.A); Assert.Equal(17, copy.V); Assert.Equal(2, copy.Assignments); if (copy is UnmappedAttributeSkip skip) Assert.Equal(1, skip.Hooks); }
    private static IXmlTypeInfoResolver Source(bool generated) => generated ? new TestContext() : ReflectionXmlTypeInfoResolver.Instance;
    private static object? Read(string xml, XmlSerializerOptions options, XmlTypeInfo info, int route)
    {
        if (route == 0) return S.Deserialize(xml, options, info); byte[] bytes = Encoding.UTF8.GetBytes(xml);
        if (route == 2) return S.Deserialize(bytes.AsSpan(), options, info);
        using var stream = new MemoryStream(bytes); try { return S.Deserialize(stream, options, info); } finally { Assert.True(stream.CanRead); }
    }
    private sealed class Resolver(Func<Type, XmlTypeInfo?> resolve) : IXmlTypeInfoResolver { public XmlTypeInfo? GetTypeInfo(Type type) => resolve(type); }
    private sealed class Converter<T> : XmlConverter<T> where T : UnmappedAttributePlain, new()
    {
        public int Reads, Writes;
        public override T Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; reader.Skip(); return new T { V = 22 }; }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, T value, XmlSerializerOptions options) { Writes++; writer.WriteAttributeString("converted", "yes"); }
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
