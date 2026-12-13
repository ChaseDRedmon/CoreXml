using System.Xml;
using Xunit;

namespace System.Text.Xml.CoreWCF.Tests;

public sealed class SoapInputTests
{
    [Theory]
    [InlineData(11)]
    [InlineData(12)]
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
                Assert.Equal(before + (sender == true ? 0 : 1), service.Calls);
            }
        }
        await host.StopAsync();
    }

    [Fact]
    public void Rebuilt_and_collection_options_retain_limits_without_sharing_mutable_state()
    {
        var source = new XmlSerializerOptions { MaxDepth = 7, MaxCharactersInDocument = 65, MaxCharactersFromEntities = 11 };
        var context = new InputContractContext(source);
        var rebuilt = StxXmlSerializer.CreatePartOptions("Changed", typeof(InputEnvelope), "urn:dest", context);
        var collection = StxXmlSerializer.GetContextCollectionOptions(context);
        Assert.Same(collection, StxXmlSerializer.GetContextCollectionOptions(context));
        Assert.NotSame(collection, StxXmlSerializer.GetContextCollectionOptions(new InputContractContext(new XmlSerializerOptions())));
        foreach (var options in new[] { rebuilt, collection })
        {
            Assert.Equal(7, options.MaxDepth);
            Assert.Equal(65, options.MaxCharactersInDocument);
            Assert.Equal(11, options.MaxCharactersFromEntities);
            Assert.True(options.IsReadOnly);
        }
    }

    [Fact]
    public void Part_limits_reach_the_reader_and_do_not_survive_reuse()
    {
        const string wire = "<Changed xmlns='urn:dest'><Text>12345</Text></Changed>";
        InputEnvelope Decode(int maxDepth, int maxChars)
        {
            var context = new InputContractContext(new XmlSerializerOptions
                { MaxDepth = maxDepth, MaxCharactersInDocument = maxChars });
            using var reader = Text(wire);
            return (InputEnvelope)StxXmlSerializer.DeserializePart(reader, typeof(InputEnvelope), "Changed", "urn:dest", context);
        }
        Assert.Throws<XmlException>(() => Decode(1, 100));
        Assert.Throws<XmlException>(() => Decode(3, 4));
        Assert.Equal("12345", Decode(3, 100).Text);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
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
            adapter.Reset(reader, null, null);
            if (!element) Assert.True(adapter.Read());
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
                    Assert.Equal(0, Read(total, 0));
                }
                Assert.Equal(data, result[..total]);
            }
            if (length > 10) Assert.Throws<XmlException>(Drain);
            else Drain();
            adapter.Detach();
        }
    }

    [Theory]
    [InlineData(typeof(byte[]))]
    [InlineData(typeof(Memory<byte>))]
    [InlineData(typeof(ReadOnlyMemory<byte>))]
    public void Top_level_binary_values_obey_dictionary_quotas(Type type)
    {
        using var reader = Text("<Blob>AQIDBAU=</Blob>", maxArray: 4);
        Assert.Throws<XmlException>(() => StxXmlSerializer.DeserializePart(reader, type, "Blob", ""));
    }

    [Fact]
    public void Array_limit_is_per_value_and_indexed_attributes_cannot_reach_the_next_part()
    {
        using var reader = Text("<r><a><b>AQID</b><b>BAUG</b></a><other secret='untouched'/></r>", 3);
        Assert.True(reader.Read());
        var adapter = new XmlDictionaryCoreXmlReader();
        adapter.Reset(reader, null, null);
        Assert.True(adapter.Read());
        byte[] buffer = new byte[8];
        foreach (byte first in new byte[] { 1, 4 })
        {
            Assert.Equal(3, adapter.ReadElementContentAsBase64(buffer, 0, 8));
            Assert.Equal(first, buffer[0]);
            Assert.Equal(0, adapter.ReadElementContentAsBase64(buffer, 0, 8));
        }
        Assert.False(adapter.Read());
        Assert.True(adapter.EOF);
        Assert.Throws<ArgumentOutOfRangeException>(() => adapter.GetAttribute(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => adapter.MoveToAttribute(0));
        Assert.Equal("other", reader.LocalName);
        Assert.Equal("untouched", reader.GetAttribute(0));
        adapter.Detach();
        Assert.Throws<ArgumentOutOfRangeException>(() => adapter.GetAttribute(0));
    }

    [Fact]
    public void Soap_part_writer_rejects_document_markup_and_stays_usable()
    {
        using var stream = new MemoryStream();
        using var writer = XmlDictionaryWriter.CreateTextWriter(stream, Encoding.UTF8, false);
        var adapter = new XmlDictionaryCoreXmlWriter();
        adapter.Reset(writer, null, null, null, false);
        Assert.Throws<NotSupportedException>(() => adapter.WriteStartDocument());
        Assert.Throws<NotSupportedException>(() => adapter.WriteStartDocument(false));
        Assert.Throws<NotSupportedException>(() => adapter.WriteEndDocument());
        Assert.Throws<NotSupportedException>(() => adapter.WriteDocType("x", null, null, null));
        Assert.Throws<NotSupportedException>(() => adapter.WriteProcessingInstruction("x", "y"));
        Assert.Throws<NotSupportedException>(() => adapter.WriteEntityRef("lt"));
        Assert.Throws<NotSupportedException>(() => adapter.WriteRaw("<?x y?>"));
        Assert.Throws<NotSupportedException>(() => adapter.WriteRaw("<?x y?>".ToCharArray(), 0, 7));
        adapter.WriteStartElement("", "a", "");
        adapter.WriteString("x&y");
        adapter.WriteEndElement();
        adapter.Flush();
        Assert.Equal("<a>x&amp;y</a>", Encoding.UTF8.GetString(stream.ToArray()));
        adapter.Detach();
    }

    private static XmlDictionaryReader Text(string xml, int maxArray = 64)
    {
        var reader = XmlDictionaryReader.CreateTextReader(Encoding.UTF8.GetBytes(xml),
            new XmlDictionaryReaderQuotas { MaxArrayLength = maxArray });
        reader.MoveToContent();
        return reader;
    }

    [Fact]
    public void Cumulative_attributes_and_chunks_are_charged_once()
    {
        using var inner = Text("<x><a value='123'>45</a><sibling secret='later'/></x>");
        Assert.True(inner.Read());
        var adapter = new XmlDictionaryCoreXmlReader();
        adapter.Reset(inner, null, null, new XmlSerializerOptions { MaxCharactersInDocument = 5 });
        Assert.Equal("123", adapter.GetAttribute(0));
        Assert.Equal("123", adapter.GetAttribute("value"));
        Assert.True(adapter.MoveToFirstAttribute());
        Assert.Equal("123", adapter.Value);
        Assert.True(adapter.ReadAttributeValue());
        Assert.Equal("123", adapter.Value);
        Assert.True(adapter.MoveToElement());
        Assert.True(adapter.Read());
        char[] chars = new char[1];
        Assert.Equal(1, adapter.ReadValueChunk(chars, 0, 1));
        Assert.Equal('4', chars[0]);
        Assert.Equal(1, adapter.ReadValueChunk(chars, 0, 1));
        Assert.Equal('5', chars[0]);
        Assert.Equal(0, adapter.ReadValueChunk(chars, 0, 1));
        Assert.True(adapter.Read());
        Assert.False(adapter.Read());
        Assert.Equal("sibling", inner.LocalName);

        using var data = Text("<a value='123'>45</a>");
        adapter.Reset(data, null, null, new XmlSerializerOptions { MaxCharactersInDocument = 4 });
        Assert.True(adapter.Read());
        Assert.Equal(1, adapter.ReadValueChunk(chars, 0, 1));
        Assert.Throws<XmlException>(() => adapter.ReadValueChunk(chars, 0, 1));
        Assert.Equal(CoreXmlReadState.Error, adapter.ReadState);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Value_after_a_chunk_charges_the_remaining_suffix(bool wrapped)
    {
        const string wire = "<a>12345</a>";
        using var raw = XmlReader.Create(new StringReader(wire));
        using var reader = wrapped ? XmlDictionaryReader.CreateDictionaryReader(raw) : Text(wire);
        reader.MoveToContent();
        var adapter = new XmlDictionaryCoreXmlReader();
        adapter.Reset(reader, null, null, new XmlSerializerOptions { MaxCharactersInDocument = 4 });
        Assert.True(adapter.Read());
        Assert.Equal(1, adapter.ReadValueChunk(new char[1], 0, 1));
        Assert.Throws<XmlException>(() => adapter.Value);
        Assert.Equal(CoreXmlReadState.Error, adapter.ReadState);
    }

    [Fact]
    public void Quota_failure_hides_sibling_until_reset_and_rechecks_attributes()
    {
        var limits = new XmlSerializerOptions { MaxCharactersInDocument = 4 };
        var adapter = new XmlDictionaryCoreXmlReader();
        using var data = Text("<r><part>12345</part><next secret='abcde'/></r>");
        Assert.True(data.Read());
        adapter.Reset(data, null, null, limits);
        Assert.Throws<XmlException>(() => adapter.ReadElementContentAsString());
        Assert.Equal("next", data.LocalName);
        Assert.True(adapter.EOF);
        Assert.Equal(CoreXmlReadState.Error, adapter.ReadState);
        Assert.Null(adapter.GetAttribute("secret"));
        Assert.Throws<ArgumentOutOfRangeException>(() => adapter.GetAttribute(0));
        Assert.False(adapter.Read());
        Assert.Throws<XmlException>(() => adapter.Reset(data, null, null, limits));
        Assert.Equal(CoreXmlReadState.Error, adapter.ReadState);
        adapter.Reset(data, null, null);
        Assert.Equal("abcde", adapter.GetAttribute(0));
    }

    [Fact]
    public void Context_limits_include_typed_numeric_elements_and_skipped_depth()
    {
        var adapter = new XmlDictionaryCoreXmlReader();
        var context = new InputContractContext(new XmlSerializerOptions
            { MaxDepth = 2, MaxCharactersInDocument = 4 });
        using var number = Text("<InputPayload><Number>12345</Number></InputPayload>");
        Assert.Throws<XmlException>(() => StxXmlSerializer.DeserializePart(number, typeof(InputPayload),
            "InputPayload", "", context));
        using var skipped = Text("<r><unknown><nested/></unknown></r>");
        adapter.Reset(skipped, null, null, context.Options);
        Assert.True(adapter.Read());
        Assert.Throws<XmlException>(() => adapter.Skip());
        Assert.Equal(CoreXmlReadState.Error, adapter.ReadState);
    }

    [Fact]
    public void Binary_text_cannot_restart_its_quota_across_ignored_children()
    {
        using var reader = Text("<Blob>AQID<ignored/>BAUG</Blob>", 3);
        Assert.Throws<XmlException>(() =>
            StxXmlSerializer.DeserializePart(reader, typeof(QuotaTextBinary), "Blob", ""));
    }
}

[Serialization.XmlUnmappedMemberHandlingAttribute(XmlUnmappedMemberHandling.Skip)]
public sealed class QuotaTextBinary
{
    [Serialization.XmlText]
    public byte[] Content { get; set; }
}
