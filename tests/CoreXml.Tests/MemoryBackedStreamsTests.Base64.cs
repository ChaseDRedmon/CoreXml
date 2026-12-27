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
    [TestCase("JQ \t \n ==   \n",7,"25")]
    [TestCase("J       TI/TA==",15,"25323F4C")]
    [TestCase("T&#xA;W<!--split--><![CDATA[E=]]>\t",4,"4D61")]
    public async Task Base64_split_inside_whitespace_keeps_every_symbol(string body, int stride, string hex)
    {
        foreach (bool generated in new[] { false, true })
        {
            var value = await ReadBinary(BinaryPrefix + body + BinarySuffix, 0, stride, generated);
            value!.Data.ShouldBe(Convert.FromHexString(hex));
            value.Tail.ShouldBe(73);
        }
    }
    [TestCase("  0 ")]
    [TestCase("AAAA  0 ")]
    [TestCase("TQ==   0")]
    [TestCase("TQ== \r\nTWE=")]
    [TestCase("T W E = A A = =")]
    [TestCase("TQ==&#x41;")]
    [TestCase("AA==\u00A0")]
    public async Task Base64_does_not_discard_invalid_symbols_or_resume_after_padding(string body)
    {
        foreach (int stride in new[] { 0, 1, 4, 7, 16, 64, 997 })
        foreach (bool generated in new[] { false, true })
        {
            string xml = BinaryPrefix + body + BinarySuffix;
            await ShouldlyTestExtensions.ShouldThrowExactAsync<FormatException>(() => ReadBinary(xml, 0, stride, generated));
        }
    }
    [TestCase(0,64)]
    [TestCase(1,997)]
    [TestCase(2,4096)]
    [TestCase(3,16384)]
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
            value!.Data.ShouldBe(bytes);
            value.Text!.Id.ShouldBe("sample");
            value.Text.Data.ShouldBe(new byte[] { 1, 2, 3 });
            value.Tail.ShouldBe(73);
        }
    }
    [TestCase(4095)]
    [TestCase(4096)]
    [TestCase(4097)]
    [TestCase(8192)]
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
            value!.Data.ShouldBe(bytes);
            value.Tail.ShouldBe(73);
        }
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task Base64_whitespace_still_counts_towards_the_document_quota(bool generated)
    {
        string xml = BinaryPrefix + "J" + new string(' ', 4097) + "Q==" + BinarySuffix;
        var value = await ReadBinary(xml, 1, 127, generated, xml.Length);
        value!.Data.ShouldBe(new byte[] { 0x25 });
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => ReadBinary(xml, 1, 127, generated, xml.Length - 1));
    }
}
