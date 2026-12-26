// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.ComponentModel;
using System.IO;
using System.Text;
using CoreXml.Serialization;
using System.Xml;
using BclXmlArrayAttribute = System.Xml.Serialization.XmlArrayAttribute;
using BclXmlArrayItemAttribute = System.Xml.Serialization.XmlArrayItemAttribute;
using BclXmlEnumAttribute = System.Xml.Serialization.XmlEnumAttribute;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.CoreWCF.Tests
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

        [Test]
        public void CoreWcf_BclXmlEnum_DefaultValue_And_XmlArrayItem_RoundTrip()
        {
            XmlSerializerOptions partOptions = CoreXmlWcfSerializer.GetContextPartOptions(P18Part2CoreWcfContext.Default);
            partOptions.ApplyDefaultValuesOnRead.ShouldBeTrue();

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
                coreWriter.Reset(dictWriter);
                XmlSerializer.Serialize(coreWriter, payload, rootOverride, partOptions);
                coreWriter.Detach();
                dictWriter.Flush();
            }

            string xml = Encoding.UTF8.GetString(ms.ToArray());
            xml.ShouldContain("<Status>in-progress</Status>",Case.Sensitive);
            xml.ShouldContain("<Pdf><Pages>4</Pages><Id>A1</Id></Pdf>",Case.Sensitive);
            xml.ShouldContain("<Row><Val>10</Val><Val>20</Val></Row>",Case.Sensitive);

            ms.Position = 0;
            using XmlDictionaryReader dictReader = XmlDictionaryReader.CreateTextReader(ms, XmlDictionaryReaderQuotas.Max);
            dictReader.MoveToContent();
            var coreReader = new XmlDictionaryCoreXmlReader();
            coreReader.Reset(dictReader, partOptions);
            var back = XmlSerializer.Deserialize<SoapOrderPayload>(coreReader, rootOverride, partOptions);
            coreReader.Detach();

            back.ShouldNotBeNull();
            back.Status.ShouldBe(SoapDocumentStatus.InProgress);
            var pdf = back.Attachments.ShouldHaveSingleItem().ShouldBeOfType<SoapPdfAttachment>();
            pdf.Id.ShouldBe("A1");
            pdf.Pages.ShouldBe(4);
            back.Grid.Length.ShouldBe(2);
            back.Grid[0].ShouldBe([10, 20]);
            back.Grid[1].ShouldBe([30]);

            // Omitted Status hydrates to [DefaultValue(SoapDocumentStatus.FinalApproved)] via ApplyDefaultValuesOnRead
            const string minimalXml = "<SoapOrder xmlns=\"urn:soap:orders\" />";
            using var ms2 = new MemoryStream(Encoding.UTF8.GetBytes(minimalXml));
            using XmlDictionaryReader dictReader2 = XmlDictionaryReader.CreateTextReader(ms2, XmlDictionaryReaderQuotas.Max);
            dictReader2.MoveToContent();
            var coreReader2 = new XmlDictionaryCoreXmlReader();
            coreReader2.Reset(dictReader2, partOptions);
            var hydrated = XmlSerializer.Deserialize<SoapOrderPayload>(coreReader2, rootOverride, partOptions);
            coreReader2.Detach();
            hydrated.ShouldNotBeNull();
            hydrated.Status.ShouldBe(SoapDocumentStatus.FinalApproved);
        }
    }
}
