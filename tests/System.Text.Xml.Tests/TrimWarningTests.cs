using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class TrimWarningTests
{
    private const string Ruc = "Nested XML contracts may reflect over members removed by trimming.";
    private const string Rdc = "XML collection construction and nested contracts may require runtime code generation.";

    [Fact]
    public void All_serializer_boundaries_keep_the_existing_warning_pair_and_family_surface()
    {
        var methods = typeof(Serializer).GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly);
        Assert.Equal(126, methods.Length);
        var asyncMethods = methods.Where(m => m.GetParameters()[^1].ParameterType == typeof(CancellationToken)).ToArray();
        Assert.Equal(40, asyncMethods.Length);
        Assert.Equal(
            new[]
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
            },
            asyncMethods.Select(m => m.Name).OrderBy(n => n, StringComparer.Ordinal), StringComparer.Ordinal);
        var synchronous = methods.Except(asyncMethods).ToArray();
        Assert.Equal(86, synchronous.Length);
        Assert.Equal(33, synchronous.Count(m => m.GetParameters()[^1].ParameterType == typeof(XmlSerializerOptions)));
        Assert.Equal(33, synchronous.Count(m => m.GetParameters()[^1].ParameterType == typeof(XmlSerializerContext)));
        Assert.Equal(20, synchronous.Count(m => typeof(XmlTypeInfo).IsAssignableFrom(m.GetParameters()[^1].ParameterType)));
        Assert.All(methods, m =>
        {
            bool isContextRoute = m.GetParameters().Any(p => p.ParameterType == typeof(XmlSerializerContext));
            if (isContextRoute)
            {
                Assert.Empty(m.GetCustomAttributes<RequiresUnreferencedCodeAttribute>());
                Assert.Empty(m.GetCustomAttributes<RequiresDynamicCodeAttribute>());
            }
            else if (m.Name is nameof(Serializer.CanSerialize) or nameof(Serializer.CanDeserialize) or nameof(Serializer.CanDeserializeAsync))
            {
                string expectedRuc = string.Equals(m.Name, nameof(Serializer.CanDeserializeAsync), StringComparison.Ordinal)
                    ? "Asynchronous XML contract discovery may require types that cannot be statically analyzed."
                    : "XML contract discovery may require types that cannot be statically analyzed.";
                string expectedRdc = string.Equals(m.Name, nameof(Serializer.CanDeserializeAsync), StringComparison.Ordinal)
                    ? "Asynchronous XML contract discovery may require runtime code generation."
                    : "XML contract discovery may require runtime code generation.";
                Assert.Equal(expectedRuc, Assert.Single(m.GetCustomAttributes<RequiresUnreferencedCodeAttribute>()).Message);
                Assert.Equal(expectedRdc, Assert.Single(m.GetCustomAttributes<RequiresDynamicCodeAttribute>()).Message);
            }
            else
            {
                Assert.Equal(Ruc, Assert.Single(m.GetCustomAttributes<RequiresUnreferencedCodeAttribute>()).Message);
                Assert.Equal(Rdc, Assert.Single(m.GetCustomAttributes<RequiresDynamicCodeAttribute>()).Message);
            }
        });
    }

    [Fact]
    public void Manual_property_metadata_preserves_declared_collection_parameterless_constructors()
    {
        const DynamicallyAccessedMemberTypes expected = DynamicallyAccessedMemberTypes.PublicParameterlessConstructor;
        var constructors = typeof(XmlPropertyInfo).GetConstructors();
        Assert.Equal(6, constructors.Length);
        Assert.All(constructors, constructor =>
        {
            var parameter = Assert.Single(constructor.GetParameters(), p => string.Equals(p.Name, "propertyType", StringComparison.Ordinal));
            Assert.Equal(expected, parameter.GetCustomAttribute<DynamicallyAccessedMembersAttribute>()?.MemberTypes);
        });
        var property = typeof(XmlPropertyInfo).GetProperty(nameof(XmlPropertyInfo.PropertyType))!;
        Assert.Equal(expected, property.GetCustomAttribute<DynamicallyAccessedMembersAttribute>()?.MemberTypes);
    }

    [Theory]
    [InlineData(0)] // Default reflection
    [InlineData(1)] // Generated context
    [InlineData(2)] // Explicit root metadata, generated nested contract
    [InlineData(3)] // Generated context and converter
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
        Assert.StartsWith(mode == 2 ? "<manual>" : "<wire>", wire);
        if (mode == 3) Assert.Contains("<Value>111</Value>", wire);
        var copy = mode switch
        {
            1 => Serializer.Deserialize<TrimWarningEnvelope>(wire, context)!,
            2 => (TrimWarningEnvelope)Serializer.Deserialize(wire, options, Envelope)!,
            _ => Serializer.Deserialize<TrimWarningEnvelope>(wire, options)!
        };
        Assert.Equal(new[] { 11, 12 }, copy.Items.Select(item => item.Value));
        Assert.Equal(13, copy.Map["key"].Value);
        Assert.Equal(14, Assert.Single(copy.Array).Value);
        Assert.Equal(wire, Write(copy));
    }

    [Fact]
    public void Reflection_resolver_keeps_public_abi_and_warning_boundaries()
    {
        var type = typeof(ReflectionXmlTypeInfoResolver);
        var ctor = Assert.Single(type.GetConstructors(BindingFlags.Public | BindingFlags.Instance));
        Assert.Empty(ctor.GetParameters());
        const string reflectionRuc = "Reflection-based XML contracts may reference members removed by trimming.";
        const string reflectionRdc = "Reflection-based XML contracts may require runtime code generation.";
        Assert.Equal(reflectionRuc, Assert.Single(ctor.GetCustomAttributes<RequiresUnreferencedCodeAttribute>()).Message);
        Assert.Equal(reflectionRdc, Assert.Single(ctor.GetCustomAttributes<RequiresDynamicCodeAttribute>()).Message);
        Assert.True(type.Attributes.HasFlag(TypeAttributes.BeforeFieldInit));

        var property = Assert.Single(type.GetProperties(BindingFlags.Public | BindingFlags.Static));
        Assert.Equal(nameof(ReflectionXmlTypeInfoResolver.Instance), property.Name);
        Assert.False(property.CanWrite);
        Assert.Equal(reflectionRuc, Assert.Single(property.GetMethod!.GetCustomAttributes<RequiresUnreferencedCodeAttribute>()).Message);
        Assert.Equal(reflectionRdc, Assert.Single(property.GetMethod!.GetCustomAttributes<RequiresDynamicCodeAttribute>()).Message);
        Assert.Same(ReflectionXmlTypeInfoResolver.Instance, ReflectionXmlTypeInfoResolver.Instance);
        Assert.NotSame(new ReflectionXmlTypeInfoResolver(), ReflectionXmlTypeInfoResolver.Instance);
        var nullError = Assert.Throws<ArgumentNullException>(() => ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(null!));
        Assert.Equal("type", nullError.ParamName);

        var method = Assert.Single(type.GetMethods(BindingFlags.Public | BindingFlags.Instance), m => string.Equals(m.Name, nameof(IXmlTypeInfoResolver.GetTypeInfo), StringComparison.Ordinal));
        Assert.Null(method.GetCustomAttribute<RequiresUnreferencedCodeAttribute>());
        Assert.Null(method.GetCustomAttribute<RequiresDynamicCodeAttribute>());
        foreach (var dispatch in new[] { typeof(IXmlTypeInfoResolver), typeof(XmlSerializerContext), typeof(TrimWarningContext) })
        {
            var query = dispatch.GetMethod(nameof(IXmlTypeInfoResolver.GetTypeInfo))!;
            Assert.Null(query.GetCustomAttribute<RequiresUnreferencedCodeAttribute>());
            Assert.Null(query.GetCustomAttribute<RequiresDynamicCodeAttribute>());
        }
        Assert.All(typeof(XmlTypeInfoResolver).GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly), m =>
        {
            Assert.Null(m.GetCustomAttribute<RequiresUnreferencedCodeAttribute>());
            Assert.Null(m.GetCustomAttribute<RequiresDynamicCodeAttribute>());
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
        public override int Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) => reader.ReadElementContentAsInt() - 100;
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value + 100);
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
