using System.Buffers;
using System.Text;
using System.Text.Xml.Serialization;
using Xunit;

namespace System.Text.Xml.Tests;

public sealed class RootOverrideFastOrder
{
    [XmlAttribute("code")]
    public string? Code { get; set; }

    public string? Customer { get; set; }

    public int Quantity { get; set; }

    public RootOverrideFastAddress? ShipTo { get; set; }
}

public sealed class RootOverrideFastAddress
{
    public string? City { get; set; }

    public string? PostalCode { get; set; }
}

[XmlRoot("QualifiedOrder", Namespace = "urn:native:order")]
public sealed class RootOverrideQualifiedOrder
{
    [XmlElement("Id", Namespace = "urn:native:order")]
    public int Id { get; set; }

    [XmlElement("Note", Namespace = "urn:native:order")]
    public string? Note { get; set; }
}

[XmlSerializable(typeof(RootOverrideFastOrder))]
[XmlSerializable(typeof(RootOverrideFastAddress))]
[XmlSerializable(typeof(RootOverrideQualifiedOrder))]
public partial class RootOverrideFastPathContext : XmlSerializerContext;

[XmlSerializable(typeof(RootOverrideFastAddress))]
public sealed partial class FlatAddressOnlyFastPathContext : XmlSerializerContext;

public sealed class XmlRootOverrideFastPathTests
{
    private const string ContractNs = "http://example.org/soap/order";

    private sealed class TrackingFastContext : RootOverrideFastPathContext
    {
        public int TrySerializeWithOverrideCalls { get; private set; }
        public int TrySerializeCoreCalls { get; private set; }
        public int TryDeserializeWithOverrideCalls { get; private set; }
        public int TryDeserializeCoreCalls { get; private set; }

        public TrackingFastContext(XmlSerializerOptions? options = null)
            : base(options ?? new XmlSerializerOptions())
        {
        }

        public override bool TrySerialize(Type type, object? value, CoreXmlWriter writer, XmlRootOverride rootOverride)
        {
            TrySerializeWithOverrideCalls++;
            return base.TrySerialize(type, value, writer, rootOverride);
        }

        public override bool TrySerialize(Type type, object? value, CoreXmlWriter writer)
        {
            TrySerializeCoreCalls++;
            return base.TrySerialize(type, value, writer);
        }

        public override bool TryDeserialize(Type type, CoreXmlReader reader, XmlRootOverride rootOverride, out object? value)
        {
            TryDeserializeWithOverrideCalls++;
            return base.TryDeserialize(type, reader, rootOverride, out value);
        }

        public override bool TryDeserialize(Type type, CoreXmlReader reader, out object? value)
        {
            TryDeserializeCoreCalls++;
            return base.TryDeserialize(type, reader, out value);
        }
    }

    [Fact]
    public void UnqualifiedGraph_RootAndDefaultNamespaceOverride_UsesContextFastPathAndMatchesReflection()
    {
        var context = new TrackingFastContext();
        var input = new RootOverrideFastOrder
        {
            Code = "ORD-7",
            Customer = "Ada",
            Quantity = 3,
            ShipTo = new RootOverrideFastAddress { City = "Boston", PostalCode = "02110" }
        };
        var rootOverride = new XmlRootOverride("SubmitOrder", ContractNs, defaultElementNamespace: ContractNs);

        string fastXml = XmlSerializer.Serialize(input, rootOverride, context);
        string generalXml = XmlSerializer.Serialize(input, rootOverride);

        Assert.Equal(1, context.TrySerializeWithOverrideCalls);
        Assert.Equal(1, context.TrySerializeCoreCalls);
        Assert.Equal(generalXml, fastXml);

        RootOverrideFastOrder? roundTripped = XmlSerializer.Deserialize<RootOverrideFastOrder>(fastXml, rootOverride, context);
        Assert.Equal(1, context.TryDeserializeWithOverrideCalls);
        Assert.Equal(1, context.TryDeserializeCoreCalls);
        Assert.NotNull(roundTripped);
        Assert.Equal("ORD-7", roundTripped!.Code);
        Assert.Equal("Ada", roundTripped.Customer);
        Assert.Equal(3, roundTripped.Quantity);
        Assert.NotNull(roundTripped.ShipTo);
        Assert.Equal("Boston", roundTripped.ShipTo!.City);
        Assert.Equal("02110", roundTripped.ShipTo.PostalCode);
    }

    [Fact]
    public void QualifiedGraph_RootRenameOverride_UsesContextFastPathWithoutRewritingChildNamespaces()
    {
        var context = new TrackingFastContext();
        var input = new RootOverrideQualifiedOrder { Id = 42, Note = "Urgent" };
        var rootOverride = new XmlRootOverride("WrappedOrder", "urn:soap:wire", defaultElementNamespace: "urn:soap:wire");

        string xml = XmlSerializer.Serialize(input, rootOverride, context);
        Assert.Equal(1, context.TrySerializeWithOverrideCalls);
        Assert.Equal(1, context.TrySerializeCoreCalls);
        Assert.Contains("WrappedOrder", xml, StringComparison.Ordinal);
        Assert.Contains("urn:soap:wire", xml, StringComparison.Ordinal);
        Assert.Contains("urn:native:order", xml, StringComparison.Ordinal);

        RootOverrideQualifiedOrder? back = XmlSerializer.Deserialize<RootOverrideQualifiedOrder>(xml, rootOverride, context);
        Assert.Equal(1, context.TryDeserializeWithOverrideCalls);
        Assert.Equal(1, context.TryDeserializeCoreCalls);
        Assert.NotNull(back);
        Assert.Equal(42, back!.Id);
        Assert.Equal("Urgent", back.Note);
    }

    [Fact]
    public void OmitRootElement_UsesContextFastPathDirectlyIntoCallerElement()
    {
        var context = new TrackingFastContext();
        var input = new RootOverrideFastOrder
        {
            Code = "HDR-1",
            Customer = "Grace",
            Quantity = 9,
            ShipTo = new RootOverrideFastAddress { City = "Seattle", PostalCode = "98101" }
        };
        var rootOverride = new XmlRootOverride(
            rootName: "HeaderPart",
            rootNamespace: ContractNs,
            defaultElementNamespace: ContractNs,
            omitRootElement: true);

        var buffer = new ArrayBufferWriter<byte>();
        using (CoreXmlWriter writer = new XmlSerializerOptions().CreateCandidateWriter(buffer))
        {
            writer.WriteStartElement("HeaderPart", ContractNs);
            XmlSerializer.Serialize(writer, input, rootOverride, context);
            writer.WriteEndElement();
            writer.Flush();
        }

        Assert.Equal(1, context.TrySerializeWithOverrideCalls);
        Assert.Equal(1, context.TrySerializeCoreCalls);

        string xml = Encoding.UTF8.GetString(buffer.WrittenSpan);
        RootOverrideFastOrder? parsed = XmlSerializer.Deserialize<RootOverrideFastOrder>(
            xml,
            new XmlRootOverride("HeaderPart", ContractNs, defaultElementNamespace: ContractNs),
            context);
        Assert.NotNull(parsed);
        Assert.Equal("HDR-1", parsed!.Code);
        Assert.Equal("Grace", parsed.Customer);
        Assert.Equal(9, parsed.Quantity);
        Assert.Equal("Seattle", parsed.ShipTo?.City);
    }

    [Fact]
    public void MismatchedRootOrTrailingContent_ThrowsExpectedProcessingException()
    {
        var context = new TrackingFastContext();
        var rootOverride = new XmlRootOverride("ExpectedRoot", ContractNs, defaultElementNamespace: ContractNs);

        Assert.Throws<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<RootOverrideFastOrder>(
                $"<WrongRoot xmlns='{ContractNs}'><Customer>Ada</Customer></WrongRoot>",
                rootOverride,
                context));

        Assert.Throws<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<RootOverrideFastOrder>(
                $"<ExpectedRoot xmlns='{ContractNs}'><Customer>Ada</Customer></ExpectedRoot><Extra/>",
                rootOverride,
                context));
    }

    [Fact]
    public void UnqualifiedChildElement_IsNotMatchedWhenDefaultElementNamespaceIsActive()
    {
        var context = new TrackingFastContext();
        var rootOverride = new XmlRootOverride("SubmitOrder", ContractNs, defaultElementNamespace: ContractNs);
        string wire = $"<SubmitOrder xmlns='{ContractNs}'><Customer xmlns=''>Sneaky</Customer><Quantity>5</Quantity></SubmitOrder>";

        RootOverrideFastOrder? parsed = XmlSerializer.Deserialize<RootOverrideFastOrder>(wire, rootOverride, context);
        Assert.Equal(1, context.TryDeserializeCoreCalls);
        Assert.NotNull(parsed);
        Assert.Null(parsed!.Customer);
        Assert.Equal(5, parsed.Quantity);
    }

    [Fact]
    public void IncompatibleOptionsCopy_BypassesContextFastPath()
    {
        var context = new TrackingFastContext(new XmlSerializerOptions { IgnoreNullValues = false });
        var modifiedOptions = new XmlSerializerOptions(context.Options)
        {
            TypeInfoResolver = context,
            IgnoreNullValues = true,
        };
        var input = new RootOverrideFastOrder { Customer = null, Quantity = 7 };
        var rootOverride = new XmlRootOverride("SubmitOrder", ContractNs, defaultElementNamespace: ContractNs);

        string xml = XmlSerializer.Serialize(input, rootOverride, modifiedOptions);

        Assert.Equal(0, context.TrySerializeWithOverrideCalls);
        Assert.Equal(0, context.TrySerializeCoreCalls);
        Assert.DoesNotContain("Customer", xml, StringComparison.Ordinal);
        Assert.Contains("<Quantity>7</Quantity>", xml, StringComparison.Ordinal);
    }

    [Fact]
    public void OmitRootElement_WithPreserveReferences_WritesReferenceIdIntoCallerElement()
    {
        var options = new XmlSerializerOptions { ReferenceHandler = XmlReferenceHandler.Preserve };
        var input = new RootOverrideFastOrder { Code = "REF-1", Customer = "Ada", Quantity = 2 };
        var rootOverride = new XmlRootOverride("OrderPart", ContractNs, defaultElementNamespace: ContractNs, omitRootElement: true);

        var buffer = new ArrayBufferWriter<byte>();
        using (CoreXmlWriter writer = options.CreateCandidateWriter(buffer))
        {
            writer.WriteStartElement("OrderPart", ContractNs);
            XmlSerializer.Serialize(writer, input, rootOverride, options);
            writer.WriteEndElement();
            writer.Flush();
        }

        string xml = Encoding.UTF8.GetString(buffer.WrittenSpan);
        Assert.Contains("code=\"REF-1\"", xml, StringComparison.Ordinal);
        Assert.Contains("z:id=\"1\"", xml, StringComparison.Ordinal);
        RootOverrideFastOrder? parsed = XmlSerializer.Deserialize<RootOverrideFastOrder>(
            xml,
            new XmlRootOverride("OrderPart", ContractNs, defaultElementNamespace: ContractNs),
            options);
        Assert.NotNull(parsed);
        Assert.Equal("REF-1", parsed!.Code);
        Assert.Equal("Ada", parsed.Customer);
        Assert.Equal(2, parsed.Quantity);
    }

    [Fact]
    public void MismatchedUseXsiTypeDiscriminatorOptions_StillEnforcesNestedDiscriminatorValidationOnRead()
    {
        var context = new TrackingFastContext();
        var xsiOptions = new XmlSerializerOptions(context.Options)
        {
            TypeInfoResolver = context,
            UseXsiTypeDiscriminator = true,
        };
        var rootOverride = new XmlRootOverride("SubmitOrder", ContractNs, defaultElementNamespace: ContractNs);

        // Nested complex element with unknown xsi:type must throw just like ReadRootCore.
        string unknownNestedDiscriminator =
            $"<SubmitOrder xmlns='{ContractNs}' xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance'>" +
            "<ShipTo xsi:type='Bogus'><City>Boston</City></ShipTo></SubmitOrder>";
        Assert.Throws<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<RootOverrideFastOrder>(unknownNestedDiscriminator, rootOverride, xsiOptions));

        // Nested complex element with matching self xsi:type succeeds via the fast path.
        string matchingNestedDiscriminator =
            $"<SubmitOrder xmlns='{ContractNs}' xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance'>" +
            "<ShipTo xsi:type='RootOverrideFastAddress'><City>Boston</City><PostalCode>02110</PostalCode></ShipTo></SubmitOrder>";
        RootOverrideFastOrder? matchedOrder = XmlSerializer.Deserialize<RootOverrideFastOrder>(matchingNestedDiscriminator, rootOverride, xsiOptions);
        Assert.NotNull(matchedOrder?.ShipTo);
        Assert.Equal("Boston", matchedOrder!.ShipTo!.City);
        Assert.Equal("02110", matchedOrder.ShipTo.PostalCode);

        // Nested nil element carrying xsi:type must throw on both nested and flat graphs.
        string nestedNilWithType =
            $"<SubmitOrder xmlns='{ContractNs}' xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance'>" +
            "<Customer xsi:nil='true' xsi:type='string'/></SubmitOrder>";
        Assert.Throws<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<RootOverrideFastOrder>(nestedNilWithType, rootOverride, xsiOptions));

        var flatOverride = new XmlRootOverride("AddressPart", ContractNs, defaultElementNamespace: ContractNs);
        string flatNilWithType =
            $"<AddressPart xmlns='{ContractNs}' xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance'>" +
            "<City xsi:nil='true' xsi:type='string'/></AddressPart>";
        Assert.Throws<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<RootOverrideFastAddress>(flatNilWithType, flatOverride, xsiOptions));

        // Unmapped child element with xsi:nil + xsi:type is skipped under UnmappedMemberHandling.Skip.
        string unmappedNilWithType =
            $"<AddressPart xmlns='{ContractNs}' xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance'>" +
            "<Unknown xsi:nil='true' xsi:type='string'/><City>Boston</City><PostalCode>02110</PostalCode></AddressPart>";
        RootOverrideFastAddress? skippedOk = XmlSerializer.Deserialize<RootOverrideFastAddress>(unmappedNilWithType, flatOverride, xsiOptions);
        Assert.NotNull(skippedOk);
        Assert.Equal("Boston", skippedOk!.City);
        Assert.Equal("02110", skippedOk.PostalCode);

        // Caller-owned CoreXmlReader with a sibling carrying xsi:nil + xsi:type must not fail while reading part1.
        string wrappedSiblings =
            $"<Wrapper xmlns='{ContractNs}' xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance'>" +
            "<AddressPart><City>Denver</City></AddressPart><Sibling xsi:nil='true' xsi:type='string'/></Wrapper>";
        using (CoreXmlReader reader = xsiOptions.CreateReader(new System.IO.StringReader(wrappedSiblings)))
        {
            reader.MoveToContent();
            reader.ReadStartElement();
            reader.MoveToContent();
            RootOverrideFastAddress? firstPart = XmlSerializer.Deserialize<RootOverrideFastAddress>(reader, flatOverride, xsiOptions);
            Assert.NotNull(firstPart);
            Assert.Equal("Denver", firstPart!.City);
            Assert.Equal("Sibling", reader.LocalName);
        }

        // Flat attribute-less context itself configured with UseXsiTypeDiscriminator = true must enforce nil discriminator rejection.
        var flatXsiCtx = new FlatAddressOnlyFastPathContext(new XmlSerializerOptions { UseXsiTypeDiscriminator = true });
        Assert.Throws<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<RootOverrideFastAddress>(flatNilWithType, flatOverride, flatXsiCtx));

        // Flat attribute-less context configured with TypeDiscriminatorAttribute must enforce custom discriminator on nil elements.
        var flatCustomDiscCtx = new FlatAddressOnlyFastPathContext(new XmlSerializerOptions
        {
            TypeDiscriminatorAttribute = new XmlExpandedName("kind", "urn:disc"),
        });
        string customNilWithDisc =
            $"<AddressPart xmlns='{ContractNs}' xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xmlns:d='urn:disc'>" +
            "<City xsi:nil='true' d:kind='string'/></AddressPart>";
        Assert.Throws<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<RootOverrideFastAddress>(customNilWithDisc, flatOverride, flatCustomDiscCtx));
        string rootNilWithCustomDisc =
            $"<AddressPart xmlns='{ContractNs}' xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xmlns:d='urn:disc' xsi:nil='true' d:kind='string'/>";
        Assert.Throws<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<RootOverrideFastAddress>(rootNilWithCustomDisc, flatOverride, flatCustomDiscCtx));
    }
}
