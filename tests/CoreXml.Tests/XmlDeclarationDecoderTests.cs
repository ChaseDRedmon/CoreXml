using System.Text;
using CoreXml.Internal.Reader;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class XmlDeclarationDecoderTests
{
    [TestCase("utf-8",false)]
    [TestCase("utf-8",true)]
    [TestCase("utf-16le",false)]
    [TestCase("utf-16le",true)]
    [TestCase("utf-16be",false)]
    [TestCase("utf-16be",true)]
    [TestCase("windows-1252",false)]
    [TestCase("windows-1252",true)]
    [TestCase("iso-8859-1",false)]
    [TestCase("iso-8859-1",true)]
    public async Task DeclarationPublishesOneCharacterBeforePayloadSelection(string name, bool asyncIO)
    {
        Encoding encoding = name switch
        {
            "utf-16le" => Encoding.Unicode,
            "utf-16be" => Encoding.BigEndianUnicode,
            "windows-1252" => CodePagesEncodingProvider.Instance.GetEncoding(1252)!,
            "iso-8859-1" => Encoding.Latin1,
            _ => new UTF8Encoding(false, true)
        };
        string prefix = $"<?xml version='1.0' encoding='{name}'?>";
        string payload = name switch
        {
            "windows-1252" => "<r>“€é”</r>",
            "iso-8859-1" => "<r>ñéÿ</r>",
            _ => "<r>é水𐐀</r>"
        };
        byte[] bytes = [.. encoding.GetPreamble(), .. encoding.GetBytes(prefix + payload)];
        foreach (int size in new[] { 4, 5, 7, 16, 4096 })
        {
            using var source = new MemoryStream(bytes);
            using var decoder = new XmlStreamTextReader(source, strictUtf8Utf16: true,
                allowLatin1AndWindows1252: true, byteBufferSize: size);
            using var parser = new Utf16ParserInput(decoder);
            decoder.Attach(parser);
            char[] chars = new char[32];
            foreach (char expected in prefix)
            {
                Array.Fill(chars, '#');
                int count = asyncIO ? await decoder.ReadAsync(chars.AsMemory(1, 30)) : decoder.Read(chars, 1, 30);
                count.ShouldBe(1);
                chars[1].ShouldBe(expected);
                chars[0].ShouldBe('#');
                chars[2].ShouldBe('#');
            }
            decoder.CompleteEncoding(name);
            decoder.EncodingName.ShouldBe(encoding.WebName);
            var actual = new StringBuilder();
            int read;
            while ((read = asyncIO ? await decoder.ReadAsync(chars.AsMemory(1, 2)) : decoder.Read(chars, 1, 2)) != 0)
                actual.Append(chars, 1, read);
            actual.ToString().ShouldBe(payload);
            source.CanRead.ShouldBeTrue();
        }
    }
    [TestCase(65001)]
    [TestCase(1200)]
    [TestCase(1201)]
    public async Task PendingLowSurrogateSurvivesTheEncodingDecision(int codePage)
    {
        Encoding encoding = Encoding.GetEncoding(codePage);
        const string xml = "<𐐀>𐐁</𐐀>";
        byte[] bytes = [.. encoding.GetPreamble(), .. encoding.GetBytes(xml)];
        for (int size = 4; size <= 11; size++)
        {
            using var source = new MemoryStream(bytes);
            using var decoder = new XmlStreamTextReader(source, byteBufferSize: size);
            using var parser = new Utf16ParserInput(decoder);
            decoder.Attach(parser);
            char[] one = new char[1];
            for (int i = 0; i < xml.Length; i++)
            {
                (await decoder.ReadAsync(one.AsMemory())).ShouldBe(1);
                one[0].ShouldBe(xml[i]);
                if (i == 1) decoder.CompleteEncoding(null);
            }
            (await decoder.ReadAsync(one.AsMemory())).ShouldBe(0);
        }
    }
    [TestCase(65001)]
    [TestCase(1200)]
    [TestCase(1201)]
    public void TruncatedScalarAfterAsciiIsNeverReplacedOrLost(int codePage)
    {
        Encoding encoding = Encoding.GetEncoding(codePage);
        byte[] bytes = [.. encoding.GetPreamble(), .. encoding.GetBytes("<?xy𐐀")[..^1]];
        for (int size = 4; size <= 16; size++)
        {
            using var source = new MemoryStream(bytes);
            using var decoder = new XmlStreamTextReader(source, byteBufferSize: size);
            using var parser = new Utf16ParserInput(decoder);
            decoder.Attach(parser);
            char[] chars = new char[16];
            foreach (char c in "<?xy")
            {
                decoder.Read(chars, 0, chars.Length).ShouldBe(1);
                chars[0].ShouldBe(c);
            }
            var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => _ = decoder.Read(chars, 0, chars.Length));
            error.Code.ShouldBe(ParserErrorCode.InvalidEncoding);
            error.InnerException.ShouldBeOfType<DecoderFallbackException>();
        }
    }
    [TestCase(1200,false)]
    [TestCase(1200,true)]
    [TestCase(1201,false)]
    [TestCase(1201,true)]
    public async Task Utf16Prefix_ReadsOnlyThroughThePublishedScalar(int codePage, bool asyncIO)
    {
        Encoding encoding = Encoding.GetEncoding(codePage);
        foreach (bool bom in new[] { false, true })
        {
            string? label = bom ? null : (codePage == 1200 ? "utf-16le" : "utf-16be");
            string prefix = bom ? "<?xml version='1.0'?>" : $"<?xml version='1.0' encoding='{label}'?>";
            const string payload = "<𐐀>é😀</𐐀>";
            byte[] marker = bom ? encoding.GetPreamble() : [];
            using var source = new SplitInput([.. marker, .. encoding.GetBytes(prefix + payload)]);
            using var decoder = new XmlStreamTextReader(source, byteBufferSize: 5);
            using var parser = new Utf16ParserInput(decoder);
            decoder.Attach(parser);
            char[] chars = ['#', '#', '#'];
            for (int i = 0; i < prefix.Length; i++)
            {
                int count = asyncIO ? await decoder.ReadAsync(chars.AsMemory(1, 1)) : decoder.Read(chars, 1, 1);
                count.ShouldBe(1);
                chars[1].ShouldBe(prefix[i]);
                source.Position.ShouldBe(Math.Max(4, marker.Length + 2L * (i + 1)));
            }
            decoder.CompleteEncoding(label);
            foreach (char c in payload)
            {
                int count = asyncIO ? await decoder.ReadAsync(chars.AsMemory(1, 1)) : decoder.Read(chars, 1, 1);
                count.ShouldBe(1);
                chars[1].ShouldBe(c);
                chars[0].ShouldBe('#');
                chars[2].ShouldBe('#');
            }
            (asyncIO ? await decoder.ReadAsync(chars.AsMemory(1, 1)) : decoder.Read(chars, 1, 1)).ShouldBe(0);
        }
    }
    [TestCase(1200,false)]
    [TestCase(1200,true)]
    [TestCase(1201,false)]
    [TestCase(1201,true)]
    public async Task Utf16Prefix_PreservesSplitFallbackBytesAndIndex(int codePage, bool asyncIO)
    {
        var encoding = new UnicodeEncoding(codePage == 1201, byteOrderMark: true, throwOnInvalidBytes: true);
        byte[] scalar = encoding.GetBytes("𐐀");
        byte[][] invalid = [scalar[..1], scalar[..2], scalar[..3], scalar[2..], [.. scalar[..2], .. encoding.GetBytes("x")]];
        foreach (byte[] tail in invalid)
        {
            char[] chars = new char[2];
            var expected = ShouldlyTestExtensions.ShouldThrowExact<DecoderFallbackException>(() =>
            {
                Decoder reference = encoding.GetDecoder();
                for (int i = 0; i < tail.Length; i++)
                    reference.Convert(tail.AsSpan(i, 1), chars, false, out _, out _, out _);
                reference.Convert(ReadOnlySpan<byte>.Empty, chars, true, out _, out _, out _);
            });

            using var source = new SplitInput([.. encoding.GetPreamble(), .. encoding.GetBytes("<?x"), .. tail]);
            using var decoder = new XmlStreamTextReader(source, byteBufferSize: 5);
            using var parser = new Utf16ParserInput(decoder);
            decoder.Attach(parser);
            foreach (char c in "<?x")
            {
                int count = asyncIO ? await decoder.ReadAsync(chars.AsMemory()) : decoder.Read(chars, 0, chars.Length);
                count.ShouldBe(1);
                chars[0].ShouldBe(c);
            }
            var error = asyncIO
                ? await ShouldlyTestExtensions.ShouldThrowExactAsync<ParserFailure>(() => decoder.ReadAsync(chars.AsMemory()).AsTask())
                : ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => _ = decoder.Read(chars, 0, chars.Length));
            error.Code.ShouldBe(ParserErrorCode.InvalidEncoding);
            var actual = error.InnerException.ShouldBeOfType<DecoderFallbackException>();
            actual.Index.ShouldBe(expected.Index);
            actual.BytesUnknown.ShouldBe(expected.BytesUnknown);
        }
    }

    private sealed class SplitInput(byte[] bytes) : MemoryStream(bytes)
    {
        public override int Read(byte[] buffer, int offset, int count) =>
            base.Read(buffer, offset, Math.Min(1, count));

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            return base.Read(buffer.Span[..Math.Min(1, buffer.Length)]);
        }
    }
}
