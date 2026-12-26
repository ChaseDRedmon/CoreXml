using System.Text.Json;
using CoreXml;
using CoreXml.Json;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Json.Tests;

public sealed class Med2JsonSchemaNullabilityTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    [TestCase("context")]
    [TestCase("reflection")]
    [TestCase("metadata")]
    public void NonNullable_reference_scalar_collection_and_nested_object_reject_null_in_both_directions(string path)
    {
        XmlJsonTranscoder map = path switch
        {
            "context" => XmlJsonTranscoder.FromContext<Med2NullabilityRecord>(Med2JsonNullabilityContext.Default),
            "reflection" => XmlJsonTranscoder.FromOptions<Med2NullabilityRecord>(new XmlSerializerOptions()),
            _ => XmlJsonTranscoder.FromMetadata(
                Med2JsonNullabilityContext.Default.GetTypeInfo(typeof(Med2NullabilityRecord))!,
                Med2JsonNullabilityContext.Default),
        };

        // Non-nullable reference scalar, collection, [XmlArray(IsNullable=false)], and nested object reject xsi:nil and JSON null.
        string[] rejectedXml =
        [
            $"<Med2NullabilityRecord xmlns:xsi='{Xsi}'><RequiredName xsi:nil='true'/></Med2NullabilityRecord>",
            $"<Med2NullabilityRecord xmlns:xsi='{Xsi}'><Items xsi:nil='true'/></Med2NullabilityRecord>",
            $"<Med2NullabilityRecord xmlns:xsi='{Xsi}'><NonNullableAttrItems xsi:nil='true'/></Med2NullabilityRecord>",
            $"<Med2NullabilityRecord xmlns:xsi='{Xsi}'><Child xsi:nil='true'/></Med2NullabilityRecord>",
        ];
        foreach (string xml in rejectedXml)
            ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Wire.ToJson(map, xml));

        string[] rejectedJson =
        [
            """{"Med2NullabilityRecord":{"RequiredName":null}}""",
            """{"Med2NullabilityRecord":{"Items":null}}""",
            """{"Med2NullabilityRecord":{"NonNullableAttrItems":null}}""",
            """{"Med2NullabilityRecord":{"Child":null}}""",
        ];
        foreach (string json in rejectedJson)
            ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Wire.ToXml(map, json));

        // Explicitly nullable reference members still allow xsi:nil="true" and JSON null.
        string validXml =
            $"<Med2NullabilityRecord xmlns:xsi='{Xsi}'>" +
            "<RequiredName>ok</RequiredName>" +
            "<OptionalName xsi:nil='true'/>" +
            "<Items><Item>1</Item></Items>" +
            "<OptionalItems xsi:nil='true'/>" +
            "<NonNullableAttrItems><Item>2</Item></NonNullableAttrItems>" +
            "<Child><Title>c</Title></Child>" +
            "<OptionalChild xsi:nil='true'/>" +
            "</Med2NullabilityRecord>";
        string roundTrippedJson = Wire.ToJson(map, validXml);
        using (var doc = JsonDocument.Parse(roundTrippedJson))
        {
            JsonElement root = doc.RootElement.GetProperty("Med2NullabilityRecord");
            root.GetProperty("RequiredName").GetString().ShouldBe("ok");
            root.GetProperty("OptionalName").ValueKind.ShouldBe(JsonValueKind.Null);
            root.GetProperty("OptionalItems").ValueKind.ShouldBe(JsonValueKind.Null);
            root.GetProperty("OptionalChild").ValueKind.ShouldBe(JsonValueKind.Null);
        }
        string roundTrippedXml = Wire.ToXml(map, roundTrippedJson);
        Wire.ToJson(map, roundTrippedXml).ShouldBe(roundTrippedJson);
    }
    [TestCase("context")]
    [TestCase("reflection")]
    public void Closed_generic_inheritance_and_generic_type_enforce_nullability_in_schema(string path)
    {
        bool useContext = string.Equals(path, "context", StringComparison.Ordinal);
        XmlJsonTranscoder stringBoxMap = useContext
            ? XmlJsonTranscoder.FromContext<Med2JsonStringBox>(Med2JsonNullabilityContext.Default)
            : XmlJsonTranscoder.FromOptions<Med2JsonStringBox>(new XmlSerializerOptions());
        XmlJsonTranscoder nullableStringBoxMap = useContext
            ? XmlJsonTranscoder.FromContext<Med2JsonNullableStringBox>(Med2JsonNullabilityContext.Default)
            : XmlJsonTranscoder.FromOptions<Med2JsonNullableStringBox>(new XmlSerializerOptions());
        XmlJsonTranscoder directGenericMap = useContext
            ? XmlJsonTranscoder.FromContext<Med2JsonGenericBase<string>>(Med2JsonNullabilityContext.Default)
            : XmlJsonTranscoder.FromOptions<Med2JsonGenericBase<string>>(new XmlSerializerOptions());

        // Med2JsonStringBox : Med2JsonGenericBase<string> -> both Value and Label are non-nullable.
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Wire.ToJson(stringBoxMap, $"<Med2JsonStringBox xmlns:xsi='{Xsi}'><Value xsi:nil='true'/></Med2JsonStringBox>"));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Wire.ToXml(stringBoxMap, """{"Med2JsonStringBox":{"Value":null}}"""));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Wire.ToJson(stringBoxMap, $"<Med2JsonStringBox xmlns:xsi='{Xsi}'><Label xsi:nil='true'/></Med2JsonStringBox>"));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Wire.ToXml(stringBoxMap, """{"Med2JsonStringBox":{"Label":null}}"""));

        // Med2JsonNullableStringBox : Med2JsonGenericBase<string?> -> Value is nullable, Label is non-nullable.
        string nullableJson = Wire.ToJson(nullableStringBoxMap, $"<Med2JsonNullableStringBox xmlns:xsi='{Xsi}'><Value xsi:nil='true'/><Label>ok</Label></Med2JsonNullableStringBox>");
        nullableJson.ShouldBe("""{"Med2JsonNullableStringBox":{"Value":null,"Label":"ok"}}""");
        Wire.ToJson(nullableStringBoxMap, Wire.ToXml(nullableStringBoxMap, nullableJson)).ShouldBe(nullableJson);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Wire.ToJson(nullableStringBoxMap, $"<Med2JsonNullableStringBox xmlns:xsi='{Xsi}'><Label xsi:nil='true'/></Med2JsonNullableStringBox>"));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Wire.ToXml(nullableStringBoxMap, """{"Med2JsonNullableStringBox":{"Label":null}}"""));

        // Direct closed generic Med2JsonGenericBase<string>: non-generic-parameter string Label is enforced non-null.
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Wire.ToJson(directGenericMap, $"<Med2JsonGenericBase xmlns:xsi='{Xsi}'><Label xsi:nil='true'/></Med2JsonGenericBase>"));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Wire.ToXml(directGenericMap, """{"Med2JsonGenericBase":{"Label":null}}"""));
    }

    [Test]
    public void Manual_XmlPropertyInfo_respects_explicit_nullability_and_preserves_legacy_default()
    {
        var legacyContract = new XmlTypeInfo<Med2NullabilityChild>("Manual", null,
        [
            new XmlPropertyInfo("Title", typeof(string), _ => throw new InvalidOperationException(), null),
        ]);
        var legacyMap = XmlJsonTranscoder.FromMetadata(legacyContract);
        Wire.ToJson(legacyMap, $"<Manual xmlns:xsi='{Xsi}'><Title xsi:nil='true'/></Manual>").ShouldBe("""{"Manual":{"Title":null}}""");
        Wire.ToJson(legacyMap, Wire.ToXml(legacyMap, """{"Manual":{"Title":null}}""")).ShouldBe("""{"Manual":{"Title":null}}""");

        var nonNullContract = new XmlTypeInfo<Med2NullabilityChild>("Manual", null,
        [
            new XmlPropertyInfo("Title", typeof(string), _ => throw new InvalidOperationException(), null,
                XmlMemberKind.Element, "", isRequired: false, order: 0, shouldSerialize: null,
                isGetNullable: false, isSetNullable: false),
        ]);
        var nonNullMap = XmlJsonTranscoder.FromMetadata(nonNullContract);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Wire.ToJson(nonNullMap, $"<Manual xmlns:xsi='{Xsi}'><Title xsi:nil='true'/></Manual>"));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Wire.ToXml(nonNullMap, """{"Manual":{"Title":null}}"""));
    }
}

public sealed class Med2NullabilityChild
{
    public string Title { get; set; } = "";
}

public sealed class Med2NullabilityRecord
{
    public string RequiredName { get; set; } = "";
    public string? OptionalName { get; set; }
    public List<int> Items { get; set; } = [];
    public List<int>? OptionalItems { get; set; }
    [XmlArray(IsNullable = false)]
    public List<int>? NonNullableAttrItems { get; set; }
    public Med2NullabilityChild Child { get; set; } = new();
    public Med2NullabilityChild? OptionalChild { get; set; }
}

[XmlRoot("Med2JsonGenericBase")]
public class Med2JsonGenericBase<T>
{
    public T Value { get; set; } = default!;
    public string Label { get; set; } = "";
}

[XmlRoot("Med2JsonStringBox")]
public sealed class Med2JsonStringBox : Med2JsonGenericBase<string>;

[XmlRoot("Med2JsonNullableStringBox")]
public sealed class Med2JsonNullableStringBox : Med2JsonGenericBase<string?>;

[XmlSerializable(typeof(Med2NullabilityRecord))]
[XmlSerializable(typeof(Med2NullabilityChild))]
[XmlSerializable(typeof(Med2JsonStringBox))]
[XmlSerializable(typeof(Med2JsonNullableStringBox))]
[XmlSerializable(typeof(Med2JsonGenericBase<string>))]
public sealed partial class Med2JsonNullabilityContext : XmlSerializerContext;
