using System.Text;
using System.Xml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.CoreWCF.Tests;

public sealed class SoapInputTests
{
    [TestCase(11)]
    [TestCase(12)]
    public async Task Body_conversion_failures_are_client_faults_and_never_reach_the_service(int soap)
    {
        var service = new InputService();
        await using var host = SoapInputHost.Create(soap, service);
        await host.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(host.Urls.Single()) };
        foreach (string operation in new[] { "Read", "Generated" })
        {
            const string valid = SoapInputHost.Valid;
            await Send(valid, sender: null);
            foreach (string invalid in new[]
            {
                valid.Replace("<count>2", "<count>2147483648"),
                valid.Replace("<count>2</count>", "<count xsi:nil=\"true\"/>"),
                valid.Replace("<state>Yes", "<state>private-input"),
                valid.Replace("<State>Yes", "<State>private-input"),
                valid.Replace(">1.2<", ">1<"),
                valid.Replace("<Number>3", "<Number>2147483648"),
                valid.Replace("<Number>3", "<Number>private-input"),
                valid.Replace("</payload>", "<Unknown/></payload>"),
                valid.Replace("AQIDBA==", "AQIDBAU=")
            })
                await Send(invalid, sender: true);
            await Send(valid.Replace("<count>2", "<count>-1"), sender: false);
            await Send(valid, sender: null);

            async Task Send(string parts, bool? sender)
            {
                int before = service.Calls;
                using var request = SoapInputHost.Request(soap, operation, parts);
                using var reply = await client.SendAsync(request);
                byte[] body = await reply.Content.ReadAsByteArrayAsync();
                SoapInputHost.Check(soap, operation, reply.StatusCode, body, sender);
                service.Calls.ShouldBe(before + (sender == true ? 0 : 1));
            }
        }
        await host.StopAsync();
    }

    [Test]
    public void Rebuilt_and_collection_options_retain_limits_without_sharing_mutable_state()
    {
        var source = new XmlSerializerOptions { MaxDepth = 7, MaxCharactersInDocument = 65, MaxCharactersFromEntities = 11 };
        var context = new InputContractContext(source);
        var partOptions = CoreXmlWcfSerializer.GetContextPartOptions(context);
        CoreXmlWcfSerializer.GetContextPartOptions(context).ShouldBeSameAs(partOptions);
        CoreXmlWcfSerializer.GetContextPartOptions(new InputContractContext(new XmlSerializerOptions())).ShouldNotBeSameAs(partOptions);
        partOptions.MaxDepth.ShouldBe(7);
        partOptions.MaxCharactersInDocument.ShouldBe(65);
        partOptions.MaxCharactersFromEntities.ShouldBe(11);
        partOptions.IsReadOnly.ShouldBeTrue();
    }

    [Test]
    public void Part_limits_reach_the_reader_and_do_not_survive_reuse()
    {
        const string wire = "<Changed xmlns='urn:dest'><Text>12345</Text></Changed>";
        InputEnvelope Decode(int maxDepth, int maxChars)
        {
            var context = new InputContractContext(new XmlSerializerOptions
                { MaxDepth = maxDepth, MaxCharactersInDocument = maxChars });
            using var reader = Text(wire);
            return (InputEnvelope)CoreXmlWcfSerializer.DeserializePart(reader, typeof(InputEnvelope), "Changed", "urn:dest", context);
        }
        ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => Decode(1, 100));
        ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => Decode(3, 4));
        Decode(3, 100).Text.ShouldBe("12345");
    }
    [TestCase(false,false)]
    [TestCase(true,false)]
    [TestCase(false,true)]
    [TestCase(true,true)]
    public void Binary_limit_applies_across_chunks_on_text_and_binary_readers(bool binary, bool element)
    {
        var adapter = new XmlDictionaryCoreXmlReader();
        foreach (int length in new[] { 10, 11, 10 })
        {
            byte[] data = Enumerable.Range(0, length).Select(i => (byte)i).ToArray();
            using var stream = new MemoryStream();
            using (var writer = binary ? XmlDictionaryWriter.CreateBinaryWriter(stream, null, null, false)
                : XmlDictionaryWriter.CreateTextWriter(stream, Encoding.UTF8, false))
            {
                writer.WriteStartElement("Blob");
                writer.WriteBase64(data, 0, data.Length);
                writer.WriteEndElement();
            }
            var quotas = new XmlDictionaryReaderQuotas { MaxArrayLength = 10 };
            using var reader = binary ? XmlDictionaryReader.CreateBinaryReader(stream.ToArray(), quotas)
                : XmlDictionaryReader.CreateTextReader(stream.ToArray(), quotas);
            reader.MoveToContent();
            adapter.Reset(reader);
            if (!element) adapter.Read().ShouldBeTrue();
            byte[] result = new byte[16];
            int Read(int offset, int count) => element
                ? adapter.ReadElementContentAsBase64(result, offset, count)
                : adapter.ReadContentAsBase64(result, offset, count);
            void Drain()
            {
                int total = 0, read;
                while ((read = Read(total, 3)) > 0)
                {
                    total += read;
                    Read(total, 0).ShouldBe(0);
                }
                result[..total].ShouldBe(data);
            }
            if (length > 10) ShouldlyTestExtensions.ShouldThrowExact<XmlException>(Drain);
            else Drain();
            adapter.Detach();
        }
    }
    [TestCase(typeof(byte[]))]
    [TestCase(typeof(Memory<byte>))]
    [TestCase(typeof(ReadOnlyMemory<byte>))]
    public void Top_level_binary_values_obey_dictionary_quotas(Type type)
    {
        using var reader = Text("<Blob>AQIDBAU=</Blob>", maxArray: 4);
        Assert.Throws<XmlException>(() => CoreXmlWcfSerializer.DeserializePart(reader, type, "Blob", ""));
    }

    [Test]
    public void Array_limit_is_per_value_and_indexed_attributes_cannot_reach_the_next_part()
    {
        using var reader = Text("<r><a><b>AQID</b><b>BAUG</b></a><other secret='untouched'/></r>", 3);
        reader.Read().ShouldBeTrue();
        var adapter = new XmlDictionaryCoreXmlReader();
        adapter.Reset(reader);
        adapter.Read().ShouldBeTrue();
        byte[] buffer = new byte[8];
        foreach (byte first in new byte[] { 1, 4 })
        {
            adapter.ReadElementContentAsBase64(buffer, 0, 8).ShouldBe(3);
            buffer[0].ShouldBe(first);
            adapter.ReadElementContentAsBase64(buffer, 0, 8).ShouldBe(0);
        }
        adapter.Read().ShouldBeFalse();
        adapter.EOF.ShouldBeTrue();
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => adapter.GetAttribute(0));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => adapter.MoveToAttribute(0));
        reader.LocalName.ShouldBe("other");
        reader.GetAttribute(0).ShouldBe("untouched");
        adapter.Detach();
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => adapter.GetAttribute(0));
    }

    [Test]
    public void Soap_part_writer_rejects_document_markup_and_stays_usable()
    {
        using var stream = new MemoryStream();
        using var writer = XmlDictionaryWriter.CreateTextWriter(stream, Encoding.UTF8, false);
        var adapter = new XmlDictionaryCoreXmlWriter();
        adapter.Reset(writer);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => adapter.WriteStartDocument());
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => adapter.WriteStartDocument(false));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => adapter.WriteEndDocument());
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => adapter.WriteDocType("x", null, null, null));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => adapter.WriteProcessingInstruction("x", "y"));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => adapter.WriteEntityRef("lt"));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => adapter.WriteRaw("<?x y?>"));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => adapter.WriteRaw("<?x y?>".ToCharArray(), 0, 7));
        adapter.WriteStartElement("", "a", "");
        adapter.WriteString("x&y");
        adapter.WriteEndElement();
        adapter.Flush();
        Encoding.UTF8.GetString(stream.ToArray()).ShouldBe("<a>x&amp;y</a>");
        adapter.Detach();
    }

    private static XmlDictionaryReader Text(string xml, int maxArray = 64)
    {
        var reader = XmlDictionaryReader.CreateTextReader(Encoding.UTF8.GetBytes(xml),
            new XmlDictionaryReaderQuotas { MaxArrayLength = maxArray });
        reader.MoveToContent();
        return reader;
    }

    [Test]
    public void Cumulative_attributes_and_chunks_are_charged_once()
    {
        using var inner = Text("<x><a value='123'>45</a><sibling secret='later'/></x>");
        inner.Read().ShouldBeTrue();
        var adapter = new XmlDictionaryCoreXmlReader();
        adapter.Reset(inner, new XmlSerializerOptions { MaxCharactersInDocument = 5 });
        adapter.GetAttribute(0).ShouldBe("123");
        adapter.GetAttribute("value").ShouldBe("123");
        adapter.MoveToFirstAttribute().ShouldBeTrue();
        adapter.Value.ShouldBe("123");
        adapter.ReadAttributeValue().ShouldBeTrue();
        adapter.Value.ShouldBe("123");
        adapter.MoveToElement().ShouldBeTrue();
        adapter.Read().ShouldBeTrue();
        char[] chars = new char[1];
        adapter.ReadValueChunk(chars, 0, 1).ShouldBe(1);
        chars[0].ShouldBe('4');
        adapter.ReadValueChunk(chars, 0, 1).ShouldBe(1);
        chars[0].ShouldBe('5');
        adapter.ReadValueChunk(chars, 0, 1).ShouldBe(0);
        adapter.Read().ShouldBeTrue();
        adapter.Read().ShouldBeFalse();
        inner.LocalName.ShouldBe("sibling");

        using var data = Text("<a value='123'>45</a>");
        adapter.Reset(data, new XmlSerializerOptions { MaxCharactersInDocument = 4 });
        adapter.Read().ShouldBeTrue();
        adapter.ReadValueChunk(chars, 0, 1).ShouldBe(1);
        ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => adapter.ReadValueChunk(chars, 0, 1));
        adapter.ReadState.ShouldBe(CoreXmlReadState.Error);
    }
    [TestCase(true)]
    [TestCase(false)]
    public void Value_after_a_chunk_charges_the_remaining_suffix(bool wrapped)
    {
        const string wire = "<a>12345</a>";
        using var raw = XmlReader.Create(new StringReader(wire));
        using var reader = wrapped ? XmlDictionaryReader.CreateDictionaryReader(raw) : Text(wire);
        reader.MoveToContent();
        var adapter = new XmlDictionaryCoreXmlReader();
        adapter.Reset(reader, new XmlSerializerOptions { MaxCharactersInDocument = 4 });
        adapter.Read().ShouldBeTrue();
        adapter.ReadValueChunk(new char[1], 0, 1).ShouldBe(1);
        ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => _=adapter.Value);
        adapter.ReadState.ShouldBe(CoreXmlReadState.Error);
    }

    [Test]
    public void Quota_failure_hides_sibling_until_reset_and_rechecks_attributes()
    {
        var limits = new XmlSerializerOptions { MaxCharactersInDocument = 4 };
        var adapter = new XmlDictionaryCoreXmlReader();
        using var data = Text("<r><part>12345</part><next secret='abcde'/></r>");
        data.Read().ShouldBeTrue();
        adapter.Reset(data, limits);
        ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => adapter.ReadElementContentAsString());
        data.LocalName.ShouldBe("next");
        adapter.EOF.ShouldBeTrue();
        adapter.ReadState.ShouldBe(CoreXmlReadState.Error);
        adapter.GetAttribute("secret").ShouldBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => adapter.GetAttribute(0));
        adapter.Read().ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => adapter.Reset(data, limits));
        adapter.ReadState.ShouldBe(CoreXmlReadState.Error);
        adapter.Reset(data);
        adapter.GetAttribute(0).ShouldBe("abcde");
    }

    [Test]
    public void Context_limits_include_typed_numeric_elements_and_skipped_depth()
    {
        var adapter = new XmlDictionaryCoreXmlReader();
        var context = new InputContractContext(new XmlSerializerOptions
            { MaxDepth = 2, MaxCharactersInDocument = 4 });
        using var number = Text("<InputPayload><Number>12345</Number></InputPayload>");
        Assert.Throws<XmlException>(() => CoreXmlWcfSerializer.DeserializePart(number, typeof(InputPayload),
            "InputPayload", "", context));
        using var skipped = Text("<r><unknown><nested/></unknown></r>");
        adapter.Reset(skipped, context.Options);
        adapter.Read().ShouldBeTrue();
        ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => adapter.Skip());
        adapter.ReadState.ShouldBe(CoreXmlReadState.Error);
    }

    [Test]
    public void Binary_text_cannot_restart_its_quota_across_ignored_children()
    {
        using var reader = Text("<Blob>AQID<ignored/>BAUG</Blob>", 3);
        Assert.Throws<XmlException>(() =>
            CoreXmlWcfSerializer.DeserializePart(reader, typeof(QuotaTextBinary), "Blob", ""));
    }
}

[Serialization.XmlUnmappedMemberHandlingAttribute(XmlUnmappedMemberHandling.Skip)]
public sealed class QuotaTextBinary
{
    [Serialization.XmlText]
    public byte[] Content { get; set; }
}
