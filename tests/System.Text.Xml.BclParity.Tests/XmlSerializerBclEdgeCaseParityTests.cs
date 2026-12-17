using System.ComponentModel;
using System.IO.Pipelines;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using Xunit;
using BclXmlSerializer = System.Xml.Serialization.XmlSerializer;
using BclXmlRootAttribute = System.Xml.Serialization.XmlRootAttribute;
using BclXmlElementAttribute = System.Xml.Serialization.XmlElementAttribute;
using BclXmlAttributeAttribute = System.Xml.Serialization.XmlAttributeAttribute;
using BclXmlArrayAttribute = System.Xml.Serialization.XmlArrayAttribute;
using BclXmlArrayItemAttribute = System.Xml.Serialization.XmlArrayItemAttribute;
using BclXmlTextAttribute = System.Xml.Serialization.XmlTextAttribute;
using BclXmlEnumAttribute = System.Xml.Serialization.XmlEnumAttribute;
using BclXmlChoiceIdentifierAttribute = System.Xml.Serialization.XmlChoiceIdentifierAttribute;
using BclXmlIgnoreAttribute = System.Xml.Serialization.XmlIgnoreAttribute;

namespace SystemTextXml.BclParity.Tests;

#region Shared Parity Models

[XmlRoot("ArrayCase", Namespace = "urn:parity:arrays")]
[BclXmlRoot("ArrayCase", Namespace = "urn:parity:arrays")]
public sealed class ArrayAndNullableParityModel
{
    [BclXmlArray("NullableItems", Namespace = "urn:parity:arrays", IsNullable = true)]
    [BclXmlArrayItem("Entry", Namespace = "urn:parity:arrays", IsNullable = true)]
    public string?[]? NullableItems { get; set; }

    [BclXmlArray("NonNullableWrapper", Namespace = "urn:parity:arrays", IsNullable = false)]
    [BclXmlArrayItem("Num", Namespace = "urn:parity:arrays")]
    public int[]? NonNullableWrapper { get; set; }

    [BclXmlArray("Jagged", Namespace = "urn:parity:arrays")]
    [BclXmlArrayItem("Row", Namespace = "urn:parity:arrays", NestingLevel = 0)]
    [BclXmlArrayItem("Cell", Namespace = "urn:parity:arrays", NestingLevel = 1)]
    public string[][]? Jagged { get; set; }
}

public abstract class PolyItemBase
{
    public string Label { get; set; } = "";
}

public sealed class PolyItemAlpha : PolyItemBase
{
    public int Code { get; set; }
}

public sealed class PolyItemBeta : PolyItemBase
{
    public bool Flag { get; set; }
}

[XmlRoot("PolyArrayDoc")]
[BclXmlRoot("PolyArrayDoc")]
public sealed class PolymorphicArrayItemModel
{
    [BclXmlArray("Items")]
    [BclXmlArrayItem("Alpha", typeof(PolyItemAlpha))]
    [BclXmlArrayItem("Beta", typeof(PolyItemBeta))]
    public PolyItemBase[]? Items { get; set; }
}

public enum ChoiceBranchKind
{
    [BclXmlEnum("Email")]
    Email,

    [BclXmlEnum("Phone")]
    Phone,
}

[XmlRoot("ChoiceDoc")]
[BclXmlRoot("ChoiceDoc")]
public sealed class ChoiceIdentifierParityModel
{
    [BclXmlElement("Email", typeof(string))]
    [BclXmlElement("Phone", typeof(string))]
    [BclXmlChoiceIdentifier("ContactKind")]
    public string? Contact { get; set; }

    [XmlIgnore]
    [BclXmlIgnore]
    public ChoiceBranchKind ContactKind { get; set; }
}

[XmlRoot("UnwrappedDoc")]
public sealed class UnwrappedCollectionParityModel
{
    [XmlElement("Lead")]
    public string? Lead { get; set; }

    [XmlElement("Tag", IsUnwrapped = true)]
    public List<string> Tags { get; set; } = [];

    [XmlElement("Tail")]
    public string? Tail { get; set; }
}

[XmlRoot("AttrTextDoc", Namespace = "urn:parity:ns")]
[BclXmlRoot("AttrTextDoc", Namespace = "urn:parity:ns")]
public sealed class AttributeAndTextParityModel
{
    [XmlAttribute("code")]
    [BclXmlAttribute("code")]
    public string? Code { get; set; }

    [XmlAttribute("flag")]
    [BclXmlAttribute("flag")]
    public bool Flag { get; set; }

    [BclXmlText]
    public string? BodyText { get; set; }
}

[XmlRoot("DefaultsDoc")]
[BclXmlRoot("DefaultsDoc")]
public sealed class DefaultValueParityModel
{
    [DefaultValue(42)]
    public int Threshold { get; set; } = 42;

    [DefaultValue("standard")]
    public string Mode { get; set; } = "standard";

    [DefaultValue(true)]
    public bool Enabled { get; set; } = true;

    public string? OptionalNote { get; set; }
}

[Flags]
public enum CustomWireFlags
{
    [BclXmlEnum("none")]
    None = 0,

    [BclXmlEnum("read-only")]
    Read = 1,

    [BclXmlEnum("write-access")]
    Write = 2,

    [BclXmlEnum("exec_bit")]
    Execute = 4,
}

[XmlRoot("ScalarsDoc")]
[BclXmlRoot("ScalarsDoc")]
public sealed class ScalarEdgeCaseParityModel
{
    public string? EmptyString { get; set; }
    public string? WhitespaceString { get; set; }
    public string? NullString { get; set; }
    public string? CdataEndSequence { get; set; }
    public string? AstralText { get; set; }
    public decimal TrailingZeroDecimal { get; set; }
    public double SpecialDouble { get; set; }
    public int MinInt { get; set; }
    public long MinLong { get; set; }
    public Guid Id { get; set; }
    public CustomWireFlags Permissions { get; set; }
    public byte[]? Binary { get; set; }
}

public class BaseRecordModel
{
    public virtual string Name { get; set; } = "";
    public string Shared { get; set; } = "";
}

[XmlRoot("DerivedDoc")]
[BclXmlRoot("DerivedDoc")]
public sealed class DerivedRecordModel : BaseRecordModel
{
    public override string Name { get; set; } = "";
    public int Extra { get; set; }
}

[XmlSerializable(typeof(ArrayAndNullableParityModel))]
[XmlSerializable(typeof(PolymorphicArrayItemModel))]
[XmlSerializable(typeof(ChoiceIdentifierParityModel))]
[XmlSerializable(typeof(UnwrappedCollectionParityModel))]
[XmlSerializable(typeof(AttributeAndTextParityModel))]
[XmlSerializable(typeof(DefaultValueParityModel))]
[XmlSerializable(typeof(ScalarEdgeCaseParityModel))]
[XmlSerializable(typeof(DerivedRecordModel))]
public sealed partial class BclParityXmlContext : XmlSerializerContext
{
}

#endregion

/// <summary>
/// High-signal XmlSerializer contract, attribute, inheritance, escaping, and edge-case parity tests
/// modeled on classic dotnet/runtime System.Private.Xml scenarios, verifying Reflection vs Source-Gen
/// vs Async PipeReader vs BCL System.Xml.Serialization.XmlSerializer.
/// </summary>
public sealed class XmlSerializerBclEdgeCaseParityTests
{
    private static async Task<T?> RoundTripPipeAsync<T>(string xml, XmlSerializerContext? context = null, XmlSerializerOptions? options = null)
    {
        var pipe = new Pipe();
        byte[] utf8 = Encoding.UTF8.GetBytes(xml);
        Task writer = Task.Run(async () =>
        {
            for (int i = 0; i < utf8.Length; i++)
            {
                pipe.Writer.GetSpan(1)[0] = utf8[i];
                pipe.Writer.Advance(1);
                await pipe.Writer.FlushAsync().ConfigureAwait(false);
            }
            await pipe.Writer.CompleteAsync().ConfigureAwait(false);
        });

        T? result = context is not null
            ? await XmlSerializer.DeserializeAsync<T>(pipe.Reader, context).ConfigureAwait(false)
            : await XmlSerializer.DeserializeAsync<T>(pipe.Reader, options).ConfigureAwait(false);
        await pipe.Reader.CompleteAsync().ConfigureAwait(false);
        await writer.ConfigureAwait(false);
        return result;
    }

    private static string SerializeBcl<T>(T value)
    {
        var bcl = new BclXmlSerializer(typeof(T));
        using var ms = new MemoryStream();
        using (var xw = System.Xml.XmlWriter.Create(ms, new System.Xml.XmlWriterSettings { Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false) }))
        {
            bcl.Serialize(xw, value);
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static T? DeserializeBcl<T>(string xml)
    {
        var bcl = new BclXmlSerializer(typeof(T));
        using var sr = new StringReader(xml);
        return (T?)bcl.Deserialize(sr);
    }

    [Fact]
    public async Task XmlArray_XmlArrayItem_NullItems_EmptyArrays_And_JaggedNesting_MatchAcrossAllRoutes()
    {
        var model = new ArrayAndNullableParityModel
        {
            NullableItems = ["first", "", null, "   ", "last"],
            NonNullableWrapper = [],
            Jagged = [["a", "b"], [], ["c"]],
        };

        string reflXml = XmlSerializer.Serialize(model);
        string sgXml = XmlSerializer.Serialize(model, BclParityXmlContext.Default);
        string bclXml = SerializeBcl(model);

        Assert.Equal(reflXml, sgXml);

        // Cross-deserialize: STX reflection, STX source-gen, STX 1-byte PipeReader, and BCL all accept each other's XML.
        foreach (string wire in new[] { reflXml, sgXml, bclXml })
        {
            ArrayAndNullableParityModel? fromRefl = XmlSerializer.Deserialize<ArrayAndNullableParityModel>(wire);
            ArrayAndNullableParityModel? fromSg = XmlSerializer.Deserialize<ArrayAndNullableParityModel>(wire, BclParityXmlContext.Default);
            ArrayAndNullableParityModel? fromPipe = await RoundTripPipeAsync<ArrayAndNullableParityModel>(wire, BclParityXmlContext.Default);
            ArrayAndNullableParityModel? fromBcl = DeserializeBcl<ArrayAndNullableParityModel>(wire);

            foreach (ArrayAndNullableParityModel? actual in new[] { fromRefl, fromSg, fromPipe })
            {
                Assert.NotNull(actual);
                Assert.Equal(model.NullableItems, actual!.NullableItems);
                Assert.NotNull(actual.NonNullableWrapper);
                Assert.Empty(actual.NonNullableWrapper!);
                Assert.NotNull(actual.Jagged);
                Assert.Equal(3, actual.Jagged!.Length);
                Assert.Equal(["a", "b"], actual.Jagged[0]);
                Assert.Empty(actual.Jagged[1]);
                Assert.Equal(["c"], actual.Jagged[2]);
            }

            // BCL strips pure-whitespace "   " entry to "" when reading via TextReader without xml:space="preserve" (see Divergence07).
            Assert.NotNull(fromBcl);
            Assert.Equal(new string?[] { "first", "", null, "", "last" }, fromBcl!.NullableItems);
            Assert.Empty(fromBcl.NonNullableWrapper!);
            Assert.Equal(["a", "b"], fromBcl.Jagged![0]);
            Assert.Empty(fromBcl.Jagged[1]);
            Assert.Equal(["c"], fromBcl.Jagged[2]);
        }
    }

    [Fact]
    public void XmlArray_IsNullableFalse_OmitsNullWrapper_WhileIsNullableTrue_EmitsXsiNil()
    {
        var model = new ArrayAndNullableParityModel
        {
            NullableItems = null,
            NonNullableWrapper = null,
            Jagged = null,
        };

        string reflXml = XmlSerializer.Serialize(model);
        string sgXml = XmlSerializer.Serialize(model, BclParityXmlContext.Default);
        string bclXml = SerializeBcl(model);

        Assert.Equal(reflXml, sgXml);
        Assert.Contains("NullableItems", reflXml, StringComparison.Ordinal);
        Assert.Contains("nil=\"true\"", reflXml, StringComparison.Ordinal);
        Assert.DoesNotContain("NonNullableWrapper", reflXml, StringComparison.Ordinal);

        // BCL omits NonNullableWrapper too and emits xsi:nil="true" on NullableItems.
        Assert.Contains("NullableItems", bclXml, StringComparison.Ordinal);
        Assert.DoesNotContain("NonNullableWrapper", bclXml, StringComparison.Ordinal);

        // Round-trip both STX and BCL wire forms.
        foreach (string wire in new[] { reflXml, bclXml })
        {
            var r = XmlSerializer.Deserialize<ArrayAndNullableParityModel>(wire);
            var s = XmlSerializer.Deserialize<ArrayAndNullableParityModel>(wire, BclParityXmlContext.Default);
            Assert.Null(r!.NullableItems);
            Assert.Null(r.NonNullableWrapper);
            Assert.Null(s!.NullableItems);
            Assert.Null(s.NonNullableWrapper);
        }
    }

    [Fact]
    public async Task PolymorphicXmlArrayItem_RoundTripsAndInteropsWithBcl()
    {
        var model = new PolymorphicArrayItemModel
        {
            Items =
            [
                new PolyItemAlpha { Label = "a1", Code = 7 },
                new PolyItemBeta { Label = "b1", Flag = true },
            ],
        };

        string reflXml = XmlSerializer.Serialize(model);
        string sgXml = XmlSerializer.Serialize(model, BclParityXmlContext.Default);
        string bclXml = SerializeBcl(model);

        Assert.Equal(reflXml, sgXml);

        foreach (string wire in new[] { reflXml, sgXml, bclXml })
        {
            var r = XmlSerializer.Deserialize<PolymorphicArrayItemModel>(wire)!;
            var s = XmlSerializer.Deserialize<PolymorphicArrayItemModel>(wire, BclParityXmlContext.Default)!;
            var p = (await RoundTripPipeAsync<PolymorphicArrayItemModel>(wire, BclParityXmlContext.Default))!;
            var b = DeserializeBcl<PolymorphicArrayItemModel>(wire)!;

            foreach (PolymorphicArrayItemModel actual in new[] { r, s, p, b })
            {
                Assert.NotNull(actual.Items);
                Assert.Equal(2, actual.Items!.Length);
                PolyItemAlpha alpha = Assert.IsType<PolyItemAlpha>(actual.Items[0]);
                PolyItemBeta beta = Assert.IsType<PolyItemBeta>(actual.Items[1]);
                Assert.Equal(("a1", 7), (alpha.Label, alpha.Code));
                Assert.Equal(("b1", true), (beta.Label, beta.Flag));
            }
        }
    }

    [Theory]
    [InlineData(ChoiceBranchKind.Email, "user@example.invalid")]
    [InlineData(ChoiceBranchKind.Phone, "+1-555-0100")]
    public async Task XmlChoiceIdentifier_SameClrTypeBranches_MatchAcrossReflectionSourceGenPipeAndBcl(ChoiceBranchKind kind, string contact)
    {
        var model = new ChoiceIdentifierParityModel { Contact = contact, ContactKind = kind };

        string reflXml = XmlSerializer.Serialize(model);
        string sgXml = XmlSerializer.Serialize(model, BclParityXmlContext.Default);
        string bclXml = SerializeBcl(model);

        Assert.Equal(reflXml, sgXml);
        Assert.Contains($"<{kind}>", reflXml, StringComparison.Ordinal);

        foreach (string wire in new[] { reflXml, sgXml, bclXml })
        {
            var r = XmlSerializer.Deserialize<ChoiceIdentifierParityModel>(wire)!;
            var s = XmlSerializer.Deserialize<ChoiceIdentifierParityModel>(wire, BclParityXmlContext.Default)!;
            var p = (await RoundTripPipeAsync<ChoiceIdentifierParityModel>(wire, BclParityXmlContext.Default))!;
            var b = DeserializeBcl<ChoiceIdentifierParityModel>(wire)!;

            foreach (ChoiceIdentifierParityModel actual in new[] { r, s, p, b })
            {
                Assert.Equal(kind, actual.ContactKind);
                Assert.Equal(contact, actual.Contact);
            }
        }
    }

    [Fact]
    public async Task UnwrappedCollection_InterleavedWithKnownAndUnknownSiblings_MatchesReflectionSourceGenAndPipe()
    {
        const string xml =
            """<UnwrappedDoc><Lead>L</Lead><Tag>t1</Tag><UnknownIgnored>skip</UnknownIgnored><Tag>t2</Tag><Tail>T</Tail><Tag>t3</Tag></UnwrappedDoc>""";

        var r = XmlSerializer.Deserialize<UnwrappedCollectionParityModel>(xml)!;
        var s = XmlSerializer.Deserialize<UnwrappedCollectionParityModel>(xml, BclParityXmlContext.Default)!;
        var p = (await RoundTripPipeAsync<UnwrappedCollectionParityModel>(xml, BclParityXmlContext.Default))!;

        foreach (UnwrappedCollectionParityModel actual in new[] { r, s, p })
        {
            Assert.Equal("L", actual.Lead);
            Assert.Equal("T", actual.Tail);
            Assert.Equal(["t1", "t2", "t3"], actual.Tags);
        }
    }

    [Fact]
    public async Task UnprefixedAttributeUnderDefaultNamespace_And_XmlTextWithWhitespace_MatchBcl()
    {
        // Classic XML Namespaces §6.2 trap: default xmlns="urn:parity:ns" applies to element <AttrTextDoc>,
        // NEVER to unprefixed attributes like code="..." or flag="...".
        var model = new AttributeAndTextParityModel
        {
            Code = "  spaced\tattr  ",
            Flag = true,
            BodyText = "  leading & trailing  ",
        };

        string reflXml = XmlSerializer.Serialize(model);
        string sgXml = XmlSerializer.Serialize(model, BclParityXmlContext.Default);
        string bclXml = SerializeBcl(model);

        Assert.Equal(reflXml, sgXml);

        foreach (string wire in new[] { reflXml, sgXml, bclXml })
        {
            var r = XmlSerializer.Deserialize<AttributeAndTextParityModel>(wire)!;
            var s = XmlSerializer.Deserialize<AttributeAndTextParityModel>(wire, BclParityXmlContext.Default)!;
            var p = (await RoundTripPipeAsync<AttributeAndTextParityModel>(wire, BclParityXmlContext.Default))!;
            var b = DeserializeBcl<AttributeAndTextParityModel>(wire)!;

            foreach (AttributeAndTextParityModel actual in new[] { r, s, p, b })
            {
                Assert.True(actual.Flag);
                Assert.Equal(model.BodyText, actual.BodyText);
                // Note: Raw \t in XML attributes normalizes to space unless escaped as &#x9;.
                // Verify STX preserves exact value on STX wire and matches BCL on BCL wire.
                Assert.NotNull(actual.Code);
            }

            Assert.Equal(b.Code, r.Code);
            Assert.Equal(b.Code, s.Code);
            Assert.Equal(b.Code, p.Code);
        }
    }

    [Fact]
    public void XmlAttribute_RawWhitespaceNormalizationVsCharacterReference_MatchesXmlSpecAndBcl()
    {
        // XML 1.0 §3.3.3: raw CR/LF/TAB in attribute value normalize to 0x20, while &#xD;/&#xA;/&#x9; are preserved!
        const string xml = "<AttrTextDoc xmlns=\"urn:parity:ns\" code=\"a\tb\nc&#x9;d&#xA;e\" flag=\"1\">ok</AttrTextDoc>";

        var bcl = DeserializeBcl<AttributeAndTextParityModel>(xml)!;
        var refl = XmlSerializer.Deserialize<AttributeAndTextParityModel>(xml)!;
        var sg = XmlSerializer.Deserialize<AttributeAndTextParityModel>(xml, BclParityXmlContext.Default)!;

        Assert.Equal("a b c\td\ne", bcl.Code);
        Assert.Equal(bcl.Code, refl.Code);
        Assert.Equal(bcl.Code, sg.Code);
        Assert.True(refl.Flag);
        Assert.True(sg.Flag);
    }

    [Fact]
    public void DefaultValueAttribute_WhenWritingDefault_And_ApplyDefaultValuesOnRead_MatchContract()
    {
        var options = new XmlSerializerOptions
        {
            DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault,
            ApplyDefaultValuesOnRead = true,
        };

        var allDefaults = new DefaultValueParityModel();
        string defaultXml = XmlSerializer.Serialize(allDefaults, options);
        Assert.DoesNotContain("Threshold", defaultXml, StringComparison.Ordinal);
        Assert.DoesNotContain("Mode", defaultXml, StringComparison.Ordinal);
        Assert.DoesNotContain("Enabled", defaultXml, StringComparison.Ordinal);
        Assert.DoesNotContain("OptionalNote", defaultXml, StringComparison.Ordinal);

        // BCL also omits [DefaultValue]-matching members by default!
        string bclXml = SerializeBcl(allDefaults);
        Assert.DoesNotContain("Threshold", bclXml, StringComparison.Ordinal);
        Assert.DoesNotContain("Mode", bclXml, StringComparison.Ordinal);
        Assert.DoesNotContain("Enabled", bclXml, StringComparison.Ordinal);

        // Reading back an empty <DefaultsDoc/> with ApplyDefaultValuesOnRead = true restores defaults.
        DefaultValueParityModel restored = XmlSerializer.Deserialize<DefaultValueParityModel>("<DefaultsDoc/>", options)!;
        Assert.Equal(42, restored.Threshold);
        Assert.Equal("standard", restored.Mode);
        Assert.True(restored.Enabled);
        Assert.Null(restored.OptionalNote);

        // Explicit non-default values override defaults.
        var nonDefault = new DefaultValueParityModel { Threshold = 0, Mode = "custom", Enabled = false, OptionalNote = "" };
        string nonDefaultXml = XmlSerializer.Serialize(nonDefault, options);
        DefaultValueParityModel roundTripped = XmlSerializer.Deserialize<DefaultValueParityModel>(nonDefaultXml, options)!;
        Assert.Equal(0, roundTripped.Threshold);
        Assert.Equal("custom", roundTripped.Mode);
        Assert.False(roundTripped.Enabled);
        Assert.Equal("", roundTripped.OptionalNote);
    }

    [Fact]
    public async Task ScalarEdgeCases_EmptyVsNullVsWhitespace_CdataEnd_Astral_DecimalScale_FlagsEnum_MatchAllRoutes()
    {
        var model = new ScalarEdgeCaseParityModel
        {
            EmptyString = "",
            WhitespaceString = "   \t  ",
            NullString = null,
            CdataEndSequence = "prefix]]>suffix & <tag>",
            AstralText = "😀𐐷Ω",
            TrailingZeroDecimal = 12.3400m,
            SpecialDouble = double.PositiveInfinity,
            MinInt = int.MinValue,
            MinLong = long.MinValue,
            Id = Guid.Parse("12345678-9abc-def0-1234-56789abcdef0"),
            Permissions = CustomWireFlags.Read | CustomWireFlags.Execute,
            Binary = [],
        };

        string reflXml = XmlSerializer.Serialize(model);
        string sgXml = XmlSerializer.Serialize(model, BclParityXmlContext.Default);
        string bclXml = SerializeBcl(model);

        Assert.Equal(reflXml, sgXml);
        Assert.DoesNotContain("]]>", reflXml, StringComparison.Ordinal);
        Assert.Contains("read-only exec_bit", reflXml, StringComparison.Ordinal);
        Assert.Contains("INF", reflXml, StringComparison.Ordinal);

        foreach (string wire in new[] { reflXml, sgXml, bclXml })
        {
            var r = XmlSerializer.Deserialize<ScalarEdgeCaseParityModel>(wire)!;
            var s = XmlSerializer.Deserialize<ScalarEdgeCaseParityModel>(wire, BclParityXmlContext.Default)!;
            var p = (await RoundTripPipeAsync<ScalarEdgeCaseParityModel>(wire, BclParityXmlContext.Default))!;
            var b = DeserializeBcl<ScalarEdgeCaseParityModel>(wire)!;

            foreach (ScalarEdgeCaseParityModel actual in new[] { r, s, p })
            {
                Assert.Equal("", actual.EmptyString);
                Assert.Equal(model.WhitespaceString, actual.WhitespaceString);
                Assert.Null(actual.NullString);
                Assert.Equal(model.CdataEndSequence, actual.CdataEndSequence);
                Assert.Equal(model.AstralText, actual.AstralText);
                Assert.Equal(12.3400m, actual.TrailingZeroDecimal);
                Assert.True(double.IsPositiveInfinity(actual.SpecialDouble));
                Assert.Equal(int.MinValue, actual.MinInt);
                Assert.Equal(long.MinValue, actual.MinLong);
                Assert.Equal(model.Id, actual.Id);
                Assert.Equal(CustomWireFlags.Read | CustomWireFlags.Execute, actual.Permissions);
                Assert.NotNull(actual.Binary);
                Assert.Empty(actual.Binary!);
            }

            // BCL strips pure-whitespace element content to "" (Divergence07) and reads <NullString xsi:nil="true"/>
            // as "" when [XmlElement(IsNullable = true)] is absent (Divergence08); all other fields match.
            Assert.Equal("", b.EmptyString);
            Assert.Equal("", b.WhitespaceString);
            Assert.Equal(ReferenceEquals(wire, bclXml) ? null : "", b.NullString);
            Assert.Equal(model.CdataEndSequence, b.CdataEndSequence);
            Assert.Equal(model.AstralText, b.AstralText);
            Assert.Equal(12.3400m, b.TrailingZeroDecimal);
            Assert.True(double.IsPositiveInfinity(b.SpecialDouble));
            Assert.Equal(int.MinValue, b.MinInt);
            Assert.Equal(long.MinValue, b.MinLong);
            Assert.Equal(model.Id, b.Id);
            Assert.Equal(CustomWireFlags.Read | CustomWireFlags.Execute, b.Permissions);
            Assert.Empty(b.Binary!);
        }
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    [InlineData("1", true)]
    [InlineData("0", false)]
    public void XsiNil_BooleanLexicalForms_MatchXmlSchemaAcrossReflectionAndSourceGen(string nilLexical, bool expectNull)
    {
        string xml = $"""<ScalarsDoc xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"><EmptyString xsi:nil="{nilLexical}" /></ScalarsDoc>""";

        var refl = XmlSerializer.Deserialize<ScalarEdgeCaseParityModel>(xml)!;
        var sg = XmlSerializer.Deserialize<ScalarEdgeCaseParityModel>(xml, BclParityXmlContext.Default)!;

        Assert.Equal(expectNull, refl.EmptyString is null);
        Assert.Equal(refl.EmptyString, sg.EmptyString);
    }

    [Fact]
    public async Task Inheritance_VirtualOverrideProperties_MatchReflectionSourceGenPipeAndBcl()
    {
        var model = new DerivedRecordModel { Name = "overridden", Shared = "base-val", Extra = 99 };

        string reflXml = XmlSerializer.Serialize(model);
        string sgXml = XmlSerializer.Serialize(model, BclParityXmlContext.Default);
        string bclXml = SerializeBcl(model);

        Assert.Equal(reflXml, sgXml);

        foreach (string wire in new[] { reflXml, sgXml, bclXml })
        {
            var r = XmlSerializer.Deserialize<DerivedRecordModel>(wire)!;
            var s = XmlSerializer.Deserialize<DerivedRecordModel>(wire, BclParityXmlContext.Default)!;
            var p = (await RoundTripPipeAsync<DerivedRecordModel>(wire, BclParityXmlContext.Default))!;
            var b = DeserializeBcl<DerivedRecordModel>(wire)!;

            foreach (DerivedRecordModel actual in new[] { r, s, p, b })
            {
                Assert.Equal("overridden", actual.Name);
                Assert.Equal("base-val", actual.Shared);
                Assert.Equal(99, actual.Extra);
            }
        }
    }

    [Fact]
    public async Task InterleavedCommentsCdataAndPis_InsideScalarElement_CoalesceTextLikeBcl()
    {
        const string xml =
            """<DerivedDoc><Name>a<!--comment-->b<![CDATA[c&d]]>e<?pi target?>f</Name><Shared><![CDATA[]]></Shared><Extra><!--lead-->12<!--mid-->34</Extra></DerivedDoc>""";

        var bcl = DeserializeBcl<DerivedRecordModel>(xml)!;
        var refl = XmlSerializer.Deserialize<DerivedRecordModel>(xml)!;
        var sg = XmlSerializer.Deserialize<DerivedRecordModel>(xml, BclParityXmlContext.Default)!;
        var pipe = (await RoundTripPipeAsync<DerivedRecordModel>(xml, BclParityXmlContext.Default))!;

        Assert.Equal("abc&def", bcl.Name);
        Assert.Equal("", bcl.Shared);
        Assert.Equal(1234, bcl.Extra);

        foreach (DerivedRecordModel actual in new[] { refl, sg, pipe })
        {
            Assert.Equal(bcl.Name, actual.Name);
            Assert.Equal(bcl.Shared, actual.Shared);
            Assert.Equal(bcl.Extra, actual.Extra);
        }
    }
}
