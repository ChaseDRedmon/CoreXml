using System.IO.Pipelines;
using System.Linq;
using System.Text;
using CoreXml;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed partial class MemoryBackedStreamsTests
{
    private static PipeReader SegmentedTextPipe(string xml, params int[] sizes) =>
        PipeReader.Create(BuildSegmentedSequence(Encoding.UTF8.GetBytes(xml), sizes,
            includeEmptySegments: true, slicePrefix: 2, sliceSuffix: 3));
    [TestCase(16)]
    [TestCase(32)]
    [TestCase(64)]
    [TestCase(511)]
    public async Task Multilingual_text_across_vector_tails_counts_supplementary_scalars_twice(int width)
    {
        for (int split = 0; split < 4; split++)
        {
            string prefix = new('a', width - split);
            string run = prefix + "𐀀é漢\U0010FFFD";
            string text = string.Concat(Enumerable.Repeat(run, 17));
            string expected = text + "\n&🌊";
            string xml = $"<StreamReadEnvelope><Label>{text}\r\n&amp;&#x1F30A;</Label></StreamReadEnvelope>";
            var pipe = SegmentedTextPipe(xml, width);
            try
            {
                var options = new XmlSerializerOptions { MaxCharactersInDocument = xml.Length };
                var result = await Serializer.DeserializeAsync<StreamReadEnvelope>(pipe, options);
                result!.Label.ShouldBe(expected);
            }
            finally { await pipe.CompleteAsync(); }
        }
    }
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    [TestCase(997)]
    [TestCase(65536)]
    public async Task Segmented_size_and_document_quota_count_the_same_utf16_units(int chunk)
    {
        string value = string.Concat(Enumerable.Repeat("😀β漢a𐐀", 731));
        string xml = $"<StreamReadEnvelope><Label>{value}</Label></StreamReadEnvelope>";
        foreach (int limit in new[] { xml.Length, xml.Length - 1 })
        {
            var options = new XmlSerializerOptions { MaxCharactersInDocument = limit };
            var pipe = SegmentedTextPipe("\uFEFF" + xml, chunk);
            try
            {
                if (limit == xml.Length)
                {
                    var result = await Serializer.DeserializeAsync<StreamReadEnvelope>(pipe, options);
                    result!.Label.ShouldBe(value);
                }
                else
                {
                    await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() =>
                        Serializer.DeserializeAsync<StreamReadEnvelope>(pipe, options).AsTask());
                }
            }
            finally { await pipe.CompleteAsync(); }
        }
    }
    [TestCase(1,1)]
    [TestCase(4095,2)]
    [TestCase(4095 + 32768,37)]
    [TestCase(1_048_576,997)]
    public async Task Segmented_utf8_keeps_scalars_across_segments_and_character_pages(int prefix, int chunk)
    {
        string expected = new string('a', prefix) + "𐐀ä漢😀🌊é";
        string xml = $"<StreamReadEnvelope><Label>{expected}</Label><Active>true</Active></StreamReadEnvelope>";
        foreach (bool generated in new[] { false, true })
        {
            var pipe = SegmentedTextPipe(xml, chunk, 1, 3);
            try
            {
                var result = generated
                    ? await Serializer.DeserializeAsync<StreamReadEnvelope>(pipe, StreamingReadContext.Default)
                    : await Serializer.DeserializeAsync<StreamReadEnvelope>(pipe);
                result.ShouldNotBeNull();
                result.Label.ShouldBe(expected);
                result.Active.ShouldBeTrue();
            }
            finally { await pipe.CompleteAsync(); }
        }
    }
    [TestCase(1)]
    [TestCase(17)]
    [TestCase(65536)]
    public async Task Normalization_boundaries_keep_references_crlf_and_cdata_distinct(int chunk)
    {
        string reference = "&#x" + new string('0', 57) + "1F600;";
        foreach (int offset in new[] { 1, 2, 3, 4, 5, 32, 65, 66 })
        {
            string prefix = new('a', 2048 - offset);
            string raw = prefix + reference + "\r\n&amp;é𐐀&#13;漢";
            string cdata = prefix + "\r\n&amp;😀";
            string end = prefix + "😀&lt;";
            string xml = $"<StreamReadEnvelope><Label>{raw}<![CDATA[{cdata}]]>{end}</Label></StreamReadEnvelope>";
            string expected = prefix + "😀\n&é𐐀\r漢" + prefix + "\n&amp;😀" + prefix + "😀<";
            // Keep an initial separate segment even for the contiguous-token case.
            var pipe = SegmentedTextPipe(xml, 25, chunk, chunk);
            try
            {
                var value = await Serializer.DeserializeAsync<StreamReadEnvelope>(pipe, StreamingReadContext.Default);
                value!.Label.ShouldBe(expected);
            }
            finally { await pipe.CompleteAsync(); }
        }
    }
    [TestCase(1)]
    [TestCase(2051)]
    [TestCase(65536)]
    public async Task Completed_escaped_token_decodes_into_the_final_string(int chunk)
    {
        string prefix = new('q', 2047);
        string body = string.Concat(Enumerable.Repeat(prefix + "&#x10300;\r\n&amp;😀", 5));
        string expected = string.Concat(Enumerable.Repeat(prefix + "𐌀\n&😀", 5));
        var pipe = SegmentedTextPipe($"<StreamReadEnvelope><Label>{body}</Label><Active>true</Active></StreamReadEnvelope>",
            10, chunk, chunk);
        try
        {
            var result = await Serializer.DeserializeAsync<StreamReadEnvelope>(pipe, StreamingReadContext.Default);
            result.ShouldNotBeNull();
            result.Label.ShouldBe(expected);
            result.Active.ShouldBeTrue();
        }
        finally { await pipe.CompleteAsync(); }
    }

    [Test]
    public async Task Segmented_text_before_a_comment_still_uses_the_page_boundary_path()
    {
        string prefix = new('a', 4095);
        var reader = SegmentedTextPipe(
            $"<StreamReadEnvelope><Label>{prefix}𐐀<!--join-->end</Label></StreamReadEnvelope>", 1);
        try
        {
            var result = await Serializer.DeserializeAsync<StreamReadEnvelope>(reader);
            result!.Label.ShouldBe(prefix + "𐐀end");
        }
        finally { await reader.CompleteAsync(); }
    }
    [TestCase(4096 + 1)]
    [TestCase(4096 + 32768 - 1)]
    [TestCase(4096 + 32768)]
    [TestCase(4096 + 32768 * 17 + 27)]
    public async Task Interrupted_ascii_pages_promote_only_the_prefix_before_unicode(int prefixSize)
    {
        string prefix = new('a', prefixSize);
        string suffix = new('b', 33000);
        string wire = $"<StreamReadEnvelope><Label>{prefix}<!--split-->𐐀&amp;é{suffix}</Label>" +
            "<Active>true</Active></StreamReadEnvelope>";
        var reader = SegmentedTextPipe(wire, 4093);
        try
        {
            var result = await Serializer.DeserializeAsync<StreamReadEnvelope>(reader);
            result.ShouldNotBeNull();
            result.Label.ShouldBe(prefix + "𐐀&é" + suffix);
            result.Active.ShouldBeTrue();
        }
        finally { await reader.CompleteAsync(); }
    }

    [Test]
    public async Task Interrupted_ascii_values_release_their_suffix_after_each_member()
    {
        string large = new('v', 97000);
        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 0, resumeWriterThreshold: 0));
        await pipe.Writer.WriteAsync(Encoding.UTF8.GetBytes($"<StreamReadItem><Name>{large}"));
        var result = Serializer.DeserializeAsync<StreamReadItem>(pipe.Reader, StreamingReadContext.Default);
        result.IsCompleted.ShouldBeFalse();
        await pipe.Writer.WriteAsync("</Name><Sku>42</Sku></StreamReadItem>"u8.ToArray());
        await pipe.Writer.CompleteAsync();
        var item = await result;
        item.ShouldNotBeNull();
        item.Name.ShouldBe(large);
        item.Sku.ShouldBe(42);
        await pipe.Reader.CompleteAsync();
    }
    [TestCase("TQ==","M")]
    [TestCase("TWE=","Ma")]
    public async Task Normalization_preserves_base64_padding_before_trailing_space(string tail, string text)
    {
        string body = new string('A', 2040) + tail + "\r   ";
        var valid = SegmentedTextPipe($"<StreamBinaryHolder><Raw>{body}\n\t </Raw></StreamBinaryHolder>", 19);
        try
        {
            var result = await Serializer.DeserializeAsync<StreamBinaryHolder>(valid);
            byte[] expected = [.. new byte[1530], .. Encoding.ASCII.GetBytes(text)];
            result!.Raw.ShouldBe(expected);
        }
        finally { await valid.CompleteAsync(); }

        var malformed = SegmentedTextPipe($"<StreamBinaryHolder><Raw>{body}TQ==</Raw></StreamBinaryHolder>", 19);
        try
        {
            await ShouldlyTestExtensions.ShouldThrowExactAsync<FormatException>(() =>
                Serializer.DeserializeAsync<StreamBinaryHolder>(malformed).AsTask());
        }
        finally { await malformed.CompleteAsync(); }
    }
    [TestCase(2047)]
    [TestCase(2045)]
    [TestCase(4094)]
    public async Task Normalized_binary_text_preserves_carry_and_padding(int split)
    {
        byte[] data = new byte[4099];
        for (int i = 0; i < data.Length; i++) data[i] = (byte)(13 * i);
        string value = Convert.ToBase64String(data).Insert(split, "&#xA;\r\n");
        var pipe = SegmentedTextPipe($"<StreamBinaryHolder><Raw>{value}</Raw></StreamBinaryHolder>", 9, 37);
        try
        {
            var result = await Serializer.DeserializeAsync<StreamBinaryHolder>(pipe);
            result!.Raw.ShouldBe(data);
        }
        finally { await pipe.CompleteAsync(); }

        var malformed = SegmentedTextPipe($"<StreamBinaryHolder><Raw>{value}&#65;</Raw></StreamBinaryHolder>", 3);
        try
        {
            await ShouldlyTestExtensions.ShouldThrowExactAsync<FormatException>(() =>
                Serializer.DeserializeAsync<StreamBinaryHolder>(malformed).AsTask());
        }
        finally { await malformed.CompleteAsync(); }
    }
}
