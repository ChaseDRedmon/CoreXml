// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.IO;
using System.Text;
using System.Xml;
using CoreXml.Mtom;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.CoreWCF.Tests
{
    public sealed class Batch4CoreWcfSecurityHardeningTests
    {
        private const string SecretToken = "SECRET-PHI-12345";

        public sealed class DeepSoapNode
        {
            public string? Label { get; set; }
            public DeepSoapNode? Child { get; set; }
        }

        public sealed class FaultDetailDto
        {
            public string? Code { get; set; }
        }

        private sealed class DummyDtdResolver : IXmlExternalResourceResolver
        {
            public XmlExternalResource? Resolve(XmlExternalResourceRequest request) => null;
        }

        [Test]
        public void Issue1269_CoreWcfReflectionDeserializePart_EnforcesDefaultMaxDepthEvenUnderQuotasMax()
        {
            var sb = new StringBuilder("<node xmlns='http://tempuri.org/'>");
            for (int i = 0; i < 80; i++)
                sb.Append("<Child>");
            sb.Append("<Label>deep</Label>");
            for (int i = 0; i < 80; i++)
                sb.Append("</Child>");
            sb.Append("</node>");

            byte[] utf8 = Encoding.UTF8.GetBytes(sb.ToString());
            using XmlDictionaryReader reader = XmlDictionaryReader.CreateTextReader(utf8, XmlDictionaryReaderQuotas.Max);
            reader.MoveToContent();

            // Must throw XmlException/XmlProcessingException instead of bypassing s_partOptions.MaxDepth (64)
            Exception ex = Should.Throw<Exception>(() =>
                CoreXmlWcfSerializer.DeserializePart(reader, typeof(DeepSoapNode), "node", "http://tempuri.org/"));
            (ex is XmlException or XmlProcessingException).ShouldBeTrue($"Unexpected exception type: {ex.GetType()}");
        }

        [Test]
        public void Issue1279_CoreXmlObjectSerializerAndDeserializePart_ProhibitAllowDtdAndExternalDtdResolver()
        {
            var allowDtd = new XmlSerializerOptions { AllowDtd = true };
            var extDtd = new XmlSerializerOptions { ExternalDtdResolver = new DummyDtdResolver() };

            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() =>
                new CoreXmlObjectSerializer(typeof(FaultDetailDto), serializerOptions: allowDtd));
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() =>
                new CoreXmlObjectSerializer(typeof(FaultDetailDto), serializerOptions: extDtd));

            byte[] xml = Encoding.UTF8.GetBytes("<FaultDetailDto><Code>E1</Code></FaultDetailDto>");
            using (XmlDictionaryReader r1 = XmlDictionaryReader.CreateTextReader(xml, XmlDictionaryReaderQuotas.Max))
            {
                r1.MoveToContent();
                Assert.Throws<NotSupportedException>(() =>
                    CoreXmlWcfSerializer.DeserializePart(r1, typeof(FaultDetailDto), "FaultDetailDto", "", dataContractOptions: allowDtd));
            }
            using (XmlDictionaryReader r2 = XmlDictionaryReader.CreateTextReader(xml, XmlDictionaryReaderQuotas.Max))
            {
                r2.MoveToContent();
                Assert.Throws<NotSupportedException>(() =>
                    CoreXmlWcfSerializer.DeserializePart(r2, typeof(FaultDetailDto), "FaultDetailDto", "", dataContractOptions: extDtd));
            }
        }

        [Test]
        public void Issue1281_XmlDictionaryCoreXmlReader_QuotaScalarErrorsDoNotLeakRawInput()
        {
            var opts = new XmlSerializerOptions { MaxCharactersInDocument = 4096 };
            byte[] badBoolXml = Encoding.UTF8.GetBytes($"<Flag>{SecretToken}</Flag>");
            using (XmlDictionaryReader inner = XmlDictionaryReader.CreateTextReader(badBoolXml, XmlDictionaryReaderQuotas.Max))
            {
                inner.MoveToContent();
                var core = new XmlDictionaryCoreXmlReader();
                core.Reset(inner, opts);
                FormatException ex = ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => core.ReadElementContentAsBoolean());
                ex.Message.ShouldNotContain(SecretToken,Case.Sensitive);
            }

            byte[] badIntXml = Encoding.UTF8.GetBytes($"<Count>{SecretToken}</Count>");
            using (XmlDictionaryReader inner = XmlDictionaryReader.CreateTextReader(badIntXml, XmlDictionaryReaderQuotas.Max))
            {
                inner.MoveToContent();
                var core = new XmlDictionaryCoreXmlReader();
                core.Reset(inner, opts);
                FormatException ex = ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => core.ReadElementContentAsInt());
                ex.Message.ShouldNotContain(SecretToken,Case.Sensitive);
            }

            byte[] badDecXml = Encoding.UTF8.GetBytes($"<Amount>{SecretToken}</Amount>");
            using (XmlDictionaryReader inner = XmlDictionaryReader.CreateTextReader(badDecXml, XmlDictionaryReaderQuotas.Max))
            {
                inner.MoveToContent();
                var core = new XmlDictionaryCoreXmlReader();
                core.Reset(inner, opts);
                FormatException ex = ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => core.ReadElementContentAsDecimal());
                ex.Message.ShouldNotContain(SecretToken,Case.Sensitive);
            }
        }

        [Test]
        public void Issue1287_CoreXmlMtomXmlDictionaryWriter_DefaultsReturnRentedOnDisposeToFalse()
        {
            byte[] payload = new byte[512];
            for (int i = 0; i < payload.Length; i++)
                payload[i] = (byte)((i * 13) + 7);
            byte[] expected = (byte[])payload.Clone();

            var resolver = new XmlInMemoryXopResolver();
            CoreXmlMtomXmlDictionaryWriter mtom;
            using (var ms = new MemoryStream())
            using (var inner = XmlDictionaryWriter.CreateTextWriter(ms, Encoding.UTF8, ownsStream: false))
            {
                // Default constructor parameter must leave rented buffers intact across writer Dispose()
                mtom = new CoreXmlMtomXmlDictionaryWriter(inner, resolver, thresholdBytes: 128);
                using (mtom)
                {
                    mtom.WriteStartElement("Root");
                    mtom.WriteBase64(payload, 0, payload.Length);
                    mtom.WriteEndElement();
                    mtom.Flush();
                }
            }

            try
            {
                string cid = resolver.ContentIds.ShouldHaveSingleItem();
                resolver.TryReadAttachmentBytes(cid, out ReadOnlyMemory<byte> stored).ShouldBeTrue();
                stored.ToArray().ShouldBe(expected);
            }
            finally
            {
                mtom.ReturnRentedBuffers();
            }
        }
    }
}
