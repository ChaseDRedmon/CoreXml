// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.ComponentModel;
using System.IO;
using System.Text;
using System.Text.Xml.Serialization;
using System.Xml;
using Xunit;
using BclXmlArrayAttribute = System.Xml.Serialization.XmlArrayAttribute;
using BclXmlArrayItemAttribute = System.Xml.Serialization.XmlArrayItemAttribute;
using BclXmlEnumAttribute = System.Xml.Serialization.XmlEnumAttribute;

namespace System.Text.Xml.CoreWCF.Tests
{
    public enum SoapDocumentStatus
    {
        [BclXmlEnum("in-progress")]
        InProgress = 0,
        [BclXmlEnum("final-approved")]
        FinalApproved = 1
    }

    public abstract class SoapAttachmentBase
    {
        public string Id { get; set; }
    }

    public sealed class SoapPdfAttachment : SoapAttachmentBase
    {
        public int Pages { get; set; }
    }

    [XmlRoot("SoapOrder", Namespace = "urn:soap:orders")]
    public sealed class SoapOrderPayload
    {
        [DefaultValue(SoapDocumentStatus.FinalApproved)]
        public SoapDocumentStatus Status { get; set; }

        [BclXmlArray("Attachments", Namespace = "urn:soap:orders")]
        [BclXmlArrayItem("Pdf", typeof(SoapPdfAttachment), Namespace = "urn:soap:orders")]
        public SoapAttachmentBase[] Attachments { get; set; }

        [XmlArray("Grid", Namespace = "urn:soap:orders")]
        [XmlArrayItem("Row", Namespace = "urn:soap:orders", NestingLevel = 0)]
        [XmlArrayItem("Val", Namespace = "urn:soap:orders", NestingLevel = 1)]
        public int[][] Grid { get; set; }
    }

    [XmlSourceGenerationOptions(
        DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault,
        ApplyDefaultValuesOnRead = true)]
    [XmlSerializable(typeof(SoapOrderPayload))]
    public partial class P18Part2CoreWcfContext : XmlSerializerContext
    {
    }

    public sealed class P18EnumArrayCompatTests
    {
        private const string OrderNs = "urn:soap:orders";

        [Fact]
        public void CoreWcf_BclXmlEnum_DefaultValue_And_XmlArrayItem_RoundTrip()
        {
            XmlSerializerOptions partOptions = StxXmlSerializer.GetContextPartOptions(P18Part2CoreWcfContext.Default);
            Assert.True(partOptions.ApplyDefaultValuesOnRead);

            var payload = new SoapOrderPayload
            {
                Status = SoapDocumentStatus.InProgress,
                Attachments = [new SoapPdfAttachment { Id = "A1", Pages = 4 }],
                Grid = [[10, 20], [30]]
            };
            var rootOverride = new XmlRootOverride("SoapOrder", OrderNs, OrderNs);

            using var ms = new MemoryStream();
            using (XmlDictionaryWriter dictWriter = XmlDictionaryWriter.CreateTextWriter(ms, Encoding.UTF8, ownsStream: false))
            {
                var coreWriter = new XmlDictionaryCoreXmlWriter();
                coreWriter.Reset(dictWriter, null, null, null, contentsOnly: false);
                XmlSerializer.Serialize(coreWriter, payload, rootOverride, partOptions);
                coreWriter.Detach();
                dictWriter.Flush();
            }

            string xml = Encoding.UTF8.GetString(ms.ToArray());
            Assert.Contains("<Status>in-progress</Status>", xml, StringComparison.Ordinal);
            Assert.Contains("<Pdf><Pages>4</Pages><Id>A1</Id></Pdf>", xml, StringComparison.Ordinal);
            Assert.Contains("<Row><Val>10</Val><Val>20</Val></Row>", xml, StringComparison.Ordinal);

            ms.Position = 0;
            using XmlDictionaryReader dictReader = XmlDictionaryReader.CreateTextReader(ms, XmlDictionaryReaderQuotas.Max);
            dictReader.MoveToContent();
            var coreReader = new XmlDictionaryCoreXmlReader();
            coreReader.Reset(dictReader, null, null, partOptions);
            var back = XmlSerializer.Deserialize<SoapOrderPayload>(coreReader, rootOverride, partOptions);
            coreReader.Detach();

            Assert.NotNull(back);
            Assert.Equal(SoapDocumentStatus.InProgress, back.Status);
            var pdf = Assert.IsType<SoapPdfAttachment>(Assert.Single(back.Attachments));
            Assert.Equal("A1", pdf.Id);
            Assert.Equal(4, pdf.Pages);
            Assert.Equal(2, back.Grid.Length);
            Assert.Equal([10, 20], back.Grid[0]);
            Assert.Equal([30], back.Grid[1]);

            // Omitted Status hydrates to [DefaultValue(SoapDocumentStatus.FinalApproved)] via ApplyDefaultValuesOnRead
            const string minimalXml = "<SoapOrder xmlns=\"urn:soap:orders\" />";
            using var ms2 = new MemoryStream(Encoding.UTF8.GetBytes(minimalXml));
            using XmlDictionaryReader dictReader2 = XmlDictionaryReader.CreateTextReader(ms2, XmlDictionaryReaderQuotas.Max);
            dictReader2.MoveToContent();
            var coreReader2 = new XmlDictionaryCoreXmlReader();
            coreReader2.Reset(dictReader2, null, null, partOptions);
            var hydrated = XmlSerializer.Deserialize<SoapOrderPayload>(coreReader2, rootOverride, partOptions);
            coreReader2.Detach();
            Assert.NotNull(hydrated);
            Assert.Equal(SoapDocumentStatus.FinalApproved, hydrated.Status);
        }
    }
}
