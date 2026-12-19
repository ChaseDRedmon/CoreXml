using System.Buffers;
using System.IO;
using System.Text;
using System.Text.Xml;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace System.Text.Xml.Tests;

public sealed class UpstreamS1bPrimitivesTests
{
    #region Utf8XmlReader.TryUnescapeUtf8 (XmlVersion overload)

    [Theory]
    [InlineData(XmlVersion.Xml10)]
    [InlineData(XmlVersion.Xml11)]
    public void TryUnescapeUtf8_PredefinedEntitiesAndCharRefs(XmlVersion version)
    {
        ReadOnlySpan<byte> raw = "a&lt;b&gt;c&amp;d&quot;e&apos;f&#65;&#x42;&#x20AC;&#x1F600;"u8;
        byte[] dest = new byte[raw.Length];

        Assert.True(Utf8XmlReader.TryUnescapeUtf8(raw, XmlTokenType.Text, version, dest, out int written));
        Assert.Equal("a<b>c&d\"e'fAB€😀", Encoding.UTF8.GetString(dest, 0, written));
    }

    [Fact]
    public void TryUnescapeUtf8_Xml10VsXml11_LineEndingNormalization_Text()
    {
        // Input contains CR, CRLF, CR+NEL, NEL (U+0085), LS (U+2028)
        byte[] raw = Encoding.UTF8.GetBytes("a\rb\r\nc\r\u0085d\u0085e\u2028f");
        byte[] dest10 = new byte[raw.Length];
        byte[] dest11 = new byte[raw.Length];

        Assert.True(Utf8XmlReader.TryUnescapeUtf8(raw, XmlTokenType.Text, XmlVersion.Xml10, dest10, out int w10));
        Assert.Equal("a\nb\nc\n\u0085d\u0085e\u2028f", Encoding.UTF8.GetString(dest10, 0, w10));

        Assert.True(Utf8XmlReader.TryUnescapeUtf8(raw, XmlTokenType.Text, XmlVersion.Xml11, dest11, out int w11));
        Assert.Equal("a\nb\nc\nd\ne\nf", Encoding.UTF8.GetString(dest11, 0, w11));
    }

    [Fact]
    public void TryUnescapeUtf8_Xml10VsXml11_LineEndingNormalization_Attribute()
    {
        byte[] raw = Encoding.UTF8.GetBytes("a\tb\nc\rd\r\ne\r\u0085f\u0085g\u2028h\r\u2028i");
        byte[] dest10 = new byte[raw.Length];
        byte[] dest11 = new byte[raw.Length];

        Assert.True(Utf8XmlReader.TryUnescapeUtf8(raw, XmlTokenType.Attribute, XmlVersion.Xml10, dest10, out int w10));
        Assert.Equal("a b c d e \u0085f\u0085g\u2028h \u2028i", Encoding.UTF8.GetString(dest10, 0, w10));

        Assert.True(Utf8XmlReader.TryUnescapeUtf8(raw, XmlTokenType.Attribute, XmlVersion.Xml11, dest11, out int w11));
        // CR+NEL collapses to a single space; CR+LS becomes two spaces.
        Assert.Equal("a b c d e f g h  i", Encoding.UTF8.GetString(dest11, 0, w11));
    }

    [Theory]
    [InlineData("&#x1;", "\u0001")]
    [InlineData("&#x8;", "\u0008")]
    [InlineData("&#xB;", "\u000B")]
    [InlineData("&#xC;", "\u000C")]
    [InlineData("&#x1F;", "\u001F")]
    public void TryUnescapeUtf8_Xml11C0ControlCharRefs_AllowedInXml11_RejectedInXml10(string rawText, string expected)
    {
        byte[] raw = Encoding.UTF8.GetBytes(rawText);
        byte[] dest = new byte[raw.Length];

        Assert.Throws<FormatException>(() =>
            Utf8XmlReader.TryUnescapeUtf8(raw, XmlTokenType.Text, XmlVersion.Xml10, dest, out _));

        Assert.True(Utf8XmlReader.TryUnescapeUtf8(raw, XmlTokenType.Text, XmlVersion.Xml11, dest, out int written));
        Assert.Equal(expected, Encoding.UTF8.GetString(dest, 0, written));
    }

    [Theory]
    [InlineData("&#x7F;", "\u007F")]
    [InlineData("&#x84;", "\u0084")]
    [InlineData("&#x86;", "\u0086")]
    [InlineData("&#x9F;", "\u009F")]
    public void TryUnescapeUtf8_Xml11NonC0RestrictedCharRefs_AllowedInBothVersions(string rawText, string expected)
    {
        byte[] raw = Encoding.UTF8.GetBytes(rawText);
        byte[] dest = new byte[raw.Length];

        Assert.True(Utf8XmlReader.TryUnescapeUtf8(raw, XmlTokenType.Text, XmlVersion.Xml10, dest, out int w10));
        Assert.Equal(expected, Encoding.UTF8.GetString(dest, 0, w10));

        Assert.True(Utf8XmlReader.TryUnescapeUtf8(raw, XmlTokenType.Text, XmlVersion.Xml11, dest, out int w11));
        Assert.Equal(expected, Encoding.UTF8.GetString(dest, 0, w11));
    }

    [Theory]
    [InlineData("&#x0;")]
    [InlineData("&#0;")]
    [InlineData("&#xD800;")]
    [InlineData("&#xDFFF;")]
    [InlineData("&#xFFFE;")]
    [InlineData("&#xFFFF;")]
    [InlineData("&#x110000;")]
    [InlineData("&unknown;")]
    [InlineData("&amp")]
    public void TryUnescapeUtf8_IllegalCharRefsAndEntities_ThrowInBothVersions(string rawText)
    {
        byte[] raw = Encoding.UTF8.GetBytes(rawText);
        byte[] dest = new byte[Math.Max(raw.Length, 16)];

        Assert.Throws<FormatException>(() =>
            Utf8XmlReader.TryUnescapeUtf8(raw, XmlTokenType.Text, XmlVersion.Xml10, dest, out _));
        Assert.Throws<FormatException>(() =>
            Utf8XmlReader.TryUnescapeUtf8(raw, XmlTokenType.Text, XmlVersion.Xml11, dest, out _));
    }

    [Fact]
    public void TryUnescapeUtf8_DestinationTooSmall_ReturnsFalseWithoutMutation()
    {
        byte[] raw = "hello&amp;world"u8.ToArray();
        byte[] dest = [0xAA, 0xBB, 0xCC, 0xDD];

        Assert.False(Utf8XmlReader.TryUnescapeUtf8(raw, XmlTokenType.Text, XmlVersion.Xml11, dest, out int written));
        Assert.Equal(0, written);
        Assert.Equal(new byte[] { 0xAA, 0xBB, 0xCC, 0xDD }, dest);
    }

    [Fact]
    public void TryUnescapeUtf8_InvalidEnumArguments_Throw()
    {
        byte[] raw = "abc"u8.ToArray();
        byte[] dest = new byte[16];

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Utf8XmlReader.TryUnescapeUtf8(raw, XmlTokenType.Text, (XmlVersion)99, dest, out _));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Utf8XmlReader.TryUnescapeUtf8([], XmlTokenType.Text, (XmlVersion)99, dest, out _));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Utf8XmlReader.TryUnescapeUtf8(raw, XmlTokenType.StartElement, XmlVersion.Xml11, dest, out _));
    }

    [Fact]
    public void TryUnescapeUtf8_OverlappingBuffers_AllDirectionsWork()
    {
        byte[] text = Encoding.UTF8.GetBytes("a&amp;b\u0085c\u2028d");
        string expected = "a&b\nc\nd";

        // Same buffer (offset == 0)
        byte[] same = [.. text];
        Assert.True(Utf8XmlReader.TryUnescapeUtf8(same, XmlTokenType.Text, XmlVersion.Xml11, same, out int wSame));
        Assert.Equal(expected, Encoding.UTF8.GetString(same, 0, wSame));

        // Backward overlap (destination starts before source)
        byte[] back = new byte[text.Length + 4];
        text.CopyTo(back, 4);
        Assert.True(Utf8XmlReader.TryUnescapeUtf8(
            back.AsSpan(4, text.Length),
            XmlTokenType.Text,
            XmlVersion.Xml11,
            back.AsSpan(0, text.Length),
            out int wBack));
        Assert.Equal(expected, Encoding.UTF8.GetString(back, 0, wBack));

        // Forward overlap (destination starts inside source)
        byte[] fwd = new byte[text.Length + 4];
        text.CopyTo(fwd, 0);
        Assert.True(Utf8XmlReader.TryUnescapeUtf8(
            fwd.AsSpan(0, text.Length),
            XmlTokenType.Text,
            XmlVersion.Xml11,
            fwd.AsSpan(2, text.Length),
            out int wFwd));
        Assert.Equal(expected, Encoding.UTF8.GetString(fwd, 2, wFwd));
    }

    [Fact]
    public void TryUnescapeUtf8_NonEntityTokens_DoNotExpandEntitiesButNormalizeLineEndings()
    {
        byte[] raw = Encoding.UTF8.GetBytes("a&amp;b\u0085c");
        byte[] dest = new byte[raw.Length];

        Assert.True(Utf8XmlReader.TryUnescapeUtf8(raw, XmlTokenType.Comment, XmlVersion.Xml11, dest, out int written));
        Assert.Equal("a&amp;b\nc", Encoding.UTF8.GetString(dest, 0, written));
    }

    [Fact]
    public void TryUnescapeUtf8_EmptyInput_ReturnsTrueZero()
    {
        byte[] dest = new byte[4];
        Assert.True(Utf8XmlReader.TryUnescapeUtf8([], XmlTokenType.Text, XmlVersion.Xml11, dest, out int written));
        Assert.Equal(0, written);
    }

    [Fact]
    public void TryUnescapeUtf8_LargeInputOver512Bytes_TooSmallReturnsFalse_SufficientSucceeds()
    {
        string content = new string('a', 600) + "&amp;\u0085z";
        byte[] raw = Encoding.UTF8.GetBytes(content);
        string expected = new string('a', 600) + "&\nz";

        byte[] small = new byte[50];
        Assert.False(Utf8XmlReader.TryUnescapeUtf8(raw, XmlTokenType.Text, XmlVersion.Xml11, small, out int wSmall));
        Assert.Equal(0, wSmall);

        byte[] large = new byte[raw.Length];
        Assert.True(Utf8XmlReader.TryUnescapeUtf8(raw, XmlTokenType.Text, XmlVersion.Xml11, large, out int wLarge));
        Assert.Equal(expected, Encoding.UTF8.GetString(large, 0, wLarge));
    }

    #endregion

    #region XmlName.IsValidName (UTF-8 overload)

    [Fact]
    public void IsValidNameUtf8_BasicAsciiAndColons()
    {
        Assert.False(XmlName.IsValidName(""u8));
        Assert.True(XmlName.IsValidName("a"u8));
        Assert.True(XmlName.IsValidName("_foo-1.2"u8));
        Assert.True(XmlName.IsValidName("ns:local"u8));
        Assert.True(XmlName.IsValidName(":leading"u8));
        Assert.True(XmlName.IsValidName("trailing:"u8));
        Assert.True(XmlName.IsValidName("a:b:c"u8));
        Assert.True(XmlName.IsValidName(":"u8));
        Assert.False(XmlName.IsValidName("0abc"u8));
        Assert.False(XmlName.IsValidName("-abc"u8));
        Assert.False(XmlName.IsValidName(".abc"u8));
        Assert.False(XmlName.IsValidName("a b"u8));
        Assert.False(XmlName.IsValidName("a/b"u8));
        Assert.False(XmlName.IsValidName("a\0b"u8));
    }

    [Fact]
    public void IsValidNameUtf8_FourthVsFifthVsXml11_Differences()
    {
        // U+0132 (LATIN CAPITAL LIGATURE IJ): rejected in 4e, allowed in 5e and XML 1.1.
        byte[] u0132 = Encoding.UTF8.GetBytes("\u0132");
        Assert.False(XmlName.IsValidName(u0132, Xml10Edition.Fourth, XmlVersion.Xml10));
        Assert.True(XmlName.IsValidName(u0132, Xml10Edition.Fifth, XmlVersion.Xml10));
        Assert.True(XmlName.IsValidName(u0132, Xml10Edition.Fifth, XmlVersion.Xml11));

        // U+200C (ZWNJ) as start char: rejected in 4e, allowed in 5e and XML 1.1.
        byte[] zwnj = Encoding.UTF8.GetBytes("\u200C");
        Assert.False(XmlName.IsValidName(zwnj, Xml10Edition.Fourth, XmlVersion.Xml10));
        Assert.True(XmlName.IsValidName(zwnj, Xml10Edition.Fifth, XmlVersion.Xml10));
        Assert.True(XmlName.IsValidName(zwnj, Xml10Edition.Fifth, XmlVersion.Xml11));

        // U+10000 (supplementary astral plane): rejected in 4e, allowed in 5e and XML 1.1.
        byte[] astralStart = Encoding.UTF8.GetBytes("\U00010000a");
        Assert.False(XmlName.IsValidName(astralStart, Xml10Edition.Fourth, XmlVersion.Xml10));
        Assert.True(XmlName.IsValidName(astralStart, Xml10Edition.Fifth, XmlVersion.Xml10));
        Assert.True(XmlName.IsValidName(astralStart, Xml10Edition.Fifth, XmlVersion.Xml11));

        // U+EFFFF is max allowed NameStartChar in 5e/1.1; U+F0000 is disallowed.
        byte[] maxAllowed = Encoding.UTF8.GetBytes("\U000EFFFF");
        byte[] aboveMax = Encoding.UTF8.GetBytes("\U000F0000");
        Assert.True(XmlName.IsValidName(maxAllowed, Xml10Edition.Fifth, XmlVersion.Xml11));
        Assert.False(XmlName.IsValidName(aboveMax, Xml10Edition.Fifth, XmlVersion.Xml11));

        // U+203F (undertie) as NameChar: rejected in 4e, allowed in 5e and XML 1.1.
        byte[] undertie = Encoding.UTF8.GetBytes("a\u203Fb");
        Assert.False(XmlName.IsValidName(undertie, Xml10Edition.Fourth, XmlVersion.Xml10));
        Assert.True(XmlName.IsValidName(undertie, Xml10Edition.Fifth, XmlVersion.Xml10));
        Assert.True(XmlName.IsValidName(undertie, Xml10Edition.Fifth, XmlVersion.Xml11));

        // U+02D0 (modifier letter triangular colon) as NameStartChar: rejected in 4e (NameChar-only),
        // allowed in 5e and XML 1.1; allowed as NameChar in all three.
        byte[] triangularColonStart = Encoding.UTF8.GetBytes("\u02D0b");
        byte[] triangularColonCont = Encoding.UTF8.GetBytes("a\u02D0b");
        Assert.False(XmlName.IsValidName(triangularColonStart, Xml10Edition.Fourth, XmlVersion.Xml10));
        Assert.True(XmlName.IsValidName(triangularColonStart, Xml10Edition.Fifth, XmlVersion.Xml10));
        Assert.True(XmlName.IsValidName(triangularColonStart, Xml10Edition.Fifth, XmlVersion.Xml11));
        Assert.True(XmlName.IsValidName(triangularColonCont, Xml10Edition.Fourth, XmlVersion.Xml10));
        Assert.True(XmlName.IsValidName(triangularColonCont, Xml10Edition.Fifth, XmlVersion.Xml10));
        Assert.True(XmlName.IsValidName(triangularColonCont, Xml10Edition.Fifth, XmlVersion.Xml11));

        // Mixed non-ASCII + ASCII continuation.
        byte[] mixed = Encoding.UTF8.GetBytes("é_foo-1:bar");
        Assert.True(XmlName.IsValidName(mixed, Xml10Edition.Fourth, XmlVersion.Xml10));
        Assert.True(XmlName.IsValidName(mixed, Xml10Edition.Fifth, XmlVersion.Xml10));
        Assert.True(XmlName.IsValidName(mixed, Xml10Edition.Fifth, XmlVersion.Xml11));
    }

    [Fact]
    public void IsValidNameUtf8_MatchesUtf16Overload_OnRepresentativeSamples()
    {
        string[] samples =
        [
            "",
            "root",
            "ns:root",
            ":root",
            "1bad",
            "a\u00B7b",
            "\u00B7bad",
            "a\u0300b",
            "\u0300bad",
            "a\u036Fb",
            "a\u2040b",
            "\u0132",
            "\u02D0",
            "a\u02D0",
            "\U00010300\U00010301",
            "a\U00010300b",
            "\u200D",
            "a\u2028b",
            "\uFFFD",
            "\uFFFE",
            "\uFFFF",
        ];

        foreach (string s in samples)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(s);
            Assert.Equal(XmlName.IsValidName(s, Xml10Edition.Fourth), XmlName.IsValidName(utf8, Xml10Edition.Fourth));
            Assert.Equal(XmlName.IsValidName(s, Xml10Edition.Fifth), XmlName.IsValidName(utf8, Xml10Edition.Fifth));
            Assert.Equal(XmlName.IsValidName(s, Xml10Edition.Fifth), XmlName.IsValidName(utf8, Xml10Edition.Fifth, XmlVersion.Xml11));
        }
    }

    [Theory]
    [InlineData(new byte[] { 0xC0, 0xAF })]             // overlong '/'
    [InlineData(new byte[] { 0xC1, 0x81 })]             // overlong 'A'
    [InlineData(new byte[] { 0xE0, 0x80, 0xAF })]       // overlong 3-byte
    [InlineData(new byte[] { 0xED, 0xA0, 0x80 })]       // UTF-8 encoded surrogate U+D800
    [InlineData(new byte[] { 0xED, 0xBF, 0xBF })]       // UTF-8 encoded surrogate U+DFFF
    [InlineData(new byte[] { 0xF4, 0x90, 0x80, 0x80 })] // > U+10FFFF
    [InlineData(new byte[] { 0xC3 })]                   // truncated 2-byte
    [InlineData(new byte[] { (byte)'a', 0xC3 })]        // truncated continuation
    [InlineData(new byte[] { (byte)'a', 0xE2, 0x80 })]  // truncated 3-byte continuation
    [InlineData(new byte[] { 0x80 })]                   // lone continuation byte
    [InlineData(new byte[] { 0xFF })]                   // invalid lead byte
    public void IsValidNameUtf8_InvalidUtf8_ReturnsFalse(byte[] invalidUtf8)
    {
        Assert.False(XmlName.IsValidName(invalidUtf8, Xml10Edition.Fourth));
        Assert.False(XmlName.IsValidName(invalidUtf8, Xml10Edition.Fifth));
        Assert.False(XmlName.IsValidName(invalidUtf8, Xml10Edition.Fifth, XmlVersion.Xml11));
    }

    [Fact]
    public void IsValidNameUtf8_InvalidEnumsOrCombination_Throw()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => XmlName.IsValidName("a"u8, (Xml10Edition)99));
        Assert.Throws<ArgumentOutOfRangeException>(() => XmlName.IsValidName("a"u8, Xml10Edition.Fifth, (XmlVersion)99));
        Assert.Throws<ArgumentException>(() => XmlName.IsValidName("a"u8, Xml10Edition.Fourth, XmlVersion.Xml11));
    }

    #endregion

    #region XmlStreamBufferWriter

    private sealed class TrackingMemoryStream : MemoryStream
    {
        private bool _inWriteAsync;
        private bool _inFlushAsync;
        public int WriteCallCount { get; private set; }
        public int FlushCallCount { get; private set; }
        public bool IsDisposed { get; private set; }

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (!_inWriteAsync)
                WriteCallCount++;
            base.Write(buffer, offset, count);
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            WriteCallCount++;
            _inWriteAsync = true;
            try
            {
                return base.WriteAsync(buffer, cancellationToken);
            }
            finally
            {
                _inWriteAsync = false;
            }
        }

        public override void Flush()
        {
            if (!_inFlushAsync)
                FlushCallCount++;
            base.Flush();
        }

        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            FlushCallCount++;
            _inFlushAsync = true;
            try
            {
                return base.FlushAsync(cancellationToken);
            }
            finally
            {
                _inFlushAsync = false;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                IsDisposed = true;
            base.Dispose(disposing);
        }
    }

    private sealed class ReadOnlyStream : MemoryStream
    {
        public override bool CanWrite => false;
    }

    [Fact]
    public void XmlStreamBufferWriter_ConstructorValidation()
    {
        Assert.Throws<ArgumentNullException>(() => new XmlStreamBufferWriter(null!));
        Assert.Throws<ArgumentException>(() => new XmlStreamBufferWriter(new ReadOnlyStream()));
        Assert.Throws<ArgumentOutOfRangeException>(() => new XmlStreamBufferWriter(new MemoryStream(), bufferSize: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new XmlStreamBufferWriter(new MemoryStream(), bufferSize: -16));
    }

    [Fact]
    public void XmlStreamBufferWriter_BatchesWritesAndFlushesAtThreshold()
    {
        using var stream = new TrackingMemoryStream();
        using var writer = new XmlStreamBufferWriter(stream, bufferSize: 32, leaveOpen: true);

        byte[] p1 = Encoding.ASCII.GetBytes("0123456789"); // 10 bytes
        byte[] p2 = Encoding.ASCII.GetBytes("abcdefghij"); // 10 bytes
        byte[] p3 = Encoding.ASCII.GetBytes("ABCDEFGHIJKL"); // 12 bytes -> hits 32

        p1.CopyTo(writer.GetSpan(p1.Length));
        writer.Advance(p1.Length);
        Assert.Equal(0, stream.WriteCallCount);
        Assert.Equal(10, writer.BufferedBytes);
        Assert.Equal(10, writer.BytesWritten);

        p2.CopyTo(writer.GetMemory(p2.Length).Span);
        writer.Advance(p2.Length);
        Assert.Equal(0, stream.WriteCallCount);
        Assert.Equal(20, writer.BufferedBytes);
        Assert.Equal(20, writer.BytesWritten);

        p3.CopyTo(writer.GetSpan(p3.Length));
        writer.Advance(p3.Length);
        Assert.Equal(1, stream.WriteCallCount);
        Assert.Equal(0, writer.BufferedBytes);
        Assert.Equal(32, writer.BytesWritten);
        Assert.Equal("0123456789abcdefghijABCDEFGHIJKL", Encoding.ASCII.GetString(stream.ToArray()));
    }

    [Fact]
    public void XmlStreamBufferWriter_NonPowerOfTwoThreshold_FlushesAtRequestedBufferSize()
    {
        using var stream = new TrackingMemoryStream();
        using var writer = new XmlStreamBufferWriter(stream, bufferSize: 30, leaveOpen: true);

        byte[] data = new byte[30];
        data.AsSpan().Fill((byte)'x');
        data.CopyTo(writer.GetSpan(30));
        writer.Advance(30);

        Assert.Equal(1, stream.WriteCallCount);
        Assert.Equal(0, writer.BufferedBytes);
        Assert.Equal(30, writer.BytesWritten);
        Assert.Equal(data, stream.ToArray());
    }

    [Fact]
    public void XmlStreamBufferWriter_OversizedSingleWrite_FlushesAndShrinksCleanly()
    {
        using var stream = new TrackingMemoryStream();
        using var writer = new XmlStreamBufferWriter(stream, bufferSize: 16, leaveOpen: true);

        byte[] small = Encoding.ASCII.GetBytes("hello");
        small.CopyTo(writer.GetSpan(small.Length));
        writer.Advance(small.Length);
        Assert.Equal(0, stream.WriteCallCount);

        // Oversized write larger than bufferSize (and larger than ArrayPool.Rent(16) bucket).
        byte[] large = new byte[512];
        for (int i = 0; i < large.Length; i++)
            large[i] = (byte)('A' + (i % 26));

        Span<byte> bigSpan = writer.GetSpan(large.Length);
        Assert.True(bigSpan.Length >= large.Length);
        // Existing buffered bytes were flushed before renting the oversized buffer.
        Assert.Equal(1, stream.WriteCallCount);
        Assert.Equal(0, writer.BufferedBytes);
        Assert.Equal(5, writer.BytesWritten);

        large.CopyTo(bigSpan);
        writer.Advance(large.Length);
        // Oversized write flushes immediately and resets BufferedBytes to 0.
        Assert.Equal(2, stream.WriteCallCount);
        Assert.Equal(0, writer.BufferedBytes);
        Assert.Equal(517, writer.BytesWritten);

        // Subsequent small write resumes normal batching without immediate flush.
        byte[] tail = Encoding.ASCII.GetBytes("!");
        tail.CopyTo(writer.GetSpan(tail.Length));
        writer.Advance(tail.Length);
        Assert.Equal(2, stream.WriteCallCount);
        Assert.Equal(1, writer.BufferedBytes);
        Assert.Equal(518, writer.BytesWritten);

        writer.Flush();
        Assert.Equal(3, stream.WriteCallCount);
        Assert.Equal(1, stream.FlushCallCount);
        Assert.Equal(0, writer.BufferedBytes);
        byte[] actual = stream.ToArray();
        Assert.Equal(518, actual.Length);
        Assert.Equal(small, actual[..5]);
        Assert.Equal(large, actual[5..517]);
        Assert.Equal(tail, actual[517..]);
    }

    [Fact]
    public async Task XmlStreamBufferWriter_AsyncFlushAndDisposeAsync()
    {
        using var stream = new TrackingMemoryStream();
        await using (var writer = new XmlStreamBufferWriter(stream, bufferSize: 64, leaveOpen: true))
        {
            byte[] part1 = Encoding.ASCII.GetBytes("first-part");
            part1.CopyTo(writer.GetMemory(part1.Length).Span);
            writer.Advance(part1.Length);
            Assert.Equal(0, stream.WriteCallCount);

            await writer.FlushAsync();
            Assert.Equal(1, stream.WriteCallCount);
            Assert.Equal(1, stream.FlushCallCount);
            Assert.Equal(0, writer.BufferedBytes);
            Assert.Equal(part1.Length, writer.BytesWritten);

            byte[] part2 = Encoding.ASCII.GetBytes("-second-part");
            part2.CopyTo(writer.GetSpan(part2.Length));
            writer.Advance(part2.Length);
            Assert.Equal(part2.Length, writer.BufferedBytes);
        }

        Assert.False(stream.IsDisposed);
        Assert.Equal("first-part-second-part", Encoding.ASCII.GetString(stream.ToArray()));
    }

    [Fact]
    public void XmlStreamBufferWriter_LeaveOpenFalse_DisposesStream_DoubleDisposeSafe()
    {
        var stream = new TrackingMemoryStream();
        var writer = new XmlStreamBufferWriter(stream, bufferSize: 32, leaveOpen: false);
        byte[] data = Encoding.ASCII.GetBytes("payload");
        data.CopyTo(writer.GetSpan(data.Length));
        writer.Advance(data.Length);

        writer.Dispose();
        Assert.True(stream.IsDisposed);
        Assert.Equal(data, stream.ToArray());

        // Double dispose must be a safe no-op.
        writer.Dispose();
    }

    [Fact]
    public async Task XmlStreamBufferWriter_LeaveOpenFalse_DisposeAsyncDisposesStream_DoubleDisposeSafe()
    {
        var stream = new TrackingMemoryStream();
        var writer = new XmlStreamBufferWriter(stream, bufferSize: 32, leaveOpen: false);
        byte[] data = Encoding.ASCII.GetBytes("async-payload");
        data.CopyTo(writer.GetSpan(data.Length));
        writer.Advance(data.Length);

        await writer.DisposeAsync();
        Assert.True(stream.IsDisposed);
        Assert.Equal(data, stream.ToArray());

        await writer.DisposeAsync();
        writer.Dispose();
    }

    [Fact]
    public async Task XmlStreamBufferWriter_PostDispose_ThrowsObjectDisposedException()
    {
        using var stream = new TrackingMemoryStream();
        var writer = new XmlStreamBufferWriter(stream, bufferSize: 32, leaveOpen: true);
        writer.Dispose();

        Assert.Throws<ObjectDisposedException>(() => writer.GetSpan());
        Assert.Throws<ObjectDisposedException>(() => writer.GetMemory());
        Assert.Throws<ObjectDisposedException>(() => writer.Advance(0));
        Assert.Throws<ObjectDisposedException>(() => writer.Flush());
        await Assert.ThrowsAsync<ObjectDisposedException>(() => writer.FlushAsync().AsTask());
    }

    [Fact]
    public void XmlStreamBufferWriter_InvalidAdvanceAndSizeHint_Throw()
    {
        using var stream = new TrackingMemoryStream();
        using var writer = new XmlStreamBufferWriter(stream, bufferSize: 32, leaveOpen: true);

        Assert.Throws<ArgumentOutOfRangeException>(() => writer.GetSpan(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => writer.GetMemory(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => writer.Advance(-1));

        int available = writer.GetSpan().Length;
        Assert.Throws<ArgumentOutOfRangeException>(() => writer.Advance(available + 1));
    }

    [Fact]
    public void XmlStreamBufferWriter_ZeroBuffersOnDispose_DoesNotCorruptOutputAndClearsOnReturn()
    {
        using var stream = new TrackingMemoryStream();
        using (var writer = new XmlStreamBufferWriter(stream, bufferSize: 64, leaveOpen: true, zeroBuffersOnDispose: true))
        {
            byte[] secret = Encoding.ASCII.GetBytes("SENSITIVE-DATA-12345");
            secret.CopyTo(writer.GetSpan(secret.Length));
            writer.Advance(secret.Length);

            // Force oversized write + shrink cycle with zeroing enabled.
            byte[] big = new byte[512];
            big.AsSpan().Fill((byte)'Z');
            Span<byte> bigSpan = writer.GetSpan(big.Length);
            big.CopyTo(bigSpan);
            writer.Advance(big.Length);

            byte[] tail = Encoding.ASCII.GetBytes("-END");
            tail.CopyTo(writer.GetSpan(tail.Length));
            writer.Advance(tail.Length);
        }

        byte[] output = stream.ToArray();
        Assert.Equal(20 + 512 + 4, output.Length);
        Assert.Equal("SENSITIVE-DATA-12345", Encoding.ASCII.GetString(output, 0, 20));
        Assert.All(output[20..532], b => Assert.Equal((byte)'Z', b));
        Assert.Equal("-END", Encoding.ASCII.GetString(output, 532, 4));
    }

    [Fact]
    public async Task XmlStreamBufferWriter_FlushAsync_HonorsCanceledToken()
    {
        using var stream = new TrackingMemoryStream();
        using var writer = new XmlStreamBufferWriter(stream, bufferSize: 32, leaveOpen: true);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => writer.FlushAsync(cts.Token).AsTask());
    }

    #endregion
}
