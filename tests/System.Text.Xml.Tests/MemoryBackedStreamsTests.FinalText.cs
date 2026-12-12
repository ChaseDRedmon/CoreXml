using System.IO.Pipelines;
using System.Text;
using System.Text.Xml;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed partial class MemoryBackedStreamsTests
{
    [Theory]
    [InlineData("<!--end-->", "")]
    [InlineData("<?route summary?>", "")]
    [InlineData("<!--</Label>?>--><?note --></Label>?><!---->", "")]
    [InlineData("<!--end--> \r\n\t", " \n\t")]
    [InlineData("<?note?>&amp;more", "&more")]
    [InlineData("<!--</Label>--><![CDATA[&amp;]]>", "&amp;")]
    [InlineData("<?note </Label>?><!--tail-->𐐀", "𐐀")]
    public async Task Only_ignored_markup_may_separate_the_last_text_from_its_end_tag(string tail, string extra)
    {
        string large = new('a', 8191);
        string xml = $"<StreamReadEnvelope><Label>{large}😀&amp;\r\n{tail}</Label><Active>true</Active></StreamReadEnvelope>";
        foreach (int chunk in new[] { 1, 997, 65536 })
        {
            var pipe = SegmentedTextPipe(xml, chunk);
            try
            {
                var result = await Serializer.DeserializeAsync<StreamReadEnvelope>(pipe, StreamingReadContext.Default);
                Assert.Equal(large + "😀&\n" + extra, result!.Label);
                Assert.True(result.Active);
            }
            finally { await pipe.CompleteAsync(); }
        }
    }

    [Theory]
    [InlineData(502)]
    [InlineData(503)]
    [InlineData(504)]
    [InlineData(16384)]
    public async Task Comment_length_cannot_change_text_or_the_document_quota(int length)
    {
        string value = new('v', 4096);
        string comment = new('q', length);
        string xml = $"<StreamReadEnvelope><Label>{value}<!--{comment}--></Label></StreamReadEnvelope>";
        foreach (int limit in new[] { xml.Length, xml.Length - 1 })
        {
            var options = new XmlSerializerOptions { MaxCharactersInDocument = limit };
            var pipe = SegmentedTextPipe(xml, 53, 1, 17);
            try
            {
                var pending = Serializer.DeserializeAsync<StreamReadEnvelope>(pipe, options);
                if (limit == xml.Length)
                    Assert.Equal(value, (await pending)!.Label);
                else
                    await Assert.ThrowsAsync<XmlProcessingException>(() => pending.AsTask());
            }
            finally { await pipe.CompleteAsync(); }
        }
    }

    [Theory]
    [InlineData("<!--illegal--here-->")]
    [InlineData("<?xml version='1.0'?>")]
    [InlineData("<??>")]
    [InlineData("<!--\u0001-->")]
    [InlineData("<?note\u0001?>")]
    [InlineData("<!--end--></Other>")]
    public async Task Direct_text_materialization_cannot_skip_markup_validation(string invalid)
    {
        string text = new('v', 4100);
        string xml = $"<StreamReadEnvelope><Label>{text}{invalid}</Label></StreamReadEnvelope>";
        foreach (int chunk in new[] { 1, 997, 65536 })
        {
            var pipe = SegmentedTextPipe(xml, chunk);
            try
            {
                await Assert.ThrowsAsync<XmlProcessingException>(() =>
                    Serializer.DeserializeAsync<StreamReadEnvelope>(pipe).AsTask());
            }
            finally { await pipe.CompleteAsync(); }
        }
    }

    [Theory]
    [InlineData("<!--end--", ">tail")]
    [InlineData("<?target data?", ">tail")]
    [InlineData("<!--end-->", "tail")]
    [InlineData("<!--end--><", "![CDATA[tail]]>")]
    public async Task More_text_can_follow_markup_in_a_later_read(string first, string last)
    {
        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 0, resumeWriterThreshold: 0));
        string text = new('v', 8200);
        try
        {
            await pipe.Writer.WriteAsync(Encoding.UTF8.GetBytes($"<StreamReadEnvelope><Label>{text}{first}"));
            var pending = Serializer.DeserializeAsync<StreamReadEnvelope>(pipe.Reader, StreamingReadContext.Default);
            Assert.False(pending.IsCompleted);
            await pipe.Writer.WriteAsync(Encoding.UTF8.GetBytes($"{last}</Label></StreamReadEnvelope>"));
            await pipe.Writer.CompleteAsync();
            Assert.Equal(text + "tail", (await pending)!.Label);
        }
        finally { await pipe.Reader.CompleteAsync(); }
    }
}
