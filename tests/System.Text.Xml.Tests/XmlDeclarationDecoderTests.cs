using System.Text;
using System.Text.Xml.Internal.Reader;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class XmlDeclarationDecoderTests
{
    [Theory]
    [InlineData("utf-8", false)]
    [InlineData("utf-8", true)]
    [InlineData("utf-16le", false)]
    [InlineData("utf-16le", true)]
    [InlineData("utf-16be", false)]
    [InlineData("utf-16be", true)]
    [InlineData("windows-1252", false)]
    [InlineData("windows-1252", true)]
    [InlineData("iso-8859-1", false)]
    [InlineData("iso-8859-1", true)]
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
            using var parser = new ParserInput(decoder);
            decoder.Attach(parser);
            char[] chars = new char[32];
            foreach (char expected in prefix)
            {
                Array.Fill(chars, '#');
                int count = asyncIO ? await decoder.ReadAsync(chars.AsMemory(1, 30)) : decoder.Read(chars, 1, 30);
                Assert.Equal(1, count);
                Assert.Equal(expected, chars[1]);
                Assert.Equal('#', chars[0]);
                Assert.Equal('#', chars[2]);
            }
            decoder.CompleteEncoding(name);
            Assert.Equal(encoding.WebName, decoder.EncodingName);
            var actual = new StringBuilder();
            int read;
            while ((read = asyncIO ? await decoder.ReadAsync(chars.AsMemory(1, 2)) : decoder.Read(chars, 1, 2)) != 0)
                actual.Append(chars, 1, read);
            Assert.Equal(payload, actual.ToString());
            Assert.True(source.CanRead);
        }
    }

    [Theory]
    [InlineData(65001)]
    [InlineData(1200)]
    [InlineData(1201)]
    public async Task PendingLowSurrogateSurvivesTheEncodingDecision(int codePage)
    {
        Encoding encoding = Encoding.GetEncoding(codePage);
        const string xml = "<𐐀>𐐁</𐐀>";
        byte[] bytes = [.. encoding.GetPreamble(), .. encoding.GetBytes(xml)];
        for (int size = 4; size <= 11; size++)
        {
            using var source = new MemoryStream(bytes);
            using var decoder = new XmlStreamTextReader(source, byteBufferSize: size);
            using var parser = new ParserInput(decoder);
            decoder.Attach(parser);
            char[] one = new char[1];
            for (int i = 0; i < xml.Length; i++)
            {
                Assert.Equal(1, await decoder.ReadAsync(one.AsMemory()));
                Assert.Equal(xml[i], one[0]);
                if (i == 1) decoder.CompleteEncoding(null);
            }
            Assert.Equal(0, await decoder.ReadAsync(one.AsMemory()));
        }
    }

    [Theory]
    [InlineData(65001)]
    [InlineData(1200)]
    [InlineData(1201)]
    public void TruncatedScalarAfterAsciiIsNeverReplacedOrLost(int codePage)
    {
        Encoding encoding = Encoding.GetEncoding(codePage);
        byte[] bytes = [.. encoding.GetPreamble(), .. encoding.GetBytes("<?xy𐐀")[..^1]];
        for (int size = 4; size <= 16; size++)
        {
            using var source = new MemoryStream(bytes);
            using var decoder = new XmlStreamTextReader(source, byteBufferSize: size);
            using var parser = new ParserInput(decoder);
            decoder.Attach(parser);
            char[] chars = new char[16];
            foreach (char c in "<?xy")
            {
                Assert.Equal(1, decoder.Read(chars, 0, chars.Length));
                Assert.Equal(c, chars[0]);
            }
            var error = Assert.Throws<ParserFailure>(() => decoder.Read(chars, 0, chars.Length));
            Assert.Equal(ParserErrorCode.InvalidEncoding, error.Code);
            Assert.IsType<DecoderFallbackException>(error.InnerException);
        }
    }

    [Theory]
    [InlineData(1200, false)]
    [InlineData(1200, true)]
    [InlineData(1201, false)]
    [InlineData(1201, true)]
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
            using var parser = new ParserInput(decoder);
            decoder.Attach(parser);
            char[] chars = ['#', '#', '#'];
            for (int i = 0; i < prefix.Length; i++)
            {
                int count = asyncIO ? await decoder.ReadAsync(chars.AsMemory(1, 1)) : decoder.Read(chars, 1, 1);
                Assert.Equal(1, count);
                Assert.Equal(prefix[i], chars[1]);
                Assert.Equal(Math.Max(4, marker.Length + 2L * (i + 1)), source.Position);
            }
            decoder.CompleteEncoding(label);
            foreach (char c in payload)
            {
                int count = asyncIO ? await decoder.ReadAsync(chars.AsMemory(1, 1)) : decoder.Read(chars, 1, 1);
                Assert.Equal(1, count);
                Assert.Equal(c, chars[1]);
                Assert.Equal('#', chars[0]);
                Assert.Equal('#', chars[2]);
            }
            Assert.Equal(0, asyncIO ? await decoder.ReadAsync(chars.AsMemory(1, 1)) : decoder.Read(chars, 1, 1));
        }
    }

    [Theory]
    [InlineData(1200, false)]
    [InlineData(1200, true)]
    [InlineData(1201, false)]
    [InlineData(1201, true)]
    public async Task Utf16Prefix_PreservesSplitFallbackBytesAndIndex(int codePage, bool asyncIO)
    {
        var encoding = new UnicodeEncoding(codePage == 1201, byteOrderMark: true, throwOnInvalidBytes: true);
        byte[] scalar = encoding.GetBytes("𐐀");
        byte[][] invalid = [scalar[..1], scalar[..2], scalar[..3], scalar[2..], [.. scalar[..2], .. encoding.GetBytes("x")]];
        foreach (byte[] tail in invalid)
        {
            char[] chars = new char[2];
            var expected = Assert.Throws<DecoderFallbackException>(() =>
            {
                Decoder reference = encoding.GetDecoder();
                for (int i = 0; i < tail.Length; i++)
                    reference.Convert(tail.AsSpan(i, 1), chars, false, out _, out _, out _);
                reference.Convert(ReadOnlySpan<byte>.Empty, chars, true, out _, out _, out _);
            });

            using var source = new SplitInput([.. encoding.GetPreamble(), .. encoding.GetBytes("<?x"), .. tail]);
            using var decoder = new XmlStreamTextReader(source, byteBufferSize: 5);
            using var parser = new ParserInput(decoder);
            decoder.Attach(parser);
            foreach (char c in "<?x")
            {
                int count = asyncIO ? await decoder.ReadAsync(chars.AsMemory()) : decoder.Read(chars, 0, chars.Length);
                Assert.Equal(1, count);
                Assert.Equal(c, chars[0]);
            }
            var error = asyncIO
                ? await Assert.ThrowsAsync<ParserFailure>(() => decoder.ReadAsync(chars.AsMemory()).AsTask())
                : Assert.Throws<ParserFailure>(() => decoder.Read(chars, 0, chars.Length));
            Assert.Equal(ParserErrorCode.InvalidEncoding, error.Code);
            var actual = Assert.IsType<DecoderFallbackException>(error.InnerException);
            Assert.Equal(expected.Index, actual.Index);
            Assert.Equal(expected.BytesUnknown, actual.BytesUnknown);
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
