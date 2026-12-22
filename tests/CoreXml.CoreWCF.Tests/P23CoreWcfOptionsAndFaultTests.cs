// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.IO;
using System.Runtime.Serialization;
using System.Text;
using CoreXml.Mtom;
using CoreXml.Serialization;
using System.Xml;
using Xunit;

namespace CoreXml.CoreWCF.Tests;

[DataContract(Name = "CustomDcFault", Namespace = "urn:test:dc-fault")]
public sealed class P23DataContractFaultDetail
{
    [DataMember(Order = 1)]
    public string Code { get; set; }

    [DataMember(Order = 2)]
    public int Severity { get; set; }
}

[System.Xml.Serialization.XmlRoot("BclXmlFault", Namespace = "urn:test:bcl-fault")]
public sealed class P23BclXmlFaultDetail
{
    [Serialization.XmlAttribute("id")]
    public string Id { get; set; }

    public string Detail { get; set; }
}

[Serialization.XmlRoot("StxXmlFault", Namespace = "urn:test:stx-fault")]
public sealed class P23StxXmlFaultDetail
{
    [Serialization.XmlAttribute("category")]
    public string Category { get; set; }

    public string Reason { get; set; }
}

public sealed class P23TrackedOrder
{
    [Serialization.XmlAttribute("id")]
    public string Id { get; set; }

    public string Name { get; set; }

    public int Count { get; set; }
}

[XmlSerializable(typeof(P23StxXmlFaultDetail))]
[XmlSerializable(typeof(P23TrackedOrder))]
public partial class P23CoreWcfTestContext : XmlSerializerContext;

public sealed class P23CoreWcfOptionsAndFaultTests
{
    private sealed class TrackingContext : P23CoreWcfTestContext
    {
        public int TrySerializeWithOverrideCalls { get; private set; }
        public int TrySerializeCoreCalls { get; private set; }
        public int TryDeserializeWithOverrideCalls { get; private set; }
        public int TryDeserializeCoreCalls { get; private set; }

        public TrackingContext(XmlSerializerOptions options = null)
            : base(options ?? new XmlSerializerOptions())
        {
        }

        public override bool TrySerialize(Type type, object value, CoreXmlWriter writer, XmlRootOverride rootOverride)
        {
            TrySerializeWithOverrideCalls++;
            return base.TrySerialize(type, value, writer, rootOverride);
        }

        public override bool TrySerialize(Type type, object value, CoreXmlWriter writer)
        {
            TrySerializeCoreCalls++;
            return base.TrySerialize(type, value, writer);
        }

        public override bool TryDeserialize(Type type, CoreXmlReader reader, XmlRootOverride rootOverride, out object value)
        {
            TryDeserializeWithOverrideCalls++;
            return base.TryDeserialize(type, reader, rootOverride, out value);
        }

        public override bool TryDeserialize(Type type, CoreXmlReader reader, out object value)
        {
            TryDeserializeCoreCalls++;
            return base.TryDeserialize(type, reader, out value);
        }
    }

    private sealed class StubDtdResolver : IXmlExternalResourceResolver
    {
        public XmlExternalResource Resolve(XmlExternalResourceRequest request) => null;
    }

    [Fact]
    public void GetContextPartOptions_And_WithReferenceHandler_PreserveAllSourceOptionsAndEnforceSoapInvariants()
    {
        var xopResolver = new XmlInMemoryXopResolver();
        const string baseUri = "https://example.org/base/";
        var discriminator = new XmlExpandedName("kind", "urn:custom:disc");
        var source = new XmlSerializerOptions
        {
            XmlVersion = XmlVersion.Xml11,
            XopResolver = xopResolver,
            MtomThresholdBytes = 2048,
            DefaultBufferSize = 32768,
            EncodingProvider = CodePagesEncodingProvider.Instance,
            AllowLatin1AndWindows1252 = true,
            AllowAdditionalEncodings = true,
            BaseUri = baseUri,
            TypeDiscriminatorAttribute = discriminator,
            IgnoreReferenceCycles = true,
            MaxDepth = 19,
            MaxCharactersInDocument = 4096,
            WriteIndented = true,
            AllowDtd = true,
            ExternalDtdResolver = new StubDtdResolver(),
        };
        var context = new P23CoreWcfTestContext(source);

        XmlSerializerOptions partOptions = CoreXmlWcfSerializer.GetContextPartOptions(context);
        AssertPreserved(partOptions, expectedRefHandler: null, expectedIgnoreCycles: true);

        XmlSerializerOptions refOptions = CoreXmlWcfSerializer.CreateContextPartOptionsWithReferenceHandler(
            context, XmlReferenceHandler.Preserve);
        AssertPreserved(refOptions, XmlReferenceHandler.Preserve, expectedIgnoreCycles: false);

        void AssertPreserved(XmlSerializerOptions opts, XmlReferenceHandler expectedRefHandler, bool expectedIgnoreCycles)
        {
            Assert.True(opts.IsReadOnly);
            Assert.Same(context, opts.TypeInfoResolver);
            Assert.True(opts.UseXsiTypeDiscriminator);
            Assert.Null(opts.TypeDiscriminatorAttribute);
            Assert.False(opts.WriteIndented);
            Assert.False(opts.AllowDtd);
            Assert.Null(opts.ExternalDtdResolver);
            Assert.Equal(XmlVersion.Xml11, opts.XmlVersion);
            Assert.Same(xopResolver, opts.XopResolver);
            Assert.Equal(2048, opts.MtomThresholdBytes);
            Assert.Equal(32768, opts.DefaultBufferSize);
            Assert.Same(CodePagesEncodingProvider.Instance, opts.EncodingProvider);
            Assert.True(opts.AllowLatin1AndWindows1252);
            Assert.True(opts.AllowAdditionalEncodings);
            Assert.Equal(baseUri, opts.BaseUri);
            Assert.Equal(19, opts.MaxDepth);
            Assert.Equal(4096, opts.MaxCharactersInDocument);
            Assert.Equal(expectedIgnoreCycles, opts.IgnoreReferenceCycles);
            Assert.Same(expectedRefHandler, opts.ReferenceHandler);
        }
    }

    [Fact]
    public void StxXmlObjectSerializer_ResolvesRootNamesViaXmlTypeInfoAndStreamsWriteObjectContent()
    {
        var dcSerializer = new CoreXmlObjectSerializer(typeof(P23DataContractFaultDetail), useDataContract: true);
        Assert.Equal("CustomDcFault", dcSerializer.RootName);
        Assert.Equal("urn:test:dc-fault", dcSerializer.RootNamespace);

        var bclSerializer = new CoreXmlObjectSerializer(typeof(P23BclXmlFaultDetail));
        Assert.Equal("BclXmlFault", bclSerializer.RootName);
        Assert.Equal("urn:test:bcl-fault", bclSerializer.RootNamespace);

        var ctxSerializer = new CoreXmlObjectSerializer(
            typeof(P23StxXmlFaultDetail),
            serializerContext: P23CoreWcfTestContext.Default);
        Assert.Equal("StxXmlFault", ctxSerializer.RootName);
        Assert.Equal("urn:test:stx-fault", ctxSerializer.RootNamespace);

        var scalarSerializer = new CoreXmlObjectSerializer(typeof(string));
        Assert.Equal("String", scalarSerializer.RootName);
        Assert.Equal(string.Empty, scalarSerializer.RootNamespace);

        // Verify WriteStartObject + WriteObjectContent + WriteEndObject round-trips attributes and child elements.
        var dcInput = new P23DataContractFaultDetail { Code = "ERR-42", Severity = 3 };
        var dcRoundTrip = RoundTripContent(dcSerializer, dcInput);
        Assert.Equal("ERR-42", dcRoundTrip.Code);
        Assert.Equal(3, dcRoundTrip.Severity);

        var bclInput = new P23BclXmlFaultDetail { Id = "F-9", Detail = "Validation failed" };
        var bclRoundTrip = RoundTripContent(bclSerializer, bclInput);
        Assert.Equal("F-9", bclRoundTrip.Id);
        Assert.Equal("Validation failed", bclRoundTrip.Detail);

        var stxInput = new P23StxXmlFaultDetail { Category = "Clinical", Reason = "Missing patient id" };
        var stxRoundTrip = RoundTripContent(ctxSerializer, stxInput);
        Assert.Equal("Clinical", stxRoundTrip.Category);
        Assert.Equal("Missing patient id", stxRoundTrip.Reason);

        // Verify null graph writes xsi:nil="true" inside the caller's open element.
        using var nilStream = new MemoryStream();
        using (XmlDictionaryWriter writer = XmlDictionaryWriter.CreateTextWriter(nilStream, Encoding.UTF8, ownsStream: false))
        {
            bclSerializer.WriteStartObject(writer, null);
            bclSerializer.WriteObjectContent(writer, null);
            bclSerializer.WriteEndObject(writer);
            writer.Flush();
        }
        nilStream.Position = 0;
        using XmlDictionaryReader nilReader = XmlDictionaryReader.CreateTextReader(nilStream, XmlDictionaryReaderQuotas.Max);
        Assert.Null(bclSerializer.ReadObject(nilReader, verifyObjectName: true));

        static T RoundTripContent<T>(CoreXmlObjectSerializer serializer, T value)
        {
            using var ms = new MemoryStream();
            using (XmlDictionaryWriter writer = XmlDictionaryWriter.CreateTextWriter(ms, Encoding.UTF8, ownsStream: false))
            {
                serializer.WriteStartObject(writer, value);
                serializer.WriteObjectContent(writer, value);
                serializer.WriteEndObject(writer);
                writer.Flush();
            }

            ms.Position = 0;
            using XmlDictionaryReader reader = XmlDictionaryReader.CreateTextReader(ms, XmlDictionaryReaderQuotas.Max);
            Assert.True(serializer.IsStartObject(reader));
            return (T)serializer.ReadObject(reader, verifyObjectName: true);
        }
    }

    [Fact]
    public void StxXmlSerializer_PartWriteAndRead_DispatchesViaUpstreamXmlRootOverrideFastPath()
    {
        const string contractNs = "http://tempuri.org/orders";
        var context = new TrackingContext();
        var part = new CoreXmlWcfSerializer.PartInfo("orderPayload", typeof(P23TrackedOrder), 0, contractNs, contractNs);
        var input = new P23TrackedOrder { Id = "A-100", Name = "Widget", Count = 12 };

        using var ms = new MemoryStream();
        using (XmlDictionaryWriter writer = XmlDictionaryWriter.CreateTextWriter(ms, Encoding.UTF8, ownsStream: false))
        {
            CoreXmlWcfSerializer.WritePart(writer, input, part, context, contentsOnly: false);
            writer.Flush();
        }

        Assert.Equal(1, context.TrySerializeWithOverrideCalls);
        Assert.Equal(1, context.TrySerializeCoreCalls);

        ms.Position = 0;
        using XmlDictionaryReader reader = XmlDictionaryReader.CreateTextReader(ms, XmlDictionaryReaderQuotas.Max);
        reader.MoveToContent();
        var parsed = (P23TrackedOrder)CoreXmlWcfSerializer.DeserializePart(
            reader, typeof(P23TrackedOrder), "orderPayload", contractNs, context);

        Assert.Equal(1, context.TryDeserializeWithOverrideCalls);
        Assert.Equal(1, context.TryDeserializeCoreCalls);
        Assert.NotNull(parsed);
        Assert.Equal("A-100", parsed.Id);
        Assert.Equal("Widget", parsed.Name);
        Assert.Equal(12, parsed.Count);
    }
}
