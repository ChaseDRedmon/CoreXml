using System.Diagnostics.CodeAnalysis;
using System.IO.Pipelines;
using System.Runtime.Serialization;
using System.Text;
using System.Xml;
using System.Xml.Schema;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using IXmlSerializable = System.Xml.Serialization.IXmlSerializable;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class Med2SerializerAndSourceGenTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private const string RefNs = XmlReferenceHandler.ReferenceNamespace;
    private const string DcRefNs = XmlReferenceHandler.DataContractReferenceNamespace;
    private const string DcArraysNs = "http://schemas.microsoft.com/2003/10/Serialization/Arrays";
    private const string DcSystemNs = "http://schemas.datacontract.org/2004/07/System";

    #region Issue #1311: z:Ref / r:ref slot allowlist validation

    [Test]
    public void Issue1311_ReferenceRef_RejectsSmuggledCollectionSubtype_OnConcreteAndInterfaceSlots()
    {
        var options = new XmlSerializerOptions { ReferenceHandler = XmlReferenceHandler.Preserve };

        // Unregistered EvilList : List<int> materialized in an EvilList slot under r:id="1",
        // then smuggled via r:ref="1" into concrete List<int>, IList<int>, and IEnumerable<int> slots.
        string concreteSmuggleXml =
            $"<Med2CollectionSmuggleConcrete xmlns:r='{RefNs}'>" +
            "<Evil r:id='1'><Item>10</Item></Evil>" +
            "<Target r:ref='1'/>" +
            "</Med2CollectionSmuggleConcrete>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            Serializer.Deserialize<Med2CollectionSmuggleConcrete>(concreteSmuggleXml, options));

        string iListSmuggleXml =
            $"<Med2CollectionSmuggleIList xmlns:r='{RefNs}'>" +
            "<Evil r:id='1'><Item>10</Item></Evil>" +
            "<Target r:ref='1'/>" +
            "</Med2CollectionSmuggleIList>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            Serializer.Deserialize<Med2CollectionSmuggleIList>(iListSmuggleXml, options));

        string iEnumerableSmuggleXml =
            $"<Med2CollectionSmuggleIEnumerable xmlns:r='{RefNs}'>" +
            "<Evil r:id='1'><Item>10</Item></Evil>" +
            "<Target r:ref='1'/>" +
            "</Med2CollectionSmuggleIEnumerable>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            Serializer.Deserialize<Med2CollectionSmuggleIEnumerable>(iEnumerableSmuggleXml, options));
    }

    [Test]
    public void Issue1311_ReferenceRef_RejectsSmuggledDictionarySubtype_OnConcreteAndInterfaceSlots()
    {
        var options = new XmlSerializerOptions { ReferenceHandler = XmlReferenceHandler.Preserve };

        string concreteSmuggleXml =
            $"<Med2DictSmuggleConcrete xmlns:r='{RefNs}'>" +
            "<Evil r:id='1'><Entry key='a'>1</Entry></Evil>" +
            "<Target r:ref='1'/>" +
            "</Med2DictSmuggleConcrete>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            Serializer.Deserialize<Med2DictSmuggleConcrete>(concreteSmuggleXml, options));

        string ifaceSmuggleXml =
            $"<Med2DictSmuggleIDict xmlns:r='{RefNs}'>" +
            "<Evil r:id='1'><Entry key='a'>1</Entry></Evil>" +
            "<Target r:ref='1'/>" +
            "</Med2DictSmuggleIDict>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            Serializer.Deserialize<Med2DictSmuggleIDict>(ifaceSmuggleXml, options));

        // DataContract z:Id / z:Ref path as well
        var dcOptions = DataContractXmlTypeInfoResolver.CreateOptions(new XmlDataContractOptions
        {
            PreserveObjectReferences = true,
        });
        string dcSmuggleXml =
            $"<Med2DcDictSmuggle xmlns='http://schemas.datacontract.org/2004/07/CoreXml.Tests' xmlns:z='{DcRefNs}' xmlns:a='{DcArraysNs}'>" +
            "<Evil z:Id='i1'><a:KeyValueOfstringint><a:Key>k</a:Key><a:Value>7</a:Value></a:KeyValueOfstringint></Evil>" +
            "<Target z:Ref='i1'/>" +
            "</Med2DcDictSmuggle>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            Serializer.Deserialize<Med2DcDictSmuggle>(dcSmuggleXml, dcOptions));
    }

    [Test]
    public void Issue1311_ReferenceRef_AllowsStandardCollectionAndDictionaryReferences()
    {
        var options = new XmlSerializerOptions { ReferenceHandler = XmlReferenceHandler.Preserve };
        var sharedList = new List<int> { 1, 2, 3 };
        var sharedArr = new[] { 4, 5 };
        var sharedDict = new Dictionary<string, int>(StringComparer.Ordinal) { ["x"] = 9 };

        var graph = new Med2LegitSharedCollections
        {
            ConcreteList = sharedList,
            SameList = sharedList,
            AsIList = sharedList,
            AsReadOnlyList = sharedList,
            AsEnumerable = sharedList,
            ArraySource = sharedArr,
            ArrayAsIList = sharedArr,
            ConcreteDict = sharedDict,
            AsIDict = sharedDict,
        };

        string xml = Serializer.Serialize(graph, options);
        Med2LegitSharedCollections back = Serializer.Deserialize<Med2LegitSharedCollections>(xml, options)!;
        back.SameList.ShouldBeSameAs(back.ConcreteList);
        back.AsIList.ShouldBeSameAs(back.ConcreteList);
        back.AsReadOnlyList.ShouldBeSameAs(back.ConcreteList);
        back.AsEnumerable.ShouldBeSameAs(back.ConcreteList);
        back.ArrayAsIList.ShouldBeSameAs(back.ArraySource);
        back.AsIDict.ShouldBeSameAs(back.ConcreteDict);
        back.ConcreteList.ShouldBe([1, 2, 3]);
        (back.ArraySource!).ShouldBe([4, 5]);
        back.ConcreteDict!["x"].ShouldBe(9);
    }

    [Test]
    public void Issue1311_ReferenceRef_UnionSlot_RejectsUnregisteredSubtype_AndAllowsRegisteredCase()
    {
        var resolver = new Med2UnionRefResolver();
        var options = new XmlSerializerOptions
        {
            ReferenceHandler = XmlReferenceHandler.Preserve,
            TypeInfoResolver = resolver,
        };

        // Smuggle unregistered Med2EvilUnionSub : Med2UnionBase into the Med2UnionBase union slot via r:ref="1"
        string smuggleXml =
            $"<Med2UnionSmuggleHolder xmlns:r='{RefNs}'>" +
            "<Evil r:id='1'><Secret>pwn</Secret></Evil>" +
            "<Slot r:ref='1'/>" +
            "</Med2UnionSmuggleHolder>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            Serializer.Deserialize<Med2UnionSmuggleHolder>(smuggleXml, options));

        // Registered union case Med2UnionCaseA referenced into Med2UnionBase union slot succeeds
        string validXml =
            $"<Med2UnionValidHolder xmlns:r='{RefNs}'>" +
            "<Direct r:id='1'><Tag>ok</Tag></Direct>" +
            "<Slot r:ref='1'/>" +
            "</Med2UnionValidHolder>";
        Med2UnionValidHolder result = Serializer.Deserialize<Med2UnionValidHolder>(validXml, options)!;
        result.Direct.ShouldNotBeNull();
        result.Slot.ShouldBeSameAs(result.Direct);
        ((Med2UnionCaseA)result.Slot!).Tag.ShouldBe("ok");
    }

    [Test]
    public void Issue1311_ReferenceRef_RejectsCovariantStandardCollectionAndArrayElementSmuggling()
    {
        var options = new XmlSerializerOptions { ReferenceHandler = XmlReferenceHandler.Preserve };

        // List<Evil> into IEnumerable<Base> / IReadOnlyList<Base>
        string listToIEnumXml =
            $"<Med2CovListToIEnumSmuggle xmlns:r='{RefNs}'>" +
            "<Evil r:id='1'><Item><Tag>pwn</Tag></Item></Evil>" +
            "<Target r:ref='1'/>" +
            "</Med2CovListToIEnumSmuggle>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            Serializer.Deserialize<Med2CovListToIEnumSmuggle>(listToIEnumXml, options));

        string listToReadOnlyXml =
            $"<Med2CovListToReadOnlySmuggle xmlns:r='{RefNs}'>" +
            "<Evil r:id='1'><Item><Tag>pwn</Tag></Item></Evil>" +
            "<Target r:ref='1'/>" +
            "</Med2CovListToReadOnlySmuggle>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            Serializer.Deserialize<Med2CovListToReadOnlySmuggle>(listToReadOnlyXml, options));

        // Evil[] into IEnumerable<Base>, IList<Base>, IList<object>
        string arrToIEnumXml =
            $"<Med2CovArrToIEnumSmuggle xmlns:r='{RefNs}'>" +
            "<Evil r:id='1'><Item><Tag>pwn</Tag></Item></Evil>" +
            "<Target r:ref='1'/>" +
            "</Med2CovArrToIEnumSmuggle>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            Serializer.Deserialize<Med2CovArrToIEnumSmuggle>(arrToIEnumXml, options));

        string arrToIListXml =
            $"<Med2CovArrToIListSmuggle xmlns:r='{RefNs}'>" +
            "<Evil r:id='1'><Item><Tag>pwn</Tag></Item></Evil>" +
            "<Target r:ref='1'/>" +
            "</Med2CovArrToIListSmuggle>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            Serializer.Deserialize<Med2CovArrToIListSmuggle>(arrToIListXml, options));

        string arrToObjIListXml =
            $"<Med2CovArrToObjIListSmuggle xmlns:r='{RefNs}'>" +
            "<Evil r:id='1'><Item><Tag>pwn</Tag></Item></Evil>" +
            "<Target r:ref='1'/>" +
            "</Med2CovArrToObjIListSmuggle>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            Serializer.Deserialize<Med2CovArrToObjIListSmuggle>(arrToObjIListXml, options));

        // Legitimate exact element-type & dictionary KeyValuePair<K,V> references still succeed
        var baseList = new List<Med2CovBase> { new() { Name = "b1" } };
        var baseArr = new[] { new Med2CovBase { Name = "b2" } };
        var dict = new Dictionary<string, int>(StringComparer.Ordinal) { ["k"] = 5 };
        var valid = new Med2CovLegitRefs
        {
            BaseList = baseList,
            ListAsIEnum = baseList,
            BaseArray = baseArr,
            ArrayAsIList = baseArr,
            Dict = dict,
            DictAsKvpEnumerable = dict,
            DictAsKvpReadOnlyCollection = dict,
        };
        string validXml = Serializer.Serialize(valid, options);
        Med2CovLegitRefs roundTrip = Serializer.Deserialize<Med2CovLegitRefs>(validXml, options)!;
        roundTrip.ListAsIEnum.ShouldBeSameAs(roundTrip.BaseList);
        roundTrip.ArrayAsIList.ShouldBeSameAs(roundTrip.BaseArray);
        roundTrip.DictAsKvpEnumerable.ShouldBeSameAs(roundTrip.Dict);
        roundTrip.DictAsKvpReadOnlyCollection.ShouldBeSameAs(roundTrip.Dict);
    }

    #endregion

    #region Issue #1312: Duplicate singleton / key rejection in DataContract converters

    [Test]
    public void Issue1312_DataContractDateTimeOffset_RejectsDuplicateDateTimeOrOffsetMinutes()
    {
        var dcOptions = DataContractXmlTypeInfoResolver.CreateOptions();

        string validXml =
            $"<DateTimeOffset xmlns='{DcSystemNs}'>" +
            "<DateTime>2026-06-01T12:00:00Z</DateTime>" +
            "<OffsetMinutes>120</OffsetMinutes>" +
            "</DateTimeOffset>";
        DateTimeOffset dto = Serializer.Deserialize<DateTimeOffset>(validXml, dcOptions);
        dto.Offset.ShouldBe(TimeSpan.FromMinutes(120));
        dto.Year.ShouldBe(2026);

        string dupDateTimeXml =
            $"<DateTimeOffset xmlns='{DcSystemNs}'>" +
            "<DateTime>2026-06-01T12:00:00Z</DateTime>" +
            "<DateTime>2026-06-02T12:00:00Z</DateTime>" +
            "<OffsetMinutes>0</OffsetMinutes>" +
            "</DateTimeOffset>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            Serializer.Deserialize<DateTimeOffset>(dupDateTimeXml, dcOptions));

        string dupOffsetXml =
            $"<DateTimeOffset xmlns='{DcSystemNs}'>" +
            "<DateTime>2026-06-01T12:00:00Z</DateTime>" +
            "<OffsetMinutes>60</OffsetMinutes>" +
            "<OffsetMinutes>120</OffsetMinutes>" +
            "</DateTimeOffset>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            Serializer.Deserialize<DateTimeOffset>(dupOffsetXml, dcOptions));
    }

    [Test]
    public void Issue1312_DataContractDictionary_RejectsDuplicateEntryElementsAndDuplicateKeys_ReflectionAndSourceGen()
    {
        var dcOptions = DataContractXmlTypeInfoResolver.CreateOptions();
        var sgContext = Med2DataContractContext.Default;

        string dupKeyElemXml =
            $"<Med2DcDictHolder xmlns='http://schemas.datacontract.org/2004/07/CoreXml.Tests' xmlns:a='{DcArraysNs}'>" +
            "<Map><a:KeyValueOfstringint><a:Key>a</a:Key><a:Key>b</a:Key><a:Value>1</a:Value></a:KeyValueOfstringint></Map>" +
            "</Med2DcDictHolder>";
        string dupValElemXml =
            $"<Med2DcDictHolder xmlns='http://schemas.datacontract.org/2004/07/CoreXml.Tests' xmlns:a='{DcArraysNs}'>" +
            "<Map><a:KeyValueOfstringint><a:Key>a</a:Key><a:Value>1</a:Value><a:Value>2</a:Value></a:KeyValueOfstringint></Map>" +
            "</Med2DcDictHolder>";
        string dupDictKeyXml =
            $"<Med2DcDictHolder xmlns='http://schemas.datacontract.org/2004/07/CoreXml.Tests' xmlns:a='{DcArraysNs}'>" +
            "<Map>" +
            "<a:KeyValueOfstringint><a:Key>dup</a:Key><a:Value>1</a:Value></a:KeyValueOfstringint>" +
            "<a:KeyValueOfstringint><a:Key>dup</a:Key><a:Value>2</a:Value></a:KeyValueOfstringint>" +
            "</Map>" +
            "</Med2DcDictHolder>";
        string validXml =
            $"<Med2DcDictHolder xmlns='http://schemas.datacontract.org/2004/07/CoreXml.Tests' xmlns:a='{DcArraysNs}'>" +
            "<Map>" +
            "<a:KeyValueOfstringint><a:Key>one</a:Key><a:Value>1</a:Value></a:KeyValueOfstringint>" +
            "<a:KeyValueOfstringint><a:Key>two</a:Key><a:Value>2</a:Value></a:KeyValueOfstringint>" +
            "</Map>" +
            "</Med2DcDictHolder>";

        // Reflection DataContract
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Med2DcDictHolder>(dupKeyElemXml, dcOptions));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Med2DcDictHolder>(dupValElemXml, dcOptions));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Med2DcDictHolder>(dupDictKeyXml, dcOptions));
        Med2DcDictHolder reflOk = Serializer.Deserialize<Med2DcDictHolder>(validXml, dcOptions)!;
        reflOk.Map!.Count.ShouldBe(2);
        reflOk.Map["one"].ShouldBe(1);
        reflOk.Map["two"].ShouldBe(2);

        // SourceGen DataContract
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Med2DcDictHolder>(dupKeyElemXml, sgContext));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Med2DcDictHolder>(dupValElemXml, sgContext));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Med2DcDictHolder>(dupDictKeyXml, sgContext));
        Med2DcDictHolder sgOk = Serializer.Deserialize<Med2DcDictHolder>(validXml, sgContext)!;
        sgOk.Map!.Count.ShouldBe(2);
        sgOk.Map["one"].ShouldBe(1);
        sgOk.Map["two"].ShouldBe(2);
    }

    [Test]
    public void Issue1312_DataContractDictionaryConverter_RejectsDuplicateKeyOnCustomDictionaryWrapper()
    {
        var opts = DataContractXmlTypeInfoResolver.CreateOptions();
        opts.Converters.Add(new DataContractDictionaryConverter<Med2CustomDictWrapper, string, int>(
            "KeyValueOfstringint", "Key", "Value", DcArraysNs,
            static () => new Med2CustomDictWrapper(),
            static (d, k, v) => d.Entries.Add(new KeyValuePair<string, int>(k, v))));

        const string Ns = "http://schemas.datacontract.org/2004/07/CoreXml.Tests";
        string dupXml =
            $"<Med2CustomDictHost xmlns='{Ns}' xmlns:a='{DcArraysNs}'>" +
            "<Map>" +
            "<a:KeyValueOfstringint><a:Key>k</a:Key><a:Value>1</a:Value></a:KeyValueOfstringint>" +
            "<a:KeyValueOfstringint><a:Key>k</a:Key><a:Value>2</a:Value></a:KeyValueOfstringint>" +
            "</Map>" +
            "</Med2CustomDictHost>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Med2CustomDictHost>(dupXml, opts));

        string okXml =
            $"<Med2CustomDictHost xmlns='{Ns}' xmlns:a='{DcArraysNs}'>" +
            "<Map>" +
            "<a:KeyValueOfstringint><a:Key>k1</a:Key><a:Value>1</a:Value></a:KeyValueOfstringint>" +
            "<a:KeyValueOfstringint><a:Key>k2</a:Key><a:Value>2</a:Value></a:KeyValueOfstringint>" +
            "</Map>" +
            "</Med2CustomDictHost>";
        Med2CustomDictHost ok = Serializer.Deserialize<Med2CustomDictHost>(okXml, opts)!;
        ok.Map!.Entries.Count.ShouldBe(2);
    }

    #endregion

    #region Issue #1313: Closed-generic RespectNullableAnnotations & DataContract required/NRT

    [Test]
    public void Issue1313_ClosedGenericTypes_EnforceRespectNullableAnnotations_ReflectionAndSourceGen()
    {
        var reflOpts = new XmlSerializerOptions { RespectNullableAnnotations = true };
        XmlSerializerContext[] contexts =
        [
            Med2NullableContext.Default,
            Med2NullableMetadataContext.Default,
        ];

        // 1. Med2Box<string>: non-generic-parameter `string Label` must be enforced non-null.
        string nilBoxLabel = $"<Med2Box xmlns:xsi='{Xsi}'><Value>ok</Value><Label xsi:nil='true'/></Med2Box>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Med2Box<string>>(nilBoxLabel, reflOpts));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Serialize(new Med2Box<string> { Value = "ok", Label = null! }, reflOpts));
        foreach (XmlSerializerContext ctx in contexts)
        {
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Med2Box<string>>(nilBoxLabel, ctx));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Serialize(new Med2Box<string> { Value = "ok", Label = null! }, ctx));
        }

        // 2. Med2NotNullBox<string> (where T : notnull): T Value must be enforced non-null.
        string nilNotNullValue = $"<Med2NotNullBox xmlns:xsi='{Xsi}'><Value xsi:nil='true'/></Med2NotNullBox>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Med2NotNullBox<string>>(nilNotNullValue, reflOpts));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Serialize(new Med2NotNullBox<string> { Value = null! }, reflOpts));
        foreach (XmlSerializerContext ctx in contexts)
        {
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Med2NotNullBox<string>>(nilNotNullValue, ctx));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Serialize(new Med2NotNullBox<string> { Value = null! }, ctx));
        }

        // 3. Med2StringBox : Med2Box<string> -> Value is non-null; Med2NullableStringBox : Med2Box<string?> -> Value is nullable.
        string nilStringBoxValue = $"<Med2StringBox xmlns:xsi='{Xsi}'><Value xsi:nil='true'/><Label>ok</Label></Med2StringBox>";
        string nilNullableBoxValue = $"<Med2NullableStringBox xmlns:xsi='{Xsi}'><Value xsi:nil='true'/><Label>ok</Label></Med2NullableStringBox>";
        string nilNullableBoxLabel = $"<Med2NullableStringBox xmlns:xsi='{Xsi}'><Value>ok</Value><Label xsi:nil='true'/></Med2NullableStringBox>";

        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Med2StringBox>(nilStringBoxValue, reflOpts));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Serialize(new Med2StringBox { Value = null!, Label = "ok" }, reflOpts));
        Serializer.Deserialize<Med2NullableStringBox>(nilNullableBoxValue, reflOpts)!.Value.ShouldBeNull();
        Serializer.Serialize(new Med2NullableStringBox { Value = null, Label = "ok" }, reflOpts).ShouldContain("xsi:nil=\"true\"",Shouldly.Case.Sensitive);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Med2NullableStringBox>(nilNullableBoxLabel, reflOpts));

        foreach (XmlSerializerContext ctx in contexts)
        {
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Med2StringBox>(nilStringBoxValue, ctx));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Serialize(new Med2StringBox { Value = null!, Label = "ok" }, ctx));
            Serializer.Deserialize<Med2NullableStringBox>(nilNullableBoxValue, ctx)!.Value.ShouldBeNull();
            Serializer.Serialize(new Med2NullableStringBox { Value = null, Label = "ok" }, ctx).ShouldContain("xsi:nil=\"true\"",Shouldly.Case.Sensitive);
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Med2NullableStringBox>(nilNullableBoxLabel, ctx));
        }

        // 4. [DisallowNull] on closed generic base: readable as null, rejected on write/set.
        string nilDisallow = $"<Med2DisallowDerived xmlns:xsi='{Xsi}'><Data xsi:nil='true'/></Med2DisallowDerived>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Med2DisallowDerived>(nilDisallow, reflOpts));
        Serializer.Serialize(new Med2DisallowDerived(), reflOpts).ShouldContain("xsi:nil=\"true\"",Shouldly.Case.Sensitive);
        foreach (XmlSerializerContext ctx in contexts)
        {
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Med2DisallowDerived>(nilDisallow, ctx));
            Serializer.Serialize(new Med2DisallowDerived(), ctx).ShouldContain("xsi:nil=\"true\"",Shouldly.Case.Sensitive);
        }
    }

    [Test]
    public void Issue1313_DataContract_EnforcesCSharpRequiredMembers_ReflectionAndSourceGen()
    {
        var dcOptions = DataContractXmlTypeInfoResolver.CreateOptions();
        XmlSerializerContext[] contexts =
        [
            Med2DataContractContext.Default,
            Med2DataContractMetadataContext.Default,
        ];

        const string Ns = "http://schemas.datacontract.org/2004/07/CoreXml.Tests";
        string validXml = $"<Med2DcRequiredModel xmlns='{Ns}'><Code>ABC</Code><Count>42</Count><Tag>T1</Tag></Med2DcRequiredModel>";
        string missingCode = $"<Med2DcRequiredModel xmlns='{Ns}'><Count>42</Count><Tag>T1</Tag></Med2DcRequiredModel>";
        string missingCount = $"<Med2DcRequiredModel xmlns='{Ns}'><Code>ABC</Code><Tag>T1</Tag></Med2DcRequiredModel>";
        string missingField = $"<Med2DcRequiredModel xmlns='{Ns}'><Code>ABC</Code><Count>42</Count></Med2DcRequiredModel>";

        // Reflection DataContract
        Med2DcRequiredModel reflOk = Serializer.Deserialize<Med2DcRequiredModel>(validXml, dcOptions)!;
        ((reflOk.Code, reflOk.Count, reflOk.Tag)).ShouldBe(("ABC", 42, "T1"));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Med2DcRequiredModel>(missingCode, dcOptions));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Med2DcRequiredModel>(missingCount, dcOptions));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Med2DcRequiredModel>(missingField, dcOptions));

        // SourceGen DataContract (Default + Metadata)
        foreach (XmlSerializerContext ctx in contexts)
        {
            Med2DcRequiredModel sgOk = Serializer.Deserialize<Med2DcRequiredModel>(validXml, ctx)!;
            ((sgOk.Code, sgOk.Count, sgOk.Tag)).ShouldBe(("ABC", 42, "T1"));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Med2DcRequiredModel>(missingCode, ctx));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Med2DcRequiredModel>(missingCount, ctx));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Med2DcRequiredModel>(missingField, ctx));
        }
    }

    [Test]
    public void Issue1313_DataContract_EnforcesRespectNullableAnnotations_ReflectionAndSourceGen()
    {
        var dcOptions = DataContractXmlTypeInfoResolver.CreateOptions();
        dcOptions.RespectNullableAnnotations = true;
        XmlSerializerContext[] contexts =
        [
            Med2DataContractNullableContext.Default,
            Med2DataContractNullableMetadataContext.Default,
        ];

        const string Ns = "http://schemas.datacontract.org/2004/07/CoreXml.Tests";
        string nilNonNull = $"<Med2DcNullableModel xmlns='{Ns}' xmlns:xsi='{Xsi}'><NonNullName xsi:nil='true'/><OptionalName>ok</OptionalName></Med2DcNullableModel>";
        string nilOptional = $"<Med2DcNullableModel xmlns='{Ns}' xmlns:xsi='{Xsi}'><NonNullName>ok</NonNullName><OptionalName xsi:nil='true'/></Med2DcNullableModel>";
        string nilDcStringBox = $"<Med2DcStringBox xmlns='{Ns}' xmlns:xsi='{Xsi}'><Label>ok</Label><Value xsi:nil='true'/></Med2DcStringBox>";
        string nilDcNullableBox = $"<Med2DcNullableStringBox xmlns='{Ns}' xmlns:xsi='{Xsi}'><Label>ok</Label><Value xsi:nil='true'/></Med2DcNullableStringBox>";

        // Reflection DataContract
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Med2DcNullableModel>(nilNonNull, dcOptions));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Serialize(new Med2DcNullableModel { NonNullName = null!, OptionalName = "ok" }, dcOptions));
        Med2DcNullableModel reflOk = Serializer.Deserialize<Med2DcNullableModel>(nilOptional, dcOptions)!;
        reflOk.NonNullName.ShouldBe("ok");
        reflOk.OptionalName.ShouldBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Med2DcStringBox>(nilDcStringBox, dcOptions));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Serialize(new Med2DcStringBox { Label = "ok", Value = null! }, dcOptions));
        Serializer.Deserialize<Med2DcNullableStringBox>(nilDcNullableBox, dcOptions)!.Value.ShouldBeNull();

        // SourceGen DataContract
        foreach (XmlSerializerContext ctx in contexts)
        {
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Med2DcNullableModel>(nilNonNull, ctx));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Serialize(new Med2DcNullableModel { NonNullName = null!, OptionalName = "ok" }, ctx));
            Med2DcNullableModel sgOk = Serializer.Deserialize<Med2DcNullableModel>(nilOptional, ctx)!;
            sgOk.NonNullName.ShouldBe("ok");
            sgOk.OptionalName.ShouldBeNull();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Med2DcStringBox>(nilDcStringBox, ctx));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Serialize(new Med2DcStringBox { Label = "ok", Value = null! }, ctx));
            Serializer.Deserialize<Med2DcNullableStringBox>(nilDcNullableBox, ctx)!.Value.ShouldBeNull();
        }
    }

    [Test]
    public void Issue1313_SharedClosedGenericTypeInfo_DoesNotLeakCallSiteNullability_RegardlessOfPropertyOrder()
    {
        var reflOpts = new XmlSerializerOptions { RespectNullableAnnotations = true };
        XmlSerializerContext[] contexts =
        [
            Med2SharedGenericOrderContext.Default,
            Med2SharedGenericOrderMetadataContext.Default,
        ];

        string strictFirstXml =
            $"<Med2OuterStrictFirst xmlns:xsi='{Xsi}'>" +
            "<Strict><Value>ok</Value><Label>lbl</Label></Strict>" +
            "<Nullable><Value xsi:nil='true'/><Label>lbl</Label></Nullable>" +
            "</Med2OuterStrictFirst>";
        string nullableFirstXml =
            $"<Med2OuterNullableFirst xmlns:xsi='{Xsi}'>" +
            "<Nullable><Value xsi:nil='true'/><Label>lbl</Label></Nullable>" +
            "<Strict><Value>ok</Value><Label>lbl</Label></Strict>" +
            "</Med2OuterNullableFirst>";
        string strictFirstNilLabel =
            $"<Med2OuterStrictFirst xmlns:xsi='{Xsi}'>" +
            "<Strict><Value>ok</Value><Label xsi:nil='true'/></Strict>" +
            "<Nullable><Value>ok</Value><Label>lbl</Label></Nullable>" +
            "</Med2OuterStrictFirst>";

        // Reflection accepts Nullable.Value=nil in both orders, and rejects Label=nil.
        Serializer.Deserialize<Med2OuterStrictFirst>(strictFirstXml, reflOpts)!.Nullable.Value.ShouldBeNull();
        Serializer.Deserialize<Med2OuterNullableFirst>(nullableFirstXml, reflOpts)!.Nullable.Value.ShouldBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Med2OuterStrictFirst>(strictFirstNilLabel, reflOpts));

        // SourceGen (Default + Metadata) matches Reflection identically in both property orders.
        foreach (XmlSerializerContext ctx in contexts)
        {
            Serializer.Deserialize<Med2OuterStrictFirst>(strictFirstXml, ctx)!.Nullable.Value.ShouldBeNull();
            Serializer.Deserialize<Med2OuterNullableFirst>(nullableFirstXml, ctx)!.Nullable.Value.ShouldBeNull();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Med2OuterStrictFirst>(strictFirstNilLabel, ctx));
        }

        // DataContract shared generic also does not leak call-site nullability.
        var dcOpts = DataContractXmlTypeInfoResolver.CreateOptions();
        dcOpts.RespectNullableAnnotations = true;
        const string Ns = "http://schemas.datacontract.org/2004/07/CoreXml.Tests";
        string dcStrictFirstXml =
            $"<Med2DcOuterStrictFirst xmlns='{Ns}' xmlns:xsi='{Xsi}'>" +
            "<Nullable><Label>lbl</Label><Value xsi:nil='true'/></Nullable>" +
            "<Strict><Label>lbl</Label><Value>ok</Value></Strict>" +
            "</Med2DcOuterStrictFirst>";
        Serializer.Deserialize<Med2DcOuterStrictFirst>(dcStrictFirstXml, dcOpts)!.Nullable.Value.ShouldBeNull();
        Serializer.Deserialize<Med2DcOuterStrictFirst>(dcStrictFirstXml, Med2DataContractNullableContext.Default)!.Nullable.Value.ShouldBeNull();
        Serializer.Deserialize<Med2DcOuterStrictFirst>(dcStrictFirstXml, Med2DataContractNullableMetadataContext.Default)!.Nullable.Value.ShouldBeNull();
    }

    [Test]
    public void Issue1313_ConstrainedGenericTypeParameters_BaseClassInterfaceAndTransitive_MatchReflectionAndSourceGen()
    {
        var reflOpts = new XmlSerializerOptions { RespectNullableAnnotations = true };
        XmlSerializerContext[] contexts =
        [
            Med2ConstrainedGenericContext.Default,
            Med2ConstrainedGenericMetadataContext.Default,
        ];

        string baseNilValue = $"<Med2BaseConstrainedBox xmlns:xsi='{Xsi}'><Value xsi:nil='true'/><OptionalValue xsi:nil='true'/></Med2BaseConstrainedBox>";
        string baseNilOptionalOnly = $"<Med2BaseConstrainedBox xmlns:xsi='{Xsi}'><Value><Name>ok</Name></Value><OptionalValue xsi:nil='true'/></Med2BaseConstrainedBox>";
        string derivedBaseNilValue = $"<Med2DerivedBaseConstrained xmlns:xsi='{Xsi}'><Value xsi:nil='true'/><OptionalValue xsi:nil='true'/></Med2DerivedBaseConstrained>";
        string ifaceNilValue = $"<Med2InterfaceConstrainedBox xmlns:xsi='{Xsi}'><Value xsi:nil='true'/></Med2InterfaceConstrainedBox>";
        string derivedIfaceNilValue = $"<Med2DerivedInterfaceConstrained xmlns:xsi='{Xsi}'><Value xsi:nil='true'/></Med2DerivedInterfaceConstrained>";
        string classNilValue = $"<Med2ClassConstrainedBox xmlns:xsi='{Xsi}'><Value xsi:nil='true'/></Med2ClassConstrainedBox>";
        string nullableBaseNilValue = $"<Med2NullableBaseConstrainedBox xmlns:xsi='{Xsi}'><Value xsi:nil='true'/></Med2NullableBaseConstrainedBox>";
        string transitiveNilValue = $"<Med2TransitiveConstrainedBox xmlns:xsi='{Xsi}'><Value xsi:nil='true'/></Med2TransitiveConstrainedBox>";
        string midNilValue = $"<Med2MidConstrainedBox xmlns:xsi='{Xsi}'><Value xsi:nil='true'/><Label>ok</Label></Med2MidConstrainedBox>";

        // Reflection enforces non-nullability for class/notnull constraints and closed generic inheritance
        // (note: .NET NullabilityInfoContext reports Unknown for un-inherited class/interface GenericParamConstraint rows).
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Med2ClassConstrainedBox<string>>(classNilValue, reflOpts));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Med2DerivedBaseConstrained>(derivedBaseNilValue, reflOpts));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Med2DerivedInterfaceConstrained>(derivedIfaceNilValue, reflOpts));
        Serializer.Deserialize<Med2BaseConstrainedBox<Med2ConstraintBase>>(baseNilOptionalOnly, reflOpts)!.OptionalValue.ShouldBeNull();
        Serializer.Deserialize<Med2NullableBaseConstrainedBox<Med2ConstraintBase?>>(nullableBaseNilValue, reflOpts)!.Value.ShouldBeNull();

        // SourceGen (Default + Metadata) enforces all non-nullable constraints: class, base class, interface, transitive, and mid-tier.
        foreach (XmlSerializerContext ctx in contexts)
        {
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Med2ClassConstrainedBox<string>>(classNilValue, ctx));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Med2DerivedBaseConstrained>(derivedBaseNilValue, ctx));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Med2DerivedInterfaceConstrained>(derivedIfaceNilValue, ctx));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Med2BaseConstrainedBox<Med2ConstraintBase>>(baseNilValue, ctx));
            Serializer.Deserialize<Med2BaseConstrainedBox<Med2ConstraintBase>>(baseNilOptionalOnly, ctx)!.OptionalValue.ShouldBeNull();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Med2InterfaceConstrainedBox<string>>(ifaceNilValue, ctx));
            Serializer.Deserialize<Med2NullableBaseConstrainedBox<Med2ConstraintBase?>>(nullableBaseNilValue, ctx)!.Value.ShouldBeNull();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Med2TransitiveConstrainedBox<string, object>>(transitiveNilValue, ctx));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Med2MidConstrainedBox<Med2ConstraintBase>>(midNilValue, ctx));
        }
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Issue1314_CoreXmlSubtreeReader_EnforcesSerializerMaxDepth_OnReadAndSkip(bool useSkip)
    {
        // Outer reader has generous MaxDepth=64, while serializer enforces MaxDepth=4.
        // Outer elements: <Med2DepthOuter> (depth 0) -> <Middle> (depth 1) -> <Payload> (depth 2).
        // Inside Payload: <a> (depth 3, ok) -> <b> (depth 4 -> exceeds MaxDepth=4!).
        var readerOpts = new XmlSerializerOptions { MaxDepth = 64 };
        var options = new XmlSerializerOptions { MaxDepth = 4 };
        options.Converters.Add(new Med2DepthProbingConverter(useSkip));

        const string TooDeepXml = "<Med2DepthOuter><Middle><Payload><a><b/></a></Payload></Middle></Med2DepthOuter>";
        using (CoreXmlReader reader = readerOpts.CreateReader(new StringReader(TooDeepXml)))
        {
            var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Med2DepthOuter>(reader, options));
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxDepthExceeded);
        }

        // Within MaxDepth=4: <Med2DepthOuter>(0) -> <Middle>(1) -> <Payload>(2) -> <a/>(3).
        const string SafeXml = "<Med2DepthOuter><Middle><Payload><a/></Payload></Middle></Med2DepthOuter>";
        using (CoreXmlReader reader = readerOpts.CreateReader(new StringReader(SafeXml)))
        {
            Med2DepthOuter ok = Serializer.Deserialize<Med2DepthOuter>(reader, options)!;
            (ok.Middle?.Payload).ShouldNotBeNull();
        }
    }

    [Test]
    public void Issue1314_XmlSerializableReaderAdapter_EnforcesBoundedSettingsMaxDepthAndMaxCharacters()
    {
        var readerOpts = new XmlSerializerOptions { MaxDepth = 64 };
        var options = new XmlSerializerOptions { MaxDepth = 4, MaxCharactersInDocument = 200 };
        options.Converters.Add(new XmlSerializableConverter<Med2InspectingXmlSerializable>(() => new Med2InspectingXmlSerializable()));

        // 1. Verify reader.Settings exposes bounded MaxCharactersInDocument (never 0) and reads valid nested content.
        const string ValidXml = "<Med2XmlSerOuter><Middle><Item><a/></Item></Middle></Med2XmlSerOuter>";
        using (CoreXmlReader reader = readerOpts.CreateReader(new StringReader(ValidXml)))
        {
            Med2XmlSerOuter ok = Serializer.Deserialize<Med2XmlSerOuter>(reader, options)!;
            (ok.Middle?.Item).ShouldNotBeNull();
            ok.Middle!.Item!.ObservedMaxCharactersInDocument.ShouldBe(200);
        }

        // 2. Exceeding active serializer MaxDepth=4 (outer reader has MaxDepth=64) must throw MaxDepthExceeded.
        const string TooDeepXml = "<Med2XmlSerOuter><Middle><Item><a><b/></a></Item></Middle></Med2XmlSerOuter>";
        using (CoreXmlReader reader = readerOpts.CreateReader(new StringReader(TooDeepXml)))
        {
            var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Med2XmlSerOuter>(reader, options));
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxDepthExceeded);
        }

        // 3. Exceeding MaxCharactersInDocument during ReadXml over a custom reader with Settings == null throws XmlProcessingException.
        string bigXml = $"<Med2InspectingXmlSerializable><Body>{new string('x', 300)}</Body></Med2InspectingXmlSerializable>";
        using (CoreXmlReader inner = new XmlSerializerOptions { MaxDepth = 64, MaxCharactersInDocument = 10_000 }.CreateReader(new StringReader(bigXml)))
        using (var reader = new Med2SettingsNullCoreXmlReader(inner))
        {
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Med2InspectingXmlSerializable>(reader, options));
        }
    }

    [Test]
    public void Issue1314_XmlSerializableWriterAdapter_EnforcesActiveDepthAndMaxCharacters()
    {
        // 1. Nested IXmlSerializable at depth 2 with serializer MaxDepth=4: writing 2 nested elements (<a><b/></a>) reaches depth 4 -> throws MaxDepthExceeded.
        var depthOpts = new XmlSerializerOptions { MaxDepth = 4 };
        depthOpts.Converters.Add(new XmlSerializableConverter<Med2QuotaWritingXmlSerializable>(() => new Med2QuotaWritingXmlSerializable()));

        var tooDeep = new Med2XmlSerWriteOuter
        {
            Middle = new Med2XmlSerWriteMiddle { Item = new Med2QuotaWritingXmlSerializable { NestedElements = 2 } },
        };
        var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Serialize(tooDeep, depthOpts));
        ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxDepthExceeded);

        var safeDepth = new Med2XmlSerWriteOuter
        {
            Middle = new Med2XmlSerWriteMiddle { Item = new Med2QuotaWritingXmlSerializable { NestedElements = 1 } },
        };
        string safeXml = Serializer.Serialize(safeDepth, depthOpts);
        safeXml.ShouldContain("<d0 />",Shouldly.Case.Sensitive);

        // 2. Writing text or Base64 exceeding MaxCharactersInDocument throws XmlProcessingException.
        var charOpts = new XmlSerializerOptions { MaxCharactersInDocument = 128 };
        charOpts.Converters.Add(new XmlSerializableConverter<Med2QuotaWritingXmlSerializable>(() => new Med2QuotaWritingXmlSerializable()));
        var oversizedText = new Med2QuotaWritingXmlSerializable { TextLength = 256 };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Serialize(oversizedText, charOpts));

        var oversizedBase64 = new Med2QuotaWritingXmlSerializable { Base64ByteCount = 150 };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Serialize(oversizedBase64, charOpts));

        // 3. Huge namespace URIs on WriteStartElement and WriteStartAttribute count toward MaxCharactersInDocument.
        var hugeElemNs = new Med2QuotaWritingXmlSerializable { ElementNamespace = "urn:" + new string('n', 200) };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Serialize(hugeElemNs, charOpts));

        var hugeAttrNs = new Med2QuotaWritingXmlSerializable { AttributeNamespace = "urn:" + new string('a', 200) };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Serialize(hugeAttrNs, charOpts));
    }

    [Test]
    public async Task Issue1314_CoreXmlSubtreeReader_EnforcesMaxDepth_OnSkipAsyncAndNestedReadSubtree()
    {
        var readerOpts = new XmlSerializerOptions { MaxDepth = 64 };
        const string TooDeepXml = "<Outer><Middle><Payload><a><b/></a></Payload></Middle></Outer>";

        // 1. SkipAsync on subtree root (Depth == 0) enforces remaining MaxDepth=2 (outer depth 2 + 2 = 4).
        using (CoreXmlReader outer = readerOpts.CreateReader(new StringReader(TooDeepXml)))
        {
            while (outer.Read() && !string.Equals(outer.LocalName, "Payload", StringComparison.Ordinal)) { }
            using CoreXmlReader sub = new CoreXmlSubtreeReader(outer, maxDepth: 2);
            await sub.ReadAsync(); // on <Payload>
            var ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => sub.SkipAsync());
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxDepthExceeded);
        }

        // 2. SkipAsync on nested child element (Depth == 1) enforces remaining MaxDepth=2.
        using (CoreXmlReader outer = readerOpts.CreateReader(new StringReader(TooDeepXml)))
        {
            while (outer.Read() && !string.Equals(outer.LocalName, "Payload", StringComparison.Ordinal)) { }
            using CoreXmlReader sub = new CoreXmlSubtreeReader(outer, maxDepth: 2);
            await sub.ReadAsync(); // <Payload> (depth 0)
            await sub.ReadAsync(); // <a> (depth 1)
            var ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => sub.SkipAsync());
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxDepthExceeded);
        }

        // 3. Nested subtree.ReadSubtree() inherits parent subtree's remaining _maxDepth (NOT outer reader's Settings.MaxDepth=64).
        using (CoreXmlReader outer = readerOpts.CreateReader(new StringReader(TooDeepXml)))
        {
            while (outer.Read() && !string.Equals(outer.LocalName, "Payload", StringComparison.Ordinal)) { }
            using CoreXmlReader sub = new CoreXmlSubtreeReader(outer, maxDepth: 2);
            sub.Read().ShouldBeTrue(); // <Payload> (sub.Depth == 0)
            sub.Read().ShouldBeTrue(); // <a> (sub.Depth == 1)
            using CoreXmlReader nested = sub.ReadSubtree(); // remaining maxDepth = 2 - 1 = 1
            nested.Read().ShouldBeTrue(); // <a> (nested.Depth == 0 < 1, ok)
            var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => nested.Read()); // <b/> (nested.Depth == 1 >= 1 -> throws!)
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxDepthExceeded);
        }

        // 4. Nested subtree.ReadSubtree() within depth succeeds.
        const string SafeXml = "<Outer><Middle><Payload><a/></Payload></Middle></Outer>";
        using (CoreXmlReader outer = readerOpts.CreateReader(new StringReader(SafeXml)))
        {
            while (outer.Read() && !string.Equals(outer.LocalName, "Payload", StringComparison.Ordinal)) { }
            using CoreXmlReader sub = new CoreXmlSubtreeReader(outer, maxDepth: 2);
            sub.Read().ShouldBeTrue(); // <Payload>
            sub.Read().ShouldBeTrue(); // <a/>
            using CoreXmlReader nested = sub.ReadSubtree();
            nested.Read().ShouldBeTrue(); // <a/>
            nested.Read().ShouldBeFalse(); // EOF
        }
    }

    [Test]
    public void Issue1314_DirectUnionCaseBody_IXmlSerializable_EnforcesActiveMaxDepth()
    {
        var opts = new XmlSerializerOptions
        {
            MaxDepth = 4,
            TypeInfoResolver = new Med2DirectUnionXmlSerResolver(),
        };
        opts.Converters.Add(new XmlSerializableConverter<Med2QuotaWritingXmlSerializable>(() => new Med2QuotaWritingXmlSerializable()));

        // Outer(0) -> Middle(1) -> Union(2) -> <d0>(3) -> <d1>(4 >= MaxDepth=4 -> throws!).
        var tooDeep = new Med2DirectUnionOuter
        {
            Middle = new Med2DirectUnionMiddle
            {
                Union = new Med2DirectUnionWrap(new Med2QuotaWritingXmlSerializable { NestedElements = 2 }),
            },
        };
        var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Serialize(tooDeep, opts));
        ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxDepthExceeded);

        var safe = new Med2DirectUnionOuter
        {
            Middle = new Med2DirectUnionMiddle
            {
                Union = new Med2DirectUnionWrap(new Med2QuotaWritingXmlSerializable { NestedElements = 1 }),
            },
        };
        string xml = Serializer.Serialize(safe, opts);
        xml.ShouldContain("<d0 />",Shouldly.Case.Sensitive);
    }

    #endregion

    #region Issue #1318: Flat CoreReader xsi:type & acyclic write DAG MaxDepth

    [Test]
    public void Issue1318_FlatSourceGenModel_CoreReader_ValidatesXsiTypeAndCustomDiscriminator()
    {
        // Flat scalar-only SourceGen model with no attributes/collections/nested models.
        var xsiOpts = new XmlSerializerOptions { UseXsiTypeDiscriminator = true };
        var xsiCtx = new Med2FlatStampContext(xsiOpts);

        const string EvilXsiXml = $"<Med2FlatStamp xmlns:xsi='{Xsi}' xsi:type='EvilType'><Code>7</Code></Med2FlatStamp>";
        using (CoreXmlReader reader = xsiOpts.CreateReader(new StringReader(EvilXsiXml)))
        {
            reader.MoveToContent();
            xsiCtx.TryDeserialize(typeof(Med2FlatStamp), reader, out _).ShouldBeFalse();
        }

        using (CoreXmlReader reader = xsiOpts.CreateReader(new StringReader(EvilXsiXml)))
        {
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Med2FlatStamp>(reader, xsiCtx));
        }

        // Both FastRead (string/UTF-8 span) and reflection reject EvilXsiXml identically to CoreXmlReader.
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Med2FlatStamp>(EvilXsiXml, xsiCtx));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Med2FlatStamp>(EvilXsiXml, xsiOpts));

        const string UnboundPrefixXsiXml = $"<Med2FlatStamp xmlns:xsi='{Xsi}' xsi:type='unbound:Med2FlatStamp'><Code>7</Code></Med2FlatStamp>";
        using (CoreXmlReader reader = xsiOpts.CreateReader(new StringReader(UnboundPrefixXsiXml)))
        {
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Med2FlatStamp>(reader, xsiCtx));
        }

        // Valid self xsi:type still succeeds on CoreXmlReader.
        const string ValidXsiXml = $"<Med2FlatStamp xmlns:xsi='{Xsi}' xsi:type='Med2FlatStamp'><Code>19</Code></Med2FlatStamp>";
        using (CoreXmlReader reader = xsiOpts.CreateReader(new StringReader(ValidXsiXml)))
        {
            Med2FlatStamp ok = Serializer.Deserialize<Med2FlatStamp>(reader, xsiCtx)!;
            ok.Code.ShouldBe(19);
        }

        // Custom TypeDiscriminatorAttribute also guards CoreReader fast path.
        var customOpts = new XmlSerializerOptions { TypeDiscriminatorAttribute = new XmlExpandedName("kind", "urn:med2") };
        var customCtx = new Med2FlatStampContext(customOpts);
        using (CoreXmlReader reader = customOpts.CreateReader(new StringReader("<Med2FlatStamp><Code>3</Code></Med2FlatStamp>")))
        {
            reader.MoveToContent();
            customCtx.TryDeserialize(typeof(Med2FlatStamp), reader, out _).ShouldBeFalse();
        }
    }

    [Test]
    public async Task Issue1318_AcyclicWriteDag_EnforcesCustomMaxDepthAndDeepStaticDepth_AcrossAllWritePaths()
    {
        // (a) 4-level acyclic DTO (depth 5 including leaf scalar) with custom Options.MaxDepth = 2.
        var fourLevel = new Med2Chain1
        {
            Next = new Med2Chain2
            {
                Next = new Med2Chain3
                {
                    Next = new Med2Chain4 { Leaf = 99 },
                },
            },
        };

        var shallowCtx = new Med2AcyclicDepthContext(new XmlSerializerOptions { MaxDepth = 2 });
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Serialize(fourLevel, shallowCtx));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.SerializeToUtf8Bytes(fourLevel, shallowCtx));
        using (var ms = new MemoryStream())
        using (CoreXmlWriter writer = shallowCtx.Options.CreateCandidateWriter(ms))
        {
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Serialize(writer, fourLevel, shallowCtx));
        }
        var shallowPipe = new Pipe();
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => Serializer.SerializeAsync(shallowPipe.Writer, fourLevel, shallowCtx));
        await shallowPipe.Writer.CompleteAsync();
        await shallowPipe.Reader.CompleteAsync();

        // Exact depth 5 succeeds.
        var exactCtx = new Med2AcyclicDepthContext(new XmlSerializerOptions { MaxDepth = 5 });
        Serializer.Serialize(fourLevel, exactCtx).ShouldContain("<Leaf>99</Leaf>",Shouldly.Case.Sensitive);

        // Default MaxDepth=64 stays fast for 4-level model.
        (Med2AcyclicDepthContext.Default.TrySerialize(typeof(Med2Chain1), fourLevel, out byte[]? fastBytes)).ShouldBeTrue();
        fastBytes.ShouldNotBeNull();

        // (b) Deep acyclic DAG whose static depth is 66 (> default MaxDepth=64):
        // Fast write paths MUST decline it so runtime MaxDepth=64 is always enforced.
        Med2D00 shallowDeepType = new() { Items = [new Med2D01 { Items = null }] };
        (Med2AcyclicDepthContext.Default.TrySerialize(typeof(Med2D00), shallowDeepType, out byte[]? _)).ShouldBeFalse();
        // When populated shallowly, serialization succeeds via runtime writer.
        Serializer.Serialize(shallowDeepType, Med2AcyclicDepthContext.Default).ShouldContain("<Med2D00>", Shouldly.Case.Sensitive);

        // When populated all 33 wrapped-list layers deep (66 elements > MaxDepth=64), every write path MUST throw.
        Med2D00 fullDeep = BuildDepth66Graph();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Serialize(fullDeep, Med2AcyclicDepthContext.Default));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.SerializeToUtf8Bytes(fullDeep, Med2AcyclicDepthContext.Default));
        using (var ms = new MemoryStream())
        using (CoreXmlWriter writer = Med2AcyclicDepthContext.Default.Options.CreateCandidateWriter(ms))
        {
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Serialize(writer, fullDeep, Med2AcyclicDepthContext.Default));
        }
        var deepPipe = new Pipe();
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => Serializer.SerializeAsync(deepPipe.Writer, fullDeep, Med2AcyclicDepthContext.Default));
        await deepPipe.Writer.CompleteAsync();
        await deepPipe.Reader.CompleteAsync();
    }

    private static Med2D00 BuildDepth66Graph() =>
        new() { Items = [new Med2D01 { Items = [new Med2D02 { Items = [new Med2D03 { Items = [new Med2D04 { Items = [new Med2D05 { Items = [new Med2D06 { Items = [new Med2D07 { Items = [new Med2D08 { Items = [new Med2D09 { Items = [new Med2D10 { Items = [new Med2D11 { Items = [new Med2D12 { Items = [new Med2D13 { Items = [new Med2D14 { Items = [new Med2D15 { Items = [new Med2D16 { Items = [new Med2D17 { Items = [new Med2D18 { Items = [new Med2D19 { Items = [new Med2D20 { Items = [new Med2D21 { Items = [new Med2D22 { Items = [new Med2D23 { Items = [new Med2D24 { Items = [new Med2D25 { Items = [new Med2D26 { Items = [new Med2D27 { Items = [new Med2D28 { Items = [new Med2D29 { Items = [new Med2D30 { Items = [new Med2D31 { Items = [new Med2D32 { Leaf = 1 }] }] }] }] }] }] }] }] }] }] }] }] }] }] }] }] }] }] }] }] }] }] }] }] }] }] }] }] }] }] }] }] };

    #endregion
}

// --- #1311 models ---

public sealed class Med2EvilList : List<int>;

public sealed class Med2EvilDict : Dictionary<string, int>;

public sealed class Med2CollectionSmuggleConcrete
{
    public Med2EvilList? Evil { get; set; }
    public List<int>? Target { get; set; }
}

public sealed class Med2CollectionSmuggleIList
{
    public Med2EvilList? Evil { get; set; }
    public IList<int>? Target { get; set; }
}

public sealed class Med2CollectionSmuggleIEnumerable
{
    public Med2EvilList? Evil { get; set; }
    public IEnumerable<int>? Target { get; set; }
}

public sealed class Med2DictSmuggleConcrete
{
    public Med2EvilDict? Evil { get; set; }
    public Dictionary<string, int>? Target { get; set; }
}

public sealed class Med2DictSmuggleIDict
{
    public Med2EvilDict? Evil { get; set; }
    public IDictionary<string, int>? Target { get; set; }
}

[DataContract]
public sealed class Med2DcDictSmuggle
{
    [DataMember] public Med2EvilDict? Evil { get; set; }
    [DataMember] public Dictionary<string, int>? Target { get; set; }
}

public sealed class Med2LegitSharedCollections
{
    public List<int>? ConcreteList { get; set; }
    public List<int>? SameList { get; set; }
    public IList<int>? AsIList { get; set; }
    public IReadOnlyList<int>? AsReadOnlyList { get; set; }
    public IEnumerable<int>? AsEnumerable { get; set; }
    public int[]? ArraySource { get; set; }
    public IList<int>? ArrayAsIList { get; set; }
    public Dictionary<string, int>? ConcreteDict { get; set; }
    public IDictionary<string, int>? AsIDict { get; set; }
}

public abstract class Med2UnionBase;
public sealed class Med2UnionCaseA : Med2UnionBase { public string? Tag { get; set; } }
public sealed class Med2UnionCaseB : Med2UnionBase { public int Num { get; set; } }
public sealed class Med2EvilUnionSub : Med2UnionBase { public string? Secret { get; set; } }

public sealed class Med2UnionSmuggleHolder
{
    public Med2EvilUnionSub? Evil { get; set; }
    public Med2UnionBase? Slot { get; set; }
}

public sealed class Med2UnionValidHolder
{
    public Med2UnionCaseA? Direct { get; set; }
    public Med2UnionBase? Slot { get; set; }
}

internal sealed class Med2UnionRefResolver : IXmlTypeInfoResolver
{
    private readonly XmlTypeInfo _unionInfo = XmlTypeInfo.CreateUnion<Med2UnionBase>(
        "Med2UnionBase",
        [
            new XmlUnionCaseInfo(typeof(Med2UnionCaseA), "CaseA"),
            new XmlUnionCaseInfo(typeof(Med2UnionCaseB), "CaseB"),
        ],
        constructor: (_, value) => (Med2UnionBase)value!,
        deconstructor: u => (u.GetType(), u));

    public XmlTypeInfo? GetTypeInfo(Type type) =>
        type == typeof(Med2UnionBase) ? _unionInfo : ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(type);
}

public class Med2CovBase { public string? Name { get; set; } }
public sealed class Med2CovEvil : Med2CovBase { public string? Tag { get; set; } }

public sealed class Med2CovListToIEnumSmuggle
{
    public List<Med2CovEvil>? Evil { get; set; }
    public IEnumerable<Med2CovBase>? Target { get; set; }
}

public sealed class Med2CovListToReadOnlySmuggle
{
    public List<Med2CovEvil>? Evil { get; set; }
    public IReadOnlyList<Med2CovBase>? Target { get; set; }
}

public sealed class Med2CovArrToIEnumSmuggle
{
    public Med2CovEvil[]? Evil { get; set; }
    public IEnumerable<Med2CovBase>? Target { get; set; }
}

public sealed class Med2CovArrToIListSmuggle
{
    public Med2CovEvil[]? Evil { get; set; }
    public IList<Med2CovBase>? Target { get; set; }
}

public sealed class Med2CovArrToObjIListSmuggle
{
    public Med2CovEvil[]? Evil { get; set; }
    public IList<object>? Target { get; set; }
}

public sealed class Med2CovLegitRefs
{
    public List<Med2CovBase>? BaseList { get; set; }
    public IEnumerable<Med2CovBase>? ListAsIEnum { get; set; }
    public Med2CovBase[]? BaseArray { get; set; }
    public IList<Med2CovBase>? ArrayAsIList { get; set; }
    public Dictionary<string, int>? Dict { get; set; }
    public IEnumerable<KeyValuePair<string, int>>? DictAsKvpEnumerable { get; set; }
    public IReadOnlyCollection<KeyValuePair<string, int>>? DictAsKvpReadOnlyCollection { get; set; }
}

public sealed class Med2CustomDictWrapper : IEnumerable<KeyValuePair<string, int>>
{
    public List<KeyValuePair<string, int>> Entries { get; } = [];
    public IEnumerator<KeyValuePair<string, int>> GetEnumerator() => Entries.GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => Entries.GetEnumerator();
}

[DataContract]
public sealed class Med2CustomDictHost
{
    [DataMember] public Med2CustomDictWrapper? Map { get; set; }
}

public sealed class Med2OuterStrictFirst
{
    public Med2Box<string> Strict { get; set; } = new();
    public Med2Box<string?> Nullable { get; set; } = new();
}

public sealed class Med2OuterNullableFirst
{
    public Med2Box<string?> Nullable { get; set; } = new();
    public Med2Box<string> Strict { get; set; } = new();
}

[DataContract]
public sealed class Med2DcOuterStrictFirst
{
    [DataMember] public Med2DcBox<string> Strict { get; set; } = new();
    [DataMember] public Med2DcBox<string?> Nullable { get; set; } = new();
}

public class Med2ConstraintBase
{
    public string Name { get; set; } = "";
}

[XmlRoot("Med2BaseConstrainedBox")]
public class Med2BaseConstrainedBox<T> where T : Med2ConstraintBase
{
    public T Value { get; set; } = default!;
    public T? OptionalValue { get; set; }
}

[XmlRoot("Med2DerivedBaseConstrained")]
public sealed class Med2DerivedBaseConstrained : Med2BaseConstrainedBox<Med2ConstraintBase>;

[XmlRoot("Med2InterfaceConstrainedBox")]
public class Med2InterfaceConstrainedBox<T> where T : IComparable
{
    public T Value { get; set; } = default!;
}

[XmlRoot("Med2DerivedInterfaceConstrained")]
public sealed class Med2DerivedInterfaceConstrained : Med2InterfaceConstrainedBox<string>;

[XmlRoot("Med2ClassConstrainedBox")]
public sealed class Med2ClassConstrainedBox<T> where T : class
{
    public T Value { get; set; } = default!;
}

[XmlRoot("Med2NullableBaseConstrainedBox")]
public sealed class Med2NullableBaseConstrainedBox<T> where T : Med2ConstraintBase?
{
    public T Value { get; set; } = default!;
}

[XmlRoot("Med2TransitiveConstrainedBox")]
public sealed class Med2TransitiveConstrainedBox<T, U> where T : U where U : notnull
{
    public T Value { get; set; } = default!;
}

[XmlRoot("Med2MidConstrainedBox")]
public sealed class Med2MidConstrainedBox<U> : Med2Box<U> where U : Med2ConstraintBase;

public sealed class Med2DirectUnionWrap(object payload)
{
    public object Payload { get; } = payload;
}

public sealed class Med2DirectUnionMiddle { public Med2DirectUnionWrap? Union { get; set; } }
public sealed class Med2DirectUnionOuter { public Med2DirectUnionMiddle? Middle { get; set; } }

internal sealed class Med2DirectUnionXmlSerResolver : IXmlTypeInfoResolver
{
    private readonly XmlTypeInfo _unionInfo = XmlTypeInfo.CreateUnion<Med2DirectUnionWrap>(
        "Union",
        [new XmlUnionCaseInfo(typeof(Med2QuotaWritingXmlSerializable), "Legacy")],
        constructor: (_, value) => new Med2DirectUnionWrap(value!),
        deconstructor: u => (u.Payload.GetType(), u.Payload),
        representation: XmlUnionRepresentation.DiscriminatorAttribute,
        discriminatorAttributeName: "kind",
        discriminatorNamespace: "");

    public XmlTypeInfo? GetTypeInfo(Type type) =>
        type == typeof(Med2DirectUnionWrap) ? _unionInfo : ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(type);
}

// --- #1312 & #1313 models ---

[DataContract]
public sealed class Med2DcDictHolder
{
    [DataMember]
    public Dictionary<string, int>? Map { get; set; }
}

[XmlRoot("Med2Box")]
public class Med2Box<T>
{
    public T Value { get; set; } = default!;
    public string Label { get; set; } = "";
}

[XmlRoot("Med2NotNullBox")]
public sealed class Med2NotNullBox<T> where T : notnull
{
    public T Value { get; set; } = default!;
}

[XmlRoot("Med2StringBox")]
public sealed class Med2StringBox : Med2Box<string>;
[XmlRoot("Med2NullableStringBox")]
public sealed class Med2NullableStringBox : Med2Box<string?>;

public class Med2DisallowBase<T>
{
    [DisallowNull]
    public T? Data { get; set; }
}

public sealed class Med2DisallowDerived : Med2DisallowBase<string>;

[DataContract]
public sealed class Med2DcRequiredModel
{
    [DataMember] public required string Code { get; init; }
    [DataMember] public required int Count { get; set; }
    [DataMember] public required string Tag;
}

[DataContract]
public sealed class Med2DcNullableModel
{
    [DataMember] public string NonNullName { get; set; } = "";
    [DataMember] public string? OptionalName { get; set; }
}

[DataContract]
public class Med2DcBox<T>
{
    [DataMember] public string Label { get; set; } = "";
    [DataMember] public T Value { get; set; } = default!;
}

[DataContract]
public sealed class Med2DcStringBox : Med2DcBox<string>;

[DataContract]
public sealed class Med2DcNullableStringBox : Med2DcBox<string?>;

// --- #1314 models ---

public sealed class Med2DepthPayload;
public sealed class Med2DepthMiddle { public Med2DepthPayload? Payload { get; set; } }
public sealed class Med2DepthOuter { public Med2DepthMiddle? Middle { get; set; } }

internal sealed class Med2DepthProbingConverter(bool useSkip) : XmlConverter<Med2DepthPayload>
{
    public override Med2DepthPayload? Read(CoreXmlReader reader, XmlSerializerOptions options)
    {
        if (useSkip)
        {
            reader.Skip();
        }
        else
        {
            while (reader.Read()) { }
        }
        return new Med2DepthPayload();
    }

    public override void Write(CoreXmlWriter writer, Med2DepthPayload value, XmlSerializerOptions options)
    {
        writer.WriteStartElement("Payload", "");
        writer.WriteEndElement();
    }
}

public sealed class Med2InspectingXmlSerializable : IXmlSerializable
{
    public long ObservedMaxCharactersInDocument { get; private set; }
    public XmlSchema? GetSchema() => null;
    public void ReadXml(XmlReader reader)
    {
        ObservedMaxCharactersInDocument = reader.Settings?.MaxCharactersInDocument ?? -1;
        while (reader.Read()) { }
    }
    public void WriteXml(XmlWriter writer) { }
}

public sealed class Med2XmlSerMiddle { public Med2InspectingXmlSerializable? Item { get; set; } }
public sealed class Med2XmlSerOuter { public Med2XmlSerMiddle? Middle { get; set; } }

public sealed class Med2QuotaWritingXmlSerializable : IXmlSerializable
{
    public int NestedElements { get; set; }
    public int TextLength { get; set; }
    public int Base64ByteCount { get; set; }
    public string? ElementNamespace { get; set; }
    public string? AttributeNamespace { get; set; }
    public XmlSchema? GetSchema() => null;
    public void ReadXml(XmlReader reader) => reader.Read();
    public void WriteXml(XmlWriter writer)
    {
        if (ElementNamespace is not null)
        {
            writer.WriteStartElement("p", "e", ElementNamespace);
            writer.WriteEndElement();
            return;
        }
        if (AttributeNamespace is not null)
        {
            writer.WriteStartElement("e");
            writer.WriteStartAttribute("p", "a", AttributeNamespace);
            writer.WriteString("v");
            writer.WriteEndAttribute();
            writer.WriteEndElement();
            return;
        }
        for (int i = 0; i < NestedElements; i++)
            writer.WriteStartElement($"d{i}");
        if (TextLength > 0)
            writer.WriteString(new string('a', TextLength));
        if (Base64ByteCount > 0)
            writer.WriteBase64(new byte[Base64ByteCount], 0, Base64ByteCount);
        for (int i = 0; i < NestedElements; i++)
            writer.WriteEndElement();
    }
}

public sealed class Med2XmlSerWriteMiddle { public Med2QuotaWritingXmlSerializable? Item { get; set; } }
public sealed class Med2XmlSerWriteOuter { public Med2XmlSerWriteMiddle? Middle { get; set; } }

internal sealed class Med2SettingsNullCoreXmlReader(CoreXmlReader inner) : CoreXmlReader
{
    public override CoreXmlNodeType NodeType => inner.NodeType;
    public override string Name => inner.Name;
    public override string LocalName => inner.LocalName;
    public override string Prefix => inner.Prefix;
    public override string NamespaceURI => inner.NamespaceURI;
    public override string Value => inner.Value;
    public override string BaseURI => inner.BaseURI;
    public override int Depth => inner.Depth;
    public override int AttributeCount => inner.AttributeCount;
    public override bool HasValue => inner.HasValue;
    public override bool IsEmptyElement => inner.IsEmptyElement;
    public override bool IsDefault => inner.IsDefault;
    public override char QuoteChar => inner.QuoteChar;
    public override string XmlLang => inner.XmlLang;
    public override CoreXmlSpace XmlSpace => inner.XmlSpace;
    public override bool EOF => inner.EOF;
    public override CoreXmlReadState ReadState => inner.ReadState;
    public override CoreXmlNameTable NameTable => inner.NameTable;
    public override CoreXmlReaderSettings? Settings => null;
    public override bool CanReadBinaryContent => inner.CanReadBinaryContent;
    public override string? GetAttribute(string name) => inner.GetAttribute(name);
    public override string? GetAttribute(string name, string? namespaceURI) => inner.GetAttribute(name, namespaceURI);
    public override string GetAttribute(int i) => inner.GetAttribute(i);
    public override bool MoveToAttribute(string name) => inner.MoveToAttribute(name);
    public override bool MoveToAttribute(string name, string? ns) => inner.MoveToAttribute(name, ns);
    public override void MoveToAttribute(int i) => inner.MoveToAttribute(i);
    public override bool MoveToFirstAttribute() => inner.MoveToFirstAttribute();
    public override bool MoveToNextAttribute() => inner.MoveToNextAttribute();
    public override bool MoveToElement() => inner.MoveToElement();
    public override bool ReadAttributeValue() => inner.ReadAttributeValue();
    public override bool Read() => inner.Read();
    public override Task<bool> ReadAsync() => inner.ReadAsync();
    public override void Close() => inner.Close();
    public override string? LookupNamespace(string prefix) => inner.LookupNamespace(prefix);
    public override string? LookupPrefix(string namespaceName) => inner.LookupPrefix(namespaceName);
    public override IDictionary<string, string> GetNamespacesInScope(CoreXmlNamespaceScope scope) => inner.GetNamespacesInScope(scope);
    public override int ReadContentAsBase64(byte[] buffer, int index, int count) => inner.ReadContentAsBase64(buffer, index, count);
    public override int ReadElementContentAsBase64(byte[] buffer, int index, int count) => inner.ReadElementContentAsBase64(buffer, index, count);
}

// --- #1318 models ---

public sealed class Med2FlatStamp
{
    public int Code { get; set; }
}

public sealed class Med2Chain4 { public int Leaf { get; set; } }
public sealed class Med2Chain3 { public Med2Chain4? Next { get; set; } }
public sealed class Med2Chain2 { public Med2Chain3? Next { get; set; } }
public sealed class Med2Chain1 { public Med2Chain2? Next { get; set; } }

public sealed class Med2D32 { public int Leaf { get; set; } }
public sealed class Med2D31 { public List<Med2D32>? Items { get; set; } }
public sealed class Med2D30 { public List<Med2D31>? Items { get; set; } }
public sealed class Med2D29 { public List<Med2D30>? Items { get; set; } }
public sealed class Med2D28 { public List<Med2D29>? Items { get; set; } }
public sealed class Med2D27 { public List<Med2D28>? Items { get; set; } }
public sealed class Med2D26 { public List<Med2D27>? Items { get; set; } }
public sealed class Med2D25 { public List<Med2D26>? Items { get; set; } }
public sealed class Med2D24 { public List<Med2D25>? Items { get; set; } }
public sealed class Med2D23 { public List<Med2D24>? Items { get; set; } }
public sealed class Med2D22 { public List<Med2D23>? Items { get; set; } }
public sealed class Med2D21 { public List<Med2D22>? Items { get; set; } }
public sealed class Med2D20 { public List<Med2D21>? Items { get; set; } }
public sealed class Med2D19 { public List<Med2D20>? Items { get; set; } }
public sealed class Med2D18 { public List<Med2D19>? Items { get; set; } }
public sealed class Med2D17 { public List<Med2D18>? Items { get; set; } }
public sealed class Med2D16 { public List<Med2D17>? Items { get; set; } }
public sealed class Med2D15 { public List<Med2D16>? Items { get; set; } }
public sealed class Med2D14 { public List<Med2D15>? Items { get; set; } }
public sealed class Med2D13 { public List<Med2D14>? Items { get; set; } }
public sealed class Med2D12 { public List<Med2D13>? Items { get; set; } }
public sealed class Med2D11 { public List<Med2D12>? Items { get; set; } }
public sealed class Med2D10 { public List<Med2D11>? Items { get; set; } }
public sealed class Med2D09 { public List<Med2D10>? Items { get; set; } }
public sealed class Med2D08 { public List<Med2D09>? Items { get; set; } }
public sealed class Med2D07 { public List<Med2D08>? Items { get; set; } }
public sealed class Med2D06 { public List<Med2D07>? Items { get; set; } }
public sealed class Med2D05 { public List<Med2D06>? Items { get; set; } }
public sealed class Med2D04 { public List<Med2D05>? Items { get; set; } }
public sealed class Med2D03 { public List<Med2D04>? Items { get; set; } }
public sealed class Med2D02 { public List<Med2D03>? Items { get; set; } }
public sealed class Med2D01 { public List<Med2D02>? Items { get; set; } }
public sealed class Med2D00 { public List<Med2D01>? Items { get; set; } }

// --- SourceGen Contexts ---

[XmlSourceGenerationOptions(RespectNullableAnnotations = true)]
[XmlSerializable(typeof(Med2Box<string>))]
[XmlSerializable(typeof(Med2NotNullBox<string>))]
[XmlSerializable(typeof(Med2StringBox))]
[XmlSerializable(typeof(Med2NullableStringBox))]
[XmlSerializable(typeof(Med2DisallowDerived))]
public sealed partial class Med2NullableContext : XmlSerializerContext;

[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata, RespectNullableAnnotations = true)]
[XmlSerializable(typeof(Med2Box<string>))]
[XmlSerializable(typeof(Med2NotNullBox<string>))]
[XmlSerializable(typeof(Med2StringBox))]
[XmlSerializable(typeof(Med2NullableStringBox))]
[XmlSerializable(typeof(Med2DisallowDerived))]
public sealed partial class Med2NullableMetadataContext : XmlSerializerContext;

[XmlSourceGenerationOptions(UseDataContractAttributes = true)]
[XmlSerializable(typeof(Med2DcDictHolder))]
[XmlSerializable(typeof(Med2DcRequiredModel))]
public sealed partial class Med2DataContractContext : XmlSerializerContext;

[XmlSourceGenerationOptions(UseDataContractAttributes = true, GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(Med2DcDictHolder))]
[XmlSerializable(typeof(Med2DcRequiredModel))]
public sealed partial class Med2DataContractMetadataContext : XmlSerializerContext;

[XmlSourceGenerationOptions(UseDataContractAttributes = true, RespectNullableAnnotations = true)]
[XmlSerializable(typeof(Med2DcNullableModel))]
[XmlSerializable(typeof(Med2DcStringBox))]
[XmlSerializable(typeof(Med2DcNullableStringBox))]
[XmlSerializable(typeof(Med2DcOuterStrictFirst))]
public sealed partial class Med2DataContractNullableContext : XmlSerializerContext;

[XmlSourceGenerationOptions(UseDataContractAttributes = true, GenerationMode = XmlSourceGenerationMode.Metadata, RespectNullableAnnotations = true)]
[XmlSerializable(typeof(Med2DcNullableModel))]
[XmlSerializable(typeof(Med2DcStringBox))]
[XmlSerializable(typeof(Med2DcNullableStringBox))]
[XmlSerializable(typeof(Med2DcOuterStrictFirst))]
public sealed partial class Med2DataContractNullableMetadataContext : XmlSerializerContext;

[XmlSourceGenerationOptions(RespectNullableAnnotations = true)]
[XmlSerializable(typeof(Med2OuterStrictFirst))]
[XmlSerializable(typeof(Med2OuterNullableFirst))]
public sealed partial class Med2SharedGenericOrderContext : XmlSerializerContext;

[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata, RespectNullableAnnotations = true)]
[XmlSerializable(typeof(Med2OuterStrictFirst))]
[XmlSerializable(typeof(Med2OuterNullableFirst))]
public sealed partial class Med2SharedGenericOrderMetadataContext : XmlSerializerContext;

[XmlSourceGenerationOptions(RespectNullableAnnotations = true)]
[XmlSerializable(typeof(Med2ClassConstrainedBox<string>))]
[XmlSerializable(typeof(Med2BaseConstrainedBox<Med2ConstraintBase>))]
[XmlSerializable(typeof(Med2DerivedBaseConstrained))]
[XmlSerializable(typeof(Med2InterfaceConstrainedBox<string>))]
[XmlSerializable(typeof(Med2DerivedInterfaceConstrained))]
[XmlSerializable(typeof(Med2NullableBaseConstrainedBox<Med2ConstraintBase>))]
[XmlSerializable(typeof(Med2TransitiveConstrainedBox<string, object>))]
[XmlSerializable(typeof(Med2MidConstrainedBox<Med2ConstraintBase>))]
public sealed partial class Med2ConstrainedGenericContext : XmlSerializerContext;

[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata, RespectNullableAnnotations = true)]
[XmlSerializable(typeof(Med2ClassConstrainedBox<string>))]
[XmlSerializable(typeof(Med2BaseConstrainedBox<Med2ConstraintBase>))]
[XmlSerializable(typeof(Med2DerivedBaseConstrained))]
[XmlSerializable(typeof(Med2InterfaceConstrainedBox<string>))]
[XmlSerializable(typeof(Med2DerivedInterfaceConstrained))]
[XmlSerializable(typeof(Med2NullableBaseConstrainedBox<Med2ConstraintBase>))]
[XmlSerializable(typeof(Med2TransitiveConstrainedBox<string, object>))]
[XmlSerializable(typeof(Med2MidConstrainedBox<Med2ConstraintBase>))]
public sealed partial class Med2ConstrainedGenericMetadataContext : XmlSerializerContext;

[XmlSerializable(typeof(Med2FlatStamp))]
public sealed partial class Med2FlatStampContext : XmlSerializerContext;

[XmlSerializable(typeof(Med2Chain1))]
[XmlSerializable(typeof(Med2D00))]
public sealed partial class Med2AcyclicDepthContext : XmlSerializerContext;
