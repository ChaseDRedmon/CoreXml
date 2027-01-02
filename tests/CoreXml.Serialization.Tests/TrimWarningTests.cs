using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class TrimWarningTests
{
    private const string Ruc = "Nested XML contracts may reflect over members removed by trimming.";
    private const string Rdc = "XML collection construction and nested contracts may require runtime code generation.";

    [Test]
    public void All_serializer_boundaries_keep_the_existing_warning_pair_and_family_surface()
    {
        var methods = typeof(Serializer).GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly);
        methods.Length.ShouldBe(143);
        var asyncMethods = methods.Where(m => m.GetParameters()[^1].ParameterType == typeof(CancellationToken)).ToArray();
        asyncMethods.Length.ShouldBe(40);
        NUnit.Framework.Assert.That(asyncMethods.Select(m => m.Name).OrderBy(n => n, StringComparer.Ordinal), Is.EqualTo(new[]
            {
                "DeserializeAsync", "DeserializeAsync", "DeserializeAsync", "DeserializeAsync",
                "DeserializeAsync", "DeserializeAsync", "DeserializeAsync", "DeserializeAsync",
                "DeserializeAsync", "DeserializeAsync", "DeserializeAsync", "DeserializeAsync",
                "DeserializeAsyncEnumerable", "DeserializeAsyncEnumerable", "DeserializeAsyncEnumerable", "DeserializeAsyncEnumerable",
                "DeserializeAsyncEnumerable", "DeserializeAsyncEnumerable", "DeserializeAsyncEnumerable", "DeserializeAsyncEnumerable",
                "DeserializeUtf8TransportAsync", "DeserializeUtf8TransportAsync",
                "SerializeAsync", "SerializeAsync", "SerializeAsync", "SerializeAsync",
                "SerializeAsync", "SerializeAsync", "SerializeAsync", "SerializeAsync",
                "SerializeAsync", "SerializeAsync", "SerializeAsync", "SerializeAsync",
                "SerializeAsyncEnumerable", "SerializeAsyncEnumerable", "SerializeAsyncEnumerable",
                "SerializeAsyncEnumerable", "SerializeAsyncEnumerable", "SerializeAsyncEnumerable"
            }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        var synchronous = methods.Except(asyncMethods).ToArray();
        synchronous.Length.ShouldBe(103);
        synchronous.Count(m => m.GetParameters()[^1].ParameterType == typeof(XmlSerializerOptions)).ShouldBe(41);
        synchronous.Count(m => m.GetParameters()[^1].ParameterType == typeof(XmlSerializerContext)).ShouldBe(41);
        synchronous.Count(m => typeof(XmlTypeInfo).IsAssignableFrom(m.GetParameters()[^1].ParameterType)).ShouldBe(20);
        synchronous.Count(m => string.Equals(m.Name, nameof(Serializer.IsValidRootType), StringComparison.Ordinal)).ShouldBe(1);
        methods.ShouldAllMatch(m =>
        {
            bool isContextRoute = m.GetParameters().Any(p => p.ParameterType == typeof(XmlSerializerContext));
            if (isContextRoute || string.Equals(m.Name, nameof(Serializer.IsValidRootType), StringComparison.Ordinal))
            {
                m.GetCustomAttributes<RequiresUnreferencedCodeAttribute>().ShouldBeEmpty();
                m.GetCustomAttributes<RequiresDynamicCodeAttribute>().ShouldBeEmpty();
            }
            else if (m.Name is nameof(Serializer.CanSerialize) or nameof(Serializer.CanDeserialize) or nameof(Serializer.CanDeserializeAsync))
            {
                string expectedRuc = string.Equals(m.Name, nameof(Serializer.CanDeserializeAsync), StringComparison.Ordinal)
                    ? "Asynchronous XML contract discovery may require types that cannot be statically analyzed."
                    : "XML contract discovery may require types that cannot be statically analyzed.";
                string expectedRdc = string.Equals(m.Name, nameof(Serializer.CanDeserializeAsync), StringComparison.Ordinal)
                    ? "Asynchronous XML contract discovery may require runtime code generation."
                    : "XML contract discovery may require runtime code generation.";
                m.GetCustomAttributes<RequiresUnreferencedCodeAttribute>().ShouldHaveSingleItem().Message.ShouldBe(expectedRuc);
                m.GetCustomAttributes<RequiresDynamicCodeAttribute>().ShouldHaveSingleItem().Message.ShouldBe(expectedRdc);
            }
            else
            {
                m.GetCustomAttributes<RequiresUnreferencedCodeAttribute>().ShouldHaveSingleItem().Message.ShouldBe(Ruc);
                m.GetCustomAttributes<RequiresDynamicCodeAttribute>().ShouldHaveSingleItem().Message.ShouldBe(Rdc);
            }
        });
    }

    [Test]
    public void Manual_property_metadata_preserves_declared_collection_parameterless_constructors()
    {
        const DynamicallyAccessedMemberTypes expected = DynamicallyAccessedMemberTypes.PublicParameterlessConstructor;
        var constructors = typeof(XmlPropertyInfo).GetConstructors();
        constructors.Length.ShouldBe(6);
        constructors.ShouldAllMatch(constructor =>
        {
            var parameter = constructor.GetParameters().Where(p => string.Equals(p.Name, "propertyType", StringComparison.Ordinal)).ShouldHaveSingleItem();
            (parameter.GetCustomAttribute<DynamicallyAccessedMembersAttribute>()?.MemberTypes).ShouldBe(expected);
        });
        var property = typeof(XmlPropertyInfo).GetProperty(nameof(XmlPropertyInfo.PropertyType))!;
        (property.GetCustomAttribute<DynamicallyAccessedMembersAttribute>()?.MemberTypes).ShouldBe(expected);
    }
    [TestCase(0)] // Default reflection
    [TestCase(1)] // Generated context
    [TestCase(2)] // Explicit root metadata, generated nested contract
    [TestCase(3)] // Generated context and converter
    public void Public_serializer_routes_roundtrip_nested_contracts(int mode)
    {
        var value = new TrimWarningEnvelope
        {
            Items = [new() { Value = 11 }, new() { Value = 12 }],
            Map = new Dictionary<string, TrimWarningLeaf>(StringComparer.Ordinal) { ["key"] = new() { Value = 13 } },
            Array = [new() { Value = 14 }]
        };
        var context = new TrimWarningContext();
        var options = new XmlSerializerOptions
        {
            TypeInfoResolver = mode == 0 ? null : context
        };
        if (mode == 3) options.Converters.Add(new OffsetIntConverter());

        string Write(TrimWarningEnvelope model) => mode switch
        {
            1 => Serializer.Serialize(model, context),
            2 => Serializer.Serialize(model, options, Envelope),
            _ => Serializer.Serialize(model, options)
        };
        var wire = Write(value);
        wire.ShouldStartWith(mode == 2 ? "<manual>" : "<wire>",Shouldly.Case.Sensitive);
        if (mode == 3) wire.ShouldContain("<Value>111</Value>",Shouldly.Case.Sensitive);
        var copy = mode switch
        {
            1 => Serializer.Deserialize<TrimWarningEnvelope>(wire, context)!,
            2 => (TrimWarningEnvelope)Serializer.Deserialize(wire, options, Envelope)!,
            _ => Serializer.Deserialize<TrimWarningEnvelope>(wire, options)!
        };
        copy.Items.Select(item => item.Value).ShouldBe(new[] { 11, 12 });
        copy.Map["key"].Value.ShouldBe(13);
        copy.Array.ShouldHaveSingleItem().Value.ShouldBe(14);
        Write(copy).ShouldBe(wire);
    }

    [Test]
    public void Reflection_resolver_keeps_public_abi_and_warning_boundaries()
    {
        var type = typeof(ReflectionXmlTypeInfoResolver);
        var ctor = type.GetConstructors(BindingFlags.Public | BindingFlags.Instance).ShouldHaveSingleItem();
        ctor.GetParameters().ShouldBeEmpty();
        const string reflectionRuc = "Reflection-based XML contracts may reference members removed by trimming.";
        const string reflectionRdc = "Reflection-based XML contracts may require runtime code generation.";
        ctor.GetCustomAttributes<RequiresUnreferencedCodeAttribute>().ShouldHaveSingleItem().Message.ShouldBe(reflectionRuc);
        ctor.GetCustomAttributes<RequiresDynamicCodeAttribute>().ShouldHaveSingleItem().Message.ShouldBe(reflectionRdc);
        type.Attributes.HasFlag(TypeAttributes.BeforeFieldInit).ShouldBeTrue();

        var property = type.GetProperties(BindingFlags.Public | BindingFlags.Static).ShouldHaveSingleItem();
        property.Name.ShouldBe(nameof(ReflectionXmlTypeInfoResolver.Instance));
        property.CanWrite.ShouldBeFalse();
        property.GetMethod!.GetCustomAttributes<RequiresUnreferencedCodeAttribute>().ShouldHaveSingleItem().Message.ShouldBe(reflectionRuc);
        property.GetMethod!.GetCustomAttributes<RequiresDynamicCodeAttribute>().ShouldHaveSingleItem().Message.ShouldBe(reflectionRdc);
        ReflectionXmlTypeInfoResolver.Instance.ShouldBeSameAs(ReflectionXmlTypeInfoResolver.Instance);
        ReflectionXmlTypeInfoResolver.Instance.ShouldNotBeSameAs(new ReflectionXmlTypeInfoResolver());
        var nullError = ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(null!));
        nullError.ParamName.ShouldBe("type");

        var method = type.GetMethods(BindingFlags.Public | BindingFlags.Instance).Where(m => string.Equals(m.Name, nameof(IXmlTypeInfoResolver.GetTypeInfo), StringComparison.Ordinal)).ShouldHaveSingleItem();
        method.GetCustomAttribute<RequiresUnreferencedCodeAttribute>().ShouldBeNull();
        method.GetCustomAttribute<RequiresDynamicCodeAttribute>().ShouldBeNull();
        foreach (var dispatch in new[] { typeof(IXmlTypeInfoResolver), typeof(XmlSerializerContext), typeof(TrimWarningContext) })
        {
            var query = dispatch.GetMethod(nameof(IXmlTypeInfoResolver.GetTypeInfo))!;
            query.GetCustomAttribute<RequiresUnreferencedCodeAttribute>().ShouldBeNull();
            query.GetCustomAttribute<RequiresDynamicCodeAttribute>().ShouldBeNull();
        }
        typeof(XmlTypeInfoResolver).GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly).ShouldAllMatch(m =>
        {
            m.GetCustomAttribute<RequiresUnreferencedCodeAttribute>().ShouldBeNull();
            m.GetCustomAttribute<RequiresDynamicCodeAttribute>().ShouldBeNull();
        });
    }

    private static readonly XmlTypeInfo Envelope = new(typeof(TrimWarningEnvelope), "manual", () => new TrimWarningEnvelope(),
        [
            new(nameof(TrimWarningEnvelope.Items), typeof(List<TrimWarningLeaf>), o => ((TrimWarningEnvelope)o).Items, (o, v) => ((TrimWarningEnvelope)o).Items = (List<TrimWarningLeaf>)v!),
            new(nameof(TrimWarningEnvelope.Map), typeof(Dictionary<string, TrimWarningLeaf>), o => ((TrimWarningEnvelope)o).Map, (o, v) => ((TrimWarningEnvelope)o).Map = (Dictionary<string, TrimWarningLeaf>)v!),
            new(nameof(TrimWarningEnvelope.Array), typeof(TrimWarningLeaf[]), o => ((TrimWarningEnvelope)o).Array, (o, v) => ((TrimWarningEnvelope)o).Array = (TrimWarningLeaf[])v!)
        ]);

    private sealed class OffsetIntConverter : XmlConverter<int>
    {
        public override int Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) => reader.ReadElementContentAsInt() - 100;
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value + 100);
    }
}

[XmlRoot("wire")]
public sealed class TrimWarningEnvelope
{
    public List<TrimWarningLeaf> Items { get; set; } = [];
    public Dictionary<string, TrimWarningLeaf> Map { get; set; } = new(StringComparer.Ordinal);
    public TrimWarningLeaf[] Array { get; set; } = [];
}

public sealed class TrimWarningLeaf { public int Value { get; set; } }

[XmlSerializable(typeof(TrimWarningEnvelope))]
public partial class TrimWarningContext : XmlSerializerContext;
