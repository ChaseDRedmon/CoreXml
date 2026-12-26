using System.IO.Pipelines;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using NUnit.Framework;
using Shouldly;
using static CoreXml.TestSupport.ShouldlyTestExtensions;
using Serializer = CoreXml.XmlSerializer;

namespace CoreXml.Conformance.Tests;

/// <summary>
/// Byte-exact XML 1.0 encoding, BOM, UTF-8/UTF-16 validation, and illegal byte-sequence
/// conformance tests (cannot be represented faithfully with UTF-16 C# raw strings).
/// </summary>
public sealed class Xml10EncodingAndByteConformanceTests
{
    private static readonly Xml10Edition[] BothEditions = [Xml10Edition.Fourth, Xml10Edition.Fifth];

    public static IEnumerable<object[]> ValidEncodedPayloads()
    {
        const string payload = "Café 日本語 🚀";
        string body = $"<msg>{payload}</msg>";

        // 1. UTF-8 without BOM
        yield return ["utf8-no-bom", Encoding.UTF8.GetBytes(body), payload];

        // 2. UTF-8 with BOM (EF BB BF)
        yield return ["utf8-with-bom", Concat([0xEF, 0xBB, 0xBF], Encoding.UTF8.GetBytes($"<?xml version=\"1.0\" encoding=\"UTF-8\"?>{body}")), payload];

        // 3. UTF-16LE with BOM (FF FE) and matching encoding="UTF-16"
        var utf16Le = new UnicodeEncoding(bigEndian: false, byteOrderMark: true);
        yield return ["utf16le-bom", Concat(utf16Le.GetPreamble(), utf16Le.GetBytes($"<?xml version=\"1.0\" encoding=\"UTF-16\"?>{body}")), payload];

        // 4. UTF-16BE with BOM (FE FF) and matching encoding="UTF-16"
        var utf16Be = new UnicodeEncoding(bigEndian: true, byteOrderMark: true);
        yield return ["utf16be-bom", Concat(utf16Be.GetPreamble(), utf16Be.GetBytes($"<?xml version=\"1.0\" encoding=\"UTF-16\"?>{body}")), payload];

        // 5. UTF-16LE with BOM and no XML declaration
        yield return ["utf16le-bom-no-decl", Concat(utf16Le.GetPreamble(), utf16Le.GetBytes(body)), payload];

        // 6. UTF-16BE with BOM and no XML declaration
        yield return ["utf16be-bom-no-decl", Concat(utf16Be.GetPreamble(), utf16Be.GetBytes(body)), payload];
    }

    [TestCaseSource(nameof(ValidEncodedPayloads))]
    public async Task Valid_utf8_and_utf16_encodings_deserialize_identically_in_both_editions(
        string caseName, byte[] rawBytes, string expectedText)
    {
        string.IsNullOrEmpty(caseName).ShouldBeFalse();

        foreach (Xml10Edition edition in BothEditions)
        {
            var options = new XmlSerializerOptions { XmlEdition = edition };

            // Buffered ReadOnlySpan<byte>
            var fromSpan = Serializer.Deserialize<MessageDto>(rawBytes.AsSpan(), options);
            fromSpan.ShouldNotBeNull();
            fromSpan.Text.ShouldBe(expectedText);

            // Stream
            using var ms = new MemoryStream(rawBytes);
            var fromStream = await Serializer.DeserializeAsync<MessageDto>(ms, options);
            fromStream.ShouldNotBeNull();
            fromStream.Text.ShouldBe(expectedText);

            // PipeReader (chunked into small 7-byte segments to exercise cross-boundary decoding)
            var pipe = new Pipe();
            for (int offset = 0; offset < rawBytes.Length; offset += 7)
            {
                int count = Math.Min(7, rawBytes.Length - offset);
                await pipe.Writer.WriteAsync(rawBytes.AsMemory(offset, count));
            }

            await pipe.Writer.CompleteAsync();
            var fromPipe = await Serializer.DeserializeAsync<MessageDto>(pipe.Reader, options);
            await pipe.Reader.CompleteAsync();
            fromPipe.ShouldNotBeNull();
            fromPipe.Text.ShouldBe(expectedText);
        }
    }

    public static IEnumerable<object[]> InvalidByteSequences()
    {
        // Overlong UTF-8 encoding of '/' (C0 AF)
        yield return ["overlong-utf8", new byte[] { (byte)'<', (byte)'m', (byte)'s', (byte)'g', (byte)'>', 0xC0, 0xAF, (byte)'<', (byte)'/', (byte)'m', (byte)'s', (byte)'g', (byte)'>' }];

        // Lone UTF-8 continuation byte (0x80)
        yield return ["lone-continuation", new byte[] { (byte)'<', (byte)'m', (byte)'s', (byte)'g', (byte)'>', 0x80, (byte)'<', (byte)'/', (byte)'m', (byte)'s', (byte)'g', (byte)'>' }];

        // Truncated 3-byte UTF-8 sequence (E2 82 followed by '<')
        yield return ["truncated-utf8", new byte[] { (byte)'<', (byte)'m', (byte)'s', (byte)'g', (byte)'>', 0xE2, 0x82, (byte)'<', (byte)'/', (byte)'m', (byte)'s', (byte)'g', (byte)'>' }];

        // UTF-8 encoded UTF-16 surrogate U+D800 (ED A0 80)
        yield return ["utf8-surrogate", new byte[] { (byte)'<', (byte)'m', (byte)'s', (byte)'g', (byte)'>', 0xED, 0xA0, 0x80, (byte)'<', (byte)'/', (byte)'m', (byte)'s', (byte)'g', (byte)'>' }];

        // Raw NUL byte (0x00) in UTF-8 text
        yield return ["raw-nul", new byte[] { (byte)'<', (byte)'m', (byte)'s', (byte)'g', (byte)'>', 0x00, (byte)'<', (byte)'/', (byte)'m', (byte)'s', (byte)'g', (byte)'>' }];

        // Raw C0 control bytes (0x01, 0x0B, 0x0C, 0x1F)
        yield return ["raw-soh-0x01", new byte[] { (byte)'<', (byte)'m', (byte)'s', (byte)'g', (byte)'>', 0x01, (byte)'<', (byte)'/', (byte)'m', (byte)'s', (byte)'g', (byte)'>' }];
        yield return ["raw-vt-0x0b", new byte[] { (byte)'<', (byte)'m', (byte)'s', (byte)'g', (byte)'>', 0x0B, (byte)'<', (byte)'/', (byte)'m', (byte)'s', (byte)'g', (byte)'>' }];
        yield return ["raw-ff-0x0c", new byte[] { (byte)'<', (byte)'m', (byte)'s', (byte)'g', (byte)'>', 0x0C, (byte)'<', (byte)'/', (byte)'m', (byte)'s', (byte)'g', (byte)'>' }];
        yield return ["raw-us-0x1f", new byte[] { (byte)'<', (byte)'m', (byte)'s', (byte)'g', (byte)'>', 0x1F, (byte)'<', (byte)'/', (byte)'m', (byte)'s', (byte)'g', (byte)'>' }];

        // UTF-8 BOM + conflicting UTF-16 encoding declaration
        yield return ["utf8-bom-vs-utf16-decl", Concat([0xEF, 0xBB, 0xBF], Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"UTF-16\"?><msg>x</msg>"))];

        // UTF-16LE BOM + conflicting UTF-8 encoding declaration
        var utf16Le = new UnicodeEncoding(bigEndian: false, byteOrderMark: true);
        yield return ["utf16le-bom-vs-utf8-decl", Concat(utf16Le.GetPreamble(), utf16Le.GetBytes("<?xml version=\"1.0\" encoding=\"UTF-8\"?><msg>x</msg>"))];

        // UTF-16LE BOM + unpaired high surrogate (0xD800)
        yield return ["utf16le-unpaired-surrogate", Concat([0xFF, 0xFE], Encoding.Unicode.GetBytes("<msg>"), [0x00, 0xD8], Encoding.Unicode.GetBytes("</msg>"))];
    }

    private static byte[] Concat(params byte[][] parts)
    {
        int total = 0;
        foreach (byte[] part in parts)
        {
            total += part.Length;
        }

        byte[] result = new byte[total];
        int offset = 0;
        foreach (byte[] part in parts)
        {
            part.CopyTo(result, offset);
            offset += part.Length;
        }

        return result;
    }

    [TestCaseSource(nameof(InvalidByteSequences))]
    public async Task Invalid_byte_sequences_and_bom_conflicts_are_rejected_in_both_editions(
        string caseName, byte[] rawBytes)
    {
        string.IsNullOrEmpty(caseName).ShouldBeFalse();

        foreach (Xml10Edition edition in BothEditions)
        {
            var options = new XmlSerializerOptions { XmlEdition = edition };

            // 1. CoreXmlReader
            using (var ms = new MemoryStream(rawBytes))
            using (CoreXmlReader reader = options.CreateReader(ms))
            {
                ShouldThrowExact<XmlProcessingException>(() =>
                {
                    while (reader.Read()) { }
                });
            }

            // 2. Buffered UTF-8 XmlSerializer
            ShouldThrowExact<XmlProcessingException>(() =>
                Serializer.Deserialize<MessageDto>(rawBytes.AsSpan(), options));

            // 3. Streaming PipeReader XmlSerializer
            var pipe = new Pipe();
            await pipe.Writer.WriteAsync(rawBytes);
            await pipe.Writer.CompleteAsync();
            await ShouldThrowExactAsync<XmlProcessingException>(async () =>
                await Serializer.DeserializeAsync<MessageDto>(pipe.Reader, options));
            await pipe.Reader.CompleteAsync();
        }
    }

    [XmlRoot("msg")]
    public sealed class MessageDto
    {
        [XmlText]
        public string? Text { get; set; }
    }
}
