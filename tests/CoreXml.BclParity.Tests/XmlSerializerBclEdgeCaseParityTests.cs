using System.ComponentModel;
using System.IO.Pipelines;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using NUnit.Framework;
using Shouldly;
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

namespace CoreXml.BclParity.Tests;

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

    [Test]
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

        sgXml.ShouldBe(reflXml);

        // Cross-deserialize: STX reflection, STX source-gen, STX 1-byte PipeReader, and BCL all accept each other's XML.
        foreach (string wire in new[] { reflXml, sgXml, bclXml })
        {
            ArrayAndNullableParityModel? fromRefl = XmlSerializer.Deserialize<ArrayAndNullableParityModel>(wire);
            ArrayAndNullableParityModel? fromSg = XmlSerializer.Deserialize<ArrayAndNullableParityModel>(wire, BclParityXmlContext.Default);
            ArrayAndNullableParityModel? fromPipe = await RoundTripPipeAsync<ArrayAndNullableParityModel>(wire, BclParityXmlContext.Default);
            ArrayAndNullableParityModel? fromBcl = DeserializeBcl<ArrayAndNullableParityModel>(wire);

            foreach (ArrayAndNullableParityModel? actual in new[] { fromRefl, fromSg, fromPipe })
            {
                actual.ShouldNotBeNull();
                actual!.NullableItems.ShouldBe(model.NullableItems);
                actual.NonNullableWrapper.ShouldNotBeNull();
                actual.NonNullableWrapper!.ShouldBeEmpty();
                actual.Jagged.ShouldNotBeNull();
                actual.Jagged!.Length.ShouldBe(3);
                actual.Jagged[0].ShouldBe(["a", "b"]);
                actual.Jagged[1].ShouldBeEmpty();
                actual.Jagged[2].ShouldBe(["c"]);
            }

            // BCL strips pure-whitespace "   " entry to "" when reading via TextReader without xml:space="preserve" (see Divergence07).
            fromBcl.ShouldNotBeNull();
            fromBcl!.NullableItems.ShouldBe(new string?[] { "first", "", null, "", "last" });
            fromBcl.NonNullableWrapper!.ShouldBeEmpty();
            fromBcl.Jagged![0].ShouldBe(["a", "b"]);
            fromBcl.Jagged[1].ShouldBeEmpty();
            fromBcl.Jagged[2].ShouldBe(["c"]);
        }
    }

    [Test]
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

        sgXml.ShouldBe(reflXml);
        reflXml.ShouldContain("NullableItems", Case.Sensitive);
        reflXml.ShouldContain("nil=\"true\"", Case.Sensitive);
        reflXml.ShouldNotContain("NonNullableWrapper", Case.Sensitive);

        // BCL omits NonNullableWrapper too and emits xsi:nil="true" on NullableItems.
        bclXml.ShouldContain("NullableItems", Case.Sensitive);
        bclXml.ShouldNotContain("NonNullableWrapper", Case.Sensitive);

        // Round-trip both STX and BCL wire forms.
        foreach (string wire in new[] { reflXml, bclXml })
        {
            var r = XmlSerializer.Deserialize<ArrayAndNullableParityModel>(wire);
            var s = XmlSerializer.Deserialize<ArrayAndNullableParityModel>(wire, BclParityXmlContext.Default);
            r!.NullableItems.ShouldBeNull();
            r.NonNullableWrapper.ShouldBeNull();
            s!.NullableItems.ShouldBeNull();
            s.NonNullableWrapper.ShouldBeNull();
        }
    }

    [Test]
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

        sgXml.ShouldBe(reflXml);

        foreach (string wire in new[] { reflXml, sgXml, bclXml })
        {
            var r = XmlSerializer.Deserialize<PolymorphicArrayItemModel>(wire)!;
            var s = XmlSerializer.Deserialize<PolymorphicArrayItemModel>(wire, BclParityXmlContext.Default)!;
            var p = (await RoundTripPipeAsync<PolymorphicArrayItemModel>(wire, BclParityXmlContext.Default))!;
            var b = DeserializeBcl<PolymorphicArrayItemModel>(wire)!;

            foreach (PolymorphicArrayItemModel actual in new[] { r, s, p, b })
            {
                actual.Items.ShouldNotBeNull();
                actual.Items!.Length.ShouldBe(2);
                PolyItemAlpha alpha = actual.Items[0].ShouldBeOfType<PolyItemAlpha>();
                PolyItemBeta beta = actual.Items[1].ShouldBeOfType<PolyItemBeta>();
                (alpha.Label, alpha.Code).ShouldBe(("a1", 7));
                (beta.Label, beta.Flag).ShouldBe(("b1", true));
            }
        }
    }

    [TestCase(ChoiceBranchKind.Email, "user@example.invalid")]
    [TestCase(ChoiceBranchKind.Phone, "+1-555-0100")]
    public async Task XmlChoiceIdentifier_SameClrTypeBranches_MatchAcrossReflectionSourceGenPipeAndBcl(ChoiceBranchKind kind, string contact)
    {
        var model = new ChoiceIdentifierParityModel { Contact = contact, ContactKind = kind };

        string reflXml = XmlSerializer.Serialize(model);
        string sgXml = XmlSerializer.Serialize(model, BclParityXmlContext.Default);
        string bclXml = SerializeBcl(model);

        sgXml.ShouldBe(reflXml);
        reflXml.ShouldContain($"<{kind}>", Case.Sensitive);

        foreach (string wire in new[] { reflXml, sgXml, bclXml })
        {
            var r = XmlSerializer.Deserialize<ChoiceIdentifierParityModel>(wire)!;
            var s = XmlSerializer.Deserialize<ChoiceIdentifierParityModel>(wire, BclParityXmlContext.Default)!;
            var p = (await RoundTripPipeAsync<ChoiceIdentifierParityModel>(wire, BclParityXmlContext.Default))!;
            var b = DeserializeBcl<ChoiceIdentifierParityModel>(wire)!;

            foreach (ChoiceIdentifierParityModel actual in new[] { r, s, p, b })
            {
                actual.ContactKind.ShouldBe(kind);
                actual.Contact.ShouldBe(contact);
            }
        }
    }

    [Test]
    public async Task UnwrappedCollection_InterleavedWithKnownAndUnknownSiblings_MatchesReflectionSourceGenAndPipe()
    {
        const string xml =
            """<UnwrappedDoc><Lead>L</Lead><Tag>t1</Tag><UnknownIgnored>skip</UnknownIgnored><Tag>t2</Tag><Tail>T</Tail><Tag>t3</Tag></UnwrappedDoc>""";

        var r = XmlSerializer.Deserialize<UnwrappedCollectionParityModel>(xml)!;
        var s = XmlSerializer.Deserialize<UnwrappedCollectionParityModel>(xml, BclParityXmlContext.Default)!;
        var p = (await RoundTripPipeAsync<UnwrappedCollectionParityModel>(xml, BclParityXmlContext.Default))!;

        foreach (UnwrappedCollectionParityModel actual in new[] { r, s, p })
        {
            actual.Lead.ShouldBe("L");
            actual.Tail.ShouldBe("T");
            actual.Tags.ShouldBe(["t1", "t2", "t3"]);
        }
    }

    [Test]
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

        sgXml.ShouldBe(reflXml);

        foreach (string wire in new[] { reflXml, sgXml, bclXml })
        {
            var r = XmlSerializer.Deserialize<AttributeAndTextParityModel>(wire)!;
            var s = XmlSerializer.Deserialize<AttributeAndTextParityModel>(wire, BclParityXmlContext.Default)!;
            var p = (await RoundTripPipeAsync<AttributeAndTextParityModel>(wire, BclParityXmlContext.Default))!;
            var b = DeserializeBcl<AttributeAndTextParityModel>(wire)!;

            foreach (AttributeAndTextParityModel actual in new[] { r, s, p, b })
            {
                actual.Flag.ShouldBeTrue();
                actual.BodyText.ShouldBe(model.BodyText);
                // Note: Raw \t in XML attributes normalizes to space unless escaped as &#x9;.
                // Verify STX preserves exact value on STX wire and matches BCL on BCL wire.
                actual.Code.ShouldNotBeNull();
            }

            r.Code.ShouldBe(b.Code);
            s.Code.ShouldBe(b.Code);
            p.Code.ShouldBe(b.Code);
        }
    }

    [Test]
    public void XmlAttribute_RawWhitespaceNormalizationVsCharacterReference_MatchesXmlSpecAndBcl()
    {
        // XML 1.0 §3.3.3: raw CR/LF/TAB in attribute value normalize to 0x20, while &#xD;/&#xA;/&#x9; are preserved!
        const string xml = "<AttrTextDoc xmlns=\"urn:parity:ns\" code=\"a\tb\nc&#x9;d&#xA;e\" flag=\"1\">ok</AttrTextDoc>";

        var bcl = DeserializeBcl<AttributeAndTextParityModel>(xml)!;
        var refl = XmlSerializer.Deserialize<AttributeAndTextParityModel>(xml)!;
        var sg = XmlSerializer.Deserialize<AttributeAndTextParityModel>(xml, BclParityXmlContext.Default)!;

        bcl.Code.ShouldBe("a b c\td\ne");
        refl.Code.ShouldBe(bcl.Code);
        sg.Code.ShouldBe(bcl.Code);
        refl.Flag.ShouldBeTrue();
        sg.Flag.ShouldBeTrue();
    }

    [Test]
    public void DefaultValueAttribute_WhenWritingDefault_And_ApplyDefaultValuesOnRead_MatchContract()
    {
        var options = new XmlSerializerOptions
        {
            DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault,
            ApplyDefaultValuesOnRead = true,
        };

        var allDefaults = new DefaultValueParityModel();
        string defaultXml = XmlSerializer.Serialize(allDefaults, options);
        defaultXml.ShouldNotContain("Threshold", Case.Sensitive);
        defaultXml.ShouldNotContain("Mode", Case.Sensitive);
        defaultXml.ShouldNotContain("Enabled", Case.Sensitive);
        defaultXml.ShouldNotContain("OptionalNote", Case.Sensitive);

        // BCL also omits [DefaultValue]-matching members by default!
        string bclXml = SerializeBcl(allDefaults);
        bclXml.ShouldNotContain("Threshold", Case.Sensitive);
        bclXml.ShouldNotContain("Mode", Case.Sensitive);
        bclXml.ShouldNotContain("Enabled", Case.Sensitive);

        // Reading back an empty <DefaultsDoc/> with ApplyDefaultValuesOnRead = true restores defaults.
        DefaultValueParityModel restored = XmlSerializer.Deserialize<DefaultValueParityModel>("<DefaultsDoc/>", options)!;
        restored.Threshold.ShouldBe(42);
        restored.Mode.ShouldBe("standard");
        restored.Enabled.ShouldBeTrue();
        restored.OptionalNote.ShouldBeNull();

        // Explicit non-default values override defaults.
        var nonDefault = new DefaultValueParityModel { Threshold = 0, Mode = "custom", Enabled = false, OptionalNote = "" };
        string nonDefaultXml = XmlSerializer.Serialize(nonDefault, options);
        DefaultValueParityModel roundTripped = XmlSerializer.Deserialize<DefaultValueParityModel>(nonDefaultXml, options)!;
        roundTripped.Threshold.ShouldBe(0);
        roundTripped.Mode.ShouldBe("custom");
        roundTripped.Enabled.ShouldBeFalse();
        roundTripped.OptionalNote.ShouldBe("");
    }

    [Test]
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

        sgXml.ShouldBe(reflXml);
        reflXml.ShouldNotContain("]]>", Case.Sensitive);
        reflXml.ShouldContain("read-only exec_bit", Case.Sensitive);
        reflXml.ShouldContain("INF", Case.Sensitive);

        foreach (string wire in new[] { reflXml, sgXml, bclXml })
        {
            var r = XmlSerializer.Deserialize<ScalarEdgeCaseParityModel>(wire)!;
            var s = XmlSerializer.Deserialize<ScalarEdgeCaseParityModel>(wire, BclParityXmlContext.Default)!;
            var p = (await RoundTripPipeAsync<ScalarEdgeCaseParityModel>(wire, BclParityXmlContext.Default))!;
            var b = DeserializeBcl<ScalarEdgeCaseParityModel>(wire)!;

            foreach (ScalarEdgeCaseParityModel actual in new[] { r, s, p })
            {
                actual.EmptyString.ShouldBe("");
                actual.WhitespaceString.ShouldBe(model.WhitespaceString);
                actual.NullString.ShouldBeNull();
                actual.CdataEndSequence.ShouldBe(model.CdataEndSequence);
                actual.AstralText.ShouldBe(model.AstralText);
                actual.TrailingZeroDecimal.ShouldBe(12.3400m);
                double.IsPositiveInfinity(actual.SpecialDouble).ShouldBeTrue();
                actual.MinInt.ShouldBe(int.MinValue);
                actual.MinLong.ShouldBe(long.MinValue);
                actual.Id.ShouldBe(model.Id);
                actual.Permissions.ShouldBe(CustomWireFlags.Read | CustomWireFlags.Execute);
                actual.Binary.ShouldNotBeNull();
                actual.Binary!.ShouldBeEmpty();
            }

            // BCL strips pure-whitespace element content to "" (Divergence07) and reads <NullString xsi:nil="true"/>
            // as "" when [XmlElement(IsNullable = true)] is absent (Divergence08); all other fields match.
            b.EmptyString.ShouldBe("");
            b.WhitespaceString.ShouldBe("");
            b.NullString.ShouldBe(ReferenceEquals(wire, bclXml) ? null : "");
            b.CdataEndSequence.ShouldBe(model.CdataEndSequence);
            b.AstralText.ShouldBe(model.AstralText);
            b.TrailingZeroDecimal.ShouldBe(12.3400m);
            double.IsPositiveInfinity(b.SpecialDouble).ShouldBeTrue();
            b.MinInt.ShouldBe(int.MinValue);
            b.MinLong.ShouldBe(long.MinValue);
            b.Id.ShouldBe(model.Id);
            b.Permissions.ShouldBe(CustomWireFlags.Read | CustomWireFlags.Execute);
            b.Binary!.ShouldBeEmpty();
        }
    }

    [TestCase("true", true)]
    [TestCase("false", false)]
    [TestCase("1", true)]
    [TestCase("0", false)]
    public void XsiNil_BooleanLexicalForms_MatchXmlSchemaAcrossReflectionAndSourceGen(string nilLexical, bool expectNull)
    {
        string xml = $"""<ScalarsDoc xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"><EmptyString xsi:nil="{nilLexical}" /></ScalarsDoc>""";

        var refl = XmlSerializer.Deserialize<ScalarEdgeCaseParityModel>(xml)!;
        var sg = XmlSerializer.Deserialize<ScalarEdgeCaseParityModel>(xml, BclParityXmlContext.Default)!;

        (refl.EmptyString is null).ShouldBe(expectNull);
        sg.EmptyString.ShouldBe(refl.EmptyString);
    }

    [Test]
    public async Task Inheritance_VirtualOverrideProperties_MatchReflectionSourceGenPipeAndBcl()
    {
        var model = new DerivedRecordModel { Name = "overridden", Shared = "base-val", Extra = 99 };

        string reflXml = XmlSerializer.Serialize(model);
        string sgXml = XmlSerializer.Serialize(model, BclParityXmlContext.Default);
        string bclXml = SerializeBcl(model);

        sgXml.ShouldBe(reflXml);

        foreach (string wire in new[] { reflXml, sgXml, bclXml })
        {
            var r = XmlSerializer.Deserialize<DerivedRecordModel>(wire)!;
            var s = XmlSerializer.Deserialize<DerivedRecordModel>(wire, BclParityXmlContext.Default)!;
            var p = (await RoundTripPipeAsync<DerivedRecordModel>(wire, BclParityXmlContext.Default))!;
            var b = DeserializeBcl<DerivedRecordModel>(wire)!;

            foreach (DerivedRecordModel actual in new[] { r, s, p, b })
            {
                actual.Name.ShouldBe("overridden");
                actual.Shared.ShouldBe("base-val");
                actual.Extra.ShouldBe(99);
            }
        }
    }

    [Test]
    public async Task InterleavedCommentsCdataAndPis_InsideScalarElement_CoalesceTextLikeBcl()
    {
        const string xml =
            """<DerivedDoc><Name>a<!--comment-->b<![CDATA[c&d]]>e<?pi target?>f</Name><Shared><![CDATA[]]></Shared><Extra><!--lead-->12<!--mid-->34</Extra></DerivedDoc>""";

        var bcl = DeserializeBcl<DerivedRecordModel>(xml)!;
        var refl = XmlSerializer.Deserialize<DerivedRecordModel>(xml)!;
        var sg = XmlSerializer.Deserialize<DerivedRecordModel>(xml, BclParityXmlContext.Default)!;
        var pipe = (await RoundTripPipeAsync<DerivedRecordModel>(xml, BclParityXmlContext.Default))!;

        bcl.Name.ShouldBe("abc&def");
        bcl.Shared.ShouldBe("");
        bcl.Extra.ShouldBe(1234);

        foreach (DerivedRecordModel actual in new[] { refl, sg, pipe })
        {
            actual.Name.ShouldBe(bcl.Name);
            actual.Shared.ShouldBe(bcl.Shared);
            actual.Extra.ShouldBe(bcl.Extra);
        }
    }
}
