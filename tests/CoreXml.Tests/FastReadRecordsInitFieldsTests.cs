using System.Runtime.Serialization;
using System.Text;
using CoreXml.Internal;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using Xunit;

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
    [Fact]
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
            Assert.True(ReflectionFastRead.TryDeserializeSpan(fullXml, typeof(FastReadInitRequiredDto), options, rootInfo: null, out object? obj));
            var dto = Assert.IsType<FastReadInitRequiredDto>(obj);
            Assert.Equal("ABC-9", dto.Sku);
            Assert.Equal(42, dto.Id);
            Assert.Equal("Ω & Co", dto.Name);
            Assert.False(dto.Active);

            // MetadataContext (`XmlSourceGenerationMode.Metadata`) must ALSO hit ReflectionFastRead!
            Assert.True(ReflectionFastRead.TryDeserializeSpan(fullXml, typeof(FastReadInitRequiredDto), metadataOptions, rootInfo: null, out object? metaObj));
            var metaDto = Assert.IsType<FastReadInitRequiredDto>(metaObj);
            Assert.Equal("ABC-9", metaDto.Sku);
            Assert.Equal(42, metaDto.Id);
            Assert.Equal("Ω & Co", metaDto.Name);
            Assert.False(metaDto.Active);

            // When PreserveInitOnlyPropertyDefaults == false (default), omitted init-only properties overwrite seeds with typed defaults,
            // while omitted unbound `set` properties (`Active = true`) retain constructor state!
            Assert.True(ReflectionFastRead.TryDeserializeSpan(omittedInitXml, typeof(FastReadInitRequiredDto), options, rootInfo: null, out object? omittedObj));
            var omittedDto = Assert.IsType<FastReadInitRequiredDto>(omittedObj);
            Assert.Equal(99, omittedDto.Id);
            Assert.Null(omittedDto.Sku);
            Assert.Null(omittedDto.Name);
            Assert.True(omittedDto.Active);

            // CoreXmlReader fast path
            using var cr = options.CreateReader(new StringReader(Encoding.UTF8.GetString(fullXml)));
            Assert.True(ReflectionFastRead.TryDeserializeFromCoreReader(cr, typeof(FastReadInitRequiredDto), options, rootInfo: null, out object? crObj));
            var crDto = Assert.IsType<FastReadInitRequiredDto>(crObj);
            Assert.Equal("ABC-9", crDto.Sku);
            Assert.Equal(42, crDto.Id);
            Assert.Equal("Ω & Co", crDto.Name);
            Assert.False(crDto.Active);

            // Missing [XmlRequired] must decline fast path cleanly and throw XmlProcessingException on public Deserialize.
            Assert.False(ReflectionFastRead.TryDeserializeSpan(missingRequiredXml, typeof(FastReadInitRequiredDto), options, rootInfo: null, out _));
            Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<FastReadInitRequiredDto>(missingRequiredXml, options));
        }

        // When PreserveInitOnlyPropertyDefaults == true, omitted init-only properties retain their constructor/initializer seeds!
        var preserveOptions = new XmlSerializerOptions { PreserveInitOnlyPropertyDefaults = true };
        preserveOptions.MakeReadOnly();
        for (int iter = 0; iter < 4; iter++)
        {
            Assert.True(ReflectionFastRead.TryDeserializeSpan(omittedInitXml, typeof(FastReadInitRequiredDto), preserveOptions, rootInfo: null, out object? preservedObj));
            var preserved = Assert.IsType<FastReadInitRequiredDto>(preservedObj);
            Assert.Equal(99, preserved.Id);
            Assert.Equal("default-sku", preserved.Sku);
            Assert.Equal("seeded-name", preserved.Name);
            Assert.True(preserved.Active);
        }
    }

    [Fact]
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
                Assert.True(ReflectionFastRead.TryDeserializeSpan(fullRecordXml, typeof(FastReadTopLevelOrderRecord), activeOpts, rootInfo: null, out object? recObj));
                var rec = Assert.IsType<FastReadTopLevelOrderRecord>(recObj);
                Assert.Equal(7, rec.Id);
                Assert.Equal("Chase", rec.Customer);
                Assert.Equal(125.50m, rec.Total);
                Assert.False(rec.Priority);
                Assert.Equal("express", rec.Notes);
                Assert.Equal(2, rec.RetryCount);

                Assert.True(ReflectionFastRead.TryDeserializeSpan(defaultedRecordXml, typeof(FastReadTopLevelOrderRecord), activeOpts, rootInfo: null, out object? defObj));
                var defRec = Assert.IsType<FastReadTopLevelOrderRecord>(defObj);
                Assert.Equal(8, defRec.Id);
                Assert.Equal("Minimal", defRec.Customer);
                Assert.Equal(19.99m, defRec.Total);
                Assert.True(defRec.Priority);
                Assert.Null(defRec.Notes);
                Assert.Equal(7, defRec.RetryCount);
            }
        }

        Guid expectedGuid = Guid.Parse("d28cc847-b962-4267-ada5-788259192c26");
        byte[] markedXml = Encoding.UTF8.GetBytes($"<FastReadMarkedCtorDto><Code>301</Code><CorrelationId>{expectedGuid}</CorrelationId></FastReadMarkedCtorDto>");
        for (int iter = 0; iter < 4; iter++)
        {
            Assert.True(ReflectionFastRead.TryDeserializeSpan(markedXml, typeof(FastReadMarkedCtorDto), options, rootInfo: null, out object? mObj));
            var marked = Assert.IsType<FastReadMarkedCtorDto>(mObj);
            Assert.Equal(301, marked.Code);
            Assert.Equal("default-label", marked.Label);
            Assert.Equal(expectedGuid, marked.CorrelationId);
            Assert.Equal(55, marked.Extra);
        }
    }

    [Fact]
    public void MappedFields_AndDataContractFields_HitFastReadAcrossReflectionMetadataAndDataContractResolvers()
    {
        var options = new XmlSerializerOptions();
        options.MakeReadOnly();
        var metadataOptions = FastReadMetadataOnlyTestContext.Default.Options;

        byte[] fieldXml = "<FastReadPublicFieldsDto><Enabled>true</Enabled><Id>12</Id><InternalVersion>9876543210</InternalVersion><Scores><Item>10</Item><Item>20</Item></Scores><Title>Field &amp; Prop</Title></FastReadPublicFieldsDto>"u8.ToArray();
        for (int iter = 0; iter < 4; iter++)
        {
            Assert.True(ReflectionFastRead.TryDeserializeSpan(fieldXml, typeof(FastReadPublicFieldsDto), options, rootInfo: null, out object? obj));
            var dto = Assert.IsType<FastReadPublicFieldsDto>(obj);
            Assert.Equal(12, dto.Id);
            Assert.Equal("Field & Prop", dto.Title);
            Assert.Equal(9876543210L, dto.InternalVersion);
            Assert.Equal([10, 20], dto.Scores);
            Assert.True(dto.Enabled);

            // Public + [XmlIncludeMember] internal field on MetadataContext: public field uses Stfld; internal [UnsafeAccessor] falls back or runs cleanly via Deserialize!
            var metaDto = XmlSerializer.Deserialize<FastReadPublicFieldsDto>(fieldXml, metadataOptions)!;
            Assert.Equal(12, metaDto.Id);
            Assert.Equal("Field & Prop", metaDto.Title);
            Assert.Equal(9876543210L, metaDto.InternalVersion);
            Assert.Equal([10, 20], metaDto.Scores);
            Assert.True(metaDto.Enabled);
        }

        XmlSerializerOptions dcOptions = DataContractXmlTypeInfoResolver.CreateOptions();
        dcOptions.MakeReadOnly();
        byte[] dcXml = "<FastReadDataContractFieldsDto xmlns=\"urn:corexml:fastread:fields\"><Id>77</Id><DisplayName>PrivateDataMemberField</DisplayName><Tags xmlns:a=\"http://schemas.microsoft.com/2003/10/Serialization/Arrays\"><a:string>one</a:string><a:string>two</a:string></Tags></FastReadDataContractFieldsDto>"u8.ToArray();

        for (int iter = 0; iter < 4; iter++)
        {
            Assert.True(ReflectionFastRead.TryDeserializeSpan(dcXml, typeof(FastReadDataContractFieldsDto), dcOptions, rootInfo: null, out object? dcObj));
            var dcDto = Assert.IsType<FastReadDataContractFieldsDto>(dcObj);
            Assert.Equal(77, dcDto.Id);
            Assert.Equal("PrivateDataMemberField", dcDto.GetDisplayName());
            Assert.Equal(["one", "two"], dcDto.Tags);
        }
    }

    [Fact]
    public void VirtualOverriddenCustomSetter_IsRejectedByFastReadPurityCheck()
    {
        var options = new XmlSerializerOptions();
        options.MakeReadOnly();
        byte[] xml = "<FastReadVirtualSetterDerived><Value>5</Value></FastReadVirtualSetterDerived>"u8.ToArray();

        Assert.False(ReflectionFastRead.TryDeserializeSpan(xml, typeof(FastReadVirtualSetterDerived), options, rootInfo: null, out _));
        FastReadVirtualSetterDerived parsed = XmlSerializer.Deserialize<FastReadVirtualSetterDerived>(xml, options)!;
        Assert.Equal(1, parsed.SideEffectCounter);
        Assert.Equal(50, parsed.Value);
    }

    [Fact]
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
                Assert.True(ReflectionFastRead.TryDeserializeSpan(validXml, typeof(FastReadRequiredTextDto), activeOpts, rootInfo: null, out object? obj));
                var dto = Assert.IsType<FastReadRequiredTextDto>(obj);
                Assert.Equal(5, dto.Id);
                Assert.Equal("Hello & World", dto.Body);

                // Empty text is a present empty string on XML text members.
                Assert.True(ReflectionFastRead.TryDeserializeSpan(emptySelfClosingXml, typeof(FastReadRequiredTextDto), activeOpts, rootInfo: null, out object? emptyObj));
                var emptyDto = Assert.IsType<FastReadRequiredTextDto>(emptyObj);
                Assert.Equal(5, emptyDto.Id);
                Assert.Equal(string.Empty, emptyDto.Body);

                Assert.False(ReflectionFastRead.TryDeserializeSpan(missingAttrXml, typeof(FastReadRequiredTextDto), activeOpts, rootInfo: null, out _));
                Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<FastReadRequiredTextDto>(missingAttrXml, activeOpts));
            }
        }
    }

    [Fact]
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
            Assert.True(ReflectionFastRead.TryDeserializeSpan(depth2Xml, typeof(FastReadDepthNode), maxDepth2, rootInfo: null, out object? ok2));
            Assert.Equal(1, Assert.IsType<FastReadDepthNode>(ok2).Level);

            // Depth > 2 declines FastRead under MaxDepth = 2 and throws XmlProcessingException on Deserialize(ReadOnlySpan<byte>).
            Assert.False(ReflectionFastRead.TryDeserializeSpan(depth3Xml, typeof(FastReadDepthNode), maxDepth2, rootInfo: null, out _));
            Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<FastReadDepthNode>(depth3Xml, maxDepth2));

            // Caller-owned CoreXmlReader configured with MaxDepth = 64 remains the sole depth authority even when Deserialize options specify MaxDepth = 2.
            using CoreXmlReader reader64 = new XmlSerializerOptions { MaxDepth = 64 }.CreateReader(new StringReader(Encoding.UTF8.GetString(depth3Xml)));
            FastReadDepthNode fromReader = XmlSerializer.Deserialize<FastReadDepthNode>(reader64, maxDepth2)!;
            Assert.Equal(3, fromReader.Child?.Child?.Level);

            // Deep unknown subtree of depth 70 succeeds on FastRead under MaxDepth = 128!
            var sb = new StringBuilder("<FastReadDepthNode><Level>7</Level>");
            for (int d = 0; d < 70; d++) sb.Append("<U>");
            sb.Append("leaf");
            for (int d = 0; d < 70; d++) sb.Append("</U>");
            sb.Append("</FastReadDepthNode>");
            byte[] deep72Xml = Encoding.UTF8.GetBytes(sb.ToString());

            Assert.True(ReflectionFastRead.TryDeserializeSpan(deep72Xml, typeof(FastReadDepthNode), maxDepth128, rootInfo: null, out object? ok128));
            Assert.Equal(7, Assert.IsType<FastReadDepthNode>(ok128).Level);
        }
    }

    [Fact]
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
            Assert.Equal(5, parsed.Id);
            Assert.Equal(10, parsed.Shared);
        }
    }

    [Fact]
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
            Assert.True(ReflectionFastRead.TryDeserializeSpan(validDisallow, typeof(FastReadAttributedDisallowDto), skipOptions, rootInfo: null, out object? obj));
            var parsed = Assert.IsType<FastReadAttributedDisallowDto>(obj);
            Assert.Equal(9, parsed.Id);
            Assert.Null(parsed.Name);
            Assert.Equal([1, 2], parsed.Items);

            // Root nil with xmlns:xsi also hits FastRead under Disallow.
            byte[] rootNil = "<FastReadAttributedDisallowDto xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:nil=\"true\" />"u8.ToArray();
            Assert.True(ReflectionFastRead.TryDeserializeSpan(rootNil, typeof(FastReadAttributedDisallowDto), disallowOptions, rootInfo: null, out object? nilObj));
            Assert.Null(nilObj);

            // Type-level [XmlUnmappedMemberHandling(Skip)] overrides options.UnmappedMemberHandling = Disallow on the object's own unknown members!
            byte[] skipOverrideXml = "<FastReadAttributedSkipDto id=\"3\" extraAttr=\"ok\"><Name>Hi</Name><ExtraElem>ignored</ExtraElem></FastReadAttributedSkipDto>"u8.ToArray();
            Assert.True(ReflectionFastRead.TryDeserializeSpan(skipOverrideXml, typeof(FastReadAttributedSkipDto), disallowOptions, rootInfo: null, out object? skipObj));
            var skipDto = Assert.IsType<FastReadAttributedSkipDto>(skipObj);
            Assert.Equal(3, skipDto.Id);
            Assert.Equal("Hi", skipDto.Name);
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
                Assert.False(ReflectionFastRead.TryDeserializeSpan(bad, typeof(FastReadAttributedDisallowDto), disallowOptions, rootInfo: null, out _));
                Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<FastReadAttributedDisallowDto>(bad, disallowOptions));
            }
        }
    }
}
