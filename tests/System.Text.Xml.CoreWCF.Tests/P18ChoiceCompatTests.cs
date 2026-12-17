using System.Text;
using System.Text.Xml;
using System.Text.Xml.CoreWCF;
using System.Text.Xml.Serialization;
using System.Xml;
using Xunit;
using BclXmlElement = System.Xml.Serialization.XmlElementAttribute;
using BclXmlChoiceIdentifier = System.Xml.Serialization.XmlChoiceIdentifierAttribute;
using BclXmlIgnore = System.Xml.Serialization.XmlIgnoreAttribute;

namespace System.Text.Xml.CoreWCF.Tests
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

        [Fact]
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
                coreWriter.Reset(dictWriter, null, null, null, contentsOnly: false);
                XmlSerializer.Serialize(coreWriter, payload, rootOverride, opts);
                coreWriter.Detach();
                dictWriter.Flush();
            }

            string xml = Encoding.UTF8.GetString(ms.ToArray());
            Assert.Contains("<ExternalUrl>https://example.org/doc/42</ExternalUrl>", xml, StringComparison.Ordinal);

            ms.Position = 0;
            using XmlDictionaryReader dictReader = XmlDictionaryReader.CreateTextReader(ms, XmlDictionaryReaderQuotas.Max);
            dictReader.MoveToContent();
            var coreReader = new XmlDictionaryCoreXmlReader();
            coreReader.Reset(dictReader, null, null, opts);
            var back = XmlSerializer.Deserialize<SoapChoicePayload>(coreReader, rootOverride, opts);
            coreReader.Detach();

            Assert.NotNull(back);
            Assert.Equal("https://example.org/doc/42", back.Item);
            Assert.Equal(SoapChoiceKind.ExternalUrl, back.ItemElementName);
        }
    }
}
