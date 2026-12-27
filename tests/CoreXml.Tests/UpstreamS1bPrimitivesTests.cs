using System.Buffers;
using System.IO;
using System.Text;
using CoreXml;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class UpstreamS1bPrimitivesTests
{
    #region Utf8XmlReader.TryUnescapeUtf8 (XmlVersion overload)

    [TestCase(XmlVersion.Xml10)]
    [TestCase(XmlVersion.Xml11)]
    public void TryUnescapeUtf8_PredefinedEntitiesAndCharRefs(XmlVersion version)
    {
        ReadOnlySpan<byte> raw = "a&lt;b&gt;c&amp;d&quot;e&apos;f&#65;&#x42;&#x20AC;&#x1F600;"u8;
        byte[] dest = new byte[raw.Length];

        Utf8XmlReader.TryUnescapeUtf8(raw, XmlTokenType.Text, version, dest, out int written).ShouldBeTrue();
        Encoding.UTF8.GetString(dest, 0, written).ShouldBe("a<b>c&d\"e'fAB€😀");
    }

    [Test]
    public void TryUnescapeUtf8_Xml10VsXml11_LineEndingNormalization_Text()
    {
        // Input contains CR, CRLF, CR+NEL, NEL (U+0085), LS (U+2028)
        byte[] raw = Encoding.UTF8.GetBytes("a\rb\r\nc\r\u0085d\u0085e\u2028f");
        byte[] dest10 = new byte[raw.Length];
        byte[] dest11 = new byte[raw.Length];

        Utf8XmlReader.TryUnescapeUtf8(raw, XmlTokenType.Text, XmlVersion.Xml10, dest10, out int w10).ShouldBeTrue();
        Encoding.UTF8.GetString(dest10, 0, w10).ShouldBe("a\nb\nc\n\u0085d\u0085e\u2028f");

        Utf8XmlReader.TryUnescapeUtf8(raw, XmlTokenType.Text, XmlVersion.Xml11, dest11, out int w11).ShouldBeTrue();
        Encoding.UTF8.GetString(dest11, 0, w11).ShouldBe("a\nb\nc\nd\ne\nf");
    }

    [Test]
    public void TryUnescapeUtf8_Xml10VsXml11_LineEndingNormalization_Attribute()
    {
        byte[] raw = Encoding.UTF8.GetBytes("a\tb\nc\rd\r\ne\r\u0085f\u0085g\u2028h\r\u2028i");
        byte[] dest10 = new byte[raw.Length];
        byte[] dest11 = new byte[raw.Length];

        Utf8XmlReader.TryUnescapeUtf8(raw, XmlTokenType.Attribute, XmlVersion.Xml10, dest10, out int w10).ShouldBeTrue();
        Encoding.UTF8.GetString(dest10, 0, w10).ShouldBe("a b c d e \u0085f\u0085g\u2028h \u2028i");

        Utf8XmlReader.TryUnescapeUtf8(raw, XmlTokenType.Attribute, XmlVersion.Xml11, dest11, out int w11).ShouldBeTrue();
        // CR+NEL collapses to a single space; CR+LS becomes two spaces.
        Encoding.UTF8.GetString(dest11, 0, w11).ShouldBe("a b c d e f g h  i");
    }
    [TestCase("&#x1;","\u0001")]
    [TestCase("&#x8;","\u0008")]
    [TestCase("&#xB;","\u000B")]
    [TestCase("&#xC;","\u000C")]
    [TestCase("&#x1F;","\u001F")]
    public void TryUnescapeUtf8_Xml11C0ControlCharRefs_AllowedInXml11_RejectedInXml10(string rawText, string expected)
    {
        byte[] raw = Encoding.UTF8.GetBytes(rawText);
        byte[] dest = new byte[raw.Length];

        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() =>
            Utf8XmlReader.TryUnescapeUtf8(raw, XmlTokenType.Text, XmlVersion.Xml10, dest, out _));

        Utf8XmlReader.TryUnescapeUtf8(raw, XmlTokenType.Text, XmlVersion.Xml11, dest, out int written).ShouldBeTrue();
        Encoding.UTF8.GetString(dest, 0, written).ShouldBe(expected);
    }
    [TestCase("&#x7F;","\u007F")]
    [TestCase("&#x84;","\u0084")]
    [TestCase("&#x86;","\u0086")]
    [TestCase("&#x9F;","\u009F")]
    public void TryUnescapeUtf8_Xml11NonC0RestrictedCharRefs_AllowedInBothVersions(string rawText, string expected)
    {
        byte[] raw = Encoding.UTF8.GetBytes(rawText);
        byte[] dest = new byte[raw.Length];

        Utf8XmlReader.TryUnescapeUtf8(raw, XmlTokenType.Text, XmlVersion.Xml10, dest, out int w10).ShouldBeTrue();
        Encoding.UTF8.GetString(dest, 0, w10).ShouldBe(expected);

        Utf8XmlReader.TryUnescapeUtf8(raw, XmlTokenType.Text, XmlVersion.Xml11, dest, out int w11).ShouldBeTrue();
        Encoding.UTF8.GetString(dest, 0, w11).ShouldBe(expected);
    }
    [TestCase("&#x0;")]
    [TestCase("&#0;")]
    [TestCase("&#xD800;")]
    [TestCase("&#xDFFF;")]
    [TestCase("&#xFFFE;")]
    [TestCase("&#xFFFF;")]
    [TestCase("&#x110000;")]
    [TestCase("&unknown;")]
    [TestCase("&amp")]
    public void TryUnescapeUtf8_IllegalCharRefsAndEntities_ThrowInBothVersions(string rawText)
    {
        byte[] raw = Encoding.UTF8.GetBytes(rawText);
        byte[] dest = new byte[Math.Max(raw.Length, 16)];

        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() =>
            Utf8XmlReader.TryUnescapeUtf8(raw, XmlTokenType.Text, XmlVersion.Xml10, dest, out _));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() =>
            Utf8XmlReader.TryUnescapeUtf8(raw, XmlTokenType.Text, XmlVersion.Xml11, dest, out _));
    }

    [Test]
    public void TryUnescapeUtf8_DestinationTooSmall_ReturnsFalseWithoutMutation()
    {
        byte[] raw = "hello&amp;world"u8.ToArray();
        byte[] dest = [0xAA, 0xBB, 0xCC, 0xDD];

        Utf8XmlReader.TryUnescapeUtf8(raw, XmlTokenType.Text, XmlVersion.Xml11, dest, out int written).ShouldBeFalse();
        written.ShouldBe(0);
        dest.ShouldBe(new byte[] { 0xAA, 0xBB, 0xCC, 0xDD });
    }

    [Test]
    public void TryUnescapeUtf8_InvalidEnumArguments_Throw()
    {
        byte[] raw = "abc"u8.ToArray();
        byte[] dest = new byte[16];

        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() =>
            Utf8XmlReader.TryUnescapeUtf8(raw, XmlTokenType.Text, (XmlVersion)99, dest, out _));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() =>
            Utf8XmlReader.TryUnescapeUtf8([], XmlTokenType.Text, (XmlVersion)99, dest, out _));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() =>
            Utf8XmlReader.TryUnescapeUtf8(raw, XmlTokenType.StartElement, XmlVersion.Xml11, dest, out _));
    }

    [Test]
    public void TryUnescapeUtf8_OverlappingBuffers_AllDirectionsWork()
    {
        byte[] text = Encoding.UTF8.GetBytes("a&amp;b\u0085c\u2028d");
        string expected = "a&b\nc\nd";

        // Same buffer (offset == 0)
        byte[] same = [.. text];
        Utf8XmlReader.TryUnescapeUtf8(same, XmlTokenType.Text, XmlVersion.Xml11, same, out int wSame).ShouldBeTrue();
        Encoding.UTF8.GetString(same, 0, wSame).ShouldBe(expected);

        // Backward overlap (destination starts before source)
        byte[] back = new byte[text.Length + 4];
        text.CopyTo(back, 4);
        Utf8XmlReader.TryUnescapeUtf8(
            back.AsSpan(4, text.Length),
            XmlTokenType.Text,
            XmlVersion.Xml11,
            back.AsSpan(0, text.Length),
            out int wBack).ShouldBeTrue();
        Encoding.UTF8.GetString(back, 0, wBack).ShouldBe(expected);

        // Forward overlap (destination starts inside source)
        byte[] fwd = new byte[text.Length + 4];
        text.CopyTo(fwd, 0);
        Utf8XmlReader.TryUnescapeUtf8(
            fwd.AsSpan(0, text.Length),
            XmlTokenType.Text,
            XmlVersion.Xml11,
            fwd.AsSpan(2, text.Length),
            out int wFwd).ShouldBeTrue();
        Encoding.UTF8.GetString(fwd, 2, wFwd).ShouldBe(expected);
    }

    [Test]
    public void TryUnescapeUtf8_NonEntityTokens_DoNotExpandEntitiesButNormalizeLineEndings()
    {
        byte[] raw = Encoding.UTF8.GetBytes("a&amp;b\u0085c");
        byte[] dest = new byte[raw.Length];

        Utf8XmlReader.TryUnescapeUtf8(raw, XmlTokenType.Comment, XmlVersion.Xml11, dest, out int written).ShouldBeTrue();
        Encoding.UTF8.GetString(dest, 0, written).ShouldBe("a&amp;b\nc");
    }

    [Test]
    public void TryUnescapeUtf8_EmptyInput_ReturnsTrueZero()
    {
        byte[] dest = new byte[4];
        Utf8XmlReader.TryUnescapeUtf8([], XmlTokenType.Text, XmlVersion.Xml11, dest, out int written).ShouldBeTrue();
        written.ShouldBe(0);
    }

    [Test]
    public void TryUnescapeUtf8_LargeInputOver512Bytes_TooSmallReturnsFalse_SufficientSucceeds()
    {
        string content = new string('a', 600) + "&amp;\u0085z";
        byte[] raw = Encoding.UTF8.GetBytes(content);
        string expected = new string('a', 600) + "&\nz";

        byte[] small = new byte[50];
        Utf8XmlReader.TryUnescapeUtf8(raw, XmlTokenType.Text, XmlVersion.Xml11, small, out int wSmall).ShouldBeFalse();
        wSmall.ShouldBe(0);

        byte[] large = new byte[raw.Length];
        Utf8XmlReader.TryUnescapeUtf8(raw, XmlTokenType.Text, XmlVersion.Xml11, large, out int wLarge).ShouldBeTrue();
        Encoding.UTF8.GetString(large, 0, wLarge).ShouldBe(expected);
    }

    #endregion

    #region XmlName.IsValidName (UTF-8 overload)

    [Test]
    public void IsValidNameUtf8_BasicAsciiAndColons()
    {
        XmlName.IsValidName(""u8).ShouldBeFalse();
        XmlName.IsValidName("a"u8).ShouldBeTrue();
        XmlName.IsValidName("_foo-1.2"u8).ShouldBeTrue();
        XmlName.IsValidName("ns:local"u8).ShouldBeTrue();
        XmlName.IsValidName(":leading"u8).ShouldBeTrue();
        XmlName.IsValidName("trailing:"u8).ShouldBeTrue();
        XmlName.IsValidName("a:b:c"u8).ShouldBeTrue();
        XmlName.IsValidName(":"u8).ShouldBeTrue();
        XmlName.IsValidName("0abc"u8).ShouldBeFalse();
        XmlName.IsValidName("-abc"u8).ShouldBeFalse();
        XmlName.IsValidName(".abc"u8).ShouldBeFalse();
        XmlName.IsValidName("a b"u8).ShouldBeFalse();
        XmlName.IsValidName("a/b"u8).ShouldBeFalse();
        XmlName.IsValidName("a\0b"u8).ShouldBeFalse();
    }

    [Test]
    public void IsValidNameUtf8_FourthVsFifthVsXml11_Differences()
    {
        // U+0132 (LATIN CAPITAL LIGATURE IJ): rejected in 4e, allowed in 5e and XML 1.1.
        byte[] u0132 = Encoding.UTF8.GetBytes("\u0132");
        XmlName.IsValidName(u0132, Xml10Edition.Fourth, XmlVersion.Xml10).ShouldBeFalse();
        XmlName.IsValidName(u0132, Xml10Edition.Fifth, XmlVersion.Xml10).ShouldBeTrue();
        XmlName.IsValidName(u0132, Xml10Edition.Fifth, XmlVersion.Xml11).ShouldBeTrue();

        // U+200C (ZWNJ) as start char: rejected in 4e, allowed in 5e and XML 1.1.
        byte[] zwnj = Encoding.UTF8.GetBytes("\u200C");
        XmlName.IsValidName(zwnj, Xml10Edition.Fourth, XmlVersion.Xml10).ShouldBeFalse();
        XmlName.IsValidName(zwnj, Xml10Edition.Fifth, XmlVersion.Xml10).ShouldBeTrue();
        XmlName.IsValidName(zwnj, Xml10Edition.Fifth, XmlVersion.Xml11).ShouldBeTrue();

        // U+10000 (supplementary astral plane): rejected in 4e, allowed in 5e and XML 1.1.
        byte[] astralStart = Encoding.UTF8.GetBytes("\U00010000a");
        XmlName.IsValidName(astralStart, Xml10Edition.Fourth, XmlVersion.Xml10).ShouldBeFalse();
        XmlName.IsValidName(astralStart, Xml10Edition.Fifth, XmlVersion.Xml10).ShouldBeTrue();
        XmlName.IsValidName(astralStart, Xml10Edition.Fifth, XmlVersion.Xml11).ShouldBeTrue();

        // U+EFFFF is max allowed NameStartChar in 5e/1.1; U+F0000 is disallowed.
        byte[] maxAllowed = Encoding.UTF8.GetBytes("\U000EFFFF");
        byte[] aboveMax = Encoding.UTF8.GetBytes("\U000F0000");
        XmlName.IsValidName(maxAllowed, Xml10Edition.Fifth, XmlVersion.Xml11).ShouldBeTrue();
        XmlName.IsValidName(aboveMax, Xml10Edition.Fifth, XmlVersion.Xml11).ShouldBeFalse();

        // U+203F (undertie) as NameChar: rejected in 4e, allowed in 5e and XML 1.1.
        byte[] undertie = Encoding.UTF8.GetBytes("a\u203Fb");
        XmlName.IsValidName(undertie, Xml10Edition.Fourth, XmlVersion.Xml10).ShouldBeFalse();
        XmlName.IsValidName(undertie, Xml10Edition.Fifth, XmlVersion.Xml10).ShouldBeTrue();
        XmlName.IsValidName(undertie, Xml10Edition.Fifth, XmlVersion.Xml11).ShouldBeTrue();

        // U+02D0 (modifier letter triangular colon) as NameStartChar: rejected in 4e (NameChar-only),
        // allowed in 5e and XML 1.1; allowed as NameChar in all three.
        byte[] triangularColonStart = Encoding.UTF8.GetBytes("\u02D0b");
        byte[] triangularColonCont = Encoding.UTF8.GetBytes("a\u02D0b");
        XmlName.IsValidName(triangularColonStart, Xml10Edition.Fourth, XmlVersion.Xml10).ShouldBeFalse();
        XmlName.IsValidName(triangularColonStart, Xml10Edition.Fifth, XmlVersion.Xml10).ShouldBeTrue();
        XmlName.IsValidName(triangularColonStart, Xml10Edition.Fifth, XmlVersion.Xml11).ShouldBeTrue();
        XmlName.IsValidName(triangularColonCont, Xml10Edition.Fourth, XmlVersion.Xml10).ShouldBeTrue();
        XmlName.IsValidName(triangularColonCont, Xml10Edition.Fifth, XmlVersion.Xml10).ShouldBeTrue();
        XmlName.IsValidName(triangularColonCont, Xml10Edition.Fifth, XmlVersion.Xml11).ShouldBeTrue();

        // Mixed non-ASCII + ASCII continuation.
        byte[] mixed = Encoding.UTF8.GetBytes("é_foo-1:bar");
        XmlName.IsValidName(mixed, Xml10Edition.Fourth, XmlVersion.Xml10).ShouldBeTrue();
        XmlName.IsValidName(mixed, Xml10Edition.Fifth, XmlVersion.Xml10).ShouldBeTrue();
        XmlName.IsValidName(mixed, Xml10Edition.Fifth, XmlVersion.Xml11).ShouldBeTrue();
    }

    [Test]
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
            XmlName.IsValidName(utf8, Xml10Edition.Fourth).ShouldBe(XmlName.IsValidName(s, Xml10Edition.Fourth));
            XmlName.IsValidName(utf8, Xml10Edition.Fifth).ShouldBe(XmlName.IsValidName(s, Xml10Edition.Fifth));
            XmlName.IsValidName(utf8, Xml10Edition.Fifth, XmlVersion.Xml11).ShouldBe(XmlName.IsValidName(s, Xml10Edition.Fifth));
        }
    }
    [TestCase(new byte[] { 0xC0, 0xAF })]             // overlong '/'
    [TestCase(new byte[] { 0xC1, 0x81 })]             // overlong 'A'
    [TestCase(new byte[] { 0xE0, 0x80, 0xAF })]       // overlong 3-byte
    [TestCase(new byte[] { 0xED, 0xA0, 0x80 })]       // UTF-8 encoded surrogate U+D800
    [TestCase(new byte[] { 0xED, 0xBF, 0xBF })]       // UTF-8 encoded surrogate U+DFFF
    [TestCase(new byte[] { 0xF4, 0x90, 0x80, 0x80 })] // > U+10FFFF
    [TestCase(new byte[] { 0xC3 })]                   // truncated 2-byte
    [TestCase(new byte[] { (byte)'a', 0xC3 })]        // truncated continuation
    [TestCase(new byte[] { (byte)'a', 0xE2, 0x80 })]  // truncated 3-byte continuation
    [TestCase(new byte[] { 0x80 })]                   // lone continuation byte
    [TestCase(new byte[] { 0xFF })]                   // invalid lead byte
    public void IsValidNameUtf8_InvalidUtf8_ReturnsFalse(byte[] invalidUtf8)
    {
        XmlName.IsValidName(invalidUtf8, Xml10Edition.Fourth).ShouldBeFalse();
        XmlName.IsValidName(invalidUtf8, Xml10Edition.Fifth).ShouldBeFalse();
        XmlName.IsValidName(invalidUtf8, Xml10Edition.Fifth, XmlVersion.Xml11).ShouldBeFalse();
    }

    [Test]
    public void IsValidNameUtf8_InvalidEnumsOrCombination_Throw()
    {
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => XmlName.IsValidName("a"u8, (Xml10Edition)99));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => XmlName.IsValidName("a"u8, Xml10Edition.Fifth, (XmlVersion)99));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlName.IsValidName("a"u8, Xml10Edition.Fourth, XmlVersion.Xml11));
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

    [Test]
    public void XmlStreamBufferWriter_ConstructorValidation()
    {
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => new XmlStreamBufferWriter(null!));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlStreamBufferWriter(new ReadOnlyStream()));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XmlStreamBufferWriter(new MemoryStream(), bufferSize: 0));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XmlStreamBufferWriter(new MemoryStream(), bufferSize: -16));
    }

    [Test]
    public void XmlStreamBufferWriter_BatchesWritesAndFlushesAtThreshold()
    {
        using var stream = new TrackingMemoryStream();
        using var writer = new XmlStreamBufferWriter(stream, bufferSize: 32, leaveOpen: true);

        byte[] p1 = Encoding.ASCII.GetBytes("0123456789"); // 10 bytes
        byte[] p2 = Encoding.ASCII.GetBytes("abcdefghij"); // 10 bytes
        byte[] p3 = Encoding.ASCII.GetBytes("ABCDEFGHIJKL"); // 12 bytes -> hits 32

        p1.CopyTo(writer.GetSpan(p1.Length));
        writer.Advance(p1.Length);
        stream.WriteCallCount.ShouldBe(0);
        writer.BufferedBytes.ShouldBe(10);
        writer.BytesWritten.ShouldBe(10);

        p2.CopyTo(writer.GetMemory(p2.Length).Span);
        writer.Advance(p2.Length);
        stream.WriteCallCount.ShouldBe(0);
        writer.BufferedBytes.ShouldBe(20);
        writer.BytesWritten.ShouldBe(20);

        p3.CopyTo(writer.GetSpan(p3.Length));
        writer.Advance(p3.Length);
        stream.WriteCallCount.ShouldBe(1);
        writer.BufferedBytes.ShouldBe(0);
        writer.BytesWritten.ShouldBe(32);
        Encoding.ASCII.GetString(stream.ToArray()).ShouldBe("0123456789abcdefghijABCDEFGHIJKL");
    }

    [Test]
    public void XmlStreamBufferWriter_NonPowerOfTwoThreshold_FlushesAtRequestedBufferSize()
    {
        using var stream = new TrackingMemoryStream();
        using var writer = new XmlStreamBufferWriter(stream, bufferSize: 30, leaveOpen: true);

        byte[] data = new byte[30];
        data.AsSpan().Fill((byte)'x');
        data.CopyTo(writer.GetSpan(30));
        writer.Advance(30);

        stream.WriteCallCount.ShouldBe(1);
        writer.BufferedBytes.ShouldBe(0);
        writer.BytesWritten.ShouldBe(30);
        stream.ToArray().ShouldBe(data);
    }

    [Test]
    public void XmlStreamBufferWriter_OversizedSingleWrite_FlushesAndShrinksCleanly()
    {
        using var stream = new TrackingMemoryStream();
        using var writer = new XmlStreamBufferWriter(stream, bufferSize: 16, leaveOpen: true);

        byte[] small = Encoding.ASCII.GetBytes("hello");
        small.CopyTo(writer.GetSpan(small.Length));
        writer.Advance(small.Length);
        stream.WriteCallCount.ShouldBe(0);

        // Oversized write larger than bufferSize (and larger than ArrayPool.Rent(16) bucket).
        byte[] large = new byte[512];
        for (int i = 0; i < large.Length; i++)
            large[i] = (byte)('A' + (i % 26));

        Span<byte> bigSpan = writer.GetSpan(large.Length);
        (bigSpan.Length >= large.Length).ShouldBeTrue();
        // Existing buffered bytes were flushed before renting the oversized buffer.
        stream.WriteCallCount.ShouldBe(1);
        writer.BufferedBytes.ShouldBe(0);
        writer.BytesWritten.ShouldBe(5);

        large.CopyTo(bigSpan);
        writer.Advance(large.Length);
        // Oversized write flushes immediately and resets BufferedBytes to 0.
        stream.WriteCallCount.ShouldBe(2);
        writer.BufferedBytes.ShouldBe(0);
        writer.BytesWritten.ShouldBe(517);

        // Subsequent small write resumes normal batching without immediate flush.
        byte[] tail = Encoding.ASCII.GetBytes("!");
        tail.CopyTo(writer.GetSpan(tail.Length));
        writer.Advance(tail.Length);
        stream.WriteCallCount.ShouldBe(2);
        writer.BufferedBytes.ShouldBe(1);
        writer.BytesWritten.ShouldBe(518);

        writer.Flush();
        stream.WriteCallCount.ShouldBe(3);
        stream.FlushCallCount.ShouldBe(1);
        writer.BufferedBytes.ShouldBe(0);
        byte[] actual = stream.ToArray();
        actual.Length.ShouldBe(518);
        actual[..5].ShouldBe(small);
        actual[5..517].ShouldBe(large);
        actual[517..].ShouldBe(tail);
    }

    [Test]
    public async Task XmlStreamBufferWriter_AsyncFlushAndDisposeAsync()
    {
        using var stream = new TrackingMemoryStream();
        await using (var writer = new XmlStreamBufferWriter(stream, bufferSize: 64, leaveOpen: true))
        {
            byte[] part1 = Encoding.ASCII.GetBytes("first-part");
            part1.CopyTo(writer.GetMemory(part1.Length).Span);
            writer.Advance(part1.Length);
            stream.WriteCallCount.ShouldBe(0);

            await writer.FlushAsync();
            stream.WriteCallCount.ShouldBe(1);
            stream.FlushCallCount.ShouldBe(1);
            writer.BufferedBytes.ShouldBe(0);
            writer.BytesWritten.ShouldBe(part1.Length);

            byte[] part2 = Encoding.ASCII.GetBytes("-second-part");
            part2.CopyTo(writer.GetSpan(part2.Length));
            writer.Advance(part2.Length);
            writer.BufferedBytes.ShouldBe(part2.Length);
        }

        stream.IsDisposed.ShouldBeFalse();
        Encoding.ASCII.GetString(stream.ToArray()).ShouldBe("first-part-second-part");
    }

    [Test]
    public void XmlStreamBufferWriter_LeaveOpenFalse_DisposesStream_DoubleDisposeSafe()
    {
        var stream = new TrackingMemoryStream();
        var writer = new XmlStreamBufferWriter(stream, bufferSize: 32, leaveOpen: false);
        byte[] data = Encoding.ASCII.GetBytes("payload");
        data.CopyTo(writer.GetSpan(data.Length));
        writer.Advance(data.Length);

        writer.Dispose();
        stream.IsDisposed.ShouldBeTrue();
        stream.ToArray().ShouldBe(data);

        // Double dispose must be a safe no-op.
        writer.Dispose();
    }

    [Test]
    public async Task XmlStreamBufferWriter_LeaveOpenFalse_DisposeAsyncDisposesStream_DoubleDisposeSafe()
    {
        var stream = new TrackingMemoryStream();
        var writer = new XmlStreamBufferWriter(stream, bufferSize: 32, leaveOpen: false);
        byte[] data = Encoding.ASCII.GetBytes("async-payload");
        data.CopyTo(writer.GetSpan(data.Length));
        writer.Advance(data.Length);

        await writer.DisposeAsync();
        stream.IsDisposed.ShouldBeTrue();
        stream.ToArray().ShouldBe(data);

        await writer.DisposeAsync();
        writer.Dispose();
    }

    [Test]
    public async Task XmlStreamBufferWriter_PostDispose_ThrowsObjectDisposedException()
    {
        using var stream = new TrackingMemoryStream();
        var writer = new XmlStreamBufferWriter(stream, bufferSize: 32, leaveOpen: true);
        writer.Dispose();

        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => writer.GetSpan());
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => writer.GetMemory());
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => writer.Advance(0));
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => writer.Flush());
        await ShouldlyTestExtensions.ShouldThrowExactAsync<ObjectDisposedException>(() => writer.FlushAsync().AsTask());
    }

    [Test]
    public void XmlStreamBufferWriter_InvalidAdvanceAndSizeHint_Throw()
    {
        using var stream = new TrackingMemoryStream();
        using var writer = new XmlStreamBufferWriter(stream, bufferSize: 32, leaveOpen: true);

        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => writer.GetSpan(-1));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => writer.GetMemory(-1));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => writer.Advance(-1));

        int available = writer.GetSpan().Length;
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => writer.Advance(available + 1));
    }

    [Test]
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
        output.Length.ShouldBe(20 + 512 + 4);
        Encoding.ASCII.GetString(output, 0, 20).ShouldBe("SENSITIVE-DATA-12345");
        output[20..532].ShouldAllMatch(b => b.ShouldBe((byte)'Z'));
        Encoding.ASCII.GetString(output, 532, 4).ShouldBe("-END");
    }

    [Test]
    public async Task XmlStreamBufferWriter_FlushAsync_HonorsCanceledToken()
    {
        using var stream = new TrackingMemoryStream();
        using var writer = new XmlStreamBufferWriter(stream, bufferSize: 32, leaveOpen: true);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Should.ThrowAsync<OperationCanceledException>(() => writer.FlushAsync(cts.Token).AsTask());
    }

    #endregion
}
