using System.IO.Pipelines;
using System.Text;
using CoreXml;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed partial class MemoryBackedStreamsTests
{
    [TestCase("<!--end-->","")]
    [TestCase("<?route summary?>","")]
    [TestCase("<!--</Label>?>--><?note --></Label>?><!---->","")]
    [TestCase("<!--end--> \r\n\t"," \n\t")]
    [TestCase("<?note?>&amp;more","&more")]
    [TestCase("<!--</Label>--><![CDATA[&amp;]]>","&amp;")]
    [TestCase("<?note </Label>?><!--tail-->𐐀","𐐀")]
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
                result!.Label.ShouldBe(large + "😀&\n" + extra);
                result.Active.ShouldBeTrue();
            }
            finally { await pipe.CompleteAsync(); }
        }
    }
    [TestCase(502)]
    [TestCase(503)]
    [TestCase(504)]
    [TestCase(16384)]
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
                    (await pending)!.Label.ShouldBe(value);
                else
                    await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => pending.AsTask());
            }
            finally { await pipe.CompleteAsync(); }
        }
    }
    [TestCase("<!--illegal--here-->")]
    [TestCase("<?xml version='1.0'?>")]
    [TestCase("<??>")]
    [TestCase("<!--\u0001-->")]
    [TestCase("<?note\u0001?>")]
    [TestCase("<!--end--></Other>")]
    public async Task Direct_text_materialization_cannot_skip_markup_validation(string invalid)
    {
        string text = new('v', 4100);
        string xml = $"<StreamReadEnvelope><Label>{text}{invalid}</Label></StreamReadEnvelope>";
        foreach (int chunk in new[] { 1, 997, 65536 })
        {
            var pipe = SegmentedTextPipe(xml, chunk);
            try
            {
                await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() =>
                    Serializer.DeserializeAsync<StreamReadEnvelope>(pipe).AsTask());
            }
            finally { await pipe.CompleteAsync(); }
        }
    }
    [TestCase("<!--end--",">tail")]
    [TestCase("<?target data?",">tail")]
    [TestCase("<!--end-->","tail")]
    [TestCase("<!--end--><","![CDATA[tail]]>")]
    public async Task More_text_can_follow_markup_in_a_later_read(string first, string last)
    {
        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 0, resumeWriterThreshold: 0));
        string text = new('v', 8200);
        try
        {
            await pipe.Writer.WriteAsync(Encoding.UTF8.GetBytes($"<StreamReadEnvelope><Label>{text}{first}"));
            var pending = Serializer.DeserializeAsync<StreamReadEnvelope>(pipe.Reader, StreamingReadContext.Default);
            pending.IsCompleted.ShouldBeFalse();
            await pipe.Writer.WriteAsync(Encoding.UTF8.GetBytes($"{last}</Label></StreamReadEnvelope>"));
            await pipe.Writer.CompleteAsync();
            (await pending)!.Label.ShouldBe(text + "tail");
        }
        finally { await pipe.Reader.CompleteAsync(); }
    }
}
