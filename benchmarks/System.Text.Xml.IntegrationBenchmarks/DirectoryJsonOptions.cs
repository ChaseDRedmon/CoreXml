using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Text.Xml.Healthcare.Contracts.Fhir;
using System.Xml.Serialization;

namespace System.Text.Xml.IntegrationBenchmarks;

// Baseline only. Map the existing fixture CLR contracts to the same FHIR wire
// data as the inline endpoint. The fixtures always put resourceType first.
internal static class DirectoryJsonOptions
{
    internal static JsonSerializerOptions Create()
    {
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(UseWireNames);
        return new JsonSerializerOptions
        {
            TypeInfoResolver = resolver,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Converters =
            {
                new TextValue<FhirString>(v => v.Value, s => new() { Value = s }),
                new TextValue<FhirId>(v => v.Value, s => new() { Value = s }),
                new TextValue<FhirUri>(v => v.Value, s => new() { Value = s }),
                new TextValue<FhirUrl>(v => v.Value, s => new() { Value = s }),
                new TextValue<FhirInstant>(v => v.Value, s => new() { Value = s }),
                new TextValue<FhirCode>(v => v.Value, s => new() { Value = s }),
                new BooleanValue(), new DecimalValue(), new UnsignedValue(),
                new EntryResource(), new ContainedResource(),
            },
        };
    }

    private static void UseWireNames(JsonTypeInfo typeInfo)
    {
        if (typeInfo.Kind != JsonTypeInfoKind.Object || !string.Equals(typeInfo.Type.Namespace, typeof(FhirBundle).Namespace, StringComparison.Ordinal)) return;
        foreach (JsonPropertyInfo property in typeInfo.Properties)
        {
            if (property.AttributeProvider is not PropertyInfo source) continue;
            property.Name = source.GetCustomAttribute<XmlElementAttribute>()?.ElementName ??
                            source.GetCustomAttribute<XmlAttributeAttribute>()?.AttributeName ??
                            throw new InvalidOperationException(source.Name);
        }
        string? resource = typeInfo.Type.GetCustomAttribute<XmlRootAttribute>()?.ElementName;
        if (resource is null) return;
        var kind = typeInfo.CreateJsonPropertyInfo(typeof(string), "resourceType");
        kind.Get = _ => resource;
        kind.Order = -1;
        typeInfo.Properties.Insert(0, kind);
    }

    // The paired search sets use populated primitives. Refuse to silently
    // replace an absent value with an empty string, false or zero in the control.
    private static T Required<T>(T? value) where T : struct =>
        value ?? throw new JsonException("The benchmark requires a primitive value.");

    private sealed class TextValue<T>(Func<T, string?> get, Func<string, T> create) : JsonConverter<T> where T : class
    {
        public override T Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            create(reader.GetString()!);
        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
            writer.WriteStringValue(get(value) ?? throw new JsonException("The benchmark requires a primitive value."));
    }

    private sealed class BooleanValue : JsonConverter<FhirBoolean>
    {
        public override FhirBoolean Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            new() { Value = reader.GetBoolean() };
        public override void Write(Utf8JsonWriter writer, FhirBoolean value, JsonSerializerOptions options) =>
            writer.WriteBooleanValue(Required<bool>(value.Value));
    }

    private sealed class DecimalValue : JsonConverter<FhirDecimal>
    {
        public override FhirDecimal Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            new() { Value = reader.GetDecimal() };
        public override void Write(Utf8JsonWriter writer, FhirDecimal value, JsonSerializerOptions options) =>
            writer.WriteNumberValue(Required<decimal>(value.Value));
    }

    private sealed class UnsignedValue : JsonConverter<FhirUnsignedInt>
    {
        public override FhirUnsignedInt Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            new() { Value = reader.GetInt32() };
        public override void Write(Utf8JsonWriter writer, FhirUnsignedInt value, JsonSerializerOptions options) =>
            writer.WriteNumberValue(Required<int>(value.Value));
    }

    private static bool IsFirstResource(Utf8JsonReader copy, ReadOnlySpan<byte> first)
    {
        if (!copy.Read() || copy.TokenType != JsonTokenType.PropertyName || !copy.ValueTextEquals("resourceType"u8) ||
            !copy.Read() || copy.TokenType != JsonTokenType.String) throw new JsonException();
        if (copy.ValueTextEquals(first)) return true;
        if (copy.ValueTextEquals("Endpoint"u8)) return false;
        throw new JsonException();
    }

    private sealed class EntryResource : JsonConverter<FhirBundleResource>
    {
        public override FhirBundleResource Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            IsFirstResource(reader, "Organization"u8)
                ? new() { Organization = JsonSerializer.Deserialize<FhirOrganization>(ref reader, options)! }
                : new() { Endpoint = JsonSerializer.Deserialize<FhirEndpoint>(ref reader, options)! };

        public override void Write(Utf8JsonWriter writer, FhirBundleResource value, JsonSerializerOptions options)
        {
            if (value.Organization is not null) JsonSerializer.Serialize(writer, value.Organization, options);
            else JsonSerializer.Serialize(writer, value.Endpoint, options);
        }
    }

    private sealed class ContainedResource : JsonConverter<FhirContainedResource>
    {
        public override FhirContainedResource Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            IsFirstResource(reader, "Location"u8)
                ? new() { Location = JsonSerializer.Deserialize<FhirLocation>(ref reader, options)! }
                : new() { Endpoint = JsonSerializer.Deserialize<FhirEndpoint>(ref reader, options)! };

        public override void Write(Utf8JsonWriter writer, FhirContainedResource value, JsonSerializerOptions options)
        {
            if (value.Location is not null) JsonSerializer.Serialize(writer, value.Location, options);
            else JsonSerializer.Serialize(writer, value.Endpoint, options);
        }
    }
}
