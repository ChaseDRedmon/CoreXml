using System.Text;
using CoreXml;
using CoreXml.CoreWCF;
using CoreXml.Serialization;
using System.Xml;
using BclXmlElement = System.Xml.Serialization.XmlElementAttribute;
using BclXmlChoiceIdentifier = System.Xml.Serialization.XmlChoiceIdentifierAttribute;
using BclXmlIgnore = System.Xml.Serialization.XmlIgnoreAttribute;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.CoreWCF.Tests
{
    public enum SoapChoiceKind
    {
        ReferenceId,
        ExternalUrl
    }

    public sealed class SoapChoicePayload
    {
        [BclXmlElement("ReferenceId", typeof(string))]
        [BclXmlElement("ExternalUrl", typeof(string))]
        [BclXmlChoiceIdentifier("ItemElementName")]
        public string Item { get; set; }

        [BclXmlIgnore]
        public SoapChoiceKind ItemElementName { get; set; }
    }

    [XmlSerializable(typeof(SoapChoicePayload))]
    public partial class SoapChoiceContext : XmlSerializerContext;

    public sealed class P18ChoiceCompatTests
    {
        private const string Ns = "urn:soap:choice";

        [Test]
        public void CoreWcf_ChoiceIdentifier_RoundTrip_ViaXmlDictionaryCoreXmlWriterAndReader()
        {
            var payload = new SoapChoicePayload
            {
                Item = "https://example.org/doc/42",
                ItemElementName = SoapChoiceKind.ExternalUrl
            };

            var opts = new XmlSerializerOptions { TypeInfoResolver = SoapChoiceContext.Default };
            var rootOverride = new XmlRootOverride("ChoiceEnvelope", Ns, Ns);

            using var ms = new MemoryStream();
            using (XmlDictionaryWriter dictWriter = XmlDictionaryWriter.CreateTextWriter(ms, Encoding.UTF8, ownsStream: false))
            {
                var coreWriter = new XmlDictionaryCoreXmlWriter();
                coreWriter.Reset(dictWriter);
                XmlSerializer.Serialize(coreWriter, payload, rootOverride, opts);
                coreWriter.Detach();
                dictWriter.Flush();
            }

            string xml = Encoding.UTF8.GetString(ms.ToArray());
            xml.ShouldContain("<ExternalUrl>https://example.org/doc/42</ExternalUrl>",Case.Sensitive);

            ms.Position = 0;
            using XmlDictionaryReader dictReader = XmlDictionaryReader.CreateTextReader(ms, XmlDictionaryReaderQuotas.Max);
            dictReader.MoveToContent();
            var coreReader = new XmlDictionaryCoreXmlReader();
            coreReader.Reset(dictReader, opts);
            var back = XmlSerializer.Deserialize<SoapChoicePayload>(coreReader, rootOverride, opts);
            coreReader.Detach();

            back.ShouldNotBeNull();
            back.Item.ShouldBe("https://example.org/doc/42");
            back.ItemElementName.ShouldBe(SoapChoiceKind.ExternalUrl);
        }
    }
}
