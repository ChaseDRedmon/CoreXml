using System.IO.Pipelines;
using System.Text;
using System.Text.Xml;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed partial class MemoryBackedStreamsTests
{
    private const string BinaryPrefix = "<SegmentedBinaryMessage><Data>";
    private const string BinarySuffix = "</Data><Tail>73</Tail></SegmentedBinaryMessage>";

    private static async Task<SegmentedBinaryMessage?> ReadBinary(string xml, int lead, int stride, bool generated,
        long maxCharacters = 16777216)
    {
        byte[] wire = Encoding.UTF8.GetBytes(xml);
        PipeReader pipe;
        if (stride == 0)
        {
            pipe = PipeReader.Create(new System.Buffers.ReadOnlySequence<byte>(wire));
        }
        else
        {
            int[] lengths = new int[2 + wire.Length / stride];
            lengths[0] = BinaryPrefix.Length + lead;
            Array.Fill(lengths, stride, 1, lengths.Length - 1);
            pipe = PipeReader.Create(BuildSegmentedSequence(wire, lengths, includeEmptySegments: true));
        }
        try
        {
            var options = new XmlSerializerOptions { MaxCharactersInDocument = maxCharacters };
            return generated
                ? await Serializer.DeserializeAsync<SegmentedBinaryMessage>(pipe, new SegmentedBinaryContext(options))
                : await Serializer.DeserializeAsync<SegmentedBinaryMessage>(pipe, options);
        }
        finally { await pipe.CompleteAsync(); }
    }

    [Theory]
    [InlineData("JQ \t \n ==   \n", 7, "25")]
    [InlineData("J       TI/TA==", 15, "25323F4C")]
    [InlineData("T&#xA;W<!--split--><![CDATA[E=]]>\t", 4, "4D61")]
    public async Task Base64_split_inside_whitespace_keeps_every_symbol(string body, int stride, string hex)
    {
        foreach (bool generated in new[] { false, true })
        {
            var value = await ReadBinary(BinaryPrefix + body + BinarySuffix, 0, stride, generated);
            Assert.Equal(Convert.FromHexString(hex), value!.Data);
            Assert.Equal(73, value.Tail);
        }
    }

    [Theory]
    [InlineData("  0 ")]
    [InlineData("AAAA  0 ")]
    [InlineData("TQ==   0")]
    [InlineData("TQ== \r\nTWE=")]
    [InlineData("T W E = A A = =")]
    [InlineData("TQ==&#x41;")]
    [InlineData("AA==\u00A0")]
    public async Task Base64_does_not_discard_invalid_symbols_or_resume_after_padding(string body)
    {
        foreach (int stride in new[] { 0, 1, 4, 7, 16, 64, 997 })
        foreach (bool generated in new[] { false, true })
        {
            string xml = BinaryPrefix + body + BinarySuffix;
            await Assert.ThrowsAsync<FormatException>(() => ReadBinary(xml, 0, stride, generated));
        }
    }

    [Theory]
    [InlineData(0, 64)]
    [InlineData(1, 997)]
    [InlineData(2, 4096)]
    [InlineData(3, 16384)]
    public async Task Base64_partial_groups_resume_in_long_runs_and_reset_for_sibling_text(int lead, int stride)
    {
        byte[] bytes = new byte[32771];
        for (int i = 0; i < bytes.Length; i++) bytes[i] = (byte)(13 * i + 37);
        string raw = Convert.ToBase64String(bytes);
        string wrapped = Convert.ToBase64String(bytes, Base64FormattingOptions.InsertLineBreaks);
        string spaces = raw.Insert(1, new string(' ', 4097));
        foreach (string body in new[] { raw, wrapped, spaces })
        foreach (bool generated in new[] { false, true })
        {
            string xml = BinaryPrefix + body +
                "</Data><Text id=\"sample\"> A Q I D </Text><Tail>73</Tail></SegmentedBinaryMessage>";
            var value = await ReadBinary(xml, lead, stride, generated);
            Assert.Equal(bytes, value!.Data);
            Assert.Equal("sample", value.Text!.Id);
            Assert.Equal(new byte[] { 1, 2, 3 }, value.Text.Data);
            Assert.Equal(73, value.Tail);
        }
    }

    [Theory]
    [InlineData(4095)]
    [InlineData(4096)]
    [InlineData(4097)]
    [InlineData(8192)]
    public async Task Base64_padded_tail_fills_the_current_buffer_without_losing_bytes(int size)
    {
        byte[] bytes = new byte[size];
        for (int i = 0; i < bytes.Length; i++) bytes[i] = (byte)(29 * i + 13);
        string raw = Convert.ToBase64String(bytes);
        string mime = Convert.ToBase64String(bytes, Base64FormattingOptions.InsertLineBreaks);
        foreach (string body in new[] { raw, mime, raw.Insert(raw.Length - 1, " \t\r\n") + " \t\r\n" })
        foreach (bool generated in new[] { false, true })
        foreach (int stride in new[] { 997, 4096, 16384 })
        {
            var value = await ReadBinary(BinaryPrefix + body + BinarySuffix, 1, stride, generated);
            Assert.Equal(bytes, value!.Data);
            Assert.Equal(73, value.Tail);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Base64_whitespace_still_counts_towards_the_document_quota(bool generated)
    {
        string xml = BinaryPrefix + "J" + new string(' ', 4097) + "Q==" + BinarySuffix;
        var value = await ReadBinary(xml, 1, 127, generated, xml.Length);
        Assert.Equal(new byte[] { 0x25 }, value!.Data);
        await Assert.ThrowsAsync<XmlProcessingException>(() => ReadBinary(xml, 1, 127, generated, xml.Length - 1));
    }
}
