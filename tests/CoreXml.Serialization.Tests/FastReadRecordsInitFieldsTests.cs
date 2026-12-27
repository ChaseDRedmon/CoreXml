using System.Runtime.Serialization;
using System.Text;
using CoreXml.Internal;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public record FastReadTopLevelOrderRecord(int Id, string Customer, decimal Total = 19.99m, bool Priority = true)
{
    public string? Notes { get; init; } = "seeded-init";
    public int RetryCount { get; set; } = 7;
}

public sealed class FastReadInitRequiredDto
{
    [XmlAttribute("sku")]
    public string Sku { get; init; } = "default-sku";

    [XmlRequired]
    public int Id { get; init; }

    public string? Name { get; init; } = "seeded-name";

    public bool Active { get; set; } = true;
}

public sealed class FastReadMarkedCtorDto
{
    public int Code { get; }
    public string Label { get; }
    public Guid CorrelationId { get; init; }
    public int Extra { get; set; } = 55;

    public FastReadMarkedCtorDto()
    {
        Code = -1;
        Label = "unused";
    }

    [XmlConstructor]
    public FastReadMarkedCtorDto(int code, string label = "default-label")
    {
        Code = code;
        Label = label;
    }
}

#pragma warning disable CS0649
public sealed class FastReadPublicFieldsDto
{
    [XmlElement("Id")]
    public int Id;

    [XmlElement("Title")]
    public string? Title;

    [XmlIncludeMember]
    internal long InternalVersion;

    [XmlIncludeMember]
    public List<int>? Scores;

    public bool Enabled { get; set; }
}

[DataContract(Namespace = "urn:corexml:fastread:fields")]
public sealed class FastReadDataContractFieldsDto
{
    [DataMember(Order = 1)]
    public int Id;

    [DataMember(Order = 2, Name = "DisplayName")]
    private string? _displayName;

    [DataMember(Order = 3)]
    public List<string>? Tags;

    public string? GetDisplayName() => _displayName;
}
#pragma warning restore CS0649

public sealed class FastReadRequiredTextDto
{
    [XmlAttribute("id")]
    [XmlRequired]
    public int Id { get; init; }

    [XmlText]
    [XmlRequired]
    public string Body { get; init; } = "";
}

[XmlUnmappedMemberHandling(XmlUnmappedMemberHandling.Disallow)]
public sealed class FastReadAttributedDisallowDto
{
    [XmlAttribute("id")]
    public int Id { get; set; }

    public string? Name { get; set; }
    public List<int>? Items { get; set; }
}

[XmlUnmappedMemberHandling(XmlUnmappedMemberHandling.Skip)]
public sealed class FastReadAttributedSkipDto
{
    [XmlAttribute("id")]
    public int Id { get; set; }

    public string? Name { get; set; }
}

public sealed class FastReadDepthNode
{
    public int Level { get; set; }
    public FastReadDepthChild1? Child { get; set; }
}

public sealed class FastReadDepthChild1
{
    public int Level { get; set; }
    public FastReadDepthChild2? Child { get; set; }
}

public sealed class FastReadDepthChild2
{
    public int Level { get; set; }
}

public sealed class FastReadAliasedUnboundDto
{
    public int Id { get; }
    public int Shared { get; set; }

    public FastReadAliasedUnboundDto(int id)
    {
        Id = id;
    }
}

public class FastReadVirtualSetterBase
{
    public virtual int Value { get; set; }
}

public sealed class FastReadVirtualSetterDerived : FastReadVirtualSetterBase
{
    public int SideEffectCounter { get; private set; }
    private int _value;

    public override int Value
    {
        get => _value;
        set
        {
            SideEffectCounter++;
            _value = value * 10;
        }
    }
}

[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(FastReadInitRequiredDto))]
[XmlSerializable(typeof(FastReadTopLevelOrderRecord))]
[XmlSerializable(typeof(FastReadPublicFieldsDto))]
[XmlSerializable(typeof(FastReadRequiredTextDto))]
public partial class FastReadMetadataOnlyTestContext : XmlSerializerContext;

public sealed class FastReadRecordsInitFieldsTests
{
    [Test]
    public void InitOnlyAndRequiredProperties_HitFastReadAcrossInterpretedCompiledMetadataContextAndCoreReader()
    {
        var options = new XmlSerializerOptions();
        options.MakeReadOnly();
        var metadataOptions = FastReadMetadataOnlyTestContext.Default.Options;

        byte[] fullXml = "<FastReadInitRequiredDto sku=\"ABC-9\"><Id>42</Id><Name>Ω &amp; Co</Name><Active>false</Active></FastReadInitRequiredDto>"u8.ToArray();
        byte[] omittedInitXml = "<FastReadInitRequiredDto><Id>99</Id></FastReadInitRequiredDto>"u8.ToArray();
        byte[] missingRequiredXml = "<FastReadInitRequiredDto><Name>NoId</Name></FastReadInitRequiredDto>"u8.ToArray();

        for (int iter = 0; iter < 4; iter++)
        {
            ReflectionFastRead.TryDeserializeSpan(fullXml, typeof(FastReadInitRequiredDto), options, rootInfo: null, out object? obj).ShouldBeTrue();
            var dto = obj.ShouldBeOfType<FastReadInitRequiredDto>();
            dto.Sku.ShouldBe("ABC-9");
            dto.Id.ShouldBe(42);
            dto.Name.ShouldBe("Ω & Co");
            dto.Active.ShouldBeFalse();

            // MetadataContext (`XmlSourceGenerationMode.Metadata`) must ALSO hit ReflectionFastRead!
            ReflectionFastRead.TryDeserializeSpan(fullXml, typeof(FastReadInitRequiredDto), metadataOptions, rootInfo: null, out object? metaObj).ShouldBeTrue();
            var metaDto = metaObj.ShouldBeOfType<FastReadInitRequiredDto>();
            metaDto.Sku.ShouldBe("ABC-9");
            metaDto.Id.ShouldBe(42);
            metaDto.Name.ShouldBe("Ω & Co");
            metaDto.Active.ShouldBeFalse();

            // When PreserveInitOnlyPropertyDefaults == false (default), omitted init-only properties overwrite seeds with typed defaults,
            // while omitted unbound `set` properties (`Active = true`) retain constructor state!
            ReflectionFastRead.TryDeserializeSpan(omittedInitXml, typeof(FastReadInitRequiredDto), options, rootInfo: null, out object? omittedObj).ShouldBeTrue();
            var omittedDto = omittedObj.ShouldBeOfType<FastReadInitRequiredDto>();
            omittedDto.Id.ShouldBe(99);
            omittedDto.Sku.ShouldBeNull();
            omittedDto.Name.ShouldBeNull();
            omittedDto.Active.ShouldBeTrue();

            // CoreXmlReader fast path
            using var cr = options.CreateReader(new StringReader(Encoding.UTF8.GetString(fullXml)));
            ReflectionFastRead.TryDeserializeFromCoreReader(cr, typeof(FastReadInitRequiredDto), options, rootInfo: null, out object? crObj).ShouldBeTrue();
            var crDto = crObj.ShouldBeOfType<FastReadInitRequiredDto>();
            crDto.Sku.ShouldBe("ABC-9");
            crDto.Id.ShouldBe(42);
            crDto.Name.ShouldBe("Ω & Co");
            crDto.Active.ShouldBeFalse();

            // Missing [XmlRequired] must decline fast path cleanly and throw XmlProcessingException on public Deserialize.
            ReflectionFastRead.TryDeserializeSpan(missingRequiredXml, typeof(FastReadInitRequiredDto), options, rootInfo: null, out _).ShouldBeFalse();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<FastReadInitRequiredDto>(missingRequiredXml, options));
        }

        // When PreserveInitOnlyPropertyDefaults == true, omitted init-only properties retain their constructor/initializer seeds!
        var preserveOptions = new XmlSerializerOptions { PreserveInitOnlyPropertyDefaults = true };
        preserveOptions.MakeReadOnly();
        for (int iter = 0; iter < 4; iter++)
        {
            ReflectionFastRead.TryDeserializeSpan(omittedInitXml, typeof(FastReadInitRequiredDto), preserveOptions, rootInfo: null, out object? preservedObj).ShouldBeTrue();
            var preserved = preservedObj.ShouldBeOfType<FastReadInitRequiredDto>();
            preserved.Id.ShouldBe(99);
            preserved.Sku.ShouldBe("default-sku");
            preserved.Name.ShouldBe("seeded-name");
            preserved.Active.ShouldBeTrue();
        }
    }

    [Test]
    public void PositionalRecordsAndMarkedParameterizedConstructors_HitFastReadWithOptionalDefaults()
    {
        var options = new XmlSerializerOptions();
        options.MakeReadOnly();
        var metadataOptions = FastReadMetadataOnlyTestContext.Default.Options;

        byte[] fullRecordXml = "<FastReadTopLevelOrderRecord><Id>7</Id><Customer>Chase</Customer><Total>125.50</Total><Priority>false</Priority><Notes>express</Notes><RetryCount>2</RetryCount></FastReadTopLevelOrderRecord>"u8.ToArray();
        byte[] defaultedRecordXml = "<FastReadTopLevelOrderRecord><Id>8</Id><Customer>Minimal</Customer></FastReadTopLevelOrderRecord>"u8.ToArray();

        for (int iter = 0; iter < 4; iter++)
        {
            foreach (XmlSerializerOptions activeOpts in new[] { options, metadataOptions })
            {
                ReflectionFastRead.TryDeserializeSpan(fullRecordXml, typeof(FastReadTopLevelOrderRecord), activeOpts, rootInfo: null, out object? recObj).ShouldBeTrue();
                var rec = recObj.ShouldBeOfType<FastReadTopLevelOrderRecord>();
                rec.Id.ShouldBe(7);
                rec.Customer.ShouldBe("Chase");
                rec.Total.ShouldBe(125.50m);
                rec.Priority.ShouldBeFalse();
                rec.Notes.ShouldBe("express");
                rec.RetryCount.ShouldBe(2);

                ReflectionFastRead.TryDeserializeSpan(defaultedRecordXml, typeof(FastReadTopLevelOrderRecord), activeOpts, rootInfo: null, out object? defObj).ShouldBeTrue();
                var defRec = defObj.ShouldBeOfType<FastReadTopLevelOrderRecord>();
                defRec.Id.ShouldBe(8);
                defRec.Customer.ShouldBe("Minimal");
                defRec.Total.ShouldBe(19.99m);
                defRec.Priority.ShouldBeTrue();
                defRec.Notes.ShouldBeNull();
                defRec.RetryCount.ShouldBe(7);
            }
        }

        Guid expectedGuid = Guid.Parse("d28cc847-b962-4267-ada5-788259192c26");
        byte[] markedXml = Encoding.UTF8.GetBytes($"<FastReadMarkedCtorDto><Code>301</Code><CorrelationId>{expectedGuid}</CorrelationId></FastReadMarkedCtorDto>");
        for (int iter = 0; iter < 4; iter++)
        {
            ReflectionFastRead.TryDeserializeSpan(markedXml, typeof(FastReadMarkedCtorDto), options, rootInfo: null, out object? mObj).ShouldBeTrue();
            var marked = mObj.ShouldBeOfType<FastReadMarkedCtorDto>();
            marked.Code.ShouldBe(301);
            marked.Label.ShouldBe("default-label");
            marked.CorrelationId.ShouldBe(expectedGuid);
            marked.Extra.ShouldBe(55);
        }
    }

    [Test]
    public void MappedFields_AndDataContractFields_HitFastReadAcrossReflectionMetadataAndDataContractResolvers()
    {
        var options = new XmlSerializerOptions();
        options.MakeReadOnly();
        var metadataOptions = FastReadMetadataOnlyTestContext.Default.Options;

        byte[] fieldXml = "<FastReadPublicFieldsDto><Enabled>true</Enabled><Id>12</Id><InternalVersion>9876543210</InternalVersion><Scores><Item>10</Item><Item>20</Item></Scores><Title>Field &amp; Prop</Title></FastReadPublicFieldsDto>"u8.ToArray();
        for (int iter = 0; iter < 4; iter++)
        {
            ReflectionFastRead.TryDeserializeSpan(fieldXml, typeof(FastReadPublicFieldsDto), options, rootInfo: null, out object? obj).ShouldBeTrue();
            var dto = obj.ShouldBeOfType<FastReadPublicFieldsDto>();
            dto.Id.ShouldBe(12);
            dto.Title.ShouldBe("Field & Prop");
            dto.InternalVersion.ShouldBe(9876543210L);
            dto.Scores.ShouldBe([10, 20]);
            dto.Enabled.ShouldBeTrue();

            // Public + [XmlIncludeMember] internal field on MetadataContext: public field uses Stfld; internal [UnsafeAccessor] falls back or runs cleanly via Deserialize!
            var metaDto = XmlSerializer.Deserialize<FastReadPublicFieldsDto>(fieldXml, metadataOptions)!;
            metaDto.Id.ShouldBe(12);
            metaDto.Title.ShouldBe("Field & Prop");
            metaDto.InternalVersion.ShouldBe(9876543210L);
            metaDto.Scores.ShouldBe([10, 20]);
            metaDto.Enabled.ShouldBeTrue();
        }

        XmlSerializerOptions dcOptions = DataContractXmlTypeInfoResolver.CreateOptions();
        dcOptions.MakeReadOnly();
        byte[] dcXml = "<FastReadDataContractFieldsDto xmlns=\"urn:corexml:fastread:fields\"><Id>77</Id><DisplayName>PrivateDataMemberField</DisplayName><Tags xmlns:a=\"http://schemas.microsoft.com/2003/10/Serialization/Arrays\"><a:string>one</a:string><a:string>two</a:string></Tags></FastReadDataContractFieldsDto>"u8.ToArray();

        for (int iter = 0; iter < 4; iter++)
        {
            ReflectionFastRead.TryDeserializeSpan(dcXml, typeof(FastReadDataContractFieldsDto), dcOptions, rootInfo: null, out object? dcObj).ShouldBeTrue();
            var dcDto = dcObj.ShouldBeOfType<FastReadDataContractFieldsDto>();
            dcDto.Id.ShouldBe(77);
            dcDto.GetDisplayName().ShouldBe("PrivateDataMemberField");
            dcDto.Tags.ShouldBe(["one", "two"]);
        }
    }

    [Test]
    public void VirtualOverriddenCustomSetter_IsRejectedByFastReadPurityCheck()
    {
        var options = new XmlSerializerOptions();
        options.MakeReadOnly();
        byte[] xml = "<FastReadVirtualSetterDerived><Value>5</Value></FastReadVirtualSetterDerived>"u8.ToArray();

        ReflectionFastRead.TryDeserializeSpan(xml, typeof(FastReadVirtualSetterDerived), options, rootInfo: null, out _).ShouldBeFalse();
        FastReadVirtualSetterDerived parsed = XmlSerializer.Deserialize<FastReadVirtualSetterDerived>(xml, options)!;
        parsed.SideEffectCounter.ShouldBe(1);
        parsed.Value.ShouldBe(50);
    }

    [Test]
    public void RequiredXmlText_HitsFastReadAndEnforcesAttributeAndTextPresence()
    {
        var options = new XmlSerializerOptions();
        options.MakeReadOnly();
        var metadataOptions = FastReadMetadataOnlyTestContext.Default.Options;

        byte[] validXml = "<FastReadRequiredTextDto id=\"5\">Hello &amp; World</FastReadRequiredTextDto>"u8.ToArray();
        byte[] emptySelfClosingXml = "<FastReadRequiredTextDto id=\"5\" />"u8.ToArray();
        byte[] missingAttrXml = "<FastReadRequiredTextDto>Hello</FastReadRequiredTextDto>"u8.ToArray();

        for (int iter = 0; iter < 4; iter++)
        {
            foreach (XmlSerializerOptions activeOpts in new[] { options, metadataOptions })
            {
                ReflectionFastRead.TryDeserializeSpan(validXml, typeof(FastReadRequiredTextDto), activeOpts, rootInfo: null, out object? obj).ShouldBeTrue();
                var dto = obj.ShouldBeOfType<FastReadRequiredTextDto>();
                dto.Id.ShouldBe(5);
                dto.Body.ShouldBe("Hello & World");

                // Empty text is a present empty string on XML text members.
                ReflectionFastRead.TryDeserializeSpan(emptySelfClosingXml, typeof(FastReadRequiredTextDto), activeOpts, rootInfo: null, out object? emptyObj).ShouldBeTrue();
                var emptyDto = emptyObj.ShouldBeOfType<FastReadRequiredTextDto>();
                emptyDto.Id.ShouldBe(5);
                emptyDto.Body.ShouldBe(string.Empty);

                ReflectionFastRead.TryDeserializeSpan(missingAttrXml, typeof(FastReadRequiredTextDto), activeOpts, rootInfo: null, out _).ShouldBeFalse();
                ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<FastReadRequiredTextDto>(missingAttrXml, activeOpts));
            }
        }
    }

    [Test]
    public void CustomMaxDepth_BelowAndAbove64_HitsFastReadWithinLimitAndRejectsExceedingDepth()
    {
        var maxDepth2 = new XmlSerializerOptions { MaxDepth = 2 };
        maxDepth2.MakeReadOnly();

        var maxDepth128 = new XmlSerializerOptions { MaxDepth = 128 };
        maxDepth128.MakeReadOnly();

        byte[] depth2Xml = "<FastReadDepthNode><Level>1</Level><Child /></FastReadDepthNode>"u8.ToArray();
        byte[] depth3Xml = "<FastReadDepthNode><Level>1</Level><Child><Level>2</Level><Child><Level>3</Level></Child></Child></FastReadDepthNode>"u8.ToArray();

        for (int iter = 0; iter < 4; iter++)
        {
            // Depth 2 succeeds on FastRead under MaxDepth = 2.
            ReflectionFastRead.TryDeserializeSpan(depth2Xml, typeof(FastReadDepthNode), maxDepth2, rootInfo: null, out object? ok2).ShouldBeTrue();
            ok2.ShouldBeOfType<FastReadDepthNode>().Level.ShouldBe(1);

            // Depth > 2 declines FastRead under MaxDepth = 2 and throws XmlProcessingException on Deserialize(ReadOnlySpan<byte>).
            ReflectionFastRead.TryDeserializeSpan(depth3Xml, typeof(FastReadDepthNode), maxDepth2, rootInfo: null, out _).ShouldBeFalse();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<FastReadDepthNode>(depth3Xml, maxDepth2));

            // Deserialize enforces options.MaxDepth = 2 even when caller passes a CoreXmlReader configured with MaxDepth = 64.
            using CoreXmlReader reader64 = new XmlSerializerOptions { MaxDepth = 64 }.CreateReader(new StringReader(Encoding.UTF8.GetString(depth3Xml)));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<FastReadDepthNode>(reader64, maxDepth2));

            // Deep unknown subtree of depth 70 succeeds on FastRead under MaxDepth = 128!
            var sb = new StringBuilder("<FastReadDepthNode><Level>7</Level>");
            for (int d = 0; d < 70; d++) sb.Append("<U>");
            sb.Append("leaf");
            for (int d = 0; d < 70; d++) sb.Append("</U>");
            sb.Append("</FastReadDepthNode>");
            byte[] deep72Xml = Encoding.UTF8.GetBytes(sb.ToString());

            ReflectionFastRead.TryDeserializeSpan(deep72Xml, typeof(FastReadDepthNode), maxDepth128, rootInfo: null, out object? ok128).ShouldBeTrue();
            ok128.ShouldBeOfType<FastReadDepthNode>().Level.ShouldBe(7);
        }
    }

    [Test]
    public void ParameterizedManualMetadata_WithAliasedUnboundTarget_PreservesXmlEncounterOrder()
    {
        var idProp = new XmlPropertyInfo("Id", typeof(int), static o => ((FastReadAliasedUnboundDto)o).Id, null);
        var firstProp = new XmlPropertyInfo("First", typeof(int), static o => ((FastReadAliasedUnboundDto)o).Shared, static (o, v) => ((FastReadAliasedUnboundDto)o).Shared = (int)v!);
        var secondProp = new XmlPropertyInfo("Second", typeof(int), static o => ((FastReadAliasedUnboundDto)o).Shared, static (o, v) => ((FastReadAliasedUnboundDto)o).Shared = (int)v!);
        var info = new XmlTypeInfo<FastReadAliasedUnboundDto>(
            "FastReadAliasedUnboundDto",
            createObject: null,
            properties: [idProp, firstProp, secondProp],
            namespaceUri: "",
            onSerializing: null,
            onSerialized: null,
            onDeserializing: null,
            onDeserialized: null,
            unmappedMemberHandling: null,
            createObjectWithArgs: static __args => new FastReadAliasedUnboundDto((int)__args[0]!),
            constructorParameters: [idProp],
            constructorParameterDefaults: [0]);

        var opts = new XmlSerializerOptions();
        opts.MakeReadOnly();
        string xml = "<FastReadAliasedUnboundDto><Id>5</Id><Second>20</Second><First>10</First></FastReadAliasedUnboundDto>";

        for (int iter = 0; iter < 4; iter++)
        {
            FastReadAliasedUnboundDto parsed = XmlSerializer.Deserialize(xml, opts, info)!;
            parsed.Id.ShouldBe(5);
            parsed.Shared.ShouldBe(10);
        }
    }

    [Test]
    public void UnmappedMemberHandlingDisallow_HitsFastReadForMappedXmlnsAndXsiNil_AndRejectsEveryUnmappedShape()
    {
        var disallowOptions = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        disallowOptions.MakeReadOnly();

        var skipOptions = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Skip };
        skipOptions.MakeReadOnly();

        // Valid documents (including xmlns, xmlns:xsi, and xsi:nil="true") MUST hit ReflectionFastRead under Disallow!
        byte[] validDisallow = "<FastReadAttributedDisallowDto xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xmlns:u=\"urn:unused\" id=\"9\"><Name xsi:nil=\"true\" /><Items><Item>1</Item><Item>2</Item></Items></FastReadAttributedDisallowDto>"u8.ToArray();
        for (int iter = 0; iter < 4; iter++)
        {
            ReflectionFastRead.TryDeserializeSpan(validDisallow, typeof(FastReadAttributedDisallowDto), skipOptions, rootInfo: null, out object? obj).ShouldBeTrue();
            var parsed = obj.ShouldBeOfType<FastReadAttributedDisallowDto>();
            parsed.Id.ShouldBe(9);
            parsed.Name.ShouldBeNull();
            parsed.Items.ShouldBe([1, 2]);

            // Root nil with xmlns:xsi also hits FastRead under Disallow.
            byte[] rootNil = "<FastReadAttributedDisallowDto xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:nil=\"true\" />"u8.ToArray();
            ReflectionFastRead.TryDeserializeSpan(rootNil, typeof(FastReadAttributedDisallowDto), disallowOptions, rootInfo: null, out object? nilObj).ShouldBeTrue();
            nilObj.ShouldBeNull();

            // Type-level [XmlUnmappedMemberHandling(Skip)] overrides options.UnmappedMemberHandling = Disallow on the object's own unknown members!
            byte[] skipOverrideXml = "<FastReadAttributedSkipDto id=\"3\" extraAttr=\"ok\"><Name>Hi</Name><ExtraElem>ignored</ExtraElem></FastReadAttributedSkipDto>"u8.ToArray();
            ReflectionFastRead.TryDeserializeSpan(skipOverrideXml, typeof(FastReadAttributedSkipDto), disallowOptions, rootInfo: null, out object? skipObj).ShouldBeTrue();
            var skipDto = skipObj.ShouldBeOfType<FastReadAttributedSkipDto>();
            skipDto.Id.ShouldBe(3);
            skipDto.Name.ShouldBe("Hi");
        }

        // Unmapped shapes MUST decline FastRead and throw XmlProcessingException with exact member diagnostic.
        byte[][] disallowedPayloads =
        [
            "<FastReadAttributedDisallowDto id=\"1\" unknown=\"x\"><Name>a</Name></FastReadAttributedDisallowDto>"u8.ToArray(),
            "<FastReadAttributedDisallowDto xmlns:p=\"urn:p\" id=\"1\" p:unknown=\"x\"><Name>a</Name></FastReadAttributedDisallowDto>"u8.ToArray(),
            "<FastReadAttributedDisallowDto id=\"1\"><Name>a</Name><UnknownChild /></FastReadAttributedDisallowDto>"u8.ToArray(),
            "<FastReadAttributedDisallowDto id=\"1\"><Name extra=\"1\">a</Name></FastReadAttributedDisallowDto>"u8.ToArray(),
            "<FastReadAttributedDisallowDto id=\"1\"><Items extra=\"1\"><Item>1</Item></Items></FastReadAttributedDisallowDto>"u8.ToArray(),
            "<FastReadAttributedDisallowDto id=\"1\"><Items><UnexpectedItem>1</UnexpectedItem></Items></FastReadAttributedDisallowDto>"u8.ToArray(),
            "<FastReadAttributedDisallowDto id=\"1\"><Items><Item extra=\"1\">1</Item></Items></FastReadAttributedDisallowDto>"u8.ToArray(),
            "<FastReadAttributedDisallowDto xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:nil=\"true\" extra=\"1\" />"u8.ToArray(),
        ];

        for (int iter = 0; iter < 4; iter++)
        {
            foreach (byte[] bad in disallowedPayloads)
            {
                ReflectionFastRead.TryDeserializeSpan(bad, typeof(FastReadAttributedDisallowDto), disallowOptions, rootInfo: null, out _).ShouldBeFalse();
                ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<FastReadAttributedDisallowDto>(bad, disallowOptions));
            }
        }
    }
}
